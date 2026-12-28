using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Baird.NewUi.Adapters;
using Baird.NewUi.Controls;
using Baird.NewUi.Core;
using Baird.NewUi.Model;
using Baird.NewUi.Theme;
using MenuItem = Baird.NewUi.Theme.MenuItem;

namespace Baird.NewUi.Screens
{
    /// <summary>
    /// A provider page's route parameters when it's narrowed to a <paramref name="Scope"/> (a Disney+ brand); a page opened
    /// from Home has the bare provider key as its parameter instead.
    /// </summary>
    /// <param name="Open">A title chosen from the provider's row on Home: the space is entered (its opening plays) and the title's page
    /// opens inside it once the opening has gone. Back from that page returns to the space.</param>
    public sealed record ProviderPageParams(string ProviderKey, ProviderScope? Scope, HomeCard? Open = null);

    /// <summary>Where a provider page's focus is: on the rows (a card lit), on the hero's buttons, or on the header's menu.</summary>
    public enum ProviderFocus { Rows, Buttons, Menu }

    /// <summary>
    /// A streaming service's own page, a "space" in its look (<see cref="ProviderSkin"/>): its ground, its wordmark (or logo)
    /// top left with its menu words, then its rows of titles (Continue watching, trending, new, genres), in its order and by its
    /// names, as its own tiles, under its own style of hero (<see cref="ProviderHero"/>) describing the lit card. OK plays what can play and opens the rest inside the
    /// provider (its copy first). ▴ from the first row lights the hero's buttons (Play, More info, the watchlist), then the
    /// header's menu; ▾ comes back down, and Back returns to the card that was lit. Back is the shell's (no Back chip here: the logo sits where it would); the lit card stays
    /// where it was when the page comes back. Its signature rows: a Top 10 with ranked posters, Disney+'s brand tiles (each opens
    /// a brand page: this page narrowed to that brand, pushed, so Back returns to the tile), iPlayer's category pills (choosing one
    /// swaps the rows below it, without leaving the page) and live channels (OK plays the channel).
    /// </summary>
    public sealed class ProviderPage : IScreen
    {
        /// <summary>Channel 4's box sets are bigger tiles than its other rows'.</summary>
        private const double BoxSetScale = 1.3;
        private static readonly ConcurrentDictionary<string, Bitmap> Wordmarks = new();

        private readonly NewUiContext _ctx;
        private readonly Provider _p;
        /// <summary>The brand this page is narrowed to (null: the whole space).</summary>
        private readonly ProviderScope? _scope;
        private readonly SpaceLook _look;
        /// <summary>The whole space's rows (or the brand's), as last loaded.</summary>
        private IReadOnlyList<ProviderRow> _rows = Array.Empty<ProviderRow>();
        /// <summary>The chosen category pill, and its rows (shown below the pills instead of the space's own); Featured is the space's own.</summary>
        private string _category = FeaturedPill;
        private IReadOnlyList<ProviderRow>? _categoryRows;
        private const string FeaturedPill = "category:featured";
        private readonly ProviderSkin _skin;
        private readonly RowBrowser _browser;
        private readonly Panel _root = new();
        /// <summary>
        /// The page's own content (hero, rows, header, notes), under the opening: not drawn while the opening covers it (the
        /// Pi needn't draw a page no one can see every frame), drawn again as soon as the opening starts to go.
        /// </summary>
        private readonly Panel _content = new() { Name = "pageContent" };
        private readonly TextBlock _empty;
        /// <summary>Under the pills, when the chosen category has nothing (or didn't answer): "Nothing in Drama right now".</summary>
        private readonly TextBlock _categoryNote;
        /// <summary>What each row shown is, by the title it's shown under.</summary>
        private readonly Dictionary<string, ProviderRowKind> _kindOf = new();
        /// <summary>The hero's backdrop, one for the page: each hero places it, and it changes picture (crossfading) after <see cref="PictureDelay"/>.</summary>
        private readonly ArtImage _picture = new() { Name = "heroPicture" };
        private IDisposable? _pictureSwap;
        /// <summary>The hero's Play while it looks the title up (<see cref="PlayAsync"/>): cancelled when the page is covered or gone.</summary>
        private CancellationTokenSource? _playing;
        /// <summary>The backdrop follows the lit card after this pause, so a held key doesn't load and crossfade a picture per step.</summary>
        internal static readonly TimeSpan PictureDelay = TimeSpan.FromMilliseconds(300);
        /// <summary>Whether the viewer has moved the lit card yet: until then every rebuild lights the first card.</summary>
        private bool _moved;
        /// <summary>The branded opening while it shows (keys skip it); null once it's gone.</summary>
        private ProviderOpening? _opening;
        /// <summary>The opening that played, kept so going stops its sound if it's still ringing on.</summary>
        private ProviderOpening? _played;
        /// <summary>When the page was made (OK pressed on Home), on <see cref="ProviderOpening.Now"/>'s clock: the opening logs its start against it.</summary>
        private readonly double _madeAt = ProviderOpening.Now();
        /// <summary>Told of its opening once made, before it plays (tests).</summary>
        internal Action<ProviderOpening>? OpeningMade { get; set; }
        /// <summary>The clock its opening runs on (null: the real one); tests set it before the page is shown.</summary>
        internal Func<double>? OpeningClock { get; set; }
        /// <summary>A key skipped the opening: its repeats (it's still held) are swallowed until a fresh press.</summary>
        private bool _skipKeyHeld;
        /// <summary>Shown before: a later show is a return (Back, the end of a video), which never replays the opening.</summary>
        private bool _shown;
        /// <summary>Gone for good (<see cref="Destroy"/>): rows that come after that are never built.</summary>
        private bool _destroyed;
        private ProviderFocus _focus = ProviderFocus.Rows;
        /// <summary>The lit button (in <see cref="ProviderFocus.Buttons"/>) and menu item (in <see cref="ProviderFocus.Menu"/>).</summary>
        private int _button, _menuAt;
        /// <summary>The header's menu items as drawn (none on a brand page).</summary>
        private readonly List<(MenuItem Item, Border View, TextBlock Words)> _menu = new();
        /// <summary>The hero as last drawn: its buttons are what <see cref="ProviderFocus.Buttons"/> lights.</summary>
        private Control? _heroView;
        /// <summary>A watchlist change is under way (a second press is ignored until it's done).</summary>
        private bool _toggling;

        public Control View => _root;
        public Control? LitElement => _focus switch
        {
            ProviderFocus.Buttons => Buttons() is { Count: > 0 } b ? b[Math.Min(_button, b.Count - 1)].View : null,
            ProviderFocus.Menu => _menu.Count > 0 ? _menu[_menuAt].View : null,
            _ => _browser.LitElement,
        };
        /// <summary>Where the focus is: the rows, the hero's buttons or the menu.</summary>
        public ProviderFocus Focus => _focus;
        /// <summary>Completes once the rows (or the empty message) are on screen.</summary>
        public Task Loaded { get; }
        public IReadOnlyList<string> RowTitles => _browser.CurrentRows().Select(r => r.Title).ToList();
        /// <summary>Narrowed to a brand (a page pushed from a brand tile) or a menu word's page: no opening, as it's the same space.</summary>
        public bool Scoped => _scope != null;
        /// <summary>A title to open inside the space as it's entered (<see cref="ProviderPageParams.Open"/>), once its opening has gone.</summary>
        public HomeCard? Then { get; init; }
        /// <summary>Covered by something else (<see cref="OnHide"/>): a title waiting on the opening isn't opened over whatever that is.</summary>
        private bool _covered;
        /// <summary>A menu word's page (TV Shows, My List, Categories...): its rows are shown as its sources give them, none left out.</summary>
        private bool MenuPage => _scope?.Kind is { } kind && kind != MenuTarget.Home;

        /// <summary>
        /// The page for a "provider" route: its parameter is the provider's key (the whole space, from Home) or a
        /// <see cref="ProviderPageParams"/> (a brand page, named by the route's title). Null for anything else.
        /// </summary>
        public static ProviderPage? For(NewUiContext ctx, PageRef page) => page switch
        {
            { Name: Navigator.ProviderPage, Params: string key } when Providers.ByKey(key) is { } p => new ProviderPage(ctx, p),
            { Name: Navigator.ProviderPage, Params: ProviderPageParams { Scope: null } pp } when Providers.ByKey(pp.ProviderKey) is { } p => new ProviderPage(ctx, p) { Then = pp.Open },
            { Name: Navigator.ProviderPage, Params: ProviderPageParams pp } when Providers.ByKey(pp.ProviderKey) is { } p => new ProviderPage(ctx, p, pp.Scope, page.Title),
            _ => null,
        };

        public ProviderPage(NewUiContext ctx, Provider p, ProviderScope? scope = null, string? scopeName = null)
        {
            _ctx = ctx;
            _p = p;
            _scope = scope;
            _skin = ProviderSkins.For(p);
            _look = new SpaceLook(ProviderAssets.TitleFont(_skin.Key), ProviderAssets.BodyFont(_skin.Key), _skin.Ground, _skin.Accent,
                _skin.Key == "netflix" ? Color.Parse("#8C8C8C") : _skin.Accent);
            _root.Background = Ground(_skin);
            _browser = new RowBrowser(ctx)
            {
                ScrimTint = _skin.GroundEnd,
                EmptyHero = new HeroContent("empty:" + p.Key, null, "", "", $"Loading what's on {p.Name}…", null),
                HeroFor = Hero,
                HeroRenderer = (hero, card, limit) =>
                {
                    ShowPicture(hero.Image);
                    _heroView = ProviderHero.Build(_skin, hero, card, limit, _picture, card != null && OnWatchlist(card));
                    if (_focus == ProviderFocus.Buttons) // a new hero while its buttons are lit (the rows came again)
                    {
                        var count = ProviderHero.ButtonsOf(_heroView).Count;
                        _button = Math.Min(_button, Math.Max(0, count - 1));
                        LightButtons();
                        // No buttons now (a brand tile, pill or channel came under them): up to the menu, else back to the rows,
                        // once this hero is in place.
                        if (count == 0) Dispatcher.UIThread.Post(() =>
                        {
                            if (_focus == ProviderFocus.Buttons && Buttons().Count == 0) FocusOn(_menu.Count > 0 ? ProviderFocus.Menu : ProviderFocus.Rows);
                        });
                    }
                    return _heroView;
                },
                TilesFor = title => new RowTiles(_skin.Tiles, _skin.Key == "channel4" && _kindOf.GetValueOrDefault(title, ProviderRowKind.Genre) == ProviderRowKind.Trending ? BoxSetScale : 1, _look),
            };
            _browser.Activated += (card, _) => Open(card);
            // Hold OK on a tile: its options inside this space (a brand tile or category pill has none); Continue watching's can also forget it.
            _browser.Held += (card, row) =>
            {
                if (card.Kind is CardKind.Brand or CardKind.Category) return;
                var upNext = _kindOf.GetValueOrDefault(row, ProviderRowKind.Genre) == ProviderRowKind.ContinueWatching;
                _ctx.Nav.OpenOverlay(new OverlayRef(ItemActions.ProviderOverlay, new ProviderItem(card, _p.Key, upNext)));
            };
            _browser.Moved += () => _moved = true;
            _empty = new TextBlock
            {
                Text = scope?.Kind switch
                {
                    MenuTarget.Live => "Nothing on live right now",
                    { } kind when kind != MenuTarget.Home => $"Nothing in {scopeName} yet",
                    _ => $"Nothing to show from {p.Name} yet",
                },
                FontSize = T.Body,
                Foreground = T.Text2,
                IsVisible = false,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            _categoryNote = new TextBlock
            {
                Name = "categoryNote",
                FontSize = T.Body,
                FontFamily = ProviderAssets.BodyFont(_skin.Key),
                Foreground = T.Text2,
                IsVisible = false,
                IsHitTestVisible = false,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
            };
            _content.Children.Add(_browser.View);
            _content.Children.Add(Header(p, _skin, scope != null ? scopeName ?? "" : null, _menu));
            _content.Children.Add(_empty);
            _content.Children.Add(_categoryNote);
            _root.Children.Add(_content);
            _browser.Layout(); // the loading hero until the rows come
            Loaded = LoadAsync();
        }

        /// <summary>
        /// What the hero says for the lit card, its picture the larger backdrop. Over a brand tile or a category pill (nothing to
        /// describe: OK opens a page or changes the rows) it features the first title of the space's trending row (else of the
        /// first row with titles), picture and all; the lit card still decides there are no buttons.
        /// </summary>
        private HeroContent Hero(HomeCard card, string eyebrow)
        {
            if (card.Kind is CardKind.Brand or CardKind.Category && Featured() is { } f)
            {
                var featured = _browser.CardHero(f.Card, f.Eyebrow);
                return Large(featured with { Key = "featured:" + featured.Key });
            }
            return Large(_browser.CardHero(card, eyebrow));
        }

        /// <summary>The title a brand tile or category pill's hero features, with its row's eyebrow; null if no row has titles.</summary>
        private (HomeCard Card, string Eyebrow)? Featured()
        {
            var rows = _browser.CurrentRows();
            return Featured(rows.Select(r => (_kindOf.GetValueOrDefault(r.Title, ProviderRowKind.Genre), r.Cards)).ToList(), 1) is { } f
                ? (f.Titles[0], rows[f.Row].Eyebrow) : null;
        }

        /// <summary>
        /// What a space features (the TV's hero over a brand tile or category pill, the phone's hero): the first
        /// <paramref name="count"/> titles of its trending row, else of the first row with titles, and which row that is; null if
        /// no row has titles. Brand tiles, category pills and channels aren't titles.
        /// </summary>
        public static (int Row, IReadOnlyList<HomeCard> Titles)? Featured(IReadOnlyList<(ProviderRowKind Kind, IReadOnlyList<HomeCard> Cards)> rows, int count)
        {
            static bool IsTitle(HomeCard c) => c.Kind is not (CardKind.Brand or CardKind.Category or CardKind.Channel);
            (int, IReadOnlyList<HomeCard>)? first = null;
            for (var i = 0; i < rows.Count; i++)
            {
                var titles = rows[i].Cards.Where(IsTitle).Take(count).ToList();
                if (titles.Count == 0) continue;
                if (rows[i].Kind == ProviderRowKind.Trending) return (i, titles);
                first ??= (i, titles);
            }
            return first;
        }

        /// <summary>A TMDB backdrop at the hero's size (w1280; tiles keep the w780 they're given), the rest as they are.</summary>
        internal static HeroContent Large(HeroContent h) =>
            h.Image is { } image && image.StartsWith(TmdbW780, StringComparison.Ordinal)
                ? h with { Image = TmdbW1280 + image[TmdbW780.Length..], Key = h.Key.Replace(TmdbW780, TmdbW1280, StringComparison.Ordinal) }
                : h;

        private const string TmdbW780 = "https://image.tmdb.org/t/p/w780/", TmdbW1280 = "https://image.tmdb.org/t/p/w1280/";

        /// <summary>The backdrop shows <paramref name="image"/> after <see cref="PictureDelay"/> (at once for the first); a later ask replaces a waiting one.</summary>
        private void ShowPicture(string? image)
        {
            _pictureSwap?.Dispose();
            _pictureSwap = null;
            if (image == _picture.Url) return;
            if (_picture.Url == null && _picture.Opacity == 0) { _picture.SetUrl(image); return; } // nothing showing yet: no reason to wait
            _pictureSwap = DispatcherTimer.RunOnce(() => _picture.SetUrl(image), PictureDelay);
        }

        /// <summary>The space's ground: top to bottom, or (Disney+) radiating from the top centre.</summary>
        internal static IBrush Ground(ProviderSkin s) => s.RadialGround
            ? new RadialGradientBrush
            {
                Center = new RelativePoint(0.5, 0, RelativeUnit.Relative),
                GradientOrigin = new RelativePoint(0.5, 0, RelativeUnit.Relative),
                RadiusX = new RelativeScalar(1, RelativeUnit.Relative),
                RadiusY = new RelativeScalar(1, RelativeUnit.Relative),
                GradientStops = { new GradientStop(s.Ground, 0), new GradientStop(s.GroundEnd, 1) },
            }
            : new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                GradientStops = { new GradientStop(s.Ground, 0), new GradientStop(s.GroundEnd, 1) },
            };

        /// <summary>
        /// Top left, where the Back chip would be: the wordmark (else the logo), then the menu (each item added to
        /// <paramref name="menu"/>, lit by an underline in the accent), or on a brand page the brand's name.
        /// </summary>
        private static Control Header(Provider p, ProviderSkin s, string? scopeName, List<(MenuItem, Border, TextBlock)> menu)
        {
            var header = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 36,
                Margin = new Thickness(T.SafeX, 48, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
            };
            header.Children.Add(Logo(p));
            var font = ProviderAssets.BodyFont(s.Key);
            if (scopeName != null)
            {
                header.Children.Add(new TextBlock { Name = "scopeName", Text = scopeName, FontSize = 40, FontWeight = FontWeight.Bold, FontFamily = font, Foreground = T.Text, VerticalAlignment = VerticalAlignment.Center });
                return header;
            }
            foreach (var item in s.Menu)
            {
                var words = new TextBlock { Text = item.Label, FontSize = 24, FontFamily = font, Foreground = T.Text2 };
                // The underline's room is kept above too, so lighting an item moves nothing and the words stay centred.
                var view = new Border { Name = "menuItem", Child = words, BorderBrush = Brushes.Transparent, BorderThickness = new Thickness(0, 0, 0, 3), Padding = new Thickness(0, 3, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                menu.Add((item, view, words));
                header.Children.Add(view);
            }
            return header;
        }

        /// <summary>The space's mark, top left: its wordmark, else its logo.</summary>
        internal static Control Logo(Provider p) => Wordmark(p.Key) is { } mark
            ? new Image { Name = "wordmark", Source = mark, Height = 64, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center }
            : ProviderIcon.Create(p, 64);

        /// <summary>The service's wordmark, decoded once; null if it has none.</summary>
        private static Bitmap? Wordmark(string key)
        {
            if (ProviderAssets.Wordmark(key) is not { } uri) return null;
            try
            {
                return Wordmarks.GetOrAdd(key, _ =>
                {
                    using var stream = AssetLoader.Open(uri);
                    return new Bitmap(stream);
                });
            }
            catch (Exception ex) { Console.WriteLine($"[Provider] {key} wordmark: {ex.Message}"); return null; }
        }

        /// <summary>
        /// The rows as the space shows them: in its order (kinds it doesn't list are left out; a menu word's page keeps every
        /// row, in its sources' order, so ITVX's Categories keeps its pills), under its names (genre rows keep theirs), as wide 16:9 tiles, the Top 10 as ranked posters and the categories as pills (the chosen one
        /// marked "selected").
        /// </summary>
        private IEnumerable<(string Title, string Eyebrow, CardShape Shape, IReadOnlyList<HomeCard> Cards)> AsRows(IReadOnlyList<ProviderRow> rows)
        {
            _kindOf.Clear();
            var shown = new List<(string, string, CardShape, IReadOnlyList<HomeCard>)>();
            foreach (var r in Arrange(_skin, rows, MenuPage))
            {
                _kindOf[r.Title] = r.Kind;
                var shape = r.Kind switch { ProviderRowKind.Top10 => CardShape.Ranked, ProviderRowKind.CategoryPills => CardShape.Pill, _ => CardShape.Wide };
                var cards = r.Kind == ProviderRowKind.CategoryPills ? r.Cards.Select(c => c with { Badge = c.Id == _category ? "selected" : null }).ToList() : r.Cards;
                shown.Add((r.Title, r.Title, shape, cards));
            }
            return shown;
        }

        /// <summary>
        /// A space's rows in its order and under its names (the TV's and the phone's): kinds it doesn't list are left out, same-kind
        /// rows (genres) keep their order; on a menu word's page (<paramref name="menuPage"/>) every row stays, in its sources' order.
        /// Genre rows keep their own titles; of two rows under one name, the first.
        /// </summary>
        public static IReadOnlyList<ProviderRow> Arrange(ProviderSkin skin, IReadOnlyList<ProviderRow> rows, bool menuPage)
        {
            int Rank(ProviderRowKind k) { for (var i = 0; i < skin.RowOrder.Count; i++) if (skin.RowOrder[i] == k) return i; return int.MaxValue; }
            IEnumerable<ProviderRow> ordered = menuPage ? rows : rows.Where(r => Rank(r.Kind) != int.MaxValue).OrderBy(r => Rank(r.Kind)); // a stable sort
            var seen = new HashSet<string>();
            var shown = new List<ProviderRow>();
            foreach (var r in ordered)
            {
                var title = r.Kind != ProviderRowKind.Genre && skin.RowNames.TryGetValue(r.Kind, out var name) ? name : r.Title;
                if (seen.Add(title)) shown.Add(r with { Title = title });
            }
            return shown;
        }

        /// <summary>
        /// Shows the space's rows as last loaded, or with a category chosen, its pills and that category's rows. Until the viewer
        /// moves, a rebuild lights the first card (rows arrive in any order); after, the lit card stays lit.
        /// </summary>
        private void Show(IReadOnlyList<ProviderRow> rows)
        {
            if (_destroyed) return; // its rows came after it went: building them would be a long pass on the UI thread for nothing
            _rows = rows;
            var shown = _categoryRows is { } chosen ? rows.Where(r => r.Kind == ProviderRowKind.CategoryPills).Concat(chosen).ToList() : rows;
            _browser.RebuildIfChanged(AsRows(shown), keepLit: _moved);
        }

        /// <summary>
        /// A category pill chosen: it's marked at once; the rows below the pills become that category's when they come (Featured:
        /// the space's own again), the pills stay; no navigation. A category with nothing (or no answer) says so under the pills.
        /// A slower answer for a pill since left is dropped.
        /// </summary>
        private async Task ChooseCategoryAsync(HomeCard pill)
        {
            _category = pill.Id;
            _moved = true; // the pill stays lit as the rows change
            _categoryNote.IsVisible = false;
            var scope = ProviderScope.Of(pill);
            if (scope == null) { _categoryRows = null; Show(_rows); return; }
            Show(_rows); // the chosen pill is marked now; the rows below change when the category's come
            IReadOnlyList<ProviderRow> rows = Array.Empty<ProviderRow>();
            try { if (_ctx.Providers is { } data) rows = await data.RowsAsync(_p, scope); }
            catch (Exception ex) { Console.WriteLine($"[Provider] {_p.Name} {pill.Label} failed: {ex.Message}"); }
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (_category != pill.Id) return;
                _categoryRows = rows;
                Show(_rows);
                ShowEmpty();
                if (rows.Count == 0) ShowCategoryNote($"Nothing in {pill.Label} right now");
            });
        }

        /// <summary>The note, under the pills (placed once they're laid out).</summary>
        private void ShowCategoryNote(string text)
        {
            _categoryNote.Text = text;
            Dispatcher.UIThread.Post(() =>
            {
                if (_categoryNote.Text != text) return;
                var pills = _browser.LitElement is { } lit && lit.TranslatePoint(new Point(0, lit.Bounds.Height), _root) is { } below ? below.Y : T.H / 2;
                _categoryNote.Margin = new Thickness(T.SafeX, pills + 48, 0, 0);
                _categoryNote.IsVisible = true;
            }, DispatcherPriority.Background);
        }

        /// <summary>
        /// Each source's rows go up as they come (Continue watching needn't wait for Seerr), in the space's order (see
        /// <see cref="Show"/> for which card is lit); the loading hero stays until the first rows, and "nothing to show" waits until every source has answered.
        /// While the opening plays none of this starts (no fetching, no rows or pictures to build under it): the rows are asked
        /// for once it's nearly over (off the UI thread), and built once it's gone (or skipped, or ended): building them is one
        /// long pass on the UI thread, a frozen frame had it run while the opening moved. With no opening it starts at once.
        /// </summary>
        private async Task LoadAsync()
        {
            // Shown first (the page is made and shown in the same pass): OnShow decides whether an opening plays.
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            var opening = _opening;
            if (opening != null) await opening.NearlyOver;
            var gone = opening?.Gone ?? Task.CompletedTask;
            // Rows that came while the opening was still on: the latest, built once it's gone (on the UI thread, as are these).
            IReadOnlyList<ProviderRow>? early = null;
            void Arrived(IReadOnlyList<ProviderRow> soFar) => Dispatcher.UIThread.Post(() =>
            {
                if (soFar.Count == 0) return;
                if (!gone.IsCompleted) { early = soFar; return; }
                early = null;
                Show(soFar);
            });
            var fetch = FetchAsync(Arrived);
            await gone;
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (fetch.IsCompleted || early is not { } soFar) return; // all in: built once, below
                early = null;
                Show(soFar);
            });
            var rows = await fetch;
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                Show(rows);
                ShowEmpty();
            });
        }

        /// <summary>The page's rows from every source (none, should they fail), each source's as it comes to <paramref name="arrived"/>.</summary>
        private async Task<IReadOnlyList<ProviderRow>> FetchAsync(Action<IReadOnlyList<ProviderRow>> arrived)
        {
            try { if (_ctx.Providers is { } data) return await data.RowsAsync(_p, _scope, progress: arrived); }
            catch (Exception ex) { Console.WriteLine($"[Provider] {_p.Name} failed: {ex.Message}"); }
            return Array.Empty<ProviderRow>();
        }

        /// <summary>No rows: the message instead of the hero and rows.</summary>
        private void ShowEmpty()
        {
            if (_destroyed) return;
            var none = _browser.RowCount == 0;
            _empty.IsVisible = none;
            _browser.View.IsVisible = !none;
        }

        /// <summary>
        /// Shown again (back from a show page or the video): Continue watching may have moved on; the lit card stays lit. An empty
        /// answer keeps what's shown rather than blank the page, except on the watchlist's page, where it means the last title
        /// was taken off.
        /// </summary>
        private async Task RefreshAsync()
        {
            if (_ctx.Providers is not { } data) return;
            IReadOnlyList<ProviderRow> rows;
            try { rows = await data.RowsAsync(_p, _scope); }
            catch (Exception ex) { Console.WriteLine($"[Provider] {_p.Name} refresh failed: {ex.Message}"); return; }
            Dispatcher.UIThread.Post(() =>
            {
                if (rows.Count == 0 && _scope?.Kind != MenuTarget.Watchlist) return;
                Show(rows);
                ShowEmpty();
            });
        }

        /// <summary>
        /// OK on a card: a live channel plays; a brand tile opens its brand page; a category pill swaps the rows below it; what
        /// can play here plays; the rest opens as a show page inside this provider.
        /// </summary>
        private void Open(HomeCard card)
        {
            switch (card.Kind)
            {
                case CardKind.Channel: _ctx.Activate(card); return;
                case CardKind.Brand:
                    if (ProviderScope.Of(card) is { } brand) _ctx.Nav.OpenPage(new PageRef(Navigator.ProviderPage, new ProviderPageParams(_p.Key, brand), card.Label));
                    return;
                case CardKind.Category: _ = ChooseCategoryAsync(card); return;
            }
            if (card.Via != PlayVia.None && card.StreamUrl != null && card.Kind != CardKind.Series) { _ctx.Activate(card); return; }
            _ctx.OpenShow(ShowData.FromCard(card) with { PreferService = _p.Service });
        }

        /// <summary>The title chosen from Home's row for this provider: its page, inside the space, once the opening is gone (skipped or not).</summary>
        private void OpenOnceEntered(HomeCard card)
        {
            // Its page, even for a card that could play as it is (Tubi's own films): the row promised the title's page.
            void Go() { if (!_destroyed && !_covered) { if (card.Kind is CardKind.Film or CardKind.Series) _ctx.OpenShow(ShowData.FromCard(card) with { PreferService = _p.Service }); else Open(card); } }
            if (_played is not { } opening) { Go(); return; }
            _ = opening.Gone.ContinueWith(_ => Dispatcher.UIThread.Post(Go), TaskScheduler.Default);
        }

        /// <summary>The space's opening over the page, gone by itself after a moment or at a key.</summary>
        private void PlayOpening()
        {
            var opening = OpeningClock is { } clock
                ? new ProviderOpening(_skin, _ctx.Sounds) { Clock = clock, OkAt = clock() }
                : new ProviderOpening(_skin, _ctx.Sounds) { OkAt = _madeAt };
            OpeningMade?.Invoke(opening);
            _opening = _played = opening;
            // Background work already queued (Home's warming, yt-dlp) waits until it's gone however it ends: only the page's
            // own rows build under its fade-out.
            var hold = _ctx.HoldForOpening();
            _ = opening.Gone.ContinueWith(_ => hold.Dispose(), TaskScheduler.Default);
            // Its ground is opaque until it starts to fade: nothing of the page beneath (its ground included) is drawn till then.
            var ground = _root.Background; // Uncovering puts it back: nothing else may set _root.Background while it's covered
            _content.IsVisible = false;
            _root.Background = null;
            opening.Uncovering += () =>
            {
                _content.IsVisible = true;
                _root.Background = ground;
            };
            _root.Children.Add(opening);
            try { opening.Play(() => { if (ReferenceEquals(_opening, opening)) _opening = null; }); }
            catch (Exception ex)
            {
                // An opening that fails never leaves the page blank: it ends (the page uncovered, Gone, so the rows build).
                Console.WriteLine($"[Opening] {_skin.Key} failed: {ex.Message}");
                if (ReferenceEquals(_opening, opening)) _opening = null;
                opening.Stop();
            }
        }

        public bool OnAction(UiAction a, bool repeat)
        {
            if (_opening is { } opening) { _opening = null; _skipKeyHeld = true; opening.Skip(); return true; } // any key ends the opening, and that's all it does
            if (_skipKeyHeld) { if (repeat) return true; _skipKeyHeld = false; } // the skipping key's repeats, while it's held, are spent too
            if (_focus != ProviderFocus.Rows) return OnHeaderAction(a);
            if (a == UiAction.Back) return false; // the shell pops to Home
            if (_browser.RowCount == 0)
            {
                if (a == UiAction.Up && _menu.Count > 0) { FocusOn(ProviderFocus.Menu); return true; }
                return InputMap.DigitOf(a) == null; // digits are channel numbers: not ours to swallow
            }
            if (_browser.OnAction(a)) return true;
            if (a != UiAction.Up) return false;
            // Above the first row: the hero's buttons, else (none over a brand tile or category pill) the menu.
            if (Buttons().Count > 0) FocusOn(ProviderFocus.Buttons);
            else if (_menu.Count > 0) FocusOn(ProviderFocus.Menu);
            return true;
        }

        /// <summary>A key with the hero's buttons or the menu lit: ◂ ▸ along them, ▴ up to the menu, ▾ back down (through the
        /// buttons, if the hero has any), Back to the rows, OK (or Play/Pause) does what the lit one says.</summary>
        private bool OnHeaderAction(UiAction a)
        {
            var inMenu = _focus == ProviderFocus.Menu;
            switch (a)
            {
                case UiAction.Left or UiAction.Right:
                    var step = a == UiAction.Right ? 1 : -1;
                    if (inMenu) _menuAt = Math.Clamp(_menuAt + step, 0, _menu.Count - 1);
                    else _button = Math.Clamp(_button + step, 0, Math.Max(0, Buttons().Count - 1));
                    FocusOn(_focus);
                    return true;
                case UiAction.Up:
                    if (!inMenu && _menu.Count > 0) FocusOn(ProviderFocus.Menu);
                    return true;
                case UiAction.Down:
                    FocusOn(inMenu && Buttons().Count > 0 ? ProviderFocus.Buttons : ProviderFocus.Rows);
                    return true;
                case UiAction.Back:
                    FocusOn(ProviderFocus.Rows); // the card that was lit, lit again
                    return true;
                case UiAction.Ok or UiAction.PlayPause:
                    if (inMenu) OpenMenu(_menu[_menuAt].Item);
                    else if (Buttons() is { Count: > 0 } b) Press(b[Math.Min(_button, b.Count - 1)]);
                    return true;
            }
            return InputMap.DigitOf(a) == null; // digits are channel numbers: not ours to swallow
        }

        /// <summary>The buttons the hero shows now.</summary>
        private IReadOnlyList<(HeroButton Kind, Control View)> Buttons() => ProviderHero.ButtonsOf(_heroView);

        /// <summary>
        /// Moves the focus to <paramref name="to"/>, restyling only: the lit card is put out (not moved) while the buttons or menu are
        /// lit, the hero stays as drawn (Pi 5: nothing is rebuilt for ▴ ▾).
        /// </summary>
        private void FocusOn(ProviderFocus to)
        {
            if (to == ProviderFocus.Buttons && _focus != ProviderFocus.Buttons) _button = 0;
            if (to == ProviderFocus.Menu && _focus != ProviderFocus.Menu) _menuAt = 0;
            var wasRows = _focus == ProviderFocus.Rows;
            _focus = to;
            LightButtons();
            for (var i = 0; i < _menu.Count; i++)
            {
                var lit = to == ProviderFocus.Menu && i == _menuAt;
                _menu[i].View.BorderBrush = lit ? new SolidColorBrush(_skin.Accent) : Brushes.Transparent;
                _menu[i].Words.Foreground = lit ? T.Text : T.Text2;
            }
            if (wasRows != (to == ProviderFocus.Rows)) _browser.Lit = to == ProviderFocus.Rows;
        }

        private void LightButtons()
        {
            var buttons = Buttons();
            for (var i = 0; i < buttons.Count; i++) ProviderHero.Light(_skin, buttons[i].View, _focus == ProviderFocus.Buttons && i == Math.Min(_button, buttons.Count - 1));
        }

        /// <summary>A hero button's action, on the lit card: Play is OK on it; More info opens its page inside this provider; the
        /// watchlist button adds it to (takes it off) Baird's watchlist and says which.</summary>
        private void Press((HeroButton Kind, Control View) button)
        {
            if (_browser.LitCard is not { } card) return;
            switch (button.Kind)
            {
                case HeroButton.Play: _ = PlayAsync(card); return;
                case HeroButton.MoreInfo: _ctx.OpenShow(ShowData.FromCard(card) with { PreferService = _p.Service }); return;
                case HeroButton.Watchlist: _ = ToggleWatchlistAsync(card); return;
            }
        }

        /// <summary>
        /// The hero's Play: what the card's Hold OK menu would play first (<see cref="ProviderActions.TileOptions"/>: its copy here first, a
        /// series' next episode), its page looked up first when it isn't known yet. A card that plays as it is plays at once; a title that
        /// plays nowhere opens its page, which says so. Nothing starts once the page is covered or gone, or Play was pressed again.
        /// </summary>
        private async Task PlayAsync(HomeCard card)
        {
            if (_ctx.Shows is not { } shows || card.Kind is not (CardKind.Film or CardKind.Series)
                || (card.Via != PlayVia.None && card.StreamUrl != null && card.Kind != CardKind.Series)) { Open(card); return; }
            _playing?.Cancel();
            var press = _playing = new CancellationTokenSource();
            var title = TitleOf(card);
            ShowDetails? d = null;
            try { d = await shows.DetailsAsync(title, ct: press.Token); }
            catch (OperationCanceledException) when (press.IsCancellationRequested) { return; }
            catch (Exception ex) { Console.WriteLine($"[Provider] looking up {card.Label} to play failed: {ex.Message}"); }
            if (press.IsCancellationRequested) return;
            if (_playing == press) _playing = null;
            var play = d == null ? null : ProviderActions.TileOptions(card, _p, d, null, false, false)
                .FirstOrDefault(o => o.Kind is TileOptionKind.PlayNext or TileOptionKind.PlaySource);
            if (play != null) ItemActions.Run(_ctx, card, _p, d, d!.Title, play)();
            else _ctx.OpenShow(title);
        }

        /// <summary>A card's title, its copy here first: the rows draw each card with what's been learnt of it (a Seerr card looked up gains its copies).</summary>
        private CatalogueTitle TitleOf(HomeCard card) => (ShowData.FromCard(card) with { PreferService = _p.Service }).Preferring();

        private bool OnWatchlist(HomeCard card) => _ctx.Shows is { } shows && card.Kind is not (CardKind.Brand or CardKind.Category or CardKind.Channel) && shows.InWatchlist(TitleOf(card));

        /// <summary>
        /// Adds the card's title to the watchlist, or takes it off, and relabels the button. A title Seerr found (no copy of its own
        /// to add) is looked up first, as its page would be inside this provider (the provider's copy first), the button reading
        /// "…" meanwhile; what it finds is learnt for the card (its row draws it again), so its hero says "✓ Added" when drawn again. The press means "make it what the
        /// button didn't say": if the title already is (a Seerr card's "+ Add" over a copy that's on the watchlist), it's only
        /// relabelled, never toggled back. A press while one is still going is ignored.
        /// </summary>
        private async Task ToggleWatchlistAsync(HomeCard card)
        {
            if (_ctx.Shows is not { } shows || _toggling) return;
            _toggling = true;
            try
            {
                var title = TitleOf(card);
                var showedOn = WatchlistButtonSays() is { } words ? words == ProviderHero.WatchlistLabel(_skin, true) : OnWatchlist(card);
                if (title.Best == null)
                {
                    RelabelWatchlist(card, Resolving);
                    try
                    {
                        var details = await shows.DetailsAsync(title with { PreferService = _p.Service });
                        title = (details.Title with { PreferService = _p.Service }).Preferring();
                    }
                    catch (Exception ex) { Console.WriteLine($"[Provider] looking up {card.Label} failed: {ex.Message}"); }
                }
                if (title.Best == null)
                {
                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        RelabelWatchlist(card, ProviderHero.WatchlistLabel(_skin, showedOn));
                        _ctx.Toast($"Baird can't find a copy of {card.Label} to add to the watchlist.");
                    });
                    return;
                }
                var was = shows.InWatchlist(title);
                if (was != showedOn)
                {
                    // Already what the press asked for (the button spoke for the card before its copy was known): say so, change nothing.
                    await Dispatcher.UIThread.InvokeAsync(() => RelabelWatchlist(card, ProviderHero.WatchlistLabel(_skin, was)));
                    return;
                }
                bool now;
                try { now = await shows.ToggleWatchlistAsync(title); }
                catch (Exception ex) { Console.WriteLine($"[Provider] watchlist {card.Label} failed: {ex.Message}"); now = was; }
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    RelabelWatchlist(card, ProviderHero.WatchlistLabel(_skin, now));
                    if (now == was) _ctx.Toast(was ? $"Baird couldn't take {card.Label} off the watchlist." : $"Baird can't add {card.Label} to the watchlist.");
                });
            }
            finally { _toggling = false; }
        }

        /// <summary>What the watchlist button reads while a Seerr title is looked up.</summary>
        internal const string Resolving = "…";

        /// <summary>The words on the hero's watchlist button now; null if it has none.</summary>
        private string? WatchlistButtonSays()
        {
            foreach (var b in Buttons())
                if (b.Kind == HeroButton.Watchlist && b.View is Border { Child: TextBlock words }) return words.Text;
            return null;
        }

        /// <summary>Relabels the hero's watchlist button, if the card it's for is still lit (else the next hero reads it afresh).</summary>
        private void RelabelWatchlist(HomeCard card, string? label)
        {
            if (label == null || _browser.LitCard?.Id != card.Id) return;
            foreach (var b in Buttons()) if (b.Kind == HeroButton.Watchlist) ProviderHero.Relabel(b.View, label);
        }

        /// <summary>
        /// A menu item chosen. Home: back to the space's own rows, the first card lit. Search: search inside this space. The rest:
        /// that word's page (this space narrowed to it, named by the word), pushed, so Back returns here with the word still lit.
        /// </summary>
        public void OpenMenu(MenuItem item)
        {
            switch (item.Target)
            {
                case MenuTarget.Home:
                    _browser.Rewind();
                    if (_focus == ProviderFocus.Rows) _browser.Layout();
                    else FocusOn(ProviderFocus.Rows); // lights the rows again, laid out from the first card
                    return;
                case MenuTarget.Search:
                    _ctx.Nav.OpenPage(new PageRef(Navigator.ProviderSearchPage, _p.Key, $"Search {_p.Name}"));
                    return;
                default:
                    _ctx.Nav.OpenPage(new PageRef(Navigator.ProviderPage, new ProviderPageParams(_p.Key, ProviderScope.For(item.Target, _p)), item.Label));
                    return;
            }
        }

        /// <summary>Gone for good (popped, or left behind): its sound stops and nothing is left waiting to run.</summary>
        public void Destroy()
        {
            _destroyed = true;
            _playing?.Cancel();
            _played?.Stop();
            _opening = _played = null;
            _pictureSwap?.Dispose();
            _pictureSwap = null;
        }

        /// <summary>Covered (a video started from the phone or Play on Baird, a page opened over it): the opening, if it's still going, ends with its sound.</summary>
        public void OnHide()
        {
            _opening = null;
            _covered = true;
            _playing?.Cancel();
            _played?.Stop();
        }

        public void OnShow()
        {
            _covered = false;
            var entering = !_shown;
            if (!_shown && !Scoped) PlayOpening(); // entered from Home: a brand page is the same space, a return isn't an entry
            _shown = true;
            if (entering && Then is { } chosen) OpenOnceEntered(chosen);
            _browser.ForgetHero();
            _browser.Layout();
            if (Loaded.IsCompleted) _ = RefreshAsync();
        }
    }
}
