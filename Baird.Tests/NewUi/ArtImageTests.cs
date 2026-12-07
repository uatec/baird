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
        public void A_channels_card_takes_its_next_programme_in_place()
        {
            Bitmap first = Bmp(16, 9), second = Bmp(16, 9);
            var was = ImageCache.Memory;
            ImageCache.Memory = url => url == "http://img/p1" ? first : url == "http://img/p2" ? second : null;
            try
            {
                HomeCard Ch(string prog) => new(CardKind.Channel, "ch1", "101  BBC One", prog, null, 0.5, "live", "TV", PlayVia.Mpv, "http://tvh/1",
                    Programme: new Programme(prog, "ch1", prog, null, null, DateTimeOffset.Now, DateTimeOffset.Now.AddHours(1), ImageUrl: "http://img/" + prog));
                var card = new Card(Ch("p1"), CardShape.Wide);
                var picture = card.Picture;
                Assert.Same(first, picture.Main.Source);
                card.Update(Ch("p2"));
                Assert.Same(picture, card.Picture);                 // the same picture control, not a new one fading in from nothing
                Assert.Same(second, picture.Main.Source);
                Assert.Same(first, picture.Previous!.Main.Source);  // the new programme's picture crossfades over the old
                Assert.Equal("p2", card.Data.Sublabel);
            }
            finally { ImageCache.Memory = was; }
        }
    }
}
