using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading.Tasks;
using AsyncImageLoader.Loaders;
using Avalonia.Media.Imaging;

namespace Baird.NewUi.Controls
{
    /// <summary>
    /// Replaces the library's default loader, which keeps every picture it has ever decoded for the life of the process
    /// (on the Pi that grew Baird to several GB of native memory and made Home hang in swap) and forgets failures, so a
    /// broken artwork link was fetched again every few minutes. This one keeps a byte-budgeted set of recent pictures,
    /// shares a fetch already under way, and leaves failed links alone for a while.
    /// </summary>
    public sealed class BoundedImageLoader : BaseWebImageLoader
    {
        public const long DefaultBudgetBytes = 240L * 1024 * 1024;
        public static readonly TimeSpan FailureMemory = TimeSpan.FromMinutes(30);

        /// <summary>Counters for resources.log.</summary>
        public static int CachedCount => Current?._cache.Count ?? 0;
        public static long CachedBytes => Current?._cache.Bytes ?? 0;
        public static long Decoded, Evicted, Failed, FailedSkipped;
        public static BoundedImageLoader? Current { get; private set; }

        /// <summary>
        /// Pictures are decoded no taller than this. Cards are drawn a few hundred pixels tall, and the texture of every visible card is
        /// read again on each frame that moves a row: at 1080 high a picture is 8 MB of pixels (960x540 is 2 MB), and on the Pi that, not
        /// the layout, left a move between rows at 8 frames in 700 ms. A full-screen backdrop is this picture drawn about twice the size,
        /// behind the scrims.
        /// </summary>
        public const int MaxDecodedHeight = 540;
        /// <summary>Diagnostic only (BAIRD_HOME_FX=smallimg): the height pictures are decoded to, instead of <see cref="MaxDecodedHeight"/>.</summary>
        public static int DecodeHeight { get; set; } = MaxDecodedHeight;

        private readonly ConcurrentDictionary<string, int> _requests = new();

        /// <summary>The most-requested links ("3x url"), to find what keeps asking for the same picture.</summary>
        public static string TopRequested(int count = 3) => Current == null ? "" : string.Join(" | ", System.Linq.Enumerable.Select(
            System.Linq.Enumerable.Take(System.Linq.Enumerable.OrderByDescending(Current._requests, r => r.Value), count), r => $"{r.Value}x {Shorten(r.Key)}"));

        private readonly ByteBudgetLru<Bitmap> _cache;
        private readonly ConcurrentDictionary<string, Task<Bitmap?>> _inFlight = new();
        private readonly Dictionary<string, DateTime> _failedAt = new();
        private readonly Func<DateTime> _now;

        private readonly IDiskImageStore? _disk;

        /// <summary>The disk cache under this loader, for others that keep artwork there (the phone app): one store per folder.</summary>
        public IDiskImageStore? Disk => _disk;
        private readonly HashSet<Task> _writes = new();

        /// <summary>Completes when the background disk writes started so far are done (tests wait on this instead of sleeping).</summary>
        internal Task WritesDoneAsync()
        {
            Task[] pending;
            lock (_writes) pending = _writes.ToArray();
            return Task.WhenAll(pending);
        }

        internal int PendingWrites { get { lock (_writes) return _writes.Count; } }

        /// <summary>Pictures decoded and kept in memory by this loader (tests).</summary>
        internal int CachedCountForTests => _cache.Count;

        private readonly Func<string, Task<byte[]?>> _download;

        public BoundedImageLoader(long budgetBytes = DefaultBudgetBytes, Func<DateTime>? now = null, IDiskImageStore? disk = null, Func<string, Task<byte[]?>>? download = null)
        {
            _disk = disk;
            _download = download ?? (async url => await LoadDataFromExternalAsync(url).ConfigureAwait(false));
            _cache = new ByteBudgetLru<Bitmap>(budgetBytes, b => (long)b.PixelSize.Width * b.PixelSize.Height * 4);
            _now = now ?? (() => DateTime.UtcNow);
        }

        /// <summary>Make this the loader every AsyncImageLoader control and Baird's own artwork use.</summary>
        public static void Install()
        {
            var disk = new DiskImageStore();
            var loader = new BoundedImageLoader(disk: disk);
            _ = Task.Run(disk.Trim);   // the folder may already be over budget from a run that was cut short
            Current = loader;
            global::AsyncImageLoader.ImageLoader.AsyncImageLoader = loader;
        }

        /// <summary>The picture if it's decoded and in memory now, else null (no load is started).</summary>
        public Bitmap? InMemory(string url) => _cache.TryGet(url, out var hit) ? hit : null;

        public override async Task<Bitmap?> ProvideImageAsync(string url)
        {
            if (string.IsNullOrEmpty(url)) return null;
            _requests.AddOrUpdate(url, 1, (_, n) => n + 1);
            if (_cache.TryGet(url, out var hit)) return hit;
            lock (_failedAt)
            {
                if (_failedAt.TryGetValue(url, out var when))
                {
                    if (_now() - when < FailureMemory) { System.Threading.Interlocked.Increment(ref FailedSkipped); return null; }
                    _failedAt.Remove(url);
                }
            }
            return await _inFlight.GetOrAdd(url, LoadOnceAsync).ConfigureAwait(false);
        }

        private async Task<Bitmap?> LoadOnceAsync(string url)
        {
            try
            {
                var bmp = await base.ProvideImageAsync(url).ConfigureAwait(false);
                if (bmp == null) { RememberFailure(url); return null; }
                System.Threading.Interlocked.Increment(ref Decoded);
                var dropped = _cache.Put(url, bmp);
                if (dropped > 0) System.Threading.Interlocked.Add(ref Evicted, dropped);
                return bmp;
            }
            catch (Exception ex)
            {
                RememberFailure(url);
                Console.WriteLine($"[Images] {Shorten(url)}: {ex.GetType().Name}: {ex.Message}");
                return null;
            }
            finally { _inFlight.TryRemove(url, out _); }
        }

        /// <summary>Fetch, then decode at screen size rather than full size (local files keep the library's way).</summary>
        protected override async Task<Bitmap?> LoadAsync(string url)
        {
            if (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return await base.LoadAsync(url).ConfigureAwait(false);
            if (_disk != null)
            {
                var cached = await Task.Run(() => _disk.TryRead(url, out var b) ? b : null).ConfigureAwait(false);
                if (cached != null)
                {
                    try { return Decode(cached); }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[Images] Cached copy of {Shorten(url)} is unreadable ({ex.GetType().Name}); fetching again");
                        _disk.Remove(url);
                    }
                }
            }
            var bytes = await _download(url).ConfigureAwait(false);
            if (bytes == null || bytes.Length == 0) return null;
            var bmp = Decode(bytes);
            if (_disk != null)   // after the picture is decoded, never in its way
            {
                Task? write = null;
                lock (_writes)   // held while starting, so the write can't finish and look for itself before it is listed
                {
                    write = Task.Run(() =>
                    {
                        try { _disk.Write(url, bytes); }
                        finally { lock (_writes) _writes.Remove(write!); }
                    });
                    _writes.Add(write);
                }
            }
            return bmp;
        }

        /// <summary>
        /// Make sure a picture's bytes are in the disk cache, downloading them if not, without decoding them (background warming of pages
        /// that may never be opened). A picture already decoded, already on disk, or that failed recently costs nothing. Never throws.
        /// </summary>
        public async Task WarmDiskAsync(string url)
        {
            if (_disk == null || string.IsNullOrEmpty(url) || !url.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return;
            if (_cache.TryGet(url, out _)) return;
            lock (_failedAt) if (_failedAt.TryGetValue(url, out var when) && _now() - when < FailureMemory) return;
            try
            {
                if (await Task.Run(() => _disk.Contains(url)).ConfigureAwait(false)) return;
                var bytes = await _download(url).ConfigureAwait(false);
                if (bytes == null || bytes.Length == 0) { RememberFailure(url); return; }
                await Task.Run(() => _disk.Write(url, bytes)).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                RememberFailure(url);
                Console.WriteLine($"[Images] Warming {Shorten(url)} to disk: {ex.GetType().Name}: {ex.Message}");
            }
        }

        private static Bitmap Decode(byte[] bytes)
        {
            using var stream = new System.IO.MemoryStream(bytes);
            return Bitmap.DecodeToHeight(stream, DecodeHeight, BitmapInterpolationMode.MediumQuality);
        }

        private void RememberFailure(string url)
        {
            System.Threading.Interlocked.Increment(ref Failed);
            lock (_failedAt) _failedAt[url] = _now();
        }

        public static string Shorten(string url) => url.Length <= 80 ? url : url[..80] + "…";
    }
}
