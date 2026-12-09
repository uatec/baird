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
                case OpeningStyle.NetflixN: Netflix(Timeline); break;
                case OpeningStyle.DisneyArc: Disney(Timeline); break;
                default: LogoFade(end); break;
            }
        }

        // ------------------------------------------------------------------ the styles
        // Netflix and Disney+ follow the approved mockup (docs/superpowers/specs/2026-12-09-cinematic-openings/gen_mockup.py),
        // its 960×540 stage scaled ×2 onto a 1920×1080 one. Where the mockup's WAAPI eases a whole multi-offset animation,
        // the track computes that global ease itself (Ease, then Piece) rather than easing each segment.

        /// <summary>
        /// CSS's cubic-bezier(x1, y1, x2, y2). Built from a <see cref="KeySpline"/>: Avalonia 11.3's
        /// <c>SplineEasing(x1, y1, x2, y2)</c> constructor stores y2 as y1, so it is not that curve.
        /// </summary>
        private static Easing CubicBezier(double x1, double y1, double x2, double y2) => new SplineEasing(new KeySpline(x1, y1, x2, y2));

        // CSS's named timing functions, as the mockup uses them.
        private static readonly Easing CssEase = CubicBezier(0.25, 0.1, 0.25, 1);
        private static readonly Easing CssEaseOut = CubicBezier(0, 0, 0.58, 1);
        private static readonly Easing CssEaseInOut = CubicBezier(0.42, 0, 0.58, 1);
        private static readonly Easing Snap = CubicBezier(0.2, 0.8, 0.2, 1);

        /// <summary>A 1920×1080 stage, centred, that the cinematic styles place their parts on in absolute pixels.</summary>
        private Canvas Stage()
        {
            var stage = new Canvas { Width = 1920, Height = 1080, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            Children.Add(stage);
            return stage;
        }

        private static T Place<T>(Canvas stage, T part, double left, double top) where T : Control
        {
            Canvas.SetLeft(part, left);
            Canvas.SetTop(part, top);
            stage.Children.Add(part);
            return part;
        }

        private static readonly double[] RibbonOffsets = { 0, 0.3, 0.8, 1 };
        private static readonly double[] RibbonOpacity = { 0, 1, 0.9, 0 };
        private static readonly double[] RibbonTravel = { 0, 0.4, 1, 1.3 };
        private static readonly double[] RibbonWidth = { 0.3, 1, 1.4, 0.6 };
        private static readonly string[] RibbonColours =
        {
            "#e50914", "#ff3d00", "#ff7a59", "#b81d24", "#ffb3c1", "#e50914", "#ff4d6d", "#ffd1dc", "#8b0000", "#ff9e80",
            "#e50914", "#5b8cff", "#1e6bff", "#9bc1ff", "#3a86ff", "#ff4d6d", "#e50914", "#7ab8ff", "#ff6f91", "#c9184a",
            "#e50914", "#4361ee", "#ffb3c1", "#ff3d00", "#4cc9f0", "#b81d24", "#ff7a59", "#3a0ca3", "#e50914", "#ffd1dc",
            "#ff4d6d", "#1e6bff", "#e50914", "#9bc1ff", "#ff9e80", "#c9184a", "#4cc9f0", "#e50914", "#ff6f91", "#7ab8ff",
        };

        /// <summary>
        /// Netflix (2.8 s), on black: the N builds in three parts on the "ta-dum" (left stem up from its foot, the diagonal down
        /// from the top, the right stem down from its top, landing at 0.39), pushes in slowly, then the camera dives into the
        /// left stem (1.70–2.15) as the diagonal and right stem fade, so one red stem fills the screen and fades; 40 light
        /// ribbons burst outward from the centre (2.05–2.84).
        /// </summary>
        private void Netflix(Timeline tl)
        {
            Background = new SolidColorBrush(Colors.Black);
            var stage = Stage();
            Color stem = Color.Parse("#B1060F"), diagonalRed = Color.Parse("#E50914");

            // The N: a 380×600 box; it scales about the left stem's centre (the dive's target).
            var n = Place(stage, new Canvas { Name = "netflixN", Width = 380, Height = 600, RenderTransformOrigin = new RelativePoint(52, 300, RelativeUnit.Absolute) }, 770, 240);
            var left = new Avalonia.Controls.Shapes.Rectangle { Name = "netflixLeft", Width = 104, Height = 600, Fill = new SolidColorBrush(stem), RenderTransformOrigin = new RelativePoint(0.5, 1, RelativeUnit.Relative) };
            var right = new Avalonia.Controls.Shapes.Rectangle { Name = "netflixRight", Width = 104, Height = 600, Fill = new SolidColorBrush(stem), RenderTransformOrigin = new RelativePoint(0.5, 0, RelativeUnit.Relative) };
            var reveal = new RectangleGeometry(new Rect(0, 0, 380, 0));
            var diagonal = new Avalonia.Controls.Shapes.Path
            {
                Name = "netflixDiagonal",
                Width = 380,
                Height = 600,
                Fill = new SolidColorBrush(diagonalRed),
                Data = Geometry.Parse("M 0,0 L 104,0 L 380,600 L 276,600 Z"),
                Clip = reveal, // revealed top to bottom
            };
            Canvas.SetLeft(right, 276);
            n.Children.Add(left);
            n.Children.Add(right);
            n.Children.Add(diagonal); // over both stems

            tl.Add(left, new Key<TransformValue>(0.05, new TransformValue(ScaleY: 0)), new Key<TransformValue>(0.21, new TransformValue(), Snap));
            tl.Add(t => reveal.Rect = new Rect(0, 0, 380, 600 * Timeline.Progress(t, 0.15, 0.35, CssEaseOut)));
            tl.Add(right, new Key<TransformValue>(0.26, new TransformValue(ScaleY: 0)), new Key<TransformValue>(0.39, new TransformValue(), Snap));
            tl.Add(diagonal, OpacityProperty, new Key<double>(1.72, 1), new Key<double>(1.90, 0, CssEase));
            tl.Add(right, OpacityProperty, new Key<double>(1.72, 1), new Key<double>(1.87, 0, CssEase));

            // The push-in (0.39–1.70, linear), then the dive (1.70–2.15, one ease-in over its three keyframes): to screen
            // centre at ×14 by 85 %, then stretched tall (×4, ×16) as it fades.
            var nMatrix = new MatrixTransform();
            n.RenderTransform = nMatrix;
            Easing dive = CubicBezier(0.6, 0, 0.9, 0.6);
            tl.Add(t =>
            {
                double sx, sy, x = 0, opacity = 1;
                if (t < 1.7) sx = sy = Timeline.Lerp(1, 1.07, Timeline.Progress(t, 0.39, 1.7));
                else
                {
                    var g = Timeline.Progress(t, 1.7, 2.15, dive);
                    if (g <= 0.85)
                    {
                        var q = g / 0.85;
                        sx = sy = Timeline.Lerp(1.07, 14, q);
                        x = 138 * q;
                    }
                    else
                    {
                        var q = (g - 0.85) / 0.15;
                        sx = Timeline.Lerp(14, 4, q);
                        sy = Timeline.Lerp(14, 16, q);
                        x = 138;
                        opacity = Math.Max(0, 1 - q);
                    }
                }
                nMatrix.Matrix = new TransformValue(x, 0, sx, sy).ToMatrix();
                n.Opacity = opacity;
            });

            // The burst: ribbons of light (transparent ends) spreading out from the centre, each widening then fading.
            var ribbons = new Border[RibbonColours.Length];
            var moves = new MatrixTransform[ribbons.Length];
            for (var i = 0; i < ribbons.Length; i++)
            {
                var c = Color.Parse(RibbonColours[i]);
                var clear = Color.FromArgb(0, c.R, c.G, c.B);
                ribbons[i] = Place(stage, new Border
                {
                    Name = "netflixRibbon",
                    Width = 2 * (6 + (i * 7) % 18),
                    Height = 1160,
                    Opacity = 0,
                    RenderTransform = moves[i] = new MatrixTransform(),
                    Background = new LinearGradientBrush
                    {
                        StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
                        EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
                        GradientStops = { new GradientStop(clear, 0), new GradientStop(c, 0.15), new GradientStop(c, 0.85), new GradientStop(clear, 1) },
                    },
                }, 960 + (i - 20) * 22, -40);
            }
            tl.Add(t =>
            {
                for (var i = 0; i < ribbons.Length; i++)
                {
                    var from = 2.05 + (i % 7) * 0.015;
                    var g = Timeline.Progress(t, from, from + 0.7, CssEaseOut);
                    var dx = 2 * (i - 20) * (18 + (i % 5) * 6);
                    ribbons[i].Opacity = Piece(g, RibbonOffsets, RibbonOpacity);
                    moves[i].Matrix = new TransformValue(dx * Piece(g, RibbonOffsets, RibbonTravel), 0, Piece(g, RibbonOffsets, RibbonWidth), 1).ToMatrix();
                }
            });
            FadeOut(2.6, 2.8);
        }

        private static readonly double[] GlowOffsets = { 0, 0.45, 1 };
        private static readonly double[] GlowOpacity = { 0, 1, 0.55 };
        private static readonly double[] GlowScale = { 0.2, 1.3, 1.6 };

        /// <summary>
        /// Disney+ (3.5 s), on near-black navy: a gold arc of light draws itself where the wordmark's arc will be (0.10–1.50);
        /// a cyan glow bursts behind the "+" (1.45–2.25) as the wordmark appears as a black silhouette against it (1.50–1.85);
        /// a teal haze rises (2.0–2.7) as the wordmark turns silver-white with a soft glow and the arc and glow fade; it holds,
        /// then fades out 3.2–3.5. The wordmark is drawn at its bitmap's size, never larger.
        /// </summary>
        private void Disney(Timeline tl)
        {
            Background = new SolidColorBrush(_skin.GroundEnd); // #040714, the haze's own edge
            var stage = Stage();

            // The haze: CSS radial-gradient(ellipse at 50% 120%) on 1920×1080. Its farthest-corner ellipse keeps the farthest-side
            // aspect (960:1296, as Chrome draws it) and passes through the top corners: radii 1358×1833 from (960, 1296).
            var haze = Place(stage, new Border
            {
                Name = "disneyHaze",
                Width = 1920,
                Height = 1080,
                Opacity = 0,
                Background = new RadialGradientBrush
                {
                    Center = new RelativePoint(960, 1296, RelativeUnit.Absolute),
                    GradientOrigin = new RelativePoint(960, 1296, RelativeUnit.Absolute),
                    RadiusX = new RelativeScalar(1358, RelativeUnit.Absolute),
                    RadiusY = new RelativeScalar(1833, RelativeUnit.Absolute),
                    GradientStops =
                    {
                        new GradientStop(Color.Parse("#3FB6C9"), 0), new GradientStop(Color.Parse("#1B6F86"), 0.3),
                        new GradientStop(Color.Parse("#0B2C45"), 0.6), new GradientStop(Color.Parse("#040714"), 1),
                    },
                },
            }, 0, 0);
            tl.Add(haze, OpacityProperty, new Key<double>(2.0, 0), new Key<double>(2.7, 1, CssEaseInOut));

            // The glow behind the "+": a 520 px disc, its CSS stops (on a farthest-corner radius of 368) mapped onto its own 260.
            var cyan = Color.FromRgb(30, 160, 190);
            var glow = Place(stage, new Avalonia.Controls.Shapes.Ellipse
            {
                Name = "disneyGlow",
                Width = 520,
                Height = 520,
                Opacity = 0,
                Fill = new RadialGradientBrush
                {
                    GradientStops =
                    {
                        new GradientStop(Color.Parse("#C8FBFF"), 0), new GradientStop(Color.Parse("#4FE3F0"), 0.354),
                        new GradientStop(Color.FromArgb(128, cyan.R, cyan.G, cyan.B), 0.707), new GradientStop(Color.FromArgb(0, cyan.R, cyan.G, cyan.B), 0.99),
                    },
                },
            }, 1060, 340);
            var glowScale = new MatrixTransform();
            glow.RenderTransform = glowScale;
            tl.Add(t =>
            {
                var g = Timeline.Progress(t, 1.45, 2.25, CssEaseOut);
                glowScale.Matrix = TransformValue.Scale(Piece(g, GlowOffsets, GlowScale)).ToMatrix();
                glow.Opacity = t >= 2.3 ? Timeline.Lerp(0.55, 0, Timeline.Progress(t, 2.3, 2.9, CssEase)) : Piece(g, GlowOffsets, GlowOpacity);
            });

            // The wordmark, centred where the mockup's is (centre 960, 538): a black silhouette of it first, then the white
            // wordmark fading in over it (as CSS brightness 0 → 1 would), its cool glow with it.
            if (Load(ProviderAssets.Wordmark(_skin.Key)) is { } mark)
            {
                double w = mark.Size.Width, h = mark.Size.Height, x = 960 - w / 2, y = 538 - h / 2;
                // CSS's drop-shadow(0 0 16px rgba(200,250,255,.6)), drawn once offline: the wordmark's shape blurred (σ 8 px) and
                // tinted, with 32 px of room each side (see ASSETS.md).
                var halo = Load(new Uri("avares://Baird/Assets/Providers/disney-wordmark-glow.png")) is { } shine
                    ? Place(stage, new Image { Name = "disneyHalo", Source = shine, Width = shine.Size.Width, Height = shine.Size.Height, Stretch = Stretch.Fill, Opacity = 0 },
                        960 - shine.Size.Width / 2, 538 - shine.Size.Height / 2)
                    : null;
                var silhouette = Place(stage, new Border
                {
                    Name = "disneySilhouette",
                    Width = w,
                    Height = h,
                    Opacity = 0,
                    Background = new SolidColorBrush(Colors.Black),
                    OpacityMask = new ImageBrush(mark) { Stretch = Stretch.Fill },
                }, x, y);
                var word = Place(stage, new Image { Name = "openingWordmark", Source = mark, Width = w, Height = h, Stretch = Stretch.Fill, Opacity = 0 }, x, y);
                tl.Add(silhouette, OpacityProperty, new Key<double>(1.5, 0), new Key<double>(1.85, 1, CssEase));
                tl.Add(word, OpacityProperty, new Key<double>(2.0, 0), new Key<double>(2.6, 1, CssEaseInOut));
                if (halo != null) tl.Add(halo, OpacityProperty, new Key<double>(2.0, 0), new Key<double>(2.6, 1, CssEaseInOut));
            }

            // The arc of light: a quadratic curve drawn on by its dash, a soft orange glow under it.
            var curve = Geometry.Parse("M 744,476 Q 1040,240 1336,500");
            var length = QuadLength(new Point(744, 476), new Point(1040, 240), new Point(1336, 500));
            var light = new[]
            {
                // CSS's drop-shadow(0 0 12px #ff9d2e) without a blur: stacked strokes, fainter as they widen.
                Arc(stage, curve, "disneyArcGlow", Color.FromArgb(14, 255, 157, 46), 30),
                Arc(stage, curve, "disneyArcGlow", Color.FromArgb(26, 255, 157, 46), 24),
                Arc(stage, curve, "disneyArcGlow", Color.FromArgb(40, 255, 157, 46), 18),
                Arc(stage, curve, "disneyArcGlow", Color.FromArgb(64, 255, 157, 46), 13),
                Arc(stage, curve, "disneyArc", Color.Parse("#FFC46B"), 8),
            };
            foreach (var path in light) path.StrokeDashArray = new Avalonia.Collections.AvaloniaList<double> { length / path.StrokeThickness, 2 * length / path.StrokeThickness };
            Easing draw = CubicBezier(0.4, 0, 0.2, 1);
            tl.Add(t =>
            {
                var p = Timeline.Progress(t, 0.1, 1.5, draw);
                var opacity = p <= 0 ? 0 : 1 - Timeline.Progress(t, 2.1, 2.6, CssEase);
                foreach (var path in light)
                {
                    // Dash units are stroke thicknesses: a dash the curve's length, offset back so only p of it is on the curve.
                    path.StrokeDashOffset = (1 - p) * length / path.StrokeThickness;
                    path.Opacity = opacity;
                }
            });
            FadeOut(3.2, 3.5);
        }

        private static Avalonia.Controls.Shapes.Path Arc(Canvas stage, Geometry curve, string name, Color colour, double thickness) =>
            Place(stage, new Avalonia.Controls.Shapes.Path
            {
                Name = name,
                Data = curve,
                Stroke = new SolidColorBrush(colour),
                StrokeThickness = thickness,
                StrokeLineCap = PenLineCap.Round,
                Opacity = 0,
            }, 0, 0);

        /// <summary>A quadratic Bézier's length (summed over short chords).</summary>
        private static double QuadLength(Point a, Point c, Point b)
        {
            double length = 0;
            var last = a;
            for (var i = 1; i <= 200; i++)
            {
                var u = i / 200.0;
                var p = a * ((1 - u) * (1 - u)) + c * (2 * u * (1 - u)) + b * (u * u);
                length += Point.Distance(last, p);
                last = p;
            }
            return length;
        }

        /// <summary>A CSS keyframe list (linear between keyframes) at overall progress g: offsets ascending from 0 to 1.</summary>
        private static double Piece(double g, double[] offsets, double[] values)
        {
            var i = 1;
            while (i < offsets.Length - 1 && g > offsets[i]) i++;
            var p = (g - offsets[i - 1]) / (offsets[i] - offsets[i - 1]);
            return Timeline.Lerp(values[i - 1], values[i], Math.Clamp(p, 0, 1));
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
            Timeline.Add(this, OpacityProperty, new Key<double>(from, 1), new Key<double>(to, 0, CssEase));

        // ------------------------------------------------------------------ helpers

        private Image? Logo() => Picture(ProviderAssets.Logo(_skin.Key), "openingLogo");

        /// <summary>The service's wordmark (ITVX's, Prime Video's), not its square app icon, fitted within 600×340; null where none is bundled.</summary>
        private Image? Wordmark() => ProviderAssets.Wordmark(_skin.Key) is { } uri ? Picture(uri, "openingWordmark") : null;

        private Image? Picture(Uri uri, string name) =>
            Load(uri) is { } bitmap ? new Image { Name = name, Source = bitmap, Stretch = Stretch.Uniform, Width = 600, Height = 340 } : null;

        private Bitmap? Load(Uri? uri)
        {
            if (uri == null) return null;
            try
            {
                using var stream = AssetLoader.Open(uri);
                return new Bitmap(stream);
            }
            catch (Exception ex) { Console.WriteLine($"[Opening] {_skin.Key} {uri}: {ex.Message}"); return null; }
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
