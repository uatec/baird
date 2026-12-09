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

        [Theory]
        [InlineData("disney", "opening-disney.wav")]
        [InlineData("itvx", "opening-itvx.wav")]
        [InlineData("channel4", "opening-channel4.wav")]
        [InlineData("prime", "opening-prime.wav")]
        public void Each_service_with_an_opening_sound_has_its_own_file(string key, string file)
        {
            var path = ProviderAssets.OpeningSound(key);
            Assert.NotNull(path);
            Assert.Equal(file, Path.GetFileName(path));
            Assert.True(File.Exists(path));
        }

        [Fact]
        public void Iplayer_has_no_opening_sound() => Assert.Null(ProviderAssets.OpeningSound("iplayer")); // the real ident is silent

        [Fact]
        public void Opening_sound_is_looked_for_in_brew_libexec_before_beside_baird()
        {
            Assert.Equal("/home/linuxbrew/.linuxbrew/opt/baird/libexec/Assets/Sounds", ProviderAssets.SoundDirectories[0]);
            Assert.Equal(Path.Combine(AppContext.BaseDirectory, "Assets", "Sounds"), ProviderAssets.SoundDirectories[1]);

            var root = Path.Combine(Path.GetTempPath(), "baird-sounds-" + Guid.NewGuid().ToString("N"));
            var libexec = Path.Combine(root, "libexec");
            var beside = Path.Combine(root, "beside");
            var missing = Path.Combine(root, "missing");
            Directory.CreateDirectory(libexec);
            Directory.CreateDirectory(beside);
            try
            {
                File.WriteAllText(Path.Combine(beside, "netflix-tadum.wav"), "");
                Assert.Equal(Path.Combine(beside, "netflix-tadum.wav"), ProviderAssets.OpeningSound("netflix", new[] { missing, libexec, beside }));
                File.WriteAllText(Path.Combine(libexec, "netflix-tadum.wav"), "");
                Assert.Equal(Path.Combine(libexec, "netflix-tadum.wav"), ProviderAssets.OpeningSound("netflix", new[] { missing, libexec, beside }));
                Assert.Null(ProviderAssets.OpeningSound("netflix", new[] { missing }));
                Assert.Null(ProviderAssets.OpeningSound("disney", new[] { libexec, beside }));
            }
            finally { Directory.Delete(root, true); }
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
            Assert.NotNull(ProviderAssets.Wordmark("disney"));
        }
    }
}
