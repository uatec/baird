using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Transformation;
using Avalonia.Threading;
using Baird.NewUi.Controls;
using Baird.NewUi.Core;
using Baird.NewUi.Model;
using Baird.NewUi.Shell;
using Baird.NewUi.Theme;

namespace Baird.NewUi.Screens
{
    /// <summary>
    /// One page per show or film, wherever it streams (prototype: screens/show.js): backdrop, title, where it's available,
    /// synopsis; buttons (Resume / Next / Play, Request…, Watchlist); for a series, season tabs (moving across them
    /// switches the episodes straight away; each says its state, never a call to action) and the episodes with progress,
    /// watched marks and download percentages. Requests go through one Request… sheet; a missing episode offers its season.
    /// </summary>
    public sealed class ShowPage : IScreen
    {
        private const double EpStep = 384 + 36;
        private const double MoreStep = 216 + 36;
        private const double LowerTop = 640;
        /// <summary>Where the top fade of a lifted page starts and ends (stage pixels): clear of the "Back to …" chip, above the title at rest.</summary>
        public const double TopFadeFrom = 72, TopFadeTo = 100;
        /// <summary>On a film, the gap between the buttons and the More like this row.</summary>
        private const double FilmMoreGap = 56;
        /// <summary>Room left under the lit recommendation (it lifts as it's lit) when the page lifts to show it.</summary>
        private const double MorePad = 40;
        /// <summary>When the lit episode is this close to the end of a season that has more pages, the next page is fetched.</summary>
        private const int LoadAhead = 8;
        private static readonly TimeSpan Poll = TimeSpan.FromSeconds(30);
        /// <summary>
        /// A page still on "–" when its load settled (something didn't answer in time) asks again after this, then twice as long each
        /// time up to <see cref="RejoinMax"/>, for as long as it is open: an answer that comes late still reaches it.
        /// </summary>
        public static readonly TimeSpan RejoinAfter = TimeSpan.FromSeconds(5);
        public static readonly TimeSpan RejoinMax = TimeSpan.FromSeconds(60);

        /// <summary>A button as drawn: <see cref="Kind"/> is what <see cref="Adapters.ShowActions"/> decided it is (set for every button it lists).</summary>
        private sealed record ButtonDef(string Label, string? Icon, bool Primary, Action Run, Adapters.TitleActionKind? Kind = null);
        private enum RowKind { Buttons, Seasons, Episodes, More }

        private readonly NewUiContext _ctx;
        private CatalogueTitle _title;
        /// <summary>
        /// The provider the page was opened inside (<see cref="CatalogueTitle.PreferService"/>), else null: its theme, its copy plays first,
        /// a button that plays from elsewhere says where, no library or download status is shown, and a request is only offered as the
        /// way to get a title nothing can play, or as the alternative to playing it (see the buttons' Inside).
        /// </summary>
        private readonly Provider? _provider;
        private bool _warmed;
        private ShowDetails? _details;
        private readonly Panel _root = new() { Background = Brushes.Black };
        private readonly Panel _art = new();
        private readonly Panel _content = new();
        private readonly StackPanel _body = new() { Width = 1000, Spacing = 0, Margin = new Thickness(T.SafeX, 96, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        private readonly StackPanel _buttonsRow = new() { Orientation = Orientation.Horizontal, Spacing = 18, Margin = new Thickness(0, 30, 0, 0), Height = 76 };
        private readonly StackPanel _lower = new() { Spacing = 24, Margin = new Thickness(0, LowerTop, 0, 0), VerticalAlignment = VerticalAlignment.Top };
        private readonly StackPanel _tabs = new() { Orientation = Orientation.Horizontal, Spacing = TabSpacing, Margin = new Thickness(T.SafeX, 0, 0, 0), Height = 72, HorizontalAlignment = HorizontalAlignment.Left };
        private readonly StackPanel _epTrack = new() { Orientation = Orientation.Horizontal, Spacing = 36, Margin = new Thickness(T.SafeX, 0, 0, 0) };
        private readonly Panel _epPanel = new();
        /// <summary>"More like this": a header over a track of poster cards, the last part of <see cref="_lower"/>.</summary>
        private readonly StackPanel _more = new() { Spacing = 24, IsVisible = false };
        private readonly StackPanel _moreTrack = new() { Orientation = Orientation.Horizontal, Spacing = 36, Margin = new Thickness(T.SafeX, 0, 0, 0) };
        public const string MoreHeader = "More like this";
        /// <summary>Where a provider's icon sits on its show pages: below the shell's clock (46 px down) and debug line (86 px down).</summary>
        private const double IconTop = 132;
        private IReadOnlyList<HomeCard> _moreCards = Array.Empty<HomeCard>();
        private IReadOnlyList<HomeCard>? _moreShown;
        private List<Card> _moreEls = new();
        private double? _moreLift;
        private List<ButtonDef> _buttons = new();
        private List<PillButton> _buttonEls = new();
        private List<SeasonTab> _tabEls = new();
        private List<Card> _epEls = new();
        private List<RowKind> _rows = new() { RowKind.Buttons };
        private (int Row, int Col) _pos;
        /// <summary>The column each row was left on, by what the row is (a row arriving moves the others' numbers, not their memory).</summary>
        private readonly Dictionary<RowKind, int> _memory = new();
        private int _season; // index into Seasons
        private readonly CancellationTokenSource _life = new();
        private IDisposable? _poll;
        private IDisposable? _rejoin;
        private int _rejoined;
        /// <summary>The title as the page was opened with (before what was learnt of it): what a recheck searches for.</summary>
        private readonly CatalogueTitle _opened;
        private readonly Adapters.ShowData? _shows;
        private readonly Action<string, Adapters.ShowData.ShowChange>? _onChanged;
        private bool _reloading, _reloadAgain;
        private bool _moved;
        private string? _focusId; // the episode to land on (from "Open the series" on an episode)
        private bool _loadingMore;
        private (Channel Channel, Programme Programme)? _onTv;
        private string? _failure;
        private Baird.Services.JellyseerrAbout? _about;
        private IReadOnlyList<string> _factLines = Array.Empty<string>();
        /// <summary>Seerr's details, on a film's page only (a series page shows none of them).</summary>
        private Baird.Services.JellyseerrAbout? FilmAbout => _title.Kind == TitleKind.Film ? _about : null;
        private readonly Avalonia.Labs.Lottie.Lottie _spinner = new(new Uri("avares://Baird/")) { RepeatCount = -1, AutoPlay = true, Stretch = Stretch.Uniform, Width = 90, Height = 90, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 24, 0, 0) };
        private bool _spinnerLoaded;
        public const string SpinnerAsset = "avares://Baird/Assets/Lottie/loading-ring.json";
        public const string FailureText = "Couldn't load this page. Press OK to try again.";
        /// <summary>Nothing is known of the show yet and nothing has failed: the page shows its spinner.</summary>
        public bool IsLoading => _details == null && _failure == null && _ctx.Shows != null;
        /// <summary>Set when the page learnt nothing in time: OK tries again.</summary>
        public string? FailureMessage => _failure;
        private bool Checking => _details is { } d && Adapters.ShowActions.Checking(d);

        public Control View => _root;
        public Task Loaded { get; private set; }
        /// <summary>The page of episodes being fetched as the viewer nears the end of a long season (completed when none is).</summary>
        public Task LoadingMore { get; private set; } = Task.CompletedTask;
        public ShowDetails? Details => _details;
        public IReadOnlyList<string> ButtonLabels => _buttons.Select(b => b.Label).ToList();
        public int SeasonIndex => _season;
        /// <summary>
        /// Seerr's details of the title (genres, cast, score, trailer) settled: shown, or not there to show. Never faults. The ask starts
        /// once the title has a Seerr ref (at once for a Seerr card; a library card gains one as the page loads), so this completes when
        /// that ask settles; at once when the page never asks (no Seerr, not a film); when the page's own load answers with no Seerr ref
        /// (nothing to ask about); or when the page closes. A load that times out leaves it waiting: OK's retry may yet find Seerr.
        /// </summary>
        public Task AboutLoaded => _aboutSettled.Task;
        /// <summary>More like this settled: shown, or nothing to show (none, slow, failed or the page closed). Never faults. Starts and
        /// completes as <see cref="AboutLoaded"/> does.</summary>
        public Task MoreLoaded => _moreSettled.Task;
        private readonly TaskCompletionSource _aboutSettled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _moreSettled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool _aboutAsked, _moreAsked;
        /// <summary>The More like this row's cards, by label, in order (empty when there is no row).</summary>
        public IReadOnlyList<string> MoreLikeThis => _moreCards.Select(c => c.Label).ToList();
        /// <summary>A film's facts lines as shown under where it streams (genres, director, cast).</summary>
        public IReadOnlyList<string> FactLines => _factLines;
        public Control? LitElement => _rows[_pos.Row] switch
        {
            RowKind.Buttons => _buttonEls.ElementAtOrDefault(_pos.Col),
            RowKind.Seasons => _tabEls.ElementAtOrDefault(_pos.Col),
            RowKind.Episodes => _epEls.ElementAtOrDefault(_pos.Col),
            _ => _moreEls.ElementAtOrDefault(_pos.Col),
        };

        public ShowPage(NewUiContext ctx, CatalogueTitle title)
        {
            _ctx = ctx; _title = _opened = title; _focusId = title.FocusItemId;
            _provider = Providers.ForService(title.PreferService);
            if (_provider != null) _root.Background = Providers.BackgroundBrush(_provider);
            _onLibraryChanged = () => OnUi(() => { if (!_life.IsCancellationRequested) Loaded = LoadAsync(fresh: true); });
            _ctx.LibraryChanged += _onLibraryChanged; // an episode deleted: its card goes
            // Warming or a background refresh learnt something new of this title: what's on screen catches up.
            _shows = _ctx.Shows;
            if (_shows != null)
            {
                _onChanged = (key, change) => OnUi(() => OnShowChanged(key, change));
                _shows.Changed += _onChanged;
            }
            _root.Children.Add(_art);
            _root.Children.Add(new Border { Background = new LinearGradientBrush { StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative), GradientStops = { new GradientStop(Color.Parse("#F5000000"), 0), new GradientStop(Color.Parse("#C0000000"), 0.45), new GradientStop(Color.Parse("#40000000"), 0.8) } } });
            _root.Children.Add(new Border { Background = new LinearGradientBrush { StartPoint = new RelativePoint(0, 1, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 0, RelativeUnit.Relative), GradientStops = { new GradientStop(Color.Parse("#F0000000"), 0), new GradientStop(Color.Parse("#80000000"), 0.4), new GradientStop(Colors.Transparent, 0.7) } } });
            _content.Children.Add(_body);
            _content.Children.Add(_lower);
            _lower.Children.Add(_tabs);
            _epPanel.Children.Add(_epTrack);
            _lower.Children.Add(_epPanel);
            _more.Children.Add(new TextBlock { Text = MoreHeader, FontSize = T.H3, FontWeight = FontWeight.SemiBold, Foreground = T.Text, Margin = new Thickness(T.SafeX, 0, 0, 0) });
            _more.Children.Add(new Panel { Children = { _moreTrack } });
            _lower.Children.Add(_more);
            Motion.Animate(_content, Motion.Med);
            Motion.Animate(_epTrack, Motion.Med);
            Motion.Animate(_moreTrack, Motion.Med);
            Motion.Animate(_tabs, Motion.Med);
            // The page lifts to keep a lower row on screen: what rises past the top fades out above the shell's "Back to …" chip
            // (44 px down, about 56 px tall) instead of sliding under it. The mask stays put while the content moves beneath it.
            _root.Children.Add(new Panel
            {
                Children = { _content },
                OpacityMask = new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0, TopFadeFrom, RelativeUnit.Absolute),
                    EndPoint = new RelativePoint(0, TopFadeTo, RelativeUnit.Absolute),
                    GradientStops = { new GradientStop(Colors.Transparent, 0), new GradientStop(Colors.Black, 1) },
                },
            });
            if (_provider != null)
            {
                var icon = ProviderIcon.Create(_provider, 72);
                icon.HorizontalAlignment = HorizontalAlignment.Right;
                icon.VerticalAlignment = VerticalAlignment.Top;
                icon.Margin = new Thickness(0, IconTop, T.SafeX, 0); // under the shell's clock and debug line, not over them
                _root.Children.Add(icon);
            }
            SetArt(title.ImageUrl);
            RenderBody();
            Loaded = LoadAsync();
            OnTvLoaded = LoadOnTvAsync();
            AskExtras(settled: false);
        }

        private bool WantsAbout => _ctx.About != null && _title.Kind == TitleKind.Film;
        private bool WantsMore => _ctx.About != null && _title.Kind != TitleKind.Episode;

        /// <summary>
        /// Starts the details and More like this asks, once each, the first time the title has a Seerr ref (a library card learns it
        /// as the page loads). One the page will never make (nothing to ask, or <paramref name="settled"/>: the page's load ended
        /// without a Seerr ref) is marked settled.
        /// </summary>
        private void AskExtras(bool settled)
        {
            Ask(ref _aboutAsked, WantsAbout, _aboutSettled, LoadAboutAsync);
            Ask(ref _moreAsked, WantsMore, _moreSettled, LoadMoreLikeThisAsync);

            void Ask(ref bool asked, bool wanted, TaskCompletionSource done, Func<Task> load)
            {
                if (asked) return;
                if (wanted && _title.Seerr != null && !_life.IsCancellationRequested)
                {
                    asked = true;
                    load().ContinueWith(_ => done.TrySetResult(), TaskScheduler.Default);
                }
                else if (!wanted || settled || _life.IsCancellationRequested) { asked = true; done.TrySetResult(); }
            }
        }

        /// <summary>
        /// Seerr's details of the title, asked alongside the page and never waited on by it: when they come the page gains its facts and
        /// Trailer button. A slow or failed answer shows nothing more. A series shows none of them, so doesn't ask.
        /// </summary>
        private async Task LoadAboutAsync()
        {
            if (_ctx.About is not { } about || _title.Seerr is not { } seerr || _title.Kind != TitleKind.Film) return;
            try
            {
                var a = await about.AboutAsync(seerr, _life.Token);
                if (a == null) return;
                OnUi(() =>
                {
                    if (_life.IsCancellationRequested) return;
                    _about = a;
                    if (_details != null) Rebuild(); else RenderBody();
                });
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Console.WriteLine($"[ShowPage] {_title.Name}'s details failed: {ex.Message}"); }
        }

        /// <summary>
        /// Titles like this one (films and series), asked alongside the page and never waited on by it: when they come the page gains
        /// its More like this row. None, or a slow or failed answer: no row, and nothing said.
        /// </summary>
        private async Task LoadMoreLikeThisAsync()
        {
            if (_ctx.About is not { } about || _title.Seerr is not { } seerr || _title.Kind == TitleKind.Episode) return;
            try
            {
                var cards = await about.MoreLikeThisAsync(seerr, _life.Token);
                if (cards.Count == 0) return;
                OnUi(() =>
                {
                    if (_life.IsCancellationRequested) return;
                    _moreCards = cards;
                    if (_details != null) Rebuild(); // else the page's first answer builds the row
                });
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Console.WriteLine($"[ShowPage] More like {_title.Name} failed: {ex.Message}"); }
        }

        /// <summary>When the title next airs (from the guide), for the "On TV …" button.</summary>
        public Task OnTvLoaded { get; }

        private async Task LoadOnTvAsync()
        {
            if (_ctx.Search == null || _title.Kind == TitleKind.Episode) return;
            try
            {
                var air = await _ctx.Search.NextShowingAsync(_title.Name, _ctx.Channels, _ctx.Now(), _life.Token);
                if (air == null) return;
                OnUi(() => { _onTv = air; if (_details != null) Rebuild(); });
            }
            catch (OperationCanceledException) { }
        }

        private void SetArt(string? url)
        {
            _art.Children.Clear();
            if (string.IsNullOrEmpty(url)) return;
            var img = new Image { Stretch = Stretch.UniformToFill, Opacity = 0, OpacityMask = new LinearGradientBrush { StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative), GradientStops = { new GradientStop(Colors.Black, 0.3), new GradientStop(Colors.Transparent, 0.95) } } };
            _art.Children.Add(img);
            // Prefetched while its card was lit: there at once, no fade.
            if (ImageCache.TryGet(url, out var cached) && cached != null) { img.Source = cached; img.Opacity = 0.75; Motion.Animate(img, T.Slow); return; }
            Motion.Animate(img, T.Slow);
            img.PropertyChanged += (_, e) => { if (e.Property == Image.SourceProperty && img.Source != null) img.Opacity = 0.75; };
            _ = ImageSource.Set(img, url);
        }

        // ------------------------------------------------------------------ data
        /// <remarks>
        /// Once the page has a settled answer, no load takes it back to "–": not a load asked again (news of its title, or still "–"),
        /// whose kept record or fallback answer is still checking, nor a fresh one (a download's refresh, the library changed), whose
        /// search reports "still checking" before the providers answer. Every settled answer has <see cref="ShowDetails.CheckingLibrary"/>
        /// false (a compute ends so; the budget's fallback clears it once anything live was reported), so the only "checking" answers
        /// are early reports or the kept record, never news.
        /// </remarks>
        private async Task LoadAsync(bool fresh = false)
        {
            if (_ctx.Shows == null) return;
            if (fresh && _details == null) OnUi(() => { _failure = null; RenderBody(); });
            bool Backwards(ShowDetails x) => x.CheckingLibrary && _details is { CheckingLibrary: false };
            try
            {
                // What Seerr knows shows at once; each library source that has it fills in as it answers.
                var d = await _ctx.Shows.DetailsAsync(_title, partial => OnUi(() => { if (!Backwards(partial)) Apply(partial); }), _life.Token, fresh);
                OnUi(() =>
                {
                    if (!Backwards(d)) Apply(d);
                    else KeepPolling();
                    AskExtras(settled: true);
                    // Settled still on "–" (the library or Seerr didn't answer within the budget): ask again a few times. The work carries
                    // on past the budget, so a later ask joins it (or starts again when it failed) and the page catches up.
                    _rejoin?.Dispose();
                    _rejoin = null;
                    if (Checking && !_life.IsCancellationRequested)
                    {
                        var gap = TimeSpan.FromTicks(Math.Min(RejoinMax.Ticks, RejoinAfter.Ticks << Math.Min(_rejoined, 8)));
                        _rejoin = _ctx.Timers.After(gap, () => { _rejoin = null; _rejoined++; Loaded = LoadAsync(); });
                    }
                    // Loaded: warm its seasons (the opening one first) and the pages beside it, once; and recheck, behind what it shows,
                    // whatever it showed that was learnt over a minute ago (what lands reaches the page through ShowData.Changed).
                    if (_warmed || _life.IsCancellationRequested) return;
                    _warmed = true;
                    _ctx.Warm?.ShowPageOpened(d);
                    var opened = _opened with { Seerr = _opened.Seerr ?? d.Title.Seerr };
                    _ = Task.Run(() => _ctx.Shows!.RevalidateAsync(opened, _life.Token));
                });
            }
            catch (OperationCanceledException) { }
            catch (Adapters.ShowLoadTimeoutException)
            {
                // Nothing at all in time: say so, and let OK try again (what's already on the page stays if there is any).
                // (The extras aren't given up on: OK's retry may yet bring a Seerr ref.)
                OnUi(() => { if (_details != null) { KeepPolling(); return; } _failure = FailureText; RenderBody(); });
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ShowPage] {_title.Name} failed to load: {ex.Message}");
                OnUi(() => { _details = new ShowDetails(_title, Array.Empty<Season>()); Rebuild(); AskExtras(settled: true); });
            }
        }

        /// <summary>
        /// Names kept for a season of this title: filled in from the store (no network). Availability refreshed: asked again (the shared
        /// answer was dropped), at most one ask at a time, and one more after it when more news arrived meanwhile.
        /// </summary>
        private void OnShowChanged(string key, Adapters.ShowData.ShowChange change)
        {
            if (_life.IsCancellationRequested || _shows == null || key != _title.Key || _details == null) return;
            if (change == Adapters.ShowData.ShowChange.Names)
            {
                var filled = _shows.WithKeptNames(_details);
                if (!ReferenceEquals(filled, _details)) Apply(filled);
                return;
            }
            Reload();
        }

        /// <summary>How many times this page asked again after news of its title (tests).</summary>
        public int Reloads { get; private set; }

        private void Reload()
        {
            if (_reloading) { _reloadAgain = true; return; }
            _reloading = true;
            Reloads++;
            Loaded = ReloadAsync();
        }

        private async Task ReloadAsync()
        {
            try { await LoadAsync(); }
            finally
            {
                OnUi(() =>
                {
                    _reloading = false;
                    if (!_reloadAgain || _life.IsCancellationRequested) return;
                    _reloadAgain = false;
                    Reload();
                });
            }
        }

        private void Retry()
        {
            _failure = null;
            RenderBody();
            Loaded = LoadAsync(fresh: true);
        }

        private static void OnUi(Action a) { if (Dispatcher.UIThread.CheckAccess()) a(); else Dispatcher.UIThread.Post(a); }

        private void Apply(ShowDetails d)
        {
            if (_life.IsCancellationRequested || ReferenceEquals(d, _details)) return;
            // Choose where to open until the viewer moves (more of the show may arrive as the library answers).
            var first = !_moved;
            if (d.Title.ImageUrl != _title.ImageUrl) SetArt(d.Title.ImageUrl);
            _details = d; _title = d.Title; _failure = null;
            AskExtras(settled: false); // a library card's Seerr ref arrives with the page's answer
            if (first && d.Seasons.Count > 0)
            {
                // Open on the season of the next episode, else the first season with something to watch.
                var next = d.Next?.Episode;
                var i = next != null ? d.Seasons.ToList().FindIndex(s => s.Number == next.Season) : d.Seasons.ToList().FindIndex(s => s.State is SeasonState.Available or SeasonState.Partial);
                _season = Math.Max(0, i);
                _memory[RowKind.Seasons] = _season;
                if (next != null) _memory[RowKind.Episodes] = Math.Max(0, d.Seasons[_season].Episodes.ToList().IndexOf(next));
            }
            // Opened from an episode: land on its season and the episode itself, once the library has it.
            var landed = false;
            if (_focusId != null && !_moved)
                for (var si = 0; si < d.Seasons.Count; si++)
                {
                    var ei = d.Seasons[si].Episodes.ToList().FindIndex(e => e.Source?.ItemId == _focusId);
                    if (ei < 0) continue;
                    _season = si; _memory[RowKind.Seasons] = si; _memory[RowKind.Episodes] = ei; _pos = (2, ei); _focusId = null; landed = true;
                    break;
                }
            Rebuild(keepLit: !landed);
            KeepPolling();
        }

        /// <summary>
        /// While what's on screen is downloading, read it again in <see cref="Poll"/>. Armed after every load, whether its answer was shown,
        /// dropped as older than what's on screen, or never came: a refresh that learnt nothing must not stop the ones after it.
        /// </summary>
        private void KeepPolling()
        {
            _poll?.Dispose();
            _poll = null;
            if (_details is not { } d || _life.IsCancellationRequested) return;
            var downloading = d.Seasons.Any(s => s.State == SeasonState.Requested || s.Episodes.Any(e => e.State == EpisodeState.Requested)) || d.FilmState == SeasonState.Requested;
            if (downloading) _poll = _ctx.Timers.After(Poll, () => { Loaded = LoadAsync(fresh: true); });
        }

        // ------------------------------------------------------------------ building
        /// <param name="keepLit">Keep the highlight on the same button, tab, episode or card wherever the rebuild puts it (false when
        /// the caller has just placed it itself).</param>
        private void Rebuild(bool keepLit = true)
        {
            // (The caller may have placed the highlight on a row the page is about to gain: it is kept as placed.)
            RowKind? litKind = _pos.Row < _rows.Count ? _rows[_pos.Row] : null;
            var lit = litKind != null ? KeyOf(LitElement) : null;
            _buttons = Buttons();
            _rows = new() { RowKind.Buttons };
            if (_details is { Seasons.Count: > 0 }) { _rows.Add(RowKind.Seasons); _rows.Add(RowKind.Episodes); }
            if (_moreCards.Count > 0) _rows.Add(RowKind.More);
            _season = Math.Clamp(_season, 0, Math.Max(0, (_details?.Seasons.Count ?? 1) - 1));
            // The lit row by what it is (a row arriving moves none of the others), else as near as there is.
            var row = litKind is { } kind ? _rows.IndexOf(kind) : -1;
            _pos = (row >= 0 ? row : Math.Min(_pos.Row, _rows.Count - 1), _pos.Col);
            RenderBody();
            RenderLower();
            if (keepLit && row >= 0)
            {
                var col = Relocate(Keys(_pos.Row), lit, _pos.Col);
                // A season tab that moved takes its episodes with it.
                if (litKind == RowKind.Seasons && col != _pos.Col && _season == _pos.Col) { _season = col; RenderEpisodes(); }
                _pos = (_pos.Row, col);
            }
            _pos = (_pos.Row, Math.Min(_pos.Col, Math.Max(0, RowCount(_pos.Row) - 1)));
            Draw();
        }

        /// <summary>
        /// Where the lit item went when its row was rebuilt (something arrived ahead of it, say): the column of the item with the
        /// same key, else the old column (the caller clamps it).
        /// </summary>
        private static int Relocate(List<string?> keys, string? lit, int col)
        {
            var i = lit == null ? -1 : keys.IndexOf(lit);
            return i >= 0 ? i : col;
        }

        /// <summary>What an item on the page is, across rebuilds: a button's label, a tab's season, a card's id.</summary>
        private static string? KeyOf(Control? c) => c switch
        {
            PillButton b => "button:" + b.Label,
            SeasonTab t => "season:" + t.Number,
            Card k => "card:" + k.Data.Id,
            _ => null,
        };

        private List<string?> Keys(int row) => (_rows[row] switch
        {
            RowKind.Buttons => _buttonEls.Cast<Control>(),
            RowKind.Seasons => _tabEls,
            RowKind.Episodes => _epEls,
            _ => _moreEls,
        }).Select(KeyOf).ToList();

        private int RowCount(int row) => _rows[row] switch { RowKind.Buttons => _buttonEls.Count, RowKind.Seasons => _tabEls.Count, RowKind.Episodes => _epEls.Count, _ => _moreEls.Count };

        private void RenderBody()
        {
            var t = _title;
            _body.Children.Clear();
            _body.Children.Add(new TextBlock { Text = t.Name, FontSize = t.Name.Length > 18 ? 80 : 100, FontWeight = FontWeight.Bold, Foreground = T.Text, MaxLines = 1, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 0, 16) });
            var seasons = _details?.Seasons.Count(s => s.Number > 0) ?? 0;
            var about = FilmAbout;
            var dur = t.Best?.Duration is { TotalMinutes: > 0 } d ? d : about?.RuntimeMinutes is > 0 and var m ? TimeSpan.FromMinutes(m) : TimeSpan.Zero;
            var meta = string.Join("   ", new[]
            {
                t.Year?.ToString(),
                t.Kind == TitleKind.Series ? seasons > 0 ? $"Series · {seasons} season{(seasons == 1 ? "" : "s")}" : "Series"
                    : t.Kind == TitleKind.Episode ? "Episode" : dur > TimeSpan.Zero ? $"Film · {(int)dur.TotalHours} h {dur.Minutes} min" : "Film",
                about?.Certification is { Length: > 0 } cert ? cert : null,
                about is { VoteCount: >= 50, VoteAverage: { } score } ? $"★ {score.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)}" : null,
            }.Where(x => x != null));
            _body.Children.Add(new TextBlock { Text = meta, FontSize = T.Body, FontWeight = FontWeight.SemiBold, Foreground = T.Text2 });
            if (_details == null && _failure == null && _ctx.Shows != null)
            {
                // Cold: the card's own title, art and synopsis, with a spinner where the answer will be.
                if (!_spinnerLoaded)
                {
                    _spinnerLoaded = true;
                    try { _spinner.Path = SpinnerAsset; }
                    catch (Exception ex) { Console.WriteLine($"[ShowPage] The spinner couldn't load: {ex.Message}"); }
                }
                _body.Children.Add(_spinner);
            }
            else if (_failure != null)
                _body.Children.Add(new TextBlock { Text = _failure, FontSize = T.Body, FontWeight = FontWeight.SemiBold, Foreground = T.Text, TextWrapping = TextWrapping.Wrap, MaxWidth = 940, Margin = new Thickness(0, 24, 0, 0) });
            var where = (_details is { } shown && _provider is { } inside ? ProviderSummary(shown, inside) : _details?.Summary) ?? (t.Sources.Count == 0 && t.Kind != TitleKind.Episode ? ShowDetails.Checking : t.Where);
            if (_details != null || (_failure == null && _ctx.Shows == null)) _body.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 14,
                Margin = new Thickness(0, 14, 0, 0),
                Children = { new Icon(Icon.Series, 26, T.Text2) { VerticalAlignment = VerticalAlignment.Center }, new TextBlock { Text = where, FontSize = T.Body, FontWeight = FontWeight.SemiBold, Foreground = T.Text, TextWrapping = TextWrapping.Wrap, MaxWidth = 940 } },
            });
            // The facts join the page's own answer: never under its spinner or its failure.
            _factLines = about == null || _details == null ? Array.Empty<string>() : new[]
            {
                string.Join(" · ", about.Genres),
                about.Directors.Count > 0 ? $"Directed by {string.Join(", ", about.Directors)}" : "",
                string.Join(", ", about.Cast.Take(3)),
            }.Where(x => x.Length > 0).ToList();
            for (var i = 0; i < _factLines.Count; i++)
                _body.Children.Add(new TextBlock { Text = _factLines[i], FontSize = 27, FontWeight = i == 0 ? FontWeight.SemiBold : FontWeight.Normal, Foreground = T.Text2, MaxLines = 1, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 940, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, i == 0 ? 14 : 4, 0, 0) });
            // A film's synopsis is shown in full (capped so the buttons stay on screen); a series keeps two lines.
            if (t.Synopsis is { Length: > 0 } syn)
                _body.Children.Add(new TextBlock { Text = syn, FontSize = 27, Foreground = T.Text2, TextWrapping = TextWrapping.Wrap, MaxLines = t.Kind == TitleKind.Film ? 6 : 2, TextTrimming = TextTrimming.WordEllipsis, MaxWidth = 900, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 16, 0, 0) });

            _buttonEls = _details == null
                ? new()
                : _buttons.Select(b => new PillButton(b.Label, b.Icon, b.Primary)).ToList();
            _buttonsRow.Children.Clear();
            foreach (var b in _buttonEls) _buttonsRow.Children.Add(b);
            _body.Children.Add(_buttonsRow);
        }

        private void RenderLower()
        {
            _tabEls = new(); _epEls = new();
            _moreLift = null;
            var seasons = _details is { Seasons.Count: > 0 };
            _tabs.IsVisible = _epPanel.IsVisible = seasons;
            RenderMore();
            _lower.IsVisible = seasons || _moreEls.Count > 0;
            // A series' lower part starts where it always has; a film has only More like this, just below its buttons.
            _lower.Margin = new Thickness(0, seasons ? LowerTop : FilmMoreTop(), 0, 0);
            if (_details is not { Seasons.Count: > 0 } d) return;
            _tabs.Children.Clear();
            _tabEls = d.Seasons.Select(s => new SeasonTab(Shown(s), Checking)).ToList();
            foreach (var tab in _tabEls) _tabs.Children.Add(tab);
            RenderEpisodes();
        }

        /// <summary>
        /// A recommendation as shown inside a provider: Seerr's "not in your library" ("get") isn't "not on Disney+", and nothing is
        /// requested inside a provider, so it carries no Request badge there. Outside a provider it's unchanged.
        /// </summary>
        private HomeCard Inside(HomeCard c) => _provider != null && c.Badge == "get" ? c with { Badge = null } : c;

        /// <summary>OK on a recommendation: its page, inside the same provider when this page is in one.</summary>
        private void OpenMore(HomeCard c)
        {
            if (_provider == null || _ctx.Shows == null) { _ctx.Activate(c); return; }
            _ctx.OpenShow(Adapters.ShowData.FromCard(c) with { PreferService = _title.PreferService });
        }

        /// <summary>The More like this cards, made once for the answer (a rebuild of the page keeps them).</summary>
        private void RenderMore()
        {
            _more.IsVisible = _moreCards.Count > 0;
            if (ReferenceEquals(_moreShown, _moreCards)) return;
            _moreShown = _moreCards;
            _moreTrack.Children.Clear();
            _moreEls = _moreCards.Select(c => new Card(Inside(c), CardShape.Poster)).ToList();
            foreach (var c in _moreEls) _moreTrack.Children.Add(c);
        }

        /// <summary>Where a film's More like this row starts: clear of the body above it (title, facts, synopsis up to six lines, buttons).</summary>
        private double FilmMoreTop()
        {
            if (_moreEls.Count == 0) return LowerTop;
            _body.Measure(new Size(T.W, double.PositiveInfinity));
            return _body.DesiredSize.Height + FilmMoreGap; // its margin (the top of the page) included
        }

        /// <summary>How far the page lifts so the lit recommendation is wholly on screen: the bottom of the row comes up above the safe edge.
        /// Measured once each time what's above it changes, not on every move along the row.</summary>
        private double MoreLift()
        {
            if (_moreLift is { } kept) return kept;
            _lower.Measure(new Size(T.W, double.PositiveInfinity));
            var lift = Math.Max(0, _lower.DesiredSize.Height + MorePad - T.SafeBottom); // its top margin included
            _moreLift = lift;
            return lift;
        }

        private void RenderEpisodes()
        {
            _moreLift = null; // a season with no episodes listed is shorter
            _epTrack.Children.Clear();
            var s = _details!.Seasons[_season];
            _epEls = s.Episodes.Select(e => new Card(EpisodeCard(e), CardShape.Wide)).ToList();
            foreach (var c in _epEls) _epTrack.Children.Add(c);
            if (_epEls.Count == 0)
                _epTrack.Children.Add(new TextBlock { Text = "No episodes listed for this season.", FontSize = T.Body, Foreground = T.Text2 });
        }

        /// <summary>Plays an episode, telling the player the show's order so the end card can offer the next one.</summary>
        private void PlayEpisode(Episode e)
        {
            if (_details != null) _ctx.Follow(_details, _title.Name);
            _ctx.Activate(EpisodeCard(e));
        }

        private HomeCard EpisodeCard(Episode e)
        {
            var card = Adapters.ShowActions.EpisodeCard(_details!, e);
            if (_provider == null) return card;
            // Inside a provider, nothing is requested or downloaded: no badge says so.
            if (card.Badge is { } b && (b == "requested" || b.StartsWith("dl:", StringComparison.Ordinal))) card = card with { Badge = null };
            // An episode the provider hasn't got plays from elsewhere: its card says where, so it never plays from there unannounced.
            return SourceNote(e.Source?.Service, _provider) is { } note
                ? card with { Sublabel = card.Sublabel is { Length: > 0 } sub ? $"{note}  ·  {sub}" : note }
                : card;
        }

        /// <summary>Where something plays inside a provider when it isn't the provider's own: <see cref="Adapters.ShowActions.SourceNote"/>.</summary>
        public static string? SourceNote(string? service, Provider? provider) => Adapters.ShowActions.SourceNote(service, provider);

        /// <summary>
        /// A season as this page shows it: inside a provider nothing is requested or downloading, so such a season reads as not
        /// streaming ("Not streaming", never "Downloading 40%" or "Requested"). Otherwise the season as it is.
        /// </summary>
        private Season Shown(Season s) => _provider != null ? NotOnItsWay(s) : s;

        private static Season NotOnItsWay(Season s) => s.State == SeasonState.Requested ? s with { State = SeasonState.Missing, Download = null } : s;

        /// <summary>
        /// The line under the title inside a provider: where it streams, never library or download status ("Requested",
        /// "In your library", "3 downloading", "to request"). Nothing streaming: "Not on Netflix right now".
        /// </summary>
        public static string ProviderSummary(ShowDetails d, Provider p)
        {
            var t = d.Title;
            if (d.CheckingLibrary && (t.Sources.Count == 0 || t.Kind == TitleKind.Series)) return ShowDetails.Checking;
            var none = $"Not on {p.Name} right now";
            if (t.Kind != TitleKind.Series || d.Seasons.Count == 0) return t.Sources.Count > 0 ? t.Where : none;
            return ShowDetails.SeriesSummary(d.Seasons.Select(NotOnItsWay).ToList(), "not streaming", none);
        }

        /// <summary>Seerr can take a request for this title from this page.</summary>
        private bool CanRequest => _ctx.Shows?.CanRequest == true && _title.Seerr != null;

        /// <summary>
        /// A play button's label inside a provider: as it is when it plays the provider's copy (or there is no provider), else where it
        /// plays ("Play from your library", "Resume on BBC iPlayer").
        /// </summary>
        public static string PlayLabel(string label, string? bestService, Provider? provider) =>
            provider == null || bestService == null || bestService == provider.Service ? label
            : bestService == "Jellyfin" ? $"{label} from your library"
            : $"{label} on {bestService}";

        /// <summary>The show's buttons (<see cref="Adapters.ShowActions"/> decides them) with what each does on the TV.</summary>
        private List<ButtonDef> Buttons()
        {
            var d = _details;
            if (d == null) return new();
            var t = d.Title;
            var canRequest = CanRequest && t.Seerr != null;
            var inWatchlist = t.Best != null && _ctx.Shows != null ? _ctx.Shows.InWatchlist(t) : (bool?)null;
            var actions = Adapters.ShowActions.For(d, Checking, canRequest, inWatchlist, _ctx.Deleter, _onTv, _ctx.Now(), FilmAbout?.TrailerKey);
            if (_provider != null) actions = Inside(actions, t, _provider, canRequest && !Checking && Adapters.ShowActions.Requestable(d));
            return actions.Select(a => Button(a, d, inWatchlist == true) with { Kind = a.Kind }).ToList();
        }

        /// <summary>
        /// The buttons inside a provider (owner, 2026-12-10). A play button says where it plays when that isn't the provider, and stays
        /// first; when Seerr can take a request (<paramref name="canRequest"/>: it knows the title, and nothing of it is in the library or
        /// asked for), "Request…" comes right after it as the alternative. When nothing can play it, Request is the only button (after a
        /// request already made, which says so); with nothing to request either, the first button says it isn't on the provider (before
        /// a Trailer, as "Not available" is outside). Nothing waiting in the library is offered, nor deleting or discarding anything.
        /// </summary>
        private static List<Adapters.TitleAction> Inside(IReadOnlyList<Adapters.TitleAction> actions, CatalogueTitle t, Provider p, bool canRequest)
        {
            var list = actions
                .Where(a => a.Kind is not (Adapters.TitleActionKind.InLibrary or Adapters.TitleActionKind.Discard or Adapters.TitleActionKind.Delete
                    or Adapters.TitleActionKind.NotAvailable or Adapters.TitleActionKind.RequestSeasons))
                .Select(a => a.Kind == Adapters.TitleActionKind.Play
                    ? a with { Label = PlayLabel(a.Label, a.Episode?.Source?.Service ?? a.Card?.Source ?? t.Best?.Service, p) }
                    : a)
                .ToList();
            if (list.Any(a => a.Kind == Adapters.TitleActionKind.Checking)) return list;
            var request = new Adapters.TitleAction(Adapters.TitleActionKind.RequestSeasons, "Request…", false);
            var play = list.FindIndex(a => a.Kind == Adapters.TitleActionKind.Play);
            if (play >= 0)
            {
                if (canRequest) list.Insert(play + 1, request);
                return list;
            }
            var asked = list.FirstOrDefault(a => a.Kind == Adapters.TitleActionKind.Requested);
            if (canRequest) return asked != null ? new() { asked, request } : new() { request with { Primary = true } };
            if (asked == null) list.Insert(0, new(Adapters.TitleActionKind.NotAvailable, $"Not on {p.Name} right now", list.Count == 0));
            return list;
        }

        private ButtonDef Button(Adapters.TitleAction a, ShowDetails d, bool inWatchlist)
        {
            var t = d.Title;
            var deleter = _ctx.Deleter;
            return a.Kind switch
            {
                Adapters.TitleActionKind.Checking => new(a.Label, null, a.Primary, () => _ctx.Toast($"Still looking for {t.Name} in your library…")),
                Adapters.TitleActionKind.Play when a.Episode is { } e => new(a.Label, Icon.Play, a.Primary, () => PlayEpisode(e)),
                Adapters.TitleActionKind.Play => new(a.Label, Icon.Play, a.Primary, () => _ctx.Activate(a.Card!)),
                Adapters.TitleActionKind.Requested when t.Kind == TitleKind.Series && d.Seasons.Count > 0 => new(a.Label, Icon.Get, a.Primary, () =>
                {
                    var downloading = d.Seasons.Where(s => s.State == SeasonState.Requested).ToList();
                    _ctx.Toast($"{ShowDetails.Label(downloading.Select(s => s.Number))} of {t.Name} {(downloading.Count == 1 ? "is" : "are")} on the way. New episodes appear in Up next when they're ready.");
                }),
                Adapters.TitleActionKind.Requested => new(a.Label, Icon.Get, a.Primary,
                    () => _ctx.Toast(d.FilmDownload is { } p ? $"{t.Name} is downloading ({p * 100:0}%). It appears in Up next when it's ready." : $"{t.Name} is requested. It appears in Up next when it's ready.")),
                Adapters.TitleActionKind.RequestSeasons => new(a.Label, Icon.Get, a.Primary, () => OpenRequest(null, null)),
                Adapters.TitleActionKind.Trailer => new(a.Label, Icon.Play, a.Primary, () => _ctx.PlayItem(a.Card!)),
                Adapters.TitleActionKind.InLibrary => new(a.Label, Icon.Check, a.Primary, () => _ctx.Toast($"Seerr says {t.Name} is in your library, but Baird can't find it to play yet.")),
                Adapters.TitleActionKind.OnTv => new(a.Label, Icon.Series, a.Primary, () => _ctx.OpenGuide(a.Air!.Value.Channel.Id, a.Air.Value.Programme.Start)),
                Adapters.TitleActionKind.Watchlist => new(a.Label, inWatchlist ? Icon.Check : Icon.Plus, a.Primary, ToggleWatchlist),
                Adapters.TitleActionKind.Delete => new(a.Label, null, a.Primary, () => ItemActions.ConfirmDelete(_ctx, deleter!, a.Card!)),
                Adapters.TitleActionKind.Discard => new(a.Label, null, a.Primary, () => ItemActions.ConfirmDiscard(_ctx, deleter!, a.Card!)),
                _ when _provider is { } p => new(a.Label, null, a.Primary, () => _ctx.Toast($"{t.Name} isn't streaming on {p.Name} or anywhere else Baird knows.")),
                _ => new(a.Label, null, a.Primary, () => _ctx.Toast($"{t.Name} isn't streaming anywhere Baird knows, and Seerr doesn't know it.")),
            };
        }

        private async void ToggleWatchlist()
        {
            try
            {
                var on = await _ctx.Shows!.ToggleWatchlistAsync(_title);
                OnUi(() => { _ctx.Toast(on ? $"Added {_title.Name} to your watchlist" : $"Removed {_title.Name} from your watchlist"); Rebuild(); });
            }
            catch (Exception ex) { Console.WriteLine($"[ShowPage] Watchlist failed: {ex.Message}"); }
        }

        // ------------------------------------------------------------------ requests
        /// <summary>The Request… sheet, scoped to a season (and an episode) when opened from one.</summary>
        public void OpenRequest(int? season, int? episode)
        {
            if (_details is { } d && _ctx.Shows != null) OpenRequestSheet(_ctx, d, season, episode, Request);
        }

        /// <summary>
        /// The Request… sheet for a title (from its page, or a tile's options inside a provider): the film, or its missing seasons (the
        /// one asked about first). <paramref name="request"/> sends what was chosen (null seasons: the film).
        /// </summary>
        public static void OpenRequestSheet(NewUiContext ctx, ShowDetails d, int? season, int? episode, Action<IReadOnlyList<int>?> request)
        {
            var t = d.Title;
            var choices = new List<Choice>();
            if (t.Kind != TitleKind.Series)
                choices.Add(new($"Request {t.Name}", "Downloads to Jellyfin", () => request(null)));
            else
            {
                var missing = d.MissingSeasons.ToList();
                var s = season is { } n ? d.Seasons.FirstOrDefault(x => x.Number == n) : null;
                if (s is { State: SeasonState.Partial } && episode != null)
                {
                    ctx.Toast($"Season {s.Number} is partly in your library. Seerr can't request the rest of a season it already has part of.");
                    return;
                }
                if (s is { State: SeasonState.Missing })
                    choices.Add(episode is { } e
                        ? new($"Season {s.Number}, for episode {e}", $"Seerr requests whole seasons: all {s.EpisodeCount} episodes", () => request(new[] { s.Number }))
                        : new($"Season {s.Number}", $"{s.EpisodeCount} episodes", () => request(new[] { s.Number })));
                if (missing.Count > 1) choices.Add(new("All missing seasons", ShowDetails.Label(missing), () => request(missing)));
                foreach (var m in missing.Where(m => m != s?.Number))
                    choices.Add(new($"Season {m}", $"{d.Seasons.First(x => x.Number == m).EpisodeCount} episodes", () => request(new[] { m })));
            }
            if (choices.Count == 0) { ctx.Toast("Nothing left to request: every season is in the library or on its way."); return; }
            ctx.Nav.OpenOverlay(new OverlayRef("choices", new ChoiceList($"Request {t.Name}", "Seerr downloads it to Jellyfin, then it appears in Up next", choices)));
        }

        private async void Request(IReadOnlyList<int>? seasons)
        {
            if (_details == null || _ctx.Shows == null) return;
            try
            {
                var (ok, message) = await _ctx.Shows.RequestAsync(_details, seasons, _life.Token);
                OnUi(() => _ctx.Toast(message));
                // Everything that lists requests (Home's Downloads, Search's, this page) reads them again, at once.
                if (ok) { OnUi(_ctx.RaiseLibraryChanged); await Loaded; }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Console.WriteLine($"[ShowPage] Request failed: {ex.Message}"); }
        }

        // ------------------------------------------------------------------ drawing
        private double _tabScroll;
        private const double TabSpacing = 12;
        /// <summary>How far the season strip has slid left (tests).</summary>
        public double TabScroll => _tabScroll;

        /// <summary>
        /// Many seasons (The Simpsons has 33) run past the edge: slide the strip just enough that the lit tab (else the
        /// current season's) is wholly on screen, like a row of cards. Moves a transform only; nothing is rebuilt.
        /// </summary>
        private void ScrollTabs()
        {
            if (_tabEls.Count == 0) { _tabScroll = 0; _tabs.RenderTransform = Motion.None; return; }
            var widths = _tabEls.Select(t => { if (t.DesiredSize.Width <= 0) t.Measure(Size.Infinity); return t.DesiredSize.Width; }).ToList();
            var focus = _rows[_pos.Row] == RowKind.Seasons ? _pos.Col : _season;
            _tabScroll = StripScroll(widths, TabSpacing, focus, _tabScroll, T.W - 2 * T.SafeX, 20);
            _tabs.RenderTransform = TransformOperations.Parse($"translate({-_tabScroll}px, 0px)");
        }

        /// <summary>
        /// The scroll that keeps item <paramref name="index"/> (with <paramref name="pad"/> for its lift) inside a view
        /// <paramref name="view"/> wide, moving as little as possible from <paramref name="current"/>; never past either end.
        /// </summary>
        public static double StripScroll(IReadOnlyList<double> widths, double spacing, int index, double current, double view, double pad)
        {
            var x = widths.Take(index).Sum() + spacing * index;
            var w = widths[index];
            var total = widths.Sum() + spacing * Math.Max(0, widths.Count - 1);
            var scroll = current;
            if (x - pad < scroll) scroll = x - pad;
            if (x + w + pad > scroll + view) scroll = x + w + pad - view;
            return Math.Clamp(scroll, 0, Math.Max(0, total - view + pad));
        }

        private void Draw()
        {
            for (var i = 0; i < _buttonEls.Count; i++) _buttonEls[i].Lit = _rows[_pos.Row] == RowKind.Buttons && i == _pos.Col && _details != null;
            for (var i = 0; i < _tabEls.Count; i++) { _tabEls[i].Lit = _rows[_pos.Row] == RowKind.Seasons && i == _pos.Col; _tabEls[i].Current = i == _season; }
            ScrollTabs();
            var onEps = _rows[_pos.Row] == RowKind.Episodes;
            for (var i = 0; i < _epEls.Count; i++) { _epEls[i].Lit = onEps && i == _pos.Col; _epEls[i].Dimmed = onEps && i != _pos.Col; }
            var col = onEps ? _pos.Col : _memory.TryGetValue(RowKind.Episodes, out var m) ? m : 0;
            _epTrack.RenderTransform = TransformOperations.Parse($"translate({-Math.Max(0, col - 1) * EpStep}px, 0px)");
            var onMore = _rows[_pos.Row] == RowKind.More;
            for (var i = 0; i < _moreEls.Count; i++) { _moreEls[i].Lit = onMore && i == _pos.Col; _moreEls[i].Dimmed = onMore && i != _pos.Col; }
            var moreCol = onMore ? _pos.Col : _memory.TryGetValue(RowKind.More, out var mm) ? mm : 0;
            _moreTrack.RenderTransform = TransformOperations.Parse($"translate({-Math.Max(0, moreCol - 1) * MoreStep}px, 0px)");
            // The lit item is always wholly on screen: the episodes lift the page up, More like this (past the episodes) further.
            var lift = onEps ? 150 : onMore ? MoreLift() : 0;
            _content.RenderTransform = TransformOperations.Parse($"translate(0px, {-lift}px)");
            if (_rows[_pos.Row] == RowKind.Seasons && _details != null) _ctx.Warm?.Season(_details, _season); // this season if it isn't loaded, then those either side
            if (onEps) LoadMore();
        }

        /// <summary>Near the end of a season that lists its episodes a page at a time (a YouTube channel), fetches the next page and adds it on.</summary>
        private void LoadMore()
        {
            if (_loadingMore || _details == null || _ctx.Shows == null) return;
            var season = _details.Seasons[_season];
            if (season.MoreId == null || _pos.Col < season.Episodes.Count - LoadAhead) return;
            _loadingMore = true;
            LoadingMore = LoadMoreAsync(season);
        }

        private async Task LoadMoreAsync(Season season)
        {
            try
            {
                var (episodes, more) = await _ctx.Shows!.MoreEpisodesAsync(season, _life.Token);
                OnUi(() =>
                {
                    var i = _details?.Seasons.ToList().FindIndex(s => s.Number == season.Number && s.MoreId == season.MoreId) ?? -1;
                    if (i < 0 || _life.IsCancellationRequested) return; // the page was refreshed meanwhile: it asks again if it needs to
                    var cur = _details!.Seasons[i];
                    var all = cur.Episodes.Concat(episodes).ToList();
                    var seasons = _details.Seasons.ToList();
                    seasons[i] = cur with { Episodes = all, InLibrary = all.Count, EpisodeCount = Math.Max(all.Count, cur.EpisodeCount ?? 0), MoreId = more };
                    _details = _details with { Seasons = seasons };
                    if (i != _season) return;
                    foreach (var e in episodes)
                    {
                        var card = new Card(EpisodeCard(e), CardShape.Wide);
                        _epEls.Add(card);
                        _epTrack.Children.Add(card);
                    }
                    Draw();
                });
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Console.WriteLine($"[ShowPage] More of {_title.Name} failed: {ex.Message}"); }
            finally { OnUi(() => _loadingMore = false); }
        }

        public bool OnAction(UiAction a, bool repeat)
        {
            if (_details == null)
            {
                if (_failure != null && a is UiAction.Ok or UiAction.PlayPause) { Retry(); return true; }
                return a is not (UiAction.Back or UiAction.Up) && InputMap.DigitOf(a) == null; // digits are channel numbers: not ours to swallow
            }
            switch (a)
            {
                case UiAction.Up when _pos.Row == 0: return false;
                case UiAction.Up or UiAction.Down or UiAction.Left or UiAction.Right:
                    _moved = true;
                    var before = _pos.Row;
                    var dir = a switch { UiAction.Up => Dir.Up, UiAction.Down => Dir.Down, UiAction.Left => Dir.Left, _ => Dir.Right };
                    var moreRow = _rows.IndexOf(RowKind.More);
                    _memory.TryAdd(RowKind.More, 0); // More like this starts at its first card
                    var byRow = _rows.Select((k, i) => (k, i)).Where(x => _memory.ContainsKey(x.k)).ToDictionary(x => x.i, x => _memory[x.k]);
                    _pos = FocusMath.MoveInRows(_rows.Select((_, i) => Math.Max(1, RowCount(i))).ToList(), _pos, dir, byRow);
                    foreach (var (row, col) in byRow) _memory[_rows[row]] = col;
                    // Season tabs are tabs: lighting one shows its episodes.
                    if (_rows[_pos.Row] == RowKind.Seasons && _pos.Col != _season && (a is UiAction.Left or UiAction.Right || before != _pos.Row))
                    {
                        _season = _pos.Col;
                        _memory[RowKind.Episodes] = 0; // a new season starts at its first episode
                        RenderEpisodes();
                    }
                    // A season with no episodes listed: down passes on to More like this, else back to the tabs.
                    if (_rows[_pos.Row] == RowKind.Episodes && _epEls.Count == 0)
                        _pos = a == UiAction.Down && moreRow == _pos.Row + 1 ? (moreRow, Math.Min(_memory[RowKind.More], _moreEls.Count - 1)) : (_pos.Row - 1, _season);
                    Draw();
                    return true;
                case UiAction.Ok or UiAction.PlayPause:
                    switch (_rows[_pos.Row])
                    {
                        case RowKind.Buttons: if (_pos.Col < _buttons.Count) _buttons[_pos.Col].Run(); break;
                        case RowKind.Seasons:
                            if (_epEls.Count > 0) { _pos = (2, _memory.TryGetValue(RowKind.Episodes, out var m) ? Math.Min(m, _epEls.Count - 1) : 0); Draw(); }
                            break;
                        case RowKind.Episodes: Episode(_details.Seasons[_season].Episodes[_pos.Col]); break;
                        case RowKind.More: if (_pos.Col < _moreCards.Count) OpenMore(_moreCards[_pos.Col]); break;
                    }
                    return true;
                case UiAction.HoldOk:
                    if (_rows[_pos.Row] == RowKind.Seasons) SeasonActions(_details.Seasons[_pos.Col]);
                    else if (_rows[_pos.Row] == RowKind.Episodes && _pos.Col < _details.Seasons[_season].Episodes.Count)
                        _ctx.Nav.OpenOverlay(new OverlayRef("itemactions", EpisodeCard(_details.Seasons[_season].Episodes[_pos.Col])));
                    else if (_rows[_pos.Row] == RowKind.More)
                    {
                        if (_pos.Col < _moreCards.Count) _ctx.Nav.OpenOverlay(new OverlayRef("itemactions", Inside(_moreCards[_pos.Col])));
                    }
                    else if (_details.Title.Kind == TitleKind.Film && _rows[_pos.Row] == RowKind.Buttons && _pos.Col < _buttons.Count
                        && _buttons[_pos.Col].Kind == Adapters.TitleActionKind.Play && _details.Title.Sources.Count > 0)
                        PlayFrom(_details.Title);
                    else if (_details.Title.Kind != TitleKind.Episode)
                        _ctx.Nav.OpenOverlay(new OverlayRef("itemactions", Adapters.CatalogueSearch.CardOf(_details.Title)));
                    return true;
            }
            return false;
        }

        /// <summary>Hold OK on a film's Play: pick where it plays from, or start over, or the title's other actions.</summary>
        private void PlayFrom(CatalogueTitle t)
        {
            var choices = Adapters.ShowActions.PlayFrom(t, _provider)
                .Select(e => new Choice(e.Label, e.Hint, () => _ctx.Activate(Adapters.ShowActions.FilmCard(t, e.Source)))).ToList();
            if (t.Sources[0].Resume > TimeSpan.Zero)
                choices.Add(new("Play from the start", null, () => _ctx.Activate(Adapters.ShowActions.FilmCard(t, t.Sources[0]) with { Resume = TimeSpan.Zero })));
            // Inside a provider a request is the alternative to playing it, as on the page's buttons.
            if (_provider != null && _buttons.Any(b => b.Kind == Adapters.TitleActionKind.RequestSeasons))
                choices.Add(new("Request…", "Seerr downloads it to Jellyfin", () => OpenRequest(null, null)));
            choices.Add(new("More\u2026", null, () => _ctx.Nav.OpenOverlay(new OverlayRef("itemactions", Adapters.CatalogueSearch.CardOf(t)))));
            _ctx.Nav.OpenOverlay(new OverlayRef("choices", new ChoiceList($"Play {t.Name} from\u2026", null, choices)));
        }

        /// <summary>Hold OK on a season tab: play it from the start, request it (or what's missing), the show's watchlist.</summary>
        public void SeasonActions(Season s)
        {
            var d = _details!;
            var choices = new List<Choice>();
            var first = s.Episodes.FirstOrDefault(e => e.State == EpisodeState.Available && e.Source != null);
            if (first != null) choices.Add(new($"Play {s.Label.ToLowerInvariant()} from the start", first.Code, () => PlayEpisode(first)));
            var canRequest = CanRequest && d.Title.Seerr != null && !Checking;
            if (canRequest && s.State == SeasonState.Missing) choices.Add(new($"Request {s.Label.ToLowerInvariant()}", $"{s.EpisodeCount} episodes", () => Request(new[] { s.Number })));
            var missing = d.MissingSeasons.ToList();
            if (canRequest && missing.Count > 1) choices.Add(new("Request all missing seasons", ShowDetails.Label(missing), () => Request(missing)));
            if (d.Title.Best != null && _ctx.Shows != null)
                choices.Add(_ctx.Shows.InWatchlist(d.Title)
                    ? new($"Remove {d.Title.Name} from watchlist", "The whole show", ToggleWatchlist)
                    : new($"Add {d.Title.Name} to watchlist", "The whole show (Baird's watchlist holds shows and films, not seasons)", ToggleWatchlist));
            var state = Shown(s).StateLabel;
            if (choices.Count == 0) { _ctx.Toast($"{s.Label}: {state}."); return; }
            _ctx.Nav.OpenOverlay(new OverlayRef("choices", new ChoiceList($"{d.Title.Name}, {s.Label.ToLowerInvariant()}", state, choices)));
        }

        private void Episode(Episode e)
        {
            switch (e.State)
            {
                case EpisodeState.Available when e.Source != null: PlayEpisode(e); break;
                case EpisodeState.Available: _ctx.Toast($"Seerr says {e.Code} is in your library, but Baird can't find it to play yet."); break;
                case EpisodeState.Requested when _provider != null:
                    _ctx.Toast($"{e.Code} isn't on {_provider.Name} right now.");
                    break;
                case EpisodeState.Requested:
                    _ctx.Toast(e.Download is { } d ? $"{e.Code} is downloading ({d * 100:0}%). It appears in Up next when it's ready." : $"{e.Code} is requested. It appears in Up next when it's ready.");
                    break;
                default:
                    if (Checking) _ctx.Toast($"Still looking for {_title.Name} in your library…");
                    else if (CanRequest) OpenRequest(e.Season, e.Number);
                    else if (_provider != null) _ctx.Toast($"{e.Code} isn't on {_provider.Name} right now.");
                    else _ctx.Toast($"{e.Code} isn't streaming, and Baird can't find {_title.Name} in Seerr to request it.");
                    break;
            }
        }

        public void OnShow() { if (_details != null) Draw(); }
        private readonly Action _onLibraryChanged;
        public void Destroy()
        {
            _life.Cancel(); _poll?.Dispose(); _rejoin?.Dispose(); _ctx.LibraryChanged -= _onLibraryChanged;
            AskExtras(settled: true); // an ask already made settles as it ends (cancelled); one never made won't be
            if (_shows != null && _onChanged != null) _shows.Changed -= _onChanged;
        }
    }

    /// <summary>A lit-able pill button with an icon (the show page's actions).</summary>
    public sealed class PillButton : Border
    {
        private readonly TextBlock _text;
        private readonly Icon? _icon;
        private readonly bool _primary;
        public string Label => _text.Text ?? "";

        public PillButton(string label, string? icon, bool primary)
        {
            _primary = primary;
            Height = 72; CornerRadius = new CornerRadius(999); Padding = new Thickness(30, 0);
            RenderTransformOrigin = RelativePoint.Center;
            _text = new TextBlock { Text = label, FontSize = 27, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
            if (icon != null) { _icon = new Icon(icon, 28, T.Text, filled: icon == Icon.Play) { VerticalAlignment = VerticalAlignment.Center }; row.Children.Add(_icon); }
            row.Children.Add(_text);
            Child = row;
            Motion.Animate(this, T.Fast);
            Lit = false;
        }

        public bool Lit
        {
            set
            {
                Classes.Set("focused", value);
                Background = value ? T.FocusFill : _primary ? new SolidColorBrush(Color.Parse("#40FFFFFF")) : T.Pill;
                var ink = value ? T.FocusInk : T.Text;
                _text.Foreground = ink;
                if (_icon != null) _icon.Brush = ink;
                RenderTransform = value ? Motion.Scale(1.06) : Motion.None;
                BoxShadow = value ? T.FocusGlow : default;
            }
        }
    }

    /// <summary>A season tab: "Season 2" over its state ("Jellyfin", "Downloading 40%", "Not streaming").</summary>
    public sealed class SeasonTab : Border
    {
        private readonly TextBlock _name, _state;
        private readonly Season _season;
        private bool _lit, _current;

        public SeasonTab(Season s, bool checking = false)
        {
            _season = s;
            CornerRadius = new CornerRadius(18); Padding = new Thickness(22, 8);
            RenderTransformOrigin = RelativePoint.Center;
            _name = new TextBlock { Text = s.Label, FontSize = 24, FontWeight = FontWeight.SemiBold };
            _state = new TextBlock { Text = checking && s.State == SeasonState.Missing ? ShowDetails.Checking : s.StateLabel, FontSize = 18, FontWeight = FontWeight.SemiBold };
            Child = new StackPanel { Children = { _name, _state } };
            Motion.Animate(this, T.Fast);
            Paint();
        }

        /// <summary>The season's number (what the tab is, across rebuilds).</summary>
        public int Number => _season.Number;
        public bool Lit { set { _lit = value; Paint(); } }
        public bool Current { set { _current = value; Paint(); } }

        private void Paint()
        {
            Classes.Set("focused", _lit);
            Background = _lit ? T.FocusFill : _current ? new SolidColorBrush(Color.Parse("#24FFFFFF")) : Brushes.Transparent;
            _name.Foreground = _lit ? T.FocusInk : _current ? T.Text : T.Text2;
            _state.Foreground = _lit ? new SolidColorBrush(Color.Parse("#990A0A0C")) : _season.State switch
            {
                SeasonState.Missing => T.Missing,
                SeasonState.Requested => T.Downloading,
                _ => T.Text3,
            };
            RenderTransform = _lit ? Motion.Scale(1.06) : Motion.None;
            BoxShadow = _lit ? T.FocusGlow : default;
        }
    }
}
