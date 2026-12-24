using System;
using System.Linq;
using Baird.NewUi.Adapters;
using Baird.NewUi.Model;
using Xunit;

namespace Baird.Tests.NewUi
{
    /// <summary>The show page's buttons, decided without a screen (the TV and the phone share them).</summary>
    public class ShowActionsTests
    {
        private static readonly DateTimeOffset Now = new(2026, 12, 7, 20, 0, 0, TimeSpan.Zero);

        [Fact]
        public void An_episode_is_known_by_its_source_else_its_show_and_code()
        {
            var t = Series(new TitleSource("Jellyfin", "andor", PlayVia.None));
            var held = new Episode(1, 2, "2. Cassian", null, null, EpisodeState.Available, new TitleSource("Jellyfin", "ep2", PlayVia.Mpv, "http://s/ep2"));
            var missing = new Episode(1, 3, "3. Reckoning", null, null, EpisodeState.Missing);
            var d = new ShowDetails(t, new[] { new Season(1, "Season 1", SeasonState.Available, "Jellyfin", new[] { held, missing }) });
            Assert.Equal("ep2", ShowActions.EpisodeId(d, held));
            Assert.Equal("series:andor:S1 E3", ShowActions.EpisodeId(d, missing));
            Assert.Equal(ShowActions.EpisodeId(d, missing), ShowActions.EpisodeCard(d, missing).Id); // the card goes by the same id
        }

        private static CatalogueTitle Series(params TitleSource[] sources) =>
            new("series:andor", TitleKind.Series, "Andor", 2022, null, null, sources, new SeerrRef(83867, "tv", 4));

        private static CatalogueTitle Film(SeerrRef? seerr, params TitleSource[] sources) =>
            new("film:heat", TitleKind.Film, "Heat", 1995, null, null, sources, seerr);

        private static Episode Ep(int season, int n, EpisodeState state = EpisodeState.Available, bool watched = false, DateTime? last = null) =>
            new(season, n, $"{n}. Episode {n}", null, null, state,
                state == EpisodeState.Available ? new TitleSource("Jellyfin", $"s{season}e{n}", PlayVia.Mpv) : null, watched, LastWatched: last);

        private static Season Season(int n, SeasonState state, double? download = null, params Episode[] eps) =>
            new(n, $"Season {n}", state, state == SeasonState.Available ? "Jellyfin" : null, eps, eps.Length, Download: download);

        private static Deletion Deleter()
        {
            var w = CatalogueTests.Build();
            return new Deletion(w.Data, w.Seerr, w.Search);
        }

        private static (TitleActionKind, string, bool)[] Shape(ShowDetails d, bool checking = false, bool canRequest = false, bool inWatchlist = false, Deletion? deleter = null) =>
            ShowActions.For(d, checking, canRequest, inWatchlist, deleter, null, Now).Select(a => (a.Kind, a.Label, a.Primary)).ToArray();

        [Fact]
        public void Play_from_lists_every_source_best_first_with_resume_hints()
        {
            var jf = new TitleSource("Jellyfin", "heat-jf", PlayVia.Mpv, Resume: TimeSpan.FromMinutes(42));
            var nf = new TitleSource("Netflix", "heat-nf", PlayVia.Browser);
            var entries = ShowActions.PlayFrom(Film(null, jf, nf), null);
            Assert.Equal(new (string, string?)[] { ("Your library", "Resume from 42 min"), ("Netflix", null) }, entries.Select(e => (e.Label, e.Hint)));
            Assert.Equal(new[] { jf, nf }, entries.Select(e => e.Source));
            var long_ = new TitleSource("Jellyfin", "x", PlayVia.Mpv, Resume: TimeSpan.FromMinutes(75));
            Assert.Equal("Resume from 1 h 15 min", ShowActions.PlayFrom(Film(null, long_), null)[0].Hint);
        }

        [Fact]
        public void Play_from_gives_no_hint_for_a_resume_point_under_a_minute()
        {
            var jf = new TitleSource("Jellyfin", "heat-jf", PlayVia.Mpv, Resume: TimeSpan.FromSeconds(40));
            Assert.Null(ShowActions.PlayFrom(Film(null, jf), null)[0].Hint);
            var minute = jf with { Resume = TimeSpan.FromSeconds(60) };
            Assert.Equal("Resume from 1 min", ShowActions.PlayFrom(Film(null, minute), null)[0].Hint);
        }

        [Fact]
        public void Where_something_plays_inside_a_provider_is_an_adapter_rule()
        {
            var netflix = Providers.All.First(p => p.Key == "netflix");
            Assert.Equal("From your library", ShowActions.SourceNote("Jellyfin", netflix));
            Assert.Equal("On BBC iPlayer", ShowActions.SourceNote("BBC iPlayer", netflix));
            Assert.Null(ShowActions.SourceNote("Netflix", netflix));
            Assert.Null(ShowActions.SourceNote("Jellyfin", null));
        }

        [Fact]
        public void Inside_a_provider_its_own_copy_comes_first_and_others_say_where()
        {
            var netflix = Providers.All.First(p => p.Key == "netflix");
            var jf = new TitleSource("Jellyfin", "heat-jf", PlayVia.Mpv);
            var nf = new TitleSource("Netflix", "heat-nf", PlayVia.Browser);
            var entries = ShowActions.PlayFrom(Film(null, nf, jf), netflix);
            Assert.Equal(new[] { netflix.Name, "From your library" }, entries.Select(e => e.Label));
        }

        [Fact]
        public void Series_with_next_episode_plays_it_first()
        {
            var watched = Ep(1, 1, watched: true, last: new DateTime(2026, 12, 1));
            var next = Ep(1, 2);
            var d = new ShowDetails(Series(new TitleSource("Jellyfin", "andor", PlayVia.Mpv)), new[] { Season(1, SeasonState.Available, null, watched, next) });
            var actions = ShowActions.For(d, false, false, false, null, null, Now);
            Assert.Equal(new[] { (TitleActionKind.Play, "Next S1 E2", true), (TitleActionKind.Watchlist, "Watchlist", false) },
                actions.Select(a => (a.Kind, a.Label, a.Primary)));
            Assert.Same(next, actions[0].Episode);
            Assert.Equal(new[] { (TitleActionKind.Play, "Next S1 E2", true), (TitleActionKind.Watchlist, "In watchlist", false) },
                Shape(d, inWatchlist: true).Take(2));
        }

        [Fact]
        public void Film_with_resume_says_Resume()
        {
            var src = new TitleSource("Jellyfin", "heat", PlayVia.Mpv, Resume: TimeSpan.FromMinutes(40));
            var actions = ShowActions.For(new ShowDetails(Film(null, src), Array.Empty<Season>()), false, false, false, null, null, Now);
            Assert.Equal(new[] { (TitleActionKind.Play, "Resume", true), (TitleActionKind.Watchlist, "Watchlist", false) },
                actions.Select(a => (a.Kind, a.Label, a.Primary)));
            Assert.Equal(CardKind.Film, actions[0].Card!.Kind);
            Assert.Equal("heat", actions[0].Card!.Id);
            Assert.Equal(TimeSpan.FromMinutes(40), actions[0].Card!.Resume);

            var fresh = new ShowDetails(Film(null, src with { Resume = TimeSpan.Zero }), Array.Empty<Season>());
            Assert.Equal((TitleActionKind.Play, "Play", true), Shape(fresh)[0]);
        }

        [Fact]
        public void Requested_series_shows_percent()
        {
            // The title's figure (as its Downloads tile), not the season's: season 1 is at 90%, all of it at 42%.
            var d = new ShowDetails(Series() with { Seerr = new SeerrRef(83867, "tv", 3) },
                new[] { Season(1, SeasonState.Requested, 0.9, Ep(1, 1, EpisodeState.Requested)) }, Download: 0.42);
            Assert.Equal(new[] { (TitleActionKind.Requested, "Requested · 42%", true) }, Shape(d));

            var waiting = d with { Download = null, Seasons = new[] { Season(1, SeasonState.Requested, null, Ep(1, 1, EpisodeState.Requested)) } };
            Assert.Equal(new[] { (TitleActionKind.Requested, "Requested", true) }, Shape(waiting));
        }

        [Fact]
        public void Missing_seasons_offer_Request_when_seerr_can()
        {
            var d = new ShowDetails(Series(new TitleSource("Jellyfin", "andor", PlayVia.Mpv)),
                new[] { Season(1, SeasonState.Available, null, Ep(1, 1)), Season(2, SeasonState.Missing, null, Ep(2, 1, EpisodeState.Missing)) });
            Assert.Equal(new[] { (TitleActionKind.Play, "Play S1 E1", true), (TitleActionKind.RequestSeasons, "Request…", false), (TitleActionKind.Watchlist, "Watchlist", false) },
                Shape(d, canRequest: true));
            Assert.DoesNotContain(Shape(d, canRequest: false), a => a.Item1 == TitleActionKind.RequestSeasons);

            // Nothing to play: Request… is the primary button.
            var none = new ShowDetails(Series(), new[] { Season(1, SeasonState.Missing, null, Ep(1, 1, EpisodeState.Missing)) });
            Assert.Equal(new[] { (TitleActionKind.RequestSeasons, "Request…", true) }, Shape(none, canRequest: true));

            // A film Seerr can get.
            var film = new ShowDetails(Film(new SeerrRef(949, "movie", 1)), Array.Empty<Season>());
            Assert.Equal(new[] { (TitleActionKind.RequestSeasons, "Request…", true) }, Shape(film, canRequest: true));
        }

        [Fact]
        public void Jellyfin_film_offers_Delete_when_deleter_can()
        {
            var d = new ShowDetails(Film(null, new TitleSource("Jellyfin", "heat", PlayVia.Mpv)), Array.Empty<Season>());
            var actions = ShowActions.For(d, false, false, false, Deleter(), null, Now);
            Assert.Equal(new[] { (TitleActionKind.Play, "Play", true), (TitleActionKind.Watchlist, "Watchlist", false), (TitleActionKind.Delete, "Delete…", false) },
                actions.Select(a => (a.Kind, a.Label, a.Primary)));
            Assert.Equal("heat", actions[2].Card!.Id);
            Assert.Same(d.Title, actions[2].Card!.Title);

            Assert.DoesNotContain(Shape(d), a => a.Item1 == TitleActionKind.Delete); // no deleter
            var iplayer = d with { Title = Film(null, new TitleSource("BBC iPlayer", "ip-heat", PlayVia.Browser)) };
            Assert.DoesNotContain(Shape(iplayer, deleter: Deleter()), a => a.Item1 == TitleActionKind.Delete);
        }

        [Fact]
        public void Download_in_progress_offers_Discard()
        {
            var d = new ShowDetails(Film(new SeerrRef(949, "movie", 3)), Array.Empty<Season>(), SeasonState.Requested, 0.1);
            var actions = ShowActions.For(d, false, true, false, Deleter(), null, Now);
            Assert.Equal(new[] { (TitleActionKind.Requested, "Requested · 10%", true), (TitleActionKind.Discard, "Discard download…", false) },
                actions.Select(a => (a.Kind, a.Label, a.Primary)));
            Assert.Equal("tmdb:movie:949", actions[1].Card!.Id);
            Assert.Equal("Seerr", actions[1].Card!.Source);

            Assert.DoesNotContain(Shape(d), a => a.Item1 == TitleActionKind.Discard); // no deleter
        }

        [Fact]
        public void Checking_hides_everything_else()
        {
            var d = new ShowDetails(Series(), new[] { Season(1, SeasonState.Missing, null, Ep(1, 1, EpisodeState.Missing)) }, CheckingLibrary: true);
            Assert.True(ShowActions.Checking(d));
            Assert.Equal(new[] { (TitleActionKind.Checking, ShowDetails.Checking, true) },
                ShowActions.For(d, true, true, true, Deleter(), (new Channel("c", "1", "BBC One", null, ""), new Programme("p", "c", "Andor", null, null, Now, Now.AddHours(1))), Now)
                    .Select(a => (a.Kind, a.Label, a.Primary)));
        }

        [Fact]
        public void Nothing_known_says_Not_available()
        {
            var d = new ShowDetails(Film(null), Array.Empty<Season>());
            Assert.Equal(new[] { (TitleActionKind.NotAvailable, "Not available", false) }, Shape(d, canRequest: false));
        }

        [Fact]
        public void Trailers_and_phone_links_are_not_tracked()
        {
            Assert.False(HistoryWriter.Tracks("trailer:abc"));
            Assert.False(HistoryWriter.Tracks("phone:http://example.com/x"));
            Assert.True(HistoryWriter.Tracks("alien"));
        }

        [Fact]
        public void A_trailer_card_plays_the_youtube_video_in_mpv()
        {
            var card = ShowActions.TrailerCard(Film(null), "abc123");
            Assert.Equal(CardKind.Film, card.Kind);
            Assert.Equal("trailer:abc123", card.Id);
            Assert.Equal("Heat \u00B7 Trailer", card.Label);
            Assert.Equal("YouTube", card.Source);
            Assert.Equal(PlayVia.Mpv, card.Via);
            Assert.Equal("https://www.youtube.com/watch?v=abc123", card.StreamUrl);
        }

        [Fact]
        public void A_films_trailer_follows_the_primary_button()
        {
            var film = new ShowDetails(Film(new SeerrRef(949, "movie", 5), new TitleSource("Jellyfin", "heat", PlayVia.Mpv)), Array.Empty<Season>());
            var actions = ShowActions.For(film, false, false, false, null, null, Now, trailerKey: "abc123");
            Assert.Equal(new[] { (TitleActionKind.Play, "Play", true), (TitleActionKind.Trailer, "Trailer", false), (TitleActionKind.Watchlist, "Watchlist", false) },
                actions.Select(a => (a.Kind, a.Label, a.Primary)));
            Assert.Equal("trailer:abc123", actions[1].Card!.Id);

            var nothing = new ShowDetails(Film(new SeerrRef(949, "movie", 1)), Array.Empty<Season>());
            Assert.Equal(new[] { TitleActionKind.NotAvailable, TitleActionKind.Trailer },
                ShowActions.For(nothing, false, false, null, null, null, Now, trailerKey: "abc123").Select(a => a.Kind));

            var series = new ShowDetails(Series(new TitleSource("Jellyfin", "andor", PlayVia.Mpv)), new[] { Season(1, SeasonState.Available, null, Ep(1, 1)) });
            Assert.DoesNotContain(TitleActionKind.Trailer, ShowActions.For(series, false, false, false, null, null, Now, trailerKey: "abc123").Select(a => a.Kind));
        }

        [Fact]
        public void On_TV_follows_the_primary_button()
        {
            var air = (new Channel("c", "1", "BBC One", null, ""), new Programme("p", "c", "Heat", null, null, Now.AddHours(1), Now.AddHours(3)));
            var d = new ShowDetails(Film(null), Array.Empty<Season>());
            var actions = ShowActions.For(d, false, false, false, null, air, Now);
            Assert.Equal(new[] { (TitleActionKind.OnTv, $"On TV {CatalogueSearch.When(air.Item2, Now)} · BBC One", false) },
                actions.Select(a => (a.Kind, a.Label, a.Primary)));
            Assert.Equal(air, actions[0].Air);
        }
    }
}
