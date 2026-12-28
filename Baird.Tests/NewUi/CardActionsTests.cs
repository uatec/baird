using System;
using System.Linq;
using Baird.NewUi.Adapters;
using Baird.NewUi.Model;
using Xunit;

namespace Baird.Tests.NewUi
{
    /// <summary>A card's actions (hold OK), decided without a screen (the TV and the phone share them).</summary>
    public class CardActionsTests
    {
        private static readonly DateTimeOffset Now = new(2026, 12, 7, 20, 0, 0, TimeSpan.Zero);

        private static HomeCard Film(TimeSpan resume = default, string? badge = null) =>
            new(CardKind.Film, "film1", "Casper", "1995", null, 0.4, badge, "Jellyfin: x", PlayVia.Mpv, "http://jf/film1", resume);

        private static Deletion Deleter()
        {
            var w = CatalogueTests.Build();
            return new Deletion(w.Data, w.Seerr, w.Search);
        }

        private static string[] Labels(params CardAction[] a) => a.Select(x => x.Label).ToArray();

        [Fact]
        public void Channel_menu_offers_watchlist()
        {
            var ch = new Channel("c1", "1", "BBC One", null, "http://tv/c1");
            var card = new HomeCard(CardKind.Channel, "c1", "BBC One", null, null, null, "live", "TV", PlayVia.Mpv, Channel: ch);
            var off = CardActions.For(card, false, null, false);
            Assert.Equal(CardActionKind.WatchNow, off[0].Kind);
            Assert.Contains("Add to watchlist", off.Select(a => a.Label));
            Assert.Contains("Remove from watchlist", CardActions.For(card, true, null, false).Select(a => a.Label));
        }

        [Fact]
        public void Channel_menu_without_watchlist_state_has_none()
        {
            var ch = new Channel("c1", "1", "BBC One", null, "http://tv/c1");
            var card = new HomeCard(CardKind.Channel, "c1", "BBC One", null, null, null, "live", "TV", PlayVia.Mpv, Channel: ch);
            Assert.DoesNotContain(CardActions.For(card, null, null, false), a => a.Kind == CardActionKind.Watchlist);
        }

        [Fact]
        public void Channel_card_offers_watch_programme_schedule()
        {
            var ch = new Channel("c1", "1", "BBC One", null, "http://tv/c1");
            var prog = new Programme("p1", "c1", "Bargain Hunt", null, null, Now, Now.AddHours(1));
            var card = new HomeCard(CardKind.Channel, "c1", "BBC One", null, null, null, null, "TvHeadend", PlayVia.Mpv, Channel: ch, Programme: prog);
            var actions = CardActions.For(card, null, null, false, canFindProgramme: true, hasSchedule: true);
            Assert.Equal(new[] { (CardActionKind.WatchNow, "Watch now"), (CardActionKind.OpenProgramme, "Open “Bargain Hunt”"),
                (CardActionKind.ChannelSchedule, "This channel's schedule") }, actions.Select(a => (a.Kind, a.Label)));
        }

        [Fact]
        public void Resumable_episode_offers_Resume_and_Play_from_the_start()
        {
            var ep = new HomeCard(CardKind.Episode, "ep1", "Lamentis", "S1:E3", null, 0.2, null, "Jellyfin: x", PlayVia.Mpv, "http://jf/ep1", TimeSpan.FromMinutes(5));
            var actions = CardActions.For(ep, false, null, false, canOpenPages: true, canFindSeries: true);
            Assert.Equal(new[] { (CardActionKind.Resume, "Resume"), (CardActionKind.PlayFromStart, "Play from the start"),
                (CardActionKind.OpenSeries, "Open the series"), (CardActionKind.Watchlist, "Add to watchlist") }, actions.Select(a => (a.Kind, a.Label)));
            Assert.Equal("Remove from watchlist", CardActions.For(Film(), true, null, false).Last().Label);
        }

        [Fact]
        public void Playing_card_offers_no_Delete_Discard_or_Forget()
        {
            var deleter = Deleter();
            var asked = new HomeCard(CardKind.Film, "tmdb:movie:7", "Heat", null, null, null, "requested", "Seerr", PlayVia.None,
                Title: new CatalogueTitle("tmdb:movie:7", TitleKind.Film, "Heat", null, null, null, Array.Empty<TitleSource>(), new SeerrRef(7, "movie", 2)));
            Assert.Contains(CardActions.For(asked, null, deleter, true), a => a.Kind == CardActionKind.Discard);
            Assert.Contains(CardActions.For(asked, null, deleter, true), a => a.Kind == CardActionKind.Forget);
            var playing = asked with { Badge = "playing" };
            Assert.DoesNotContain(CardActions.For(playing, null, deleter, true), a => a.Kind is CardActionKind.Delete or CardActionKind.Discard or CardActionKind.Forget);
        }

        [Fact]
        public void Forget_only_from_up_next()
        {
            Assert.DoesNotContain(CardActions.For(Film(), null, null, false), a => a.Kind == CardActionKind.Forget);
            Assert.Equal((CardActionKind.Forget, "Forget this"), CardActions.For(Film(), null, null, true).Select(a => (a.Kind, a.Label)).Last());
        }

        [Fact]
        public void Seerr_get_card_opens_the_page_to_request_it()
        {
            var get = new HomeCard(CardKind.Film, "tmdb:movie:7", "Heat", null, null, null, "get", "Seerr", PlayVia.None);
            Assert.Equal(new[] { "Open the page to request it" }, Labels(CardActions.For(get, false, null, false).ToArray()));
            Assert.Equal(new[] { "Open the page" }, Labels(CardActions.For(get with { Badge = null }, false, null, false).ToArray()));
        }
    }
}
