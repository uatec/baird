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
    /// in on the "ta-dum"'s first beat and zooming out past the viewer as it dies away (~2.75 s, the clip's audible length),
    /// Disney+'s wordmark fading in under a sweep of light seen only within the wordmark's letters (~1.2 s), the others' logo
    /// fading and scaling in and out (~0.9 s). One short run of opacity and transform transitions (cheap on the Pi); nothing
    /// runs once it's gone, its sound included. It removes itself at the end, or sooner when <see cref="Skip"/>ped.
    /// </summary>
    public sealed class ProviderOpening : Panel
    {
        private static readonly TimeSpan SkipFade = TimeSpan.FromMilliseconds(150);
        private readonly ProviderSkin _skin;
        private readonly ISoundPlayer? _sounds;
        private readonly List<IDisposable> _timers = new();
        private Action? _ended;
        private bool _over;
        /// <summary>Its sound while it may still be playing (it ends with the picture, however that ends).</summary>
        private IDisposable? _sound;

        public OpeningStyle Style => _skin.Opening;

        /// <summary>How long each style runs, start to gone. Netflix's is its sound's audible length (netflix-tadum.wav, trimmed to it).</summary>
        public static TimeSpan DurationOf(OpeningStyle style) => style switch
        {
            OpeningStyle.NetflixN => TimeSpan.FromMilliseconds(2750),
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

        /// <summary>The page is going: the opening ends (its sound with it), if it hadn't.</summary>
        public void Stop() => End();

        private void StopSound()
        {
            _sound?.Dispose();
            _sound = null;
        }

        // ------------------------------------------------------------------ the styles

        /// <summary>
        /// The red N, timed to netflix-tadum.wav: the "ta" lands at ~0.39 s (and the "dum" ~0.54 s), so the N comes in (0.2 → 1)
        /// on it; it holds through the swell (peaking ~2.2–2.5 s), then zooms on to 9× as it and the ground fade with the sound,
        /// which has died away (below -50 dBFS) by 2.75 s.
        /// </summary>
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
            After(TimeSpan.FromMilliseconds(380), () => To(n, 1, 1, TimeSpan.FromMilliseconds(450), new CubicEaseOut()));
            After(TimeSpan.FromMilliseconds(2300), () =>
            {
                To(n, 0, 9, TimeSpan.FromMilliseconds(450), new CubicEaseIn());
                Fade(this, 0, TimeSpan.FromMilliseconds(450));
            });
            After(DurationOf(OpeningStyle.NetflixN), End);
        }

        /// <summary>
        /// The wordmark (else the logo) fades and grows in while a band of light sweeps across it, then the whole fades. The
        /// light is drawn in a box the logo's size, masked by the logo itself, so it only shows on its letters.
        /// </summary>
        private void Sparkle()
        {
            var logo = Wordmark(SparkleHeight) ?? Picture(ProviderAssets.Logo(_skin.Key), "openingLogo", SparkleHeight);
            var stage = new Panel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var glint = new Panel { Name = "openingGlint", ClipToBounds = true };
            if (logo is { Source: Bitmap shape })
            {
                stage.Width = glint.Width = logo.Width;
                stage.Height = glint.Height = logo.Height;
                glint.OpacityMask = new ImageBrush(shape) { Stretch = Stretch.Fill };
                logo.Opacity = 0.72; // a little dim, so the (white) light passing over it shows
                stage.Children.Add(logo);
            }
            else stage.Width = stage.Height = glint.Width = glint.Height = 0; // nothing to shine on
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
                        new GradientStop(Color.FromArgb(220, 255, 255, 255), 0.5),
                        new GradientStop(Color.FromArgb(0, 255, 255, 255), 1),
                    },
                },
                RenderTransform = Avalonia.Media.Transformation.TransformOperations.Parse("translate(-200px, 0px) skewX(-20deg)"),
                Opacity = 0,
            };
            glint.Children.Add(sweep);
            stage.Children.Add(glint);
            Children.Add(stage);
            From(stage, 0, 0.9);
            After(TimeSpan.FromMilliseconds(16), () => To(stage, 1, 1, TimeSpan.FromMilliseconds(600), T.Ease));
            After(TimeSpan.FromMilliseconds(300), () =>
            {
                sweep.Opacity = 1;
                sweep.Transitions = new Transitions { new TransformOperationsTransition { Property = RenderTransformProperty, Duration = TimeSpan.FromMilliseconds(600), Easing = new SineEaseInOut() } };
                sweep.RenderTransform = Avalonia.Media.Transformation.TransformOperations.Parse($"translate({glint.Width + 60}px, 0px) skewX(-20deg)");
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

        /// <summary>The Disney+ wordmark's height in the sparkle (its width follows its shape).</summary>
        private const double SparkleHeight = 240;

        private Image? Logo() => Picture(ProviderAssets.Logo(_skin.Key), "openingLogo");

        /// <summary>The service's wordmark (ITVX's, Prime Video's, Disney+'s), not its square app icon; null where none is bundled.</summary>
        /// <param name="height">Sized to exactly this height and its own shape; null: fitted within 600×340.</param>
        private Image? Wordmark(double? height = null) => ProviderAssets.Wordmark(_skin.Key) is { } uri ? Picture(uri, "openingWordmark", height) : null;

        private Image? Picture(Uri uri, string name, double? height = null)
        {
            try
            {
                using var stream = AssetLoader.Open(uri);
                var bitmap = new Bitmap(stream);
                return height is { } h
                    ? new Image { Name = name, Source = bitmap, Stretch = Stretch.Fill, Height = h, Width = h * bitmap.Size.Width / bitmap.Size.Height }
                    : new Image { Name = name, Source = bitmap, Stretch = Stretch.Uniform, Width = 600, Height = 340 };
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
            StopSound();
            if (_over) return;
            _over = true;
            Cancel();
            Transitions = null;
            (Parent as Panel)?.Children.Remove(this);
            _ended?.Invoke();
        }
    }
}
