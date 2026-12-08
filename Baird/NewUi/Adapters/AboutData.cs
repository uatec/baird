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
    /// <summary>
    /// What Seerr says about a title beyond the basics: its details (genres, cast, rating...) and More like this.
    /// A slow or failed answer gives null or empty (logged, never a toast) and is not kept, so the next visit asks again.
    /// </summary>
    public sealed class AboutData
    {
        private const int MoreLikeThisMax = 20;
        private readonly IJellyseerrService _seerr;
        private readonly TimeSpan _timeout;
        private readonly ConcurrentDictionary<string, JellyseerrAbout> _about = new();
        private readonly ConcurrentDictionary<string, IReadOnlyList<HomeCard>> _more = new();

        public AboutData(IJellyseerrService seerr, TimeSpan? timeout = null)
        {
            _seerr = seerr;
            _timeout = timeout ?? TimeSpan.FromSeconds(6);
        }

        private static string Key(SeerrRef r) => $"{r.MediaType}:{r.TmdbId}";

        /// <summary>The title's details, or null when Seerr didn't say (down, slow, or doesn't know it). Throws only if <paramref name="ct"/> is cancelled.</summary>
        public async Task<JellyseerrAbout?> AboutAsync(SeerrRef r, CancellationToken ct)
        {
            var key = Key(r);
            if (_about.TryGetValue(key, out var cached)) return cached;
            var about = await AskAsync(token => _seerr.GetAboutAsync(r.TmdbId, r.MediaType, token), null, ct).ConfigureAwait(false);
            if (about != null) _about[key] = about;
            return about;
        }

        /// <summary>Up to twenty titles like this one, never the title itself. Empty when Seerr had none or didn't answer (an empty answer isn't kept).</summary>
        public async Task<IReadOnlyList<HomeCard>> MoreLikeThisAsync(SeerrRef r, CancellationToken ct)
        {
            var key = Key(r);
            if (_more.TryGetValue(key, out var cached)) return cached;
            var results = await AskAsync(token => _seerr.GetRecommendationsAsync(r.TmdbId, r.MediaType, token),
                Array.Empty<JellyseerrSearchResult>(), ct).ConfigureAwait(false);
            var cards = results.Where(x => !(x.Id == r.TmdbId && x.MediaType == r.MediaType)).Take(MoreLikeThisMax)
                .Select(HomeData.RequestableCard).ToList();
            if (cards.Count > 0) _more[key] = cards;
            return cards;
        }

        private async Task<T> AskAsync<T>(Func<CancellationToken, Task<T>> ask, T fallback, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(_timeout);
            try
            {
                // WaitAsync lets the timeout end the wait even when the service ignores its token
                return await ask(cts.Token).WaitAsync(cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                Console.WriteLine($"[AboutData] Seerr took longer than {_timeout.TotalSeconds:0.#}s");
                return fallback;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Console.WriteLine($"[AboutData] Seerr failed: {ex.Message}");
                return fallback;
            }
        }
    }
}
