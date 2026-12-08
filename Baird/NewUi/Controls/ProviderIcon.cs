using System;
using System.Collections.Concurrent;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Baird.NewUi.Theme;
using Baird.NewUi.Model;

namespace Baird.NewUi.Controls
{
    /// <summary>A provider's round icon: its bundled logo at 86%, on its background colour (cover-filled for Disney+ and iPlayer).</summary>
    public static class ProviderIcon
    {
        public static Control Create(Provider p, double size)
        {
            var logo = LoadLogo(p.Key);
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
                Background = new SolidColorBrush(p.Background),
                Child = grid,
            };
        }

        private static readonly ConcurrentDictionary<string, Bitmap> Logos = new();

        /// <summary>The decoded logo, shared by every icon for the key (decoded once).</summary>
        internal static Bitmap LoadLogo(string key) => Logos.GetOrAdd(key, k =>
        {
            using var stream = AssetLoader.Open(ProviderAssets.Logo(k));
            return new Bitmap(stream);
        });
    }
}
