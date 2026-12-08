using System.Linq;
using Baird.Models;
using Baird.NewUi.Adapters;
using Baird.NewUi.Model;
using Baird.Services;
using Baird.ViewModels;
using Xunit;

namespace Baird.Tests.Services
{
    public class BbcIPlayerSearchTests
    {
        // Trimmed from a real iBL new-search answer: a one-off documentary comes back as an "episode" that is its own top-level
        // programme (tleo_id == id); an episode of a series names its series as tleo_id.
        private const string Answer = """
            {"new_search":{"results":[
              {"id":"m002zl1y","type":"episode","tleo_id":"m002zl1y","title":"Jared Leto: Hollywood's Dark Secret",
               "images":{"standard":"https://ichef.bbci.co.uk/images/ic/{recipe}/p0p17qpv.jpg"},
               "synopses":{"medium":"Multiple women tell the BBC."},"versions":[{"id":"m002zl1z","duration":{"value":"PT59M"}}]},
              {"id":"m0032s6p","type":"programme","title":"The Witch Farm"},
              {"id":"m0027w63","type":"episode","tleo_id":"b006t1p7","title":"Waterloo Road","subtitle":"Series 15: Episode 5"}
            ]}}
            """;

        [Fact]
        public void A_one_off_programme_is_listed_and_playable()
        {
            var items = BbcIPlayerService.ParseSearch(Answer).ToList();

            var film = Assert.Single(items, i => i.Id == "m002zl1y");
            Assert.Equal(MediaType.Video, film.Type);
            Assert.Equal("https://www.bbc.co.uk/iplayer/episode/m002zl1y", film.StreamUrl);
            Assert.Equal("", film.Subtitle);
        }

        [Fact]
        public void Series_are_listed_but_an_episode_of_a_series_is_not()
        {
            var ids = BbcIPlayerService.ParseSearch(Answer).Select(i => i.Id).ToList();

            Assert.Contains("m0032s6p", ids);
            Assert.DoesNotContain("m0027w63", ids);
        }

        [Fact]
        public void A_one_off_groups_as_a_film_on_iPlayer()
        {
            var items = BbcIPlayerService.ParseSearch(Answer).Select(i => new MediaItemViewModel(i)).ToList();

            var (titles, _) = CatalogueSearch.Group(items, System.Array.Empty<JellyseerrSearchResult>());

            var film = Assert.Single(titles, t => t.Name == "Jared Leto: Hollywood's Dark Secret");
            Assert.Equal(TitleKind.Film, film.Kind);
            Assert.Equal("BBC iPlayer", film.Best?.Service);
        }
    }
}
