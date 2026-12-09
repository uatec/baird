using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Baird.NewUi.Controls;
using Baird.NewUi.Model;
using Baird.NewUi.Shell;
using Baird.NewUi.Theme;

namespace Baird.NewUi.Screens
{
    /// <summary>
    /// What fills the screen for a channel with sound but no picture (radio): its logo on its brand colours, the
    /// channel's number and name, and what's on with its time and progress. Sits over the (empty) video, under every screen.
    /// </summary>
    public sealed class RadioCard : Panel
    {
        private readonly Border _logoBox = new() { Width = 360, Height = 360, CornerRadius = new CornerRadius(T.RPanel), ClipToBounds = true, Background = T.CardBack, VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _channel = new() { FontSize = T.H3, FontWeight = FontWeight.SemiBold, Foreground = T.Text2 };
        private readonly TextBlock _title = new() { FontSize = T.Title, FontWeight = FontWeight.Bold, Foreground = T.Text, TextWrapping = TextWrapping.Wrap, MaxLines = 2 };
        private readonly TextBlock _times = new() { FontSize = T.Body, Foreground = T.Text2 };
        private readonly TextBlock _synopsis = new() { FontSize = T.Body, Foreground = T.Text2, TextWrapping = TextWrapping.Wrap, MaxLines = 4, MaxWidth = 980 };
        private readonly Border _fill = new() { Height = 6, CornerRadius = new CornerRadius(3), Background = T.Text, HorizontalAlignment = HorizontalAlignment.Left };
        private readonly Border _bar = new() { Height = 6, CornerRadius = new CornerRadius(3), Background = T.Pill, Width = 980, HorizontalAlignment = HorizontalAlignment.Left };
        private readonly Border _back = new() { Background = Brushes.Black };
        // Where the sound is, when not the TV: "● Playing on Living Room" (a green dot), under the channel line.
        private readonly TextBlock _playingOnText = new() { FontSize = T.Small, FontWeight = FontWeight.SemiBold, Foreground = T.Text };
        private readonly Border _playingOn = new() { Background = T.Pill, CornerRadius = new CornerRadius(999), Padding = new Thickness(16, 6), HorizontalAlignment = HorizontalAlignment.Left, IsVisible = false };
        // Bottom left, quiet: "[Hold OK] Listen on Living Room" (the actions panel's first item).
        private readonly TextBlock _hintText = new() { FontSize = T.Small, Foreground = T.Text2, VerticalAlignment = VerticalAlignment.Center };
        private readonly StackPanel _hint;
        private readonly StackPanel _row, _text;
        private string? _logoFor;
        private bool _compact;

        public RadioCard()
        {
            IsHitTestVisible = false;
            IsVisible = false;
            _bar.Child = _fill;
            _text = new StackPanel
            {
                Spacing = 14,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { _channel, _playingOn, _title, _times, new Border { Height = 4 }, _bar, new Border { Height = 8 }, _synopsis },
            };
            _playingOn.Child = _playingOnText;
            _hint = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 14,
                IsVisible = false,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(T.SafeX + 40, 0, 0, 72),
                Children =
                {
                    new Border
                    {
                        BorderBrush = T.Text3, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 3),
                        Child = new TextBlock { Text = "Hold OK", FontSize = T.Small - 4, FontWeight = FontWeight.SemiBold, Foreground = T.Text2 },
                    },
                    _hintText,
                },
            };
            Children.Add(_back);
            Children.Add(_row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 72,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(T.SafeX + 40, 0, T.SafeX, 0),
                Children = { _logoBox, _text },
            });
            Children.Add(_hint);
        }

        /// <summary>Scaled into the guide's small preview frame: just a big logo, centred (the guide names the channel itself).</summary>
        public void SetCompact(bool compact)
        {
            _text.IsVisible = !compact;
            _compact = compact;
            _hint.IsVisible = !compact && _hintText.Text is { Length: > 0 };
            _logoBox.Width = compact ? 1300 : 360;
            _logoBox.Height = compact ? 680 : 360;
            _row.HorizontalAlignment = compact ? HorizontalAlignment.Center : HorizontalAlignment.Left;
            _row.Margin = compact ? new Thickness(0) : new Thickness(T.SafeX + 40, 0, T.SafeX, 0);
        }

        /// <summary>Shown while a radio channel plays; null hides it.</summary>
        /// <param name="playingOn">The speaker's room while the sound is on it (a pill under the channel line); null on the TV.</param>
        /// <param name="hint">What holding OK offers ("Listen on Living Room"), bottom left; null for none.</param>
        public void Update(Channel? channel, Programme? now, DateTimeOffset at, string? song = null, string? playingOn = null, string? hint = null)
        {
            IsVisible = channel != null;
            if (channel == null) return;
            _playingOn.IsVisible = playingOn != null;
            _playingOnText.Inlines = playingOn == null ? null : new Avalonia.Controls.Documents.InlineCollection
            {
                new Avalonia.Controls.Documents.Run("●") { Foreground = T.Ready },
                new Avalonia.Controls.Documents.Run($" Playing on {playingOn}"),
            };
            _hintText.Text = hint;
            _hint.IsVisible = hint != null && !_compact;
            var numbered = !string.IsNullOrEmpty(channel.Number) && channel.Number != "0";
            _channel.Text = numbered ? $"{channel.Number}  ·  {channel.Name}" : channel.Name;
            var station = channel.Id.StartsWith(Baird.Services.RadioBrowserService.IdPrefix, StringComparison.Ordinal);
            var real = now is { NoInfo: false };
            _title.Text = real ? now!.Title : song is { Length: > 0 } ? song : channel.Name;
            _times.Text = real ? $"{now!.Start.LocalDateTime:HH:mm} – {now.End.LocalDateTime:HH:mm}" : "No programme information";
            _times.IsVisible = real || !station;
            _synopsis.Text = real ? now!.Synopsis ?? now.Subtitle ?? "" : "";
            _synopsis.IsVisible = _synopsis.Text.Length > 0;
            _bar.IsVisible = real;
            _fill.Width = real ? _bar.Width * now!.ProgressAt(at) : 0;
            if (_logoFor != channel.Id) ShowLogo(channel);
        }

        private void ShowLogo(Channel ch)
        {
            _logoFor = ch.Id;
            var hue = 0; foreach (var c in ch.Id) hue = (hue * 31 + c) % 360;
            _logoBox.Background = Card.BrandGradient(HsvColor.FromAhsv(1, hue, 0.6, 0.5).ToRgb());
            if (ch.LogoUrl is not { Length: > 0 } url)
            {
                _logoBox.Child = new TextBlock { Text = ch.Name, FontSize = T.H2, FontWeight = FontWeight.Bold, Foreground = T.Text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(28), VerticalAlignment = VerticalAlignment.Bottom };
                return;
            }
            var logo = new Image { Stretch = Stretch.Uniform, Margin = new Thickness(48), Opacity = 0 };
            logo.PropertyChanged += (_, e) =>
            {
                if (e.Property != Image.SourceProperty || logo.Source == null || _logoFor != ch.Id) return;
                logo.Opacity = 1;
                if (logo.Source is Avalonia.Media.Imaging.Bitmap bmp && BrandColour.Of(bmp) is { } brand) _logoBox.Background = Card.BrandGradient(brand);
            };
            _ = ImageSource.Set(logo, url);
            _logoBox.Child = logo;
        }
    }
}
