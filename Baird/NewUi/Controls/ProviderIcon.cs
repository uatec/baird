using System;
using System.Collections.Concurrent;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using PixelFormat = Avalonia.Platform.PixelFormat;
using Baird.NewUi.Theme;
using Baird.NewUi.Model;

namespace Baird.NewUi.Controls
{
    /// <summary>
    /// A provider's round icon: its bundled logo at 86%, over the logo's own background (its corner colour, so a logo drawn on
    /// a coloured square reads as a circle, not a stamp), cover-filled behind for Disney+ and iPlayer (whose grounds are gradients).
    /// </summary>
    public static class ProviderIcon
    {
        public static Control Create(Provider p, double size)
        {
            var logo = LoadLogo(p.Key);
            var ground = LogoGround(p.Key) ?? p.Background;
            var inner = Math.Round(size * 0.86);
            var grid = new Grid();
            if (p.Key is "disney" or "iplayer")
                grid.Children.Add(new Image { Source = logo, Stretch = Stretch.UniformToFill });
            grid.Children.Add(new Image
            {
                Source = logo,
                Width = inner,
                Height = inner,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            });
            return new Border
            {
                Name = $"provider-icon:{p.Key}",
                Width = size,
                Height = size,
                CornerRadius = new CornerRadius(size / 2),
                ClipToBounds = true,
                Background = new SolidColorBrush(ground),
                Child = grid,
            };
        }

        private static readonly ConcurrentDictionary<string, Bitmap> Logos = new();
        private static readonly ConcurrentDictionary<string, Color?> Grounds = new();

        /// <summary>The decoded logo, shared by every icon for the key (decoded once).</summary>
        internal static Bitmap LoadLogo(string key) => Logos.GetOrAdd(key, k =>
        {
            using var stream = AssetLoader.Open(ProviderAssets.Logo(k));
            return new Bitmap(stream);
        });

        /// <summary>The logo's own background: its top-left pixel, read once per key; null if it can't be read.</summary>
        internal static Color? LogoGround(string key) => Grounds.GetOrAdd(key, k =>
        {
            try { return CornerColour(LoadLogo(k)); }
            catch (Exception ex) { Console.WriteLine($"[ProviderIcon] {k} ground: {ex.Message}"); return null; }
        });

        private static unsafe Color? CornerColour(Bitmap bitmap)
        {
            byte* px = stackalloc byte[4];
            bitmap.CopyPixels(new PixelRect(0, 0, 1, 1), (IntPtr)px, 4, 4);
            byte b0 = px[0], b1 = px[1], b2 = px[2], a = px[3];
            if (bitmap.Format == PixelFormat.Bgra8888) return Color.FromArgb(a, b2, b1, b0);
            if (bitmap.Format == PixelFormat.Rgba8888) return Color.FromArgb(a, b0, b1, b2);
            return null;
        }
    }
}
