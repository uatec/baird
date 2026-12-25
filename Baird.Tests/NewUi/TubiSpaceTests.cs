using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Baird.NewUi.Adapters;
using Baird.NewUi.Model;
using Baird.NewUi.Theme;
using Baird.Tests.Services;
using Xunit;

namespace Baird.Tests.NewUi
{
    /// <summary>Tubi's space: its rows are Tubi's own (not Seerr's), and so is Home's "Popular on Tubi".</summary>
    public class TubiSpaceTests
    {
        private static Provider Tubi => Providers.ByKey("tubi")!;

        private static HomeDataTests.Seerr SeerrWithTitles() => new()
        {
            Movies = { new() { Id = 2, MediaType = "movie", Title = "Heat", PosterPath = "/h.jpg" } },
            Tv = { new() { Id = 3, MediaType = "tv", Title = "Andor", PosterPath = "/a.jpg" } },
        };

        [Fact]
        public async Task The_space_has_Tubis_rows_in_its_order_Featured_leading()
        {
            var rows = await new TubiRowSource(new FakeTubiHttp().Catalogue()).RowsAsync(Tubi, CancellationToken.None);

            Assert.Equal(new[] { "Featured", "Drama" }, rows.Select(r => r.Title));
            Assert.Equal(new[] { ProviderRowKind.Trending, ProviderRowKind.Genre }, rows.Select(r => r.Kind));
            // As the space shows them: Featured under its own name, then Tubi's rows under theirs.
            Assert.Equal(new[] { "Featured", "Drama" }, Baird.NewUi.Screens.ProviderPage.Arrange(ProviderSkins.For(Tubi), rows, false).Select(r => r.Title));
        }

        [Fact]
        public async Task A_film_card_plays_from_its_page_and_a_series_card_opens_its_seasons()
        {
            var rows = await new TubiRowSource(new FakeTubiHttp().Catalogue()).RowsAsync(Tubi, CancellationToken.None);
            var film = rows[0].Cards[0];
            Assert.Equal(CardKind.Film, film.Kind);
            Assert.Equal("tubi:v:100068291", film.Id);
            Assert.Equal("Terrifier 3", film.Label);
            Assert.Equal("2024", film.Sublabel);
            Assert.Equal("https://tubitv.com/movies/100068291", film.StreamUrl);
            Assert.NotEqual(PlayVia.None, film.Via);
            Assert.Equal("Tubi", film.Source);
            Assert.EndsWith("t3-poster", film.ImageUrl);
            Assert.EndsWith("t3-wide", film.BackdropUrl); // the space's wide tiles and hero
            Assert.Same(Tubi, Providers.ForSource(film.Source));

            var series = rows[0].Cards[1];
            Assert.Equal(CardKind.Series, series.Kind);
            Assert.Equal("tubi:s:300023804", series.Id);
            Assert.Equal(PlayVia.None, series.Via);
            Assert.Null(series.StreamUrl);
        }

        [Theory]
        [InlineData(MenuTarget.Films, "content_mode=movie")]
        [InlineData(MenuTarget.Series, "content_mode=tv")]
        public async Task Movies_and_TV_Shows_are_Tubis_own_pages(MenuTarget target, string asked)
        {
            var http = new FakeTubiHttp();
            var rows = await new TubiRowSource(http.Catalogue()).RowsAsync(Tubi, ProviderScope.For(target, Tubi), CancellationToken.None);
            Assert.NotEmpty(rows);
            Assert.Contains(asked, http.Gets.Last().RequestUri!.Query);
        }

        [Theory]
        [InlineData(MenuTarget.Watchlist)]
        [InlineData(MenuTarget.Live)]
        public async Task Pages_Tubi_has_none_of_ask_it_nothing(MenuTarget target)
        {
            var http = new FakeTubiHttp();
            Assert.Empty(await new TubiRowSource(http.Catalogue()).RowsAsync(Tubi, ProviderScope.For(target, Tubi), CancellationToken.None));
            Assert.Empty(http.Requests);
        }

        [Fact]
        public async Task Other_spaces_get_nothing_from_Tubi()
        {
            var http = new FakeTubiHttp();
            Assert.Empty(await new TubiRowSource(http.Catalogue()).RowsAsync(Providers.ByKey("netflix")!, CancellationToken.None));
            Assert.Empty(http.Requests);
        }

        [Fact]
        public async Task Seerr_is_not_asked_for_Tubis_rows()
        {
            var seerr = SeerrWithTitles();
            var home = new HomeData(null!, null!, seerr);
            Assert.Empty(await new SeerrProviderSource(home, seerr, () => DateTimeOffset.Now).RowsAsync(Tubi, CancellationToken.None));
            Assert.Empty(await home.ServiceTrendingAsync(Tubi.TmdbId));
        }

        [Fact]
        public async Task Homes_Popular_on_Tubi_is_Tubis_Featured_row()
        {
            var home = new HomeData(null!, null!, SeerrWithTitles()) { OwnPopular = new TubiRowSource(new FakeTubiHttp().Catalogue()).PopularAsync };

            var cards = await home.ServiceRowAsync(Tubi);

            Assert.Equal(new[] { "Terrifier 3", "The Decoder" }, cards.Select(c => c.Label));
            Assert.Same(Tubi, HomeData.ServiceOfRow(HomeData.ServiceRowTitle(Tubi)));
            Assert.Equal("Popular on Tubi", HomeData.ServiceRowTitle(Tubi));
        }

        [Fact]
        public async Task Popular_on_Tubi_is_empty_not_a_failure_when_Tubi_fails()
        {
            var http = new FakeTubiHttp();
            var home = new HomeData(null!, null!, null) { OwnPopular = _ => throw new InvalidOperationException("down") };
            Assert.Empty(await home.ServiceRowAsync(Tubi));
            Assert.Empty(await new HomeData(null!, null!, null).ServiceRowAsync(Tubi)); // nothing set
        }

        [Fact]
        public void The_skin_menu_is_backed_and_the_opening_is_the_plain_fade()
        {
            var skin = ProviderSkins.For(Tubi);
            Assert.Equal(new[] { ("Home", MenuTarget.Home), ("Movies", MenuTarget.Films), ("TV Shows", MenuTarget.Series), ("My List", MenuTarget.Watchlist), ("Search", MenuTarget.Search) },
                skin.Menu.Select(m => (m.Label, m.Target)));
            Assert.Equal(OpeningStyle.LogoFade, skin.Opening);
            Assert.NotNull(ProviderAssets.Wordmark("tubi"));
            Assert.Null(ProviderAssets.OpeningSound("tubi"));
        }

        [Fact]
        public void Tubi_ranks_after_every_other_copy_of_a_title() =>
            Assert.True(CatalogueSearch.ServiceRank("Tubi") > CatalogueSearch.ServiceRank("Netflix"));
    }
}
