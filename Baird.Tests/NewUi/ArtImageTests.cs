using Avalonia.Controls;
using Avalonia.LogicalTree;
using System.Linq;
using System;
using Avalonia;
using Avalonia.Headless.XUnit;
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
        public void A_channels_tile_is_the_channel_with_whats_on_under_it()
        {
            var now = DateTimeOffset.Now;
            var bbcOne = new Channel("ch1", "101", "BBC One", null, "http://tvh/1");
            HomeCard Ch(string prog) => new(CardKind.Channel, "ch1", bbcOne.Label, prog, null, 0.5, "live", "TV", PlayVia.Mpv, "http://tvh/1", Channel: bbcOne,
                Programme: new Programme(prog, "ch1", prog, null, null, now.AddMinutes(-20), now.AddMinutes(12), ImageUrl: "http://img/" + prog));
            var card = new Card(Ch("Pointless"), CardShape.Wide);
            string[] Words() => card.GetLogicalDescendants().OfType<TextBlock>().Where(t => t.IsVisible).Select(t => t.Text ?? "").ToArray();
            Assert.Null(card.Picture.Url);           // no picture of the programme: the tile is the channel (its logo, or its name, on its colours)
            Assert.Contains("101", Words());         // its number
            Assert.Contains("● Live", Words());
            Assert.Contains("BBC One", Words());     // named under the tile
            Assert.Contains(Words(), w => w.StartsWith("Now: Pointless · ", StringComparison.Ordinal) && w.EndsWith(" min left", StringComparison.Ordinal));
            card.Update(Ch("Eggheads"));
            Assert.Contains(Words(), w => w.StartsWith("Now: Eggheads", StringComparison.Ordinal)); // the next programme, in place
            Assert.Null(card.Picture.Url);
        }
    }
}
