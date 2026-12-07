using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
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
            var art = new PhoneArt(store, _ => { fetches++; return Task.FromResult<byte[]?>(null); }, refs);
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
            var art = new PhoneArt(store, u => { asked = u; return Task.FromResult<byte[]?>(Jpeg()); }, refs);
            var got = await art.GetAsync(ChannelRef(refs));
            Assert.Equal(Url, asked);
            Assert.Equal(Jpeg(), got!.Value.Bytes);
            Assert.True(store.TryRead(Url, out var kept));
            Assert.Equal(Jpeg(), kept);
        }

        [Fact]
        public async Task Art_for_unknown_ref_or_without_image_or_failed_fetch_is_null()
        {
            var refs = new PhoneRefs();
            var art = new PhoneArt(new DiskImageStore(_dir), _ => Task.FromResult<byte[]?>(null), refs);
            Assert.Null(await art.GetAsync("nope"));
            Assert.Null(await art.GetAsync(ChannelRef(refs, logo: null)));
            Assert.Null(await art.GetAsync(ChannelRef(refs)));   // fetch returns nothing
            var thrower = new PhoneArt(new DiskImageStore(_dir), _ => throw new InvalidOperationException("down"), refs);
            Assert.Null(await thrower.GetAsync(ChannelRef(refs)));
        }

        [Fact]
        public async Task Slow_fetch_is_given_up_on()
        {
            var refs = new PhoneRefs();
            var art = new PhoneArt(new DiskImageStore(_dir), _ => new TaskCompletionSource<byte[]?>().Task, refs, TimeSpan.FromMilliseconds(50));
            Assert.Null(await art.GetAsync(ChannelRef(refs)));
        }

        [Fact]
        public async Task Content_type_is_sniffed()
        {
            var store = new DiskImageStore(_dir);
            var refs = new PhoneRefs();
            byte[] next = Png();
            var art = new PhoneArt(store, _ => Task.FromResult<byte[]?>(next), refs);
            var r1 = refs.Add(new Channel("a", "1", "A", "https://x/a", "s"));
            var r2 = refs.Add(new Channel("b", "2", "B", "https://x/b", "s"));
            var r3 = refs.Add(new Channel("c", "3", "C", "https://x/c", "s"));
            var r4 = refs.Add(new Channel("d", "4", "D", "https://x/d", "s"));
            Assert.Equal("image/png", (await art.GetAsync(r1))!.Value.ContentType);
            next = Jpeg(); Assert.Equal("image/jpeg", (await art.GetAsync(r2))!.Value.ContentType);
            next = Webp(); Assert.Equal("image/webp", (await art.GetAsync(r3))!.Value.ContentType);
            next = Enumerable.Repeat((byte)9, 100).ToArray(); Assert.Equal("image/jpeg", (await art.GetAsync(r4))!.Value.ContentType);
        }
    }
}
