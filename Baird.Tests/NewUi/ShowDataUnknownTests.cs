using System;
using System.Linq;
using System.Threading.Tasks;
using Baird.NewUi.Adapters;
using Baird.NewUi.Model;
using Xunit;

namespace Baird.Tests.NewUi
{
    /// <summary>A source that didn't answer is not a "no": with nothing found, the page says it is still checking, never "not available".</summary>
    public class ShowDataUnknownTests
    {
        private static ShowData Shows(CatalogueTests.World w) =>
            new(w.Data, w.Seerr, w.Search, TimeSpan.FromMilliseconds(200), TimeSpan.FromSeconds(3)) { RefreshSink = (_, _) => { } };

        [Fact]
        public async Task A_series_whose_sources_did_not_answer_is_still_checking()
        {
            var w = CatalogueTests.Build();
            var series = (await w.Search.SearchAsync("simpsons", CatalogueTests.Channels, DateTimeOffset.UtcNow)).OnDemand[0].Title!;
            Assert.NotEmpty(series.Sources);
            w.Jellyfin.HangChildren = true; w.IPlayer.HangChildren = true;

            var d = await Shows(w).DetailsAsync(series);

            Assert.True(d.CheckingLibrary);
            Assert.Equal(ShowDetails.Checking, d.Summary);
        }

        [Fact]
        public async Task A_film_no_provider_answered_for_is_still_checking()
        {
            var w = CatalogueTests.Build();
            var film = ShowData.FromCard(new HomeCard(CardKind.Film, "tmdb:movie:999", "The Simpsons Movie", "2007", null, null, "get", "Seerr", PlayVia.None));
            w.Jellyfin.HangSearch = true; w.IPlayer.HangSearch = true;

            var d = await Shows(w).DetailsAsync(film);

            Assert.Empty(d.Title.Sources);
            Assert.True(d.CheckingLibrary);
        }

        [Fact]
        public async Task A_film_one_provider_found_plays_even_when_another_did_not_answer()
        {
            var w = CatalogueTests.Build();
            var film = ShowData.FromCard(new HomeCard(CardKind.Film, "tmdb:movie:348", "Alien", "1979", null, null, null, "Seerr", PlayVia.None));
            w.IPlayer.HangSearch = true;

            var d = await Shows(w).DetailsAsync(film);

            Assert.NotEmpty(d.Title.Sources);
            Assert.False(d.CheckingLibrary);
            Assert.Equal(SeasonState.Available, d.FilmState);
        }
    }
}
