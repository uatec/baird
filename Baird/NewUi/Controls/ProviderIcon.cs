using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Baird.NewUi.Model;

namespace Baird.NewUi.Controls
{
    /// <summary>A provider's round icon: its mark, centred, on its background colour.</summary>
    public static class ProviderIcon
    {
        public static Control Create(Provider p, double size) => new Border
        {
            Name = $"provider-icon:{p.Key}",
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(size / 2),
            ClipToBounds = true,
            Background = new SolidColorBrush(p.Background),
            Child = new TextBlock
            {
                Text = p.Mark,
                Foreground = new SolidColorBrush(p.MarkColour),
                FontWeight = FontWeight.Bold,
                FontSize = p.Mark.Length == 1 ? size * 0.5 : size * 0.22,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
    }
}
