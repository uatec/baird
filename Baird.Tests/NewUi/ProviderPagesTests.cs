using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Baird.NewUi;
using Baird.NewUi.Adapters;
using Baird.NewUi.Controls;
using Baird.NewUi.Core;
using Baird.NewUi.Model;
using Baird.NewUi.Screens;
using Baird.NewUi.Theme;
using Baird.Services;
using Xunit;

namespace Baird.Tests.NewUi
{
    public class ProviderPagesTests
    {
        private static async Task<(HomeScreen Home, HomeScreenTests.Rig Rig)> Shown(HomeDataTests.Seerr? seerr)
        {
            var rig = HomeScreenTests.Context(seerr);
            var home = new HomeScreen(rig.Ctx);
            await home.LoadAsync();
            var w = new Window { Width = 1920, Height = 1080, Content = home.View };
            w.Show();
            Dispatcher.UIThread.RunJobs();
            return (home, rig);
        }

        private static async Task Wait(int ms) { var until = DateTime.UtcNow.AddMilliseconds(ms); while (DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); await Task.Delay(15); } }

        private static HomeDataTests.Seerr FullSeerr()
        {
            var seerr = new HomeDataTests.Seerr { Movies = { new() { Id = 2, MediaType = "movie", Title = "Heat", PosterPath = "/h.jpg" } } };
            seerr.Requests.Add(new JellyseerrRequest { Id = 1, Status = 2, TmdbId = 9, MediaType = "tv", Title = "Severance", CreatedAt = DateTime.UtcNow.ToString("o"), UpdatedAt = DateTime.UtcNow.ToString("o"), MediaInfoStatus = 2 });
            return seerr;
        }

        [AvaloniaFact]
        public async Task Home_rows_are_continue_watching_on_now_apps_then_the_rest()
        {
            var (home, _) = await Shown(FullSeerr());
            await Wait(300);
            Assert.Equal(new[] { "Continue watching", "On now", "Apps", "Your watchlist", "Downloads", "Discover" }.Concat(Providers.All.Where(p => p.TmdbId != Providers.NoTmdb).Select(p => $"Popular on {p.Name}")), home.CurrentRows().Select(r => r.Title));
        }

        [AvaloniaFact]
        public async Task Providers_row_has_the_seven_in_order()
        {
            var (home, _) = await Shown(FullSeerr());
            var row = home.CurrentRows().Single(r => r.Title == "Apps");
            Assert.Equal(new[] { "provider:netflix", "provider:disney", "provider:iplayer", "provider:itvx", "provider:channel4", "provider:prime", "provider:tubi" }, row.Cards.Select(c => c.Id));
            Assert.Equal(CardShape.Circle, row.Shape);
            Assert.Equal("Apps", row.Eyebrow);
        }

        private static HomeData NoSeerr() { var b = HomeDataTests.Build(); return new HomeData(b.Data, b.Epg, null); }

        [AvaloniaFact]
        public async Task Providers_row_shows_without_seerr()
        {
            var rig = HomeScreenTests.Context();
            var ctx = new NewUiContext(new Navigator(), rig.Ctx.Playback, NoSeerr(), () => DateTimeOffset.UtcNow);
            var home = new HomeScreen(ctx);
            await home.LoadAsync();
            Dispatcher.UIThread.RunJobs();
            Assert.Contains(home.CurrentRows(), r => r.Title == "Apps" && r.Cards.Count == Providers.All.Count);
        }

        [AvaloniaFact]
        public async Task Ok_on_a_provider_opens_its_page()
        {
            var (home, rig) = await Shown(FullSeerr());
            home.OnAction(UiAction.Down, false); // On now
            home.OnAction(UiAction.Down, false); // Providers
            await Wait(700);
            Assert.Equal("provider:netflix", ((Card)home.LitElement!).Data.Id);
            home.OnAction(UiAction.Ok, false);
            Assert.Equal(new PageRef("provider", "netflix", "Netflix"), rig.Ctx.Nav.State.Pages[^1]);
        }

        [AvaloniaFact]
        public async Task A_title_chosen_from_a_providers_row_on_home_enters_that_space()
        {
            var (home, rig) = await Shown(FullSeerr());
            var rows = home.CurrentRows();
            var at = rows.FindIndex(r => r.Title == "Popular on Netflix");
            for (var i = 0; i < at; i++) home.OnAction(UiAction.Down, false);
            await Wait(700);
            var card = ((Card)home.LitElement!).Data;
            Assert.Equal(rows[at].Cards[0].Id, card.Id);
            Assert.Null(card.Badge); // as inside the space: no pills
            home.OnAction(UiAction.Ok, false);
            Assert.Equal(new PageRef(NewUiContext.ProviderPage, new ProviderPageParams("netflix", null, rows[at].Cards[0]), "Netflix"), rig.Ctx.Nav.State.Pages[^1]);
            // Hold OK: the space's own menu, not Home's.
            home.OnAction(UiAction.HoldOk, false);
            Assert.Equal(new OverlayRef(ItemActions.ProviderOverlay, new ProviderItem(rows[at].Cards[0], "netflix")), rig.Ctx.Nav.State.Overlay);
        }

        [AvaloniaFact]
        public async Task Entering_a_space_for_a_title_plays_the_opening_then_opens_the_title_inside_it()
        {
            var rig = HomeScreenTests.Context();
            var chosen = Discovered(7);
            var page = await Opened(rig.Ctx, new PageRef(NewUiContext.ProviderPage, new ProviderPageParams("netflix", null, chosen), "Netflix"), new FakeRows(NetflixRows()));
            Assert.False(page.Scoped);
            page.OnShow();
            Assert.DoesNotContain(rig.Ctx.Nav.State.Pages, p => p.Name == "show"); // the opening plays first
            page.OnAction(UiAction.Ok, false); // a key skips it
            await Wait(500);
            var show = rig.Ctx.Nav.State.Pages[^1];
            Assert.Equal("show", show.Name);
            var t = (CatalogueTitle)show.Params!;
            Assert.Equal(("tmdb:tv:7", "Netflix"), (t.Key, t.PreferService)); // inside Netflix: its look, its copy first, Back to the space
        }

        [AvaloniaFact]
        public async Task Provider_icons_have_no_sublabel_and_the_hero_still_says_films_and_series()
        {
            var (home, _) = await Shown(FullSeerr());
            home.OnAction(UiAction.Down, false);
            home.OnAction(UiAction.Down, false);
            await Wait(700);
            Assert.Equal("provider:netflix", ((Card)home.LitElement!).Data.Id);
            var row = home.CurrentRows().Single(r => r.Title == "Apps");
            Assert.All(row.Cards, c => Assert.Null(c.Sublabel));
            var texts = home.View.GetLogicalDescendants().OfType<Avalonia.Controls.TextBlock>().Where(t => t.IsVisible && (t.Text ?? "").Contains("Films and series on")).ToList();
            Assert.DoesNotContain(texts, t => t.GetLogicalAncestors().OfType<Card>().Any()); // nothing under a circle
            Assert.Contains(texts, t => t.Text == "Films and series on Netflix"); // the hero's meta line
        }

        [AvaloniaFact]
        public async Task Hold_ok_on_a_provider_does_nothing_and_its_hero_names_it()
        {
            var (home, rig) = await Shown(FullSeerr());
            home.OnAction(UiAction.Down, false);
            home.OnAction(UiAction.Down, false);
            await Wait(700);
            Assert.True(home.OnAction(UiAction.HoldOk, false));
            Assert.Null(rig.Ctx.Nav.State.Overlay);
            Assert.Empty(rig.Ctx.Nav.State.Pages);
        }

        // ------------------------------------------------------------------ the provider page

        private static readonly Provider Netflix = Providers.ByKey("netflix")!;

        private sealed class FakeRows(params ProviderRow[] rows) : IProviderRowSource
        {
            public Task<IReadOnlyList<ProviderRow>> RowsAsync(Provider p, System.Threading.CancellationToken ct) => Task.FromResult<IReadOnlyList<ProviderRow>>(rows);
        }

        private static HomeCard Playable(string id) => new(CardKind.Film, id, $"Film {id}", null, null, 0.4, null, "Netflix", PlayVia.Mpv, $"http://stream/{id}");
        private static HomeCard Discovered(int id) => new(CardKind.Series, $"tmdb:tv:{id}", $"Show {id}", "2024", null, null, null, "Seerr", PlayVia.None);

        private static ProviderRow[] NetflixRows() => new[]
        {
            new ProviderRow("Continue watching", new[] { Playable("cw1"), Playable("cw2") }, ProviderRowKind.ContinueWatching),
            new ProviderRow("Trending on Netflix", Enumerable.Range(1, 6).Select(Discovered).ToList(), ProviderRowKind.Trending),
            new ProviderRow("New on Netflix", new[] { Playable("n1"), Playable("n2"), Playable("n3"), Playable("n4"), Playable("n5") }, ProviderRowKind.New),
        };

        private static Task<ProviderPage> Page(NewUiContext ctx, params IProviderRowSource[] sources) => PageOf(Netflix, ctx, sources);

        private static async Task<ProviderPage> PageOf(Provider p, NewUiContext ctx, params IProviderRowSource[] sources)
        {
            ctx.Providers = new ProviderData(sources);
            var page = new ProviderPage(ctx, p);
            var w = new Window { Width = 1920, Height = 1080, Content = page.View };
            w.Show();
            await page.Loaded;
            Dispatcher.UIThread.RunJobs();
            return page;
        }

        [AvaloniaFact]
        public async Task Provider_page_lists_its_rows()
        {
            var rig = HomeScreenTests.Context();
            var page = await Page(rig.Ctx, new FakeRows(NetflixRows()));
            Assert.Equal(new[] { "Continue Watching", "Trending Now", "New Releases" }, page.RowTitles);
            Assert.Equal("cw1", ((Card)page.LitElement!).Data.Id);
        }

        [AvaloniaFact]
        public async Task Ok_on_a_seerr_card_opens_the_show_page_preferring_the_provider()
        {
            var rig = HomeScreenTests.Context();
            var page = await Page(rig.Ctx, new FakeRows(NetflixRows()));
            page.OnAction(UiAction.Down, false); // Trending
            page.OnAction(UiAction.Right, false);
            Assert.True(page.OnAction(UiAction.Ok, false));
            var top = rig.Ctx.Nav.State.Pages[^1];
            Assert.Equal("show", top.Name);
            var title = Assert.IsType<CatalogueTitle>(top.Params);
            Assert.Equal("Show 2", title.Name);
            Assert.Equal("Netflix", title.PreferService);
            Assert.Empty(rig.Engine.Plays);
        }

        [AvaloniaFact]
        public async Task Ok_on_a_continue_watching_card_plays_it()
        {
            var rig = HomeScreenTests.Context();
            var page = await Page(rig.Ctx, new FakeRows(NetflixRows()));
            page.OnAction(UiAction.Right, false);
            Assert.True(page.OnAction(UiAction.Ok, false));
            Assert.Equal("http://stream/cw2", rig.Engine.Plays.Single().Url);
            Assert.NotNull(rig.Ctx.Nav.State.Video);
        }

        [AvaloniaFact]
        public async Task Hold_ok_on_any_tile_opens_its_options_inside_the_space()
        {
            var rig = HomeScreenTests.Context();
            var page = await Page(rig.Ctx, new FakeRows(NetflixRows()));
            page.OnAction(UiAction.Down, false); // Trending: a Seerr card, not Continue watching
            Assert.True(page.OnAction(UiAction.HoldOk, false));
            Assert.Equal(ItemActions.ProviderOverlay, rig.Ctx.Nav.State.Overlay?.Name);
            var trending = Assert.IsType<ProviderItem>(rig.Ctx.Nav.State.Overlay!.Params);
            Assert.Equal(("tmdb:tv:1", "netflix", false), (trending.Card.Id, trending.ProviderKey, trending.FromUpNext));
            rig.Ctx.Nav.CloseOverlay();
            page.OnAction(UiAction.Up, false); // Continue watching: its options can also forget it
            Assert.True(page.OnAction(UiAction.HoldOk, false));
            var upNext = Assert.IsType<ProviderItem>(rig.Ctx.Nav.State.Overlay!.Params);
            Assert.Equal(("cw1", true), (upNext.Card.Id, upNext.FromUpNext));
            Assert.Contains("Forget this", new ItemActions(rig.Ctx, upNext.Card, fromUpNext: true, inside: Netflix).Items);
        }

        [AvaloniaFact]
        public async Task Hold_ok_on_a_brand_tile_opens_nothing()
        {
            var rig = HomeScreenTests.Context();
            var rows = new[] { new ProviderRow("Trending on Disney+", Enumerable.Range(1, 4).Select(Discovered).ToList(), ProviderRowKind.Trending) };
            var disney = await PageOf(Providers.ByKey("disney")!, rig.Ctx, new BrandTilesSource(), new FakeRows(rows));
            Assert.Equal(CardKind.Brand, ((Card)disney.LitElement!).Data.Kind);
            Assert.True(disney.OnAction(UiAction.HoldOk, false));
            Assert.Null(rig.Ctx.Nav.State.Overlay);
        }

        [AvaloniaFact]
        public async Task Prime_heros_play_opens_the_page_of_a_title_it_cannot_play_and_offers_no_request()
        {
            var rig = HomeScreenTests.Context();
            var rows = new[] { new ProviderRow("Trending on Prime Video", Enumerable.Range(1, 3).Select(Discovered).ToList(), ProviderRowKind.Trending) };
            var prime = await PageOf(Providers.ByKey("prime")!, rig.Ctx, new FakeRows(rows));
            prime.OnAction(UiAction.Up, false);
            var words = new List<string?> { Words(prime.LitElement) };
            prime.OnAction(UiAction.Right, false);
            words.Add(Words(prime.LitElement));
            Assert.Equal(new[] { "▶ Play", "＋ Watchlist" }, words);
            prime.OnAction(UiAction.Left, false);
            Assert.True(prime.OnAction(UiAction.Ok, false)); // nothing plays a Prime title yet: Play is More info
            var title = Assert.IsType<CatalogueTitle>(rig.Ctx.Nav.State.Pages[^1].Params);
            Assert.Equal(("Show 1", "Prime Video"), (title.Name, title.PreferService));
            Assert.Empty(rig.Engine.Plays);
        }

        [AvaloniaFact]
        public async Task Up_from_the_first_row_is_kept_and_back_is_left_to_the_shell()
        {
            var rig = HomeScreenTests.Context();
            var page = await Page(rig.Ctx, new FakeRows(NetflixRows()));
            Assert.True(page.OnAction(UiAction.Up, false)); // to the hero's buttons
            Assert.True(page.OnAction(UiAction.Back, false)); // back to the rows, not off the page
            Assert.Equal(ProviderFocus.Rows, page.Focus);
            Assert.False(page.OnAction(UiAction.Back, false));
        }

        [AvaloniaFact]
        public async Task Without_seerr_the_page_shows_continue_watching_only()
        {
            var (home, history, _, data) = HomeDataTests.Build();
            history.Items.Add(new Baird.Models.HistoryItem { Id = "nf1", LastPosition = TimeSpan.FromMinutes(10), Duration = TimeSpan.FromMinutes(50), LastWatched = DateTime.Now });
            var noSeerr = new HomeData(data, new Baird.Tests.Mocks.MockEpgService(), null);
            var rig = HomeScreenTests.Context();
            var ctx = new NewUiContext(new Navigator(), rig.Ctx.Playback, noSeerr, () => DateTimeOffset.UtcNow);
            var page = await Page(ctx, new ContinueWatchingSource(noSeerr), new SeerrProviderSource(noSeerr, null, () => DateTimeOffset.UtcNow));
            Assert.Equal(new[] { "Continue Watching" }, page.RowTitles);
            Assert.Equal("nf1", ((Card)page.LitElement!).Data.Id);
        }

        [AvaloniaFact]
        public async Task With_nothing_the_page_says_so()
        {
            var rig = HomeScreenTests.Context();
            var page = await Page(rig.Ctx, new FakeRows());
            Assert.Empty(page.RowTitles);
            Assert.Contains(page.View.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text == "Nothing to show from Netflix yet" && t.IsEffectivelyVisible);
        }

        /// <summary>Rows that come only once <paramref name="wait"/> completes (a slow Seerr).</summary>
        private sealed class SlowRows(Task wait, params ProviderRow[] rows) : IProviderRowSource
        {
            public async Task<IReadOnlyList<ProviderRow>> RowsAsync(Provider p, System.Threading.CancellationToken ct) { await wait; return rows; }
        }

        private static bool SaysNothing(ProviderPage page) =>
            page.View.GetLogicalDescendants().OfType<TextBlock>().Any(t => t.Text == "Nothing to show from Netflix yet" && t.IsEffectivelyVisible);

        [AvaloniaFact]
        public async Task Continue_watching_shows_without_waiting_for_a_slow_source()
        {
            var rig = HomeScreenTests.Context();
            var seerr = new TaskCompletionSource();
            var rows = NetflixRows();
            rig.Ctx.Providers = new ProviderData(new IProviderRowSource[] { new FakeRows(rows[0]), new SlowRows(seerr.Task, rows[1], rows[2]) });
            var page = new ProviderPage(rig.Ctx, Netflix);
            new Window { Width = 1920, Height = 1080, Content = page.View }.Show();
            await Wait(200);
            Assert.False(page.Loaded.IsCompleted);
            Assert.Equal(new[] { "Continue Watching" }, page.RowTitles);
            Assert.False(SaysNothing(page));
            page.OnAction(UiAction.Right, false);
            Assert.Equal("cw2", ((Card)page.LitElement!).Data.Id);

            seerr.SetResult();
            await page.Loaded;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(new[] { "Continue Watching", "Trending Now", "New Releases" }, page.RowTitles);
            Assert.Equal("cw2", ((Card)page.LitElement!).Data.Id); // the lit card stayed lit as the rest came
        }

        [AvaloniaFact]
        public async Task Nothing_to_show_waits_until_every_source_has_answered()
        {
            var rig = HomeScreenTests.Context();
            var seerr = new TaskCompletionSource();
            rig.Ctx.Providers = new ProviderData(new IProviderRowSource[] { new FakeRows(), new SlowRows(seerr.Task) });
            var page = new ProviderPage(rig.Ctx, Netflix);
            new Window { Width = 1920, Height = 1080, Content = page.View }.Show();
            await Wait(200);
            Assert.False(SaysNothing(page)); // one source has nothing, but the other hasn't answered
            seerr.SetResult();
            await page.Loaded;
            Dispatcher.UIThread.RunJobs();
            Assert.True(SaysNothing(page));
        }

        private static void Choose(ItemActions menu, string label)
        {
            var i = menu.Items.ToList().IndexOf(label);
            Assert.True(i >= 0, $"no \"{label}\" in {string.Join(", ", menu.Items)}");
            for (var k = 0; k < i; k++) menu.OnAction(UiAction.Down, false);
            menu.OnAction(UiAction.Ok, false);
        }

        [AvaloniaFact]
        public async Task Item_actions_over_a_provider_page_open_pages_inside_the_provider()
        {
            var rig = HomeScreenTests.Context();
            var w = CatalogueTests.Build();
            rig.Ctx.Shows = w.Shows;
            var series = new CatalogueTitle("Series:stranger", TitleKind.Series, "Stranger Things", null, null, null, new[] { new TitleSource("Netflix", "st", PlayVia.Browser) });
            rig.Ctx.SeriesOf = c => Task.FromResult<CatalogueTitle?>(c.Id == "st-e2" ? series : null);
            rig.Ctx.OpenProvider("netflix", "Netflix");

            Choose(new ItemActions(rig.Ctx, Playable("cw1"), fromUpNext: true), "Open the page");
            Assert.Equal("Netflix", Assert.IsType<CatalogueTitle>(rig.Ctx.Nav.State.Pages[^1].Params).PreferService);

            rig.Ctx.Nav.Back();
            var ep = new HomeCard(CardKind.Episode, "st-e2", "Stranger Things", "S1 E2", null, 0.3, null, "Netflix", PlayVia.Browser, "https://www.netflix.com/watch/st-e2");
            Choose(new ItemActions(rig.Ctx, ep, fromUpNext: true), "Open the series");
            await Task.Delay(20);
            Assert.Equal(series with { FocusItemId = "st-e2", PreferService = "Netflix" }, rig.Ctx.Nav.State.Pages[^1].Params);
        }

        [AvaloniaFact]
        public void Item_actions_inside_a_provider_offer_no_delete()
        {
            var rig = HomeScreenTests.Context();
            var w = CatalogueTests.Build();
            rig.Ctx.Search = w.Search; rig.Ctx.Shows = w.Shows;
            rig.Ctx.Deleter = new Deletion(w.Data, w.Seerr, w.Search);
            var ep = new HomeCard(CardKind.Episode, "s1e2", "Bart the Genius", null, null, null, null, "Jellyfin: nas", PlayVia.Mpv, "http://stream/s1e2");
            Assert.Contains("Delete from the server…", new ItemActions(rig.Ctx, ep).Items); // outside: as before
            rig.Ctx.OpenProvider("netflix", "Netflix");
            Assert.DoesNotContain("Delete from the server…", new ItemActions(rig.Ctx, ep).Items);
        }

        [Fact]
        public void Inside_provider_is_the_provider_page_or_a_show_page_opened_inside_one()
        {
            Assert.Equal("Netflix", ItemActions.InsideProvider(new PageRef(NewUiContext.ProviderPage, "netflix", "Netflix")));
            var t = new CatalogueTitle("k", TitleKind.Film, "X", null, null, null, Array.Empty<TitleSource>());
            Assert.Equal("BBC iPlayer", ItemActions.InsideProvider(new PageRef("show", t with { PreferService = "BBC iPlayer" })));
            Assert.Null(ItemActions.InsideProvider(new PageRef("show", t)));
            Assert.Null(ItemActions.InsideProvider(null));
        }

        [AvaloniaFact]
        public async Task The_page_wears_the_skins_ground()
        {
            var rig = HomeScreenTests.Context();
            var page = await Page(rig.Ctx, new FakeRows(NetflixRows()));
            var bg = Assert.IsType<Avalonia.Media.LinearGradientBrush>(((Panel)page.View).Background);
            Assert.Equal(Avalonia.Media.Color.Parse("#141414"), bg.GradientStops[0].Color);
            var disney = await PageOf(Providers.ByKey("disney")!, HomeScreenTests.Context().Ctx, new FakeRows(NetflixRows()));
            var radial = Assert.IsType<Avalonia.Media.RadialGradientBrush>(((Panel)disney.View).Background);
            Assert.Equal(Avalonia.Media.Color.Parse("#1F2A4D"), radial.GradientStops[0].Color);
            Assert.Equal(Avalonia.Media.Color.Parse("#040714"), radial.GradientStops[^1].Color);
        }

        // ------------------------------------------------------------------ the space: header, tiles, rows

        private static Border BackChip(Baird.NewUi.Shell.Shell shell) =>
            shell.Stage.GetLogicalDescendants().OfType<Border>().First(b => b.GetLogicalDescendants().OfType<TextBlock>().Any(t => t.Text == "‹"));

        [AvaloniaFact]
        public async Task Space_header_shows_the_wordmark_top_left_and_no_back_chip()
        {
            var rig = HomeScreenTests.Context();
            rig.Ctx.Providers = new ProviderData(new IProviderRowSource[] { new FakeRows(NetflixRows()) });
            var nav = rig.Ctx.Nav;
            ProviderPage? page = null;
            var shell = new Baird.NewUi.Shell.Shell(new Baird.NewUi.Shell.ShellDeps(new Border(), nav, p => new FakeScreen(), pr => pr.Name == NewUiContext.ProviderPage ? page = new ProviderPage(rig.Ctx, Providers.ByKey((string)pr.Params!)!) : new FakeScreen(), o => new FakeScreen(), (_, _) => true, () => "x"));
            var w = new Window { Width = 1920, Height = 1080, Content = shell };
            w.Show();
            nav.OpenPage(new PageRef(NewUiContext.ProviderPage, "netflix", "Netflix"));
            Dispatcher.UIThread.RunJobs();
            await page!.Loaded;
            await Wait(300);

            var wordmark = page.View.GetLogicalDescendants().OfType<Image>().Single(i => i.Name == "wordmark");
            Assert.NotNull(wordmark.Source);
            var at = Avalonia.VisualExtensions.TranslatePoint(wordmark, new Avalonia.Point(0, 0), page.View)!.Value;
            Assert.Equal(Baird.NewUi.Theme.T.SafeX, at.X, 1);
            Assert.Equal(48, at.Y, 1);
            Assert.Contains(page.View.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text == "TV Shows" && t.FontSize == 24);
            Assert.DoesNotContain(page.View.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text == "Netflix"); // no name beside the logo now
            Assert.Equal(0, BackChip(shell).Opacity);

            nav.OpenPage(new PageRef("show", null, "Stranger Things")); // a page over the space: the chip is back
            await Wait(400);
            Assert.Equal(1, BackChip(shell).Opacity);
            w.Close();
        }

        [AvaloniaFact]
        public async Task A_space_without_a_wordmark_shows_its_logo()
        {
            var page = await PageOf(Providers.ByKey("channel4")!, HomeScreenTests.Context().Ctx, new FakeRows(NetflixRows()));
            Assert.DoesNotContain(page.View.GetLogicalDescendants().OfType<Image>(), i => i.Name == "wordmark");
            Assert.Contains(page.View.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text == "Box sets");
        }

        private sealed class FakeScreen : IScreen
        {
            public Control View { get; } = new Border();
            public bool OnAction(UiAction a, bool repeat) => a != UiAction.Back;
        }

        [AvaloniaFact]
        public async Task Tiles_use_the_skins_ring_and_radius()
        {
            var netflix = await Page(HomeScreenTests.Context().Ctx, new FakeRows(NetflixRows()));
            var lit = (Card)netflix.LitElement!;
            Assert.Equal(Avalonia.Media.Color.Parse("#FFFFFF"), ((Avalonia.Media.ISolidColorBrush)lit.RingBorder.BorderBrush!).Color);
            Assert.Equal(4, lit.ArtBorder.CornerRadius.TopLeft);
            Assert.NotEqual(Baird.NewUi.Shell.Motion.None, lit.RenderTransform); // Netflix lifts

            var iplayer = await PageOf(Providers.ByKey("iplayer")!, HomeScreenTests.Context().Ctx, new FakeRows(NetflixRows()));
            lit = (Card)iplayer.LitElement!;
            Assert.Equal(Avalonia.Media.Color.Parse("#FF4C98"), ((Avalonia.Media.ISolidColorBrush)lit.RingBorder.BorderBrush!).Color);
            Assert.Equal(0, lit.ArtBorder.CornerRadius.TopLeft);
            Assert.Equal(0, lit.RingBorder.CornerRadius.TopLeft);

            var plain = new Card(Playable("x"), CardShape.Wide) { Lit = true }; // Home's cards: as before
            Assert.Equal(Baird.NewUi.Theme.T.RCard, plain.ArtBorder.CornerRadius.TopLeft);
            Assert.Equal(Avalonia.Media.Colors.White, ((Avalonia.Media.ISolidColorBrush)plain.RingBorder.BorderBrush!).Color);
            Assert.Equal(Baird.NewUi.Theme.T.FocusGlow, plain.RingBorder.BoxShadow);
        }

        [AvaloniaFact]
        public async Task Wide_tiles_use_the_backdrop()
        {
            var r = new JellyseerrSearchResult { Id = 5, MediaType = "tv", Title = "Dark", PosterPath = "/p.jpg", BackdropPath = "/b.jpg" };
            var seerrCard = HomeData.SeerrCard(r);
            Assert.Equal("https://image.tmdb.org/t/p/w780/b.jpg", seerrCard.BackdropUrl);
            Assert.Null(HomeData.SeerrCard(new JellyseerrSearchResult { Id = 6, MediaType = "movie", Title = "X" }).BackdropUrl);

            var page = await Page(HomeScreenTests.Context().Ctx, new FakeRows(new ProviderRow("Trending on Netflix", new[] { seerrCard }, ProviderRowKind.Trending)));
            var card = (Card)page.LitElement!;
            Assert.Equal("https://image.tmdb.org/t/p/w780/b.jpg", card.Picture.Url);
            Assert.Equal(Card.SizeOf(CardShape.Wide).Width, card.Width);
        }

        [AvaloniaFact]
        public async Task Rows_follow_the_skins_order_and_channel4_box_sets_are_bigger()
        {
            var rows = NetflixRows().Reverse().Append(new ProviderRow("Comedy", new[] { Discovered(50) }, ProviderRowKind.Genre)).ToArray();
            var c4 = await PageOf(Providers.ByKey("channel4")!, HomeScreenTests.Context().Ctx, new FakeRows(rows));
            Assert.Equal(new[] { "Box sets", "Continue watching", "New on Channel 4", "Comedy" }, c4.RowTitles);
            Assert.Equal(Card.SizeOf(CardShape.Wide).Width * 1.3, ((Card)c4.LitElement!).Width, 1);
            var netflix = await Page(HomeScreenTests.Context().Ctx, new FakeRows(rows));
            Assert.Equal(new[] { "Continue Watching", "Trending Now", "New Releases", "Comedy" }, netflix.RowTitles);
        }

        [AvaloniaFact]
        public async Task Rows_of_kinds_the_skin_does_not_list_are_left_out()
        {
            var live = new ProviderRow("Live", new[] { Playable("ch1") }, ProviderRowKind.LiveChannels);
            var netflix = await Page(HomeScreenTests.Context().Ctx, new FakeRows(NetflixRows().Append(live).ToArray()));
            Assert.Equal(new[] { "Continue Watching", "Trending Now", "New Releases" }, netflix.RowTitles);
        }

        [AvaloniaFact]
        public async Task Reopen_lands_on_the_first_card_even_when_cached_rows_arrive_first()
        {
            var rig = HomeScreenTests.Context();
            var history = new TaskCompletionSource();
            var rows = NetflixRows();
            rig.Ctx.Providers = new ProviderData(new IProviderRowSource[] { new SlowRows(history.Task, rows[0]), new FakeRows(rows[1], rows[2]) });
            var page = new ProviderPage(rig.Ctx, Netflix);
            new Window { Width = 1920, Height = 1080, Content = page.View }.Show();
            await Wait(200);
            Assert.Equal(new[] { "Trending Now", "New Releases" }, page.RowTitles);
            Assert.Equal("tmdb:tv:1", ((Card)page.LitElement!).Data.Id);

            history.SetResult(); // Continue watching comes after the cached Seerr rows
            await page.Loaded;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(new[] { "Continue Watching", "Trending Now", "New Releases" }, page.RowTitles);
            Assert.Equal("cw1", ((Card)page.LitElement!).Data.Id); // the viewer hadn't moved: the first card
        }

        [AvaloniaFact]
        public async Task A_key_that_moves_nothing_does_not_stop_the_page_landing_on_the_first_card()
        {
            var rig = HomeScreenTests.Context();
            var history = new TaskCompletionSource();
            var rows = NetflixRows();
            rig.Ctx.Providers = new ProviderData(new IProviderRowSource[] { new SlowRows(history.Task, rows[0]), new FakeRows(rows[1], rows[2]) });
            var page = new ProviderPage(rig.Ctx, Netflix);
            new Window { Width = 1920, Height = 1080, Content = page.View }.Show();
            await Wait(200);
            page.OnAction(UiAction.Left, false); // already at the first card: nothing moves
            history.SetResult();
            await page.Loaded;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("cw1", ((Card)page.LitElement!).Data.Id);
        }

        [AvaloniaFact]
        public async Task The_page_draws_its_services_hero()
        {
            var page = await Page(HomeScreenTests.Context().Ctx, new FakeRows(NetflixRows()));
            Dispatcher.UIThread.RunJobs();
            var texts = page.View.GetLogicalDescendants().OfType<TextBlock>().ToList();
            Assert.Contains(texts, t => t.Name == "heroTitle" && t.IsEffectivelyVisible);
            Assert.Contains(texts, t => t.Text == "N" && t.IsEffectivelyVisible);
        }

        [AvaloniaFact]
        public async Task A_held_key_keeps_one_hero_picture_and_changes_it_after_a_pause()
        {
            HomeCard Pictured(int i) => Discovered(i) with { BackdropUrl = $"https://example.invalid/b{i}.jpg" };
            var page = await Page(HomeScreenTests.Context().Ctx, new FakeRows(new ProviderRow("Trending", Enumerable.Range(1, 5).Select(Pictured).ToList(), ProviderRowKind.Trending)));
            ArtImage Picture() => page.View.GetLogicalDescendants().OfType<ArtImage>().Single(a => a.Name == "heroPicture");
            var picture = Picture();
            Assert.Equal("https://example.invalid/b1.jpg", picture.Url); // the first shows at once
            for (var i = 0; i < 3; i++) page.OnAction(UiAction.Right, false);
            Assert.Same(picture, Picture()); // one picture, moved from hero to hero
            Assert.Equal("https://example.invalid/b1.jpg", picture.Url); // not yet: the key may still be held
            await Wait((int)ProviderPage.PictureDelay.TotalMilliseconds + 150);
            Assert.Equal("https://example.invalid/b4.jpg", picture.Url);
        }

        [AvaloniaFact]
        public async Task Back_from_video_returns_to_the_same_card()
        {
            var rig = HomeScreenTests.Context();
            var page = await Page(rig.Ctx, new FakeRows(NetflixRows()));
            rig.Ctx.OpenProvider("netflix", "Netflix");
            page.OnAction(UiAction.Down, false);
            page.OnAction(UiAction.Down, false); // New on Netflix
            for (var i = 0; i < 3; i++) page.OnAction(UiAction.Right, false);
            Assert.Equal("n4", ((Card)page.LitElement!).Data.Id);
            page.OnAction(UiAction.Ok, false);
            Assert.True(rig.Ctx.Nav.State.AtVideo);
            rig.Ctx.Nav.Back(); // a video started in a provider: Back returns to its page
            Assert.Equal(NewUiContext.ProviderPage, rig.Ctx.Nav.State.Pages[^1].Name);
            page.OnShow();
            await Wait(200);
            Assert.Equal("n4", ((Card)page.LitElement!).Data.Id);
        }

        [AvaloniaFact]
        public async Task Stopping_a_video_started_here_returns_to_the_same_card()
        {
            var rig = HomeScreenTests.Context();
            var page = await Page(rig.Ctx, new FakeRows(NetflixRows()));
            rig.Ctx.OpenProvider("netflix", "Netflix");
            page.OnAction(UiAction.Down, false);
            page.OnAction(UiAction.Down, false); // New on Netflix
            for (var i = 0; i < 3; i++) page.OnAction(UiAction.Right, false);
            Assert.Equal("n4", ((Card)page.LitElement!).Data.Id);
            page.OnAction(UiAction.Ok, false);
            Assert.True(rig.Ctx.Nav.State.AtVideo);
            rig.Ctx.Nav.Stop(); // the video ends: the navigator returns to the pages it was started from
            Assert.Equal(NewUiContext.ProviderPage, rig.Ctx.Nav.State.Pages[^1].Name);
            page.OnShow();
            await Wait(200);
            Assert.Equal("n4", ((Card)page.LitElement!).Data.Id);
        }

        // ------------------------------------------------------------------ signature rows: Top 10, brands, pills, live channels

        /// <summary>Rows for a scope (a brand or a category), by the scope's key; nothing unscoped.</summary>
        private sealed class ScopedRows(Dictionary<string, ProviderRow[]> rows) : IProviderRowSource
        {
            public Task<IReadOnlyList<ProviderRow>> RowsAsync(Provider p, System.Threading.CancellationToken ct) => Task.FromResult<IReadOnlyList<ProviderRow>>(Array.Empty<ProviderRow>());
            public Task<IReadOnlyList<ProviderRow>> RowsAsync(Provider p, ProviderScope? scope, System.Threading.CancellationToken ct) =>
                Task.FromResult<IReadOnlyList<ProviderRow>>(scope != null && rows.TryGetValue(scope.Key, out var r) ? r : Array.Empty<ProviderRow>());
        }

        private static List<Card> CardsIn(ProviderPage page) => page.View.GetLogicalDescendants().OfType<Card>().ToList();

        [AvaloniaFact]
        public async Task Netflix_top10_shows_ranked_posters_1_to_10()
        {
            var top10 = new ProviderRow("Top 10", Enumerable.Range(1, 10).Select(Discovered).ToList(), ProviderRowKind.Top10);
            var page = await Page(HomeScreenTests.Context().Ctx, new FakeRows(NetflixRows().Append(top10).ToArray()));
            Assert.Equal(new[] { "Continue Watching", "Top 10 TV Shows in the UK Today", "Trending Now", "New Releases" }, page.RowTitles);
            var ranked = CardsIn(page).Where(c => c.Shape == CardShape.Ranked).ToList();
            Assert.Equal(Enumerable.Range(1, 10).Select(i => $"tmdb:tv:{i}"), ranked.Select(c => c.Data.Id));
            Assert.Equal(Enumerable.Range(1, 10), ranked.Select(c => c.Rank));
            Assert.All(ranked, c => Assert.Equal(216 + 110, c.Width));
            Assert.Equal(216, ranked[0].ArtBorder.Width);
            Assert.Equal(324, ranked[0].ArtBorder.Height);
            var mark = ranked[0].RankMark!;
            Assert.Equal(Avalonia.Media.Color.Parse("#8C8C8C"), ((Avalonia.Media.ISolidColorBrush)mark.Stroke!).Color);
            Assert.Equal(Avalonia.Media.Color.Parse("#141414"), ((Avalonia.Media.ISolidColorBrush)mark.Fill!).Color);
            Assert.InRange(mark.Data!.Bounds.Height, 200, 300);

            var prime = await PageOf(Providers.ByKey("prime")!, HomeScreenTests.Context().Ctx, new FakeRows(top10));
            var primeMark = CardsIn(prime).First(c => c.Shape == CardShape.Ranked).RankMark!;
            Assert.Equal(Avalonia.Media.Color.Parse("#1A98FF"), ((Avalonia.Media.ISolidColorBrush)primeMark.Stroke!).Color);
        }

        [AvaloniaFact]
        public async Task Ok_on_a_brand_tile_opens_the_brand_page_and_back_returns_to_the_tile()
        {
            var rig = HomeScreenTests.Context();
            var pixar = new ProviderRow("Films", new[] { Discovered(300), Discovered(301) }, ProviderRowKind.Genre);
            rig.Ctx.Providers = new ProviderData(new IProviderRowSource[] { new BrandTilesSource(), new FakeRows(NetflixRows()), new ScopedRows(new() { ["brand:pixar"] = new[] { pixar } }) });
            var nav = rig.Ctx.Nav;
            var pages = new List<ProviderPage>();
            var shell = new Baird.NewUi.Shell.Shell(new Baird.NewUi.Shell.ShellDeps(new Border(), nav, p => new FakeScreen(),
                pr => ProviderPage.For(rig.Ctx, pr) is { } made ? Add(made) : new FakeScreen(), o => new FakeScreen(), (_, _) => true, () => "x"));
            ProviderPage Add(ProviderPage made) { pages.Add(made); return made; }
            var w = new Window { Width = 1920, Height = 1080, Content = shell };
            w.Show();
            rig.Ctx.OpenProvider("disney", "Disney+");
            Dispatcher.UIThread.RunJobs();
            var disney = pages.Single();
            await disney.Loaded;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Brands", disney.RowTitles[0]);
            var tiles = CardsIn(disney).Where(c => c.Data.Kind == CardKind.Brand).ToList();
            Assert.All(tiles, c => Assert.Equal(CardShape.Wide, c.Shape));
            var pixarTile = tiles.Single(c => c.Data.Id == "brand:pixar");
            var ground = Assert.IsType<Avalonia.Media.LinearGradientBrush>(pixarTile.FallbackBorder.Background);
            Assert.Equal(new[] { Avalonia.Media.Color.Parse("#0A6E8A"), Avalonia.Media.Color.Parse("#21A3C4") }, ground.GradientStops.Select(g => g.Color));

            Assert.True(disney.OnAction(UiAction.Left, false)); // skips the opening (entered from Home)
            Assert.Contains(pixarTile.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text == "Pixar" && t.IsEffectivelyVisible); // the page shows through as it goes
            disney.OnAction(UiAction.Right, false);
            Assert.Equal("brand:pixar", ((Card)disney.LitElement!).Data.Id);
            Assert.True(disney.OnAction(UiAction.Ok, false));
            var top = nav.State.Pages[^1];
            Assert.Equal(new PageRef(NewUiContext.ProviderPage, new ProviderPageParams("disney", ProviderScope.Of(pixarTile.Data)), "Pixar"), top);
            Dispatcher.UIThread.RunJobs();
            var brand = pages[^1];
            Assert.NotSame(disney, brand);
            await brand.Loaded;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(new[] { "Films" }, brand.RowTitles);
            Assert.Contains(brand.View.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text == "Pixar" && t.Name == "scopeName");
            Assert.Equal(Avalonia.Media.Color.Parse("#1F2A4D"), Assert.IsType<Avalonia.Media.RadialGradientBrush>(((Panel)brand.View).Background).GradientStops[0].Color);

            nav.Back();
            await Wait(300);
            Assert.Equal(new PageRef(NewUiContext.ProviderPage, "disney", "Disney+"), nav.State.Pages[^1]);
            Assert.Equal("brand:pixar", ((Card)disney.LitElement!).Data.Id);
            w.Close();
        }

        [AvaloniaFact]
        public async Task Ok_on_a_category_pill_swaps_the_rows_below_and_keeps_the_pills()
        {
            var rig = HomeScreenTests.Context();
            var drama = new[]
            {
                new ProviderRow("Popular", new[] { Discovered(200), Discovered(201) }, ProviderRowKind.Trending),
                new ProviderRow("New", new[] { Discovered(210) }, ProviderRowKind.New),
            };
            var page = await PageOf(Providers.ByKey("iplayer")!, rig.Ctx, new CategoryPillsSource(), new FakeRows(NetflixRows()), new ScopedRows(new() { ["category:drama"] = drama }));
            Assert.Equal(new[] { "Categories", "Continue Watching", "Most Popular", "New" }, page.RowTitles);
            var pills = CardsIn(page).Where(c => c.Data.Kind == CardKind.Category).ToList();
            Assert.All(pills, c => Assert.Equal(CardShape.Pill, c.Shape));
            Assert.Equal(56, pills[0].ArtBorder.Height);
            Assert.Equal("category:featured", ((Card)page.LitElement!).Data.Id);
            Assert.Equal(Avalonia.Media.Color.Parse("#FF4C98"), ((Avalonia.Media.ISolidColorBrush)pills[0].ArtBorder.Background!).Color); // lit: the accent

            page.OnAction(UiAction.Right, false);
            Assert.True(page.OnAction(UiAction.Ok, false));
            await Wait(200);
            Assert.Empty(rig.Ctx.Nav.State.Pages); // no navigation
            Assert.Equal(new[] { "Categories", "Most Popular", "New" }, page.RowTitles);
            Assert.Equal("category:drama", ((Card)page.LitElement!).Data.Id);
            Assert.Contains(CardsIn(page), c => c.Data.Id == "tmdb:tv:200");
            pills = CardsIn(page).Where(c => c.Data.Kind == CardKind.Category).ToList();
            Assert.Equal(new[] { "category:drama" }, pills.Where(c => c.Selected).Select(c => c.Data.Id));

            page.OnAction(UiAction.Left, false); // back to Featured: the whole page again
            page.OnAction(UiAction.Ok, false);
            await Wait(200);
            Assert.Equal(new[] { "Categories", "Continue Watching", "Most Popular", "New" }, page.RowTitles);
            Assert.Equal(new[] { "category:featured" }, CardsIn(page).Where(c => c.Selected).Select(c => c.Data.Id));
        }

        /// <summary>A category's rows, answered only when <see cref="Answer"/> is called (or failing, given <c>fail</c>).</summary>
        private sealed class SlowScopedRows(bool fail = false) : IProviderRowSource
        {
            private readonly TaskCompletionSource<IReadOnlyList<ProviderRow>> _answer = new();
            public void Answer(params ProviderRow[] rows) => _answer.SetResult(rows);
            public Task<IReadOnlyList<ProviderRow>> RowsAsync(Provider p, System.Threading.CancellationToken ct) => Task.FromResult<IReadOnlyList<ProviderRow>>(Array.Empty<ProviderRow>());
            public Task<IReadOnlyList<ProviderRow>> RowsAsync(Provider p, ProviderScope? scope, System.Threading.CancellationToken ct) =>
                scope == null ? RowsAsync(p, ct) : fail ? throw new InvalidOperationException("down") : _answer.Task;
        }

        private static TextBlock? CategoryNote(ProviderPage page) => page.View.GetLogicalDescendants().OfType<TextBlock>().SingleOrDefault(t => t.Name == "categoryNote" && t.IsVisible);

        [AvaloniaFact]
        public async Task A_chosen_category_pill_is_marked_at_once_and_an_empty_category_says_so_under_the_pills()
        {
            var slow = new SlowScopedRows();
            var page = await PageOf(Providers.ByKey("iplayer")!, HomeScreenTests.Context().Ctx, new CategoryPillsSource(), new FakeRows(NetflixRows()), slow);
            page.OnAction(UiAction.Right, false); // Drama
            Assert.True(page.OnAction(UiAction.Ok, false));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(new[] { "category:drama" }, CardsIn(page).Where(c => c.Selected).Select(c => c.Data.Id)); // before its rows come
            Assert.Equal(new[] { "Categories", "Continue Watching", "Most Popular", "New" }, page.RowTitles); // the rows below wait
            Assert.Null(CategoryNote(page));

            slow.Answer(); // nothing in Drama
            await Wait(200);
            Assert.Equal(new[] { "Categories" }, page.RowTitles);
            var note = CategoryNote(page);
            Assert.NotNull(note);
            Assert.Equal("Nothing in Drama right now", note!.Text);
            var pill = (Card)page.LitElement!;
            Assert.True(note.Margin.Top > Avalonia.VisualExtensions.TranslatePoint(pill, new Avalonia.Point(0, pill.Bounds.Height), page.View)!.Value.Y, "the note sits under the pills");

            page.OnAction(UiAction.Left, false); // Featured: the whole page, no note
            page.OnAction(UiAction.Ok, false);
            await Wait(200);
            Assert.Null(CategoryNote(page));
        }

        [AvaloniaFact]
        public async Task A_category_that_fails_says_there_is_nothing_in_it()
        {
            var page = await PageOf(Providers.ByKey("iplayer")!, HomeScreenTests.Context().Ctx, new CategoryPillsSource(), new FakeRows(NetflixRows()), new SlowScopedRows(fail: true));
            page.OnAction(UiAction.Right, false);
            page.OnAction(UiAction.Right, false); // Comedy
            page.OnAction(UiAction.Ok, false);
            await Wait(300);
            Assert.Equal("Nothing in Comedy right now", CategoryNote(page)?.Text);
        }

        [AvaloniaFact]
        public async Task The_landing_hero_over_brand_tiles_and_category_pills_offers_no_play()
        {
            static bool Says(ProviderPage page, string text) => page.View.GetLogicalDescendants().OfType<TextBlock>().Any(t => t.Text == text && t.IsEffectivelyVisible);
            var disney = await PageOf(Providers.ByKey("disney")!, HomeScreenTests.Context().Ctx, new BrandTilesSource(), new FakeRows(NetflixRows()));
            Assert.Equal(CardKind.Brand, ((Card)disney.LitElement!).Data.Kind);
            Assert.False(Says(disney, "▶ Play"));
            var iplayer = await PageOf(Providers.ByKey("iplayer")!, HomeScreenTests.Context().Ctx, new CategoryPillsSource(), new FakeRows(NetflixRows()));
            Assert.Equal(CardKind.Category, ((Card)iplayer.LitElement!).Data.Kind);
            Assert.False(Says(iplayer, "▶ Play"));
            Assert.False(Says(iplayer, "+ Add"));
            iplayer.OnAction(UiAction.Down, false); // a title: its buttons are back
            Dispatcher.UIThread.RunJobs();
            Assert.True(Says(iplayer, "▶ Play"));
        }

        [AvaloniaFact]
        public async Task The_landing_hero_over_brand_tiles_and_category_pills_features_the_first_trending_title()
        {
            static string? HeroTitle(ProviderPage page) => page.View.GetLogicalDescendants().OfType<TextBlock>().SingleOrDefault(t => t.Name == "heroTitle" && t.IsEffectivelyVisible)?.Text;
            static ArtImage Picture(ProviderPage page) => page.View.GetLogicalDescendants().OfType<ArtImage>().Single(a => a.Name == "heroPicture");
            HomeCard Art(int id) => Discovered(id) with { Synopsis = $"About show {id}", BackdropUrl = $"https://image.tmdb.org/t/p/w780/b{id}.jpg" };
            var rows = new[]
            {
                new ProviderRow("Continue watching", new[] { Playable("cw1") }, ProviderRowKind.ContinueWatching),
                new ProviderRow("Trending on Disney+", Enumerable.Range(1, 4).Select(Art).ToList(), ProviderRowKind.Trending),
            };

            var disney = await PageOf(Providers.ByKey("disney")!, HomeScreenTests.Context().Ctx, new BrandTilesSource(), new FakeRows(rows));
            Assert.Equal(CardKind.Brand, ((Card)disney.LitElement!).Data.Kind);
            Assert.Equal("Show 1", HeroTitle(disney)); // not Continue watching's, which comes first: the trending row's
            Assert.Contains(disney.View.GetLogicalDescendants().OfType<TextBlock>(), t => t.Name == "heroSynopsis" && t.Text == "About show 1");
            Assert.Equal("https://image.tmdb.org/t/p/w1280/b1.jpg", Picture(disney).Url);

            var iplayer = await PageOf(Providers.ByKey("iplayer")!, HomeScreenTests.Context().Ctx, new CategoryPillsSource(), new FakeRows(rows[..1]));
            Assert.Equal(CardKind.Category, ((Card)iplayer.LitElement!).Data.Kind);
            Assert.Equal("Film cw1", HeroTitle(iplayer)); // no trending row: the first row with titles
        }

        [AvaloniaFact]
        public async Task A_titles_hero_shows_its_backdrop_at_w1280_while_its_tile_keeps_w780()
        {
            var card = Discovered(7) with { BackdropUrl = "https://image.tmdb.org/t/p/w780/b7.jpg" };
            var page = await Page(HomeScreenTests.Context().Ctx, new FakeRows(new ProviderRow("Trending on Netflix", new[] { card }, ProviderRowKind.Trending)));
            Assert.Equal("https://image.tmdb.org/t/p/w1280/b7.jpg", page.View.GetLogicalDescendants().OfType<ArtImage>().Single(a => a.Name == "heroPicture").Url);
            Assert.Equal("https://image.tmdb.org/t/p/w780/b7.jpg", ((Card)page.LitElement!).Data.BackdropUrl);
        }

        [AvaloniaFact]
        public async Task Ok_on_a_live_channel_plays_it_and_back_returns_to_the_space()
        {
            var rig = HomeScreenTests.Context();
            var ch = new Channel("c3", "103", "ITV1", null, "http://tvh/3");
            var live = new ProviderRow("Live channels", new[] { new HomeCard(CardKind.Channel, "c3", "103  ITV1", "The Chase", null, 0.5, "live", "TV", PlayVia.Mpv, "http://tvh/3", Channel: ch) }, ProviderRowKind.LiveChannels);
            var page = await PageOf(Providers.ByKey("itvx")!, rig.Ctx, new FakeRows(NetflixRows().Append(live).ToArray()));
            rig.Ctx.OpenProvider("itvx", "ITVX");
            Assert.Equal("Live now", page.RowTitles[0]);
            Assert.Equal("c3", ((Card)page.LitElement!).Data.Id);
            Assert.True(page.OnAction(UiAction.Ok, false));
            Assert.Equal("c3", rig.Tuned.Single().Id); // tuned live, not played as an item
            Assert.Equal(new VideoRef("live", "c3"), rig.Ctx.Nav.State.Video);
            Assert.True(rig.Ctx.Nav.State.AtVideo);
            rig.Ctx.Nav.Back();
            Assert.False(rig.Ctx.Nav.State.AtVideo);
            Assert.Equal(new PageRef(NewUiContext.ProviderPage, "itvx", "ITVX"), rig.Ctx.Nav.State.Pages[^1]);
            page.OnShow();
            await Wait(200);
            Assert.Equal("c3", ((Card)page.LitElement!).Data.Id);
        }

        // ------------------------------------------------------------------ the hero's buttons and the menu

        /// <summary>The words on a lit button or menu item.</summary>
        private static string? Words(Control? c) => c == null ? null : c is TextBlock t ? t.Text : c.GetLogicalDescendants().OfType<TextBlock>().FirstOrDefault()?.Text;

        [AvaloniaFact]
        public async Task Up_from_the_first_row_lights_play_then_the_menu()
        {
            var page = await Page(HomeScreenTests.Context().Ctx, new FakeRows(NetflixRows()));
            Assert.Equal(ProviderFocus.Rows, page.Focus);
            Assert.True(page.OnAction(UiAction.Up, false));
            Assert.Equal(ProviderFocus.Buttons, page.Focus);
            Assert.Equal("▶ Play", Words(page.LitElement));
            page.OnAction(UiAction.Right, false);
            Assert.Equal("ⓘ More info", Words(page.LitElement));
            Assert.True(page.OnAction(UiAction.Up, false));
            Assert.Equal(ProviderFocus.Menu, page.Focus);
            Assert.Equal("Home", Words(page.LitElement));
            page.OnAction(UiAction.Right, false);
            Assert.Equal("TV Shows", Words(page.LitElement));
            Assert.True(page.OnAction(UiAction.Up, false)); // nothing above the menu
            Assert.Equal(ProviderFocus.Menu, page.Focus);
            page.OnAction(UiAction.Down, false);
            Assert.Equal(ProviderFocus.Buttons, page.Focus);
            page.OnAction(UiAction.Down, false);
            Assert.Equal(ProviderFocus.Rows, page.Focus);
            Assert.Equal("cw1", ((Card)page.LitElement!).Data.Id);
        }

        [AvaloniaFact]
        public async Task Up_over_a_brand_tile_goes_straight_to_the_menu()
        {
            var rows = new[] { new ProviderRow("Trending on Disney+", Enumerable.Range(1, 4).Select(Discovered).ToList(), ProviderRowKind.Trending) };
            var disney = await PageOf(Providers.ByKey("disney")!, HomeScreenTests.Context().Ctx, new BrandTilesSource(), new FakeRows(rows));
            Assert.Equal(CardKind.Brand, ((Card)disney.LitElement!).Data.Kind);
            Assert.True(disney.OnAction(UiAction.Up, false));
            Assert.Equal(ProviderFocus.Menu, disney.Focus);
            Assert.Equal("HOME", Words(disney.LitElement));
            disney.OnAction(UiAction.Down, false); // no buttons to go back through
            Assert.Equal(ProviderFocus.Rows, disney.Focus);
        }

        [AvaloniaFact]
        public async Task Play_button_does_what_ok_on_the_card_does()
        {
            var rig = HomeScreenTests.Context();
            var page = await Page(rig.Ctx, new FakeRows(NetflixRows()));
            page.OnAction(UiAction.Right, false); // cw2
            page.OnAction(UiAction.Up, false);
            Assert.True(page.OnAction(UiAction.Ok, false));
            Assert.Equal("http://stream/cw2", rig.Engine.Plays.Single().Url);
        }

        [AvaloniaFact]
        public async Task More_info_opens_the_show_page_inside_the_provider()
        {
            var rig = HomeScreenTests.Context();
            var page = await Page(rig.Ctx, new FakeRows(NetflixRows()[1])); // Trending first
            page.OnAction(UiAction.Up, false);
            page.OnAction(UiAction.Right, false);
            Assert.Equal("ⓘ More info", Words(page.LitElement));
            Assert.True(page.OnAction(UiAction.Ok, false));
            var title = Assert.IsType<CatalogueTitle>(rig.Ctx.Nav.State.Pages[^1].Params);
            Assert.Equal("Show 1", title.Name);
            Assert.Equal("Netflix", title.PreferService);
            Assert.Empty(rig.Engine.Plays);
        }

        [AvaloniaFact]
        public async Task Add_button_toggles_the_watchlist_and_relabels()
        {
            var b = HomeDataTests.Build();
            var rig = HomeScreenTests.Context();
            var ctx = new NewUiContext(new Navigator(), rig.Ctx.Playback, b.Home, () => DateTimeOffset.UtcNow);
            ctx.Shows = new ShowData(b.Data, null, new CatalogueSearch(b.Data, b.Epg, null));
            var card = new HomeCard(CardKind.Film, "nf1", "Stranger Things", null, null, null, null, "BBC iPlayer", PlayVia.Mpv, "http://stream/nf1");
            var page = await PageOf(Providers.ByKey("iplayer")!, ctx, new FakeRows(new ProviderRow("Trending on BBC iPlayer", new[] { card }, ProviderRowKind.Trending)));
            page.OnAction(UiAction.Up, false);
            page.OnAction(UiAction.Right, false);
            Assert.Equal("+ Add", Words(page.LitElement));
            page.OnAction(UiAction.Ok, false);
            await Wait(200);
            Assert.True(b.Data.IsOnWatchlist("nf1"));
            Assert.Equal("✓ Added", Words(page.LitElement));
            page.OnAction(UiAction.Ok, false);
            await Wait(200);
            Assert.False(b.Data.IsOnWatchlist("nf1"));
            Assert.Equal("+ Add", Words(page.LitElement));
        }

        [AvaloniaFact]
        public async Task Add_button_on_a_seerr_title_adds_the_providers_copy()
        {
            var w = CatalogueTests.BuildWith(new HomeDataTests.Watchlist());
            var rig = HomeScreenTests.Context();
            rig.Ctx.Shows = w.Shows;
            var simpsons = new HomeCard(CardKind.Series, "tmdb:tv:456", "The Simpsons", "1989", null, null, null, "Seerr", PlayVia.None);
            var page = await PageOf(Providers.ByKey("iplayer")!, rig.Ctx, new FakeRows(new ProviderRow("Trending on BBC iPlayer", new[] { simpsons }, ProviderRowKind.Trending)));
            page.OnAction(UiAction.Up, false);
            page.OnAction(UiAction.Right, false);
            Assert.Equal("+ Add", Words(page.LitElement));
            page.OnAction(UiAction.Ok, false);
            page.OnAction(UiAction.Ok, false); // pressed again while the first is still going: ignored
            await Wait(500);
            Assert.True(w.Data.IsOnWatchlist("ip-simp")); // iPlayer's copy, not Jellyfin's
            Assert.Empty(rig.Toasts);
            Assert.Equal("✓ Added", Words(page.LitElement));
            page.OnAction(UiAction.Ok, false);
            await Wait(300);
            Assert.False(w.Data.IsOnWatchlist("ip-simp"));
            Assert.Equal("+ Add", Words(page.LitElement));
            Assert.Empty(rig.Toasts);
        }

        /// <summary>Runs the UI until <paramref name="done"/> holds (or fails the test after <paramref name="ms"/>).</summary>
        private static async Task Until(Func<bool> done, int ms = 3000)
        {
            var until = DateTime.UtcNow.AddMilliseconds(ms);
            while (!done())
            {
                Assert.True(DateTime.UtcNow < until, "timed out waiting");
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(10);
            }
        }

        [AvaloniaFact]
        public async Task Add_on_a_seerr_title_already_on_the_watchlist_keeps_it_there()
        {
            var watchlist = new HomeDataTests.Watchlist();
            await watchlist.AddAsync("ip-simp"); // iPlayer's copy is on the watchlist already, but Seerr's card doesn't know it
            var w = CatalogueTests.BuildWith(watchlist);
            var rig = HomeScreenTests.Context();
            rig.Ctx.Shows = w.Shows;
            var simpsons = new HomeCard(CardKind.Series, "tmdb:tv:456", "The Simpsons", "1989", null, null, null, "Seerr", PlayVia.None);
            var page = await PageOf(Providers.ByKey("iplayer")!, rig.Ctx, new FakeRows(new ProviderRow("Trending on BBC iPlayer", new[] { simpsons }, ProviderRowKind.Trending)));
            page.OnAction(UiAction.Up, false);
            page.OnAction(UiAction.Right, false);
            Assert.Equal("+ Add", Words(page.LitElement));
            page.OnAction(UiAction.Ok, false);
            Assert.Equal("…", Words(page.LitElement)); // the press shows while the title is looked up
            await Until(() => Words(page.LitElement) != "…");
            Assert.True(w.Data.IsOnWatchlist("ip-simp")); // not taken off
            Assert.Equal("✓ Added", Words(page.LitElement));
            Assert.Empty(rig.Toasts);
            page.OnAction(UiAction.Ok, false); // now it says so, a press takes it off
            await Until(() => !w.Data.IsOnWatchlist("ip-simp"));
            await Until(() => Words(page.LitElement) == "+ Add");
        }

        [AvaloniaFact]
        public async Task A_seerr_title_with_no_copy_restores_the_add_label()
        {
            var w = CatalogueTests.BuildWith(new HomeDataTests.Watchlist());
            var rig = HomeScreenTests.Context();
            rig.Ctx.Shows = w.Shows;
            var nowhere = new HomeCard(CardKind.Series, "tmdb:tv:95396", "Severance", "2022", null, null, null, "Seerr", PlayVia.None);
            var page = await PageOf(Providers.ByKey("iplayer")!, rig.Ctx, new FakeRows(new ProviderRow("Trending on BBC iPlayer", new[] { nowhere }, ProviderRowKind.Trending)));
            page.OnAction(UiAction.Up, false);
            page.OnAction(UiAction.Right, false);
            page.OnAction(UiAction.Ok, false);
            Assert.Equal("…", Words(page.LitElement));
            await Until(() => rig.Toasts.Count > 0);
            Assert.Equal("+ Add", Words(page.LitElement));
        }

        [AvaloniaFact]
        public async Task Play_pause_on_a_lit_button_or_menu_word_does_what_ok_does()
        {
            var rig = HomeScreenTests.Context();
            var page = await Page(rig.Ctx, new FakeRows(NetflixRows()));
            page.OnAction(UiAction.Right, false); // cw2
            page.OnAction(UiAction.Up, false);
            Assert.True(page.OnAction(UiAction.PlayPause, false));
            Assert.Equal("http://stream/cw2", rig.Engine.Plays.Single().Url);

            var rig2 = HomeScreenTests.Context();
            var page2 = await Page(rig2.Ctx, new FakeRows(NetflixRows()));
            page2.OnAction(UiAction.Up, false);
            page2.OnAction(UiAction.Up, false);
            page2.OnAction(UiAction.Right, false);
            Assert.Equal("TV Shows", Words(page2.LitElement));
            Assert.True(page2.OnAction(UiAction.PlayPause, false));
            Assert.Equal("TV Shows", rig2.Ctx.Nav.State.Pages[^1].Title);
        }

        [AvaloniaFact]
        public async Task Buttons_left_with_none_after_the_rows_change_give_way_to_the_rows()
        {
            var pills = new ProviderRow("Categories", new[] { new HomeCard(CardKind.Category, "category:featured", "Featured", null, null, null, null, "BBC iPlayer", PlayVia.None) }, ProviderRowKind.CategoryPills);
            var slow = new TaskCompletionSource();
            var rig = HomeScreenTests.Context();
            rig.Ctx.Providers = new ProviderData(new IProviderRowSource[] { new FakeRows(NetflixRows()[0]), new SlowRows(slow.Task, pills) });
            var page = new ProviderPage(rig.Ctx, Providers.ByKey("iplayer")!);
            new Window { Width = 1920, Height = 1080, Content = page.View }.Show();
            await Wait(200);
            page.OnAction(UiAction.Up, false);
            Assert.Equal(ProviderFocus.Buttons, page.Focus);
            slow.SetResult();
            await page.Loaded;
            await Wait(100);
            Assert.Equal(ProviderFocus.Rows, page.Focus); // iPlayer has no menu
            Assert.Equal(CardKind.Category, ((Card)page.LitElement!).Data.Kind);
        }

        [AvaloniaFact]
        public async Task Back_from_the_menu_returns_to_the_first_row_with_the_same_card()
        {
            var page = await Page(HomeScreenTests.Context().Ctx, new FakeRows(NetflixRows()));
            page.OnAction(UiAction.Right, false); // cw2
            page.OnAction(UiAction.Up, false);
            page.OnAction(UiAction.Up, false);
            Assert.Equal(ProviderFocus.Menu, page.Focus);
            Assert.True(page.OnAction(UiAction.Back, false));
            Assert.Equal(ProviderFocus.Rows, page.Focus);
            Assert.Equal("cw2", ((Card)page.LitElement!).Data.Id);
        }

        [AvaloniaFact]
        public async Task Home_menu_item_lights_the_first_card()
        {
            var page = await Page(HomeScreenTests.Context().Ctx, new FakeRows(NetflixRows()));
            page.OnAction(UiAction.Right, false); // cw2
            page.OnAction(UiAction.Up, false);
            page.OnAction(UiAction.Up, false);
            Assert.Equal("Home", Words(page.LitElement));
            Assert.True(page.OnAction(UiAction.Ok, false));
            Assert.Equal(ProviderFocus.Rows, page.Focus);
            Assert.Equal("cw1", ((Card)page.LitElement!).Data.Id);
        }

        [AvaloniaFact]
        public async Task A_live_channels_hero_offers_only_play()
        {
            var rig = HomeScreenTests.Context();
            var ch = new Channel("c1", "101", "BBC One", null, "http://tvh/1");
            var live = new ProviderRow("Live channels", new[] { new HomeCard(CardKind.Channel, "c1", "101  BBC One", "News", null, 0.5, "live", "TV", PlayVia.Mpv, "http://tvh/1", Channel: ch) }, ProviderRowKind.LiveChannels);
            var page = await PageOf(Providers.ByKey("iplayer")!, rig.Ctx, new FakeRows(live));
            Assert.Equal(CardKind.Channel, ((Card)page.LitElement!).Data.Kind);
            page.OnAction(UiAction.Up, false);
            Assert.Equal("▶ Play", Words(page.LitElement));
            page.OnAction(UiAction.Right, false);
            Assert.Equal("▶ Play", Words(page.LitElement)); // no "+ Add" for a channel
            page.OnAction(UiAction.Ok, false);
            Assert.Equal("c1", rig.Tuned.Single().Id);
        }

        // ------------------------------------------------------------------ menu pages and search inside a space

        /// <summary>The page a scoped route opens, shown and loaded.</summary>
        private static async Task<ProviderPage> Opened(NewUiContext ctx, PageRef route, params IProviderRowSource[] sources)
        {
            ctx.Providers = new ProviderData(sources);
            var page = ProviderPage.For(ctx, route)!;
            new Window { Width = 1920, Height = 1080, Content = page.View }.Show();
            await page.Loaded;
            Dispatcher.UIThread.RunJobs();
            return page;
        }

        [AvaloniaFact]
        public async Task Tv_shows_opens_a_series_only_page_named_tv_shows()
        {
            var rig = HomeScreenTests.Context();
            var page = await Page(rig.Ctx, new FakeRows(NetflixRows()));
            page.OnAction(UiAction.Up, false);
            page.OnAction(UiAction.Up, false);
            page.OnAction(UiAction.Right, false);
            Assert.Equal("TV Shows", Words(page.LitElement));
            Assert.True(page.OnAction(UiAction.Ok, false));
            var route = rig.Ctx.Nav.State.Pages[^1];
            Assert.Equal(new PageRef(NewUiContext.ProviderPage, new ProviderPageParams("netflix", ProviderScope.For(MenuTarget.Series, Netflix)), "TV Shows"), route);
            Assert.Equal("tv", ((ProviderPageParams)route.Params!).Scope!.MediaType);

            var series = new[] { new ProviderRow("Trending on Netflix", Enumerable.Range(1, 3).Select(Discovered).ToList(), ProviderRowKind.Trending) };
            var menuPage = await Opened(HomeScreenTests.Context().Ctx, route, new ScopedRows(new() { ["menu:series"] = series }));
            Assert.True(menuPage.Scoped);
            Assert.Equal(new[] { "Trending Now" }, menuPage.RowTitles);
            Assert.Contains(menuPage.View.GetLogicalDescendants().OfType<TextBlock>(), t => t.Name == "scopeName" && t.Text == "TV Shows");
            Assert.DoesNotContain(menuPage.View.GetLogicalDescendants().OfType<ProviderOpening>(), _ => true);
        }

        [AvaloniaFact]
        public async Task My_list_page_shows_nothing_message_when_empty()
        {
            var route = new PageRef(NewUiContext.ProviderPage, new ProviderPageParams("netflix", ProviderScope.For(MenuTarget.Watchlist, Netflix)), "My List");
            var page = await Opened(HomeScreenTests.Context().Ctx, route, new ScopedRows(new()));
            Assert.Contains(page.View.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text == "Nothing in My List yet" && t.IsEffectivelyVisible);
            Assert.False(SaysNothing(page));
        }

        [AvaloniaFact]
        public async Task A_live_page_with_nothing_says_nothing_on_live_right_now()
        {
            var itvx = Providers.ByKey("itvx")!;
            var route = new PageRef(NewUiContext.ProviderPage, new ProviderPageParams("itvx", ProviderScope.For(MenuTarget.Live, itvx)), "Live");
            var page = await Opened(HomeScreenTests.Context().Ctx, route, new ScopedRows(new()));
            Assert.Contains(page.View.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text == "Nothing on live right now" && t.IsEffectivelyVisible);
        }

        [AvaloniaFact]
        public async Task A_my_list_page_left_empty_says_so_when_shown_again()
        {
            var scope = ProviderScope.For(MenuTarget.Watchlist, Netflix);
            var rows = new Dictionary<string, ProviderRow[]> { [scope.Key] = new[] { new ProviderRow("My List", new[] { Playable("w1") }, ProviderRowKind.Genre) } };
            var route = new PageRef(NewUiContext.ProviderPage, new ProviderPageParams("netflix", scope), "My List");
            var page = await Opened(HomeScreenTests.Context().Ctx, route, new ScopedRows(rows));
            Assert.Equal(new[] { "My List" }, page.RowTitles);
            rows.Remove(scope.Key); // the last title taken off (on its page, then Back)
            page.OnShow();
            await Until(() => page.View.GetLogicalDescendants().OfType<TextBlock>().Any(t => t.Text == "Nothing in My List yet" && t.IsEffectivelyVisible));
        }

        [AvaloniaFact]
        public async Task A_categories_page_keeps_its_pills_where_the_skin_lists_none()
        {
            var itvx = Providers.ByKey("itvx")!;
            var pills = new ProviderRow("Categories", CategoryPillsSource.For(itvx).Select(c => new HomeCard(CardKind.Category, c.Id, c.Label, null, null, null, null, "ITVX", PlayVia.None)).ToList(), ProviderRowKind.CategoryPills);
            var trending = new ProviderRow("Trending on ITVX", Enumerable.Range(1, 3).Select(Discovered).ToList(), ProviderRowKind.Trending);
            var route = new PageRef(NewUiContext.ProviderPage, new ProviderPageParams("itvx", ProviderScope.For(MenuTarget.Categories, itvx)), "Categories");
            var page = await Opened(HomeScreenTests.Context().Ctx, route, new ScopedRows(new() { ["menu:categories"] = new[] { pills, trending } }));
            Assert.Equal(new[] { "Categories", "Popular box sets" }, page.RowTitles);
            Assert.Equal(CardKind.Category, ((Card)page.LitElement!).Data.Kind);
        }

        [AvaloniaFact]
        public async Task Back_from_a_menu_page_lights_that_menu_word()
        {
            var rig = HomeScreenTests.Context();
            rig.Ctx.Providers = new ProviderData(new IProviderRowSource[] { new FakeRows(NetflixRows()) });
            var nav = rig.Ctx.Nav;
            var made = new List<ProviderPage>();
            var shell = new Baird.NewUi.Shell.Shell(new Baird.NewUi.Shell.ShellDeps(new Border(), nav, p => new FakeScreen(),
                pr => ProviderPage.For(rig.Ctx, pr) is { } pp ? Remember(pp) : new FakeScreen(), o => new FakeScreen(), (_, _) => true, () => "x"));
            IScreen Remember(ProviderPage pp) { made.Add(pp); return pp; }
            new Window { Width = 1920, Height = 1080, Content = shell }.Show();
            nav.OpenPage(new PageRef(NewUiContext.ProviderPage, "netflix", "Netflix"));
            Dispatcher.UIThread.RunJobs();
            var space = made.Single();
            await space.Loaded;
            await Wait(200);
            space.OnAction(UiAction.Back, false); // past the opening (if it plays)
            space.OnAction(UiAction.Up, false);
            space.OnAction(UiAction.Up, false);
            space.OnAction(UiAction.Right, false);
            space.OnAction(UiAction.Right, false);
            Assert.Equal("Films", Words(space.LitElement));
            space.OnAction(UiAction.Ok, false);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(2, nav.State.Pages.Count);
            nav.Back();
            await Wait(200);
            Assert.Same(space, made[0]);
            Assert.Equal(2, made.Count); // the space was kept, not made again
            Assert.Equal(ProviderFocus.Menu, space.Focus);
            Assert.Equal("Films", Words(space.LitElement));
        }

        [AvaloniaFact]
        public async Task Back_from_search_inside_a_space_lights_the_search_word()
        {
            var rig = HomeScreenTests.Context();
            rig.Ctx.Providers = new ProviderData(new IProviderRowSource[] { new FakeRows(NetflixRows()) });
            var nav = rig.Ctx.Nav;
            var made = new List<ProviderPage>();
            var shell = new Baird.NewUi.Shell.Shell(new Baird.NewUi.Shell.ShellDeps(new Border(), nav, p => new FakeScreen(),
                pr => ProviderPage.For(rig.Ctx, pr) is { } pp ? Remember(pp) : new FakeScreen(), o => new FakeScreen(), (_, _) => true, () => "x"));
            IScreen Remember(ProviderPage pp) { made.Add(pp); return pp; }
            new Window { Width = 1920, Height = 1080, Content = shell }.Show();
            nav.OpenPage(new PageRef(NewUiContext.ProviderPage, "disney", "Disney+"));
            Dispatcher.UIThread.RunJobs();
            var space = made.Single();
            await space.Loaded;
            await Wait(200);
            space.OnAction(UiAction.Back, false); // past the opening (if it plays)
            space.OnAction(UiAction.Up, false);
            space.OnAction(UiAction.Up, false);
            space.OnAction(UiAction.Right, false);
            Assert.Equal("SEARCH", Words(space.LitElement));
            space.OnAction(UiAction.Ok, false);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(NewUiContext.ProviderSearchPage, nav.State.Pages[^1].Name);
            nav.Back();
            await Until(() => nav.State.Pages.Count == 1);
            Dispatcher.UIThread.RunJobs();
            Assert.Single(made); // the space was kept, not made again
            Assert.Equal(ProviderFocus.Menu, space.Focus);
            Assert.Equal("SEARCH", Words(space.LitElement));
        }

        [AvaloniaFact]
        public async Task Disneys_search_word_opens_search_inside_disney()
        {
            var rig = HomeScreenTests.Context();
            var disney = await PageOf(Providers.ByKey("disney")!, rig.Ctx, new FakeRows(NetflixRows()));
            disney.OnAction(UiAction.Up, false);
            disney.OnAction(UiAction.Up, false);
            disney.OnAction(UiAction.Right, false);
            Assert.Equal("SEARCH", Words(disney.LitElement));
            disney.OnAction(UiAction.Ok, false);
            Assert.Equal(new PageRef(NewUiContext.ProviderSearchPage, "disney", "Search Disney+"), rig.Ctx.Nav.State.Pages[^1]);
            Assert.Equal("Disney+", ItemActions.InsideProvider(rig.Ctx.Nav.State.Pages[^1]));
        }

        [AvaloniaFact]
        public async Task Moving_up_and_down_does_not_rebuild_the_hero()
        {
            static TextBlock HeroTitle(ProviderPage page) => page.View.GetLogicalDescendants().OfType<TextBlock>().Single(t => t.Name == "heroTitle" && t.IsEffectivelyVisible);
            var page = await Page(HomeScreenTests.Context().Ctx, new FakeRows(NetflixRows()));
            var hero = HeroTitle(page);
            page.OnAction(UiAction.Up, false);
            Assert.Same(hero, HeroTitle(page));
            page.OnAction(UiAction.Right, false);
            page.OnAction(UiAction.Up, false);
            Assert.Same(hero, HeroTitle(page));
            page.OnAction(UiAction.Down, false);
            page.OnAction(UiAction.Down, false);
            Assert.Same(hero, HeroTitle(page));
        }
    }
}
