using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Baird.NewUi.Adapters;
using Baird.NewUi.Controls;
using Baird.NewUi.Model;
using Baird.NewUi.Remote;
using Xunit;

namespace Baird.Tests.NewUi
{
    /// <summary>The phone's artwork: from Baird's disk cache, else fetched once and kept; the phone never learns the image URL.</summary>
    public sealed class PhoneArtTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "baird-art-" + Guid.NewGuid().ToString("N"));
        private const string Url = "https://img.example/logo.png";

        public void Dispose() { try { Directory.Delete(_dir, true); } catch (Exception) { /* temp */ } }

        private static byte[] Png() => new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }.Concat(Enumerable.Repeat((byte)1, 200)).ToArray();
        private static byte[] Jpeg() => new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 }.Concat(Enumerable.Repeat((byte)1, 200)).ToArray();
        private static byte[] Webp() => "RIFF"u8.ToArray().Concat(new byte[] { 1, 2, 3, 4 }).Concat("WEBP"u8.ToArray()).Concat(Enumerable.Repeat((byte)1, 200)).ToArray();

        private static string ChannelRef(PhoneRefs refs, string? logo = Url) => refs.Add(new Channel("c1", "1", "One", logo, "stream"));

        [Fact]
        public async Task Art_from_cache()
        {
            var store = new DiskImageStore(_dir);
            store.Write(Url, Png());
            var refs = new PhoneRefs();
            var fetches = 0;
            var art = new PhoneArt(store, (_, _) => { fetches++; return Task.FromResult<byte[]?>(null); }, refs);
            var got = await art.GetAsync(ChannelRef(refs));
            Assert.NotNull(got);
            Assert.Equal(Png(), got!.Value.Bytes);
            Assert.Equal(0, fetches);
        }

        [Fact]
        public async Task Art_fetched_and_cached_on_miss()
        {
            var store = new DiskImageStore(_dir);
            var refs = new PhoneRefs();
            string? asked = null;
            var art = new PhoneArt(store, (u, _) => { asked = u; return Task.FromResult<byte[]?>(Jpeg()); }, refs);
            var got = await art.GetAsync(ChannelRef(refs));
            Assert.Equal(Url, asked);
            Assert.Equal(Jpeg(), got!.Value.Bytes);
            Assert.True(store.TryRead(Url, out var kept));
            Assert.Equal(Jpeg(), kept);
        }

        [Fact]
        public async Task An_episode_without_a_picture_that_loads_shows_its_shows()
        {
            var refs = new PhoneRefs();
            var show = new ShowDetails(new CatalogueTitle("bluey", TitleKind.Series, "Bluey", null, "https://img.example/bluey.jpg", null,
                Array.Empty<TitleSource>()), Array.Empty<Season>());
            var episode = new HomeCard(CardKind.Episode, "e1", "Magic Xylophone", null, "https://img.example/broken.jpg", null, null, "Disney+", PlayVia.Browser, "x");
            var noPicture = episode with { Id = "e2", ImageUrl = null };
            var art = new PhoneArt(new DiskImageStore(_dir), (u, _) => Task.FromResult<byte[]?>(u.Contains("bluey") ? Jpeg() : null), refs);
            Assert.Equal(Jpeg(), (await art.GetAsync(refs.Add(new PhoneApp.EpisodeRef(episode, show))))!.Value.Bytes);
            Assert.Equal(Jpeg(), (await art.GetAsync(refs.Add(new PhoneApp.EpisodeRef(noPicture, show))))!.Value.Bytes);
        }

        [Fact]
        public async Task Art_for_unknown_ref_or_without_image_or_failed_fetch_is_null()
        {
            var refs = new PhoneRefs();
            var art = new PhoneArt(new DiskImageStore(_dir), (_, _) => Task.FromResult<byte[]?>(null), refs);
            Assert.Null(await art.GetAsync("nope"));
            Assert.Null(await art.GetAsync(ChannelRef(refs, logo: null)));
            Assert.Null(await art.GetAsync(ChannelRef(refs)));   // fetch returns nothing
            var thrower = new PhoneArt(new DiskImageStore(_dir), (_, _) => throw new InvalidOperationException("down"), refs);
            Assert.Null(await thrower.GetAsync(ChannelRef(refs)));
        }

        [Fact]
        public async Task Slow_fetch_observes_cancellation()
        {
            var refs = new PhoneRefs();
            var cancelled = new TaskCompletionSource<bool>();
            var art = new PhoneArt(new DiskImageStore(_dir), async (_, ct) =>
            {
                try { await Task.Delay(Timeout.Infinite, ct); } catch (OperationCanceledException) { cancelled.SetResult(true); throw; }
                return null;
            }, refs, TimeSpan.FromMilliseconds(50));
            Assert.Null(await art.GetAsync(ChannelRef(refs)));
            Assert.True(await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        }

        [Fact]
        public async Task Oversized_body_is_refused_and_not_cached()
        {
            var store = new DiskImageStore(_dir);
            var refs = new PhoneRefs();
            var big = Png().Concat(new byte[PhoneArt.MaxBytes]).ToArray();
            var art = new PhoneArt(store, (_, _) => Task.FromResult<byte[]?>(big), refs);
            Assert.Null(await art.GetAsync(ChannelRef(refs)));
            Assert.False(store.Contains(Url));
        }

        [Fact]
        public async Task Non_pictures_are_refused_and_not_cached()
        {
            var store = new DiskImageStore(_dir);
            var refs = new PhoneRefs();
            var art = new PhoneArt(store, (_, _) => Task.FromResult<byte[]?>("<html>"u8.ToArray().Concat(new byte[200]).ToArray()), refs);
            Assert.Null(await art.GetAsync(ChannelRef(refs)));
            Assert.False(store.Contains(Url));
        }

        [Fact]
        public async Task Simultaneous_requests_for_one_uncached_ref_fetch_once()
        {
            var refs = new PhoneRefs();
            var fetches = 0;
            var release = new TaskCompletionSource<byte[]?>();
            var art = new PhoneArt(new DiskImageStore(_dir), (_, _) => { Interlocked.Increment(ref fetches); return release.Task; }, refs);
            var r = ChannelRef(refs);
            var a = art.GetAsync(r);
            var b = art.GetAsync(r);
            release.SetResult(Png());
            Assert.NotNull(await a);
            Assert.NotNull(await b);
            Assert.Equal(1, fetches);
        }

        [Fact]
        public async Task Fetches_run_at_most_four_at_a_time()
        {
            var refs = new PhoneRefs();
            int running = 0, peak = 0;
            var art = new PhoneArt(new DiskImageStore(_dir), async (_, _) =>
            {
                var now = Interlocked.Increment(ref running);
                lock (refs) peak = Math.Max(peak, now);
                await Task.Delay(50);
                Interlocked.Decrement(ref running);
                return Png();
            }, refs);
            var tasks = Enumerable.Range(0, 10).Select(i => art.GetAsync(refs.Add(new Channel("c" + i, "1", "n", "https://x/" + i, "s")))).ToArray();
            await Task.WhenAll(tasks);
            Assert.All(tasks, t => Assert.NotNull(t.Result));
            Assert.Equal(PhoneArt.MaxConcurrentFetches, peak);
        }

        [Fact]
        public async Task Content_type_is_sniffed()
        {
            var store = new DiskImageStore(_dir);
            var refs = new PhoneRefs();
            byte[] next = Png();
            var art = new PhoneArt(store, (_, _) => Task.FromResult<byte[]?>(next), refs);
            var r1 = refs.Add(new Channel("a", "1", "A", "https://x/a", "s"));
            var r2 = refs.Add(new Channel("b", "2", "B", "https://x/b", "s"));
            var r3 = refs.Add(new Channel("c", "3", "C", "https://x/c", "s"));
            var r4 = refs.Add(new Channel("d", "4", "D", "https://x/d", "s"));
            Assert.Equal("image/png", (await art.GetAsync(r1))!.Value.ContentType);
            next = Jpeg(); Assert.Equal("image/jpeg", (await art.GetAsync(r2))!.Value.ContentType);
            next = Webp(); Assert.Equal("image/webp", (await art.GetAsync(r3))!.Value.ContentType);
            next = Enumerable.Repeat((byte)9, 100).ToArray(); Assert.Null(await art.GetAsync(r4));   // not a picture: never served
        }

        private const string Poster = "https://image.tmdb.org/t/p/w500/poster.jpg", Backdrop = "https://image.tmdb.org/t/p/w780/backdrop.jpg";

        private static string TitleRef(PhoneRefs refs, string? backdrop)
        {
            var card = new HomeCard(CardKind.Film, "tmdb:movie:1", "Heat", "1995", Poster, null, null, "Seerr", PlayVia.None, BackdropUrl: backdrop);
            return refs.Add(new PhoneApp.TitleRef(ShowData.FromCard(card), card));
        }

        [Fact]
        public async Task Wide_art_is_the_cards_backdrop_as_the_TVs_wide_tiles_and_plain_art_stays_the_poster()
        {
            var refs = new PhoneRefs();
            var asked = new System.Collections.Generic.List<string>();
            var art = new PhoneArt(new DiskImageStore(_dir), (u, _) => { lock (asked) asked.Add(u); return Task.FromResult<byte[]?>(Jpeg()); }, refs);
            var r = TitleRef(refs, Backdrop);
            Assert.NotNull(await art.GetAsync("wide/" + r));
            Assert.Equal(new[] { Backdrop }, asked);
            asked.Clear();
            Assert.NotNull(await art.GetAsync(r));
            Assert.Equal(new[] { Poster }, asked);
        }

        [Fact]
        public async Task Wide_art_without_a_backdrop_or_whose_backdrop_fails_is_the_poster()
        {
            var refs = new PhoneRefs();
            var art = new PhoneArt(new DiskImageStore(_dir), (u, _) => Task.FromResult<byte[]?>(u == Poster ? Jpeg() : null), refs);
            Assert.Equal(Jpeg(), (await art.GetAsync("wide/" + TitleRef(refs, null)))!.Value.Bytes);
            Assert.Equal(Jpeg(), (await art.GetAsync("wide/" + TitleRef(refs, Backdrop)))!.Value.Bytes);
        }

        [Fact]
        public async Task Wide_art_of_a_channel_or_unknown_ref_is_as_plain_art()
        {
            var store = new DiskImageStore(_dir);
            store.Write(Url, Png());
            var refs = new PhoneRefs();
            var art = new PhoneArt(store, (_, _) => Task.FromResult<byte[]?>(null), refs);
            Assert.Equal(Png(), (await art.GetAsync("wide/" + ChannelRef(refs)))!.Value.Bytes);
            Assert.Null(await art.GetAsync("wide/nope"));
            Assert.Null(await art.GetAsync("wide/"));
        }
    }
}
