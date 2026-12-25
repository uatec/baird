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
            Assert.Equal(new[] { "Home", "TV Shows", "Films", "My List" }, s.Menu.Select(m => m.Label));
        }

        [Fact]
        public void The_other_skins_follow_the_table()
        {
            var disney = ProviderSkins.For(Providers.ByKey("disney")!);
            Assert.True(disney.RadialGround);
            Assert.Equal(Color.Parse("#1F2A4D"), disney.Ground);
            Assert.Equal(Color.Parse("#040714"), disney.GroundEnd);
            Assert.Equal(OpeningStyle.DisneyArc, disney.Opening);
            Assert.Equal(ProviderRowKind.BrandTiles, disney.RowOrder[0]);
            Assert.Null(disney.Eyebrow);
            var iplayer = ProviderSkins.For(Providers.ByKey("iplayer")!);
            Assert.Equal(new TileStyle(0, Color.Parse("#FF4C98"), false, false, Color.Parse("#FF4C98")), iplayer.Tiles);
            Assert.Equal(HeroStyle.Split, iplayer.Hero);
            Assert.Equal("Channels", iplayer.RowNames[ProviderRowKind.LiveChannels]);
            Assert.Empty(iplayer.Menu);
            Assert.Equal(OpeningStyle.IPlayer2022, iplayer.Opening);
            Assert.Equal(OpeningStyle.Itvx, ProviderSkins.For(Providers.ByKey("itvx")!).Opening);
            var c4 = ProviderSkins.For(Providers.ByKey("channel4")!);
            Assert.Equal(new[] { ProviderRowKind.Trending, ProviderRowKind.ContinueWatching, ProviderRowKind.LiveChannels, ProviderRowKind.New, ProviderRowKind.Genre }, c4.RowOrder);
            Assert.Equal("Box sets", c4.RowNames[ProviderRowKind.Trending]);
            Assert.Equal(HeroStyle.FullWidth, c4.Hero);
            Assert.Equal(OpeningStyle.Channel4Blocks, c4.Opening);
            Assert.Equal(OpeningStyle.PrimeArcs, ProviderSkins.For(Providers.ByKey("prime")!).Opening);
            // Each its own, but Tubi's: none was designed for it, so it has the plain wordmark fade.
            Assert.All(Providers.All.Where(p => p.Key != "tubi"), p => Assert.NotEqual(OpeningStyle.LogoFade, ProviderSkins.For(p).Opening));
            Assert.Equal(OpeningStyle.LogoFade, ProviderSkins.For(Providers.ByKey("tubi")!).Opening);
            Assert.Equal("Top 10 in the UK", ProviderSkins.For(Providers.ByKey("prime")!).RowNames[ProviderRowKind.Top10]);
            Assert.Equal("Live now", ProviderSkins.For(Providers.ByKey("itvx")!).RowNames[ProviderRowKind.LiveChannels]);
        }

        private static MenuItem M(string label, MenuTarget target) => new(label, target);

        [Fact]
        public void Menus_match_the_owner_table()
        {
            MenuItem[] Menu(string key) => ProviderSkins.For(Providers.ByKey(key)!).Menu.ToArray();
            Assert.Equal(new[] { M("Home", MenuTarget.Home), M("TV Shows", MenuTarget.Series), M("Films", MenuTarget.Films), M("My List", MenuTarget.Watchlist) }, Menu("netflix"));
            Assert.Equal(new[] { M("HOME", MenuTarget.Home), M("SEARCH", MenuTarget.Search), M("WATCHLIST", MenuTarget.Watchlist), M("ORIGINALS", MenuTarget.Originals),
                M("MOVIES", MenuTarget.Films), M("SERIES", MenuTarget.Series) }, Menu("disney"));
            Assert.Equal(new[] { M("Home", MenuTarget.Home), M("Live", MenuTarget.Live), M("Categories", MenuTarget.Categories), M("Box sets", MenuTarget.Series),
                M("My ITVX", MenuTarget.Watchlist) }, Menu("itvx"));
            Assert.Equal(new[] { M("Home", MenuTarget.Home), M("Box sets", MenuTarget.Series), M("Categories", MenuTarget.Categories), M("Live", MenuTarget.Live) }, Menu("channel4"));
            Assert.Equal(new[] { M("Home", MenuTarget.Home), M("Films", MenuTarget.Films), M("TV shows", MenuTarget.Series) }, Menu("prime"));
            Assert.Empty(Menu("iplayer")); // its category pills are its menu
        }

        [Fact]
        public void Removed_words_are_gone()
        {
            var labels = Providers.All.SelectMany(p => ProviderSkins.For(p).Menu.Select(m => (p.Key, m.Label))).ToList();
            Assert.DoesNotContain(("channel4", "Coming soon"), labels);
            Assert.DoesNotContain(("prime", "Live TV"), labels);
            Assert.DoesNotContain(("prime", "Subscriptions"), labels);
        }
    }
}
