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
            public ConcurrentBag<(int Provider, string Type, string Sort, int? Genre, string? Cutoff, int? Company)> Asked = new();
            /// <summary>How many series each call finds (one, "Andor", unless set).</summary>
            public int Series = 1;
            public int Calls, DiscoverCalls, TrendingCalls, InFlight, MaxInFlight;
            public bool Throw;
            /// <summary>A genre with neither films nor series (how Seerr's refused or timed-out discover call looks).</summary>
            public int? EmptyGenre;
            /// <summary>Each call's wait; a cancelled wait answers empty, as Seerr's discover swallows cancellation.</summary>
            public int DelayMs = 20;
            public Task<IEnumerable<JellyseerrSearchResult>> SearchAsync(string q, int p, CancellationToken ct = default) => Task.FromResult(Enumerable.Empty<JellyseerrSearchResult>());
            public Task<IEnumerable<JellyseerrSearchResult>> GetTrendingAsync(int p, CancellationToken ct = default) => Task.FromResult(Enumerable.Empty<JellyseerrSearchResult>());
            public Task<JellyseerrRequestResponse> CreateRequestAsync(int id, string t, CancellationToken ct = default) => Task.FromResult(new JellyseerrRequestResponse());
            public Task<IEnumerable<JellyseerrRequest>> GetRequestsAsync(CancellationToken ct = default) => Task.FromResult(Enumerable.Empty<JellyseerrRequest>());
            public Task<IEnumerable<JellyseerrSearchResult>> GetProviderTrendingAsync(int providerId, string mediaType, CancellationToken ct = default)
            {
                Interlocked.Increment(ref TrendingCalls);
                return Ask(providerId, mediaType, "popularity.desc", null, null, null, false, ct);
            }
            public Task<IEnumerable<JellyseerrSearchResult>> GetProviderDiscoverAsync(int providerId, string mediaType, string sortBy, int? genreId, string? releasedOnOrBefore, int? companyId = null, CancellationToken ct = default) =>
                Ask(providerId, mediaType, sortBy, genreId, releasedOnOrBefore, companyId, true, ct);
            private async Task<IEnumerable<JellyseerrSearchResult>> Ask(int providerId, string mediaType, string sortBy, int? genreId, string? releasedOnOrBefore, int? companyId, bool counted, CancellationToken ct)
            {
                Interlocked.Increment(ref Calls);
                Asked.Add((providerId, mediaType, sortBy, genreId, releasedOnOrBefore, companyId));
                if (counted) Interlocked.Increment(ref DiscoverCalls);
                var n = counted ? Interlocked.Increment(ref InFlight) : 0;
                int seen; while ((seen = MaxInFlight) < n && Interlocked.CompareExchange(ref MaxInFlight, n, seen) != seen) { }
                try { await Task.Delay(DelayMs, ct); }
                catch (OperationCanceledException) { return Array.Empty<JellyseerrSearchResult>(); }
                finally { if (counted) Interlocked.Decrement(ref InFlight); }
                if (Throw) throw new InvalidOperationException("down");
                if (genreId != null && genreId == EmptyGenre) return Array.Empty<JellyseerrSearchResult>();
                return mediaType == "movie" ? new[] { R(1, "movie", "Alien") } : Series == 1 ? new[] { R(2, "tv", "Andor") } : Enumerable.Range(1, Series).Select(i => R(100 + i, "tv", $"Show {i}")).ToArray();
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

        private static readonly Provider Prime = Providers.ByKey("prime")!;
        private static readonly Provider IPlayer = Providers.ByKey("iplayer")!;
        private static readonly Provider Itvx = Providers.ByKey("itvx")!;
        private static readonly Provider Channel4 = Providers.ByKey("channel4")!;

        [Fact]
        public async Task Netflix_top10_is_the_first_ten_trending_series()
        {
            var fake = new Fake { Series = 12 };
            var home = new HomeData(null!, null!, fake);
            var row = Assert.Single(await new Top10Source(home).RowsAsync(Netflix, default));
            Assert.Equal(ProviderRowKind.Top10, row.Kind);
            Assert.Equal(Enumerable.Range(1, 10).Select(i => $"tmdb:tv:{100 + i}"), row.Cards.Select(c => c.Id)); // rank order
            Assert.Contains(fake.Asked, a => a.Provider == Netflix.TmdbId && a.Type == "tv");
            Assert.Equal(2, fake.TrendingCalls); // HomeData's trending pair (its films go to the trending row), asked once
            Assert.Empty(await new Top10Source(home).RowsAsync(Disney, default)); // only Netflix and Prime have one
            var prime = Assert.Single(await new Top10Source(home).RowsAsync(Prime, default));
            Assert.Equal(10, prime.Cards.Count);
            Assert.Contains(prime.Cards, c => c.Kind == CardKind.Film); // Prime's is films and series
        }

        [Fact]
        public async Task Netflix_top10_shares_the_trending_call_with_the_trending_row()
        {
            var fake = new Fake { Series = 12 };
            var home = new HomeData(null!, null!, fake);
            var data = new ProviderData(new IProviderRowSource[] { new SeerrProviderSource(home, fake, () => Now), new Top10Source(home) });
            var rows = await data.RowsAsync(Netflix);
            Assert.Contains(rows, r => r.Kind == ProviderRowKind.Top10 && r.Cards.Count == 10);
            Assert.Equal(2, fake.TrendingCalls); // a film call and a series call, shared by the Top 10 and the trending row
            await new Top10Source(home).RowsAsync(Netflix, default); // and again from the cache
            Assert.Equal(2, fake.TrendingCalls); // one film call, one series call, for both rows and both asks
        }

        [Fact]
        public async Task Prime_trending_goes_on_after_its_top10()
        {
            var fake = new Fake { Series = 12 };
            var home = new HomeData(null!, null!, fake);
            var data = new ProviderData(new IProviderRowSource[] { new SeerrProviderSource(home, fake, () => Now), new Top10Source(home) });
            var rows = await data.RowsAsync(Prime);
            var top = rows.Single(r => r.Kind == ProviderRowKind.Top10);
            var trending = rows.Single(r => r.Kind == ProviderRowKind.Trending);
            var all = await home.ServiceTrendingAsync(Prime.TmdbId);
            Assert.Equal(all.Take(10).Select(c => c.Id), top.Cards.Select(c => c.Id));
            Assert.Equal(all.Skip(10).Select(c => c.Id), trending.Cards.Select(c => c.Id)); // from the eleventh

            // Netflix's Top 10 (its series) isn't the start of its trending row: that row is whole
            var netflix = await data.RowsAsync(Netflix);
            Assert.Equal((await home.ServiceTrendingAsync(Netflix.TmdbId)).Select(c => c.Id), netflix.Single(r => r.Kind == ProviderRowKind.Trending).Cards.Select(c => c.Id));
        }

        [Fact]
        public async Task Without_a_top10_prime_trending_is_whole()
        {
            var fake = new Fake { Series = 12 };
            var home = new HomeData(null!, null!, fake);
            var rows = await new ProviderData(new IProviderRowSource[] { new SeerrProviderSource(home, fake, () => Now) }).RowsAsync(Prime);
            Assert.Equal((await home.ServiceTrendingAsync(Prime.TmdbId)).Count, rows.Single(r => r.Kind == ProviderRowKind.Trending).Cards.Count);
        }

        /// <summary>The mock guide, recording which channels it was asked about.</summary>
        private sealed class AskedEpg : IEpgService
        {
            private readonly Baird.Tests.Mocks.MockEpgService _inner = new();
            public readonly ConcurrentBag<string> Asked = new();
            public Task<string?> GetCurrentProgrammeNameAsync(string id) { Asked.Add(id); return _inner.GetCurrentProgrammeNameAsync(id); }
            public Task<EpgProgram?> GetCurrentProgrammeAsync(string id) { Asked.Add(id); return _inner.GetCurrentProgrammeAsync(id); }
            public Task<IReadOnlyList<EpgProgram>> GetChannelScheduleAsync(string id, int limit = 20) { Asked.Add(id); return _inner.GetChannelScheduleAsync(id, limit); }
            public Task<IReadOnlyDictionary<string, IReadOnlyList<EpgProgram>>> GetBulkScheduleAsync(IEnumerable<string> ids, int limit = 10, CancellationToken ct = default)
            {
                foreach (var id in ids) Asked.Add(id);
                return _inner.GetBulkScheduleAsync(ids, limit, ct);
            }
        }

        private static HomeData WithChannels(params string[] names) => WithChannels(new Baird.Tests.Mocks.MockEpgService(), names);

        private static HomeData WithChannels(IEpgService epg, params string[] names)
        {
            var items = names.Select((n, i) => new MediaItemData
            {
                Id = $"ch{i}",
                Name = n,
                IsLive = true,
                ChannelNumber = $"{i + 1}",
                StreamUrl = $"http://stream/ch{i}",
                Source = "TV",
                Type = MediaType.Video,
                Synopsis = "",
                Subtitle = "",
                Details = "",
                ImageUrl = "",
            }).ToList();
            var data = new DataService(new List<IMediaProvider> { new Baird.Tests.Mocks.MockMediaProvider("TV", items) }, new HomeDataTests.History(),
                new HomeDataTests.Watchlist(), new MediaItemCache(), new Baird.Tests.Mocks.MockMediaDataCache());
            return new HomeData(data, epg, null);
        }

        [Fact]
        public async Task Live_channels_match_the_providers_channels()
        {
            var source = new LiveChannelsSource(WithChannels("BBC One", "ITV1", "Channel 4", "Dave"));
            async Task<string[]> Names(Provider p) => (await source.RowsAsync(p, default)).SelectMany(r => r.Cards).Select(c => c.Channel!.Name).ToArray();
            Assert.Equal(new[] { "BBC One" }, await Names(IPlayer));
            Assert.Equal(new[] { "ITV1" }, await Names(Itvx));
            Assert.Equal(new[] { "Channel 4" }, await Names(Channel4));
            Assert.Empty(await Names(Netflix));
            var row = Assert.Single(await source.RowsAsync(IPlayer, default));
            Assert.Equal(ProviderRowKind.LiveChannels, row.Kind);
            Assert.All(row.Cards, c => Assert.Equal(CardKind.Channel, c.Kind));
        }

        [Fact]
        public async Task Only_the_provider_s_channels_are_looked_up_in_the_guide()
        {
            var epg = new AskedEpg();
            var source = new LiveChannelsSource(WithChannels(epg, "BBC One", "ITV1", "Channel 4", "Dave")); // ids ch0..ch3
            Assert.Single(await source.RowsAsync(IPlayer, default));
            Assert.Equal(new[] { "ch0" }, epg.Asked.Distinct());
        }

        [Fact]
        public async Task No_matching_channels_means_no_live_row()
        {
            var source = new LiveChannelsSource(WithChannels("Dave", "Sky News"));
            Assert.Empty(await source.RowsAsync(IPlayer, default));
            Assert.Empty(await source.RowsAsync(Channel4, default));
        }

        [Fact]
        public async Task Brand_tiles_are_disney_s_and_category_pills_iplayer_s()
        {
            var brands = Assert.Single(await new BrandTilesSource().RowsAsync(Disney, default));
            Assert.Equal(ProviderRowKind.BrandTiles, brands.Kind);
            Assert.Equal(new[] { "Disney", "Pixar", "Marvel", "Star Wars", "National Geographic", "Star" }, brands.Cards.Select(c => c.Label));
            Assert.All(brands.Cards, c => { Assert.Equal(CardKind.Brand, c.Kind); Assert.StartsWith("brand:", c.Id); Assert.NotNull(ProviderScope.Of(c)); });
            Assert.Empty(await new BrandTilesSource().RowsAsync(Netflix, default));

            var pills = Assert.Single(await new CategoryPillsSource().RowsAsync(IPlayer, default));
            Assert.Equal(ProviderRowKind.CategoryPills, pills.Kind);
            Assert.Equal(new[] { "Featured", "Drama", "Comedy", "Documentaries", "Films", "CBBC", "CBeebies" }, pills.Cards.Select(c => c.Label));
            Assert.All(pills.Cards, c => { Assert.Equal(CardKind.Category, c.Kind); Assert.StartsWith("category:", c.Id); });
            Assert.Null(ProviderScope.Of(pills.Cards[0])); // Featured is the unscoped page
            Assert.Equal(10751, ProviderScope.Of(pills.Cards.Single(c => c.Label == "CBeebies"))!.Genre);
            Assert.Empty(await new CategoryPillsSource().RowsAsync(Disney, default));
        }

        [Fact]
        public async Task Brand_scope_loads_films_and_series_for_that_company()
        {
            var (s, f) = Seerr();
            var data = new ProviderData(new IProviderRowSource[] { s, new Row(("Continue watching", 1)), new BrandTilesSource() });
            var rows = await data.RowsAsync(Disney, new ProviderScope("brand:test", null, 420, 2739));
            Assert.Equal(new[] { "Films", "Series" }, rows.Select(r => r.Title));
            Assert.Contains(f.Asked, a => a.Provider == Disney.TmdbId && a.Type == "movie" && a.Company == 420);
            Assert.Contains(f.Asked, a => a.Provider == Disney.TmdbId && a.Type == "tv" && a.Company == 2739);
            Assert.All(f.Asked, a => Assert.NotNull(a.Company)); // nothing unscoped asked for

            // A brand with films only has no Series row (not every Disney+ series).
            var (s2, f2) = Seerr();
            Assert.Equal(new[] { "Films" }, (await new ProviderData(new IProviderRowSource[] { s2 }).RowsAsync(Disney, new ProviderScope("brand:films", null, 3, null))).Select(r => r.Title));
            Assert.DoesNotContain(f2.Asked, a => a.Type == "tv");
        }

        [Fact]
        public async Task Category_scope_loads_that_genre_s_rows()
        {
            var (s, f) = Seerr();
            var rows = await s.RowsAsync(IPlayer, new ProviderScope("category:cbeebies", 10751, null, null), default);
            Assert.NotEmpty(rows);
            Assert.All(rows, r => Assert.NotEmpty(r.Cards));
            Assert.All(f.Asked, a => Assert.Equal(a.Type == "tv" ? 10762 : 10751, a.Genre));
        }

        [Fact]
        public async Task Scoped_loads_are_cached_separately()
        {
            var (s, f) = Seerr();
            var marvel = new ProviderScope("brand:marvel", null, 420, null);
            var pixar = new ProviderScope("brand:pixar", null, 3, null);
            await s.RowsAsync(Disney, default);
            var calls = f.Calls;
            await s.RowsAsync(Disney, marvel, default);
            Assert.True(f.Calls > calls, "the brand page was answered from the unscoped cache");
            calls = f.Calls;
            await s.RowsAsync(Disney, pixar, default);
            Assert.True(f.Calls > calls, "one brand was answered from another's cache");
            calls = f.Calls;
            await s.RowsAsync(Disney, marvel, default);
            await s.RowsAsync(Disney, default);
            Assert.Equal(calls, f.Calls);
        }

        [Fact]
        public async Task Without_seerr_signature_rows_that_need_it_are_left_out()
        {
            var home = new HomeData(null!, null!, null);
            Assert.Empty(await new Top10Source(home).RowsAsync(Netflix, default));
            Assert.Empty(await new Top10Source(home).RowsAsync(Prime, default));
            var data = new ProviderData(new IProviderRowSource[] { new SeerrProviderSource(home, null, () => Now), new Top10Source(home), new BrandTilesSource() });
            Assert.Equal(new[] { ProviderRowKind.BrandTiles }, (await data.RowsAsync(Disney)).Select(r => r.Kind)); // the local tiles still show
            Assert.Empty(await data.RowsAsync(Disney, new ProviderScope("brand:pixar", null, 3, null))); // the brand page shows its empty message
        }

        [Fact]
        public async Task Duplicate_row_titles_keep_the_first_and_empty_rows_go()
        {
            var data = new ProviderData(new IProviderRowSource[] { new Row(("Comedy", 2), ("Empty", 0)), new Row(("comedy", 3), ("Drama", 1)) });
            var rows = await data.RowsAsync(Netflix);
            Assert.Equal(new[] { "Comedy", "Drama" }, rows.Select(r => r.Title));
            Assert.Equal(2, rows[0].Cards.Count);
        }

        [Fact]
        public void Menu_scopes_are_keyed_by_their_target()
        {
            var series = ProviderScope.For(MenuTarget.Series, Netflix);
            Assert.Equal(("menu:series", "tv", MenuTarget.Series), (series.Key, series.MediaType, series.Kind));
            Assert.Equal("movie", ProviderScope.For(MenuTarget.Films, Netflix).MediaType);
            Assert.Equal(2739, ProviderScope.For(MenuTarget.Originals, Disney).TvCompany); // Disney+'s own network
            Assert.Null(ProviderScope.For(MenuTarget.Originals, Netflix).TvCompany);
            Assert.Equal(MenuTarget.Watchlist, ProviderScope.For(MenuTarget.Watchlist, Netflix).Kind);
        }

        [Fact]
        public async Task Series_scope_asks_only_for_tv()
        {
            var (s, f) = Seerr();
            var rows = await new ProviderData(new IProviderRowSource[] { s }).RowsAsync(Netflix, ProviderScope.For(MenuTarget.Series, Netflix));
            Assert.Equal(new[] { ProviderRowKind.Trending, ProviderRowKind.New }.Concat(Enumerable.Repeat(ProviderRowKind.Genre, 6)), rows.Select(r => r.Kind));
            Assert.NotEmpty(f.Asked);
            Assert.All(f.Asked, a => Assert.Equal("tv", a.Type));
            Assert.Contains(f.Asked, a => a.Genre == 10762); // the series genre, not the film one
            Assert.All(rows.SelectMany(r => r.Cards), c => Assert.NotEqual(CardKind.Film, c.Kind));

            var (films, ff) = Seerr();
            Assert.NotEmpty(await films.RowsAsync(Netflix, ProviderScope.For(MenuTarget.Films, Netflix), default));
            Assert.All(ff.Asked, a => Assert.Equal("movie", a.Type));
        }

        [Fact]
        public async Task Originals_scope_lists_the_provider_s_own_network()
        {
            var (s, f) = Seerr();
            var rows = await new ProviderData(new IProviderRowSource[] { s }).RowsAsync(Disney, ProviderScope.For(MenuTarget.Originals, Disney));
            Assert.Equal(new[] { "Originals" }, rows.Select(r => r.Title));
            Assert.All(f.Asked, a => Assert.Equal((Disney.TmdbId, "tv", (int?)2739), (a.Provider, a.Type, a.Company)));
        }

        private static ProviderData MenuData(HomeData home, IJellyseerrService? seerr) => new(new IProviderRowSource[]
        {
            new ContinueWatchingSource(home), new SeerrProviderSource(home, seerr, () => Now), new Top10Source(home), new LiveChannelsSource(home),
            new BrandTilesSource(), new CategoryPillsSource(), new WatchlistSource(home),
        });

        [Fact]
        public async Task Watchlist_scope_lists_only_that_services_titles()
        {
            var watchlist = new HomeDataTests.Watchlist(); // Casper (Jellyfin) is on it
            await watchlist.AddAsync("nf1");               // and Stranger Things (Netflix)
            var (home, _, _, _) = HomeDataTests.Build(watchlist: watchlist);
            var rows = await MenuData(home, new Fake()).RowsAsync(Netflix, ProviderScope.For(MenuTarget.Watchlist, Netflix));
            var row = Assert.Single(rows);
            Assert.Equal("My List", row.Title); // the menu's own word
            Assert.Equal(new[] { "nf1" }, row.Cards.Select(c => c.Id));

            await watchlist.RemoveAsync("nf1"); // not cached: it follows the watchlist
            Assert.Empty(await MenuData(home, new Fake()).RowsAsync(Netflix, ProviderScope.For(MenuTarget.Watchlist, Netflix)));
        }

        [Fact]
        public async Task Empty_watchlist_scope_has_no_rows()
        {
            var (home, _, _, _) = HomeDataTests.Build(); // only Casper (Jellyfin)
            Assert.Empty(await MenuData(home, new Fake()).RowsAsync(Disney, ProviderScope.For(MenuTarget.Watchlist, Disney)));
        }

        [Fact]
        public async Task Live_scope_gives_the_live_row()
        {
            var home = WithChannels("BBC One", "ITV1", "ITV2", "Channel 4");
            var rows = await MenuData(home, new Fake()).RowsAsync(Itvx, ProviderScope.For(MenuTarget.Live, Itvx));
            var row = Assert.Single(rows);
            Assert.Equal(ProviderRowKind.LiveChannels, row.Kind);
            Assert.Equal(new[] { "ITV1", "ITV2" }, row.Cards.Select(c => c.Channel!.Name));
        }

        [Fact]
        public async Task Categories_scope_starts_with_the_pills_for_itvx()
        {
            var fake = new Fake();
            var home = new HomeData(null!, null!, fake);
            var rows = await MenuData(home, fake).RowsAsync(Itvx, ProviderScope.For(MenuTarget.Categories, Itvx));
            Assert.Equal(ProviderRowKind.CategoryPills, rows[0].Kind);
            Assert.Equal(new[] { "Featured", "Drama", "Comedy", "Documentaries", "Films", "Kids" }, rows[0].Cards.Select(c => c.Label)); // no BBC brands
            var kids = ProviderScope.Of(rows[0].Cards.Single(c => c.Label == "Kids"))!;
            Assert.Equal(("category:kids", (int?)10751), (kids.Key, kids.Genre));
            Assert.Equal(new[] { "Trending on ITVX", "New on ITVX" }, rows.Skip(1).Take(2).Select(r => r.Title)); // then Featured: the space's own rows
            Assert.Empty(await new CategoryPillsSource().RowsAsync(Netflix, ProviderScope.For(MenuTarget.Categories, Netflix), default)); // no Categories in its menu

            var c4 = Assert.Single(await new CategoryPillsSource().RowsAsync(Channel4, ProviderScope.For(MenuTarget.Categories, Channel4), default));
            Assert.Contains(c4.Cards, c => c.Label == "Kids");
            Assert.DoesNotContain(c4.Cards, c => c.Label is "CBBC" or "CBeebies");
            var iplayer = Assert.Single(await new CategoryPillsSource().RowsAsync(IPlayer, default)); // iPlayer keeps its own
            Assert.Contains(iplayer.Cards, c => c.Label == "CBBC");
            Assert.DoesNotContain(iplayer.Cards, c => c.Label == "Kids");

            // A Kids page asks for the series genre for series, as the other kids pills do.
            var (s, f) = Seerr();
            Assert.NotEmpty(await s.RowsAsync(Channel4, kids, default));
            Assert.All(f.Asked, a => Assert.Equal(a.Type == "tv" ? 10762 : 10751, a.Genre));
        }
    }
}
