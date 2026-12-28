using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Baird.NewUi.Core;
using Baird.NewUi.Model;
using Baird.NewUi.Remote;
using Baird.Services;
using Xunit;

namespace Baird.Tests.NewUi
{
    /// <summary>"Play X" said out loud: what it plays, or opens, or says.</summary>
    public class VoicePlayTests
    {
        private static readonly DateTimeOffset Now = new(2026, 12, 27, 20, 0, 0, TimeSpan.Zero);
        private static readonly Channel BbcOne = new("ch1", "101", "BBC One", null, "http://tvh/1");

        private static readonly Channel Station = new(RadioBrowserService.IdPrefix + "abc", "", "Loki", null, "http://radio/loki", IsRadio: true);

        [Theory]
        [InlineData("the simpsons", "The Simpsons", true)]
        [InlineData("simpsons", "The Simpsons", true)]
        [InlineData("simpsons", "The Simpsons Movie", false)]
        [InlineData("bbc one", "BBC One", true)]
        [InlineData("loki", "Loki", true)]
        [InlineData("doctor who", "Doctor Who (2005)", true)]
        [InlineData("", "", false)]
        public void Confident_only_in_the_same_name(string query, string name, bool expected) =>
            Assert.Equal(expected, VoicePlay.Confident(query, name));

        [Fact]
        public async Task A_series_plays_its_next_episode()
        {
            var t = Title(TitleKind.Series, "The Simpsons", Source("simpsons"));
            var watched = Ep(1, watched: true, last: new DateTime(2026, 12, 1));
            var d = new ShowDetails(t, new[] { new Season(1, "Season 1", SeasonState.Available, "Jellyfin", new[] { watched, Ep(2) }) });
            var rig = new Rig(Results(onDemand: new[] { Hit(t) }), d);

            await rig.Voice.PlayAsync("the simpsons");

            var (card, show) = Assert.Single(rig.Played);
            Assert.Equal("e2", card.Id);
            Assert.Same(d, show);
            Assert.Equal(new[] { "Playing The Simpsons on Jellyfin" }, rig.Toasts);
            Assert.Empty(rig.Pages);
        }

        [Fact]
        public async Task A_film_plays_where_it_was_left()
        {
            var t = Title(TitleKind.Film, "Heat", Source("heat") with { Resume = TimeSpan.FromMinutes(40) });
            var rig = new Rig(Results(onDemand: new[] { Hit(t) }), new ShowDetails(t, Array.Empty<Season>()));

            await rig.Voice.PlayAsync("heat");

            var (card, _) = Assert.Single(rig.Played);
            Assert.Equal(("heat", TimeSpan.FromMinutes(40)), (card.Id, card.Resume));
            Assert.Equal(new[] { "Playing Heat on Jellyfin" }, rig.Toasts);
        }

        [Theory]
        [InlineData("request")]
        [InlineData("requested")]
        [InlineData("in library")]
        [InlineData("trailer only")]
        public async Task What_cannot_play_opens_its_page_and_requests_nothing(string state)
        {
            var seerr = new SeerrRef(456, "movie", state == "requested" ? 3 : 1);
            var t = new CatalogueTitle("tmdb:movie:456", state == "trailer only" ? TitleKind.Film : TitleKind.Series, "The Simpsons", 1989, null, null,
                Array.Empty<TitleSource>(), seerr);
            var season = state switch
            {
                "requested" => SeasonState.Requested,
                "in library" => SeasonState.Available,
                _ => SeasonState.Missing,
            };
            var d = t.Kind == TitleKind.Film
                ? new ShowDetails(t, Array.Empty<Season>())
                : new ShowDetails(t, new[] { new Season(1, "Season 1", season, null, Array.Empty<Episode>()) });
            var rig = new Rig(Results(onDemand: new[] { Hit(t) }), d);

            await rig.Voice.PlayAsync("the simpsons");

            Assert.Empty(rig.Played);
            Assert.Empty(rig.Watched);
            Assert.Equal(new[] { t }, rig.Pages);
            Assert.Equal(new[] { "The Simpsons isn't available to play." }, rig.Toasts);
        }

        [Fact]
        public async Task A_copy_with_nothing_to_stream_opens_its_page()
        {
            var t = Title(TitleKind.Film, "Heat", new TitleSource("Jellyfin", "heat", PlayVia.None));
            var rig = new Rig(Results(onDemand: new[] { Hit(t) }), new ShowDetails(t, Array.Empty<Season>()));

            await rig.Voice.PlayAsync("heat");

            Assert.Empty(rig.Played);
            Assert.Equal(new[] { t }, rig.Pages);
            Assert.Equal(new[] { "Heat isn't available to play." }, rig.Toasts);
        }

        [Fact]
        public async Task A_channel_is_watched_ahead_of_a_title()
        {
            var t = Title(TitleKind.Film, "BBC One", Source("film"));
            var rig = new Rig(Results(live: new[] { ChannelHit(BbcOne) }, onDemand: new[] { Hit(t) }), new ShowDetails(t, Array.Empty<Season>()));

            await rig.Voice.PlayAsync("bbc one");

            Assert.Equal(new[] { BbcOne }, rig.Watched);
            Assert.Empty(rig.Played);
            Assert.Equal(new[] { "Watching BBC One" }, rig.Toasts);
        }

        [Fact]
        public async Task The_service_it_plays_on_is_named()
        {
            var t = Title(TitleKind.Film, "Loki", new TitleSource("Disney+", "disney:loki", PlayVia.Browser, "https://disney/loki"));
            var rig = new Rig(Results(onDemand: new[] { Hit(t) }), new ShowDetails(t, Array.Empty<Season>()));

            await rig.Voice.PlayAsync("loki");

            Assert.Equal(new[] { "Playing Loki on Disney+" }, rig.Toasts);
        }

        [Fact]
        public async Task A_title_that_can_play_beats_a_radio_station()
        {
            var t = Title(TitleKind.Film, "Loki", Source("loki"));
            var rig = new Rig(Results(live: new[] { ChannelHit(Station) }, onDemand: new[] { Hit(t) }), new ShowDetails(t, Array.Empty<Season>()));

            await rig.Voice.PlayAsync("loki");

            Assert.Equal("loki", Assert.Single(rig.Played).Card.Id);
            Assert.Empty(rig.Watched);
        }

        [Fact]
        public async Task A_programme_on_now_beats_a_radio_station()
        {
            var rig = new Rig(Results(live: new[] { ChannelHit(Station) }, onTv: new[] { Listing(BbcOne, "Loki", Now.AddMinutes(-10)) }));

            await rig.Voice.PlayAsync("loki");

            Assert.Equal(new[] { BbcOne }, rig.Watched);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)] // and a title of that name with nothing to play
        public async Task A_radio_station_is_listened_to_when_nothing_else_can_play(bool unplayableTitle)
        {
            var t = Title(TitleKind.Film, "Loki");
            var rig = new Rig(Results(live: new[] { ChannelHit(Station) }, onDemand: unplayableTitle ? new[] { Hit(t) } : null),
                new ShowDetails(t, Array.Empty<Season>()));

            await rig.Voice.PlayAsync("loki");

            Assert.Equal(new[] { Station }, rig.Watched);
            Assert.Empty(rig.Pages);
            Assert.Empty(rig.Searches);
            Assert.Equal(new[] { "Watching Loki" }, rig.Toasts);
        }

        [Fact]
        public async Task A_programme_on_now_is_watched_when_there_is_no_title()
        {
            var two = new Channel("ch2", "102", "BBC Two", null, "http://tvh/2");
            var rig = new Rig(Results(onTv: new[] { Listing(BbcOne, "The Simpsons", Now.AddHours(1)), Listing(two, "The Simpsons", Now.AddMinutes(-10)) }));

            await rig.Voice.PlayAsync("the simpsons");

            Assert.Equal(new[] { two }, rig.Watched);
            Assert.Equal(new[] { "Watching BBC Two" }, rig.Toasts);
        }

        [Fact]
        public async Task A_programme_on_now_beats_a_title_with_nothing_to_play()
        {
            var t = Title(TitleKind.Film, "The Simpsons");
            var rig = new Rig(Results(onDemand: new[] { Hit(t) }, onTv: new[] { Listing(BbcOne, "The Simpsons", Now.AddMinutes(-10)) }),
                new ShowDetails(t, Array.Empty<Season>()));

            await rig.Voice.PlayAsync("the simpsons");

            Assert.Equal(new[] { BbcOne }, rig.Watched);
            Assert.Empty(rig.Pages);
            Assert.Equal(new[] { "Watching BBC One" }, rig.Toasts);
        }

        [Fact]
        public async Task A_later_title_that_can_play_beats_an_earlier_one_that_cannot()
        {
            var bare = Title(TitleKind.Film, "Simpsons");
            var owned = Title(TitleKind.Film, "The Simpsons", Source("owned"));
            var rig = new Rig(Results(onDemand: new[] { Hit(bare), Hit(owned) }), t => new ShowDetails(t, Array.Empty<Season>()));

            await rig.Voice.PlayAsync("simpsons");

            Assert.Equal("owned", Assert.Single(rig.Played).Card.Id);
            Assert.Empty(rig.Pages);
            Assert.Equal(new[] { "Playing The Simpsons on Jellyfin" }, rig.Toasts);
        }

        [Fact]
        public async Task Only_a_near_match_shows_the_search()
        {
            var t = Title(TitleKind.Film, "The Simpsons Movie", Source("movie"));
            var rig = new Rig(Results(onDemand: new[] { Hit(t) }), new ShowDetails(t, Array.Empty<Season>()));

            await rig.Voice.PlayAsync("simpsons");

            Assert.Equal(new[] { "simpsons" }, rig.Searches);
            Assert.Empty(rig.Played);
            Assert.Empty(rig.Pages);
            Assert.Empty(rig.Toasts);
        }

        [Fact]
        public async Task Nothing_found_says_so()
        {
            var rig = new Rig(SearchResults.Empty);

            await rig.Voice.PlayAsync("loki");

            Assert.Equal(new[] { "I couldn't find loki." }, rig.Toasts);
            Assert.Empty(rig.Searches);
        }

        private static TitleSource Source(string id) => new("Jellyfin", id, PlayVia.Mpv, $"http://jf/{id}");

        private static CatalogueTitle Title(TitleKind kind, string name, params TitleSource[] sources) =>
            new($"{kind}:{name}", kind, name, null, null, null, sources);

        private static Episode Ep(int n, bool watched = false, DateTime? last = null) =>
            new(1, n, $"{n}. Episode {n}", null, null, EpisodeState.Available, Source($"e{n}"), watched, LastWatched: last);

        private static SearchHit Hit(CatalogueTitle t) =>
            new(HitKind.Title, new HomeCard(CardKind.Series, t.Key, t.Name, null, null, null, null, "Jellyfin", PlayVia.Mpv, Title: t), t);

        private static SearchHit ChannelHit(Channel c) =>
            new(HitKind.Channel, new HomeCard(CardKind.Channel, c.Id, c.Label, null, null, null, null, "TV", PlayVia.Mpv, c.StreamUrl, Channel: c));

        private static SearchHit Listing(Channel c, string title, DateTimeOffset start)
        {
            var p = new Programme($"p-{c.Id}", c.Id, title, null, null, start, start.AddMinutes(30));
            return new(HitKind.Listing, new HomeCard(CardKind.Episode, p.Id, title, null, null, null, null, "TV", PlayVia.Mpv, c.StreamUrl, Channel: c, Programme: p));
        }

        private static SearchResults Results(SearchHit[]? live = null, SearchHit[]? onDemand = null, SearchHit[]? onTv = null) =>
            new("q", live ?? Array.Empty<SearchHit>(), onDemand ?? Array.Empty<SearchHit>(), onTv ?? Array.Empty<SearchHit>(), Array.Empty<SearchHit>());

        private sealed class Rig : IPhonePlayer
        {
            public readonly List<(HomeCard Card, ShowDetails? Show)> Played = new();
            public readonly List<Channel> Watched = new();
            public readonly List<CatalogueTitle> Pages = new();
            public readonly List<string> Searches = new();
            public readonly List<string> Toasts = new();
            public readonly VoicePlay Voice;

            public Rig(SearchResults results, ShowDetails? details = null) : this(results, _ => details!) { }

            public Rig(SearchResults results, Func<CatalogueTitle, ShowDetails> details) =>
                Voice = new VoicePlay(_ => Task.FromResult(results), t => Task.FromResult(details(t)), this, () => Now, Pages.Add, Searches.Add, Toasts.Add);

            public Task PlayAsync(HomeCard card, ShowDetails? show = null) { Played.Add((card, show)); return Task.CompletedTask; }
            public Task WatchAsync(Channel channel) { Watched.Add(channel); return Task.CompletedTask; }
            public string? PlayingId => null;
            public void LibraryChanged() => throw new InvalidOperationException("Voice play changes nothing in the library");
            public Task<CatalogueTitle?> SeriesOfAsync(HomeCard episode) => Task.FromResult<CatalogueTitle?>(null);
            public Task ForgetAsync(HomeCard card) => throw new InvalidOperationException("Voice play forgets nothing");
        }
    }
}
