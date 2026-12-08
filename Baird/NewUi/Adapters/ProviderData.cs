using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Baird.NewUi.Model;
using Baird.Services;

namespace Baird.NewUi.Adapters
{
    /// <summary>One titled row on a provider page.</summary>
    public sealed record ProviderRow(string Title, IReadOnlyList<HomeCard> Cards);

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
            return cards.Count == 0 ? Array.Empty<ProviderRow>() : new[] { new ProviderRow("Continue watching", cards) };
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

        public async Task<IReadOnlyList<ProviderRow>> RowsAsync(Provider p, CancellationToken ct)
        {
            if (seerr == null) return Array.Empty<ProviderRow>();
            if (_cache.TryGetValue(p.Key, out var hit) && DateTime.UtcNow - hit.At < hit.Keep) return hit.Rows;

            var failed = false;
            var cutoff = now().ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

            async Task<List<JellyseerrSearchResult>> Ask(string type, string sort, int? genre, string? before)
            {
                await _gate.WaitAsync(ct).ConfigureAwait(false);
                try { return (await seerr.GetProviderDiscoverAsync(p.TmdbId, type, sort, genre, before, ct).ConfigureAwait(false)).ToList(); }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { failed = true; Console.WriteLine($"[ProviderData] {p.Name} {type} {sort} {genre}: {ex.Message}"); return new(); }
                finally { _gate.Release(); }
            }
            async Task<ProviderRow> Row(string title, string movieSort, string tvSort, int? movieGenre, int? tvGenre, string? before)
            {
                var movies = Ask("movie", movieSort, movieGenre, before);
                var tv = Ask("tv", tvSort, tvGenre, before);
                await Task.WhenAll(movies, tv).ConfigureAwait(false);
                return new ProviderRow(title, HomeData.Interleave(movies.Result, tv.Result, RowCards).Select(HomeData.SeerrCard).ToList());
            }

            // Trending asks Seerr twice (movies, series) behind HomeData's own cache; hold two places in the gate meanwhile.
            async Task<IReadOnlyList<HomeCard>> Trending()
            {
                await _gate.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    await _gate.WaitAsync(ct).ConfigureAwait(false);
                    try { return await home.ServiceTrendingAsync(p.TmdbId).ConfigureAwait(false); }
                    finally { _gate.Release(); }
                }
                finally { _gate.Release(); }
            }
            var trending = Trending();
            var others = new List<Task<ProviderRow>> { Row($"New on {p.Name}", "primary_release_date.desc", "first_air_date.desc", null, null, cutoff) };
            others.AddRange(Genres.Select(g => Row(g.Title, "popularity.desc", "popularity.desc", g.Movie, g.Tv, null)));
            var trendingCards = await trending.ConfigureAwait(false);
            var rest = await Task.WhenAll(others).ConfigureAwait(false);

            var rows = new List<ProviderRow> { new($"Trending on {p.Name}", trendingCards) };
            rows.AddRange(rest);
            // A complete answer (nothing failed, something found) is kept for the full lifetime; anything less is retried soon.
            var complete = !failed && trendingCards.Count > 0 && rows.Any(r => r.Cards.Count > 0);
            _cache[p.Key] = (DateTime.UtcNow, complete ? home.ServiceCacheLifetime : home.ServiceRetryLifetime, rows);
            return rows;
        }
    }

    /// <summary>Gathers a provider page's rows from several sources at once; a slow or broken source costs only its own rows.</summary>
    public sealed class ProviderData(IReadOnlyList<IProviderRowSource> sources)
    {
        public TimeSpan SourceTimeout { get; init; } = TimeSpan.FromSeconds(8);

        public async Task<IReadOnlyList<ProviderRow>> RowsAsync(Provider p, CancellationToken ct = default)
        {
            var results = await Task.WhenAll(sources.Select(s => One(s, p, ct))).ConfigureAwait(false);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            return results.SelectMany(r => r).Where(r => r.Cards.Count > 0 && seen.Add(r.Title)).ToList();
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
