using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Baird.NewUi.Playback;
using Baird.NewUi.Shell;
using Baird.NewUi.Theme;

namespace Baird.NewUi.Screens
{
    /// <summary>
    /// A space's branded opening, full screen in its ground colour over the page on entry from Home: Netflix's red N scaling
    /// in then zooming out past the viewer with the "ta-dum" (~1.5 s), Disney+'s logo fading in under a sweep of light (~1.2 s),
    /// the others' logo fading and scaling in and out (~0.9 s). One short run of opacity and transform transitions (cheap on the
    /// Pi); nothing runs once it's gone. It removes itself at the end, or sooner when <see cref="Skip"/>ped.
    /// </summary>
    public sealed class ProviderOpening : Panel
    {
        private static readonly TimeSpan SkipFade = TimeSpan.FromMilliseconds(150);
        private readonly ProviderSkin _skin;
        private readonly ISoundPlayer? _sounds;
        private readonly List<IDisposable> _timers = new();
        private Action? _ended;
        private bool _over;
        /// <summary>Its sound while it may still be playing (it rings on past the picture unless skipped or stopped).</summary>
        private IDisposable? _sound;

        public OpeningStyle Style => _skin.Opening;

        /// <summary>How long each style runs, start to gone.</summary>
        public static TimeSpan DurationOf(OpeningStyle style) => style switch
        {
            OpeningStyle.NetflixN => TimeSpan.FromMilliseconds(1500),
            OpeningStyle.Sparkle => TimeSpan.FromMilliseconds(1200),
            _ => TimeSpan.FromMilliseconds(900),
        };

        public ProviderOpening(ProviderSkin skin, ISoundPlayer? sounds)
        {
            _skin = skin;
            _sounds = sounds;
            Name = "opening";
            Background = new SolidColorBrush(skin.Ground);
            ClipToBounds = true;
        }

        /// <summary>Starts it (with its sound, if the space has one); <paramref name="ended"/> runs once it's gone, however it ended.</summary>
        public void Play(Action? ended = null)
        {
            _ended = ended;
            if (ProviderAssets.OpeningSound(_skin.Key) is { } sound) _sound = _sounds?.Play(sound);
            switch (_skin.Opening)
            {
                case OpeningStyle.NetflixN: NetflixN(); break;
                case OpeningStyle.Sparkle: Sparkle(); break;
                default: LogoFade(); break;
            }
        }

        /// <summary>A key: it fades away at once, its sound with it (the key is the caller's to swallow).</summary>
        public void Skip()
        {
            StopSound();
            if (_over) return;
            Cancel();
            Fade(this, 0, SkipFade);
            After(SkipFade, End);
        }

        /// <summary>The page is going: the sound stops (if it's still ringing on) and the opening ends, if it hadn't.</summary>
        public void Stop()
        {
            StopSound();
            End();
        }

        private void StopSound()
        {
            _sound?.Dispose();
            _sound = null;
        }

        // ------------------------------------------------------------------ the styles

        /// <summary>The red N: 0.2 → 1 and in (~1 s), then on to 9× as it and the ground fade, revealing the page.</summary>
        private void NetflixN()
        {
            var n = new TextBlock
            {
                Text = "N",
                FontFamily = ProviderAssets.TitleFont(_skin.Key),
                FontWeight = FontWeight.Black,
                FontSize = 360,
                Foreground = new SolidColorBrush(_skin.Accent),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Children.Add(n);
            From(n, 0, 0.2);
            After(TimeSpan.FromMilliseconds(16), () => To(n, 1, 1, TimeSpan.FromMilliseconds(1000), T.Ease));
            After(TimeSpan.FromMilliseconds(1050), () =>
            {
                To(n, 0, 9, TimeSpan.FromMilliseconds(450), new CubicEaseIn());
                Fade(this, 0, TimeSpan.FromMilliseconds(450));
            });
            After(DurationOf(OpeningStyle.NetflixN), End);
        }

        /// <summary>The logo fades and grows in while a band of light sweeps across it, then the whole fades.</summary>
        private void Sparkle()
        {
            var stage = new Panel { Width = 600, Height = 340, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, ClipToBounds = true };
            if (Logo() is { } logo) stage.Children.Add(logo);
            var sweep = new Border
            {
                Width = 160,
                HorizontalAlignment = HorizontalAlignment.Left,
                Background = new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0, 0.5, RelativeUnit.Relative),
                    EndPoint = new RelativePoint(1, 0.5, RelativeUnit.Relative),
                    GradientStops =
                    {
                        new GradientStop(Color.FromArgb(0, 255, 255, 255), 0),
                        new GradientStop(Color.FromArgb(170, 255, 255, 255), 0.5),
                        new GradientStop(Color.FromArgb(0, 255, 255, 255), 1),
                    },
                },
                RenderTransform = Avalonia.Media.Transformation.TransformOperations.Parse("translate(-200px, 0px) skewX(-20deg)"),
                Opacity = 0,
            };
            stage.Children.Add(sweep);
            Children.Add(stage);
            From(stage, 0, 0.9);
            After(TimeSpan.FromMilliseconds(16), () => To(stage, 1, 1, TimeSpan.FromMilliseconds(600), T.Ease));
            After(TimeSpan.FromMilliseconds(300), () =>
            {
                sweep.Opacity = 1;
                sweep.Transitions = new Transitions { new TransformOperationsTransition { Property = RenderTransformProperty, Duration = TimeSpan.FromMilliseconds(600), Easing = new SineEaseInOut() } };
                sweep.RenderTransform = Avalonia.Media.Transformation.TransformOperations.Parse("translate(660px, 0px) skewX(-20deg)");
            });
            After(TimeSpan.FromMilliseconds(900), () => Fade(this, 0, TimeSpan.FromMilliseconds(300)));
            After(DurationOf(OpeningStyle.Sparkle), End);
        }

        /// <summary>The wordmark (else the logo) fades and scales in, then out with the ground.</summary>
        private void LogoFade()
        {
            var logo = (Control?)(Wordmark() ?? Logo()) ?? new Panel();
            var stage = new Panel { Width = 600, Height = 340, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            stage.Children.Add(logo);
            Children.Add(stage);
            From(stage, 0, 0.85);
            After(TimeSpan.FromMilliseconds(16), () => To(stage, 1, 1, TimeSpan.FromMilliseconds(400), T.Ease));
            After(TimeSpan.FromMilliseconds(500), () =>
            {
                To(stage, 0, 1.08, TimeSpan.FromMilliseconds(400), T.Ease);
                Fade(this, 0, TimeSpan.FromMilliseconds(400));
            });
            After(DurationOf(OpeningStyle.LogoFade), End);
        }

        // ------------------------------------------------------------------ helpers

        private Image? Logo() => Picture(ProviderAssets.Logo(_skin.Key), "openingLogo");

        /// <summary>The service's wordmark (ITVX's, Prime Video's), not its square app icon; null where none is bundled.</summary>
        private Image? Wordmark() => ProviderAssets.Wordmark(_skin.Key) is { } uri ? Picture(uri, "openingWordmark") : null;

        private Image? Picture(Uri uri, string name)
        {
            try
            {
                using var stream = AssetLoader.Open(uri);
                return new Image { Name = name, Source = new Bitmap(stream), Stretch = Stretch.Uniform, Width = 600, Height = 340 };
            }
            catch (Exception ex) { Console.WriteLine($"[Opening] {_skin.Key} {name}: {ex.Message}"); return null; }
        }

        private static void From(Visual v, double opacity, double scale)
        {
            v.Transitions = null;
            v.Opacity = opacity;
            v.RenderTransform = Motion.Scale(scale);
        }

        private static void To(Visual v, double opacity, double scale, TimeSpan duration, Easing easing)
        {
            v.Transitions = new Transitions
            {
                new DoubleTransition { Property = OpacityProperty, Duration = duration, Easing = easing },
                new TransformOperationsTransition { Property = RenderTransformProperty, Duration = duration, Easing = easing },
            };
            v.Opacity = opacity;
            v.RenderTransform = Motion.Scale(scale);
        }

        private static void Fade(Visual v, double opacity, TimeSpan duration)
        {
            v.Transitions = new Transitions { new DoubleTransition { Property = OpacityProperty, Duration = duration, Easing = T.Ease } };
            v.Opacity = opacity;
        }

        private void After(TimeSpan delay, Action run) => _timers.Add(DispatcherTimer.RunOnce(run, delay));

        private void Cancel()
        {
            foreach (var t in _timers) t.Dispose();
            _timers.Clear();
        }

        private void End()
        {
            if (_over) return;
            _over = true;
            Cancel();
            Transitions = null;
            (Parent as Panel)?.Children.Remove(this);
            _ended?.Invoke();
        }
    }
}
