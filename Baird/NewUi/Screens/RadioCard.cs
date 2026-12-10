using System;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Styling;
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
    /// So a still screen never looks hung (or burns in), it moves a little: an equaliser beside the channel line while the sound
    /// plays (still when paused), a pulse on the pill while the Sonos connects, and the logo drifting slowly (a short eased step every
    /// few seconds, not a per-frame animation). Style animations run only while their class is set, and nothing runs unless the card
    /// is seen (shown, at the video, nothing over it); lite motion keeps the equaliser and the pulse (opacity), not the drift.
    /// </summary>
    public sealed class RadioCard : Panel
    {
        private readonly Border _logoBox = new() { Name = "logo", Width = 360, Height = 360, CornerRadius = new CornerRadius(T.RPanel), ClipToBounds = true, Background = T.CardBack, VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _channel = new() { FontSize = T.H3, FontWeight = FontWeight.SemiBold, Foreground = T.Text2 };
        private readonly TextBlock _title = new() { FontSize = T.Title, FontWeight = FontWeight.Bold, Foreground = T.Text, TextWrapping = TextWrapping.Wrap, MaxLines = 2 };
        private readonly TextBlock _times = new() { FontSize = T.Body, Foreground = T.Text2 };
        private readonly TextBlock _synopsis = new() { FontSize = T.Body, Foreground = T.Text2, TextWrapping = TextWrapping.Wrap, MaxLines = 4, MaxWidth = 980 };
        private readonly Border _fill = new() { Height = 6, CornerRadius = new CornerRadius(3), Background = T.Text, HorizontalAlignment = HorizontalAlignment.Left };
        private readonly Border _bar = new() { Height = 6, CornerRadius = new CornerRadius(3), Background = T.Pill, Width = 980, HorizontalAlignment = HorizontalAlignment.Left };
        private readonly Border _back = new() { Background = Brushes.Black };
        // Where the sound is, when not the TV: "● Playing on Sonos" (a green dot), under the channel line.
        private readonly TextBlock _playingOnText = new() { FontSize = T.Small, FontWeight = FontWeight.SemiBold, Foreground = T.Text };
        private readonly Border _playingOn = new() { Name = "playingOn", Background = T.Pill, CornerRadius = new CornerRadius(999), Padding = new Thickness(16, 6), HorizontalAlignment = HorizontalAlignment.Left, IsVisible = false };
        // Bottom left, quiet: "[Hold OK] Play on Sonos" (the actions panel's first item).
        private readonly TextBlock _hintText = new() { FontSize = T.Small, Foreground = T.Text2, VerticalAlignment = VerticalAlignment.Center };
        private readonly StackPanel _hint;
        private readonly StackPanel _row, _text;
        // Three bars, bottom-anchored, scaled up and down out of step; at rest (paused) they sit low and still.
        private readonly StackPanel _equaliser = new() { Name = "equaliser", Orientation = Orientation.Horizontal, Spacing = 5, Height = 26, VerticalAlignment = VerticalAlignment.Center };
        private string? _logoFor;
        private bool _compact;

        /// <summary>Set for tests; else <see cref="Motion.Lite"/> as it is now (it's only known once the video has rendered).</summary>
        private readonly bool? _liteOverride;
        private bool Lite => _liteOverride ?? Motion.Lite;

        /// <param name="lite">Lite motion (the equaliser only); null follows <see cref="Motion.Lite"/>.</param>
        public RadioCard(bool? lite = null)
        {
            _liteOverride = lite;
            IsHitTestVisible = false;
            IsVisible = false;
            _bar.Child = _fill;
            for (var i = 1; i <= 3; i++)
                _equaliser.Children.Add(new Border
                {
                    Width = 6,
                    Height = 26,
                    CornerRadius = new CornerRadius(2),
                    Background = T.Ready,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    RenderTransformOrigin = new RelativePoint(0.5, 1, RelativeUnit.Relative),
                    RenderTransform = new ScaleTransform(1, Rest),
                    Classes = { $"eq{i}" },
                });
            Styles.Add(Bar(1, 0.62, 0.95));
            Styles.Add(Bar(2, 0.47, 0.7));
            Styles.Add(Bar(3, 0.81, 0.85));
            // Opacity only: compositor-cheap.
            Styles.Add(Loop<Border>("pulse", TimeSpan.FromSeconds(1.1), new SineEaseInOut(), (0, Visual.OpacityProperty, 1.0), (1, Visual.OpacityProperty, 0.45)));
            _logoBox.Transitions = new Transitions
            {
                new TransformOperationsTransition { Property = Visual.RenderTransformProperty, Duration = DriftStepTime, Easing = new SineEaseInOut() },
            };
            _driftTimer = new Avalonia.Threading.DispatcherTimer { Interval = DriftEvery };
            _driftTimer.Tick += (_, _) => StepDrift();
            _text = new StackPanel
            {
                Spacing = 14,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { new StackPanel { Orientation = Orientation.Horizontal, Spacing = 22, Children = { _channel, _equaliser } }, _playingOn, _title, _times, new Border { Height = 4 }, _bar, new Border { Height = 8 }, _synopsis },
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

        /// <summary>A bar at rest (paused): low and still.</summary>
        private const double Rest = 0.3;

        /// <summary>One equaliser bar's bounce while its panel has the "playing" class.</summary>
        private static Style Bar(int i, double seconds, double peak)
        {
            var anim = new Animation
            {
                Duration = TimeSpan.FromSeconds(seconds),
                IterationCount = IterationCount.Infinite,
                PlaybackDirection = PlaybackDirection.Alternate,
                Easing = new SineEaseInOut(),
                Children =
                {
                    new KeyFrame { Cue = new Cue(0), Setters = { new Setter(ScaleTransform.ScaleYProperty, Rest) } },
                    new KeyFrame { Cue = new Cue(1), Setters = { new Setter(ScaleTransform.ScaleYProperty, peak) } },
                },
            };
            return new Style(x => x.OfType<StackPanel>().Class("playing").Child().OfType<Border>().Class($"eq{i}")) { Animations = { anim } };
        }

        /// <summary>A looping, there-and-back animation for controls of type <typeparamref name="TControl"/> with <paramref name="cls"/>.</summary>
        private static Style Loop<TControl>(string cls, TimeSpan duration, Easing easing, params (double Cue, AvaloniaProperty Property, double Value)[] keys)
            where TControl : Control
        {
            var anim = new Animation { Duration = duration, IterationCount = IterationCount.Infinite, PlaybackDirection = PlaybackDirection.Alternate, Easing = easing };
            foreach (var cue in System.Linq.Enumerable.Distinct(System.Linq.Enumerable.Select(keys, k => k.Cue)))
            {
                var frame = new KeyFrame { Cue = new Cue(cue) };
                foreach (var k in keys) if (k.Cue == cue) frame.Setters.Add(new Setter(k.Property, k.Value));
                anim.Children.Add(frame);
            }
            return new Style(x => x.OfType<TControl>().Class(cls)) { Animations = { anim } };
        }

        /// <summary>Sets which of the card's animations run, from what shows now (none while hidden).</summary>
        private void Animate(bool seen, bool playing, bool connecting)
        {
            _equaliser.IsVisible = !connecting;
            var shown = seen;
            _equaliser.Classes.Set("playing", shown && playing && !connecting && !_compact);
            _playingOn.Classes.Set("pulse", shown && connecting && !_compact);
            var drift = shown && !Lite && !_compact;
            _logoBox.Classes.Set("drift", drift);
            if (drift) _driftTimer.Start(); else _driftTimer.Stop();
        }

        /// <summary>How often the logo moves on, and how long each move takes.</summary>
        private static readonly TimeSpan DriftEvery = TimeSpan.FromSeconds(5), DriftStepTime = TimeSpan.FromSeconds(1.2);
        /// <summary>A loop of a few tens of pixels, visited one step at a time.</summary>
        private static readonly (double X, double Y)[] DriftPath = { (0, 0), (8, -4), (16, -9), (24, -12), (30, -6), (36, 2), (30, 10), (22, 16), (12, 20), (4, 12) };
        private readonly Avalonia.Threading.DispatcherTimer _driftTimer;
        private int _driftAt;

        private bool _playing = true, _connecting, _seen = true;

        /// <summary>The logo's stepped drift is running.</summary>
        internal bool Drifting => _driftTimer.IsEnabled;

        /// <summary>Where the logo is drifting to now.</summary>
        internal (double X, double Y) DriftOffset => DriftPath[_driftAt];

        /// <summary>Moves the logo to its next drift point (the drift timer does this every few seconds).</summary>
        internal void StepDrift()
        {
            _driftAt = (_driftAt + 1) % DriftPath.Length;
            var (x, y) = DriftPath[_driftAt];
            _logoBox.RenderTransform = Avalonia.Media.Transformation.TransformOperations.Parse($"translate({x}px, {y}px)");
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
            Animate(IsVisible && _seen, _playing, _connecting);
        }

        /// <summary>Shown while a radio channel plays; null hides it.</summary>
        /// <param name="playingOn">The speaker's room while the sound is on it (a pill under the channel line); null on the TV.</param>
        /// <param name="hint">What holding OK offers ("Play on Sonos"), bottom left; null for none.</param>
        /// <param name="playing">The sound plays (false when paused: the equaliser stands still).</param>
        /// <param name="connecting">The Sonos is starting: the pill says so and pulses, and the equaliser makes way.</param>
        /// <param name="seen">The viewer can see the card (at the video, nothing over it, the stream not let go): else nothing animates.</param>
        public void Update(Channel? channel, Programme? now, DateTimeOffset at, string? song = null, string? playingOn = null, string? hint = null,
            bool playing = true, bool connecting = false, bool seen = true)
        {
            IsVisible = channel != null;
            _playing = playing; _connecting = connecting; _seen = seen;
            Animate(IsVisible && seen, playing, connecting);
            if (channel == null) return;
            _playingOn.IsVisible = playingOn != null || connecting;
            _playingOnText.Inlines = connecting
                ? new Avalonia.Controls.Documents.InlineCollection { new Avalonia.Controls.Documents.Run(Baird.NewUi.Playback.SonosWords.Connecting) }
                : playingOn == null ? null : new Avalonia.Controls.Documents.InlineCollection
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
