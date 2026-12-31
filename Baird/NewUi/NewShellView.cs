using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Baird.Mpv;
using Baird.NewUi.Adapters;
using Baird.NewUi.Core;
using Baird.NewUi.Lifecycle;
using Baird.NewUi.Playback;
using Baird.NewUi.Remote;
using Baird.NewUi.Screens;
using Baird.Services;
using Baird.Services.Cast;
using Baird.Services.Remote;
using Microsoft.Extensions.Configuration;

namespace Baird.NewUi
{
    /// <summary>
    /// The new UI's composition root: builds the services, the one video surface, playback, navigation and the shell,
    /// and turns remote keys into actions. Chosen at startup when Baird:Ui = new.
    /// </summary>
    public class NewShellView : UserControl
    {
        private readonly InputMap _input;
        private readonly HoldDetector _hold = new();
        private readonly DispatcherTimer _holdTick = new() { Interval = TimeSpan.FromMilliseconds(50) };
        private readonly Shell.Shell _shell;
        private readonly NewUiContext _ctx;
        private readonly KeyRepeats _repeats = new();
        private readonly TvLifecycle _life;
        private int _saverMinutes = 10;
        private readonly ICecService _cec;
        private readonly ICdpBrowserService _browser;
        private CecRemoteControl? _tvRemote;
        private readonly Key _voiceKey;
        private readonly VoiceSearch? _voice;
        private VoiceSocket? _voiceSocket;
        private readonly VoiceLog _voiceLog = new();
        private Intro? _intro = new();

        public NewShellView(IConfiguration config)
        {
            Background = Brushes.Transparent;
            var voiceKey = int.TryParse(config["VOICE_COMMAND_KEY"], out var vk) && vk != 0 ? (Key)vk : Key.None;
            _input = new InputMap(voiceKey);
            _voiceKey = voiceKey;

            Screens.HomeScreen.Fx = config["BAIRD_HOME_FX"] ?? "";
            if (Screens.HomeScreen.Fx.Contains("smallimg", StringComparison.OrdinalIgnoreCase)) Controls.BoundedImageLoader.DecodeHeight = 400;
            Controls.Card.NoShadow = Screens.HomeScreen.Fx.Contains("noshadow", StringComparison.OrdinalIgnoreCase);
            var services = new LegacyServices(config);
            var mpv = new MpvPlayer(services.MpvOverrides);
            var surface = new VideoSurface(mpv);
            if (Screens.HomeScreen.Fx.Contains("novideo", StringComparison.OrdinalIgnoreCase)) surface.IsVisible = false; // diagnostic: Home with no OpenGL control in the window
            surface.Renderer += r =>
            {
                // Software rendering only: the Pi 5's V3D is a real GPU, and treating it as weak halved every transition (220 ms for 420), which left a handful of frames.
                Shell.Motion.Lite = r.Contains("llvmpipe", StringComparison.OrdinalIgnoreCase) || r.Contains("SwiftShader", StringComparison.OrdinalIgnoreCase);
                Console.WriteLine($"[NewUi] Motion: {(Shell.Motion.Lite ? "lite" : "full")}");
            };

            var nav = new Navigator();
            var history = new HistoryWriter(services.Data);
            var timers = new DispatcherTimers();
            var router = new EngineRouter(mpv, services.BrowserEngines);
            var playback = new PlaybackController(router, a => Dispatcher.UIThread.Post(a), timers, () => DateTimeOffset.Now,
                // Phone links and trailers aren't in any catalogue: nothing to resume them from.
                (id, pos, dur) => { if (HistoryWriter.Tracks(id)) _ = history.SaveAsync(id, pos, dur); }, mpv.ConfigureForSource);
            // A live channel that won't load may be a wedged tuner: restart TvHeadend (rate-limited), then tune it again.
            var tuner = TunerRecovery.ForThisMachine();
            playback.LiveLoadFailed += async failed =>
            {
                if (!await tuner.TryRecoverAsync()) return;
                await Task.Delay(TunerRecovery.Settle);
                Dispatcher.UIThread.Post(() => { if (playback.Current?.ItemId == failed.ItemId && playback.Failure != null) playback.Replay(); });
            };
            var home = new HomeData(services.Data, services.Epg, services.Seerr, new ProgrammeArt(services.Seerr, ProgrammeArt.DefaultPath)) { HiddenPath = HomeData.DefaultHiddenPath };
            _ctx = new NewUiContext(nav, playback, home, () => DateTimeOffset.Now) { Timers = timers };
            _ctx.Search = new CatalogueSearch(services.Data, services.Epg, services.Seerr, new SearchHistoryService());
            _ctx.ShowStore = new DiskShowStore(DiskShowStore.DefaultFolder, timers);
            // Netflix's episodes used to be cached naming their show only by id, so Home showed them as films with no page to open. Pages
            // kept of those shows know the names: a one-off pass puts them on (listings name them from now on, see ShowData.Children).
            var showStore = _ctx.ShowStore;
            _ = Task.Run(() =>
            {
                try
                {
                    var named = services.Data.NameSeries(showStore.SeriesNamesById());
                    if (named == 0) return;
                    Console.WriteLine($"[Shell] Named the show of {named} cached episodes");
                    Dispatcher.UIThread.Post(() => _ctx.RaiseUpNextChanged());   // Continue watching shows them as episodes now
                }
                catch (Exception ex) { Console.WriteLine($"[Shell] Naming cached episodes' shows failed: {ex.Message}"); }
            });
            // Background data work (refreshes now, warming later) goes through one queue that backs off while video plays.
            // The gate is read on a pool thread, so it only sees values sampled on the UI thread once a second (never libmpv or Navigator directly).
            var gateInputs = new WarmGateInputs();
            var sampler = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            var avSampler = new AvSampler(async () => (await mpv.SampleAvStatsAsync()) is { } st ? (st.VoDrops ?? 0) + (st.DecoderDrops ?? 0) : null,
                total => gateInputs.Drops = total);   // read on mpv's command thread; skips a tick while one is pending, never throws
            sampler.Tick += (_, _) =>
            {
                // On the Sonos the speaker plays it: mpv is stopped and the Pi is idle, so background work runs as if nothing played.
                var playing = playback.Current != null && !playback.IsPaused && !playback.IsLoading && playback.Output != AudioOutput.Sonos;
                // A stream loading (a channel change) is the player's busiest moment: the gate reads it as playing (Slow), never Run.
                gateInputs.Playing = WarmGate.BusyPlaying(playback.Current != null, playback.IsPaused, playback.IsLoading, playback.Output == AudioOutput.Sonos);
                // Full-screen playback with Home closed: only the video on screen (no page or overlay over it).
                gateInputs.FullScreen = WarmGate.IsFullScreenPlayback(playing, nav.State.AtVideo, nav.State.Overlay != null, nav.State.Pages.Count);
                if (playing && router.ActiveBrowser == null) _ = avSampler.TickAsync();
            };
            sampler.Start();
            var warmGate = new WarmGate(() => gateInputs.Playing, () => gateInputs.Drops, () => gateInputs.FullScreen, () => DateTimeOffset.Now, () => _ctx.OpeningPlaying);
            _ctx.Work = new WorkQueue(timers, warmGate);
            _ctx.WorkCostly = new WorkQueue(timers, warmGate);   // the browser's and yt-dlp's work: one job at a time, apart from the rest
            _ctx.Sounds = new PwPlaySoundPlayer();   // a space's opening sound (pw-play is on the Pi)
            // Tubi's rows are its own (no Seerr): its space and Home's "Popular on Tubi".
            var tubiRows = new TubiRowSource(services.Tubi.Catalogue);
            home.OwnPopular = tubiRows.PopularAsync;
            _ctx.Providers = new ProviderData(new IProviderRowSource[] { new ContinueWatchingSource(home), new SeerrProviderSource(home, services.Seerr, () => DateTimeOffset.Now), tubiRows,
                new Top10Source(home), new LiveChannelsSource(home), new BrandTilesSource(), new CategoryPillsSource(), new WatchlistSource(home) });
            _ctx.About = new AboutData(services.Seerr);
            _ctx.Shows = new ShowData(services.Data, services.Seerr, _ctx.Search, store: _ctx.ShowStore)
            {
                // a stale answer the viewer is looking at; what asks the browser or yt-dlp goes to its own lane
                RefreshSink = (key, run) => (ShowData.IsCostlyKey(key) ? _ctx.WorkCostly! : _ctx.Work!).Submit(new[] { new WorkItem(key, Rank.Page, run) }),
                // the seasons of a browser service's show that weren't listed with the first: one at a time, after everything else
                BackgroundSink = batch => _ctx.WorkCostly!.Submit(batch.Select(w => new WorkItem(w.Key, Rank.Sibling, w.Work)).ToList()),
            };
            _ctx.Deleter = new Deletion(services.Data, services.Seerr, _ctx.Search);
            // Netflix searches in the one shared browser: while another service plays there, say so instead of silently missing it.
            _ctx.SearchNote = () => services.Netflix is { } nf && nf.Hub.ActivePlayback is { } busy && nf.DirectSearchWorks != true
                ? $"Netflix search is paused while {busy} plays — stop it to search Netflix." : null;
            // An episode started from Home (not its show page): find its show, so the end card can offer the next one.
            _ctx.SeriesOf = async card =>
            {
                if (card.Series is { } known) return known;   // the episode says which show it belongs to (every service but older Jellyfin history)
                if (!card.Source.StartsWith("Jellyfin", StringComparison.OrdinalIgnoreCase)) return null;
                if (await services.Jellyfin.GetSeriesOfAsync(card.Id) is not { } series) return null;
                return new Model.CatalogueTitle($"Series:{series.Id}", Model.TitleKind.Series, series.Name, null, services.Jellyfin.ImageUrlOf(series.Id), null,
                    new[] { new Model.TitleSource("Jellyfin", series.Id, Model.PlayVia.Mpv) });
            };
            _ctx.FindFollowing = async card =>
            {
                if (await _ctx.SeriesOf(card) is not { } title) return null;
                var series = (Name: title.Name, Id: title.Sources[0].ItemId);
                var details = await _ctx.Shows!.DetailsAsync(title);
                var eps = details.Seasons.SelectMany(s => s.Episodes)
                    .Where(e => e.State == Model.EpisodeState.Available && e.Source is { StreamUrl: not null })
                    .Select(e => new Model.HomeCard(Model.CardKind.Episode, e.Source!.ItemId, e.Label, e.Code, e.ImageUrl, null, null, e.Source.Service, e.Source.Via, e.Source.StreamUrl, e.Source.Resume, Synopsis: e.Synopsis, Show: series.Name))
                    .ToList();
                return (eps, series.Name);
            };
            // A finished episode's show gives Continue watching its next episode (or, through Seerr, the next season to get). Episodes say
            // which show they belong to; older Jellyfin history (cached before they did) is traced through Jellyfin itself.
            home.FindNextAfter = async (item, ct) =>
            {
                var title = ShowData.SeriesOf(item.Data);
                if (title == null && item.Source.StartsWith("Jellyfin", StringComparison.OrdinalIgnoreCase) && await services.Jellyfin.GetSeriesOfAsync(item.Id) is { } series)
                    title = new Model.CatalogueTitle($"Series:{series.Id}", Model.TitleKind.Series, series.Name, null, null, null,
                        new[] { new Model.TitleSource("Jellyfin", series.Id, Model.PlayVia.Mpv) });
                return title == null ? null : await _ctx.Shows!.FollowingAsync(title, ct);
            };
            _ctx.OpenGuide = (id, at) => GuideScreen.OpenSchedule(_shell!, nav, id, at);
            _ctx.Warm = new Warmer(_ctx.Work, _ctx.Shows, timers, costly: _ctx.WorkCostly);
            var queueOverlay = bool.TryParse(config["BAIRD_QUEUE_OVERLAY"], out var qo) && qo;
            var guideData = new GuideData(home, services.Epg);
            _ctx.LoadGuide = guideData.LoadAsync;
            var radioTimes = new RadioTimesPicks(path: RadioTimesPicks.DefaultPath);
            _ctx.EditorsPicks = (channels, now) => Task.Run(() => radioTimes.PicksAsync(channels, now)); // off the UI thread (it reads its file first)
            _ctx.Reminders = new Reminders(Reminders.DefaultPath, () => DateTimeOffset.Now);
            _ctx.SetGuideLayout(string.Equals(config["Baird:GuideLayout"], "columns", StringComparison.OrdinalIgnoreCase) ? Model.GuideLayout.Columns : Model.GuideLayout.Rows, save: false);
            _ctx.SaveGuideLayout = l => IniSettingWriter.Save(IniSettingWriter.DefaultPath, "Baird", "GuideLayout", l == Model.GuideLayout.Columns ? "columns" : "rows");
            if (int.TryParse(config["Baird:GuideMinutes"], NumberStyles.Integer, CultureInfo.InvariantCulture, out var gm) && gm > 0) _ctx.SetGuideSpan(TimeSpan.FromMinutes(gm), save: false);
            _ctx.SaveGuideSpan = t => IniSettingWriter.Save(IniSettingWriter.DefaultPath, "Baird", "GuideMinutes", ((int)t.TotalMinutes).ToString(CultureInfo.InvariantCulture));
            // Settings: subtitles and autoplay (Baird:Subtitles / Baird:Autoplay in config.ini, on unless set to false).
            static bool Flag(string? v) => v == null || !(v.Equals("false", StringComparison.OrdinalIgnoreCase) || v.Equals("off", StringComparison.OrdinalIgnoreCase) || v == "0");
            _ctx.Autoplay = Flag(config["Baird:Autoplay"]);
            _saverMinutes = int.TryParse(config["Baird:ScreensaverMinutes"], NumberStyles.Integer, CultureInfo.InvariantCulture, out var sm) && sm >= 0 ? sm : 10;
            playback.SubtitlesDefault = Flag(config["Baird:Subtitles"]);
            var updates = UpdateService.ForThisMachine(config);
            var system = SystemService.ForThisMachine();
            var sourceStatus = SourceStatusReader.For(services, () => _ctx.Channels.Count, !string.IsNullOrEmpty(config["JELLYSEERR_API_KEY"]), () => DateTimeOffset.Now);
            // Phones: share a link to "Play on Baird" (an iPhone Shortcut) and it plays here. Settings › Connect a phone pairs one.
            var phonesOn = CastServer.Enabled(config);
            var phonePort = CastServer.PortFrom(config);
            var pairings = new PhonePairings(PhonePairings.DefaultPath, () => DateTimeOffset.Now);
            var wakeOn = string.Equals(config["Baird:Voice"]?.Trim(), "on", StringComparison.OrdinalIgnoreCase);
            var settingsOptions = new SettingsOptions(
                () => playback.SubtitlesDefault,
                v => { playback.SubtitlesDefault = v; IniSettingWriter.Save(IniSettingWriter.DefaultPath, "Baird", "Subtitles", v ? "true" : "false"); },
                () => _ctx.Autoplay,
                v => { _ctx.Autoplay = v; IniSettingWriter.Save(IniSettingWriter.DefaultPath, "Baird", "Autoplay", v ? "true" : "false"); },
                () => sourceStatus.ReadAsync(),
                About: updates.Current,
                RestartBaird: () => AppRestarter.ForThisProcess().Restart(),
                SystemUpdates: () => system.CountUpdatesAsync(),
                RestartDevice: () => system.Reboot(),
                GetScreensaverMinutes: () => _saverMinutes,
                SetScreensaverMinutes: m =>
                {
                    _saverMinutes = m;
                    if (_life != null) _life.MenuIdleAfter = TimeSpan.FromMinutes(m);
                    IniSettingWriter.Save(IniSettingWriter.DefaultPath, "Baird", "ScreensaverMinutes", m.ToString(CultureInfo.InvariantCulture));
                },
                Phones: phonesOn ? new PhoneSettings(() => pairings.Connected, () => nav.OpenPage(new PageRef(PhonesPageName, null, "Connect a phone")), pairings.ForgetAll) : null,
                VoiceMonitor: voiceKey != Key.None || wakeOn ? () => nav.OpenPage(new PageRef(VoiceMonitorPageName, null, "Voice monitor")) : null);
            var videoActions = new VideoActions(_ctx, timers);
            var ident = new TuneIdent();
            _ctx.CycleAudio = () => router.ActiveBrowser == null ? mpv.CycleAudio() : null;
            _ctx.TryActivatePrompt = () => router.PromptText != null && router.ActivatePrompt();
            _ctx.FailureAction = () => router.FailureAction;
            _ctx.RunFailureAction = () => router.RunFailureActionAsync();
            CodeEntry? codeEntry = null;

            var scale = double.TryParse(config["Baird:NewUiSize"], NumberStyles.Float, CultureInfo.InvariantCulture, out var s) && s > 0 ? s : 1.0;
            global::Baird.NewUi.Theme.T.SetScale(scale);
            // Settings' rows and rules, shared by the TV's Settings page and the phones' Settings tab (made when either first wants it).
            var settings = new Lazy<SettingsModel>(() => new SettingsModel(scale, v =>
            {
                ApplyScale(v);
                IniSettingWriter.Save(IniSettingWriter.DefaultPath, "Baird", "NewUiSize", v.ToString("0.0", CultureInfo.InvariantCulture));
            }, () => _ctx.GuideLayout, l => _ctx.SetGuideLayout(l), updates, settingsOptions, () => _ctx.GuideSpan, t => _ctx.SetGuideSpan(t)));
            var saver = new ScreensaverLayer(services.Screensaver);
            _shell = new Shell.Shell(new Shell.ShellDeps(
                surface, nav,
                CreatePlace: p => p switch
                {
                    Place.Home => new HomeScreen(_ctx),
                    Place.LiveTv => new GuideScreen(_ctx, guideData.LoadAsync, timers),
                    Place.Search => new SearchScreen(_ctx),
                    _ => new SettingsScreen(settings.Value),
                },
                CreatePage: p => p.Name == "show" && p.Params is Model.CatalogueTitle t ? new ShowPage(_ctx, t)
                    : ProviderPage.For(_ctx, p) is { } space ? space
                    : p.Name == NewUiContext.ProviderSearchPage && p.Params is string key && Model.Providers.ByKey(key) is { } within ? new SearchScreen(_ctx, within: within)
                    : p.Name == PhonesPageName ? new PhonesPage(CastServer.BaseUrl(config, phonePort), pairings.Issue)
                    : p.Name == VoiceMonitorPageName ? new VoiceMonitorPage(_voiceLog, new MicLevel(MicLevel.TargetFrom(config["Baird:WakeMic"], config["Baird:VoiceEchoCancel"])), WakeWordName(config), wakeOn, saver)
                    : p.Name == Shell.Shell.GuidePage ? GuideScreen.ForPage(_ctx, guideData.LoadAsync, timers, p) : new EmptyScreen(),
                CreateOverlay: o => o.Name switch
                {
                    "info" => new InfoBar(_ctx),
                    "number" when o.Params is int first => new NumberPanel(_ctx, timers, first),
                    "channels" => new ChannelList(_ctx, timers, o.Params, guideData.LoadAsync),
                    "actions" => new ActionsPanel(_ctx, () => GuideScreen.OpenSchedule(_shell!, nav, playback.Current?.Channel?.Id, DateTimeOffset.Now)),
                    "reminder" when o.Params is Model.Reminder r => new ReminderCard(_ctx, r),
                    "code" => codeEntry = new CodeEntry(() => router.CodeRequest, router.SubmitCodeAsync, _ctx.StopPlaying),
                    "itemactions-upnext" when o.Params is Model.HomeCard upNext => new ItemActions(_ctx, upNext, id => GuideScreen.OpenSchedule(_shell!, nav, id, DateTimeOffset.Now), fromUpNext: true),
                    ItemActions.ProviderOverlay when o.Params is ProviderItem item && Model.Providers.ByKey(item.ProviderKey) is { } space =>
                        new ItemActions(_ctx, item.Card, id => GuideScreen.OpenSchedule(_shell!, nav, id, DateTimeOffset.Now), fromUpNext: item.FromUpNext, inside: space),
                    "itemactions" when o.Params is Model.HomeCard card => new ItemActions(_ctx, card, id => GuideScreen.OpenSchedule(_shell!, nav, id, DateTimeOffset.Now)),
                    "upnext" when o.Params is Model.HomeCard next => new UpNextCard(_ctx, timers, next),
                    _ when o.Params is ChoiceList list => new ChoiceSheet(_ctx, list),
                    _ => new EmptyScreen(),
                },
                VideoAction: videoActions.OnAction,
                BackToVideoLabel: () => playback.Current?.Title ?? "what's playing",
                ChannelNumber: _ctx.TryEnterChannelNumber));
            _ctx.Toast = _shell.Toast;
            _ctx.FlashBackChip = _shell.FlashBackChip;
            _shell.Stage.Children.Insert(0, ident); // over the picture, under everything else
            // Radio has no picture: the channel's logo and what's on fill the screen instead (under the ident and every screen).
            var radio = new RadioCard();
            radio.RenderTransformOrigin = new RelativePoint(0, 0, RelativeUnit.Relative);
            Shell.Motion.Animate(radio, Shell.Motion.Med);
            _shell.Stage.Children.Insert(0, radio);
            // On the Sonos: "Playing on Sonos", and the hint offers the way back; on the TV it offers the Sonos when it can.
            void RefreshRadio() => radio.Update(
                playback.Current is { Kind: "live", Channel: { } rc } && playback.IsAudioOnly && !playback.IsLoading && playback.Failure == null ? rc : null,
                _ctx.Programme, DateTimeOffset.Now, playback.StreamTitle,
                playingOn: playback.Output == AudioOutput.Sonos ? SonosWords.Name : null,
                hint: playback.CanListenOnTv ? SonosWords.PlayOnTv : playback.CanListenOnSonos ? SonosWords.PlayOnSonos : null,
                playing: !playback.IsPaused, connecting: playback.SonosConnecting,
                // Under every screen: it only animates while it can be seen (and something plays, not a let-go stream).
                seen: nav.State.AtVideo && nav.State.Overlay == null && !playback.Released);
            nav.Changed += RefreshRadio;
            playback.Notice += m => _ctx.Toast(m);
            // A pause-mute outlives a restart on file, so a speaker Baird left paused is stopped and unmuted once it's found again.
            playback.PauseMemory = new Baird.Services.Sonos.SonosPauseFile();
            // The Sonos, looked for in the background (never holding up startup) until found, and again when a radio station starts:
            // until then no Sonos options show.
            var sonosFinder = new SonosFinder(
                () =>
                {
                    // The look runs on the pool; its answer comes back on the UI thread (the finder's timers are the dispatcher's).
                    var answer = new System.Threading.Tasks.TaskCompletionSource<Baird.Services.Sonos.ISonosSpeaker?>();
                    _ = System.Threading.Tasks.Task.Run(() => Baird.Services.Sonos.SonosDiscovery.FindAsync(config["SONOS_HOST"], TimeSpan.FromSeconds(3)))
                        .ContinueWith(t => Dispatcher.UIThread.Post(() => answer.SetResult(t.IsCompletedSuccessfully ? t.Result : null)));
                    return answer.Task;
                },
                timers, () => DateTimeOffset.UtcNow, speaker => Dispatcher.UIThread.Post(() => playback.Speaker = speaker), Console.WriteLine);
            playback.Loaded += () => { if (playback.IsAudioOnly && playback.Speaker == null) sonosFinder.Nudge(); };
            sonosFinder.Start();
            var promptText = new TextBlock { FontSize = 28, FontWeight = FontWeight.SemiBold, Foreground = Baird.NewUi.Theme.T.FocusInk };
            var prompt = new Border
            {
                Background = Baird.NewUi.Theme.T.FocusFill,
                CornerRadius = new CornerRadius(999),
                Padding = new Thickness(30, 14),
                Opacity = 0,
                IsHitTestVisible = false,
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 96, 120),
                Child = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 14, Children = { promptText, new TextBlock { Text = "OK", FontSize = 22, Foreground = Baird.NewUi.Theme.T.FocusInk, Opacity = 0.6, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center } } },
            };
            Shell.Motion.Animate(prompt, Baird.NewUi.Theme.T.Fast);
            _shell.Stage.Children.Insert(1, prompt);
            // Live TV, last 5 minutes of a programme: a corner card with what's next (OK keeps watching; ▴ ▾ find something else).
            var upNextText = new TextBlock { FontSize = 24, Foreground = Baird.NewUi.Theme.T.Text, TextWrapping = TextWrapping.Wrap, MaxWidth = 560 };
            var upNextCard = new Border
            {
                Background = Baird.NewUi.Theme.T.Glass,
                CornerRadius = new CornerRadius(20),
                Padding = new Thickness(28, 20),
                Opacity = 0,
                IsHitTestVisible = false,
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top,
                Margin = new Thickness(0, 64, 96, 0),
                Child = upNextText,
            };
            Shell.Motion.Animate(upNextCard, Baird.NewUi.Theme.T.Med);
            _shell.Stage.Children.Insert(2, upNextCard);
            var liveUpNext = new LiveUpNext();
            var nearEnd = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
            nearEnd.Tick += async (_, _) =>
            {
                // Keep "what's on" current as programmes change while a channel plays.
                if (playback.Current is { Kind: "live", Channel: { } live } && (_ctx.Programme == null || DateTimeOffset.Now >= _ctx.Programme.End))
                {
                    var fresh = await home.CurrentProgrammeAsync(live.Id);
                    if (playback.Current?.Channel?.Id == live.Id) _ctx.Programme = fresh;
                }
                RefreshRadio();
                var prog = _ctx.Programme;
                if (playback.Current is not { Kind: "live", Channel: { } ch } || !nav.State.AtVideo || nav.State.Overlay != null || !liveUpNext.ShouldShow(prog, DateTimeOffset.Now))
                {
                    if (upNextCard.Opacity > 0 && (prog == null || DateTimeOffset.Now >= prog.End || !nav.State.AtVideo)) upNextCard.Opacity = 0;
                    return;
                }
                if (upNextCard.Opacity > 0) return;
                var next = await home.NextProgrammeAsync(ch.Id, DateTimeOffset.Now);
                if (next == null || prog == null) return;
                var after = await home.NextProgrammeAsync(ch.Id, next.Start);
                upNextText.Inlines = LiveUpNext.Inlines(ch, prog, next, after, DateTimeOffset.Now);
                upNextCard.Opacity = 1;
                liveUpNext.Dismiss(prog);
                DispatcherTimer.RunOnce(() => upNextCard.Opacity = 0, TimeSpan.FromSeconds(20));
            };
            nearEnd.Start();
            new ReminderClock(_ctx.Reminders, nav, timers).Start(); // a minute before a reminder: the card, over whatever is showing
            _shell.Children.Add(_intro!);       // the start-up animation, over everything until it's done
            var stillWatching = new StillWatchingPrompt();
            _shell.Children.Add(stillWatching.View);   // "Still watching?", under only the screensaver
            _shell.Children.Add(saver.View); // over everything, at native resolution
            ApplyScale(scale);

            // Questions a browser service puts on the video: a prompt ("Skip intro") or a code it sent the viewer.
            router.QuestionChanged += (_, _) => Dispatcher.UIThread.Post(() =>
            {
                promptText.Text = router.PromptText ?? "";
                prompt.Opacity = router.PromptText != null && nav.State.AtVideo ? 1 : 0;
                if (router.CodeRequest != null)
                {
                    ident.Hide();
                    if (nav.State.Overlay?.Name != "code") nav.OpenOverlay(new OverlayRef("code"));
                    else codeEntry?.Refresh();
                }
                else if (nav.State.Overlay?.Name == "code") nav.CloseOverlay();
            });
            Model.HomeCard? starting = null;
            router.StatusChanged += (_, _) => Dispatcher.UIThread.Post(() =>
            {
                if (playback.IsLoading && playback.Current is { Kind: "vod" } cur && router.ActiveBrowser != null && router.StatusText is { Length: > 0 } st)
                    ident.ShowStatus(starting?.Id == cur.ItemId ? starting : null, cur.Title, st);
            });
            // Anything on demand says what's loading (the show's name for an episode) until its picture arrives.
            _ctx.Starting += card =>
            {
                starting = card;
                var b = router.BrowserFor(card.StreamUrl);
                ident.ShowStatus(card, card.Label, b == null ? "Loading…" : router.StatusText is { Length: > 0 } st ? st : $"Starting {b.Name}…");
            };

            _ctx.Tuning += async ch =>
            {
                _ctx.Programme = null;
                try
                {
                    var prog = await home.CurrentProgrammeAsync(ch.Id);
                    if (playback.Current?.Channel?.Id != ch.Id) return;
                    _ctx.Programme = prog;
                    RefreshRadio();
                    if (prog != null && ident.Showing) ident.ShowProgramme(prog);
                }
                catch (Exception ex) { Console.WriteLine($"[NewUi] What's on {ch.Name} failed: {ex.Message}"); }
            };
            // The picture dims only once the stream really changes (not while you flick past), and never under the channel strip.
            playback.Started += () =>
            {
                if (playback.Current is { Kind: "live", Channel: { } ch } && nav.State.AtVideo && nav.State.Overlay == null) ident.Show(ch, _ctx.Programme);
            };
            playback.Loaded += ident.Loaded;
            // Leaving the picture for any menu pauses it and, a few seconds on, lets the stream go (tuner and decoder free);
            // coming back picks it up (live jumps to now; anything else resumes where it was).
            nav.Changed += () =>
            {
                var st = nav.State;
                if (st.Video == null) return;
                if (st.AtVideo && st.Pages.Count == 0) playback.Unpark(); else playback.Park();
            };
            nav.Changed += () =>
            {
                if (nav.State.Overlay != null) upNextCard.Opacity = 0;
                if (nav.State.Overlay != null || !nav.State.AtVideo) ident.Hide();
                // The channel strip went while the channel is still tuning: say so (the strip said "tuning…").
                else if (playback.Current is { Kind: "live", Channel: { } tuning } && playback.IsLoading && playback.Failure == null && !ident.Showing)
                    ident.Show(tuning, _ctx.Programme);
                if (!nav.State.AtVideo) prompt.Opacity = 0;
            };
            // The guide's preview: the one video surface is scaled into the preview's frame (a transform; it is never
            // re-parented, as mpv dies with its GL context) and back to full screen when the guide goes.
            surface.RenderTransformOrigin = new RelativePoint(0, 0, RelativeUnit.Relative);
            Shell.Motion.Animate(surface, Shell.Motion.Med);
            void FrameVideo()
            {
                var frame = GuideScreen.ShowsPreview(nav.State, playback.Current != null && !playback.Released) && !surface.ShowingBrowser;
                var r = GuideHeader.PreviewRect;
                var tl = frame ? _shell.Stage.TranslatePoint(r.TopLeft, surface) : null;
                var br = frame ? _shell.Stage.TranslatePoint(r.BottomRight, surface) : null;
                surface.RenderTransform = tl is { } a && br is { } b && surface.Bounds.Width > 0
                    ? GuideScreen.PreviewTransform(new Rect(a, b), surface.Bounds.Size)
                    : Shell.Motion.None;
                // The radio card fills the Stage, so the preview frame (in Stage coordinates) is its target as it stands.
                radio.SetCompact(frame);
                radio.RenderTransform = frame && radio.Bounds.Width > 0
                    ? GuideScreen.PreviewTransform(r, radio.Bounds.Size)
                    : Shell.Motion.None;
            }
            nav.Changed += FrameVideo;
            playback.Changed += FrameVideo;
            playback.Changed += () =>
            {
                RefreshRadio();
                surface.HasVideo = playback.Current != null;
                // A browser service plays in the window behind Baird: let it show through once it's playing.
                var browser = router.ActiveBrowser != null && playback.Current != null && !playback.IsLoading && playback.Failure == null;
                surface.ShowingBrowser = browser;
                if (TopLevel.GetTopLevel(this) is Window w) w.Background = browser ? Brushes.Transparent : Brushes.Black;
                surface.RequestNextFrameRendering();
                if (playback.Failure is { } why && playback.Current is { } cur)
                {
                    if (nav.State.AtVideo && router.FailureAction is { } fix) ident.ShowFailure(cur.Title, $"{why}\nPress OK to {fix}.");
                    else if (nav.State.AtVideo && router.ActiveBrowser != null) ident.ShowFailure(cur.Title, why);
                    else { ident.Hide(); _shell.Toast(why); }
                }
            };
            playback.Ended += () =>
            {
                // The end of an episode: offer the next one (the card plays it by itself after a countdown).
                var upNext = playback.Current is { Kind: "vod" } ? _ctx.NextEpisode() : null;
                Console.WriteLine($"[NewUi] '{playback.Current?.Title}' ended: {(upNext != null ? "offering the next episode" : "stopping, back to the menus")}.");
                if (upNext is { } next)
                {
                    nav.OpenOverlay(new OverlayRef("upnext", next));
                    return;
                }
                _ctx.StopPlaying();
                surface.HasVideo = false;
                surface.RequestNextFrameRendering();
            };

            // Motion budget measurement: BAIRD_AV_LOG=true logs dropped frames every 5 s with what's on screen.
            if (bool.TryParse(config["BAIRD_AV_LOG"], out var avLog) && avLog)
            {
                long? lastVo = null, lastDec = null;
                var av = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
                av.Tick += async (_, _) =>
                {
                    if (playback.Current == null || router.ActiveBrowser != null) { lastVo = lastDec = null; return; }
                    var st = await mpv.SampleAvStatsAsync();
                    if (st == null) return;
                    var where = nav.State.Overlay?.Name ?? (nav.State.Pages.Count > 0 ? nav.State.Pages[^1].Name : nav.State.AtVideo ? "video" : nav.State.Place.ToString());
                    Console.WriteLine($"[AvLog] screen={where} vo_drops={st.VoDrops - (lastVo ?? st.VoDrops)} dec_drops={st.DecoderDrops - (lastDec ?? st.DecoderDrops)} total_vo={st.VoDrops} fps={st.EstimatedVideoFps:0.0}");
                    lastVo = st.VoDrops; lastDec = st.DecoderDrops;
                };
                av.Start();
            }
            // Freeze diagnostics: a watchdog notices the UI thread not answering and writes ~/.baird/freezes/freeze-*.txt.
            var crumbs = Diagnostics.Breadcrumbs.Shared;
            nav.Changed += () => crumbs.Add($"screen {DescribeScreen()}{(nav.State.Video != null ? " (video behind)" : "")}");
            playback.Loaded += () => crumbs.Add($"playing {playback.Current?.Title}");
            playback.Ended += () => crumbs.Add($"ended {playback.Current?.Title}");
            playback.Changed += () => { if (playback.Failure is { } f) crumbs.Add($"playback failed: {f}"); };
            new Diagnostics.FreezeWatchdog(a => Dispatcher.UIThread.Post(a, DispatcherPriority.Send), () => DateTime.Now, Diagnostics.FreezeWatchdog.DefaultDir, crumbs,
                () => $"screen {DescribeScreen()}; playing {(playback.Current is { } c ? $"{c.Kind} '{c.Title}'{(playback.IsLoading ? " (loading)" : "")}{(playback.IsPaused ? " (paused)" : "")} via {(router.ActiveBrowser?.Name ?? "mpv")}" : "nothing")}; " +
                      $"intro {(_intro != null ? "showing" : "done")}; screensaver {(saver.IsActive ? "on" : "off")}").Start();
            Diagnostics.ResourceRecorder.ForThisProcess().Start();   // ~/.baird/resources.log, a line a minute
            // Memory guard: if Baird's memory has grown past the limit while nobody is watching, restart it (systemd brings it back).
            var lastInput = DateTime.Now;
            crumbs.Added += line => { if (line.Contains("  key ", StringComparison.Ordinal)) lastInput = DateTime.Now; };
            var guard = new Diagnostics.MemoryGuard(
                () => Diagnostics.Proc.KeyValues(Diagnostics.Proc.Read("/proc/self/status")).GetValueOrDefault("RssAnon"),
                () => playback.Current != null, () => lastInput, () => DateTime.Now, () => AppRestarter.ForThisProcess().Restart());
            new Avalonia.Threading.DispatcherTimer(TimeSpan.FromMinutes(1), DispatcherPriority.Background, (_, _) => guard.Check()).Start();
            if (bool.TryParse(config["BAIRD_FPS_PROBE"], out var fpsProbe) && fpsProbe)
                AttachedToVisualTree += (_, e) => Diagnostics.FrameProbe.ForResourcesLog(TopLevel.GetTopLevel(this)!, crumbs).Start();   // opt-in: UI fps every 5 s with the keys/screens and busiest threads, once on screen
            // BAIRD_QUEUE_OVERLAY=true: background jobs waiting or running. "media": titles' details, art and seasons, with what Seerr,
            // Jellyfin and iPlayer say of them (one job per title); "availability": the browser services' searches and listings.
            if (queueOverlay) _shell!.ShowDebug(() => $"media {_ctx.Work?.Pending ?? 0} · availability {_ctx.WorkCostly?.Pending ?? 0}");
            _cec = services.Cec;
            _browser = services.Browser;
            _life = new TvLifecycle(services.Cec, new PlaybackPausable(playback), saver, timers, () => DateTime.UtcNow, a => Dispatcher.UIThread.Post(a),
                inputLock: bool.TryParse(config["BAIRD_ENABLE_INPUT_LOCK"], out var lockOn) && lockOn, stillWatching, new FileIdleState(),
                sonos: () => playback.Output == AudioOutput.Sonos ? playback : null);
            // While the radio is on the Sonos, ask it every 5 s whether it still plays what Baird gave it (its app or buttons may have stopped it).
            var sonosWatch = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            sonosWatch.Tick += (_, _) => _ = playback.CheckSonosAsync();
            playback.Changed += () => { if (playback.Output == AudioOutput.Sonos) sonosWatch.Start(); else sonosWatch.Stop(); };
            _ = System.Threading.Tasks.Task.Run(() => services.Screensaver.InitializeAsync());
            _life.MenuIdleAfter = TimeSpan.FromMinutes(_saverMinutes);
            _life.Start();

            // Voice: the remote's voice key and, with Baird:Voice = on, the wake word. Both use one speech model and one "play X".
            if (voiceKey != Key.None || wakeOn)
            {
                void OpenSearch(string text)
                {
                    _shell.ShowPlace(Place.Search); // already on Search: stay put (no re-entry, focus kept)
                    if (_shell.PlaceScreen(Place.Search) is SearchScreen search) search.SetQuery(text);
                }
                void Wake() => _life.HandleInput(RemoteInput.Other); // so what was asked for can be seen
                var speech = new WhisperSpeechToTextService(config, WhisperSpeechToTextService.ThreadsFrom(config["Baird:VoiceThreads"]));
                // Baird:VoiceKeepRecordings=on keeps each request's audio and what was heard, to compare recognisers on real use.
                if (string.Equals(config["Baird:VoiceKeepRecordings"], "on", StringComparison.OrdinalIgnoreCase))
                    speech.Samples = new VoiceSamples(VoiceSamples.DefaultDir);
                speech.Recognised += _voiceLog.Recognised; // for the Voice monitor, with or without a server
                // Baird:VoiceServer: the voice server, a speech service asked first; the Pi's Whisper takes over when it can't answer.
                if (RemoteSpeechToText.ServerFrom(config["Baird:VoiceServer"]) is { } server)
                {
                    var model = config["Baird:VoiceServerModel"]?.Trim();
                    speech.Remote = new RemoteSpeechToText(new HttpClient(), server,
                        string.IsNullOrEmpty(model) ? RemoteSpeechToText.DefaultModel : model, RemoteSpeechToText.DefaultTimeout);
                    var wakePhrase = VoicePrompt.WakePhrase(WakeWordName(config));
                    speech.Prompt = () => VoicePrompt.Build(wakePhrase, VoiceTitles(), VoicePrompt.ServerMaxChars);
                }
                var voicePlay = new VoicePlay(
                    q => _ctx.Search.SearchAsync(q, _ctx.Channels, DateTimeOffset.Now),
                    title => _ctx.Shows!.DetailsAsync(title),
                    new ShellPhonePlayer(_ctx, () => _life.HandleInput(RemoteInput.Other), run => Dispatcher.UIThread.Post(() => _ = run())),
                    () => DateTimeOffset.Now,
                    title => { Wake(); _ctx.OpenShow(title); },
                    text => { Wake(); OpenSearch(text); },
                    Say);
                Task Play(string query) => VoiceActAsync(() => voicePlay.PlayAsync(query));
                Task Power(bool on) => _life.PowerAsync(on);
                // One hint between the voice key and the wake word; each request holds its own place on it.
                var voiceHint = new VoiceHint(_shell.Hint);
                if (voiceKey != Key.None)
                    _voice = new VoiceSearch(speech, OpenSearch, Play, Power, _shell.Toast, voiceHint, _voiceLog);
                if (wakeOn)
                    _voiceSocket = StartWakeWord(config, speech, playback, voiceHint, Play, Power, text => { Wake(); OpenSearch(text); });
            }

            if (phonesOn)
            {
                // The phone remote: its sockets live with the server; what they drive is attached once Baird is on screen.
                // The phone app: search, show pages, play and actions over the same sockets, answered from the TV's own adapters and rules.
                var refs = new PhoneRefs();
                var phonePlayer = new ShellPhonePlayer(_ctx, () => _life.HandleInput(RemoteInput.Other), run => Dispatcher.UIThread.Post(() => _ = run()));
                // Now playing: what plays and what the TV already holds around it (never fetched); mpv can change audio track, a browser service can't.
                var nowPlaying = new ShellNowPlaying(_ctx, () => router.ActiveBrowser == null, () => guideData.Held);
                // Its Home, Guide and Settings tabs: Home's rows as the TV's Home holds them, the guide as the TV's guide loads it, Settings' shared rows;
                // and a service's space, from the TV's own provider rows (the same caches: no calls the TV's space wouldn't make).
                var browse = new PhoneBrowse(
                    HomeRows: () => Dispatcher.UIThread.InvokeAsync(() => (IReadOnlyList<(string Title, IReadOnlyList<Model.HomeCard> Cards)>)
                        ((_shell?.PlaceScreen(Place.Home) as HomeScreen)?.CurrentRows().Select(r => (r.Title, r.Cards)).ToList()
                         ?? new List<(string, IReadOnlyList<Model.HomeCard>)>())).GetTask(),
                    Guide: guideData.LoadAsync,
                    Settings: () => settings.Value,
                    OnUi: work => Dispatcher.UIThread.InvokeAsync(work).GetTask(),
                    SpaceRows: _ctx.Providers is { } providers ? providers.RowsAsync : null);
                var accounts = new PhoneAccounts(services.Netflix, services.Disney, services.Itvx, services.Channel4, services.Jellyfin)
                {
                    SecureOrigin = CastServer.PhoneOrigin(Environment.GetEnvironmentVariable("BAIRD_PHONE_HTTPS_HOST"))
                };
                var phoneApp = new PhoneApp(_ctx.Search, _ctx.Shows, _ctx.Deleter, () => _ctx.Channels, _ctx.Now, phonePlayer, refs, nowPlaying, browse, accounts);
                _phoneNowPlaying = (nowPlaying, phoneApp);
                // Its artwork comes from (and goes into) the TV's own disk cache: the one store over that folder.
                var phoneArt = Controls.BoundedImageLoader.Current?.Disk is { } disk ? new PhoneArt(disk, PhoneArt.HttpFetchAsync, refs) : null;
                // Called on the phone's reading thread, in order: never block it.
                _remoteHub = new RemoteHub(cmd => _phoneRemote?.Handle(cmd), (link, r) => _ = phoneApp.HandleAsync(link, r));
                pairings.Forgotten += _remoteHub.CloseAll;
                _phones = new CastServer(new CastApi(pairings, link => PlayFromPhoneAsync(link, router), CastApi.FindShortcut, () => config["Baird:ShortcutLink"], _remoteHub,
                    phoneArt != null ? phoneArt.GetAsync : null, PhoneProviderAssets.Read), phonePort)
                {
                    SecureOrigin = accounts.SecureOrigin,
                    Channel4Session = accounts.RunChannel4Async
                };
                _phones.Start();
            }

            Content = _shell;
            _holdTick.Tick += (_, _) => { if (_hold.Tick() is { } held) Dispatch(held, false); };
        }

        /// <summary>Listens for the baird-wake service on ~/.baird/voice.sock; its recordings are in ~/.baird/voice/.</summary>
        private VoiceSocket StartWakeWord(IConfiguration config, WhisperSpeechToTextService speech, PlaybackController playback,
            VoiceHint voiceHint, Func<string, Task> play, Func<bool, Task> power, Action<string> openSearch)
        {
            var percent = int.TryParse(config["Baird:VoiceDuckPercent"], out var p) && p is >= 0 and <= 100 ? p : 25;
            var duck = new VoiceDuck(() => playback.Output == AudioOutput.Sonos, playback.ChangeSonosVolumeAsync,
                command => VoiceDuck.RunCommandAsync(command, TimeSpan.FromSeconds(3)), percent);
            var session = new WakeSession(duck,
                async path =>
                {
                    try { return await speech.TranscribeFileAsync(path); }
                    finally
                    {
                        try { File.Delete(path); }
                        catch (Exception ex) { Console.WriteLine($"[Voice] Couldn't delete {path}: {ex.Message}"); }
                    }
                },
                play,
                text => _ = VoiceActAsync(() => { openSearch(text); return Task.CompletedTask; }),
                power,
                text => _ = VoiceOnUiAsync(() => { _shell.Toast(text); return Task.CompletedTask; }),
                voiceHint,
                // The service records for up to WakeMaxSeconds; transcribing it needs a while more.
                TimeSpan.FromSeconds((double.TryParse(config["Baird:WakeMaxSeconds"], NumberStyles.Float, CultureInfo.InvariantCulture,
                    out var max) && max is > 0 and <= 600 ? max : 6) + 7),
                _voiceLog);
            var baird = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".baird");
            // The session lives on the UI thread. Only the wake is waited for: a slow transcription must not hold up the socket.
            var socket = new VoiceSocket(Path.Combine(baird, "voice.sock"), Path.Combine(baird, "voice"),
                woke: async () =>
                {
                    var taken = true;
                    await VoiceOnUiAsync(async () => taken = await session.WokeAsync());
                    return taken;
                },
                heard: path => { Dispatcher.UIThread.Post(() => _ = session.HeardAsync(path)); return Task.CompletedTask; },
                nothing: () => { Dispatcher.UIThread.Post(() => _ = session.NothingAsync()); return Task.CompletedTask; });
            socket.Start();
            return socket;
        }

        /// <summary>
        /// Names likely to be asked for, likeliest first, from what is already loaded: Continue watching, the first channels,
        /// what's trending on the providers, then the other channels.
        /// </summary>
        private IEnumerable<string> VoiceTitles()
        {
            const int FirstChannels = 20; // the main channels; there are far too many to list them all first
            var channels = _ctx.Channels.Select(c => c.Name).ToList();
            return (_ctx.Home.LastUpNext ?? Array.Empty<Model.HomeCard>()).Select(c => c.Channel?.Name ?? c.Heading)
                .Concat(channels.Take(FirstChannels))
                .Concat(_ctx.Home.HeldTrendingTitles())
                .Concat(channels.Skip(FirstChannels));
        }

        /// <summary>Plays or searches for what was asked, saying so on screen if that fails.</summary>
        private Task VoiceActAsync(Func<Task> work) => VoiceOnUiAsync(async () =>
        {
            try { await work(); }
            catch
            {
                Say("Sorry, something went wrong.");
                throw;
            }
        });

        /// <summary>Shows how something asked for out loud turned out, and logs it for the Voice monitor.</summary>
        private void Say(string message)
        {
            _voiceLog.Add(message);
            _shell.Toast(message);
        }

        /// <summary>The wake word the service listens for (a model file goes by its name).</summary>
        internal static string WakeWordName(IConfiguration config)
        {
            var model = config["Baird:WakeModel"]?.Trim();
            if (string.IsNullOrEmpty(model)) return "hey_holly";
            return model.EndsWith(".onnx", StringComparison.OrdinalIgnoreCase) || model.EndsWith(".tflite", StringComparison.OrdinalIgnoreCase)
                ? Path.GetFileNameWithoutExtension(model) : model;
        }

        /// <summary>Runs voice work on the UI thread; a failure is logged, not thrown.</summary>
        private static Task VoiceOnUiAsync(Func<Task> work) => Dispatcher.UIThread.InvokeAsync(async () =>
        {
            try { await work(); }
            catch (Exception ex) { Console.WriteLine($"[Voice] Failed: {ex}"); }
        });

        public const string PhoneItemPrefix = "phone:";
        private const string PhonesPageName = "phones";
        private const string VoiceMonitorPageName = "voice";
        private CastServer? _phones; // lives as long as Baird does
        private RemoteHub? _remoteHub; // the phone remote's sockets; lives as long as _phones
        private volatile PhoneRemote? _phoneRemote; // while on screen (keys need the TopLevel); phones' commands before then are dropped
        private (ShellNowPlaying Source, PhoneApp App)? _phoneNowPlaying; // with the phone app: what the pushed state says is playing

        /// <summary>A link shared from a phone: wake the TV, then play it like any card (it replaces what's playing, as casting does).</summary>
        private async System.Threading.Tasks.Task<string> PlayFromPhoneAsync(CastLink link, EngineRouter router)
        {
            var title = await CastTitles.LookupAsync(link);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                _life.HandleInput(RemoteInput.Other); // TV on, Baird's input, screensaver off
                var via = router.BrowserFor(link.PlayUrl) != null ? Model.PlayVia.Browser : Model.PlayVia.Mpv;
                _ctx.PlayItem(new Model.HomeCard(Model.CardKind.Film, PhoneItemPrefix + link.PlayUrl, title, link.Service, null, null, null,
                    link.Service, via, link.PlayUrl, link.Start));
            });
            return $"Playing “{title}” on Baird";
        }

        private void ApplyScale(double scale)
        {
            // Interface size: the UI (not the picture) is laid out on a larger or smaller stage that still fills the screen.
            _shell.SetStageScale(scale);
        }

        /// <summary>
        /// Baird lost the focus. If the hidden browser took it (raised by something else, and not a sign-in page Baird revealed), the
        /// TV would show the browser's idle page with the remote typing into it: put Baird back on top. Checked twice, as the browser's
        /// window can take a moment to become the active one.
        /// </summary>
        private void KeepBrowserBehind() => _ = Task.Run(async () =>
        {
            foreach (var wait in new[] { 400, 1500 })
            {
                await Task.Delay(wait);
                try { if (_browser.ReclaimScreen()) return; }
                catch (Exception ex) { Console.WriteLine($"[Shell] Could not check the browser's window: {ex.Message}"); return; }
            }
        });

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            _intro?.Play(() => { _shell.Children.Remove(_intro); _intro = null; }, (_shell.PlaceScreen(Place.Home) as HomeScreen)?.Ready);
            if (TopLevel.GetTopLevel(this) is Window window) window.Deactivated += (_, _) => KeepBrowserBehind();
            if (TopLevel.GetTopLevel(this) is { } top)
            {
                top.AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
                top.AddHandler(KeyUpEvent, OnKeyUp, RoutingStrategies.Tunnel);
                // Remote-only: no pointer; the air-mouse remote's buttons are OK, Back and Home.
                top.Cursor = new Cursor(StandardCursorType.None);
                top.AddHandler(PointerPressedEvent, OnPointerPressed, RoutingStrategies.Tunnel);
                top.AddHandler(PointerReleasedEvent, OnPointerReleased, RoutingStrategies.Tunnel);
                top.AddHandler(PointerWheelChangedEvent, (_, e) => e.Handled = true, RoutingStrategies.Tunnel);
                // The TV's own remote: keys it passes on over CEC arrive as the same key presses as the USB remote's.
                _tvRemote = new CecRemoteControl(_cec, (key, down) => Dispatcher.UIThread.Post(() => global::Baird.Controls.SyntheticKeyInput.Raise(top, key, down)));
                // A phone used as the remote: the same key presses again, plus typing, seeking and what's playing sent back.
                if (_remoteHub is { } hub)
                {
                    var remote = new PhoneRemote((key, down) => global::Baird.Controls.SyntheticKeyInput.Raise(top, key, down),
                        text => PhoneRemote.TypeFromPhone(_shell, text), () => StateForPhones(),
                        f => PhoneRemote.SeekFromPhone(_ctx, f), a => Dispatcher.UIThread.Post(a),
                        wakeFirst: () => _life.HandleInput(RemoteInput.Other), // as a key would: wakes the TV, honours the input lock
                        controls: _phoneNowPlaying?.Source.Controls);
                    remote.PushTo(hub, _ctx.Playback);
                    if (_phoneNowPlaying is { } np) np.Source.Changed += remote.PushNow;
                    _phoneRemote = remote;
                }
            }
        }

        /// <summary>The state pushed to the phones (UI thread): what the remote shows, and Now playing taken fresh (time left, behind live).</summary>
        private RemoteState StateForPhones()
        {
            var state = PhoneRemote.StateOf(_ctx, _shell.ActiveScreen);
            if (_phoneNowPlaying is not { } np) return state;
            np.Source.Capture();
            return state with { NowPlaying = np.App.NowPlayingOf() };
        }

        /// <summary>What the dispatcher-side sampler last saw; the warm gate reads it from any thread.</summary>
        private sealed class WarmGateInputs
        {
            private volatile bool _playing, _fullScreen;
            private long _drops;
            public bool Playing { get => _playing; set => _playing = value; }
            public bool FullScreen { get => _fullScreen; set => _fullScreen = value; }
            public long Drops { get => Interlocked.Read(ref _drops); set => Interlocked.Exchange(ref _drops, value); }
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            if (TopLevel.GetTopLevel(this) is { } top)
            {
                top.RemoveHandler(KeyDownEvent, OnKeyDown);
                top.RemoveHandler(KeyUpEvent, OnKeyUp);
                top.RemoveHandler(PointerPressedEvent, OnPointerPressed);
                top.RemoveHandler(PointerReleasedEvent, OnPointerReleased);
            }
            _tvRemote?.Dispose();
            _tvRemote = null;
            _phoneRemote?.Dispose();
            _phoneRemote = null;
            _voiceSocket?.Dispose();
            _voiceSocket = null;
            _ctx.Work?.Dispose();
            base.OnDetachedFromVisualTree(e);
        }

        private static RemoteInput TvInputOf(KeyEventArgs e) => e.Key switch
        {
            Key.VolumeUp => RemoteInput.VolumeUp,
            Key.VolumeDown => RemoteInput.VolumeDown,
            Key.VolumeMute => RemoteInput.Mute,
            Key.MediaPlayPause or Key.Play or Key.Pause or Key.Space => RemoteInput.PlayPause,
            // XF86PowerOff has no Avalonia Key (it arrives as Key.None): match the physical key.
            Key.Sleep => RemoteInput.Power,
            _ when e.PhysicalKey is PhysicalKey.Power or PhysicalKey.Sleep => RemoteInput.Power,
            _ => RemoteInput.Other,
        };

        private void OnKeyDown(object? sender, KeyEventArgs e)
        {
            // A key during the start-up animation skips it, and does nothing else.
            if (_intro != null && !_intro.IsFinishing) { _intro.Skip(); e.Handled = true; return; }
            // The voice key: hold to talk, let go to search.
            if (_voice != null && e.Key == _voiceKey) { e.Handled = true; _ = _voice.PressAsync(); return; }
            // TV first: power/volume go to the TV; a key that wakes the screensaver or the TV does nothing else.
            if (_life.HandleInput(TvInputOf(e))) { e.Handled = true; return; }
            // A real keyboard on a text field types (H, G, Space… would otherwise be Home, Guide, pause).
            if (_shell.AcceptsText && InputMap.TryText(e.Key, e.KeyModifiers, e.KeySymbol, out var typed))
            {
                e.Handled = true;
                _shell.TypeText(typed);
                return;
            }
            if (_input.Map(e.Key) is not { } action) return;
            e.Handled = true;
            var repeat = _repeats.Down(e.Key);
            // OK is decided on release: a tap is OK, a hold (500 ms) is "more options".
            if (action == UiAction.Ok) { _hold.Down(); _holdTick.Start(); return; }
            Dispatch(action, repeat);
        }

        private void OnKeyUp(object? sender, KeyEventArgs e)
        {
            if (_voice != null && e.Key == _voiceKey) { e.Handled = true; _ = _voice.ReleaseAsync(); return; }
            _repeats.Up(e.Key);
            if (_input.Map(e.Key) is not { } action) return;
            e.Handled = true;
            if (action == UiAction.Ok)
            {
                _holdTick.Stop();
                if (_hold.Up() is { } ok) Dispatch(ok, false);
            }
        }

        private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
        {
            e.Handled = true;
            var kind = e.GetCurrentPoint(null).Properties.PointerUpdateKind;
            Console.WriteLine($"[NewUi] Remote button: {kind}");
            if (_life.HandleInput(RemoteInput.Other)) return;
            switch (InputMap.MapButton(kind))
            {
                case UiAction.Ok: _hold.Down(); _holdTick.Start(); break; // decided on release, like the OK key
                case { } action: Dispatch(action, false); break;
            }
        }

        private void OnPointerReleased(object? sender, PointerReleasedEventArgs e)
        {
            e.Handled = true;
            if (InputMap.MapButton(e.GetCurrentPoint(null).Properties.PointerUpdateKind) != UiAction.Ok) return;
            _holdTick.Stop();
            if (_hold.Up() is { } ok) Dispatch(ok, false);
        }

        private readonly ToggleGate _toggles = new();

        private string DescribeScreen()
        {
            var st = _ctx.Nav.State;
            return st.Overlay?.Name ?? (st.Pages.Count > 0 ? st.Pages[^1].Name : st.AtVideo ? "video" : st.Place.ToString());
        }

        private void Dispatch(UiAction action, bool repeat)
        {
            if (!_toggles.Pass(action, repeat, DateTime.UtcNow)) return;
            var crumbs = Diagnostics.Breadcrumbs.Shared;
            if (!repeat) crumbs.Add($"key {action}");
            using var _ = crumbs.Doing($"{action}{(repeat ? " (held)" : "")} on {DescribeScreen()}");
            try { _shell.OnAction(action, repeat); }
            catch (Exception ex) { Console.WriteLine($"[NewUi] {action} failed: {ex}"); }
        }
    }

    /// <summary>The playback controller as the TV lifecycle sees it.</summary>
    internal sealed class PlaybackPausable : IPausable
    {
        private readonly PlaybackController _p;
        public PlaybackPausable(PlaybackController p) => _p = p;
        public bool IsPlaying => _p.Current != null && !_p.IsPaused && !_p.IsLoading;
        public bool HasStream => _p.Current != null;
        public void Pause() { if (IsPlaying) _p.TogglePause(); }
        public void Resume() { if (_p.Current != null && _p.IsPaused) _p.TogglePause(); }
    }
}
