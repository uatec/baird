using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Baird.NewUi.Shell;
using Baird.NewUi.Theme;

namespace Baird.NewUi.Controls
{
    /// <summary>
    /// Artwork that respects its shape. A landscape picture fills the space. A portrait poster (most guide pictures) is
    /// shown whole on the right, over a dimmed, zoomed copy of itself for colour, so faces and titles are never cropped.
    /// The first picture fades in once loaded (at once if it's already in memory). A later picture (<see cref="SetUrl"/>)
    /// fades in over the one before, which stays up until then, so a change never dips to what's underneath.
    /// </summary>
    public sealed class ArtImage : Panel
    {
        public Image Backdrop { get; } = new() { Stretch = Stretch.UniformToFill, IsVisible = false, Opacity = 0.35 };
        public Image Main { get; } = new() { Stretch = Stretch.UniformToFill };
        public bool IsPoster { get; private set; }
        /// <summary>The picture being replaced, shown underneath while the new one fades in over it.</summary>
        public ArtImage? Previous { get; private set; }
        /// <summary>The picture asked for (it may still be loading).</summary>
        public string? Url { get; private set; }

        private readonly Panel _pic = new();
        private int _swaps;

        /// <summary>Called with the picture's shape once known (e.g. to change the scrim).</summary>
        public event Action<bool>? Shown;

        public ArtImage()
        {
            ClipToBounds = true;
            Opacity = 0;
            Motion.Animate(this, T.Slow);
            _pic.Children.Add(Backdrop);
            _pic.Children.Add(Main);
            Children.Add(_pic);
        }

        public ArtImage(string url) : this() => SetUrl(url);

        /// <summary>Show this picture instead; nothing happens if it's the one already asked for.</summary>
        public void SetUrl(string? url)
        {
            if (url == Url) return;
            Url = url;
            if (string.IsNullOrEmpty(url))
            {
                Opacity = 0; // no picture now: fades back to what's underneath
                return;
            }
            if (ImageCache.Now(url) is { } ready) { Swap(ready, atOnce: true); return; }
            _ = LoadAsync(url);
        }

        private async Task LoadAsync(string url)
        {
            try
            {
                var bmp = await AsyncImageLoader.ImageLoader.AsyncImageLoader.ProvideImageAsync(url).ConfigureAwait(false);
                if (bmp != null) Dispatcher.UIThread.Post(() => { if (Url == url) Swap(bmp, atOnce: false); });
            }
            catch (Exception ex) { Console.WriteLine($"[ArtImage] {url}: {ex.Message}"); }
        }

        private void Swap(Bitmap bmp, bool atOnce)
        {
            if (Main.Source is Bitmap old && Opacity > 0 && !ReferenceEquals(old, bmp))
            {
                // A picture is showing: keep a copy of it underneath and fade the new one in over it.
                if (Previous != null) Children.Remove(Previous);
                var prev = Previous = new ArtImage { Transitions = null };
                prev.Show(old);
                Children.Insert(0, prev);
                _pic.Transitions = null;
                _pic.Opacity = 0;
                Show(bmp);
                Motion.Animate(_pic, T.Slow);
                _pic.Opacity = 1;
                var swap = ++_swaps;
                DispatcherTimer.RunOnce(() => { if (swap != _swaps) return; Children.Remove(prev); Previous = null; }, T.Slow + TimeSpan.FromMilliseconds(100));
                return;
            }
            if (Opacity == 0 && atOnce)
            {
                // Already in memory: drawn at once, no fade (a picture it has shown before never flashes).
                Transitions = null;
                Show(bmp);
                Motion.Animate(this, T.Slow);
                return;
            }
            Show(bmp);
        }

        public void Show(Bitmap bmp)
        {
            IsPoster = bmp.Size.Height > bmp.Size.Width * 1.1;
            Main.Source = bmp;
            if (IsPoster)
            {
                Backdrop.Source = bmp;
                Backdrop.IsVisible = true;
                Main.Stretch = Stretch.Uniform;
                Main.HorizontalAlignment = HorizontalAlignment.Right;
                Main.VerticalAlignment = VerticalAlignment.Stretch;
            }
            else
            {
                Backdrop.IsVisible = false;
                Main.Stretch = Stretch.UniformToFill;
                Main.HorizontalAlignment = HorizontalAlignment.Stretch;
            }
            Opacity = 1;
            Shown?.Invoke(IsPoster);
        }
    }
}
