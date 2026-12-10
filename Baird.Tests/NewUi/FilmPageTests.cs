using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Baird.Models;
using Baird.NewUi.Adapters;
using Baird.NewUi.Core;
using Baird.NewUi.Model;
using Baird.NewUi.Screens;
using Baird.Services;
using Xunit;

namespace Baird.Tests.NewUi
{
    public class FilmPageTests
    {
        private static HomeCard SeerrFilm(int id, string name, string? synopsis = null, string year = "1995") =>
            new(CardKind.Film, $"tmdb:movie:{id}", name, year, null, null, "get", "Seerr", PlayVia.None, Synopsis: synopsis);

        [Fact]
        public void Seerr_status_carries_the_overview_of_the_title()
        {
            var s = JellyseerrService.ParseMediaStatus("{\"overview\":\"A heist.\",\"mediaInfo\":{\"status\":1}}");
            Assert.Equal("A heist.", s.Overview);
            Assert.Null(JellyseerrService.ParseMediaStatus("{\"mediaInfo\":{\"status\":1}}").Overview);
        }

        [Fact]
        public async Task A_film_card_with_no_synopsis_gets_seerrs_overview()
        {
            var w = CatalogueTests.Build();
            w.Seerr.Status[7777] = new JellyseerrMediaStatus(1, Array.Empty<JellyseerrSeason>(), Array.Empty<JellyseerrDownload>(), "A crew plans one last job.");
            var d = await w.Shows.DetailsAsync(ShowData.FromCard(SeerrFilm(7777, "Heat")));
            Assert.Equal("A crew plans one last job.", d.Title.Synopsis);
        }

        [Fact]
        public async Task A_synopsis_the_card_already_has_is_kept()
        {
            var w = CatalogueTests.Build();
            w.Seerr.Status[7777] = new JellyseerrMediaStatus(1, Array.Empty<JellyseerrSeason>(), Array.Empty<JellyseerrDownload>(), "From Seerr.");
            var d = await w.Shows.DetailsAsync(ShowData.FromCard(SeerrFilm(7777, "Heat", "From the card.")));
            Assert.Equal("From the card.", d.Title.Synopsis);
        }

        private static async Task<(ShowPage Page, HomeScreenTests.Rig Rig, CatalogueTests.World World)> Open(HomeCard card, bool withDeleter = true, Action<CatalogueTests.World>? setup = null, bool awaitLoaded = true, string? prefer = null)
        {
            var rig = HomeScreenTests.Context();
            var w = CatalogueTests.Build();
            rig.Ctx.Search = w.Search; rig.Ctx.Shows = w.Shows;
            rig.Ctx.About = new AboutData(w.Seerr);
            setup?.Invoke(w);
            if (withDeleter) rig.Ctx.Deleter = new Deletion(w.Data, w.Seerr, w.Search);
            var page = new ShowPage(rig.Ctx, ShowData.FromCard(card) with { PreferService = prefer });
            if (awaitLoaded) await page.Loaded;
            return (page, rig, w);
        }

        [AvaloniaFact]
        public async Task A_film_in_jellyfin_offers_play_and_delete()
        {
            var (page, _, _) = await Open(SeerrFilm(348, "Alien", year: "1979"));
            Assert.Equal(new[] { "Play", "Watchlist", "Delete…" }, page.ButtonLabels);
        }

        [AvaloniaFact]
        public async Task Delete_asks_first_and_then_deletes_the_film_from_jellyfin()
        {
            var (page, rig, w) = await Open(SeerrFilm(348, "Alien", year: "1979"));
            var at = page.ButtonLabels.ToList().IndexOf("Delete…");
            for (var i = 0; i < at; i++) page.OnAction(UiAction.Right, false);
            page.OnAction(UiAction.Ok, false);
            var ask = Assert.IsType<ChoiceList>(rig.Ctx.Nav.State.Overlay!.Params);
            Assert.Equal("Delete Alien for good?", ask.Title);
            Assert.Equal("Keep it", ask.Choices[0].Label);
            Assert.Empty(w.Jellyfin.Deleted);
            ask.Choices[1].Run();
            await Task.Delay(100);
            Assert.Equal(new[] { "alien" }, w.Jellyfin.Deleted);
        }

        [AvaloniaFact]
        public async Task A_film_that_is_not_in_jellyfin_offers_no_delete()
        {
            var (page, _, _) = await Open(SeerrFilm(999, "The Simpsons Movie", year: "2007"));
            Assert.DoesNotContain("Delete…", page.ButtonLabels);
        }

        [AvaloniaFact]
        public async Task Without_a_deleter_there_is_no_delete_button()
        {
            var (page, _, _) = await Open(SeerrFilm(348, "Alien", year: "1979"), withDeleter: false);
            Assert.DoesNotContain("Delete…", page.ButtonLabels);
        }

        // ---- a request shows up in Downloads at once ----
        [AvaloniaFact]
        public async Task A_request_tells_home_and_search_the_library_changed_so_downloads_refresh()
        {
            var rig = HomeScreenTests.Context();
            var w = CatalogueTests.Build();
            rig.Ctx.Search = w.Search; rig.Ctx.Shows = w.Shows;
            w.Seerr.Results.Add(new JellyseerrSearchResult { Id = 1234, MediaType = "movie", Title = "Heat", ReleaseDate = "1995-12-15", MediaInfoStatus = 1 });
            w.Seerr.Status[1234] = new JellyseerrMediaStatus(1, Array.Empty<JellyseerrSeason>(), Array.Empty<JellyseerrDownload>()); // Seerr answers for a title it knows
            var changed = 0;
            rig.Ctx.LibraryChanged += () => changed++;
            var before = (await w.Search.DownloadsAsync("")).Count; // reads and keeps Downloads
            var page = new ShowPage(rig.Ctx, ShowData.FromCard(SeerrFilm(1234, "Heat")));
            await page.Loaded;
            Assert.Contains("Request…", page.ButtonLabels);
            page.OnAction(UiAction.Ok, false);
            var ask = Assert.IsType<ChoiceList>(rig.Ctx.Nav.State.Overlay!.Params);
            w.Seerr.Asked.Add(new JellyseerrRequest { Id = 9, Status = 1, TmdbId = 1234, MediaType = "movie", Title = "Heat", CreatedAt = DateTime.UtcNow.ToString("o"), UpdatedAt = DateTime.UtcNow.ToString("o"), MediaInfoStatus = 2 });
            ask.Choices[0].Run();
            await Task.Delay(150);
            Assert.True(changed >= 1, "nobody was told the library changed");
            Assert.Equal(before + 1, (await w.Search.DownloadsAsync("")).Count); // not the copy kept from before the request
        }

        // ---- discarding a download in progress, from its page ----
        [AvaloniaFact]
        public async Task A_film_being_downloaded_offers_discard_and_asks_first()
        {
            var (page, rig, w) = await Open(SeerrFilm(999, "The Simpsons Movie", year: "2007"),
                setup: w => w.Seerr.Status[999] = new JellyseerrMediaStatus(3, Array.Empty<JellyseerrSeason>(), new[] { new JellyseerrDownload(null, null, 100, 25) }));
            Assert.Contains("Discard download…", page.ButtonLabels);
            var at = page.ButtonLabels.ToList().IndexOf("Discard download…");
            for (var i = 0; i < at; i++) page.OnAction(UiAction.Right, false);
            page.OnAction(UiAction.Ok, false);
            var ask = Assert.IsType<ChoiceList>(rig.Ctx.Nav.State.Overlay!.Params);
            Assert.Equal("Discard The Simpsons Movie?", ask.Title);
            ask.Choices[1].Run();
            await Task.Delay(100);
            Assert.Equal(new[] { (999, "movie") }, w.Seerr.Discarded);
        }

        [AvaloniaFact]
        public async Task Nothing_to_discard_when_it_is_here_or_was_never_requested()
        {
            var (here, _, _) = await Open(SeerrFilm(348, "Alien", year: "1979"));
            Assert.DoesNotContain("Discard download…", here.ButtonLabels);
            var (never, _, _) = await Open(SeerrFilm(1234, "Heat"));
            Assert.DoesNotContain("Discard download…", never.ButtonLabels);
        }

        [AvaloniaFact]
        public async Task A_series_being_downloaded_can_be_discarded_but_one_that_is_partly_here_cannot()
        {
            var coming = new HomeCard(CardKind.Series, "tmdb:tv:7001", "Silo", "2023", null, null, "get", "Seerr", PlayVia.None);
            var (page, _, _) = await Open(coming, setup: w => w.Seerr.Status[7001] = new JellyseerrMediaStatus(3,
                new[] { new JellyseerrSeason(1, 10, 3), new JellyseerrSeason(2, 10, 1) }, new[] { new JellyseerrDownload(1, 1, 100, 60) }));
            Assert.Contains("Discard download…", page.ButtonLabels);

            // The Simpsons: seasons 1-2 are in Jellyfin: whatever is still coming is not separable from what is here.
            var here = new HomeCard(CardKind.Series, "tmdb:tv:456", "The Simpsons", "1989", null, null, null, "Seerr", PlayVia.None);
            var (partly, _, _) = await Open(here);
            Assert.DoesNotContain("Discard download…", partly.ButtonLabels);
        }

        // ---- facts, full synopsis and a Trailer button ----
        private static JellyseerrAbout AlienAbout(int votes = 14000, string? trailer = null) => new(
            new[] { "Science Fiction", "Horror" }, 117, 8.2, votes, "15", new[] { "Ridley Scott" },
            new[] { "Sigourney Weaver", "Tom Skerritt", "Veronica Cartwright" }, trailer);

        private static HomeCard Simpsons(string? synopsis = null) =>
            new(CardKind.Series, "tmdb:tv:456", "The Simpsons", "1989", null, null, null, "Seerr", PlayVia.None, Synopsis: synopsis);

        private static string[] Texts(ShowPage page) =>
            page.View.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").ToArray();

        private static string Meta(ShowPage page) => Texts(page).First(t => t.StartsWith("1979", StringComparison.Ordinal));

        [AvaloniaFact]
        public async Task A_films_synopsis_is_shown_in_full()
        {
            var (film, _, _) = await Open(SeerrFilm(348, "Alien", "In space, no one can hear you scream.", "1979"));
            Assert.Equal(6, film.View.GetLogicalDescendants().OfType<TextBlock>().Single(t => t.Text == "In space, no one can hear you scream.").MaxLines);
            var (series, _, _) = await Open(Simpsons("A family in Springfield."));
            Assert.Equal(2, series.View.GetLogicalDescendants().OfType<TextBlock>().Single(t => t.Text == "A family in Springfield.").MaxLines);
        }

        [AvaloniaFact]
        public async Task A_films_facts_appear_when_seerr_answers()
        {
            var (page, _, _) = await Open(SeerrFilm(348, "Alien", year: "1979"), setup: w => w.Seerr.About[348] = AlienAbout());
            await page.AboutLoaded;
            Assert.Equal(new[] { "Science Fiction · Horror", "Directed by Ridley Scott", "Sigourney Weaver, Tom Skerritt, Veronica Cartwright" }, page.FactLines);
            foreach (var line in page.FactLines) Assert.Contains(line, Texts(page));
            Assert.Contains("15", Meta(page));
            Assert.Contains("★ 8.2", Meta(page));
        }

        [AvaloniaFact]
        public async Task A_films_running_time_comes_from_seerr_when_its_source_has_none()
        {
            var (page, _, _) = await Open(SeerrFilm(999, "The Simpsons Movie", year: "2007"), setup: w => w.Seerr.About[999] = AlienAbout() with { RuntimeMinutes = 87 });
            await page.AboutLoaded;
            Assert.Contains("Film · 1 h 27 min", Texts(page).First(t => t.StartsWith("2007", StringComparison.Ordinal)));
        }

        [AvaloniaFact]
        public async Task No_score_is_shown_under_fifty_votes()
        {
            var (page, _, _) = await Open(SeerrFilm(348, "Alien", year: "1979"), setup: w => w.Seerr.About[348] = AlienAbout(votes: 49));
            await page.AboutLoaded;
            Assert.NotEmpty(page.FactLines);
            Assert.DoesNotContain("★", Meta(page));
            Assert.Contains("15", Meta(page));
        }

        [AvaloniaFact]
        public async Task A_film_with_a_trailer_has_a_trailer_button_after_play()
        {
            var (page, rig, _) = await Open(SeerrFilm(348, "Alien", year: "1979"), setup: w => w.Seerr.About[348] = AlienAbout(trailer: "LjLamj-b0I8"));
            await page.AboutLoaded;
            Assert.Equal(new[] { "Play", "Trailer" }, page.ButtonLabels.Take(2));
            page.OnAction(UiAction.Right, false);
            page.OnAction(UiAction.Ok, false);
            Assert.StartsWith("trailer:", rig.Ctx.Playback.Current!.ItemId);
        }

        [AvaloniaFact]
        public async Task Inside_a_provider_a_requested_film_it_lacks_says_requested_before_its_trailer()
        {
            var rig = HomeScreenTests.Context();
            var w = CatalogueTests.Build();
            rig.Ctx.Search = w.Search; rig.Ctx.Shows = w.Shows;
            rig.Ctx.About = new AboutData(w.Seerr);
            w.Seerr.About[999] = AlienAbout(trailer: "LjLamj-b0I8");
            w.Seerr.Status[999] = new JellyseerrMediaStatus(3, Array.Empty<JellyseerrSeason>(), Array.Empty<JellyseerrDownload>());
            // The Simpsons Movie: nothing plays it, and it's already asked for, so its page says so (and the trailer follows).
            var asked = new ShowPage(rig.Ctx, ShowData.FromCard(SeerrFilm(999, "The Simpsons Movie", year: "2007")) with { PreferService = "Netflix" });
            await asked.Loaded;
            await asked.AboutLoaded;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.StartsWith("Requested", asked.ButtonLabels[0]);
            Assert.Equal("Trailer", asked.ButtonLabels[^1]);
            Assert.DoesNotContain("Request…", asked.ButtonLabels);
        }

        [AvaloniaFact]
        public async Task No_trailer_no_button()
        {
            var (page, _, _) = await Open(SeerrFilm(348, "Alien", year: "1979"), setup: w => w.Seerr.About[348] = AlienAbout(trailer: null));
            await page.AboutLoaded;
            Assert.Equal(new[] { "Play", "Watchlist", "Delete…" }, page.ButtonLabels);
        }

        [AvaloniaFact]
        public async Task The_lit_button_stays_lit_when_the_trailer_arrives()
        {
            var gate = new TaskCompletionSource();
            var (page, _, _) = await Open(SeerrFilm(348, "Alien", year: "1979"), setup: w =>
            {
                w.Seerr.About[348] = AlienAbout(trailer: "LjLamj-b0I8");
                w.Seerr.AboutGate = gate;
            });
            Avalonia.Threading.Dispatcher.UIThread.RunJobs(); // the load's own late "–" update lands first: it isn't what this tests
            page.OnAction(UiAction.Right, false);
            Assert.Equal("Watchlist", ((PillButton)page.LitElement!).Label);
            gate.SetResult();
            await page.AboutLoaded;
            Assert.Contains("Trailer", page.ButtonLabels);
            Assert.Equal("Watchlist", ((PillButton)page.LitElement!).Label);
        }

        [AvaloniaFact]
        public async Task A_downloading_films_refresh_never_takes_its_buttons_back_to_checking()
        {
            var rig = HomeScreenTests.Context();
            var w = CatalogueTests.Build();
            rig.Ctx.Search = w.Search; rig.Ctx.Shows = w.Shows; rig.Ctx.Timers = rig.Timers;
            rig.Ctx.About = new AboutData(w.Seerr);
            rig.Ctx.Deleter = new Deletion(w.Data, w.Seerr, w.Search);
            w.Seerr.About[999] = AlienAbout(trailer: "LjLamj-b0I8");
            w.Seerr.Status[999] = new JellyseerrMediaStatus(3, Array.Empty<JellyseerrSeason>(), new[] { new JellyseerrDownload(null, null, 100, 25) });
            var page = new ShowPage(rig.Ctx, ShowData.FromCard(SeerrFilm(999, "The Simpsons Movie", year: "2007")));
            await page.Loaded;
            await page.AboutLoaded;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.DoesNotContain(ShowDetails.Checking, page.ButtonLabels);
            page.OnAction(UiAction.Right, false);
            Assert.Equal("Trailer", ((PillButton)page.LitElement!).Label);

            // The 30 s refresh of a download searches the providers again and reports "still checking" before they answer: what's
            // on screen has settled, so that report is never shown (it took the buttons back to "–" and the highlight with them).
            var seen = new System.Collections.Generic.List<string>();
            rig.Timers.Advance(TimeSpan.FromSeconds(30));
            for (var k = 0; k < 20; k++)
            {
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                seen.AddRange(page.ButtonLabels);
                await Task.Delay(15);
            }
            await page.Loaded;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.DoesNotContain(ShowDetails.Checking, seen);
            Assert.Equal("Trailer", ((PillButton)page.LitElement!).Label);
            page.Destroy();
        }

        [AvaloniaFact]
        public async Task A_downloading_film_keeps_refreshing_after_a_refresh_that_got_no_answer()
        {
            var rig = HomeScreenTests.Context();
            var w = CatalogueTests.Build();
            var shows = new ShowData(w.Data, w.Seerr, w.Search, pieceTimeout: TimeSpan.FromSeconds(10), budget: TimeSpan.FromSeconds(1));
            rig.Ctx.Search = w.Search; rig.Ctx.Shows = shows; rig.Ctx.Timers = rig.Timers;
            w.Seerr.Status[999] = new JellyseerrMediaStatus(3, Array.Empty<JellyseerrSeason>(), new[] { new JellyseerrDownload(null, null, 100, 25) });
            var page = new ShowPage(rig.Ctx, ShowData.FromCard(SeerrFilm(999, "The Simpsons Movie", year: "2007")));
            await page.Loaded;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Contains(page.ButtonLabels, l => l.StartsWith("Requested", StringComparison.Ordinal));

            // Seerr is slow: the 30 s refresh learns nothing in time.
            var gate = new TaskCompletionSource();
            w.Seerr.StatusGate = gate;
            rig.Timers.Advance(TimeSpan.FromSeconds(30));
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            await page.Loaded;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();

            // It answers in the end, and the download has moved on: the next refresh still comes and shows it.
            w.Seerr.StatusGate = null;
            w.Seerr.Status[999] = new JellyseerrMediaStatus(3, Array.Empty<JellyseerrSeason>(), new[] { new JellyseerrDownload(null, null, 100, 10) });
            gate.SetResult();
            await Task.Delay(50);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            rig.Timers.Advance(TimeSpan.FromSeconds(30));
            for (var k = 0; k < 20 && !page.ButtonLabels.Contains("Requested · 90%"); k++)
            {
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                await page.Loaded;
                await Task.Delay(15);
            }
            Assert.Contains("Requested · 90%", page.ButtonLabels);
            page.Destroy();
        }

        [AvaloniaFact]
        public async Task Loaded_does_not_wait_for_the_details()
        {
            var (page, _, w) = await Open(SeerrFilm(348, "Alien", year: "1979"), setup: w => w.Seerr.HangAbout = true);
            Assert.Contains("Play", page.ButtonLabels);
            Assert.False(page.AboutLoaded.IsCompleted);
            Assert.Equal(1, w.Seerr.AboutCalls);
            page.Destroy();
        }

        [AvaloniaFact]
        public async Task Closing_the_page_before_seerr_answers_is_harmless()
        {
            var gate = new TaskCompletionSource();
            var (page, _, _) = await Open(SeerrFilm(348, "Alien", year: "1979"), setup: w =>
            {
                w.Seerr.About[348] = AlienAbout(trailer: "LjLamj-b0I8");
                w.Seerr.AboutGate = gate;
            });
            page.Destroy();
            gate.SetResult();
            await page.AboutLoaded;
            Assert.Empty(page.FactLines);
            Assert.DoesNotContain("Trailer", page.ButtonLabels);
        }

        [AvaloniaFact]
        public async Task A_film_unknown_to_seerr_asks_nothing()
        {
            var rig = HomeScreenTests.Context();
            var w = CatalogueTests.Build();
            rig.Ctx.Search = w.Search; rig.Ctx.Shows = w.Shows;
            rig.Ctx.About = new AboutData(w.Seerr);
            // (Alien itself would now be found in Seerr as the page loads: a film Seerr has never heard of.)
            var title = new CatalogueTitle("film:x", TitleKind.Film, "Nobody Knows This", 2001, null, "A crew.", new[] { new TitleSource("Jellyfin", "x", PlayVia.Mpv, "http://stream/x") });
            var page = new ShowPage(rig.Ctx, title);
            await page.Loaded;
            await page.AboutLoaded.WaitAsync(TimeSpan.FromSeconds(5)); // the page's answer has no Seerr ref: settled, nothing asked
            await page.MoreLoaded.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(0, w.Seerr.AboutCalls);
            Assert.Equal(0, w.Seerr.RecommendationsCalls);
            Assert.Empty(page.FactLines);
            Assert.Empty(page.MoreLikeThis);
            Assert.DoesNotContain("Trailer", page.ButtonLabels);
        }

        [AvaloniaFact]
        public async Task A_library_film_gets_its_facts_and_more_like_this_once_seerr_is_found()
        {
            // A Jellyfin card (Continue watching, the library) carries no Seerr ref: the page finds Seerr's Alien (348) as it loads.
            var jellyfin = new HomeCard(CardKind.Film, "alien", "Alien", "1979", null, null, null, "Jellyfin: nas", PlayVia.Mpv, "http://stream/alien");
            Assert.Null(ShowData.FromCard(jellyfin).Seerr);
            var (page, _, w) = await Open(jellyfin, setup: w =>
            {
                w.Seerr.About[348] = AlienAbout(trailer: "LjLamj-b0I8");
                w.Seerr.Recommendations[348] = AlienLike;
            });
            await page.AboutLoaded;
            await page.MoreLoaded;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, w.Seerr.AboutCalls);
            Assert.Equal(1, w.Seerr.RecommendationsCalls);
            Assert.Contains("Directed by Ridley Scott", page.FactLines);
            Assert.Contains("Trailer", page.ButtonLabels);
            Assert.Equal(new[] { "Aliens", "Alien 3", "Alien: Covenant" }, page.MoreLikeThis);
        }

        [AvaloniaFact]
        public async Task Series_pages_get_no_facts_or_trailer()
        {
            var (page, _, w) = await Open(Simpsons(), setup: w => w.Seerr.About[456] = AlienAbout(trailer: "LjLamj-b0I8"));
            await page.AboutLoaded;
            Assert.Equal(0, w.Seerr.AboutCalls); // nothing of them is shown on a series: not asked
            Assert.Empty(page.FactLines);
            Assert.DoesNotContain("Trailer", page.ButtonLabels);
            Assert.DoesNotContain(Texts(page), t => t.Contains("★"));
        }

        [AvaloniaFact]
        public async Task Facts_wait_for_the_page_itself()
        {
            var gate = new TaskCompletionSource();
            var (page, _, _) = await Open(SeerrFilm(348, "Alien", year: "1979"), setup: w =>
            {
                w.Seerr.About[348] = AlienAbout();
                w.Seerr.StatusGate = gate;
            }, awaitLoaded: false);
            await page.AboutLoaded;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Null(page.Details); // still under the spinner
            Assert.Empty(page.FactLines);
            Assert.DoesNotContain("Directed by Ridley Scott", Texts(page));
            gate.SetResult();
            await page.Loaded;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Contains("Directed by Ridley Scott", Texts(page));
        }

        // ---- More like this ----
        private static JellyseerrSearchResult Rec(int id, string title, string type = "movie", int status = 1) =>
            new() { Id = id, MediaType = type, Title = title, ReleaseDate = "1986-07-18", MediaInfoStatus = status };

        /// <summary>The row's header, as the viewer reads it, is on screen (it and everything around it visible).</summary>
        private static bool HeaderShown(ShowPage page) => page.View.GetLogicalDescendants().OfType<TextBlock>().Single(t => t.Text == "More like this")
            .GetSelfAndLogicalAncestors().OfType<Control>().All(c => c.IsVisible);

        private static readonly JellyseerrSearchResult[] AlienLike = { Rec(679, "Aliens"), Rec(8077, "Alien 3"), Rec(126889, "Alien: Covenant") };

        private static Task<(ShowPage Page, HomeScreenTests.Rig Rig, CatalogueTests.World World)> OpenAlien(Action<CatalogueTests.World>? setup = null) =>
            Open(SeerrFilm(348, "Alien", year: "1979"), setup: w => { w.Seerr.Recommendations[348] = AlienLike; setup?.Invoke(w); });

        [AvaloniaFact]
        public async Task A_film_page_has_a_more_like_this_row_below_the_buttons()
        {
            var (page, _, _) = await OpenAlien();
            await page.MoreLoaded;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal(new[] { "Aliens", "Alien 3", "Alien: Covenant" }, page.MoreLikeThis);
            Assert.True(HeaderShown(page));
            Assert.IsType<PillButton>(page.LitElement);
            page.OnAction(UiAction.Down, false);
            var card = Assert.IsType<Baird.NewUi.Controls.Card>(page.LitElement);
            Assert.Equal("Aliens", card.Data.Label);
            page.OnAction(UiAction.Left, false);
            Assert.Same(card, page.LitElement);
            page.OnAction(UiAction.Right, false);
            Assert.Equal("Alien 3", ((Baird.NewUi.Controls.Card)page.LitElement!).Data.Label);
            page.OnAction(UiAction.Up, false);
            Assert.IsType<PillButton>(page.LitElement);
        }

        private static readonly JellyseerrSearchResult[] SeveranceLike =
            Enumerable.Range(1, 8).Select(i => Rec(1000 + i, $"Like Severance {i}", "tv")).ToArray();

        private static JellyseerrMediaStatus SeveranceSeasons(params int[] episodeCounts) => new(1,
            episodeCounts.Select((n, i) => new JellyseerrSeason(i + 1, n, 1)).ToArray(), Array.Empty<JellyseerrDownload>());

        [AvaloniaFact]
        public async Task More_like_this_remembers_its_card_not_its_row_number_when_seasons_arrive()
        {
            // Severance's seasons aren't known yet when More like this arrives: the row sits just under the buttons.
            var (page, rig, w) = await Open(new HomeCard(CardKind.Series, "tmdb:tv:95396", "Severance", "2022", null, null, "get", "Seerr", PlayVia.None), setup: w =>
            {
                w.Seerr.Status[95396] = SeveranceSeasons();
                w.Seerr.Recommendations[95396] = SeveranceLike;
            });
            await page.MoreLoaded;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            page.OnAction(UiAction.Down, false);
            for (var i = 0; i < 4; i++) page.OnAction(UiAction.Right, false);
            Assert.Equal("Like Severance 5", ((Baird.NewUi.Controls.Card)page.LitElement!).Data.Label);
            page.OnAction(UiAction.Up, false);
            Assert.IsType<PillButton>(page.LitElement);

            // Its six seasons arrive: the tabs and episodes come between the buttons and More like this.
            w.Seerr.Status[95396] = SeveranceSeasons(9, 10, 8, 8, 8, 8);
            rig.Ctx.RaiseLibraryChanged();
            await page.Loaded;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal(6, page.Details!.Seasons.Count);
            page.OnAction(UiAction.Down, false);
            var tab = Assert.IsType<SeasonTab>(page.LitElement);
            Assert.Equal(1, tab.Number); // the opening season, not the sixth tab (More's card 5 was remembered as "row 1")
            // ...and More like this is still on the card it was left on.
            page.OnAction(UiAction.Down, false);
            page.OnAction(UiAction.Down, false);
            Assert.Equal("Like Severance 5", ((Baird.NewUi.Controls.Card)page.LitElement!).Data.Label);
        }

        [AvaloniaFact]
        public async Task Down_from_a_season_with_no_episodes_listed_reaches_more_like_this_and_up_returns_to_the_tabs()
        {
            var (page, _, _) = await Open(new HomeCard(CardKind.Series, "tmdb:tv:95396", "Severance", "2022", null, null, "get", "Seerr", PlayVia.None), setup: w =>
            {
                w.Seerr.Status[95396] = SeveranceSeasons(0, 10);
                w.Seerr.Seasons.Remove((95396, 1)); // nothing lists season 1's episodes
                w.Seerr.Recommendations[95396] = SeveranceLike;
            });
            await page.MoreLoaded;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Empty(page.Details!.Seasons[0].Episodes);
            page.OnAction(UiAction.Down, false);
            Assert.Equal(1, Assert.IsType<SeasonTab>(page.LitElement).Number);
            page.OnAction(UiAction.Down, false);
            Assert.Equal("Like Severance 1", Assert.IsType<Baird.NewUi.Controls.Card>(page.LitElement).Data.Label);
            page.OnAction(UiAction.Up, false);
            Assert.Equal(1, Assert.IsType<SeasonTab>(page.LitElement).Number);
        }

        [AvaloniaFact]
        public async Task Ok_on_a_recommendation_opens_its_page()
        {
            var (page, rig, _) = await OpenAlien();
            await page.MoreLoaded;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            page.OnAction(UiAction.Down, false);
            page.OnAction(UiAction.Right, false);
            page.OnAction(UiAction.Ok, false);
            var opened = rig.Ctx.Nav.State.Pages.Last();
            Assert.Equal("show", opened.Name);
            Assert.Equal("Alien 3", ((CatalogueTitle)opened.Params!).Name);
        }

        // ---- More like this inside a provider ----
        private static Task<(ShowPage Page, HomeScreenTests.Rig Rig, CatalogueTests.World World)> OpenAlienInside(string service) =>
            Open(SeerrFilm(348, "Alien", year: "1979"), setup: w => w.Seerr.Recommendations[348] = AlienLike, prefer: service);

        [AvaloniaFact]
        public async Task Inside_a_provider_recommendations_offer_nothing_to_request()
        {
            // Seerr's "not in your library" isn't "not on Disney+": inside a provider its suggestions never say Request.
            var (page, _, _) = await OpenAlienInside("Disney+");
            await page.MoreLoaded;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal(3, page.MoreLikeThis.Count);
            Assert.DoesNotContain(Texts(page), t => t.Contains("Request"));
        }

        [AvaloniaFact]
        public async Task Inside_a_provider_ok_on_a_recommendation_opens_it_inside_the_provider()
        {
            var (page, rig, _) = await OpenAlienInside("Disney+");
            await page.MoreLoaded;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            page.OnAction(UiAction.Down, false);
            page.OnAction(UiAction.Right, false);
            page.OnAction(UiAction.Ok, false);
            var opened = (CatalogueTitle)rig.Ctx.Nav.State.Pages.Last().Params!;
            Assert.Equal("Alien 3", opened.Name);
            Assert.Equal("Disney+", opened.PreferService);
        }

        [AvaloniaFact]
        public async Task Inside_a_provider_hold_ok_on_a_recommendation_offers_no_request()
        {
            var (page, rig, _) = await OpenAlienInside("Disney+");
            await page.MoreLoaded;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            page.OnAction(UiAction.Down, false);
            page.OnAction(UiAction.HoldOk, false);
            var card = Assert.IsType<HomeCard>(rig.Ctx.Nav.State.Overlay!.Params);
            Assert.NotEqual("get", card.Badge);
        }

        [AvaloniaFact]
        public async Task Inside_a_provider_its_icon_sits_below_the_clock_and_debug_line()
        {
            // The shell draws the clock at the top right (46 px down) and the debug line under it (86 px down).
            var (page, _, _) = await OpenAlienInside("Disney+");
            var icon = page.View.GetLogicalDescendants().OfType<Control>().Single(c => c.Name == "provider-icon:disney");
            Assert.True(icon.Margin.Top >= 130, $"icon top {icon.Margin.Top} overlaps the clock/debug line");
        }

        // ---- Hold OK on Play ----
        private static Task<(ShowPage Page, HomeScreenTests.Rig Rig, CatalogueTests.World World)> OpenAlienOnTwo(bool partWatched = false) =>
            Open(SeerrFilm(348, "Alien", year: "1979"), setup: w =>
            {
                w.IPlayer.Items.Add(CatalogueTests.Item("ip-alien", "Alien", source: "BBC iPlayer", details: "1979", stream: "http://ip/alien"));
                if (partWatched) w.History.Add(new HistoryItem { Id = "alien", LastPosition = TimeSpan.FromMinutes(42), Duration = TimeSpan.FromMinutes(117), LastWatched = DateTime.Now });
            });

        [AvaloniaFact]
        public async Task Hold_ok_on_play_opens_play_from()
        {
            var (page, rig, w) = await OpenAlienOnTwo();
            page.OnAction(UiAction.HoldOk, false);
            var overlay = rig.Ctx.Nav.State.Overlay!;
            Assert.Equal("choices", overlay.Name);
            var list = Assert.IsType<ChoiceList>(overlay.Params);
            Assert.Equal("Play Alien from\u2026", list.Title);
            Assert.Equal(new[] { "Your library", "BBC iPlayer", "More\u2026" }, list.Choices.Select(c => c.Label));
            list.Choices[1].Run();
            Assert.Contains(rig.Engine.Plays, p => p.Url == "http://ip/alien");
        }

        [AvaloniaFact]
        public async Task Play_from_offers_the_start_when_part_watched_and_more_opens_the_actions()
        {
            var (page, rig, _) = await OpenAlienOnTwo(partWatched: true);
            page.OnAction(UiAction.HoldOk, false);
            var list = Assert.IsType<ChoiceList>(rig.Ctx.Nav.State.Overlay!.Params);
            Assert.Equal(new[] { "Your library", "BBC iPlayer", "Play from the start", "More\u2026" }, list.Choices.Select(c => c.Label));
            Assert.Equal("Resume from 42 min", list.Choices[0].Hint);
            list.Choices[^1].Run();
            var overlay = rig.Ctx.Nav.State.Overlay!;
            Assert.Equal("itemactions", overlay.Name);
            Assert.Equal("Alien", ((HomeCard)overlay.Params!).Label);
        }

        [AvaloniaFact]
        public async Task Hold_ok_on_another_button_still_opens_the_titles_actions()
        {
            var (page, rig, _) = await Open(SeerrFilm(348, "Alien", year: "1979"));
            page.OnAction(UiAction.Right, false);
            page.OnAction(UiAction.HoldOk, false);
            Assert.Equal("itemactions", rig.Ctx.Nav.State.Overlay!.Name);
        }

        [AvaloniaFact]
        public async Task Ok_on_play_still_plays_the_best_source()
        {
            var (page, rig, _) = await OpenAlienOnTwo();
            page.OnAction(UiAction.Ok, false);
            Assert.Null(rig.Ctx.Nav.State.Overlay);
            Assert.Contains(rig.Engine.Plays, p => p.Url == "http://stream/alien");
        }

        [AvaloniaFact]
        public async Task Hold_ok_on_a_recommendation_opens_its_actions()
        {
            var (page, rig, _) = await OpenAlien();
            await page.MoreLoaded;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            page.OnAction(UiAction.Down, false);
            page.OnAction(UiAction.HoldOk, false);
            var overlay = rig.Ctx.Nav.State.Overlay!;
            Assert.Equal("itemactions", overlay.Name);
            Assert.Equal("tmdb:movie:679", ((HomeCard)overlay.Params!).Id);
        }

        [AvaloniaFact]
        public async Task An_unrequested_recommendation_offers_a_request_not_a_discard()
        {
            var (page, rig, w) = await OpenAlien();
            await page.MoreLoaded;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            page.OnAction(UiAction.Down, false);
            page.OnAction(UiAction.HoldOk, false);
            var card = (HomeCard)rig.Ctx.Nav.State.Overlay!.Params!;
            var labels = CardActions.For(card, null, rig.Ctx.Deleter, false, canOpenPages: true).Select(a => a.Label).ToList();
            Assert.DoesNotContain("Discard this download…", labels);
            Assert.Contains("Open the page to request it", labels);
            Assert.Equal("get", card.Badge);
        }

        [AvaloniaFact]
        public async Task An_available_recommendation_has_no_get_badge()
        {
            var (page, _, _) = await Open(SeerrFilm(348, "Alien", year: "1979"), setup: w =>
                w.Seerr.Recommendations[348] = new[] { Rec(679, "Aliens", status: 5), Rec(8077, "Alien 3") });
            await page.MoreLoaded;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            var cards = page.View.GetLogicalDescendants().OfType<Baird.NewUi.Controls.Card>().Select(c => c.Data).ToList();
            Assert.Null(cards.Single(c => c.Label == "Aliens").Badge);
            Assert.Equal("get", cards.Single(c => c.Label == "Alien 3").Badge);
        }

        [AvaloniaFact]
        public async Task No_recommendations_no_row()
        {
            var (page, _, w) = await Open(SeerrFilm(348, "Alien", year: "1979"));
            await page.MoreLoaded;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, w.Seerr.RecommendationsCalls);
            Assert.Empty(page.MoreLikeThis);
            Assert.False(HeaderShown(page));
            var lit = page.LitElement;
            page.OnAction(UiAction.Down, false);
            Assert.Same(lit, page.LitElement);
        }

        [AvaloniaFact]
        public async Task Loaded_does_not_wait_for_more_like_this()
        {
            var (page, _, _) = await OpenAlien(w => w.Seerr.RecommendationsGate = new TaskCompletionSource());
            Assert.Contains("Play", page.ButtonLabels);
            Assert.False(page.MoreLoaded.IsCompleted);
            page.Destroy();
            await page.MoreLoaded; // closing ends the wait, harmlessly
            Assert.Empty(page.MoreLikeThis);
        }

        [AvaloniaFact]
        public async Task The_lit_button_stays_lit_when_the_row_arrives()
        {
            var gate = new TaskCompletionSource();
            var (page, _, _) = await OpenAlien(w => w.Seerr.RecommendationsGate = gate);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs(); // the load's own late "–" update lands first: it isn't what this tests
            page.OnAction(UiAction.Right, false);
            Assert.Equal("Watchlist", ((PillButton)page.LitElement!).Label);
            gate.SetResult();
            await page.MoreLoaded;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.NotEmpty(page.MoreLikeThis);
            Assert.Equal("Watchlist", ((PillButton)page.LitElement!).Label);
        }

        [AvaloniaFact]
        public async Task The_lit_recommendation_is_on_screen()
        {
            var synopsis = string.Join(" ", Enumerable.Repeat("A commercial crew wakes to a distress call from a moon nobody should land on.", 12));
            var (page, _, _) = await Open(SeerrFilm(348, "Alien", synopsis, "1979"), setup: w =>
            {
                w.Seerr.Recommendations[348] = AlienLike;
                w.Seerr.About[348] = AlienAbout(trailer: "LjLamj-b0I8");
            });
            var win = new Window { Width = 1920, Height = 1080, Content = page.View };
            win.Show();
            await page.AboutLoaded;
            await page.MoreLoaded;
            await Settle(700);
            Assert.Equal(3, page.FactLines.Count);
            // At rest, the row's header sits clear of the buttons, even under a six-line synopsis and the facts.
            var header = page.View.GetLogicalDescendants().OfType<TextBlock>().Single(t => t.Text == "More like this");
            var button = page.LitElement!;
            Assert.True(Top(header, page.View) > Bottom(button, page.View) + 12, $"header {Top(header, page.View)}, buttons end {Bottom(button, page.View)}");
            page.OnAction(UiAction.Down, false);
            for (var i = 0; i < 2; i++)
            {
                await Settle(700);
                var lit = page.LitElement!;
                Assert.IsType<Baird.NewUi.Controls.Card>(lit);
                Assert.InRange(Top(lit, page.View), 0, 1080);
                Assert.InRange(Bottom(lit, page.View), 0, 1080);
                page.OnAction(UiAction.Right, false);
            }
            win.Close();
        }

        internal static double Top(Control c, Control root) => new Avalonia.Point(0, 0).Transform(c.TransformToVisual(root)!.Value).Y;
        internal static double Bottom(Control c, Control root) => new Avalonia.Point(0, c.Bounds.Height).Transform(c.TransformToVisual(root)!.Value).Y;

        internal static async Task Settle(int ms)
        {
            var until = DateTime.UtcNow.AddMilliseconds(ms);
            while (DateTime.UtcNow < until) { Avalonia.Threading.Dispatcher.UIThread.RunJobs(); await Task.Delay(15); }
        }
    }
}
