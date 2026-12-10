using System;
using System.Collections.Generic;
using System.Linq;
using Baird.NewUi.Adapters;
using Baird.NewUi.Model;
using Xunit;

namespace Baird.Tests.NewUi
{
    /// <summary>The inside-a-provider rules, without a screen: a title's buttons and a tile's options.</summary>
    public class ProviderActionsTests
    {
        private static readonly Provider Netflix = Providers.ByKey("netflix")!;

        private static CatalogueTitle Film(params TitleSource[] sources) =>
            new("Film:heat", TitleKind.Film, "Heat", 1995, null, null, sources) { Seerr = new SeerrRef(949, "movie", 1) };

        private static readonly TitleSource OnNetflix = new("Netflix", "nf-heat", PlayVia.Browser, "https://www.netflix.com/watch/heat");

        private static HomeCard Card(string? badge = null) =>
            new(CardKind.Film, "tmdb:movie:949", "Heat", null, null, null, badge, "Seerr", PlayVia.None);

        private static List<string> Labels(IEnumerable<TitleAction> a) => a.Select(x => x.Label).ToList();

        [Fact]
        public void Inside_with_nothing_to_play_and_requestable_is_request_only()
        {
            var r = ProviderActions.Inside(new List<TitleAction>(), Film(), Netflix, canRequest: true);
            Assert.Equal(new[] { "Request…" }, Labels(r));
            Assert.True(r[0].Primary);
        }

        [Fact]
        public void Inside_with_play_puts_request_right_after_play()
        {
            var actions = new List<TitleAction>
            {
                new(TitleActionKind.Play, "Play", true), new(TitleActionKind.Trailer, "Trailer", false),
            };
            var r = ProviderActions.Inside(actions, Film(OnNetflix), Netflix, canRequest: true);
            Assert.Equal(new[] { "Play", "Request…", "Trailer" }, Labels(r));
        }

        [Fact]
        public void Inside_with_nothing_to_play_or_request_says_not_on_provider()
        {
            var r = ProviderActions.Inside(new List<TitleAction> { new(TitleActionKind.Trailer, "Trailer", false) }, Film(), Netflix, canRequest: false);
            Assert.Equal("Not on Netflix right now", r[0].Label);
        }

        private static ShowDetails Details(CatalogueTitle t) => new(t, Array.Empty<Season>());

        [Fact]
        public void TileOptions_for_a_playable_film_lists_play_info_watchlist_request()
        {
            var t = Film(OnNetflix);
            var o = ProviderActions.TileOptions(Card(), Netflix, Details(t), inWatchlist: false, canRequest: true, fromUpNext: false);
            Assert.Equal(new[] { TileOptionKind.PlaySource, TileOptionKind.MoreInfo, TileOptionKind.Watchlist, TileOptionKind.Request }, o.Select(x => x.Kind));
            Assert.Equal("Play on Netflix", o[0].Label);
            Assert.Equal("Add to watchlist", o[2].Label);
        }

        [Fact]
        public void TileOptions_before_details_is_looking()
        {
            var o = ProviderActions.TileOptions(Card(), Netflix, null, inWatchlist: null, canRequest: true, fromUpNext: false);
            Assert.Equal(TileOptionKind.Looking, o[0].Kind);
            Assert.Equal("Looking for where it plays…", o[0].Label);
            Assert.Equal(TileOptionKind.MoreInfo, o[1].Kind);
            Assert.DoesNotContain(o, x => x.Kind == TileOptionKind.Request);
        }

        [Fact]
        public void TileOptions_from_up_next_ends_with_forget()
        {
            var o = ProviderActions.TileOptions(Card(), Netflix, Details(Film(OnNetflix)), null, false, fromUpNext: true);
            Assert.Equal(TileOptionKind.Forget, o[^1].Kind);
            var playing = ProviderActions.TileOptions(Card("playing"), Netflix, Details(Film(OnNetflix)), null, false, fromUpNext: true);
            Assert.DoesNotContain(playing, x => x.Kind == TileOptionKind.Forget);
        }
    }
}
