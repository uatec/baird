using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Baird.NewUi.Model;
using Baird.NewUi.Theme;
using Baird.Services;

namespace Baird.NewUi.Adapters
{
    /// <summary>One titled row on a provider page; <paramref name="Kind"/> is what it is, which the space orders and names it by.</summary>
    public sealed record ProviderRow(string Title, IReadOnlyList<HomeCard> Cards, ProviderRowKind Kind);

    /// <summary>Somewhere a provider page's rows come from.</summary>
    public interface IProviderRowSource
    {
        Task<IReadOnlyList<ProviderRow>> RowsAsync(Provider p, CancellationToken ct);
    }

    /// <summary>Continue watching, limited to this provider's own items. Not cached: it follows history.</summary>
    public sealed class ContinueWatchingSource(HomeData home) : IProviderRowSource
    {
        public async Task<IReadOnlyList<ProviderRow>> RowsAsync(Provider p, CancellationToken ct)
        {
            var cards = (await home.UpNextAsync().ConfigureAwait(false)).Where(c => Providers.ForSource(c.Source) == p).ToList();
            return cards.Count == 0 ? Array.Empty<ProviderRow>() : new[] { new ProviderRow("Continue watching", cards, ProviderRowKind.ContinueWatching) };
        }
    }

    /// <summary>Trending, new and per-genre rows for one provider, from Seerr (TMDB discover).</summary>
    public sealed class SeerrProviderSource(HomeData home, IJellyseerrService? seerr, Func<DateTimeOffset> now) : IProviderRowSource
    {
        private const int RowCards = 20;
        private static readonly (string Title, int Movie, int Tv)[] Genres =
        {
            ("Comedy", 35, 35), ("Drama", 18, 18), ("Crime", 80, 80), ("Documentaries", 99, 99),
            ("Kids & family", 10751, 10762), ("Action & adventure", 28, 10759),
        };

        private readonly SemaphoreSlim _gate = new(4);
        private readonly ConcurrentDictionary<string, (DateTime At, TimeSpan Keep, IReadOnlyList<ProviderRow> Rows)> _cache = new();
        private readonly Dictionary<string, Task<IReadOnlyList<ProviderRow>>> _loading = new();

        /// <summary>
        /// How long one load may take in all. A load belongs to no single page: a page that gives up (or a second page that
        /// joins it) doesn't cancel it, so a slow Seerr still fills the cache for the next visit.
        /// </summary>
        public TimeSpan LoadTimeout { get; init; } = TimeSpan.FromSeconds(30);

        /// <summary>
        /// The provider's rows, from the cache while fresh. Loads are shared: asking again while a load is under way (Back and
        /// straight back in) waits for that load rather than queueing a second one behind it on the gate.
        /// </summary>
        public Task<IReadOnlyList<ProviderRow>> RowsAsync(Provider p, CancellationToken ct)
        {
            if (seerr == null) return Task.FromResult<IReadOnlyList<ProviderRow>>(Array.Empty<ProviderRow>());
            if (_cache.TryGetValue(p.Key, out var hit) && DateTime.UtcNow - hit.At < hit.Keep) return Task.FromResult(hit.Rows);
            Task<IReadOnlyList<ProviderRow>> load;
            lock (_loading)
            {
                if (!_loading.TryGetValue(p.Key, out load!))
                {
                    load = Task.Run(() => LoadAsync(p, seerr));
                    _loading[p.Key] = load;
                    _ = load.ContinueWith(t => { lock (_loading) { if (_loading.TryGetValue(p.Key, out var cur) && cur == t) _loading.Remove(p.Key); } }, TaskScheduler.Default);
                }
            }
            return load.WaitAsync(ct);
        }

        private async Task<IReadOnlyList<ProviderRow>> LoadAsync(Provider p, IJellyseerrService seerr)
        {
            using var cts = new CancellationTokenSource(LoadTimeout);
            var ct = cts.Token;
            var failed = false;
            var cutoff = now().ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

            // Seerr's discover answers empty for a refused or timed-out call rather than throwing, so emptiness is read as failure below.
            async Task<List<JellyseerrSearchResult>> Ask(string type, string sort, int? genre, string? before)
            {
                try { await _gate.WaitAsync(ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { failed = true; return new(); }
                try { return (await seerr.GetProviderDiscoverAsync(p.TmdbId, type, sort, genre, before, ct).ConfigureAwait(false)).ToList(); }
                catch (Exception ex) { failed = true; Console.WriteLine($"[ProviderData] {p.Name} {type} {sort} {genre}: {ex.Message}"); return new(); }
                finally { _gate.Release(); }
            }
            async Task<ProviderRow> Row(ProviderRowKind kind, string title, string movieSort, string tvSort, int? movieGenre, int? tvGenre, string? before)
            {
                var movies = Ask("movie", movieSort, movieGenre, before);
                var tv = Ask("tv", tvSort, tvGenre, before);
                await Task.WhenAll(movies, tv).ConfigureAwait(false);
                // Neither films nor series for a whole row is far likelier a Seerr hiccup than a genre the provider lacks.
                if (movies.Result.Count == 0 && tv.Result.Count == 0) failed = true;
                return new ProviderRow(title, HomeData.Interleave(movies.Result, tv.Result, RowCards).Select(HomeData.SeerrCard).ToList(), kind);
            }

            // Trending is HomeData's own (cached) pair of calls; only this source's discover calls go through the gate.
            var trending = home.ServiceTrendingAsync(p.TmdbId);
            var others = new List<Task<ProviderRow>> { Row(ProviderRowKind.New, $"New on {p.Name}", "primary_release_date.desc", "first_air_date.desc", null, null, cutoff) };
            others.AddRange(Genres.Select(g => Row(ProviderRowKind.Genre, g.Title, "popularity.desc", "popularity.desc", g.Movie, g.Tv, null)));
            var trendingCards = await trending.ConfigureAwait(false);
            var rest = await Task.WhenAll(others).ConfigureAwait(false);

            var rows = new List<ProviderRow> { new($"Trending on {p.Name}", trendingCards, ProviderRowKind.Trending) };
            rows.AddRange(rest);
            // A load that ran out of time isn't kept at all (its empties are the timeout's, not Seerr's answer). A complete
            // answer (nothing failed or came back empty, something found) is kept for the full lifetime; anything less is retried soon.
            if (ct.IsCancellationRequested) return rows;
            var complete = !failed && trendingCards.Count > 0 && rows.Any(r => r.Cards.Count > 0);
            _cache[p.Key] = (DateTime.UtcNow, complete ? home.ServiceCacheLifetime : home.ServiceRetryLifetime, rows);
            return rows;
        }
    }

    /// <summary>Gathers a provider page's rows from several sources at once; a slow or broken source costs only its own rows.</summary>
    public sealed class ProviderData(IReadOnlyList<IProviderRowSource> sources)
    {
        public TimeSpan SourceTimeout { get; init; } = TimeSpan.FromSeconds(8);

        /// <summary>
        /// All the sources' rows, in source order, empty rows left out and a repeated title kept only the first time.
        /// <paramref name="progress"/>, if given, is told the rows so far (the same rules, over the sources finished so far)
        /// each time a source finishes, in the order they finish, so a page can show quick rows without waiting for slow ones.
        /// </summary>
        public async Task<IReadOnlyList<ProviderRow>> RowsAsync(Provider p, CancellationToken ct = default, Action<IReadOnlyList<ProviderRow>>? progress = null)
        {
            var done = new IReadOnlyList<ProviderRow>?[sources.Count];
            var tasks = sources.Select(async (s, i) =>
            {
                var rows = await One(s, p, ct).ConfigureAwait(false);
                if (progress == null) { done[i] = rows; return; }
                lock (done) // one at a time, so the snapshots arrive in the order they were taken
                {
                    done[i] = rows;
                    progress(Merge(done));
                }
            }).ToList();
            await Task.WhenAll(tasks).ConfigureAwait(false);
            return Merge(done);
        }

        private static IReadOnlyList<ProviderRow> Merge(IEnumerable<IReadOnlyList<ProviderRow>?> results)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            return results.Where(r => r != null).SelectMany(r => r!).Where(r => r.Cards.Count > 0 && seen.Add(r.Title)).ToList();
        }

        private async Task<IReadOnlyList<ProviderRow>> One(IProviderRowSource source, Provider p, CancellationToken ct)
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(SourceTimeout);
                var work = Task.Run(() => source.RowsAsync(p, cts.Token), CancellationToken.None);
                var done = await Task.WhenAny(work, Task.Delay(SourceTimeout, ct)).ConfigureAwait(false);
                if (done != work)
                {
                    cts.Cancel();
                    _ = work.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                    ct.ThrowIfCancellationRequested();
                    Console.WriteLine($"[ProviderData] {source.GetType().Name} timed out for {p.Name}");
                    return Array.Empty<ProviderRow>();
                }
                return await work.ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) { Console.WriteLine($"[ProviderData] {source.GetType().Name} failed for {p.Name}: {ex.Message}"); return Array.Empty<ProviderRow>(); }
        }
    }
}
