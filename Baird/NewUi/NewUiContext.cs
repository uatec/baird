using System;
using System.Collections.Generic;
using System.Linq;
using Baird.NewUi.Adapters;
using Baird.NewUi.Core;
using Baird.NewUi.Model;
using Baird.NewUi.Playback;

namespace Baird.NewUi
{
    /// <summary>What screens share: navigation, playback, data, and the shell's toast and back chip.</summary>
    public sealed class NewUiContext
    {
        public Navigator Nav { get; }
        public PlaybackController Playback { get; }
        public HomeData Home { get; }
        public Func<DateTimeOffset> Now { get; }
        public Action<string> Toast { get; set; } = _ => { };
        public Action<string> FlashBackChip { get; set; } = _ => { };
        /// <summary>Channels in number order (from On now), for Pg± and number entry.</summary>
        public IReadOnlyList<Channel> Channels { get; set; } = Array.Empty<Channel>();
        public event Action<Channel>? Tuning;
        /// <summary>Something Search should say about missing results (e.g. Netflix paused while another service plays), or null.</summary>
        public Func<string?> SearchNote { get; set; } = () => null;
        /// <summary>Up next changed (an item was taken off it): Home refreshes the row.</summary>
        public event Action? UpNextChanged;
        /// <summary>Something was deleted from the server: Home, Search and an open show page read it again.</summary>
        public event Action? LibraryChanged;
        public void RaiseLibraryChanged() => LibraryChanged?.Invoke();
        /// <summary>An episode's series, as a title its page can open (null when it can't be found, or until wired).</summary>
        public Func<HomeCard, System.Threading.Tasks.Task<CatalogueTitle?>>? SeriesOf { get; set; }
        /// <summary>Deleting from the server (null until wired: nothing offers it).</summary>
        public Adapters.Deletion? Deleter { get; set; }
        public void RaiseUpNextChanged() => UpNextChanged?.Invoke();
        /// <summary>The episodes of the show being watched, in order (set by the show page), for "Up next".</summary>
        public IReadOnlyList<HomeCard> Following { get; set; } = Array.Empty<HomeCard>();
        /// <summary>The show those episodes belong to ("Up next in …", "Back to …"), and each episode's title and
        /// "Season 1, episode 2 · 45 min" (a YouTube video: "3 days ago · 12 min") by card id.</summary>
        public string? FollowingShow { get; set; }
        /// <summary>Finds an episode's show and its episodes in order (for Up next when it wasn't started from the show page).</summary>
        public Func<HomeCard, System.Threading.Tasks.Task<(IReadOnlyList<HomeCard> Episodes, string Show)?>>? FindFollowing { get; set; }
        public IReadOnlyDictionary<string, (string Title, string Meta)> FollowingInfo { get; set; } = new Dictionary<string, (string, string)>();
        /// <summary>The show page those episodes came from, when it was one (the phone's Now playing lists the rest of its season).</summary>
        public ShowDetails? FollowingDetails { get; private set; }
        /// <summary>Up next's episodes were found after the episode started (the show is looked for when it wasn't played from its page).</summary>
        public event Action? FollowingFound;
        /// <summary>Settings: play the next episode by itself after a countdown (off: the end card waits for OK).</summary>
        public bool Autoplay { get; set; } = true;
        private async System.Threading.Tasks.Task FindFollowingAsync(HomeCard card)
        {
            try
            {
                if (await FindFollowing!(card) is not { } found || !found.Episodes.Any(c => c.Id == card.Id)) return;
                if (Playback.Current?.ItemId != card.Id) return; // moved on meanwhile
                Following = found.Episodes;
                FollowingDetails = null;
                FollowingShow = found.Show;
                FollowingFound?.Invoke();
            }
            catch (Exception ex) { Console.WriteLine($"[NewUi] Couldn't find {card.Label}'s show: {ex.Message}"); }
        }

        /// <summary>An episode of this show is about to play: its playable episodes, in order, become what Up next offers.</summary>
        public void Follow(ShowDetails details, string show)
        {
            var now = Now();
            var playable = details.Seasons.SelectMany(s => s.Episodes).Where(x => x.State == EpisodeState.Available && x.Source != null).ToList();
            Following = playable.Select(e => ShowActions.EpisodeCard(details, e)).ToList();
            FollowingShow = show;
            FollowingDetails = details;
            FollowingInfo = playable.Zip(Following).GroupBy(x => x.Second.Id).ToDictionary(g => g.Key, g => (EpisodeTitle(g.First().First), EpisodeMeta(g.First().First, now)));
        }

        /// <summary>"The Variant" (the label without its number).</summary>
        private static string EpisodeTitle(Episode e) => e.Label.StartsWith($"{e.Number}. ", StringComparison.Ordinal) ? e.Label[$"{e.Number}. ".Length..] : e.Label;

        /// <summary>"Season 1, episode 2 · 45 min"; a YouTube video, which has no season to speak of, by its age: "3 days ago · 12 min".</summary>
        private static string EpisodeMeta(Episode e, DateTimeOffset now)
        {
            var length = e.Source?.Duration is { TotalMinutes: >= 1 } d ? $" · {d.TotalMinutes:0} min" : "";
            if (e.Source?.Service == Baird.Services.YouTubeService.SourceName)
                return RelativeAge.Of(e.Published, now) is { } age ? age + length : length.TrimStart(' ', '·', ' ');
            return $"Season {e.Season}, episode {e.Number}{length}";
        }

        public HomeCard? NextEpisode()
        {
            var id = Playback.Current?.ItemId;
            var i = Following.ToList().FindIndex(c => c.Id == id);
            return i >= 0 && i + 1 < Following.Count ? Following[i + 1] : null;
        }
        /// <summary>An on-demand item started (the shell shows its loading card).</summary>
        public event Action<HomeCard>? Starting;
        /// <summary>OK on the video answers the service's prompt ("Skip intro") if one is up.</summary>
        /// <summary>Next audio track (mpv); returns a label for it, or null when there's no choice.</summary>
        /// <remarks>Whoever changes track (the info bar, the hold-OK menu, a phone), its label is kept in <see cref="AudioLabel"/>.</remarks>
        public Func<string?> CycleAudio
        {
            get => NextAudioTrack;
            set => _cycleAudio = value;
        }
        private Func<string?> _cycleAudio = () => null;

        private string? NextAudioTrack()
        {
            var label = _cycleAudio();
            if (label != null) AudioLabel = label;
            AudioChanged?.Invoke();
            return label;
        }

        /// <summary>The audio track last chosen for what plays, or null until one is (something new playing forgets it).</summary>
        public string? AudioLabel { get; private set; }
        /// <summary>The audio track was changed (or there was only one): nothing else on the TV says so.</summary>
        public event Action? AudioChanged;
        public Func<bool> TryActivatePrompt { get; set; } = () => false;
        /// <summary>What OK does about the current failure ("sign in to Channel 4"), if anything.</summary>
        public Func<string?> FailureAction { get; set; } = () => null;
        /// <summary>Does it: null when the title can be played again now, else why not.</summary>
        public Func<System.Threading.Tasks.Task<string?>> RunFailureAction { get; set; } = () => System.Threading.Tasks.Task.FromResult<string?>(null);
        /// <summary>What's on the channel being watched (refreshed when tuning), for the ident and the info bar.</summary>
        public Programme? Programme { get; set; }
        /// <summary>One search for everything (null until wired: Search then says so).</summary>
        public CatalogueSearch? Search { get; set; }
        /// <summary>Provider pages' rows (null until wired: a provider page then says it has nothing to show).</summary>
        public ProviderData? Providers { get; set; }
        /// <summary>Plays short sounds (a space's opening); null: openings are silent.</summary>
        public ISoundPlayer? Sounds { get; set; }
        private int _openings;
        /// <summary>A space's opening is playing (until it's gone): the warm gate pauses background work for it. Read from any thread.</summary>
        public bool OpeningPlaying => System.Threading.Volatile.Read(ref _openings) > 0;

        /// <summary>
        /// Marks an opening playing until the returned handle is disposed (once; later disposals do nothing), then nudges the work
        /// queues so what waited goes on at once.
        /// </summary>
        public IDisposable HoldForOpening()
        {
            System.Threading.Interlocked.Increment(ref _openings);
            var released = 0;
            return new Release(() =>
            {
                if (System.Threading.Interlocked.Exchange(ref released, 1) != 0) return;
                System.Threading.Interlocked.Decrement(ref _openings);
                Work?.Nudge();
                WorkCostly?.Nudge();
            });
        }

        private sealed class Release(Action release) : IDisposable { public void Dispose() => release(); }
        /// <summary>Show pages' data and requests (null until wired: series cards then toast).</summary>
        public ShowData? Shows { get; set; }
        /// <summary>A title's details and More like this from Seerr (null until wired: the page shows nothing extra).</summary>
        public AboutData? About { get; set; }
        /// <summary>The queue for background data work (show refreshes; warming later), paced by the warm gate. Null until wired.</summary>
        public Adapters.WorkQueue? Work { get; set; }
        /// <summary>The second lane for background work that drives the browser or yt-dlp, so it never holds up <see cref="Work"/>.</summary>
        public Adapters.WorkQueue? WorkCostly { get; set; }
        /// <summary>Show metadata kept between runs (null until wired). Not used by <see cref="Shows"/> yet.</summary>
        public Adapters.IShowStore? ShowStore { get; set; }
        /// <summary>Warms what each page links to, one hop, through <see cref="Work"/> (null: nothing is warmed).</summary>
        public Warmer? Warm { get; set; }
        public ITimers Timers { get; set; } = new DispatcherTimers();
        /// <summary>The viewer's reminders (in memory unless the composition root gives it a file).</summary>
        public Reminders Reminders { get; set; }

        /// <summary>The guide's layout (Settings and the guide's strip both switch it).</summary>
        public GuideLayout GuideLayout { get; private set; }
        /// <summary>Persists the guide layout (the composition root writes Baird:GuideLayout; tests leave it a no-op).</summary>
        public Action<GuideLayout> SaveGuideLayout { get; set; } = _ => { };
        public event Action? GuideLayoutChanged;

        public void SetGuideLayout(GuideLayout layout, bool save = true)
        {
            if (GuideLayout == layout) return;
            GuideLayout = layout;
            if (save) SaveGuideLayout(layout);
            GuideLayoutChanged?.Invoke();
        }

        /// <summary>How much time the guide shows across (or down) the screen at once (Settings: "Guide shows"); two hours unless set.</summary>
        public TimeSpan GuideSpan { get; private set; } = GuideSpans.Default;
        /// <summary>Persists it (the composition root writes Baird:GuideMinutes; tests leave it a no-op).</summary>
        public Action<TimeSpan> SaveGuideSpan { get; set; } = _ => { };

        public void SetGuideSpan(TimeSpan span, bool save = true)
        {
            span = GuideSpans.Nearest(span);
            if (GuideSpan == span) return;
            GuideSpan = span;
            if (save) SaveGuideSpan(span);
            GuideLayoutChanged?.Invoke();
        }

        public NewUiContext(Navigator nav, PlaybackController playback, HomeData home, Func<DateTimeOffset> now)
        {
            Nav = nav; Playback = playback; Home = home; Now = now;
            Reminders = new Reminders(null, now);
            // The Sonos stopped by itself: nothing plays, so the viewer goes back to where they started (as Stop does), not a black screen.
            playback.StoppedElsewhere += () => { if (Nav.State.AtVideo) Nav.Stop(); };
        }

        private string PlaceLabel() => Nav.State.Pages.Count > 0 ? Nav.State.Pages[^1].Label : Nav.State.Place switch
        {
            Place.LiveTv => "Guide",
            Place.Search => "Search",
            Place.Settings => "Settings",
            _ => "Home",
        };

        private HomeCard? _nowPlaying;

        /// <summary>
        /// What's playing, as a card (badge "playing"), for the front of Home's first row; null when nothing plays. While the sound is
        /// on the Sonos it says "Sonos" (<see cref="HomeCard.PlayingOn"/>).
        /// </summary>
        public HomeCard? NowPlaying
        {
            get
            {
                var cur = Playback.Current;
                if (cur == null || _nowPlaying == null) return null;
                if (cur.Kind == "live" ? _nowPlaying.Channel?.Id != cur.Channel?.Id : _nowPlaying.Id != cur.ItemId) return null;
                var on = Playback.Output == AudioOutput.Sonos ? SonosWords.Name : null;
                if (_nowPlaying.Kind != CardKind.Channel) return on == null ? _nowPlaying : _nowPlaying with { PlayingOn = on };
                return _nowPlaying with { Programme = Programme ?? _nowPlaying.Programme, Sublabel = Programme?.Title ?? _nowPlaying.Sublabel, PlayingOn = on };
            }
        }

        /// <summary>
        /// Hold OK at the video: on a radio station that can go to the Sonos it plays there, on the Sonos it comes back to the TV;
        /// anywhere else it opens the actions panel.
        /// </summary>
        public void HoldOkOnVideo()
        {
            if (Playback.CanListenOnSonos) _ = Playback.ListenOnSonosAsync();
            else if (Playback.CanListenOnTv) Playback.ListenOnTv();
            else Nav.OpenOverlay(new OverlayRef("actions"));
        }

        /// <summary>Starts typing a channel number with this digit (the number panel; it tunes once the number is complete). False when no channels are known yet.</summary>
        public bool TryEnterChannelNumber(int digit)
        {
            if (Channels.Count == 0) return false;
            Nav.OpenOverlay(new OverlayRef("number", digit));
            return true;
        }

        /// <summary>Stop: playing ends and the TV goes back to where the video was started from (the end card's "Back to …", the phone's Stop).</summary>
        public void StopPlaying()
        {
            Playback.Stop();
            Nav.Stop();
        }

        public void PlayLive(Channel channel)
        {
            var cur = Playback.Current;
            if (cur?.Channel?.Id == channel.Id && !Nav.State.AtVideo) { Nav.ToVideo(); return; }
            var from = PlaceLabel();
            Playback.PlayLive(channel);
            AudioLabel = null;
            _nowPlaying = new HomeCard(CardKind.Channel, channel.Id, channel.Label, null, channel.LogoUrl, null, "playing",
                "TV", PlayVia.Mpv, channel.StreamUrl, Channel: channel);
            Tuning?.Invoke(channel);
            Nav.Play(new VideoRef("live", channel.Id), keepOverlay: Nav.State.AtVideo && Nav.State.Overlay != null);
            if (!Nav.State.AtVideo || Nav.State.Overlay == null) FlashBackChip(from);
        }

        public void PlayItem(HomeCard card)
        {
            var cur = Playback.Current;
            if (cur?.ItemId == card.Id && !Nav.State.AtVideo) { Nav.ToVideo(); return; }
            var from = PlaceLabel();
            Playback.PlayItem(card.Id, card.StreamUrl!, card.Resume, card.Label);
            AudioLabel = null;
            _nowPlaying = card.AsEpisodeOfItsShow() with { Badge = "playing", Progress = null };
            if (card.Kind == CardKind.Episode && !Following.Any(c => c.Id == card.Id) && FindFollowing != null) _ = FindFollowingAsync(card);
            Starting?.Invoke(card);
            Nav.Play(new VideoRef("vod", card.Id));
            FlashBackChip(from);
        }

        /// <summary>OK on a card: play what can play; say plainly what will happen for the rest (never a dead end).</summary>
        public void Activate(HomeCard card)
        {
            if (card.Kind == CardKind.Provider) { OpenProvider(card.Id["provider:".Length..], card.Label); return; }
            if (card.Kind == CardKind.Channel && card.Channel != null) { PlayLive(card.Channel); return; }
            if (card.Via != PlayVia.None && card.StreamUrl != null && card.Kind != CardKind.Series) { PlayItem(card); return; }
            if (Shows != null) { OpenShow(ShowData.FromCard(card)); return; }
            Toast($"{card.Label}'s page isn't available.");
        }

        /// <summary>The page route for a streaming service's page (the shell's CreatePage knows it by this name).</summary>
        public const string ProviderPage = Navigator.ProviderPage;
        /// <summary>The page route for search inside a space (Disney+'s SEARCH).</summary>
        public const string ProviderSearchPage = Navigator.ProviderSearchPage;

        public void OpenProvider(string key, string name) => Nav.OpenPage(new PageRef(ProviderPage, key, name));

        /// <summary>A show or film's page: seasons, episodes, where it streams, requests.</summary>
        public void OpenShow(CatalogueTitle title) => Nav.OpenPage(new PageRef("show", title, title.Name));

        /// <summary>The guide, lit on a channel at a time (a programme, so a reminder can be set). Wired by the shell.</summary>
        public Action<string, DateTimeOffset> OpenGuide { get; set; } = (_, _) => { };
        /// <summary>The guide's data (shared with the guide, so a load serves both); null until the shell sets it.</summary>
        public Func<DateTimeOffset, Task<Adapters.GuideModel>>? LoadGuide { get; set; }
        /// <summary>Radio Times' picks for the TV day on these channels (Home's On TV today); null leaves it to the guide alone. Never throws.</summary>
        public Func<IReadOnlyList<Channel>, DateTimeOffset, Task<IReadOnlyList<Adapters.RtPick>>>? EditorsPicks { get; set; }

        /// <summary>The channel <paramref name="step"/> away from what plays; null (with a toast) when what plays isn't in the
        /// channel list (an internet station), so channel up/down doesn't jump to the first TV channel.</summary>
        public Channel? NeighbourChannel(int step)
        {
            if (Channels.Count == 0) return null;
            var i = Channels.ToList().FindIndex(c => c.Id == Playback.Current?.Channel?.Id);
            if (i < 0 && Playback.Current?.Channel != null) { Toast("Internet stations aren't in the channel list"); return null; }
            return Channels[((i < 0 ? 0 : i + step) % Channels.Count + Channels.Count) % Channels.Count];
        }
    }
}
