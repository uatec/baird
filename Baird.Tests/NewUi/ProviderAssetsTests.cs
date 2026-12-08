using System;
using System.IO;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Platform;
using Baird.NewUi.Theme;
using Xunit;

namespace Baird.Tests.NewUi
{
    public class ProviderAssetsTests
    {
        private static readonly string[] Keys = { "netflix", "disney", "iplayer", "itvx", "channel4", "prime" };

        [AvaloniaTheory]
        [InlineData("netflix")]
        [InlineData("disney")]
        [InlineData("iplayer")]
        [InlineData("itvx")]
        [InlineData("channel4")]
        [InlineData("prime")]
        public void Every_provider_has_a_logo(string key) => Assert.True(AssetLoader.Exists(ProviderAssets.Logo(key)));

        [AvaloniaTheory]
        [InlineData("netflix", "Netflix Sans")]
        [InlineData("disney", "Inspire")]
        [InlineData("iplayer", "BBC Reith Sans")]
        [InlineData("itvx", "Instrument Sans")]
        [InlineData("channel4", "Instrument Sans")]
        [InlineData("prime", "Amazon Ember")]
        public void Title_and_body_fonts_resolve_to_the_expected_bundled_typeface(string key, string family)
        {
            foreach (var font in new[] { ProviderAssets.TitleFont(key), ProviderAssets.BodyFont(key) })
            {
                Assert.True(FontManager.Current.TryGetGlyphTypeface(new Typeface(font), out var glyphs));
                Assert.Equal(family, glyphs.FamilyName);
            }
        }

        [Fact]
        public void Netflix_has_an_opening_sound_file_on_disk()
        {
            var path = ProviderAssets.OpeningSound("netflix");
            Assert.NotNull(path);
            Assert.True(File.Exists(path));
        }

        [AvaloniaFact]
        public void Wordmarks_that_exist_load()
        {
            foreach (var key in Keys)
            {
                var w = ProviderAssets.Wordmark(key);
                if (w != null) Assert.True(AssetLoader.Exists(w), key);
            }
            Assert.NotNull(ProviderAssets.Wordmark("netflix"));
            Assert.NotNull(ProviderAssets.Wordmark("prime"));
            Assert.NotNull(ProviderAssets.Wordmark("itvx"));
        }
    }
}
