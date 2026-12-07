using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Baird.NewUi.Controls;
using Baird.NewUi.Model;

namespace Baird.NewUi.Remote
{
    /// <summary>
    /// Artwork for the phone app, by ref: from Baird's disk image cache, else fetched once and kept there. The phone is never given an
    /// image URL (they can carry tokens); it asks Baird for <c>art/&lt;ref&gt;</c> and Baird looks the URL up here.
    /// </summary>
    public sealed class PhoneArt
    {
        public static readonly TimeSpan FetchTimeout = TimeSpan.FromSeconds(10);

        private readonly IDiskImageStore _store;
        private readonly Func<string, Task<byte[]?>> _fetch;
        private readonly PhoneRefs _refs;
        private readonly TimeSpan _timeout;

        public PhoneArt(IDiskImageStore store, Func<string, Task<byte[]?>> fetch, PhoneRefs refs, TimeSpan? timeout = null)
        {
            _store = store; _fetch = fetch; _refs = refs; _timeout = timeout ?? FetchTimeout;
        }

        private static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };

        /// <summary>Downloads a picture as the TV's loader does (plain GET; any token is in the link). Null when it is not there.</summary>
        public static async Task<byte[]?> HttpFetchAsync(string url)
        {
            using var res = await Http.GetAsync(url).ConfigureAwait(false);
            return res.IsSuccessStatusCode ? await res.Content.ReadAsByteArrayAsync().ConfigureAwait(false) : null;
        }

        /// <summary>The picture for a ref and its content type, or null when the ref is unknown, has no picture or the fetch fails.</summary>
        public async Task<(byte[] Bytes, string ContentType)?> GetAsync(string @ref)
        {
            var url = ImageUrlOf(@ref);
            if (string.IsNullOrEmpty(url)) return null;
            try
            {
                if (_store.TryRead(url, out var cached)) return (cached, ContentTypeOf(cached));
                var fetch = _fetch(url);
                if (await Task.WhenAny(fetch, Task.Delay(_timeout)).ConfigureAwait(false) != fetch) return null;
                var bytes = await fetch.ConfigureAwait(false);
                if (bytes == null || bytes.Length == 0) return null;
                _store.Write(url, bytes);
                return (bytes, ContentTypeOf(bytes));
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[PhoneArt] {ex.GetType().Name}: {ex.Message}");
                return null;
            }
        }

        private string? ImageUrlOf(string @ref)
        {
            if (_refs.TryGet<PhoneApp.TitleRef>(@ref, out var t)) return t.Title.ImageUrl ?? t.Card.ImageUrl;
            if (_refs.TryGet<PhoneApp.EpisodeRef>(@ref, out var e)) return e.Card.ImageUrl;
            if (_refs.TryGet<PhoneApp.ListingRef>(@ref, out var l)) return l.Programme.ImageUrl ?? l.Channel.LogoUrl;
            if (_refs.TryGet<Channel>(@ref, out var c)) return c.LogoUrl;
            return null;
        }

        /// <summary>From the first bytes: PNG, WebP or JPEG (also the default, as most artwork is).</summary>
        public static string ContentTypeOf(byte[] b)
        {
            if (b.Length >= 8 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47) return "image/png";
            if (b.Length >= 12 && b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F' && b[8] == 'W' && b[9] == 'E' && b[10] == 'B' && b[11] == 'P') return "image/webp";
            return "image/jpeg";
        }
    }
}
