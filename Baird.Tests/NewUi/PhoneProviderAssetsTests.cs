using System;
using System.Linq;
using Avalonia.Headless.XUnit;
using Baird.NewUi.Remote;
using Xunit;

namespace Baird.Tests.NewUi
{
    /// <summary>The services' logos and fonts a paired phone may fetch: a fixed set of names, nothing else.</summary>
    public class PhoneProviderAssetsTests
    {
        [AvaloniaTheory]
        [InlineData("netflix")]
        [InlineData("disney")]
        [InlineData("iplayer")]
        [InlineData("itvx")]
        [InlineData("channel4")]
        [InlineData("prime")]
        public void Logo_for_each_provider_is_a_png(string key)
        {
            var logo = PhoneProviderAssets.Read(key, "logo.png");
            Assert.NotNull(logo);
            Assert.Equal("image/png", logo!.Value.Mime);
            Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, logo.Value.Bytes.Take(4).ToArray());
        }

        [AvaloniaFact]
        public void Unknown_key_or_name_is_null()
        {
            Assert.Null(PhoneProviderAssets.Read("hbo", "logo.png"));
            Assert.Null(PhoneProviderAssets.Read("netflix", "../Baird.dll"));
            Assert.Null(PhoneProviderAssets.Read("netflix", ""));
            Assert.Null(PhoneProviderAssets.Read("iplayer", "wordmark.png"));
            Assert.Null(PhoneProviderAssets.Read("itvx", "title.ttf"));
        }

        [AvaloniaFact]
        public void Netflix_fonts_are_listed_and_readable()
        {
            var fonts = PhoneProviderAssets.Fonts("netflix");
            Assert.Equal(new[] { 400, 700 }, fonts.Select(f => f.Weight).ToArray());
            Assert.All(fonts, f => Assert.Equal("Netflix Sans", f.Family));
            foreach (var f in fonts)
                Assert.True(PhoneProviderAssets.Read("netflix", f.Name)!.Value.Bytes.Length > 1000);
            Assert.NotNull(PhoneProviderAssets.Read("netflix", "body.ttf"));
        }

        [AvaloniaFact]
        public void Disney_bold_is_otf_and_itvx_and_channel4_fall_back_to_the_app_font()
        {
            Assert.Equal("font/otf", PhoneProviderAssets.Read("disney", PhoneProviderAssets.Fonts("disney")[1].Name)!.Value.Mime);
            foreach (var key in new[] { "itvx", "channel4" })
            {
                Assert.Empty(PhoneProviderAssets.Fonts(key));
                Assert.NotNull(PhoneProviderAssets.Read(key, "body.ttf"));
            }
        }

        [Fact]
        public void An_asset_that_fails_to_open_is_not_found_rather_than_an_error()
        {
            Assert.Null(PhoneProviderAssets.Load("avares://Baird/Assets/x.png", "image/png", _ => throw new InvalidOperationException("no locator")));
            Assert.Null(PhoneProviderAssets.Load("avares://Baird/Assets/x.png", "image/png", _ => throw new System.IO.IOException("read failed")));
            Assert.Null(PhoneProviderAssets.Load("avares://Baird/Assets/x.png", "image/png", _ => throw new System.IO.FileNotFoundException()));
            Assert.Equal(new byte[] { 7 }, PhoneProviderAssets.Load("avares://Baird/Assets/x.png", "image/png", _ => new System.IO.MemoryStream(new byte[] { 7 }))!.Value.Bytes);
        }
    }
}
