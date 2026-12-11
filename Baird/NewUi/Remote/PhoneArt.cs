using System;
using System.Linq;
using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Baird.NewUi.Controls;
using Baird.NewUi.Model;

namespace Baird.NewUi.Remote
{
    /// <summary>
    /// Artwork for the phone app, by ref: from Baird's disk image cache, else fetched once and kept there. The phone is never given an
    /// image URL (they can carry tokens); it asks Baird for <c>art/&lt;ref&gt;</c> and Baird looks the URL up here. A landscape tile
    /// asks for <c>art/wide/&lt;ref&gt;</c>: the card's backdrop, as the TV's wide tiles show (<see cref="Card"/>), else the same picture.
    /// </summary>
    public sealed class PhoneArt
    {
        public static readonly TimeSpan FetchTimeout = TimeSpan.FromSeconds(10);
        public const int MaxBytes = 5 * 1024 * 1024;
        public const int MaxConcurrentFetches = 4;

        private readonly IDiskImageStore _store;
        private readonly Func<string, CancellationToken, Task<byte[]?>> _fetch;
        private readonly PhoneRefs _refs;
        private readonly TimeSpan _timeout;
        private readonly SemaphoreSlim _slots = new(MaxConcurrentFetches);
        private readonly ConcurrentDictionary<string, Lazy<Task<byte[]?>>> _inFlight = new();

        /// <param name="fetch">Downloads a link; must stop when the token is cancelled (the timeout), and return null when there is no picture.</param>
        public PhoneArt(IDiskImageStore store, Func<string, CancellationToken, Task<byte[]?>> fetch, PhoneRefs refs, TimeSpan? timeout = null)
        {
            _store = store; _fetch = fetch; _refs = refs; _timeout = timeout ?? FetchTimeout;
        }

        // Some image hosts redirect (the TV's loader follows them too), but not far.
        private static readonly HttpClient Http = new(new HttpClientHandler { MaxAutomaticRedirections = 3 }) { Timeout = Timeout.InfiniteTimeSpan };

        /// <summary>Downloads a picture (plain GET, any token is in the link), at most <see cref="MaxBytes"/>. Null when it is not there or too big.</summary>
        public static async Task<byte[]?> HttpFetchAsync(string url, CancellationToken ct)
        {
            using var res = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode || res.Content.Headers.ContentLength > MaxBytes) return null;
            await using var body = await res.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var buffer = new MemoryStream();
            var chunk = new byte[16 * 1024];
            int n;
            while ((n = await body.ReadAsync(chunk, ct).ConfigureAwait(false)) > 0)
            {
                if (buffer.Length + n > MaxBytes) return null;
                buffer.Write(chunk, 0, n);
            }
            return buffer.ToArray();
        }

        /// <summary>
        /// The picture for a ref and its content type, or null when the ref is unknown, has no picture, or every fetch fails or gives something
        /// that is not a picture. An episode with no picture of its own (or one that won't load) shows its show's.
        /// </summary>
        public async Task<(byte[] Bytes, string ContentType)?> GetAsync(string @ref)
        {
            var wide = @ref.StartsWith(WidePrefix, StringComparison.Ordinal);
            if (wide) @ref = @ref[WidePrefix.Length..];
            foreach (var url in ImageUrlsOf(@ref, wide).Where(u => !string.IsNullOrEmpty(u)).Distinct())
            {
                try
                {
                    if (_store.TryRead(url!, out var cached) && ContentTypeOf(cached) is { } known) return (cached, known);
                    var bytes = await _inFlight.GetOrAdd(url!, u => new Lazy<Task<byte[]?>>(() => FetchOnceAsync(u))).Value.ConfigureAwait(false);
                    if (bytes != null && ContentTypeOf(bytes) is { } type) return (bytes, type);
                }
                catch (Exception ex) { Console.WriteLine($"[PhoneArt] {ex.GetType().Name}"); }
            }
            return null;
        }

        /// <summary>One fetch per link however many phones ask, a few at a time, stopped at the timeout; a good picture is kept on disk.</summary>
        private async Task<byte[]?> FetchOnceAsync(string url)
        {
            try
            {
                using var cts = new CancellationTokenSource(_timeout);
                byte[]? bytes;
                await _slots.WaitAsync(cts.Token).ConfigureAwait(false);
                try { bytes = await _fetch(url, cts.Token).ConfigureAwait(false); }
                finally { _slots.Release(); }
                if (bytes == null || bytes.Length > MaxBytes || ContentTypeOf(bytes) == null) return null;
                try { _store.Write(url, bytes); }
                catch (Exception ex) { Console.WriteLine($"[PhoneArt] Not cached: {ex.GetType().Name}"); }
                return bytes;
            }
            finally { _inFlight.TryRemove(url, out _); }
        }

        private const string WidePrefix = "wide/";

        /// <summary>The pictures to try for a ref, best first; <paramref name="wide"/>: a 16:9 one first where the card has one.</summary>
        private string?[] ImageUrlsOf(string @ref, bool wide)
        {
            if (_refs.TryGet<PhoneApp.TitleRef>(@ref, out var t))
                return wide ? new[] { t.Card.BackdropUrl, t.Title.ImageUrl, t.Card.ImageUrl } : new[] { t.Title.ImageUrl, t.Card.ImageUrl };
            if (_refs.TryGet<PhoneApp.EpisodeRef>(@ref, out var e))
                return wide ? new[] { e.Card.BackdropUrl, e.Card.ImageUrl, e.Show.Title.ImageUrl } : new[] { e.Card.ImageUrl, e.Show.Title.ImageUrl };
            if (_refs.TryGet<PhoneApp.ListingRef>(@ref, out var l)) return new[] { l.Programme.ImageUrl, l.Channel.LogoUrl };
            if (_refs.TryGet<Channel>(@ref, out var c)) return new[] { c.LogoUrl };
            return Array.Empty<string?>();
        }

        /// <summary>From the first bytes: PNG, WebP or JPEG; null for anything else (never served).</summary>
        public static string? ContentTypeOf(byte[] b)
        {
            if (b.Length >= 8 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47) return "image/png";
            if (b.Length >= 12 && b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F' && b[8] == 'W' && b[9] == 'E' && b[10] == 'B' && b[11] == 'P') return "image/webp";
            if (b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) return "image/jpeg";
            return null;
        }
    }
}
