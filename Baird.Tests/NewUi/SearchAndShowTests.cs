using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Baird.NewUi;
using Baird.NewUi.Adapters;
using Baird.NewUi.Controls;
using Baird.NewUi.Core;
using Baird.NewUi.Model;
using Baird.NewUi.Screens;
using Baird.Services;
using Xunit;

namespace Baird.Tests.NewUi
{
    public class SearchAndShowTests
    {
        private sealed record Rig(HomeScreenTests.Rig Home, CatalogueTests.World World)
        {
            public NewUiContext Ctx => Home.Ctx;
        }

        private static Rig Build()
        {
            var home = HomeScreenTests.Context();
            var w = CatalogueTests.Build();
            home.Ctx.Search = w.Search;
            home.Ctx.Shows = w.Shows;
            home.Ctx.Channels = CatalogueTests.Channels;
            home.Ctx.Timers = home.Timers;
            return new Rig(home, w);
        }

        private static Window Show(Control view)
        {
            var w = new Window { Width = 1920, Height = 1080, Content = view };
            w.Show();
            Dispatcher.UIThread.RunJobs();
            return w;
        }

        private static async Task Wait(int ms) { var until = DateTime.UtcNow.AddMilliseconds(ms); while (DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); await Task.Delay(15); } }

        private static async Task Type(SearchScreen s, Rig rig, string text)
        {
            foreach (var ch in text)
                if (char.IsDigit(ch)) s.OnAction(UiAction.Digit0 + (ch - '0'), false);
                else TypeLetter(s, ch);
            rig.Home.Timers.Advance(SearchScreen.Debounce);
            await s.RunAsync();
            Dispatcher.UIThread.RunJobs();
        }

        /// <summary>Right off the keyboard, onto the first card of the results (no further).</summary>
        internal static void ToResults(SearchScreen s)
        {
            for (var i = 0; i < 12 && s.LitElement is not Card; i++) s.OnAction(UiAction.Right, false);
        }

        /// <summary>Walk the on-screen keyboard to a letter and press OK (as the remote would).</summary>
        private static void TypeLetter(SearchScreen s, char ch)
        {
            var rows = OnScreenKeyboard.Rows;
            var (r, c) = Enumerable.Range(0, rows.Length).SelectMany(i => Enumerable.Range(0, rows[i].Length).Select(j => (i, j))).First(p => rows[p.i][p.j] == ch.ToString());
            // From wherever the keyboard is: go to the top-left first (row 1 col 0 is reachable from anywhere by Left/Up).
            for (var i = 0; i < 12; i++) s.OnAction(UiAction.Left, false);
            for (var i = 0; i < 5; i++) s.OnAction(UiAction.Down, false);
            for (var i = 0; i < 3; i++) s.OnAction(UiAction.Up, false); // row 1 (Up from row 0 would leave the keyboard)
            for (var i = 0; i < 12; i++) s.OnAction(UiAction.Left, false);
            var row = 1;
            while (row < r) { s.OnAction(UiAction.Down, false); row++; }
            if (r == 0) s.OnAction(UiAction.Up, false);
            for (var i = 0; i < c; i++) s.OnAction(UiAction.Right, false);
            s.OnAction(UiAction.Ok, false);
        }

        [AvaloniaFact]
        public async Task The_keyboard_and_the_remote_digits_type_and_del_deletes_and_the_search_waits_for_a_pause()
        {
            var rig = Build();
            var s = new SearchScreen(rig.Ctx);
            Show(s.View);
            TypeLetter(s, 'a'); TypeLetter(s, 'l');
            s.OnAction(UiAction.Digit1, false);
            Assert.Equal("al1", s.Query);
            s.OnAction(UiAction.Del, false);
            Assert.Equal("al", s.Query);
            Assert.DoesNotContain(s.ResultRows.SelectMany(r => r), h => h.Kind == HitKind.Title); // not yet: the search waits for a pause in typing
            rig.Home.Timers.Advance(SearchScreen.Debounce);
            await s.RunAsync();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Alien", s.ResultRows[0][0].Title!.Name);
        }

        [AvaloniaFact]
        public async Task Moving_across_the_keyboard_between_letters_puts_the_search_off_as_typing_does()
        {
            var rig = Build();
            var s = new SearchScreen(rig.Ctx);
            Show(s.View);
            TypeLetter(s, 'a'); TypeLetter(s, 'l');
            // From one letter to the next is ten presses of the arrows, a third of a second each: three seconds, longer than the pause.
            for (var i = 0; i < 10; i++) { s.OnAction(UiAction.Right, false); rig.Home.Timers.Advance(TimeSpan.FromMilliseconds(300)); }
            await Task.Delay(50); Dispatcher.UIThread.RunJobs();
            Assert.False(s.IsSearching);
            Assert.DoesNotContain(s.ResultRows.SelectMany(r => r), h => h.Kind == HitKind.Title);   // not started halfway through the word
            rig.Home.Timers.Advance(SearchScreen.Debounce);                       // a real pause after the last key
            await s.RunAsync();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Alien", s.ResultRows[0][0].Title!.Name);
        }

        private static (SearchScreen S, SearchResults R) TabsRig(bool withMain = true)
        {
            var rig = Build();
            var s = new SearchScreen(rig.Ctx);
            Show(s.View);
            TypeLetter(s, 'x');
            HomeCard C(string id, string label) => new(CardKind.Film, id, label, null, null, null, null, "TV", PlayVia.Mpv);
            var title = new SearchHit(HitKind.Title, C("t", "Film"), new CatalogueTitle("t", TitleKind.Film, "Film", null, null, null, Array.Empty<TitleSource>()));
            var video = new SearchHit(HitKind.Title, C("y", "Video"), new CatalogueTitle("y", TitleKind.Film, "Video", null, null, null, new[] { new TitleSource("YouTube", "y", PlayVia.Mpv) }));
            var channel = new SearchHit(HitKind.Channel, C("c", "BBC One"));
            var listing = new SearchHit(HitKind.Listing, C("l", "Film"));
            var r = withMain
                ? new SearchResults("x", new[] { channel }, new[] { title }, new[] { listing }, new[] { video }, Array.Empty<string>())
                : new SearchResults("x", Array.Empty<SearchHit>(), Array.Empty<SearchHit>(), Array.Empty<SearchHit>(), new[] { video }, Array.Empty<string>());
            s.Show(r);
            return (s, r);
        }

        private static IEnumerable<string> Shown(SearchScreen s) => s.ResultRows.SelectMany(r => r).Select(h => h.Card.Id);

        [AvaloniaFact]
        public void Results_are_live_on_demand_then_on_tv_and_youtube_is_never_among_them()
        {
            var (s, _) = TabsRig();
            Assert.Equal(SearchScreen.ResultsTab.Main, s.Tab);
            Assert.Equal(new[] { "Live", "On demand", "On TV" }, s.SectionTitles);
            Assert.Equal(new[] { "tab:main", "tab:youtube", "c", "t", "l" }, Shown(s)); // the tabs, then each once; no Top result
            Assert.DoesNotContain("y", Shown(s));
        }

        [AvaloniaFact]
        public void YouTube_has_a_tab_of_its_own_with_nothing_else_on_it()
        {
            var (s, _) = TabsRig();
            ToResults(s);                       // the first result, below the tabs
            Assert.Equal("c", ((Card)s.LitElement!).Data.Id);
            s.OnAction(UiAction.Up, false);     // up to the tabs: TV and films is lit
            Assert.Equal(SearchScreen.ResultsTab.Main, s.Tab);
            s.OnAction(UiAction.Right, false);  // along to YouTube: lit is shown
            Assert.Equal(SearchScreen.ResultsTab.YouTube, s.Tab);
            Assert.Equal(new[] { "Found on YouTube" }, s.SectionTitles);
            Assert.Equal(new[] { "tab:main", "tab:youtube", "y" }, Shown(s));
            s.OnAction(UiAction.Left, false); // back to TV and films
            Assert.Equal(SearchScreen.ResultsTab.Main, s.Tab);
            Assert.DoesNotContain("y", Shown(s));
        }

        [AvaloniaFact]
        public void With_only_youtube_found_its_tab_is_the_one_shown()
        {
            var (s, _) = TabsRig(withMain: false);
            Assert.Equal(SearchScreen.ResultsTab.YouTube, s.Tab);
            Assert.Equal(new[] { "tab:youtube", "y" }, Shown(s));
        }

        [AvaloniaFact]
        public void Without_youtube_results_there_are_no_tabs()
        {
            var rig = Build();
            var s = new SearchScreen(rig.Ctx);
            Show(s.View);
            TypeLetter(s, 'x');
            var title = new CatalogueTitle("t", TitleKind.Film, "Film", null, null, null, Array.Empty<TitleSource>());
            s.Show(new SearchResults("x", Array.Empty<SearchHit>(), new[] { new SearchHit(HitKind.Title, CatalogueSearch.CardOf(title), title) }, Array.Empty<SearchHit>(), Array.Empty<SearchHit>(), Array.Empty<string>()));
            Assert.Equal(new[] { "t" }, Shown(s));
        }

        /// <summary>Results as a search for "x" would give them: a title on Disney+ and Jellyfin (Jellyfin's copy first), one on
        /// Jellyfin only (the best match), one Seerr only has, and a channel.</summary>
        private static SearchResults MixedResults()
        {
            HomeCard C(string id, string label, string source) => new(CardKind.Series, id, label, null, null, null, null, source, PlayVia.None);
            var both = new CatalogueTitle("loki", TitleKind.Series, "Loki", 2021, null, null,
                new[] { new TitleSource("Jellyfin", "jf-loki", PlayVia.Mpv), new TitleSource("Disney+", "dp-loki", PlayVia.Browser) });
            var jellyfin = new CatalogueTitle("heat", TitleKind.Film, "Heat", 1995, null, null, new[] { new TitleSource("Jellyfin", "jf-heat", PlayVia.Mpv) });
            var seerr = new CatalogueTitle("tmdb:tv:9", TitleKind.Series, "Andor", 2022, null, null, Array.Empty<TitleSource>(), new SeerrRef(9, "tv", 1));
            var titles = new[] { new SearchHit(HitKind.Title, CatalogueSearch.CardOf(jellyfin), jellyfin), new SearchHit(HitKind.Title, CatalogueSearch.CardOf(both), both), new SearchHit(HitKind.Title, CatalogueSearch.CardOf(seerr), seerr) };
            var channel = new SearchHit(HitKind.Channel, C("c", "BBC One", "TV"));
            return new SearchResults("x", new[] { channel }, titles, Array.Empty<SearchHit>(), Array.Empty<SearchHit>(), Array.Empty<string>());
        }

        [AvaloniaFact]
        public void Disney_search_shows_only_disney_results()
        {
            var rig = Build();
            var s = new SearchScreen(rig.Ctx, within: Providers.ByKey("disney"));
            Show(s.View);
            TypeLetter(s, 'x');
            s.Show(MixedResults());
            Assert.Equal(new[] { "Loki" }, s.ResultRows.SelectMany(r => r).Select(h => h.Title?.Name ?? h.Card.Label));
            Assert.Equal(Avalonia.Media.Color.Parse("#1F2A4D"), Assert.IsType<Avalonia.Media.RadialGradientBrush>(((Panel)s.View).Background).GradientStops[0].Color);
            Assert.Contains(s.View.GetLogicalDescendants().OfType<Control>(), c => c.Name == "spaceLogo");

            var everywhere = new SearchScreen(rig.Ctx); // the Search tab is as it was
            Show(everywhere.View);
            TypeLetter(everywhere, 'x');
            everywhere.Show(MixedResults());
            Assert.Equal(4, everywhere.ResultRows.SelectMany(r => r).Count());
            Assert.DoesNotContain(everywhere.View.GetLogicalDescendants().OfType<Control>(), c => c.Name == "spaceLogo");
        }

        private sealed class Recent(params string[] terms) : ISearchHistoryService
        {
            public Task AddSearchTermAsync(string term) => Task.CompletedTask;
            public Task<IEnumerable<string>> GetSuggestedTermsAsync(int maxCount) => Task.FromResult<IEnumerable<string>>(terms);
        }

        [AvaloniaFact]
        public async Task Search_inside_a_space_asks_seerr_nothing_and_recent_searches_do_not_wait()
        {
            var seerr = new HomeDataTests.Seerr { TrendingGate = new TaskCompletionSource().Task }; // a Seerr that never answers
            var home = HomeScreenTests.Context(seerr);
            var b = HomeDataTests.Build();
            home.Ctx.Search = new CatalogueSearch(b.Data, b.Epg, null, new Recent("loki"));
            var s = new SearchScreen(home.Ctx, home.Timers, Providers.ByKey("disney"));
            Show(s.View);
            s.OnShow();
            await Wait(200);
            Assert.Equal(0, seerr.TrendingCalls);
            Assert.Equal(new[] { "loki" }, s.ResultRows.SelectMany(r => r).Select(h => h.Card.Label));
        }

        [AvaloniaFact]
        public async Task Nothing_found_inside_a_space_says_so_without_a_channel_number()
        {
            var rig = Build();
            var s = new SearchScreen(rig.Ctx, within: Providers.ByKey("disney"));
            Show(s.View);
            await Type(s, rig, "zzqx");
            Assert.True(s.EmptyMessage.IsVisible);
            Assert.Equal("Nothing on Disney+ matches “zzqx”. Try fewer letters.", s.EmptyMessage.Text);
        }

        [AvaloniaFact]
        public void Opening_a_search_result_inside_disney_prefers_disney()
        {
            var rig = Build();
            var s = new SearchScreen(rig.Ctx, within: Providers.ByKey("disney"));
            Show(s.View);
            TypeLetter(s, 'x');
            s.Show(MixedResults());
            for (var i = 0; i < 12 && s.LitElement is not Card; i++) s.OnAction(UiAction.Right, false);
            Assert.Equal("Loki", ((Card)s.LitElement!).Data.Label);
            s.OnAction(UiAction.Ok, false);
            var opened = Assert.IsType<CatalogueTitle>(rig.Ctx.Nav.State.Pages[^1].Params);
            Assert.Equal("Disney+", opened.PreferService);
            Assert.Equal("Disney+", opened.Best!.Service);
        }

        [Fact]
        public void The_search_waits_two_seconds_after_the_last_key_because_remote_typing_is_slow()
        {
            Assert.True(SearchScreen.Debounce >= TimeSpan.FromSeconds(2), $"{SearchScreen.Debounce.TotalMilliseconds} ms");
        }

        [AvaloniaFact]
        public async Task Results_all_appear_at_once_when_every_source_has_answered_and_a_spinner_shows_until_then()
        {
            var home = HomeScreenTests.Context();
            var (search, shows, jellyfin, _) = CatalogueTests.Slow();
            home.Ctx.Search = search; home.Ctx.Shows = shows; home.Ctx.Channels = CatalogueTests.Channels; home.Ctx.Timers = home.Timers;
            var s = new SearchScreen(home.Ctx);
            Show(s.View);
            foreach (var ch in "loki") TypeLetter(s, ch);
            home.Timers.Advance(SearchScreen.Debounce); // the search starts in the background
            await Wait(400); // iPlayer and Seerr answered long ago; Jellyfin has not

            Assert.Empty(s.ResultRows.SelectMany(r => r)); // nothing is drawn until everything can be, so nothing moves under the cursor
            Assert.True(s.IsSearching);                     // the spinner
            Assert.Contains("Jellyfin", s.StatusText);       // and the status line says who is being waited for

            jellyfin.Gate.SetResult();
            await Wait(400);
            Assert.False(s.IsSearching);
            var titles = s.ResultRows.SelectMany(r => r).Where(h => h.Title != null).ToList();
            Assert.Equal("Loki", s.ResultRows[0][0].Title!.Name);
            Assert.Contains(titles, h => h.Title!.Sources.Any(x => x.Service == "Jellyfin")); // the slow source is in the one render
        }

        [AvaloniaFact]
        public async Task Results_are_grouped_on_demand_then_on_tv_with_no_top_result()
        {
            var rig = Build();
            var s = new SearchScreen(rig.Ctx);
            Show(s.View);
            await Type(s, rig, "simpsons");
            var rows = s.ResultRows;
            Assert.Equal(new[] { "On demand", "On TV" }, s.SectionTitles);
            Assert.Equal(new[] { "The Simpsons", "The Simpsons Movie" }, rows[0].Select(h => h.Title!.Name)); // the best match first, in its section
            Assert.Equal(new[] { "Jellyfin", "BBC iPlayer" }, rows[0][0].Title!.Sources.Select(x => x.Service));
            Assert.Contains(rows.SelectMany(r => r), h => h.Title?.Name == "The Simpsons Movie" && h.Card.Badge == "requested");
            Assert.Equal(HitKind.Listing, rows[^1][0].Kind);
        }

        [AvaloniaFact]
        public async Task Right_off_the_keyboard_reaches_the_results_and_ok_on_a_series_opens_its_page()
        {
            var rig = Build();
            var s = new SearchScreen(rig.Ctx);
            Show(s.View);
            await Type(s, rig, "simpsons");
            ToResults(s); // the first card of the first section
            var lit = Assert.IsType<Card>(s.LitElement);
            Assert.Equal("The Simpsons", lit.Data.Label);
            s.OnAction(UiAction.Ok, false);
            var page = rig.Ctx.Nav.State.Pages.Single();
            Assert.Equal("show", page.Name);
            Assert.Equal("The Simpsons", ((CatalogueTitle)page.Params!).Name);
        }

        [AvaloniaFact]
        public async Task A_channel_number_tunes_and_a_film_plays()
        {
            var rig = Build();
            var s = new SearchScreen(rig.Ctx);
            Show(s.View);
            await Type(s, rig, "104");
            for (var i = 0; i < 12; i++) s.OnAction(UiAction.Right, false);
            s.OnAction(UiAction.Ok, false);
            Assert.Equal("ch4", rig.Home.Tuned.Single().Id);

            var s2 = new SearchScreen(rig.Ctx);
            Show(s2.View);
            await Type(s2, rig, "alien");
            for (var i = 0; i < 12; i++) s2.OnAction(UiAction.Right, false);
            s2.OnAction(UiAction.Ok, false);
            Assert.Equal("vod", rig.Ctx.Nav.State.Video!.Kind);
            Assert.Equal("alien", rig.Ctx.Playback.Current!.ItemId);
        }

        [AvaloniaFact]
        public async Task A_title_you_cannot_watch_opens_its_page_to_request_it()
        {
            var rig = Build();
            var s = new SearchScreen(rig.Ctx);
            Show(s.View);
            await Type(s, rig, "severance");
            for (var i = 0; i < 12; i++) s.OnAction(UiAction.Right, false);
            s.OnAction(UiAction.Ok, false);
            Assert.Equal("Severance", ((CatalogueTitle)rig.Ctx.Nav.State.Pages.Single().Params!).Name);
        }

        [AvaloniaFact]
        public async Task Results_stay_in_their_own_column_and_the_lit_one_is_always_wholly_on_screen()
        {
            var rig = Build();
            var s = new SearchScreen(rig.Ctx);
            Show(s.View);
            await Type(s, rig, "simpsons");
            for (var i = 0; i < 12; i++) s.OnAction(UiAction.Right, false);
            var keyboardRight = 96 + 700;
            for (var step = 0; step < 4; step++)
            {
                await Wait(600);
                var lit = s.LitElement!;
                var m = lit.TransformToVisual(s.View)!.Value;
                var tl = new Point(0, 0).Transform(m);
                var br = new Point(lit.Bounds.Width, lit.Bounds.Height).Transform(m);
                Assert.True(tl.X > keyboardRight, $"step {step}: left {tl.X}");
                Assert.InRange(tl.Y, 64, 1030);
                Assert.InRange(br.Y, 64, 1030);
                s.OnAction(UiAction.Down, false);
            }
        }

        [AvaloniaFact]
        public void Up_off_the_keyboard_and_left_off_the_results_are_handled_as_designed()
        {
            var rig = Build();
            var s = new SearchScreen(rig.Ctx);
            Show(s.View);
            Assert.True(s.OnAction(UiAction.Up, false));  // letters → digits row
            Assert.False(s.OnAction(UiAction.Up, false)); // off the top: the shell lights the tab bar
        }

        [AvaloniaFact]
        public void A_tap_of_voice_says_how_to_use_it()
        {
            var rig = Build();
            var s = new SearchScreen(rig.Ctx);
            Assert.True(s.OnAction(UiAction.Voice, false));
            Assert.Contains("Hold the remote's voice button", rig.Home.Toasts.Single());
        }

        // ------------------------------------------------------------------ the show page
        private static async Task<(ShowPage Page, Rig Rig)> Simpsons()
        {
            var rig = Build();
            var r = await rig.World.Search.SearchAsync("simpsons", CatalogueTests.Channels, DateTimeOffset.UtcNow);
            var page = new ShowPage(rig.Ctx, r.OnDemand[0].Title!);
            await page.Loaded; await page.OnTvLoaded;
            Dispatcher.UIThread.RunJobs();
            Show(page.View);
            return (page, rig);
        }

        [AvaloniaFact]
        public async Task The_page_shows_a_spinner_then_an_error_with_retry()
        {
            var rig = Build();
            var w = rig.World;
            var r = await w.Search.SearchAsync("simpsons", CatalogueTests.Channels, DateTimeOffset.UtcNow);
            rig.Ctx.Shows = new Baird.NewUi.Adapters.ShowData(w.Data, w.Seerr, w.Search, TimeSpan.FromSeconds(30), TimeSpan.FromMilliseconds(200));
            w.Jellyfin.HangChildren = true; w.IPlayer.HangChildren = true; w.Seerr.HangStatus = true;

            var page = new ShowPage(rig.Ctx, r.OnDemand[0].Title!);
            Show(page.View);
            // At 0 s: the spinner, over the card's own title; no error yet; nothing to move through.
            Assert.True(page.IsLoading);
            Assert.Null(page.FailureMessage);
            Assert.Null(page.Details);

            await page.Loaded;
            Dispatcher.UIThread.RunJobs();
            Assert.False(page.IsLoading);
            Assert.Equal("Couldn't load this page. Press OK to try again.", page.FailureMessage);
            Assert.Null(page.Details);

            // OK tries again, fresh, and this time everything answers.
            w.Jellyfin.HangChildren = false; w.IPlayer.HangChildren = false; w.Seerr.HangStatus = false;
            Assert.True(page.OnAction(UiAction.Ok, false));
            Assert.True(page.IsLoading);
            Assert.Null(page.FailureMessage);
            await page.Loaded;
            Dispatcher.UIThread.RunJobs();
            Assert.False(page.IsLoading);
            Assert.NotNull(page.Details);
            Assert.NotEmpty(page.Details!.Seasons);
        }

        [AvaloniaFact]
        public async Task Opening_the_series_from_an_episode_lands_on_its_season_and_episode()
        {
            var (first, rig) = await Simpsons();
            var (si, ep) = first.Details!.Seasons.SelectMany((se, i) => se.Episodes.Select(e => (i, e)))
                .Where(x => x.i > 0 && x.e.Source != null).Select(x => (x.i, x.e)).First();
            var title = first.Details.Title with { FocusItemId = ep.Source!.ItemId };
            var page = new ShowPage(rig.Ctx, title);
            Show(page.View);
            await page.Loaded;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(si, page.SeasonIndex);
            Assert.Contains(ep.Label, ((Card)page.LitElement!).Data.Label);
        }

        [AvaloniaFact]
        public async Task The_show_page_offers_play_request_and_watchlist_and_its_seasons()
        {
            var (page, _) = await Simpsons();
            Assert.Equal(new[] { "Play S1 E1", "Request…", "On TV now · Channel 4", "Watchlist" }, page.ButtonLabels);
            Assert.Equal(4, page.Details!.Seasons.Count);
            Assert.Equal("Play S1 E1", ((PillButton)page.LitElement!).Label);
        }

        [AvaloniaFact]
        public async Task Play_plays_the_episode_and_back_returns_to_the_show_with_it_playing()
        {
            var (page, rig) = await Simpsons();
            rig.Ctx.OpenShow(page.Details!.Title);
            page.OnAction(UiAction.Ok, false);
            Assert.Equal("s1e1", rig.Ctx.Playback.Current!.ItemId);
            Assert.True(rig.Ctx.Nav.State.AtVideo);
            rig.Ctx.Nav.Back();
            Assert.Equal("show", Assert.Single(rig.Ctx.Nav.State.Pages).Name);
            Assert.False(rig.Ctx.Nav.State.AtVideo);
            Assert.NotNull(rig.Ctx.Nav.State.Video);
        }

        [AvaloniaFact]
        public async Task Season_tabs_switch_the_episodes_as_you_move_across_them()
        {
            var (page, _) = await Simpsons();
            page.OnAction(UiAction.Down, false); // the season tabs
            Assert.IsType<SeasonTab>(page.LitElement);
            page.OnAction(UiAction.Right, false);
            Assert.Equal(1, page.SeasonIndex);
            page.OnAction(UiAction.Down, false); // season 2's episodes
            var ep = (Card)page.LitElement!;
            Assert.Equal("1. Bart Gets an F", ep.Data.Label);
            page.OnAction(UiAction.Up, false);
            page.OnAction(UiAction.Right, false); // season 3: downloading
            page.OnAction(UiAction.Down, false);
            Assert.Equal("dl:40", ((Card)page.LitElement!).Data.Badge);
        }

        [AvaloniaFact]
        public async Task A_lit_episode_is_wholly_on_screen()
        {
            var (page, _) = await Simpsons();
            page.OnAction(UiAction.Down, false);
            page.OnAction(UiAction.Down, false);
            page.OnAction(UiAction.Right, false);
            await Wait(700);
            var lit = page.LitElement!;
            var m = lit.TransformToVisual(page.View)!.Value;
            Assert.InRange(new Point(0, 0).Transform(m).Y, 64, 1030);
            Assert.InRange(new Point(0, lit.Bounds.Height).Transform(m).Y, 64, 1030);
        }

        [AvaloniaFact]
        public async Task Request_opens_a_sheet_and_choosing_asks_seerr_and_says_so()
        {
            var (page, rig) = await Simpsons();
            rig.Ctx.OpenShow(page.Details!.Title);
            page.OnAction(UiAction.Right, false); // Request…
            page.OnAction(UiAction.Ok, false);
            var list = (ChoiceList)rig.Ctx.Nav.State.Overlay!.Params!;
            Assert.Equal(new[] { "Season 4" }, list.Choices.Select(c => c.Label));
            var sheet = new ChoiceSheet(rig.Ctx, list);
            sheet.OnAction(UiAction.Ok, false);
            await Wait(50);
            await page.Loaded;
            Assert.Null(rig.Ctx.Nav.State.Overlay);
            Assert.Equal(new[] { 4 }, rig.World.Seerr.Requests.Single().Seasons);
            Assert.Contains("Requested The Simpsons, season 4", rig.Home.Toasts.Last());
        }

        [AvaloniaFact]
        public async Task Ok_on_a_missing_episode_offers_its_season_saying_seerr_requests_whole_seasons()
        {
            var (page, rig) = await Simpsons();
            page.OnAction(UiAction.Down, false);
            for (var i = 0; i < 3; i++) page.OnAction(UiAction.Right, false); // season 4
            page.OnAction(UiAction.Down, false);
            page.OnAction(UiAction.Ok, false);
            var list = (ChoiceList)rig.Ctx.Nav.State.Overlay!.Params!;
            var first = list.Choices[0];
            Assert.Equal("Season 4, for episode 1", first.Label);
            Assert.Contains("whole seasons", first.Hint);
        }

        [AvaloniaFact]
        public async Task A_film_only_in_seerr_offers_request_and_a_requested_one_its_percentage()
        {
            var rig = Build();
            rig.World.Seerr.Status[999] = new Baird.Services.JellyseerrMediaStatus(3, Array.Empty<Baird.Services.JellyseerrSeason>(), new[] { new Baird.Services.JellyseerrDownload(null, null, 100, 25) });
            var movie = new ShowPage(rig.Ctx, ShowDataFor("tmdb:movie:999", "The Simpsons Movie", "requested"));
            await movie.Loaded;
            Assert.Equal("Requested · 75%", movie.ButtonLabels[0]);

            var sev = new ShowPage(rig.Ctx, ShowDataFor("tmdb:tv:95396", "Severance", "get", CardKind.Series));
            await sev.Loaded;
            Assert.Equal(new[] { "Request…" }, sev.ButtonLabels);
        }

        // ---- More like this on a series ----
        private static async Task<(ShowPage Page, Rig Rig)> SeveranceWithMore(TaskCompletionSource? gate = null, bool show = false)
        {
            var rig = Build();
            rig.Ctx.About = new AboutData(rig.World.Seerr);
            rig.World.Seerr.Recommendations[95396] = new[]
            {
                new JellyseerrSearchResult { Id = 1399, MediaType = "tv", Title = "Dark", ReleaseDate = "2017-12-01", MediaInfoStatus = 1 },
                new JellyseerrSearchResult { Id = 1408, MediaType = "tv", Title = "Station Eleven", ReleaseDate = "2021-12-16", MediaInfoStatus = 1 },
            };
            rig.World.Seerr.RecommendationsGate = gate;
            var page = new ShowPage(rig.Ctx, ShowDataFor("tmdb:tv:95396", "Severance", "get", CardKind.Series));
            if (show) Show(page.View);
            await page.Loaded;
            Dispatcher.UIThread.RunJobs();
            return (page, rig);
        }

        [AvaloniaFact]
        public async Task A_series_has_more_like_this_below_the_episodes()
        {
            var (page, rig) = await SeveranceWithMore();
            await page.MoreLoaded;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(new[] { "Dark", "Station Eleven" }, page.MoreLikeThis);
            Assert.Equal(0, rig.World.Seerr.AboutCalls); // a series shows none of Seerr's details: not asked
            page.OnAction(UiAction.Down, false); // seasons
            page.OnAction(UiAction.Down, false); // episodes
            page.OnAction(UiAction.Right, false);
            Assert.Equal("2. Half Loop", ((Card)page.LitElement!).Data.Label);
            page.OnAction(UiAction.Down, false); // more like this, from its first card
            Assert.Equal("Dark", ((Card)page.LitElement!).Data.Label);
            page.OnAction(UiAction.Up, false);
            Assert.Equal("2. Half Loop", ((Card)page.LitElement!).Data.Label);
        }

        [AvaloniaFact]
        public async Task The_lit_episode_stays_lit_when_more_like_this_arrives()
        {
            var gate = new TaskCompletionSource();
            var (page, _) = await SeveranceWithMore(gate);
            page.OnAction(UiAction.Down, false);
            page.OnAction(UiAction.Down, false);
            page.OnAction(UiAction.Right, false);
            Assert.Equal("2. Half Loop", ((Card)page.LitElement!).Data.Label);
            gate.SetResult();
            await page.MoreLoaded;
            Dispatcher.UIThread.RunJobs();
            Assert.NotEmpty(page.MoreLikeThis);
            Assert.Equal("2. Half Loop", ((Card)page.LitElement!).Data.Label);
        }

        [AvaloniaFact]
        public async Task A_lit_recommendation_on_a_series_is_wholly_on_screen()
        {
            var (page, _) = await SeveranceWithMore(show: true);
            await page.MoreLoaded;
            Dispatcher.UIThread.RunJobs();
            page.OnAction(UiAction.Down, false);
            page.OnAction(UiAction.Down, false);
            page.OnAction(UiAction.Down, false);
            await Wait(700);
            var lit = page.LitElement!;
            Assert.Equal("Dark", ((Card)lit).Data.Label);
            Assert.InRange(FilmPageTests.Top(lit, page.View), 0, 1080);
            Assert.InRange(FilmPageTests.Bottom(lit, page.View), 0, 1080);
            page.OnAction(UiAction.Up, false); // back on the episodes, they are on screen again
            await Wait(700);
            Assert.InRange(FilmPageTests.Top(page.LitElement!, page.View), 64, 1030);
            Assert.InRange(FilmPageTests.Bottom(page.LitElement!, page.View), 64, 1030);
        }

        private static CatalogueTitle ShowDataFor(string id, string name, string badge, CardKind kind = CardKind.Film) =>
            Baird.NewUi.Adapters.ShowData.FromCard(new HomeCard(kind, id, name, null, null, null, badge, "Seerr", PlayVia.None));

        [AvaloniaFact]
        public async Task A_long_youtube_channel_loads_its_next_page_as_the_viewer_nears_the_end()
        {
            var rig = Build();
            const string id = "yt:channel/UCtest";
            rig.World.Jellyfin.Children[id] = Enumerable.Range(1, YouTubeService.PageSize).Select(n => CatalogueTests.Item($"v{n}", $"Video {n}", source: "YouTube")).ToList();
            rig.World.Jellyfin.Children[id + "@2"] = Enumerable.Range(51, 20).Select(n => CatalogueTests.Item($"v{n}", $"Video {n}", source: "YouTube")).ToList();
            var title = new CatalogueTitle("series:yt", TitleKind.Series, "Test Channel", null, null, null, new[] { new TitleSource("YouTube", id, PlayVia.Mpv) });
            var page = new ShowPage(rig.Ctx, title);
            Show(page.View);
            await page.Loaded;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(YouTubeService.PageSize, page.Details!.Seasons.Single().Episodes.Count);

            page.OnAction(UiAction.Down, false); // seasons
            page.OnAction(UiAction.Down, false); // episodes
            for (var i = 0; i < 20; i++) page.OnAction(UiAction.Right, false);
            await page.LoadingMore;
            Assert.Equal(YouTubeService.PageSize, page.Details!.Seasons.Single().Episodes.Count); // nowhere near the end: no fetch

            for (var i = 0; i < 25; i++) page.OnAction(UiAction.Right, false);
            await page.LoadingMore;
            Dispatcher.UIThread.RunJobs();
            var season = page.Details!.Seasons.Single();
            Assert.Equal(70, season.Episodes.Count);
            Assert.Equal(70, season.Episodes[^1].Number); // numbered on from the first page
            Assert.Equal("Video 70", season.Episodes[^1].Label); // a YouTube video shows no number
            Assert.Null(season.MoreId); // the second page was short: that was the last
        }

        // ------------------------------------------------------------------ slow sources (Jellyfin 12)
        private static (HomeScreenTests.Rig Rig, CatalogueTests.Gated Jellyfin) SlowRig()
        {
            var home = HomeScreenTests.Context();
            var (search, shows, jf, _) = CatalogueTests.Slow();
            home.Ctx.Search = search; home.Ctx.Shows = shows; home.Ctx.Channels = CatalogueTests.Channels; home.Ctx.Timers = home.Timers;
            return (home, jf);
        }

        private static async Task Until(Func<bool> condition)
        {
            for (var i = 0; i < 200 && !condition(); i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(10); }
            Assert.True(condition());
        }

        [AvaloniaFact]
        public async Task Search_waits_for_the_slow_library_and_draws_everything_once_with_nothing_still_checking()
        {
            // It used to show fast sources first and add the slow library afterwards, which moved results about while the viewer
            // was moving to the one they wanted. Now nothing is drawn until every source has answered (or timed out).
            var (rig, jf) = SlowRig();
            var s = new SearchScreen(rig.Ctx);
            Show(s.View);
            foreach (var ch in "loki") TypeLetter(s, ch);
            rig.Timers.Advance(SearchScreen.Debounce);
            var run = s.RunAsync();
            await Wait(300);
            Assert.Empty(s.ResultRows.SelectMany(r => r));
            jf.Gate.SetResult();
            await run;
            Dispatcher.UIThread.RunJobs();
            var loki = s.ResultRows.SelectMany(r => r).Single(h => h.Title?.Name == "Loki");
            Assert.DoesNotContain("Checking your library", loki.Card.Sublabel ?? "");
            Assert.Equal("loki", loki.Title!.Best!.ItemId);
            Assert.Contains(s.ResultRows.SelectMany(r => r), h => h.Title?.Name == "Loki Odyssey"); // the fast source's result is in the same render
        }

        [AvaloniaFact]
        public async Task Unknown_availability_reads_as_a_dash_with_no_words()
        {
            var (rig, jf) = SlowRig();
            var title = Baird.NewUi.Adapters.ShowData.FromCard(new HomeCard(CardKind.Series, "tmdb:tv:84958", "Loki", "2021", null, null, null, "Seerr", PlayVia.None));
            var seen = new List<ShowDetails>();
            var run = rig.Ctx.Shows.DetailsAsync(title, d => { lock (seen) seen.Add(d); });
            await Until(() => { lock (seen) return seen.Count > 0; });
            ShowDetails first;
            lock (seen) first = seen.First();
            Assert.Equal("–", first.Summary);
            Assert.Equal("–", ShowDetails.Checking);
            jf.Gate.SetResult();
            await run;
        }

        [AvaloniaFact]
        public void A_missing_season_reads_as_a_dash_not_words_while_the_library_is_checking()
        {
            var season = new Season(1, "Season 1", SeasonState.Missing, null, Array.Empty<Episode>());
            var tab = new SeasonTab(season, checking: true);
            var state = (TextBlock)((StackPanel)tab.Child!).Children[1];
            Assert.Equal("–", state.Text);
        }

        [AvaloniaFact]
        public async Task A_card_with_a_source_opened_from_its_record_shows_dashes_for_a_series_and_play_for_a_film()
        {
            var rig = Build();
            var w = rig.World;
            var series = (await w.Search.SearchAsync("simpsons", CatalogueTests.Channels, DateTimeOffset.UtcNow)).OnDemand[0].Title!;
            var film = (await w.Search.SearchAsync("alien", CatalogueTests.Channels, DateTimeOffset.UtcNow)).OnDemand[0].Title!;
            var store = new ShowDataStoreTests.MemStore();
            store.Put(series.Key, ShowDataStoreTests.Record(series, DateTimeOffset.UtcNow, 2, 3, 2, 2));
            store.Put(film.Key, new StoredShow(film with { Sources = Array.Empty<TitleSource>() }, Array.Empty<StoredSeason>(), DateTimeOffset.UtcNow));
            rig.Ctx.Shows = new Baird.NewUi.Adapters.ShowData(w.Data, w.Seerr, w.Search, TimeSpan.FromSeconds(10), TimeSpan.FromMilliseconds(300), store: store);
            w.Jellyfin.HangChildren = true; w.IPlayer.HangChildren = true; w.Seerr.HangStatus = true; w.Seerr.HangSeason = true;
            Assert.NotEmpty(series.Sources);

            var page = new ShowPage(rig.Ctx, series);
            Show(page.View);
            await page.Loaded; // nothing live answers: the record stays up, availability unknown
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("–", page.Details!.Summary);
            Assert.Equal(new[] { "–" }, page.ButtonLabels); // no Request…, no "Not streaming"
            page.OnAction(UiAction.Down, false);
            var tab = (SeasonTab)page.LitElement!;
            Assert.Equal("–", ((TextBlock)((StackPanel)tab.Child!).Children[1]).Text);

            var filmPage = new ShowPage(rig.Ctx, film);
            Show(filmPage.View);
            await filmPage.Loaded;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Play", filmPage.ButtonLabels[0]); // a film card carrying a source plays at once
        }

        [AvaloniaFact]
        public async Task A_show_page_opened_while_the_library_is_checking_says_so_then_offers_play()
        {
            var (rig, jf) = SlowRig();
            var page = new ShowPage(rig.Ctx, ShowDataFor("tmdb:tv:84958", "Loki", "", CardKind.Series));
            Show(page.View);
            await Until(() => page.Details != null);
            Assert.Equal(new[] { "–" }, page.ButtonLabels);
            jf.Gate.SetResult();
            await page.Loaded;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Play S1 E1", page.ButtonLabels[0]);
        }

        [AvaloniaFact]
        public async Task A_netflix_result_plays_in_the_new_interface()
        {
            var rig = Build();
            rig.World.IPlayer.Items.Add(CatalogueTests.Item("nf-1", "Wednesday", source: "Netflix", stream: "https://www.netflix.com/watch/1"));
            var s = new SearchScreen(rig.Ctx);
            Show(s.View);
            await Type(s, rig, "wednesday");
            for (var i = 0; i < 12; i++) s.OnAction(UiAction.Right, false);
            s.OnAction(UiAction.Ok, false);
            Assert.Equal("https://www.netflix.com/watch/1", rig.Home.Engine.Plays.Single().Url);
            Assert.Empty(rig.Home.Toasts);
        }

        // ------------------------------------------------------------------ actions, the guide, back chips
        private static async Task<(SearchScreen S, Rig Rig, List<(string Id, DateTimeOffset At)> Guide)> Searched(string q)
        {
            var rig = Build();
            var guide = new List<(string, DateTimeOffset)>();
            rig.Ctx.OpenGuide = (id, at) => guide.Add((id, at));
            var s = new SearchScreen(rig.Ctx);
            Show(s.View);
            await Type(s, rig, q);
            ToResults(s); // the first card of the first section
            return (s, rig, guide);
        }

        [AvaloniaFact]
        public async Task Hold_ok_on_a_title_or_a_channel_opens_its_actions()
        {
            var (s, rig, _) = await Searched("simpsons");
            s.OnAction(UiAction.HoldOk, false);
            var o = rig.Ctx.Nav.State.Overlay!;
            Assert.Equal("itemactions", o.Name);
            Assert.Equal("The Simpsons", ((HomeCard)o.Params!).Label);
            Assert.Empty(rig.Ctx.Nav.State.Pages);

            var (s2, rig2, _) = await Searched("104");
            s2.OnAction(UiAction.HoldOk, false);
            Assert.Equal("ch4", ((HomeCard)rig2.Ctx.Nav.State.Overlay!.Params!).Channel!.Id);
        }

        [AvaloniaFact]
        public async Task A_later_listing_opens_the_guide_on_it_and_hold_ok_offers_watch_or_the_guide()
        {
            var (s, rig, guide) = await Searched("hollyoaks");
            var hit = s.ResultRows[0][0];
            Assert.Equal(HitKind.Listing, hit.Kind);
            s.OnAction(UiAction.Ok, false);
            Assert.Equal(("ch4", hit.Card.Programme!.Start), guide.Single());
            Assert.Empty(rig.Home.Tuned);

            s.OnAction(UiAction.HoldOk, false);
            var list = (ChoiceList)rig.Ctx.Nav.State.Overlay!.Params!;
            Assert.Equal(new[] { "Show it in the guide" }, list.Choices.Select(c => c.Label)); // not on yet: nothing to watch

            var (s2, rig2, _) = await Searched("simpsons");
            for (var i = 0; i < 4; i++) s2.OnAction(UiAction.Down, false); // the On TV row: on now
            s2.OnAction(UiAction.HoldOk, false);
            var now = (ChoiceList)rig2.Ctx.Nav.State.Overlay!.Params!;
            Assert.Equal(new[] { "Watch now on Channel 4", "Show it in the guide" }, now.Choices.Select(c => c.Label));
        }

        [AvaloniaFact]
        public async Task Nothing_found_says_so_in_the_results_column()
        {
            var (s, _, _) = await Searched("zzzz");
            Assert.True(s.EmptyMessage.IsVisible);
            Assert.Contains("Nothing called “zzzz”", s.EmptyMessage.Text);
            await Wait(50);
            var x = new Point(0, 0).Transform(s.EmptyMessage.TransformToVisual(s.View)!.Value).X;
            Assert.True(x > 96 + 700, $"{x}");
        }

        [AvaloniaFact]
        public async Task The_show_page_says_when_it_is_on_tv_and_opens_the_guide_on_it()
        {
            var (page, rig) = await Simpsons();
            var guide = new List<(string, DateTimeOffset)>();
            rig.Ctx.OpenGuide = (id, at) => guide.Add((id, at));
            page.OnAction(UiAction.Right, false);
            page.OnAction(UiAction.Right, false);
            Assert.Equal("On TV now · Channel 4", ((PillButton)page.LitElement!).Label);
            page.OnAction(UiAction.Ok, false);
            Assert.Equal("ch4", guide.Single().Item1);
        }

        [AvaloniaFact]
        public async Task Hold_ok_on_the_show_pages_buttons_opens_the_titles_actions_without_reopening_the_page()
        {
            var (page, rig) = await Simpsons();
            rig.Ctx.OpenShow(page.Details!.Title);
            page.OnAction(UiAction.HoldOk, false);
            var o = rig.Ctx.Nav.State.Overlay!;
            Assert.Equal("itemactions", o.Name);
            var actions = new ItemActions(rig.Ctx, (HomeCard)o.Params!);
            Assert.DoesNotContain("Open the page", actions.Items);
            Assert.Contains("Add to watchlist", actions.Items);
        }

        [AvaloniaFact]
        public async Task Back_from_what_you_play_on_a_show_page_names_the_show()
        {
            var (page, rig) = await Simpsons();
            var chips = new List<string>();
            rig.Ctx.FlashBackChip = chips.Add;
            rig.Ctx.OpenShow(page.Details!.Title);
            page.OnAction(UiAction.Ok, false);
            Assert.Equal("The Simpsons", chips.Single());
        }

        [AvaloniaFact]
        public async Task Thirty_three_season_tabs_scroll_so_the_lit_one_is_always_wholly_on_screen()
        {
            var rig = Build();
            rig.World.Seerr.Status[95396] = new Baird.Services.JellyseerrMediaStatus(1,
                Enumerable.Range(1, 33).Select(n => new Baird.Services.JellyseerrSeason(n, 22, 1)).ToArray(), Array.Empty<Baird.Services.JellyseerrDownload>());
            var page = new ShowPage(rig.Ctx, ShowDataFor("tmdb:tv:95396", "Severance", "get", CardKind.Series));
            Show(page.View);
            await page.Loaded;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(33, page.Details!.Seasons.Count);
            page.OnAction(UiAction.Down, false);
            for (var i = 0; i < 24; i++) page.OnAction(UiAction.Right, false); // season 25
            Assert.Equal(24, page.SeasonIndex);
            await Wait(700);
            var tab = (SeasonTab)page.LitElement!;
            var m = tab.TransformToVisual(page.View)!.Value;
            Assert.InRange(new Point(0, 0).Transform(m).X, 0, 1920);
            Assert.InRange(new Point(tab.Bounds.Width, 0).Transform(m).X, 0, 1920);
            Assert.True(page.TabScroll > 0);
            for (var i = 0; i < 24; i++) page.OnAction(UiAction.Left, false); // and back to the start
            Assert.Equal(0, page.TabScroll);
        }

        [Fact]
        public void The_strip_moves_as_little_as_it_can_and_never_past_its_ends()
        {
            var widths = Enumerable.Repeat(150.0, 33).ToList();
            Assert.Equal(0, ShowPage.StripScroll(widths, 12, 3, 0, 1728, 20));
            var at25 = ShowPage.StripScroll(widths, 12, 24, 0, 1728, 20);
            Assert.Equal(24 * 162 + 150 + 20 - 1728, at25); // its right edge (and lift) just inside the view
            Assert.Equal(at25, ShowPage.StripScroll(widths, 12, 20, at25, 1728, 20)); // a tab already in view: no move
            Assert.Equal(33 * 150 + 32 * 12 - 1728 + 20, ShowPage.StripScroll(widths, 12, 32, 0, 1728, 20));
        }

        [AvaloniaFact]
        public void Series_and_seerr_cards_on_home_open_their_page_instead_of_a_toast()
        {
            var rig = Build();
            rig.Ctx.Activate(new HomeCard(CardKind.Series, "simp", "The Simpsons", null, null, null, null, "Jellyfin: nas", PlayVia.Mpv));
            Assert.Equal("The Simpsons", ((CatalogueTitle)rig.Ctx.Nav.State.Pages.Single().Params!).Name);
            rig.Ctx.Nav.Back();
            rig.Ctx.Activate(new HomeCard(CardKind.Series, "tmdb:tv:7", "Andor", "2022", null, null, "get", "Seerr", PlayVia.None));
            var t = (CatalogueTitle)rig.Ctx.Nav.State.Pages.Single().Params!;
            Assert.Equal(7, t.Seerr!.TmdbId);
            Assert.Empty(rig.Home.Toasts);
        }

        [AvaloniaFact]
        public async Task A_real_keyboard_types_into_the_query_and_backspace_deletes()
        {
            var rig = Build();
            var s = new SearchScreen(rig.Ctx);
            Show(s.View);
            Assert.True(s.AcceptsText);
            s.TypeText("A"); s.TypeText("l"); s.TypeText("i"); s.TypeText("x");
            s.TypeText(null);
            Assert.Equal("Ali", s.Query);
            rig.Home.Timers.Advance(SearchScreen.Debounce);
            await s.RunAsync();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Alien", s.ResultRows[0][0].Title!.Name);
        }

        [AvaloniaFact]
        public void Typing_while_a_result_is_lit_goes_back_to_the_query()
        {
            var rig = Build();
            var s = new SearchScreen(rig.Ctx);
            Show(s.View);
            s.SetQuery("al");
            Dispatcher.UIThread.RunJobs();
            s.OnAction(UiAction.Right, false);
            s.TypeText("i");
            Assert.Equal("ali", s.Query);
        }

        [AvaloniaFact]
        public void The_caret_sits_right_after_the_last_letter_and_before_the_hint_when_empty()
        {
            var rig = Build();
            var s = new SearchScreen(rig.Ctx);
            Show(s.View);

            static double X(Control c, Control root) => c.TranslatePoint(new Point(0, 0), root)!.Value.X;

            Assert.True(X(s.Caret, s.View) < X(s.QueryText, s.View)); // empty: caret, then the hint

            s.TypeText("Alien");
            Dispatcher.UIThread.RunJobs();
            var textEnd = X(s.QueryText, s.View) + s.QueryText.Bounds.Width;
            var gap = X(s.Caret, s.View) - textEnd;
            Assert.InRange(gap, 0, 3); // no space-sized gap between the last letter and the caret
        }

        [AvaloniaFact]
        public async Task The_downloads_tag_lists_downloads_typing_filters_them_and_del_leaves()
        {
            var rig = Build();
            rig.World.Seerr.Asked.Add(CatalogueTests.Asked(95396, "tv", "Severance", 1, mediaStatus: 3));
            var s = new SearchScreen(rig.Ctx);
            Show(s.View);
            s.OnShow();
            await Wait(50);
            Assert.Equal("⤓ Downloads", s.ResultRows[0].Single().Card.Label); // the tag, first, with nothing typed
            for (var i = 0; i < 12; i++) s.OnAction(UiAction.Right, false); // off the keyboard to the results
            for (var i = 0; i < 12; i++) s.OnAction(UiAction.Up, false);
            s.OnAction(UiAction.Ok, false);
            await Wait(50);
            Assert.True(s.InDownloads);
            Assert.Equal(new[] { "Severance", "The Simpsons", "Alien" }, s.ResultRows.SelectMany(r => r).Select(h => h.Card.Label));

            await Type(s, rig, "sev");
            await Wait(50);
            Assert.Equal(new[] { "Severance" }, s.ResultRows.SelectMany(r => r).Select(h => h.Card.Label));

            for (var i = 0; i < 4; i++) s.OnAction(UiAction.Del, false);
            Assert.False(s.InDownloads); // DEL with nothing typed leaves the tag
        }

        [AvaloniaFact]
        public async Task A_big_library_shows_a_page_of_downloads_at_a_time_and_more_on_the_way_down()
        {
            var rig = Build();
            for (var i = 0; i < 100; i++) rig.World.Jellyfin.Items.Add(CatalogueTests.Item($"f{i}", $"Film {i}"));
            var s = new SearchScreen(rig.Ctx);
            Show(s.View);
            s.EnterDownloads();
            await Wait(50);
            Assert.Equal(48, s.ResultRows.Sum(r => r.Count));
            for (var i = 0; i < 12; i++) s.OnAction(UiAction.Right, false);
            for (var i = 0; i < 11; i++) s.OnAction(UiAction.Down, false);
            Assert.True(s.ResultRows.Sum(r => r.Count) > 48);
            Assert.NotNull(s.LitElement);
        }
    }
}
