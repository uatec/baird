using System.Linq;
using Avalonia.Media;
using Baird.NewUi.Model;
using Baird.NewUi.Theme;
using Xunit;

namespace Baird.Tests.NewUi
{
    public class ProviderSkinsTests
    {
        [Fact]
        public void Every_provider_has_a_skin()
        {
            foreach (var p in Providers.All) Assert.Equal(p.Key, ProviderSkins.For(p).Key);
        }

        [Fact]
        public void Netflix_rows_are_in_its_order_and_names()
        {
            var s = ProviderSkins.For(Providers.ByKey("netflix")!);
            Assert.Equal(new[] { ProviderRowKind.ContinueWatching, ProviderRowKind.Top10, ProviderRowKind.Trending, ProviderRowKind.New, ProviderRowKind.Genre }, s.RowOrder);
            Assert.Equal("Continue Watching", s.RowNames[ProviderRowKind.ContinueWatching]);
            Assert.Equal("Trending Now", s.RowNames[ProviderRowKind.Trending]);
            Assert.Equal("New Releases", s.RowNames[ProviderRowKind.New]);
            Assert.Equal("Top 10 TV Shows in the UK Today", s.RowNames[ProviderRowKind.Top10]);
            Assert.False(s.RowNames.ContainsKey(ProviderRowKind.Genre));
            Assert.Equal(Color.Parse("#141414"), s.Ground);
            Assert.Equal(Color.Parse("#E50914"), s.Accent);
            Assert.Equal(new TileStyle(4, Color.Parse("#FFFFFF"), true, false, Color.Parse("#E50914")), s.Tiles);
            Assert.Equal(HeroStyle.FullBleed, s.Hero);
            Assert.Equal(OpeningStyle.NetflixN, s.Opening);
            Assert.Equal("N {0}", s.Eyebrow);
            Assert.Equal(new[] { "Home", "TV Shows", "Films", "My List" }, s.MenuWords);
        }

        [Fact]
        public void The_other_skins_follow_the_table()
        {
            var disney = ProviderSkins.For(Providers.ByKey("disney")!);
            Assert.True(disney.RadialGround);
            Assert.Equal(Color.Parse("#1F2A4D"), disney.Ground);
            Assert.Equal(Color.Parse("#040714"), disney.GroundEnd);
            Assert.Equal(OpeningStyle.Sparkle, disney.Opening);
            Assert.Equal(ProviderRowKind.BrandTiles, disney.RowOrder[0]);
            Assert.Null(disney.Eyebrow);
            var iplayer = ProviderSkins.For(Providers.ByKey("iplayer")!);
            Assert.Equal(new TileStyle(0, Color.Parse("#FF4C98"), false, false, Color.Parse("#FF4C98")), iplayer.Tiles);
            Assert.Equal(HeroStyle.Split, iplayer.Hero);
            Assert.Equal("Channels", iplayer.RowNames[ProviderRowKind.LiveChannels]);
            Assert.Empty(iplayer.MenuWords);
            var c4 = ProviderSkins.For(Providers.ByKey("channel4")!);
            Assert.Equal(new[] { ProviderRowKind.Trending, ProviderRowKind.ContinueWatching, ProviderRowKind.LiveChannels, ProviderRowKind.New, ProviderRowKind.Genre }, c4.RowOrder);
            Assert.Equal("Box sets", c4.RowNames[ProviderRowKind.Trending]);
            Assert.Equal(HeroStyle.FullWidth, c4.Hero);
            Assert.Equal(OpeningStyle.LogoFade, ProviderSkins.For(Providers.ByKey("prime")!).Opening);
            Assert.Equal("Top 10 in the UK", ProviderSkins.For(Providers.ByKey("prime")!).RowNames[ProviderRowKind.Top10]);
            Assert.Equal("Live now", ProviderSkins.For(Providers.ByKey("itvx")!).RowNames[ProviderRowKind.LiveChannels]);
        }
    }
}
