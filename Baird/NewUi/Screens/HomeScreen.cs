using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Baird.NewUi.Adapters;
using Baird.NewUi.Controls;
using Baird.NewUi.Core;
using Baird.NewUi.Model;
using Baird.NewUi.Shell;

namespace Baird.NewUi.Screens
{
    /// <summary>
    /// Home: a hero that describes the lit card (no buttons of its own), then rows — Continue watching, On now, Apps (round icons that open
    /// each service's page), Watchlist, Downloads, Discover. ▴ off the top row returns false so the shell lights the tab bar.
    /// </summary>
    public sealed class HomeScreen : IScreen
    {
        /// <summary>Diagnostic only (BAIRD_HOME_FX in config.ini, comma separated): switches off what a row change draws, to find what makes it slow on the Pi.
        /// "noopacity" (rows hide rather than fade), "noclip" (the row above isn't clipped), "nomask" (the backdrop has no gradient mask), "noart" (no backdrop image), "noscrim" (no gradients over it), "noshadow" (cards have no shadow), "novideo" (the video surface is hidden), "smallimg" (pictures decoded 400 px tall), "lowinterp" (pictures drawn with the cheapest filter).
        /// The hero and rows read it as <see cref="RowBrowser.Fx"/>, which this sets.</summary>
        public static string Fx { get => RowBrowser.Fx; set => RowBrowser.Fx = value; }

        private const string ProvidersRow = "Apps", ProvidersEyebrow = "Apps";
        private readonly NewUiContext _ctx;
        private readonly RowBrowser _browser;
        private IDisposable? _settle;
        private string? _warmedFor; // the pages last handed to the warmer (cleared when Home is shown again)

        /// <summary>How long Home must go without a key press (or a change to its rows) before what its cards open is warmed.</summary>
        public static readonly TimeSpan SettleAfter = TimeSpan.FromSeconds(1);

        public Control View => _browser.View;
        public Control? LitElement => _browser.LitElement;

        public HomeScreen(NewUiContext ctx)
        {
            _ctx = ctx;
            _browser = new RowBrowser(ctx) { HeroOverride = NowPlayingHero, HeroFor = HeroFor };
            _browser.Moved += () => _browser.OverVideo = false;
            _browser.Activated += (card, row) =>
            {
                // From a provider's row: into its space (the opening, then the title's page there), as if chosen inside it.
                if (HomeData.ServiceOfRow(row) is { } p && card.Kind is CardKind.Film or CardKind.Series)
                    _ctx.Nav.OpenPage(new PageRef(Navigator.ProviderPage, new ProviderPageParams(p.Key, null, card), p.Name));
                // On TV today: on now, watch the channel; later, the guide, lit on it.
                else if (row == HomeData.TodayRow && card is { Channel: { } ch, Programme: { } prog })
                {
                    if (prog.IsOnAt(_ctx.Now())) _ctx.PlayLive(ch);
                    else _ctx.OpenGuide(ch.Id, prog.Start);
                }
                else _ctx.Activate(card);
            };
            _browser.Held += (card, row) =>
            {
                if (card.Kind == CardKind.Provider) return;
                if (HomeData.ServiceOfRow(row) is { } p) _ctx.Nav.OpenOverlay(new OverlayRef(ItemActions.ProviderOverlay, new ProviderItem(card, p.Key))); // the space's own menu
                else _ctx.Nav.OpenOverlay(new OverlayRef(row == "Continue watching" ? "itemactions-upnext" : "itemactions", card));
            };
            _ = LoadAsync();
            _ctx.UpNextChanged += () => _ = RefreshUpNextAsync();
            _ctx.Home.WatchlistChanged += () => _ = RefreshWatchlistAsync();
            _ctx.LibraryChanged += () => { _downloadsAt = DateTime.MinValue; _ = RefreshDownloadsAsync(); };
            // Keep On now (programmes change all day) and Downloads (progress, new requests) current while Home is up.
            var refresh = new DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
            refresh.Tick += (_, _) => { if (View.IsEffectivelyVisible && View.GetVisualRoot() != null) RefreshInBackground(); };
            View.AttachedToVisualTree += (_, _) => refresh.Start();
            View.DetachedFromVisualTree += (_, _) => refresh.Stop();
        }

        /// <summary>A provider's hero is its name and what it holds, with no picture; other cards use the default.</summary>
        private HeroContent HeroFor(HomeCard c, string eyebrow) => c.Kind == CardKind.Provider
            ? new HeroContent(c.Id, null, eyebrow, c.Label, $"Films and series on {c.Label}", null)
            : _browser.CardHero(c, eyebrow);

        /// <summary>What the timer does while Home is up: On now and Downloads read again, in place, without moving the lit card.</summary>
        public void RefreshInBackground() { _ = RefreshOnNowAsync(); _ = RefreshDownloadsAsync(); _ = RefreshTodayAsync(); }

        private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        /// <summary>Completes once Home's rows are on screen (the start-up animation waits for it).</summary>
        public Task Ready => _ready.Task;

        public async Task LoadAsync()
        {
            try { await LoadRowsAsync(); }
            catch (Exception ex) { Console.WriteLine($"[Home] Loading failed: {ex.Message}"); _ready.TrySetResult(); }
        }

        private async Task LoadRowsAsync()
        {
            var now = _ctx.Now();
            var upNext = _ctx.Home.UpNextAsync();
            var onNow = _ctx.Home.OnNowAsync(now);
            var watch = _ctx.Home.WatchlistAsync();
            var disc = _ctx.Home.DiscoverAsync();
            try { await Task.WhenAll(upNext, onNow, watch, disc); }
            catch (Exception ex) { Console.WriteLine($"[Home] A row failed to load: {ex.Message}"); }
            // A row that failed is missing, not Home: the rest are built, and each refresh adds its row back where it belongs.
            static IReadOnlyList<HomeCard> Got(Task<IReadOnlyList<HomeCard>> t) => t.IsCompletedSuccessfully ? t.Result : Array.Empty<HomeCard>();
            _ctx.Channels = Got(onNow).Where(c => c.Channel != null).Select(c => c.Channel!).ToList();
            Dispatcher.UIThread.Post(() => Build(new (string, string, CardShape, IReadOnlyList<HomeCard>)[]
            {
                ("Continue watching", "Continue watching", CardShape.Wide, Got(upNext)),
                ("On now", "On now", CardShape.Wide, Got(onNow)),
                (HomeData.TodayRow, HomeData.TodayRow, CardShape.Wide, _today),
                (ProvidersRow, ProvidersEyebrow, CardShape.Circle, HomeData.ProviderCards()),
                ("Your watchlist", "In your watchlist", CardShape.Poster, Got(watch)),
                (DownloadsRow, DownloadsRow, CardShape.Poster, _downloads),
                ("Discover", "Discover", CardShape.Poster, Got(disc)),
            }.Concat(ServiceRowsNow())));
            Dispatcher.UIThread.Post(() => _ready.TrySetResult());
            // Downloads and the providers' rows ask Seerr, which can be slow: they join Home when they answer rather than holding it up.
            await Task.WhenAll(RefreshDownloadsAsync(), RefreshServiceRowsAsync(), RefreshTodayAsync());
        }

        /// <summary>How often On TV today is picked again (the whole guide is read for it).</summary>
        public static readonly TimeSpan TodayEvery = TimeSpan.FromMinutes(30);
        private DateTime _todayAt = DateTime.MinValue;
        private IReadOnlyList<HomeCard> _today = Array.Empty<HomeCard>();

        /// <summary>
        /// On TV today, after On now: Radio Times' picks (<see cref="HomeData.TodayPicks"/>), or when it has none for our channels, picked
        /// from the guide's data (<see cref="HomeData.TodayOnTv"/>, shared with the guide); not more often than
        /// <see cref="TodayEvery"/>. An empty answer (no guide yet) keeps the row shown.
        /// </summary>
        public async Task RefreshTodayAsync()
        {
            if (_ctx.LoadGuide is not { } load || DateTime.UtcNow - _todayAt < TodayEvery) return;
            _todayAt = DateTime.UtcNow;
            IReadOnlyList<HomeCard> cards;
            try
            {
                var now = _ctx.Now();
                var guide = await load(now);
                // Radio Times' picks where it has any for our channels; otherwise picked from the guide.
                cards = _ctx.EditorsPicks is { } picks
                    ? HomeData.TodayPicks(guide, await picks(guide.Channels.Select(c => c.Channel).ToList(), now), now)
                    : Array.Empty<HomeCard>();
                if (cards.Count == 0) cards = HomeData.TodayOnTv(guide, await _ctx.Home.WatchedNamesAsync(), now);
            }
            catch (Exception ex) { Console.WriteLine($"[Home] On TV today failed: {ex.Message}"); _todayAt = DateTime.MinValue; return; }
            if (cards.Count == 0) { _todayAt = DateTime.MinValue; return; }
            void Apply()
            {
                _today = cards;
                if (_browser.RowCount == 0) return; // the first Build includes it
                var rows = CurrentRows().Where(r => r.Title != HomeData.TodayRow).ToList();
                rows.Add((HomeData.TodayRow, HomeData.TodayRow, CardShape.Wide, cards));
                RebuildIfChanged(rows.OrderBy(r => RowRank(r.Title)).ToList());
            }
            Dispatcher.UIThread.Post(Apply);
        }

        /// <summary>The order Home's rows are always in; rows that aren't known yet (or are empty) are simply missing.</summary>
        private static int RowRank(string title)
        {
            string[] fixedRows = { "Continue watching", "On now", HomeData.TodayRow, ProvidersRow, "Your watchlist", DownloadsRow, "Discover" };
            var i = Array.IndexOf(fixedRows, title);
            if (i >= 0) return i;
            var s = Providers.All.ToList().FindIndex(p => HomeData.ServiceRowTitle(p) == title);
            return s >= 0 ? fixedRows.Length + s : int.MaxValue;
        }

        private static readonly TimeSpan ServiceRowsEvery = TimeSpan.FromMinutes(5);
        private DateTime _servicesAt = DateTime.MinValue;
        private Dictionary<string, IReadOnlyList<HomeCard>> _services = new();

        /// <summary>
        /// What's popular on each provider, a row each after Discover (<see cref="HomeData.ServiceRowTitle"/>). Each is its own Seerr
        /// question (Tubi's is its own Featured row), cached by the data layer and shared with the provider's own page, so the rows join Home as they answer.
        /// </summary>
        public async Task RefreshServiceRowsAsync()
        {
            if (DateTime.UtcNow - _servicesAt < ServiceRowsEvery) return;
            _servicesAt = DateTime.UtcNow;
            IReadOnlyList<HomeCard>[] all;
            try { all = await Task.WhenAll(Providers.All.Select(p => _ctx.Home.ServiceRowAsync(p))); }
            catch (Exception ex) { Console.WriteLine($"[Home] Providers' rows failed: {ex.Message}"); return; }
            void Apply()
            {
                // A provider that answers with nothing (Seerr timed out, an error) keeps the row it has: a failure isn't an empty service.
                var next = new Dictionary<string, IReadOnlyList<HomeCard>>();
                for (var i = 0; i < Providers.All.Count; i++)
                {
                    var title = HomeData.ServiceRowTitle(Providers.All[i]);
                    next[title] = all[i].Count == 0 && _services.TryGetValue(title, out var kept) ? kept : all[i];
                }
                _services = next;
                if (_browser.RowCount == 0) return; // the first Build includes them
                var rows = CurrentRows().Where(r => HomeData.ServiceOfRow(r.Title) == null).ToList();
                rows.AddRange(ServiceRowsNow());
                RebuildIfChanged(rows.OrderBy(r => RowRank(r.Title)).ToList());
            }
            Dispatcher.UIThread.Post(Apply);
        }

        private IEnumerable<(string, string, CardShape, IReadOnlyList<HomeCard>)> ServiceRowsNow() =>
            _services.Select(s => (s.Key, s.Key, CardShape.Poster, s.Value));

        /// <summary>Something was added to (or removed from) the watchlist: refresh that row in place, adding or dropping it as needed.</summary>
        public async Task RefreshWatchlistAsync()
        {
            IReadOnlyList<HomeCard> cards;
            try { cards = await _ctx.Home.WatchlistOrThrowAsync(); }
            catch (Exception ex) { Console.WriteLine($"[Home] Watchlist refresh failed: {ex.Message}"); return; }
            void Apply()
            {
                if (_browser.RowCount == 0) return; // still loading: the first load reads the current list
                var rows = CurrentRows().Where(r => r.Title != "Your watchlist").ToList();
                rows.Add(("Your watchlist", "In your watchlist", CardShape.Poster, cards));
                RebuildIfChanged(rows.OrderBy(r => RowRank(r.Title)).ToList());
            }
            Dispatcher.UIThread.Post(Apply);
        }

        private const string DownloadsRow = "Downloads";
        /// <summary>How long Downloads is left alone before the background refresh asks Seerr again (tests shorten it).</summary>
        public TimeSpan DownloadsEvery { get; set; } = TimeSpan.FromSeconds(45);
        private DateTime _downloadsAt = DateTime.MinValue;
        private IReadOnlyList<HomeCard> _downloads = Array.Empty<HomeCard>();

        /// <summary>Puts Downloads (what's been requested, newest first, and where each has got to) after the watchlist; not more often than <see cref="DownloadsEvery"/>.</summary>
        public async Task RefreshDownloadsAsync()
        {
            if (DateTime.UtcNow - _downloadsAt < DownloadsEvery) return;
            _downloadsAt = DateTime.UtcNow;
            IReadOnlyList<HomeCard> cards;
            try { cards = await _ctx.Home.DownloadsOrThrowAsync(); }
            catch (Exception ex) { Console.WriteLine($"[Home] Downloads failed: {ex.Message}"); return; }
            void Apply()
            {
                _downloads = cards;
                if (_browser.RowCount == 0) return; // the first Build includes it
                var rows = CurrentRows().Where(r => r.Title != DownloadsRow).ToList();
                rows.Add((DownloadsRow, DownloadsRow, CardShape.Poster, cards));
                RebuildIfChanged(rows.OrderBy(r => RowRank(r.Title)).ToList());
            }
            Dispatcher.UIThread.Post(Apply); // always queued, so it lands after the first Build that LoadRowsAsync posts
        }

        /// <summary>What's playing goes first in the first row, so one OK from Home goes back to it.</summary>
        private IEnumerable<(string Title, string Eyebrow, CardShape Shape, IReadOnlyList<HomeCard> Cards)> WithNowPlaying(
            IEnumerable<(string Title, string Eyebrow, CardShape Shape, IReadOnlyList<HomeCard> Cards)> rows)
        {
            var list = rows.Select(r => (r.Title, r.Eyebrow, r.Shape, (IReadOnlyList<HomeCard>)r.Cards.Where(c => c.Badge != "playing").ToList())).ToList();
            if (_ctx.NowPlaying is not { } now) return list;
            if (list.Count == 0 || list[0].Shape != CardShape.Wide) list.Insert(0, ("Continue watching", "Continue watching", CardShape.Wide, Array.Empty<HomeCard>()));
            var first = list[0];
            list[0] = (first.Title, first.Item2, first.Shape, first.Item4.Where(c => c.Id != now.Id).Prepend(now).ToList());
            return list;
        }

        /// <summary>The rows' data as shown now.</summary>
        public List<(string Title, string Eyebrow, CardShape Shape, IReadOnlyList<HomeCard> Cards)> CurrentRows() => _browser.CurrentRows();

        /// <summary>
        /// Brings Home up to date, with what's playing first (see <see cref="RowBrowser.RebuildIfChanged"/>): cards are updated in
        /// place where the rows are the same, and kept even when they aren't.
        /// </summary>
        private bool RebuildIfChanged(IEnumerable<(string Title, string Eyebrow, CardShape Shape, IReadOnlyList<HomeCard> Cards)> rows)
        {
            var rebuilt = _browser.RebuildIfChanged(WithNowPlaying(rows));
            if (rebuilt) Unsettled();
            return rebuilt;
        }

        /// <summary>Shows these rows, with what's playing first, keeping the lit card lit.</summary>
        public void Build(IEnumerable<(string Title, string Eyebrow, CardShape Shape, IReadOnlyList<HomeCard> Cards)> rows)
        {
            _browser.Build(WithNowPlaying(rows));
            Unsettled();
        }

        /// <summary>Over the video, the hero says what's playing (until a key moves the lit card).</summary>
        private HeroContent? NowPlayingHero()
        {
            if (!_browser.OverVideo || _ctx.Playback.Current is not { } now) return null;
            if (now.Kind == "live")
            {
                var prog = _ctx.Programme;
                return new HeroContent("playing:" + now.ItemId + prog?.Id, null, $"● Live · Now playing on {now.Channel?.Name}", prog?.Title ?? now.Title,
                    prog != null ? $"{prog.Start.LocalDateTime:HH:mm}–{prog.End.LocalDateTime:HH:mm}{_browser.MinLeft(prog)}" : null, prog?.Synopsis);
            }
            var pb = _ctx.Playback;
            var ends = pb.Duration > TimeSpan.Zero ? $"Ends at {DateTime.Now + (pb.Duration - pb.Position):HH:mm}" : null;
            return new HeroContent("playing:" + now.ItemId, null, "Now playing", now.Title, string.Join("  ·  ", new[] { _ctx.NowPlaying?.Sublabel, ends }.Where(x => !string.IsNullOrEmpty(x))), _ctx.NowPlaying?.Synopsis);
        }

        public bool OnAction(UiAction a, bool repeat)
        {
            Unsettled();
            if (_browser.RowCount == 0) return a != UiAction.Up && a != UiAction.Back && InputMap.DigitOf(a) == null; // digits are channel numbers: not ours to swallow
            return _browser.OnAction(a);
        }

        public void OnShow()
        {
            _browser.OverVideo = _ctx.Nav.State.Video != null;
            _browser.ForgetHero();
            // Put what's playing (or take what stopped) at the front of the first row.
            if (_browser.RowCount > 0)
            {
                // Coming back (from a page or a video) keeps the card you left on: it's found again by id even when
                // what's playing joins the front of the first row.
                RebuildIfChanged(CurrentRows());
            }
            _ = RefreshUpNextAsync(); _ = RefreshOnNowAsync(); _ = RefreshDownloadsAsync(); _ = RefreshServiceRowsAsync(); _ = RefreshTodayAsync();
            _browser.Layout();
            _warmedFor = null; // shown again (back from a page): a new batch, so what's forward of the viewer is warmed first
            Unsettled();
        }

        /// <summary>A key press or new rows: (re)start the wait for Home to settle.</summary>
        private void Unsettled()
        {
            _settle?.Dispose();
            _settle = _ctx.Warm == null ? null : _ctx.Timers.After(SettleAfter, Settled);
        }

        /// <summary>
        /// Home has settled: warm the pages its cards open, in row order (one hop; channels and cards that play are skipped). Only while
        /// Home is what's on screen, and only when those pages changed or Home was shown again.
        /// </summary>
        private void Settled()
        {
            _settle = null;
            var st = _ctx.Nav.State;
            if (_ctx.Warm is not { } warm || st.Place != Place.Home || st.Pages.Count > 0 || (st.Video != null && st.AtVideo)) return;
            var pages = Warmer.TitlesOf(CurrentRows().SelectMany(r => r.Cards));
            var signature = string.Join("\n", pages.Select(t => t.Key));
            if (pages.Count == 0 || signature == _warmedFor) return;
            _warmedFor = signature;
            warm.PageOpened("home", pages, Array.Empty<CatalogueTitle>());
        }
        public void OnFocusIn() => _browser.Lit = true;
        public void OnFocusOut() => _browser.Lit = false;

        /// <summary>The Home key: back to the first card of Continue watching.</summary>
        public void Reset() => _browser.Reset();

        /// <summary>Back on Home: light the first card of the first row (what's playing, if anything). False when it's already lit there.</summary>
        public bool BackToStart()
        {
            if (_browser.Position == (0, 0) && _browser.Lit) return false;
            _browser.Reset();
            return true;
        }

        /// <summary>
        /// What's on changes through the day: refresh On now in place (the lit card stays lit). A row that was never there (the tuner
        /// hadn't answered at start-up) is added where it belongs, and the channels everything else uses are taken from it.
        /// </summary>
        public async Task RefreshOnNowAsync()
        {
            IReadOnlyList<HomeCard> cards;
            try { cards = await _ctx.Home.OnNowAsync(_ctx.Now()); }
            catch (Exception ex) { Console.WriteLine($"[Home] On now refresh failed: {ex.Message}"); return; }
            if (cards.Count == 0) return;
            void Apply()
            {
                if (_browser.RowCount == 0) return; // still loading: the first load reads On now itself
                var rows = CurrentRows();
                var i = rows.FindIndex(r => r.Title == "On now");
                if (i < 0 || _ctx.Channels.Count == 0 || !cards.Select(c => c.Id).SequenceEqual(rows[i].Cards.Select(c => c.Id)) || cards.Zip(rows[i].Cards).Any(p => p.First.Programme?.Id != p.Second.Programme?.Id))
                    _ctx.Channels = cards.Where(c => c.Channel != null).Select(c => c.Channel!).ToList();
                if (i < 0) rows.Add(("On now", "On now", CardShape.Wide, cards));
                else rows[i] = (rows[i].Title, rows[i].Eyebrow, rows[i].Shape, cards);
                RebuildIfChanged(rows.OrderBy(r => RowRank(r.Title)).ToList());
            }
            if (Dispatcher.UIThread.CheckAccess()) Apply(); else Dispatcher.UIThread.Post(Apply);
        }

        private async Task RefreshUpNextAsync()
        {
            if (_browser.RowCount == 0 || CurrentRows()[0].Title != "Continue watching") return;
            IReadOnlyList<HomeCard> cards;
            try { cards = await _ctx.Home.UpNextOrThrowAsync(); }
            catch (Exception ex) { Console.WriteLine($"[Home] Continue watching refresh failed: {ex.Message}"); return; } // keep what's shown
            Dispatcher.UIThread.Post(() =>
            {
                if (_browser.RowCount == 0) return;
                var rows = CurrentRows();
                rows[0] = (rows[0].Title, rows[0].Eyebrow, rows[0].Shape, cards);
                RebuildIfChanged(rows);
            });
        }
    }
}
