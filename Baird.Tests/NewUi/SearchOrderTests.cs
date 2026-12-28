using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Baird.Models;
using Baird.NewUi.Adapters;
using Baird.NewUi.Model;
using Baird.NewUi.Remote;
using Baird.Services;
using Baird.ViewModels;
using Xunit;

namespace Baird.Tests.NewUi
{
    /// <summary>Search results come in a fixed order — Live · On demand · On TV · YouTube — with no "Top result".</summary>
    public class SearchOrderTests
    {
        private static readonly DateTimeOffset Now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);
        private static readonly Channel Bbc1 = new("ch1", "101", "BBC One", null, "http://tvh/1");
        private static readonly Channel Mission = new("mtv", "150", "Mission TV", null, "http://tvh/mtv");

        private static MediaItemViewModel Vm(MediaItemData d) => new(d);
        private static MediaItemViewModel Film(string id, string name) => Vm(CatalogueTests.Item(id, name));
        private static MediaItemViewModel Video(string id, string name) => Vm(CatalogueTests.Item(id, name, source: YouTubeService.SourceName));
        private static MediaItemViewModel Live(Channel c) => Vm(CatalogueTests.Item(c.Id, c.Name, source: "TV", type: MediaType.Channel, live: true, number: c.Number, stream: c.StreamUrl));

        private static (Channel, Programme) Listing(Channel c, string title) =>
            (c, new Programme("p:" + title, c.Id, title, null, null, Now.AddHours(2), Now.AddHours(3)));

        private static SearchResults Assemble(string q, IEnumerable<MediaItemViewModel> library, IReadOnlyList<(Channel, Programme)>? listings = null,
            IReadOnlyList<string>? pending = null, IEnumerable<JellyseerrSearchResult>? seerr = null) =>
            CatalogueSearch.Assemble(q, library, seerr ?? Array.Empty<JellyseerrSearchResult>(), listings ?? Array.Empty<(Channel, Programme)>(),
                new[] { Bbc1, Mission }, Now, pending: pending);

        [Fact]
        public void Search_sections_come_in_a_fixed_order()
        {
            var r = Assemble("mission", new[] { Live(Mission), Film("f1", "Mission"), Video("yt1", "Mission highlights") },
                new[] { Listing(Bbc1, "Mission") });
            Assert.Equal("mtv", Assert.Single(r.Live).Card.Id);
            Assert.All(r.Live, h => Assert.Equal(HitKind.Channel, h.Kind));
            Assert.Equal("Mission", Assert.Single(r.OnDemand).Title!.Name);
            Assert.False(CatalogueSearch.OnYouTube(r.OnDemand[0].Title!));
            Assert.Equal(HitKind.Listing, Assert.Single(r.OnTv).Kind);
            var yt = Assert.Single(r.YouTube);
            Assert.Equal("Mission highlights", yt.Title!.Name);
            Assert.True(CatalogueSearch.OnYouTube(yt.Title!));
        }

        [Fact]
        public void YouTube_only_titles_never_sit_with_on_demand()
        {
            var r = Assemble("mission impossible", new[] { Video("yt1", "Every Mission Impossible stunt"), Film("f1", "Mission Impossible") });
            Assert.Equal(new[] { "Mission Impossible" }, r.OnDemand.Select(h => h.Title!.Name));
            Assert.Equal(new[] { "Every Mission Impossible stunt" }, r.YouTube.Select(h => h.Title!.Name));
        }

        [Fact]
        public void Seerr_only_titles_are_on_demand()
        {
            var seerr = new[] { new JellyseerrSearchResult { Id = 7, MediaType = "movie", Title = "Mission Impossible", ReleaseDate = "1996-05-22" } };
            var r = Assemble("mission impossible", Array.Empty<MediaItemViewModel>(), seerr: seerr);
            Assert.Equal("Mission Impossible", Assert.Single(r.OnDemand).Title!.Name);
            Assert.Empty(r.YouTube);
        }

        [Fact]
        public void A_single_channel_match_stays_in_Live()
        {
            var r = Assemble("bbc one", new[] { Live(Bbc1) });
            Assert.Equal("ch1", Assert.Single(r.Live).Card.Id);
            Assert.Empty(r.OnDemand);
            Assert.Empty(r.OnTv);
            Assert.Empty(r.YouTube);
            Assert.False(r.IsEmpty);
        }

        [Fact]
        public void Rows_keep_their_place_as_sources_answer()
        {
            // Only the guide and YouTube have answered: the YouTube video stays in YouTube, and nothing is lifted out.
            var early = Assemble("mission", new[] { Video("yt1", "Mission highlights") }, new[] { Listing(Bbc1, "Mission") }, new[] { "Jellyfin", "TV" });
            Assert.Empty(early.Live);
            Assert.Empty(early.OnDemand);
            Assert.Single(early.OnTv);
            Assert.Equal("yt1", Assert.Single(early.YouTube).Title!.Sources[0].ItemId);
            // Everything has answered: each kind is still in its own section, the earlier hits where they were.
            var done = Assemble("mission", new[] { Video("yt1", "Mission highlights"), Live(Mission), Film("f1", "Mission") }, new[] { Listing(Bbc1, "Mission") });
            Assert.Single(done.Live);
            Assert.Single(done.OnDemand);
            Assert.Equal(early.OnTv.Select(h => h.Card.Id), done.OnTv.Select(h => h.Card.Id));
            Assert.Equal(early.YouTube.Select(h => h.Card.Id), done.YouTube.Select(h => h.Card.Id));
        }

        [Fact]
        public void A_number_typed_lists_channels_in_Live()
        {
            var r = Assemble("101", Array.Empty<MediaItemViewModel>());
            Assert.Equal("ch1", Assert.Single(r.Live).Card.Id);
        }

        [Fact]
        public void Phone_results_are_grouped_in_the_same_order()
        {
            PhoneItem I(string id) => new(id, "film", id, null, null, null, false, false);
            var json = PhoneAppJson.Results(1, true, Array.Empty<string>(), new[] { I("l") }, new[] { I("d") }, new[] { I("t") }, new[] { I("y") });
            using var doc = JsonDocument.Parse(json);
            var names = doc.RootElement.EnumerateObject().Select(p => p.Name).ToList();
            Assert.Equal(new[] { "t", "id", "done", "pending", "live", "onDemand", "onTv", "youTube" }, names);
            Assert.DoesNotContain("top", names);
            Assert.Equal("y", doc.RootElement.GetProperty("youTube")[0].GetProperty("ref").GetString());
        }
    }
}
