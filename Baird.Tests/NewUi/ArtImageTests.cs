using Avalonia.Controls;
using Avalonia.LogicalTree;
using System.Linq;
using System;
using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Baird.NewUi.Controls;
using Baird.NewUi.Model;
using Xunit;

namespace Baird.Tests.NewUi
{
    public class ArtImageTests
    {
        private static WriteableBitmap Bmp(int w, int h) => new(new PixelSize(w, h), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);

        [AvaloniaFact]
        public void A_landscape_picture_fills_the_space()
        {
            var art = new ArtImage();
            art.Show(Bmp(1280, 720));
            Assert.False(art.IsPoster);
            Assert.Equal(Stretch.UniformToFill, art.Main.Stretch);
        }

        [AvaloniaFact]
        public void A_portrait_poster_is_shown_whole_over_a_dimmed_fill_so_nothing_is_cropped()
        {
            var art = new ArtImage();
            art.Show(Bmp(1280, 1920));
            Assert.True(art.IsPoster);
            Assert.Equal(Stretch.Uniform, art.Main.Stretch);
            Assert.Equal(Avalonia.Layout.HorizontalAlignment.Right, art.Main.HorizontalAlignment);
            Assert.True(art.Backdrop.IsVisible);
            Assert.True(art.Backdrop.Opacity < 0.6);
        }

        [AvaloniaFact]
        public void A_picture_the_loader_already_has_is_drawn_at_once_with_no_fade()
        {
            var bmp = Bmp(16, 9);
            var was = ImageCache.Memory;
            ImageCache.Memory = url => url == "http://img/decoded" ? bmp : null;
            try
            {
                var art = new ArtImage("http://img/decoded");
                Assert.Same(bmp, art.Main.Source);
                Assert.Equal(1, art.Opacity);
            }
            finally { ImageCache.Memory = was; }
        }

        [AvaloniaFact]
        public void A_new_picture_fades_in_over_the_old_one_never_from_nothing()
        {
            Bitmap old = Bmp(16, 9), next = Bmp(16, 9);
            var was = ImageCache.Memory;
            ImageCache.Memory = url => url == "http://img/1" ? old : url == "http://img/2" ? next : null;
            try
            {
                var art = new ArtImage("http://img/1");
                art.SetUrl("http://img/1");                    // the same picture: nothing happens
                Assert.Null(art.Previous);
                art.SetUrl("http://img/not-loaded-yet");       // still loading: the old picture stays up meanwhile
                Assert.Same(old, art.Main.Source);
                Assert.Equal(1, art.Opacity);
                art.SetUrl("http://img/2");
                Assert.Same(next, art.Main.Source);
                Assert.Same(old, art.Previous!.Main.Source);   // underneath, while the new one fades in over it
                Assert.Equal(1, art.Opacity);
            }
            finally { ImageCache.Memory = was; }
        }

        [AvaloniaFact]
        public void A_channels_tile_is_what_is_on_with_the_channel_plainly_over_it_and_its_progress_from_the_guide()
        {
            var now = DateTimeOffset.Now;
            var bbcOne = new Channel("ch1", "101", "BBC One", null, "http://tvh/1");
            HomeCard Ch(string prog, string? img = "set") => new(CardKind.Channel, "ch1", bbcOne.Label, prog, null, 0.1, "live", "TV", PlayVia.Mpv, "http://tvh/1", Channel: bbcOne,
                Programme: new Programme(prog, "ch1", prog, null, null, now.AddMinutes(-20), now.AddMinutes(20), ImageUrl: img == null ? null : "http://img/" + prog));
            var card = new Card(Ch("Pointless"), CardShape.Wide);
            string[] Words() => card.GetLogicalDescendants().OfType<TextBlock>().Where(t => t.IsVisible).Select(t => t.Text ?? "").ToArray();
            Assert.Equal("http://img/Pointless", card.Picture.Url);  // the picture of what's on
            Assert.True(card.LogoPlate.IsVisible);                    // and over it, on a plate, the channel (no logo here: its name)
            Assert.Equal("BBC One", Assert.IsType<TextBlock>(card.LogoPlate.Child).Text);
            Assert.NotNull(card.LogoPlate.Background);
            Assert.Contains("101", Words());
            Assert.Contains("● Live", Words());
            Assert.Contains(Words(), w => w.StartsWith("Now: Pointless · ", StringComparison.Ordinal) && w.EndsWith(" min left", StringComparison.Ordinal));
            Assert.Equal(0.5, card.ShownProgress!.Value, 2);         // halfway, by the guide's times, not the 0.1 it was given
            card.Update(Ch("Eggheads"));
            Assert.Contains(Words(), w => w.StartsWith("Now: Eggheads", StringComparison.Ordinal)); // the next programme, in place
            Assert.Equal("http://img/Eggheads", card.Picture.Url);
            card.Update(Ch("Quiz", img: null));                      // no picture: the channel alone, its name in the middle
            Assert.Null(card.Picture.Url);
            Assert.False(card.LogoPlate.IsVisible);
        }

        [AvaloniaFact]
        public void A_logo_sits_on_a_plate_over_the_picture_and_in_the_middle_without_one()
        {
            var now = DateTimeOffset.Now;
            var c4 = new Channel("c4", "104", "Channel 4", "http://logo/c4", "http://tvh/4");
            HomeCard Ch(string? img) => new(CardKind.Channel, "c4", c4.Label, "Film", c4.LogoUrl, null, "live", "TV", PlayVia.Mpv, c4.StreamUrl, Channel: c4,
                Programme: new Programme("p", "c4", "Film", null, null, now.AddMinutes(-5), now.AddMinutes(85), ImageUrl: img));
            var card = new Card(Ch("http://img/film"), CardShape.Wide);
            Assert.IsType<Image>(card.LogoPlate.Child);
            Assert.Equal((HorizontalAlignment.Left, VerticalAlignment.Bottom), (card.LogoPlate.HorizontalAlignment, card.LogoPlate.VerticalAlignment));
            Assert.NotNull(card.LogoPlate.Background);
            card.Update(Ch(null));
            Assert.Equal((HorizontalAlignment.Center, VerticalAlignment.Center), (card.LogoPlate.HorizontalAlignment, card.LogoPlate.VerticalAlignment));
            Assert.Null(card.LogoPlate.Background);
        }

        [Fact]
        public void A_programme_on_a_channel_is_as_far_through_as_the_guide_says_and_nothing_once_over()
        {
            var now = DateTimeOffset.Now;
            var ch = new Channel("c", "1", "C", null, "");
            var card = new HomeCard(CardKind.Channel, "c", "C", null, null, 0.9, "live", "TV", PlayVia.Mpv, Channel: ch,
                Programme: new Programme("p", "c", "P", null, null, now.AddMinutes(-15), now.AddMinutes(45)));
            Assert.Equal(0.25, card.ProgressAt(now)!.Value, 3);
            Assert.Null(card.ProgressAt(now.AddHours(1)));                                 // over
            Assert.Equal(0.9, (card with { Channel = null, Programme = null }).ProgressAt(now)); // not a programme: as given
        }
    }
}
