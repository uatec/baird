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
        public async Task Home_rows_are_continue_watching_on_now_providers_then_the_rest()
        {
            var (home, _) = await Shown(FullSeerr());
            await Wait(300);
            Assert.Equal(new[] { "Continue watching", "On now", "Providers", "Your watchlist", "Downloads", "Discover" }, home.CurrentRows().Select(r => r.Title));
        }

        [AvaloniaFact]
        public async Task Providers_row_has_the_six_in_order()
        {
            var (home, _) = await Shown(FullSeerr());
            var row = home.CurrentRows().Single(r => r.Title == "Providers");
            Assert.Equal(new[] { "provider:netflix", "provider:disney", "provider:iplayer", "provider:itvx", "provider:channel4", "provider:prime" }, row.Cards.Select(c => c.Id));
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
            Assert.Contains(home.CurrentRows(), r => r.Title == "Providers" && r.Cards.Count == 6);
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
        public async Task Hold_ok_offers_item_actions_only_on_continue_watching()
        {
            var rig = HomeScreenTests.Context();
            var page = await Page(rig.Ctx, new FakeRows(NetflixRows()));
            page.OnAction(UiAction.Down, false);
            Assert.True(page.OnAction(UiAction.HoldOk, false));
            Assert.Null(rig.Ctx.Nav.State.Overlay);
            page.OnAction(UiAction.Up, false);
            Assert.True(page.OnAction(UiAction.HoldOk, false));
            Assert.Equal("itemactions-upnext", rig.Ctx.Nav.State.Overlay?.Name);
        }

        [AvaloniaFact]
        public async Task Up_from_the_first_row_is_kept_and_back_is_left_to_the_shell()
        {
            var rig = HomeScreenTests.Context();
            var page = await Page(rig.Ctx, new FakeRows(NetflixRows()));
            Assert.True(page.OnAction(UiAction.Up, false));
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
            var page = await PageOf(Providers.ByKey("disney")!, HomeScreenTests.Context().Ctx, new FakeRows(NetflixRows()));
            Assert.DoesNotContain(page.View.GetLogicalDescendants().OfType<Image>(), i => i.Name == "wordmark");
            Assert.Contains(page.View.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text == "WATCHLIST");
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
    }
}
