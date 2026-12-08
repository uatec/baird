using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Baird.NewUi.Controls;
using Baird.NewUi.Model;
using Xunit;

namespace Baird.Tests.NewUi
{
    public class ProvidersTests
    {
        [Fact]
        public void Providers_are_in_the_agreed_order() =>
            Assert.Equal(new[] { "netflix", "disney", "iplayer", "itvx", "channel4" }, Providers.All.Select(p => p.Key));

        [Fact]
        public void Tmdb_ids_match_the_watch_providers() =>
            Assert.Equal(new[] { 8, 337, 38, 41, 103 }, Providers.All.Select(p => p.TmdbId));

        [Theory]
        [InlineData("Netflix", "netflix")]
        [InlineData("Disney+", "disney")]
        [InlineData("BBC iPlayer", "iplayer")]
        [InlineData("ITVX", "itvx")]
        [InlineData("Channel 4", "channel4")]
        [InlineData("Netflix: Stranger Things", "netflix")]
        public void ForSource_finds_the_provider(string source, string key) => Assert.Equal(key, Providers.ForSource(source)?.Key);

        [Theory]
        [InlineData("Jellyfin")]
        [InlineData("YouTube")]
        [InlineData("TV")]
        [InlineData("Seerr")]
        [InlineData(null)]
        public void ForSource_is_null_for_other_sources(string? source) => Assert.Null(Providers.ForSource(source));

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
