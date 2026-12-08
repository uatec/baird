using System;
using System.Linq;
using System.Threading.Tasks;
using Baird.Models;
using Baird.NewUi.Adapters;
using Baird.NewUi.Model;
using Baird.Services;
using Baird.ViewModels;
using Xunit;

namespace Baird.Tests.NewUi
{
    /// <summary>
    /// Anyone can upload to YouTube under any name, so a matching name there is no evidence a programme is on it: YouTube's results are
    /// never merged into another service's title (nor a Seerr one), and a page never searches YouTube for a title from elsewhere.
    /// </summary>
    public class YouTubeSeparateTests
    {
        private static MediaItemViewModel Vm(MediaItemData d) => new(d);

        [Fact]
        public void A_youtube_channel_with_a_shows_name_stays_its_own_result()
        {
            var items = new[]
            {
                Vm(CatalogueTests.Item("nf-mh", "Money Heist", source: "Netflix", type: MediaType.Brand, details: "2017")),
                Vm(CatalogueTests.Item("yt:channel/UCmh", "Money heist", source: YouTubeService.SourceName, type: MediaType.Brand, details: "Some uploader")),
            };
            var seerr = new[] { new JellyseerrSearchResult { Id = 71446, MediaType = "tv", Title = "Money Heist", ReleaseDate = "2017-05-02", MediaInfoStatus = 1 } };

            var (titles, _) = CatalogueSearch.Group(items, seerr);

            var netflix = Assert.Single(titles, t => t.Sources.Any(s => s.Service == "Netflix"));
            Assert.All(netflix.Sources, s => Assert.Equal("Netflix", s.Service));
            Assert.Equal(71446, netflix.Seerr?.TmdbId);
            var youtube = Assert.Single(titles, t => t.Sources.Any(s => s.Service == YouTubeService.SourceName));
            Assert.All(youtube.Sources, s => Assert.Equal(YouTubeService.SourceName, s.Service));
            Assert.Null(youtube.Seerr);
        }

        [Fact]
        public void Two_youtube_results_with_one_name_still_group_together()
        {
            var items = new[]
            {
                Vm(CatalogueTests.Item("yt:a", "Tom Scott", source: YouTubeService.SourceName, type: MediaType.Brand)),
                Vm(CatalogueTests.Item("yt:b", "Tom Scott", source: YouTubeService.SourceName, type: MediaType.Brand)),
            };
            var (titles, _) = CatalogueSearch.Group(items, Array.Empty<JellyseerrSearchResult>());
            Assert.Equal(2, Assert.Single(titles).Sources.Count);
        }

        [Fact]
        public async Task A_page_for_a_title_from_elsewhere_never_searches_youtube_nor_plays_an_upload_of_the_same_name()
        {
            var youtube = new CatalogueTests.Library(YouTubeService.SourceName);
            youtube.Items.Add(CatalogueTests.Item("yt:upload", "Severance", source: YouTubeService.SourceName, type: MediaType.Brand));
            var w = CatalogueTests.Build(youtube);
            var severance = ShowData.FromCard(new HomeCard(CardKind.Series, "tmdb:tv:95396", "Severance", "2022", null, null, "get", "Seerr", PlayVia.None));

            var d = await w.Shows.DetailsAsync(severance);

            Assert.DoesNotContain(d.Title.Sources, s => s.Service == YouTubeService.SourceName);
            Assert.Equal(0, youtube.SearchCalls);
        }

        [Fact]
        public void A_youtube_title_never_matches_one_from_elsewhere()
        {
            var seerrOnly = new CatalogueTitle("tmdb:movie:1", TitleKind.Film, "Arrival", 2016, null, null, Array.Empty<TitleSource>());
            var upload = new CatalogueTitle("Film:yt", TitleKind.Film, "Arrival", null, null, null, new[] { new TitleSource(YouTubeService.SourceName, "yt:v", PlayVia.Mpv) });
            var jellyfin = new CatalogueTitle("Film:jf", TitleKind.Film, "Arrival", 2016, null, null, new[] { new TitleSource("Jellyfin", "jf", PlayVia.Mpv) });
            Assert.False(CatalogueSearch.Matches(upload, seerrOnly));
            Assert.False(CatalogueSearch.Matches(upload, jellyfin));
            Assert.True(CatalogueSearch.Matches(jellyfin, seerrOnly));
        }
    
        [Fact]
        public async Task A_youtube_channel_is_never_looked_up_in_seerr_by_its_name()
        {
            var w = CatalogueTests.Build();
            var channel = new CatalogueTitle("Series:yt", TitleKind.Series, "Severance", null, null, null, new[] { new TitleSource(YouTubeService.SourceName, "yt:channel/UC1", PlayVia.Mpv) });
            Assert.Null(await w.Search.FindInSeerrAsync(channel));
        }
    }
}
