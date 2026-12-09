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
    /// A space's branded opening, full screen in its ground colour over the page on entry from Home. One <see cref="Timeline"/>
    /// drives its picture, put at an exact time on every frame (from a stopwatch, so a late frame just jumps on); its sound
    /// starts with the first frame, and both end together at its <see cref="Duration"/>. <see cref="Seek"/> draws any moment
    /// without playing (tests, frame comparison). Nothing runs once it's gone, its sound included. It removes itself at the
    /// end, or sooner when <see cref="Skip"/>ped.
    /// </summary>
    public sealed class ProviderOpening : Panel
    {
        private static readonly TimeSpan SkipFade = TimeSpan.FromMilliseconds(150);
        private readonly ProviderSkin _skin;
        private readonly ISoundPlayer? _sounds;
        private readonly List<IDisposable> _timers = new();
        private Action? _ended;
        private bool _built, _playing, _over;
        /// <summary>Its sound while it may still be playing (it ends with the picture, however that ends).</summary>
        private IDisposable? _sound;

        public OpeningStyle Style => _skin.Opening;

        /// <summary>Its picture's tracks (each style's builder registers on it).</summary>
        internal Timeline Timeline { get; } = new();

        /// <summary>How long it runs, start to gone.</summary>
        public TimeSpan Duration => DurationOf(_skin.Key);

        /// <summary>The time last drawn, in seconds.</summary>
        public double Time { get; private set; }

        /// <summary>Seconds since <see cref="Play"/>; null: a stopwatch started there. Tests set it to drive <see cref="Frame"/>.</summary>
        internal Func<double>? Clock { get; set; }

        /// <summary>Where its sound is looked for; null: <see cref="ProviderAssets.SoundDirectories"/>.</summary>
        internal IEnumerable<string>? SoundDirectories { get; set; }

        /// <summary>How long each space's opening runs, start to gone (the sounds are cut to the same lengths).</summary>
        public static TimeSpan DurationOf(string key) => key switch
        {
            "netflix" => TimeSpan.FromSeconds(2.8),
            "disney" => TimeSpan.FromSeconds(3.5),
            "iplayer" => TimeSpan.FromSeconds(2.6),
            "itvx" => TimeSpan.FromSeconds(3.0),
            "channel4" => TimeSpan.FromSeconds(3.2),
            "prime" => TimeSpan.FromSeconds(3.4),
            _ => TimeSpan.FromSeconds(0.9),
        };

        public ProviderOpening(ProviderSkin skin, ISoundPlayer? sounds)
        {
            _skin = skin;
            _sounds = sounds;
            Name = "opening";
            Background = new SolidColorBrush(skin.Ground);
            ClipToBounds = true;
        }

        /// <summary>Draws the moment <paramref name="seconds"/> in (past the end: the last frame), without sound or ending it.</summary>
        public void Seek(double seconds)
        {
            Build();
            Time = seconds;
            Timeline.Seek(seconds);
        }

        /// <summary>Starts it (with its sound, if the space has one); <paramref name="ended"/> runs once it's gone, however it ended.</summary>
        public void Play(Action? ended = null)
        {
            if (_playing || _over) return;
            _ended = ended;
            Build();
            if (Clock == null)
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                Clock = () => watch.Elapsed.TotalSeconds;
                // The end on the wall clock too, should frames stop coming (a headless or hidden top level).
                _timers.Add(DispatcherTimer.RunOnce(Finish, Duration));
            }
            _playing = true;
            if (ProviderAssets.OpeningSound(_skin.Key, SoundDirectories) is { } sound) _sound = _sounds?.Play(sound);
            Seek(0);
            if (TopLevel.GetTopLevel(this) is { } top)
            {
                Action<TimeSpan>? onFrame = null;
                onFrame = _ => // one delegate for every frame
                {
                    if (!_playing) return;
                    Frame();
                    if (_playing) top.RequestAnimationFrame(onFrame!);
                };
                top.RequestAnimationFrame(onFrame);
            }
            else
            {
                var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Render, (_, _) => Frame());
                timer.Start();
                _timers.Add(new Disposer(timer.Stop));
            }
        }

        /// <summary>One frame: the picture at the clock's time, or the end once that's reached.</summary>
        internal void Frame()
        {
            if (!_playing || Clock == null) return;
            var t = Clock();
            if (t >= Duration.TotalSeconds) Finish();
            else Seek(t);
        }

        /// <summary>Its last frame, then gone.</summary>
        private void Finish()
        {
            if (!_playing) return;
            Seek(Duration.TotalSeconds);
            End();
        }

        /// <summary>A key: it fades away at once, its sound with it (the key is the caller's to swallow).</summary>
        public void Skip()
        {
            StopSound();
            if (_over) return;
            _playing = false;
            Cancel();
            Transitions = new Transitions { new DoubleTransition { Property = OpacityProperty, Duration = SkipFade, Easing = T.Ease } };
            Opacity = 0;
            _timers.Add(DispatcherTimer.RunOnce(End, SkipFade));
        }

        /// <summary>The page is going: the opening ends (its sound with it), if it hadn't.</summary>
        public void Stop() => End();

        private void StopSound()
        {
            _sound?.Dispose();
            _sound = null;
        }

        private void Build()
        {
            if (_built) return;
            _built = true;
            var end = Duration.TotalSeconds;
            switch (_skin.Opening)
            {
                case OpeningStyle.NetflixN: NetflixN(end); break;
                case OpeningStyle.Sparkle: Sparkle(end); break;
                default: LogoFade(end); break;
            }
        }

        // ------------------------------------------------------------------ the styles (interim ports; the cinematic ones replace them)

        /// <summary>
        /// The red N, timed to netflix-tadum.wav: the "ta" lands at ~0.39 s, so the N comes in (0.2 → 1) on it; it holds through
        /// the swell, then zooms on to 9× as it and the ground fade with the sound.
        /// </summary>
        private void NetflixN(double end)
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
            Easing @in = new CubicEaseOut(), @out = new CubicEaseIn();
            Timeline.Add(n, OpacityProperty, new Key<double>(0.38, 0), new Key<double>(0.83, 1, @in), new Key<double>(2.3, 1), new Key<double>(2.75, 0, @out));
            Timeline.Add(n, new Key<TransformValue>(0.38, TransformValue.Scale(0.2)), new Key<TransformValue>(0.83, TransformValue.Scale(1), @in),
                new Key<TransformValue>(2.3, TransformValue.Scale(1)), new Key<TransformValue>(2.75, TransformValue.Scale(9), @out));
            FadeOut(2.3, Math.Min(2.75, end));
        }

        /// <summary>
        /// The wordmark (else the logo) fades and grows in while a band of light sweeps across it; it holds, then the whole
        /// fades. The light is drawn in a box the logo's size, masked by the logo itself, so it only shows on its letters.
        /// </summary>
        private void Sparkle(double end)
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
                RenderTransform = Avalonia.Media.Transformation.TransformOperations.Parse("skewX(-20deg)"),
            };
            var mover = new Panel { Width = 160, HorizontalAlignment = HorizontalAlignment.Left, Children = { sweep } };
            glint.Children.Add(mover);
            stage.Children.Add(glint);
            Children.Add(stage);
            Timeline.Add(stage, OpacityProperty, new Key<double>(0.016, 0), new Key<double>(0.616, 1, T.Ease));
            Timeline.Add(stage, new Key<TransformValue>(0.016, TransformValue.Scale(0.9)), new Key<TransformValue>(0.616, TransformValue.Scale(1), T.Ease));
            Timeline.Add(mover, OpacityProperty, new Key<double>(0.3, 0), new Key<double>(0.3, 1));
            Timeline.Add(mover, new Key<TransformValue>(0.3, TransformValue.Translate(-200, 0)),
                new Key<TransformValue>(0.9, TransformValue.Translate(glint.Width + 60, 0), new SineEaseInOut()));
            FadeOut(end - 0.3, end);
        }

        /// <summary>The wordmark (else the logo) fades and scales in, holds, then goes out with the ground.</summary>
        private void LogoFade(double end)
        {
            var logo = (Control?)(Wordmark() ?? Logo()) ?? new Panel();
            var stage = new Panel { Width = 600, Height = 340, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            stage.Children.Add(logo);
            Children.Add(stage);
            var leave = Math.Max(0.5, end - 0.4);
            Timeline.Add(stage, OpacityProperty, new Key<double>(0.016, 0), new Key<double>(0.416, 1, T.Ease), new Key<double>(leave, 1), new Key<double>(end, 0, T.Ease));
            Timeline.Add(stage, new Key<TransformValue>(0.016, TransformValue.Scale(0.85)), new Key<TransformValue>(0.416, TransformValue.Scale(1), T.Ease),
                new Key<TransformValue>(leave, TransformValue.Scale(1)), new Key<TransformValue>(end, TransformValue.Scale(1.08), T.Ease));
            FadeOut(leave, end);
        }

        /// <summary>The whole opening, ground and all, fades out over [from, to].</summary>
        private void FadeOut(double from, double to) =>
            Timeline.Add(this, OpacityProperty, new Key<double>(from, 1), new Key<double>(to, 0, T.Ease));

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
            _playing = false;
            Cancel();
            Transitions = null;
            (Parent as Panel)?.Children.Remove(this);
            _ended?.Invoke();
        }

        private sealed class Disposer(Action dispose) : IDisposable
        {
            public void Dispose() => dispose();
        }
    }
}
