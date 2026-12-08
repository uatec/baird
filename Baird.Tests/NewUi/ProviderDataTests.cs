using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Baird.Models;
using Baird.NewUi.Adapters;
using Baird.NewUi.Model;
using Baird.NewUi.Theme;
using Baird.Services;
using Xunit;

namespace Baird.Tests.NewUi
{
    public class ProviderDataTests
    {
        private static readonly Provider Netflix = Providers.ByKey("netflix")!;
        private static readonly Provider Disney = Providers.ByKey("disney")!;
        private static readonly DateTimeOffset Now = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);

        private static JellyseerrSearchResult R(int id, string type, string title) => new() { Id = id, MediaType = type, Title = title, PosterPath = "/p.jpg", ReleaseDate = "2020-01-01" };

        private sealed class Fake : IJellyseerrService
        {
            public ConcurrentBag<(int Provider, string Type, string Sort, int? Genre, string? Cutoff)> Asked = new();
            public int Calls, DiscoverCalls, InFlight, MaxInFlight;
            public bool Throw;
            /// <summary>A genre with neither films nor series (how Seerr's refused or timed-out discover call looks).</summary>
            public int? EmptyGenre;
            /// <summary>Each call's wait; a cancelled wait answers empty, as Seerr's discover swallows cancellation.</summary>
            public int DelayMs = 20;
            public Task<IEnumerable<JellyseerrSearchResult>> SearchAsync(string q, int p, CancellationToken ct = default) => Task.FromResult(Enumerable.Empty<JellyseerrSearchResult>());
            public Task<IEnumerable<JellyseerrSearchResult>> GetTrendingAsync(int p, CancellationToken ct = default) => Task.FromResult(Enumerable.Empty<JellyseerrSearchResult>());
            public Task<JellyseerrRequestResponse> CreateRequestAsync(int id, string t, CancellationToken ct = default) => Task.FromResult(new JellyseerrRequestResponse());
            public Task<IEnumerable<JellyseerrRequest>> GetRequestsAsync(CancellationToken ct = default) => Task.FromResult(Enumerable.Empty<JellyseerrRequest>());
            public Task<IEnumerable<JellyseerrSearchResult>> GetProviderTrendingAsync(int providerId, string mediaType, CancellationToken ct = default) =>
                Ask(providerId, mediaType, "popularity.desc", null, null, false, ct);
            public Task<IEnumerable<JellyseerrSearchResult>> GetProviderDiscoverAsync(int providerId, string mediaType, string sortBy, int? genreId, string? releasedOnOrBefore, CancellationToken ct = default) =>
                Ask(providerId, mediaType, sortBy, genreId, releasedOnOrBefore, true, ct);
            private async Task<IEnumerable<JellyseerrSearchResult>> Ask(int providerId, string mediaType, string sortBy, int? genreId, string? releasedOnOrBefore, bool counted, CancellationToken ct)
            {
                Interlocked.Increment(ref Calls);
                Asked.Add((providerId, mediaType, sortBy, genreId, releasedOnOrBefore));
                if (counted) Interlocked.Increment(ref DiscoverCalls);
                var n = counted ? Interlocked.Increment(ref InFlight) : 0;
                int seen; while ((seen = MaxInFlight) < n && Interlocked.CompareExchange(ref MaxInFlight, n, seen) != seen) { }
                try { await Task.Delay(DelayMs, ct); }
                catch (OperationCanceledException) { return Array.Empty<JellyseerrSearchResult>(); }
                finally { if (counted) Interlocked.Decrement(ref InFlight); }
                if (Throw) throw new InvalidOperationException("down");
                if (genreId != null && genreId == EmptyGenre) return Array.Empty<JellyseerrSearchResult>();
                return mediaType == "movie" ? new[] { R(1, "movie", "Alien") } : new[] { R(2, "tv", "Andor") };
            }
        }

        private static (SeerrProviderSource Source, Fake Seerr) Seerr()
        {
            var fake = new Fake();
            var home = new HomeData(null!, null!, fake);
            return (new SeerrProviderSource(home, fake, () => Now), fake);
        }

        private sealed class Row(params (string Title, int Cards)[] rows) : IProviderRowSource
        {
            public Task<IReadOnlyList<ProviderRow>> RowsAsync(Provider p, CancellationToken ct) =>
                Task.FromResult<IReadOnlyList<ProviderRow>>(rows.Select(r => new ProviderRow(r.Title, Enumerable.Range(0, r.Cards).Select(i => Card($"{r.Title}{i}")).ToList(), ProviderRowKind.Genre)).ToList());
        }
        private sealed class Hangs : IProviderRowSource
        {
            public Task<IReadOnlyList<ProviderRow>> RowsAsync(Provider p, CancellationToken ct) => Task.Delay(Timeout.Infinite, CancellationToken.None).ContinueWith<IReadOnlyList<ProviderRow>>(_ => Array.Empty<ProviderRow>());
        }
        private sealed class Throws : IProviderRowSource
        {
            public Task<IReadOnlyList<ProviderRow>> RowsAsync(Provider p, CancellationToken ct) => throw new InvalidOperationException("boom");
        }
        private static HomeCard Card(string id) => new(CardKind.Film, id, id, null, null, null, null, "Seerr", PlayVia.None);

        [Fact]
        public async Task Continue_watching_keeps_only_this_providers_items()
        {
            var (home, history, _, _) = HomeDataTests.Build();
            history.Items.Add(new HistoryItem { Id = "nf1", LastPosition = TimeSpan.FromMinutes(10), Duration = TimeSpan.FromMinutes(50), LastWatched = DateTime.Now });
            var source = new ContinueWatchingSource(home);
            var row = Assert.Single(await source.RowsAsync(Netflix, default));
            Assert.Equal("Continue watching", row.Title);
            Assert.Equal(ProviderRowKind.ContinueWatching, row.Kind);
            Assert.Equal(new[] { "nf1" }, row.Cards.Select(c => c.Id));
            Assert.Empty(await source.RowsAsync(Disney, default));
        }

        [Fact]
        public async Task Seerr_rows_come_in_order_trending_new_then_genres()
        {
            var (s, _) = Seerr();
            var rows = await s.RowsAsync(Netflix, default);
            Assert.Equal(new[] { "Trending on Netflix", "New on Netflix", "Comedy", "Drama", "Crime", "Documentaries", "Kids & family", "Action & adventure" }, rows.Select(r => r.Title));
            Assert.Equal(new[] { ProviderRowKind.Trending, ProviderRowKind.New }.Concat(Enumerable.Repeat(ProviderRowKind.Genre, 6)), rows.Select(r => r.Kind));
        }

        [Fact]
        public async Task Seerr_cards_carry_no_badge()
        {
            var (s, _) = Seerr();
            var cards = (await s.RowsAsync(Netflix, default)).SelectMany(r => r.Cards).ToList();
            Assert.NotEmpty(cards);
            Assert.All(cards, c => { Assert.Null(c.Badge); Assert.Equal("Seerr", c.Source); });
        }

        [Fact]
        public async Task New_rows_sort_by_release_date_up_to_today()
        {
            var (s, f) = Seerr();
            await s.RowsAsync(Netflix, default);
            Assert.Contains(f.Asked, a => a.Type == "movie" && a.Sort == "primary_release_date.desc" && a.Cutoff == "2026-12-08" && a.Genre == null);
            Assert.Contains(f.Asked, a => a.Type == "tv" && a.Sort == "first_air_date.desc" && a.Cutoff == "2026-12-08" && a.Genre == null);
        }

        [Fact]
        public async Task Genre_rows_use_the_tv_genre_id_for_tv()
        {
            var (s, f) = Seerr();
            await s.RowsAsync(Netflix, default);
            Assert.Contains(f.Asked, a => a.Type == "movie" && a.Genre == 10751);
            Assert.Contains(f.Asked, a => a.Type == "tv" && a.Genre == 10762);
            Assert.Contains(f.Asked, a => a.Type == "tv" && a.Genre == 10759);
        }

        [Fact]
        public async Task No_seerr_means_no_seerr_rows()
        {
            var home = new HomeData(null!, null!, null);
            Assert.Empty(await new SeerrProviderSource(home, null, () => Now).RowsAsync(Netflix, default));
        }

        [Fact]
        public async Task Second_load_within_cache_lifetime_does_not_ask_seerr_again()
        {
            var (s, f) = Seerr();
            await s.RowsAsync(Netflix, default);
            var first = f.Calls;
            Assert.True(first > 0);
            await s.RowsAsync(Netflix, default);
            Assert.Equal(first, f.Calls);
        }

        [Fact]
        public async Task A_failed_load_is_retried_after_the_retry_wait_not_the_full_lifetime()
        {
            var fake = new Fake { Throw = true };
            var home = new HomeData(null!, null!, fake) { ServiceRetryLifetime = TimeSpan.Zero };
            var s = new SeerrProviderSource(home, fake, () => Now);
            await s.RowsAsync(Netflix, default);
            var first = fake.Calls;
            await s.RowsAsync(Netflix, default);
            Assert.True(fake.Calls > first);
        }

        [Fact]
        public async Task A_row_with_neither_films_nor_series_is_retried_after_the_retry_wait()
        {
            // Seerr's discover answers empty (not an error) when it fails: a whole row empty is read as a failure.
            var fake = new Fake { EmptyGenre = 35 };
            var home = new HomeData(null!, null!, fake) { ServiceRetryLifetime = TimeSpan.Zero };
            var s = new SeerrProviderSource(home, fake, () => Now);
            var rows = await s.RowsAsync(Netflix, default);
            Assert.Empty(rows.Single(r => r.Title == "Comedy").Cards);
            var first = fake.DiscoverCalls;
            await s.RowsAsync(Netflix, default);
            Assert.True(fake.DiscoverCalls > first, "an empty row was kept for the full lifetime");

            // Every row found something: kept for the full lifetime, even with the retry wait at nothing.
            var full = new Fake();
            var fullHome = new HomeData(null!, null!, full) { ServiceRetryLifetime = TimeSpan.Zero };
            var kept = new SeerrProviderSource(fullHome, full, () => Now);
            await kept.RowsAsync(Netflix, default);
            var asked = full.DiscoverCalls;
            await kept.RowsAsync(Netflix, default);
            Assert.Equal(asked, full.DiscoverCalls);
        }

        [Fact]
        public async Task A_load_that_runs_out_of_time_is_not_kept()
        {
            // The calls swallow the cancellation and answer empty (as JellyseerrService does); the retry wait is its full 2 minutes,
            // so only a load that wasn't kept at all is asked again.
            var fake = new Fake { DelayMs = 200 };
            var home = new HomeData(null!, null!, fake);
            var s = new SeerrProviderSource(home, fake, () => Now) { LoadTimeout = TimeSpan.FromMilliseconds(50) };
            await s.RowsAsync(Netflix, default);
            var first = fake.DiscoverCalls;
            Assert.True(first > 0);
            await s.RowsAsync(Netflix, default);
            Assert.True(fake.DiscoverCalls > first, "a timed-out load was cached");
        }

        [Fact]
        public async Task Two_loads_at_once_share_one_set_of_calls()
        {
            var (s, f) = Seerr();
            var a = s.RowsAsync(Netflix, default);
            var b = s.RowsAsync(Netflix, default);
            var rows = await Task.WhenAll(a, b);
            Assert.Equal(14, f.DiscoverCalls); // seven rows, a film call and a series call each: once, not twice
            Assert.Equal(rows[0].Select(r => r.Title), rows[1].Select(r => r.Title));
            Assert.Equal(8, rows[1].Count);
        }

        [Fact]
        public async Task A_page_giving_up_does_not_cancel_the_load_another_joined()
        {
            var (s, f) = Seerr();
            using var gaveUp = new CancellationTokenSource();
            var first = s.RowsAsync(Netflix, gaveUp.Token);
            var second = s.RowsAsync(Netflix, default);
            gaveUp.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
            var rows = await second;
            Assert.All(rows, r => Assert.NotEmpty(r.Cards));
            Assert.Equal(14, f.DiscoverCalls);
        }

        [Fact]
        public async Task Each_source_s_rows_are_told_as_it_finishes_in_source_order()
        {
            var slow = new TaskCompletionSource();
            var data = new ProviderData(new IProviderRowSource[] { new After(slow.Task, ("Trending", 2)), new Row(("Continue watching", 1)), new Row(("Empty", 0)) });
            var told = new List<string[]>();
            var load = data.RowsAsync(Netflix, default, rows => { lock (told) told.Add(rows.Select(r => r.Title).ToArray()); });
            var until = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < until) { lock (told) if (told.Count >= 2) break; await Task.Delay(10); }
            lock (told)
            {
                Assert.Contains(told, t => t.SequenceEqual(new[] { "Continue watching" })); // the quick rows, without waiting
                Assert.All(told, t => Assert.DoesNotContain("Trending", t));
            }
            Assert.False(load.IsCompleted);
            slow.SetResult();
            var final = await load;
            Assert.Equal(new[] { "Trending", "Continue watching" }, final.Select(r => r.Title)); // source order, not arrival order
            Assert.Equal(new[] { "Trending", "Continue watching" }, told[^1]);
        }

        private sealed class After(Task wait, params (string Title, int Cards)[] rows) : IProviderRowSource
        {
            public async Task<IReadOnlyList<ProviderRow>> RowsAsync(Provider p, CancellationToken ct)
            {
                await wait;
                return await new Row(rows).RowsAsync(p, ct);
            }
        }

        [Fact]
        public async Task At_most_four_of_the_sources_own_discover_calls_are_in_flight()
        {
            var (s, f) = Seerr();
            await s.RowsAsync(Netflix, default);
            Assert.InRange(f.MaxInFlight, 1, 4);
        }

        [Fact]
        public async Task A_hanging_source_does_not_hold_up_the_others()
        {
            var data = new ProviderData(new IProviderRowSource[] { new Hangs(), new Row(("Good", 1)) }) { SourceTimeout = TimeSpan.FromMilliseconds(200) };
            var rows = await data.RowsAsync(Netflix);
            Assert.Equal(new[] { "Good" }, rows.Select(r => r.Title));
        }

        [Fact]
        public async Task A_throwing_source_is_left_out()
        {
            var data = new ProviderData(new IProviderRowSource[] { new Throws(), new Row(("Good", 1)) });
            Assert.Equal(new[] { "Good" }, (await data.RowsAsync(Netflix)).Select(r => r.Title));
        }

        [Fact]
        public async Task Duplicate_row_titles_keep_the_first_and_empty_rows_go()
        {
            var data = new ProviderData(new IProviderRowSource[] { new Row(("Comedy", 2), ("Empty", 0)), new Row(("comedy", 3), ("Drama", 1)) });
            var rows = await data.RowsAsync(Netflix);
            Assert.Equal(new[] { "Comedy", "Drama" }, rows.Select(r => r.Title));
            Assert.Equal(2, rows[0].Cards.Count);
        }
    }
}
