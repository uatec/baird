using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Baird.NewUi.Adapters;
using Baird.NewUi.Model;
using Baird.Services;
using Xunit;

namespace Baird.Tests.NewUi
{
    public class ShowDataCacheTests
    {
        private sealed class Clock { public DateTimeOffset Now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero); }

        private static async Task<(CatalogueTests.World W, ShowData Shows, CatalogueTitle Title, Clock Clock, List<(string Key, Func<CancellationToken, Task> Work)> Refreshes)> Setup(TimeSpan? piece = null)
        {
            var w = CatalogueTests.Build();
            var clock = new Clock();
            var shows = new ShowData(w.Data, w.Seerr, w.Search, piece ?? TimeSpan.FromMilliseconds(200), clock: () => clock.Now);
            var refreshes = new List<(string, Func<CancellationToken, Task>)>();
            shows.RefreshSink = (k, work) => { lock (refreshes) refreshes.Add((k, work)); };
            var r = await w.Search.SearchAsync("simpsons", CatalogueTests.Channels, DateTimeOffset.UtcNow);
            return (w, shows, r.OnDemand[0].Title!, clock, refreshes);
        }

        internal static CatalogueTests.World RayGunnWorld()
        {
            var netflix = new CatalogueTests.Library("Netflix");
            netflix.Items.Add(CatalogueTests.Item("nf-ray", "Ray Gunn", "Netflix", details: "2026", stream: "https://www.netflix.com/watch/9"));
            return CatalogueTests.Build(netflix);
        }

        internal static JellyseerrSearchResult RayGunn => new() { Id = 77, MediaType = "movie", Title = "Ray Gunn", ReleaseDate = "2026-03-01", MediaInfoStatus = 1 };

        [Fact]
        public async Task A_discover_tile_learns_what_its_page_found_on_a_streaming_service()
        {
            var w = RayGunnWorld();
            var tile = HomeData.RequestableCard(RayGunn);
            Assert.Equal("get", w.Shows.Known(tile).Badge); // nothing learnt yet
            var learnt = new List<string>();
            w.Shows.Changed += (key, change) => { if (change == ShowData.ShowChange.Found) learnt.Add(key); };
            var page = await w.Shows.DetailsAsync(ShowData.FromCard(tile));
            Assert.Equal("Netflix", page.Title.Best?.Service);
            var known = w.Shows.Known(tile);
            Assert.Null(known.Badge);
            Assert.Equal("Netflix", ShowData.FromCard(known).Best?.Service);
            Assert.Contains(tile.Id, learnt);
            Assert.Equal(known, w.Shows.Known(known)); // learning twice changes nothing
        }

        [Fact]
        public async Task A_film_resumes_where_you_stopped_on_another_service()
        {
            var netflix = new CatalogueTests.Library("Netflix");
            netflix.Items.Add(CatalogueTests.Item("nf-alien", "Alien", "Netflix", details: "1979", stream: "https://www.netflix.com/watch/3"));
            var w = CatalogueTests.Build(netflix);
            w.History.Add(new Baird.Models.HistoryItem { Id = "nf-alien", LastPosition = TimeSpan.FromMinutes(30), Duration = TimeSpan.FromMinutes(117), LastWatched = DateTime.Now });
            var alien = (await w.Search.SearchAsync("alien", CatalogueTests.Channels, DateTimeOffset.UtcNow)).OnDemand[0].Title!;
            var page = await w.Shows.DetailsAsync(alien with { Sources = alien.Sources.Where(x => x.Service == "Jellyfin").ToList() });
            Assert.Equal("Jellyfin", page.Title.Best!.Service);                       // your own copy still plays first
            Assert.Equal(TimeSpan.FromMinutes(30), page.Title.Best.Resume);           // from where you stopped on Netflix
            Assert.Equal("Resume", ShowActions.For(page, false, false, null, null, null, DateTimeOffset.UtcNow)[0].Label);
        }

        [Fact]
        public async Task A_series_resumes_the_episode_you_were_watching_on_another_service()
        {
            var w = CatalogueTests.Build();
            w.IPlayer.Children["ip-simp"] = new() { CatalogueTests.Item("ip-s1", "Season 1", "BBC iPlayer", type: MediaType.Brand) };
            w.IPlayer.Children["ip-s1"] = new() { CatalogueTests.Item("ip-s1e1", "Simpsons Roasting on an Open Fire", "BBC iPlayer"), CatalogueTests.Item("ip-s1e2", "Bart the Genius", "BBC iPlayer") };
            w.History.Add(new Baird.Models.HistoryItem { Id = "ip-s1e1", LastPosition = TimeSpan.FromMinutes(22), Duration = TimeSpan.FromMinutes(22), LastWatched = DateTime.Now.AddDays(-2), IsFinished = true });
            w.History.Add(new Baird.Models.HistoryItem { Id = "ip-s1e2", LastPosition = TimeSpan.FromMinutes(10), Duration = TimeSpan.FromMinutes(22), LastWatched = DateTime.Now });
            var simpsons = (await w.Search.SearchAsync("simpsons", CatalogueTests.Channels, DateTimeOffset.UtcNow)).OnDemand[0].Title!;
            Assert.Equal(new[] { "Jellyfin", "BBC iPlayer" }, simpsons.Sources.Select(x => x.Service));
            var page = await w.Shows.DetailsAsync(simpsons);
            var (episode, label) = page.Next!.Value;
            Assert.Equal("Resume S1 E2", label);
            Assert.Equal("Jellyfin", episode.Source!.Service);                       // season 1 still plays from your own copy
            Assert.Equal(TimeSpan.FromMinutes(10), episode.Source.Resume);
            Assert.True(page.Seasons[0].Episodes[0].Watched);                        // watched on iPlayer is watched
        }

        [Fact]
        public async Task A_prefetched_film_still_checks_other_services_when_opened()
        {
            var w = CatalogueTests.Build();
            var film = new CatalogueTitle("alien-card", TitleKind.Film, "Alien", 1979, null, null,
                new[] { new TitleSource("BBC iPlayer", "bbc-alien", PlayVia.Mpv, "bbc") });
            await w.Shows.PrefetchAsync(film, CancellationToken.None);
            Assert.Equal(0, w.Jellyfin.SearchCalls);
            var details = await w.Shows.DetailsAsync(film);
            Assert.Equal("On Jellyfin · also on BBC iPlayer", details.Summary);
            Assert.Equal(0, w.IPlayer.SearchCalls);
            var inside = await w.Shows.DetailsAsync(film with { PreferService = "BBC iPlayer" });
            Assert.Equal("On BBC iPlayer · also on Jellyfin", inside.Summary);
            Assert.Equal(1, w.Jellyfin.SearchCalls);
        }

        [Fact]
        public async Task A_single_service_series_can_gain_seasons_from_other_providers()
        {
            var (_, shows, title, _, _) = await Setup();
            var partial = title with { Sources = title.Sources.Where(s => s.Service == "BBC iPlayer").ToList() };
            var details = await shows.DetailsAsync(partial);
            Assert.Contains(details.Title.Sources, s => s.Service == "BBC iPlayer");
            Assert.Contains(details.Seasons, s => s.Service == "Jellyfin" && s.Number == 1);
        }

        [Fact]
        public async Task A_failed_alternative_does_not_lose_the_original_or_prevent_a_retry()
        {
            var w = CatalogueTests.Build();
            var film = new CatalogueTitle("alien-card", TitleKind.Film, "Alien", 1979, null, null,
                new[] { new TitleSource("BBC iPlayer", "bbc-alien", PlayVia.Mpv, "bbc") });
            w.Jellyfin.ThrowSearch = true;
            Assert.Equal("On BBC iPlayer", (await w.Shows.DetailsAsync(film)).Summary);
            w.Jellyfin.ThrowSearch = false;
            Assert.Equal("On Jellyfin · also on BBC iPlayer", (await w.Shows.DetailsAsync(film)).Summary);
        }

        [Fact]
        public async Task Alternatives_exclude_other_releases_and_YouTube_uploads()
        {
            var youtube = new CatalogueTests.Library("YouTube");
            youtube.Items.Add(CatalogueTests.Item("upload", "Alien", "YouTube", details: "2024"));
            var w = CatalogueTests.Build(youtube);
            var film = new CatalogueTitle("another-alien", TitleKind.Film, "Alien", 2024, null, null,
                new[] { new TitleSource("BBC iPlayer", "bbc-alien", PlayVia.Mpv, "bbc") });
            Assert.Equal("On BBC iPlayer", (await w.Shows.DetailsAsync(film)).Summary);
            Assert.Equal(0, youtube.SearchCalls);
        }

        [Fact]
        public void Availability_stays_fresh_for_half_an_hour()
        {
            Assert.Equal(TimeSpan.FromMinutes(30), ShowData.AvailabilityFresh);
        }

        [Fact]
        public async Task Opening_a_page_rechecks_what_is_over_a_minute_old_behind_what_it_shows()
        {
            var (w, shows, title, clock, refreshes) = await Setup();
            await shows.DetailsAsync(title, fresh: true);

            clock.Now += TimeSpan.FromSeconds(30);
            await shows.RevalidateAsync(title);
            Assert.Empty(refreshes);                        // just learnt: nothing to recheck

            clock.Now += ShowData.RevalidateAfter;
            var status = w.Seerr.StatusCalls; var children = w.Jellyfin.ChildrenCalls + w.IPlayer.ChildrenCalls;
            await shows.RevalidateAsync(title);
            Assert.Equal(status, w.Seerr.StatusCalls);      // still fresh: nothing asked while the page waits...
            Assert.Equal(children, w.Jellyfin.ChildrenCalls + w.IPlayer.ChildrenCalls);
            Assert.Contains(refreshes, r => r.Key.StartsWith("tv:"));        // ...but Seerr's status
            Assert.Contains(refreshes, r => r.Key.StartsWith("Jellyfin|")); // and the library's seasons are asked again behind it

            refreshes.Clear();
            await shows.DetailsAsync(title with { Key = "another page" }); // an ordinary ask of a fresh answer rechecks nothing
            Assert.Empty(refreshes);
        }

        [Fact]
        public async Task A_second_page_within_60_seconds_asks_nobody()
        {
            var (w, shows, title, clock, _) = await Setup();
            await shows.DetailsAsync(title, fresh: true);
            var status = w.Seerr.StatusCalls; var children = w.Jellyfin.ChildrenCalls + w.IPlayer.ChildrenCalls;
            Assert.True(status > 0 && children > 0);

            // Another page for the same title (its own page-cache entry) 30 s on: availability is shared and still fresh.
            clock.Now += TimeSpan.FromSeconds(30);
            await shows.DetailsAsync(title with { Key = "again" }, fresh: false);
            Assert.Equal(status, w.Seerr.StatusCalls);
            Assert.Equal(children, w.Jellyfin.ChildrenCalls + w.IPlayer.ChildrenCalls);
        }

        [Fact]
        public async Task A_stale_answer_is_served_at_once_and_refreshed_through_the_sink()
        {
            var (w, shows, title, clock, refreshes) = await Setup();
            await shows.LibrarySeasonsAsync(title);
            var calls = w.Jellyfin.ChildrenCalls + w.IPlayer.ChildrenCalls;

            clock.Now += ShowData.AvailabilityFresh + TimeSpan.FromSeconds(1);
            w.Jellyfin.HangChildren = true; w.IPlayer.HangChildren = true;
            var task = shows.LibrarySeasonsAsync(title);
            Assert.Same(task, await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(2))));
            var seasons = await task;
            Assert.Contains(seasons, s => s.Number == 1 && s.Episodes.Count == 2);
            Assert.Equal(calls, w.Jellyfin.ChildrenCalls + w.IPlayer.ChildrenCalls); // the refresh hasn't run: only requested
            Assert.NotEmpty(refreshes);

            // Asked again before the refresh ran: still one in flight per key.
            var n = refreshes.Count;
            await shows.LibrarySeasonsAsync(title);
            Assert.Equal(n, refreshes.Count);
        }

        [Fact]
        public async Task A_stale_answer_is_refreshed_in_the_background_when_there_is_no_sink()
        {
            var (w, shows, title, clock, _) = await Setup();
            shows.RefreshSink = null;
            await shows.LibrarySeasonsAsync(title);
            clock.Now += ShowData.AvailabilityFresh + TimeSpan.FromSeconds(1);
            w.Jellyfin.Children["simp-s2"].Add(CatalogueTests.Item("s2e2", "Another"));
            await shows.LibrarySeasonsAsync(title); // stale: old value now, refresh behind it

            for (var i = 0; i < 100; i++)
            {
                var s = await shows.LibrarySeasonsAsync(title);
                if (s.First(x => x.Number == 2).Episodes.Count == 2) return;
                await Task.Delay(50);
            }
            Assert.Fail("the background refresh never landed");
        }

        [Fact]
        public async Task A_timed_out_listing_is_not_kept()
        {
            var (w, shows, title, _, _) = await Setup();
            w.Jellyfin.HangChildren = true; w.IPlayer.HangChildren = true;
            var empty = await shows.LibrarySeasonsAsync(title);
            Assert.Empty(empty);
            var calls = w.Jellyfin.ChildrenCalls;

            w.Jellyfin.HangChildren = false; w.IPlayer.HangChildren = false;
            var again = await shows.LibrarySeasonsAsync(title);
            Assert.True(w.Jellyfin.ChildrenCalls > calls);
            Assert.NotEmpty(again);
        }

        [Fact]
        public async Task A_timed_out_status_is_not_kept()
        {
            var (w, shows, title, _, _) = await Setup();
            w.Seerr.HangStatus = true;
            await shows.DetailsAsync(title, fresh: true);
            var calls = w.Seerr.StatusCalls;

            w.Seerr.HangStatus = false;
            await shows.DetailsAsync(title with { Key = "again" }, fresh: false);
            Assert.True(w.Seerr.StatusCalls > calls);
        }

        [Fact]
        public async Task Fresh_true_bypasses_the_availability_cache()
        {
            var (w, shows, title, _, _) = await Setup();
            await shows.LibrarySeasonsAsync(title);
            var calls = w.Jellyfin.ChildrenCalls;
            await shows.LibrarySeasonsAsync(title); // served from the cache
            Assert.Equal(calls, w.Jellyfin.ChildrenCalls);
            await shows.LibrarySeasonsAsync(title, fresh: true);
            Assert.True(w.Jellyfin.ChildrenCalls > calls);
        }

        [Fact]
        public async Task Forget_clears_the_availability_cache()
        {
            var (w, shows, title, _, _) = await Setup();
            await shows.LibrarySeasonsAsync(title);
            var calls = w.Jellyfin.ChildrenCalls;
            shows.Forget();
            await shows.LibrarySeasonsAsync(title);
            Assert.True(w.Jellyfin.ChildrenCalls > calls);
        }

        private static async Task RunAll(List<(string Key, Func<CancellationToken, Task> Work)> refreshes, CancellationToken ct = default)
        {
            (string Key, Func<CancellationToken, Task> Work)[] taken;
            lock (refreshes) { taken = refreshes.ToArray(); refreshes.Clear(); }
            foreach (var r in taken) await r.Work(ct);
        }

        [Fact]
        public async Task A_sink_that_never_runs_the_work_is_asked_again_after_two_minutes()
        {
            var (_, shows, title, clock, refreshes) = await Setup();
            await shows.LibrarySeasonsAsync(title);
            clock.Now += ShowData.AvailabilityFresh + TimeSpan.FromSeconds(1);
            await shows.LibrarySeasonsAsync(title);
            var first = refreshes.Count;
            Assert.True(first > 0);

            clock.Now += TimeSpan.FromSeconds(100); // under 2 minutes since the request: still one per key
            await shows.LibrarySeasonsAsync(title);
            Assert.Equal(first, refreshes.Count);

            clock.Now += TimeSpan.FromSeconds(30); // over 2 minutes: the lost refresh is given up on
            await shows.LibrarySeasonsAsync(title);
            Assert.Equal(first * 2, refreshes.Count);
        }

        [Fact]
        public async Task A_hung_refresh_of_seasons_leaves_the_old_answer()
        {
            var (w, shows, title, clock, refreshes) = await Setup();
            var before = await shows.LibrarySeasonsAsync(title);
            clock.Now += ShowData.AvailabilityFresh + TimeSpan.FromSeconds(1);
            await shows.LibrarySeasonsAsync(title);
            w.Jellyfin.HangChildren = true; w.IPlayer.HangChildren = true;
            await RunAll(refreshes); // times out after 200 ms

            var after = await shows.LibrarySeasonsAsync(title);
            Assert.Equal(before.Select(x => (x.Number, x.Episodes.Count)), after.Select(x => (x.Number, x.Episodes.Count)));
            Assert.NotEmpty(refreshes); // still stale: asks for another refresh
        }

        [Fact]
        public async Task A_hung_refresh_of_status_leaves_the_old_answer()
        {
            var (w, shows, title, clock, refreshes) = await Setup();
            var before = await shows.DetailsAsync(title, fresh: true);
            clock.Now += ShowData.AvailabilityFresh + TimeSpan.FromSeconds(1);
            await shows.DetailsAsync(title with { Key = "again" });
            w.Seerr.HangStatus = true;
            await RunAll(refreshes);

            var after = await shows.DetailsAsync(title with { Key = "third" });
            Assert.Equal(before.Seasons.Select(x => (x.Number, x.State)), after.Seasons.Select(x => (x.Number, x.State)));
        }

        [Fact]
        public async Task A_refresh_that_succeeds_replaces_the_answer_and_makes_it_fresh()
        {
            var (w, shows, title, clock, refreshes) = await Setup();
            await shows.LibrarySeasonsAsync(title);
            clock.Now += ShowData.AvailabilityFresh + TimeSpan.FromSeconds(1);
            await shows.LibrarySeasonsAsync(title);
            w.Jellyfin.Children["simp-s2"].Add(CatalogueTests.Item("s2e2", "Another"));
            await RunAll(refreshes);

            var calls = w.Jellyfin.ChildrenCalls + w.IPlayer.ChildrenCalls;
            var after = await shows.LibrarySeasonsAsync(title);
            Assert.Equal(2, after.First(x => x.Number == 2).Episodes.Count);
            Assert.Equal(calls, w.Jellyfin.ChildrenCalls + w.IPlayer.ChildrenCalls);
            Assert.Empty(refreshes);
        }

        [Fact]
        public async Task A_refresh_that_throws_leaves_the_answer_and_frees_the_key()
        {
            var (w, shows, title, clock, refreshes) = await Setup();
            var before = await shows.DetailsAsync(title, fresh: true);
            clock.Now += ShowData.AvailabilityFresh + TimeSpan.FromSeconds(1);
            await shows.DetailsAsync(title with { Key = "again" });
            w.Seerr.HangStatus = true;
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel(); // a hung call under a cancelled token rethrows the cancellation: the refresh faults
            await RunAll(refreshes, cancelled.Token);

            var after = await shows.DetailsAsync(title with { Key = "third" });
            Assert.Equal(before.Seasons.Select(x => (x.Number, x.State)), after.Seasons.Select(x => (x.Number, x.State)));
            Assert.Contains(refreshes, r => r.Key.StartsWith("tv:", StringComparison.Ordinal)); // the key was freed: a new stale hit asks again
        }
    }
}
