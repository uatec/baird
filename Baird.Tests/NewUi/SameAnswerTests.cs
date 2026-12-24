using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Threading;
using Baird.Models;
using Baird.NewUi.Adapters;
using Baird.NewUi.Controls;
using Baird.NewUi.Core;
using Baird.NewUi.Model;
using Baird.NewUi.Remote;
using Baird.NewUi.Screens;
using Baird.NewUi.Theme;
using Baird.Services;
using Xunit;

namespace Baird.Tests.NewUi
{
    /// <summary>Two parts of Baird showing the same fact say the same thing: a tile and its page, the TV and the phone.</summary>
    public class SameAnswerTests
    {
        private static async Task Wait(int ms) { var until = DateTime.UtcNow.AddMilliseconds(ms); while (DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); await Task.Delay(15); } }

        [Fact]
        public void A_season_seerr_has_that_the_library_answered_without_is_in_your_library_not_requested()
        {
            var status = new JellyseerrMediaStatus(5, new[] { new JellyseerrSeason(1, 2, 5) }, Array.Empty<JellyseerrDownload>());
            var season = ShowData.Merge(Array.Empty<ShowData.LibrarySeason>(), status, "Jellyfin").Single();
            Assert.Equal(SeasonState.Available, season.State);
            Assert.Equal("In your library", season.StateLabel);
            Assert.All(season.Episodes, e => Assert.Equal(EpisodeState.Available, e.State));
            var d = new ShowDetails(new CatalogueTitle("Series:x", TitleKind.Series, "X", null, null, null, Array.Empty<TitleSource>(), new SeerrRef(1, "tv", 5)), new[] { season });
            Assert.Equal("In your library", d.Summary);
            Assert.Equal("In your library", ShowActions.For(d, false, true, null, null, null, DateTimeOffset.UtcNow)[0].Label);
            // The library didn't answer: not known (the page says "–"), never "in your library".
            Assert.Equal(SeasonState.Missing, ShowData.Merge(Array.Empty<ShowData.LibrarySeason>(), status, "Jellyfin", listed: false).Single().State);
        }

        [Fact]
        public async Task A_partly_available_film_says_so_on_its_page_as_on_its_tile()
        {
            var w = CatalogueTests.Build();
            w.Seerr.Status[555] = new JellyseerrMediaStatus(4, Array.Empty<JellyseerrSeason>(), Array.Empty<JellyseerrDownload>());
            var film = new CatalogueTitle("tmdb:movie:555", TitleKind.Film, "Zzyzx Road", 2006, null, null, Array.Empty<TitleSource>(), new SeerrRef(555, "movie", 4));
            Assert.Equal("partial", CatalogueSearch.CardOf(film).Badge);
            var d = await w.Shows.DetailsAsync(film);
            Assert.Equal(SeasonState.Partial, d.FilmState);
            Assert.Equal(film.Where, d.Summary);                         // "Partly in your library", the tile's words
            Assert.Equal(film.Where, ShowActions.For(d, false, true, null, null, null, DateTimeOffset.UtcNow)[0].Label); // and its button's
        }

        [Fact]
        public async Task A_series_in_jellyfin_can_be_deleted_from_its_page_as_from_its_tile()
        {
            var w = CatalogueTests.Build();
            var deleter = new Deletion(w.Data, w.Seerr, w.Search);
            var simpsons = (await w.Search.SearchAsync("simpsons", CatalogueTests.Channels, DateTimeOffset.UtcNow)).OnDemand[0];
            Assert.Contains(CardActions.For(simpsons.Card, null, deleter, false), a => a.Kind == CardActionKind.Delete);
            var d = await w.Shows.DetailsAsync(simpsons.Title!);
            var delete = Assert.Single(ShowActions.For(d, false, false, null, deleter, null, DateTimeOffset.UtcNow), a => a.Kind == TitleActionKind.Delete);
            Assert.Equal("simp", delete.Card!.Id);
        }

        [Fact]
        public void A_film_resumes_where_the_copy_watched_last_left_off()
        {
            var yesterday = DateTime.Now.AddDays(-1);
            // Half-way on Netflix last month, finished on Jellyfin yesterday: it plays from the start.
            var t = new CatalogueTitle("Film:alien", TitleKind.Film, "Alien", 1979, null, null, new[]
            {
                new TitleSource("Jellyfin", "alien", PlayVia.Mpv, "http://jf", TimeSpan.Zero, null, default, yesterday),
                new TitleSource("Netflix", "nf", PlayVia.Browser, "https://nf", TimeSpan.FromMinutes(50), 0.4, default, yesterday.AddDays(-30)),
            });
            Assert.Equal(TimeSpan.Zero, t.Best!.Resume);
            Assert.Null(CatalogueSearch.CardOf(t).Progress); // its tile shows no bar either
            // Watched on Netflix since: from there, on the page, the tile and Play alike, from the Jellyfin copy.
            var later = t with { Sources = new[] { t.Sources[0], t.Sources[1] with { LastWatched = DateTime.Now } } };
            Assert.Equal(TimeSpan.FromMinutes(50), later.Best!.Resume);
            var card = CatalogueSearch.CardOf(later);
            Assert.Equal((TimeSpan.FromMinutes(50), 0.4, "alien"), (card.Resume, card.Progress, card.Id));
        }

        [Fact]
        public async Task On_TV_finds_a_showing_as_far_ahead_as_the_guide_lists()
        {
            var w = CatalogueTests.Build();
            var now = DateTimeOffset.UtcNow;
            w.Epg.MockSchedules["ch4"] = Enumerable.Range(0, 90).Select(i => new EpgProgram
            {
                Id = $"p{i}",
                ChannelId = "ch4",
                Title = i == 80 ? "Zzyzx Road" : $"Filler {i}",
                StartUnix = now.AddMinutes(30 * i).ToUnixTimeSeconds(),
                StopUnix = now.AddMinutes(30 * i + 30).ToUnixTimeSeconds(),
            }).ToList();
            var found = await w.Search.NextShowingAsync("Zzyzx Road", CatalogueTests.Channels, now);
            Assert.Equal("p80", found?.Programme.Id); // the 81st programme: within the Guide's 160 (and its two days)
        }

        [AvaloniaFact]
        public async Task A_page_inside_a_space_has_the_spaces_own_background()
        {
            var rig = HomeScreenTests.Context();
            var w = CatalogueTests.Build();
            rig.Ctx.Search = w.Search; rig.Ctx.Shows = w.Shows;
            var iplayer = Providers.ByKey("iplayer")!;
            var page = new ShowPage(rig.Ctx, new CatalogueTitle("Film:alien", TitleKind.Film, "Alien", 1979, null, null, Array.Empty<TitleSource>()) with { PreferService = iplayer.Service });
            var stops = ((GradientBrush)((Panel)page.View).Background!).GradientStops.Select(s => s.Color);
            var space = ((GradientBrush)ProviderPage.Ground(ProviderSkins.For(iplayer))).GradientStops.Select(s => s.Color);
            Assert.Equal(space, stops);
            await Task.CompletedTask;
        }

        [AvaloniaFact]
        public async Task Play_on_a_spaces_banner_plays_what_its_hold_menu_would()
        {
            var rig = HomeScreenTests.Context();
            var world = ShowDataCacheTests.RayGunnWorld();
            rig.Ctx.Shows = world.Shows; rig.Ctx.Search = world.Search;
            rig.Ctx.Providers = new ProviderData(new[] { new Rows(new ProviderRow("Trending Now", new[] { HomeData.RequestableCard(ShowDataCacheTests.RayGunn) }, ProviderRowKind.Trending)) });
            var page = new ProviderPage(rig.Ctx, Providers.ByKey("netflix")!);
            new Window { Width = 1920, Height = 1080, Content = page.View }.Show();
            await page.Loaded;
            Dispatcher.UIThread.RunJobs();
            page.OnAction(UiAction.Up, false); // the banner's Play
            page.OnAction(UiAction.Ok, false);
            await Wait(500);
            Assert.Equal("https://www.netflix.com/watch/9", rig.Engine.Plays.Single().Url); // played, not just opened as a page
        }

        [AvaloniaFact]
        public async Task Play_on_a_spaces_banner_starts_nothing_once_the_page_is_covered()
        {
            var rig = HomeScreenTests.Context();
            var netflix = new CatalogueTests.Library("Netflix");
            netflix.Items.Add(CatalogueTests.Item("nf-ray", "Ray Gunn", "Netflix", details: "2026", stream: "https://www.netflix.com/watch/9"));
            var slow = new CatalogueTests.Gated("Netflix", netflix);
            var world = CatalogueTests.Build(slow);
            rig.Ctx.Shows = world.Shows; rig.Ctx.Search = world.Search;
            rig.Ctx.Providers = new ProviderData(new[] { new Rows(new ProviderRow("Trending Now", new[] { HomeData.RequestableCard(ShowDataCacheTests.RayGunn) }, ProviderRowKind.Trending)) });
            var page = new ProviderPage(rig.Ctx, Providers.ByKey("netflix")!);
            new Window { Width = 1920, Height = 1080, Content = page.View }.Show();
            await page.Loaded;
            Dispatcher.UIThread.RunJobs();
            var pages = rig.Ctx.Nav.State.Pages.Count;
            page.OnAction(UiAction.Up, false);
            page.OnAction(UiAction.Ok, false); // Play, while Netflix is still being asked
            page.OnHide();                     // something else comes over the page
            slow.Gate.SetResult();
            await Wait(500);
            Assert.Empty(rig.Engine.Plays);
            Assert.Equal(pages, rig.Ctx.Nav.State.Pages.Count);
        }

        private sealed class Rows(params ProviderRow[] rows) : IProviderRowSource
        {
            public Task<IReadOnlyList<ProviderRow>> RowsAsync(Provider p, System.Threading.CancellationToken ct) => Task.FromResult<IReadOnlyList<ProviderRow>>(rows);
        }
    }
}
