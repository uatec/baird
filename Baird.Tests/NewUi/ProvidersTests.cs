using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Baird.NewUi.Controls;
using Baird.NewUi.Model;
using Xunit;

namespace Baird.Tests.NewUi
{
    public class ProvidersTests
    {
        [Fact]
        public void Providers_are_in_the_agreed_order() =>
            Assert.Equal(new[] { "netflix", "disney", "iplayer", "itvx", "channel4", "prime", "tubi" }, Providers.All.Select(p => p.Key));

        [Fact]
        public void Tmdb_ids_match_the_watch_providers() =>
            Assert.Equal(new[] { 8, 337, 38, 41, 103, 9, Providers.NoTmdb }, Providers.All.Select(p => p.TmdbId));

        [Theory]
        [InlineData("Netflix", "netflix")]
        [InlineData("Disney+", "disney")]
        [InlineData("BBC iPlayer", "iplayer")]
        [InlineData("ITVX", "itvx")]
        [InlineData("Channel 4", "channel4")]
        [InlineData("Tubi", "tubi")]
        [InlineData("Netflix: Stranger Things", "netflix")]
        public void ForSource_finds_the_provider(string source, string key) => Assert.Equal(key, Providers.ForSource(source)?.Key);

        [Theory]
        [InlineData("Jellyfin")]
        [InlineData("YouTube")]
        [InlineData("TV")]
        [InlineData("Seerr")]
        [InlineData(null)]
        public void ForSource_is_null_for_other_sources(string? source) => Assert.Null(Providers.ForSource(source));

        [Fact]
        public void Prime_is_tmdb_9() => Assert.Equal(9, Providers.ByKey("prime")!.TmdbId);

        [Fact]
        public void Prime_Video_service_is_prime() => Assert.Equal("prime", Providers.ForService("Prime Video")?.Key);

        [AvaloniaFact]
        public void Icon_draws_the_logo_at_86_percent()
        {
            var icon = (Border)ProviderIcon.Create(Providers.ByKey("netflix")!, 200);
            var img = icon.GetVisualDescendants().OfType<Image>().First(i => i.Width == 172);
            Assert.Equal(172, img.Height);
            Assert.IsAssignableFrom<Avalonia.Media.Imaging.Bitmap>(img.Source);
        }

        [AvaloniaFact]
        public void Icons_for_the_same_provider_share_one_bitmap()
        {
            var p = Providers.ByKey("netflix")!;
            var a = ((Border)ProviderIcon.Create(p, 100)).GetVisualDescendants().OfType<Image>().First();
            var b = ((Border)ProviderIcon.Create(p, 60)).GetVisualDescendants().OfType<Image>().First();
            Assert.Same(a.Source, b.Source);
        }

        /// <summary>Each logo's top-left pixel, as bundled (read with PIL).</summary>
        [AvaloniaTheory]
        [InlineData("netflix", "#000000")]
        [InlineData("disney", "#01202D")]
        [InlineData("iplayer", "#2C292A")]
        [InlineData("itvx", "#DEEB52")]
        [InlineData("channel4", "#1E1E1E")]
        [InlineData("prime", "#FFFFFF")]
        public void Icon_circle_is_filled_with_the_logos_own_corner_colour(string key, string corner)
        {
            var icon = (Border)ProviderIcon.Create(Providers.ByKey(key)!, 100);
            var want = Avalonia.Media.Color.Parse(corner);
            var got = Assert.IsType<Avalonia.Media.SolidColorBrush>(icon.Background).Color;
            // within a step or two of rounding in the decoder
            Assert.True(System.Math.Abs(want.R - got.R) <= 2 && System.Math.Abs(want.G - got.G) <= 2 && System.Math.Abs(want.B - got.B) <= 2 && got.A == 255, $"{key}: {got} vs {want}");
        }

        [AvaloniaFact]
        public void Disney_and_iplayer_icons_keep_their_cover_filled_logo_behind()
        {
            foreach (var key in new[] { "disney", "iplayer" })
                Assert.Contains(((Border)ProviderIcon.Create(Providers.ByKey(key)!, 100)).GetVisualDescendants().OfType<Image>(), i => i.Stretch == Avalonia.Media.Stretch.UniformToFill);
            Assert.DoesNotContain(((Border)ProviderIcon.Create(Providers.ByKey("itvx")!, 100)).GetVisualDescendants().OfType<Image>(), i => i.Stretch == Avalonia.Media.Stretch.UniformToFill);
        }

        [AvaloniaFact]
        public void Icon_is_a_circle_of_the_given_size()
        {
            var icon = (Border)ProviderIcon.Create(Providers.ByKey("netflix")!, 200);
            Assert.Equal(200, icon.Width);
            Assert.Equal(200, icon.Height);
            Assert.Equal(new CornerRadius(100), icon.CornerRadius);
        }
    }
}
