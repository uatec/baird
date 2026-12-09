using System;
using System.Collections.Generic;
using System.Linq;
using Baird.Models;
using Baird.NewUi.Adapters;
using Baird.NewUi.Model;
using Baird.Services;
using Baird.ViewModels;
using Xunit;

namespace Baird.Tests.NewUi
{
    public class RadioSearchTests
    {
        private static readonly DateTimeOffset Now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

        private static MediaItemViewModel Station(string id, string name, string country = "UK") => new(new MediaItemData
        {
            Id = id,
            Name = name,
            Details = country,
            ImageUrl = "",
            Synopsis = "",
            Subtitle = "",
            IsLive = true,
            Type = MediaType.Channel,
            ChannelNumber = "",
            Source = "Radio",
            StreamUrl = "http://radio/" + id,
            IsRadio = true,
        });

        private static MediaItemViewModel Tvh(string id, string name, string number) => new(new MediaItemData
        {
            Id = id,
            Name = name,
            Details = "",
            ImageUrl = "",
            Synopsis = "",
            Subtitle = "",
            IsLive = true,
            Type = MediaType.Channel,
            ChannelNumber = number,
            Source = "TV",
            StreamUrl = "http://tvh/" + id,
            IsRadio = true,
        });

        private static List<SearchHit> Channels(SearchResults r) =>
            new[] { r.Top }.Where(h => h != null).Select(h => h!).Concat(r.Channels).Where(h => h.Kind == HitKind.Channel).ToList();

        private static SearchResults Assemble(string q, IEnumerable<MediaItemViewModel> library, params Channel[] channels) =>
            CatalogueSearch.Assemble(q, library, Array.Empty<JellyseerrSearchResult>(), Array.Empty<(Channel, Programme)>(), channels, Now);

        [Fact]
        public void Internet_twin_of_a_freesat_channel_is_dropped()
        {
            var tvh = new Channel("tvh1", "750", "UK - Classic FM", null, "http://tvh/tvh1", true);
            var hits = Channels(Assemble("classic", new[] { Tvh("tvh1", "UK - Classic FM", "750"), Station("radio:classic", "Classic FM") }, tvh));
            Assert.Single(hits);
            Assert.Equal("tvh1", hits[0].Card.Id);
        }

        [Fact]
        public void Twin_is_dropped_even_when_the_radio_tag_lookup_failed()
        {
            var tvh = new Channel("tvh1", "750", "UK - Classic FM", null, "http://tvh/tvh1");
            var item = new MediaItemViewModel(new MediaItemData { Id = "tvh1", Name = "UK - Classic FM", Details = "", ImageUrl = "", Synopsis = "", Subtitle = "", IsLive = true, Type = MediaType.Channel, ChannelNumber = "750", Source = "TV", StreamUrl = "http://tvh/tvh1" });
            var hits = Channels(Assemble("classic", new[] { item, Station("radio:classic", "Classic FM") }, tvh));
            Assert.Equal("tvh1", Assert.Single(hits).Card.Id);
        }

        [Fact]
        public void A_tv_channel_with_a_radio_stations_name_does_not_swallow_it()
        {
            var tv = new Channel("tv1", "101", "Kiss", null, "http://tvh/tv1");
            var r4 = new Channel("r4", "704", "UK - BBC R4", null, "http://tvh/r4", true);
            var tvItem = new MediaItemViewModel(new MediaItemData { Id = "tv1", Name = "Kiss", Details = "", ImageUrl = "", Synopsis = "", Subtitle = "", IsLive = true, Type = MediaType.Channel, ChannelNumber = "101", Source = "TV", StreamUrl = "http://tvh/tv1" });
            var ids = Channels(Assemble("kiss", new[] { tvItem, Tvh("r4", "UK - BBC R4", "704"), Station("radio:kiss", "Kiss") }, tv, r4)).Select(h => h.Card.Id).ToList();
            Assert.Contains("tv1", ids);
            Assert.Contains("radio:kiss", ids);
        }

        [Fact]
        public void A_freesat_channel_the_search_did_not_return_is_shown_in_place_of_its_twin()
        {
            var r = new Channel("tvh1", "750", "UK - Classic FM", null, "http://tvh/tvh1", true);
            var hits = Channels(Assemble("classic", new[] { Station("radio:classic", "Classic FM") }, r));
            Assert.Equal("tvh1", Assert.Single(hits).Card.Id);
        }

        [Fact]
        public void Radio_4_finds_the_freesat_channel_and_it_can_be_the_top_hit()
        {
            var r4 = new Channel("r4", "704", "UK - BBC R4", null, "http://tvh/r4", true);
            var r = Assemble("radio 4", new[] { Station("radio:r4", "BBC Radio 4") }, r4);
            Assert.Equal("r4", Assert.Single(Channels(r)).Card.Id);
            Assert.Equal("r4", r.Top?.Card.Id);
        }

        [Fact]
        public void A_twin_and_the_tvh_hit_for_its_channel_are_listed_once()
        {
            var r4 = new Channel("r4", "704", "UK - BBC R4", null, "http://tvh/r4", true);
            var hits = Channels(Assemble("r4", new[] { Station("radio:r4", "BBC Radio 4"), Tvh("r4", "UK - BBC R4", "704") }, r4));
            Assert.Equal("r4", Assert.Single(hits).Card.Id);
        }

        [Fact]
        public void A_tv_channel_not_in_the_search_does_not_swallow_a_station()
        {
            var tv = new Channel("tv1", "101", "Kiss", null, "http://tvh/tv1");
            var hits = Channels(Assemble("kiss", new[] { Station("radio:kiss", "Kiss") }, tv));
            Assert.Contains(hits, h => h.Card.Id == "radio:kiss");
            Assert.DoesNotContain(hits, h => h.Card.Id == "tv1");
        }

        [Fact]
        public void A_numberless_radio_channel_does_not_take_a_stations_place()
        {
            var hidden = new Channel("tvh1", "0", "UK - Classic FM", null, "http://tvh/tvh1", true);
            var hits = Channels(Assemble("classic", new[] { Station("radio:classic", "Classic FM") }, hidden));
            Assert.Equal("radio:classic", Assert.Single(hits).Card.Id);
        }

        [Fact]
        public void A_number_typed_does_not_list_numberless_stations()
        {
            Assert.Empty(Channels(Assemble("750", new[] { Station("radio:kiss", "Kiss") })));
        }

        [Fact]
        public void Numberless_radio_station_is_a_channel_hit()
        {
            var hits = Channels(Assemble("kiss", new[] { Station("radio:kiss", "Kiss") }));
            var card = Assert.Single(hits).Card;
            Assert.Equal("Kiss", card.Label);
            Assert.Equal(CardKind.Channel, card.Kind);
            Assert.True(card.Channel!.IsRadio);
        }

        [Fact]
        public void Gb_order_from_the_provider_is_kept_among_equal_scores()
        {
            var hits = Channels(Assemble("zzz", new[] { Station("radio:a", "Alpha"), Station("radio:b", "Bravo"), Station("radio:c", "Charlie") }));
            Assert.Equal(new[] { "radio:a", "radio:b", "radio:c" }, hits.Select(h => h.Card.Id));
        }

        [Fact]
        public void Station_card_has_a_radio_pill_and_country()
        {
            var hits = Channels(Assemble("zzz", new[] { Station("radio:a", "Alpha", "Germany") }));
            var card = Assert.Single(hits).Card;
            Assert.Equal("radio", card.Badge);
            Assert.Equal("Radio · Germany", card.Sublabel);
        }

        [Fact]
        public void Freesat_radio_card_is_a_radio_pill_and_a_tv_channel_keeps_live()
        {
            var r = new Channel("r4", "704", "UK - BBC R4", null, "http://tvh/r4", true);
            var tv = new Channel("bbc1", "101", "BBC One", null, "http://tvh/bbc1");
            Assert.Equal("radio", CatalogueSearch.ChannelCard(r, null, Now).Badge);
            Assert.Equal("live", CatalogueSearch.ChannelCard(tv, null, Now).Badge);
        }

        [Fact]
        public void The_programme_title_wins_the_sub_line()
        {
            var r = new Channel("r4", "704", "UK - BBC R4", null, "http://tvh/r4", true);
            var p = new Programme("p", "r4", "Today", null, "", Now.AddMinutes(-5), Now.AddMinutes(55));
            Assert.Equal("Today", CatalogueSearch.ChannelCard(r, p, Now, "UK").Sublabel);
        }
    }
}
