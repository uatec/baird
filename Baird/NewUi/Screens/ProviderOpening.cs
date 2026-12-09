using System;
using System.Collections.Generic;
using System.Threading.Tasks;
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
    /// drives its picture, put at an exact time on every frame (from a stopwatch, so a late frame just jumps on). Its parts are
    /// built and put at t=0 before it shows; its clock and sound start once that first frame is on screen (never counting the
    /// time the page took to build), and both end together at its <see cref="Duration"/>. <see cref="NearlyOver"/> tells the
    /// page when it may start its own work. Each run logs how smoothly it ran. <see cref="Seek"/> draws any moment
    /// without playing (tests, frame comparison). Nothing runs once it's gone, its sound included. It removes itself at the
    /// end, or sooner when <see cref="Skip"/>ped.
    /// </summary>
    public sealed class ProviderOpening : Panel
    {
        private static readonly TimeSpan SkipFade = TimeSpan.FromMilliseconds(150);
        private readonly ProviderSkin _skin;
        private readonly ISoundPlayer? _sounds;
        private readonly List<IDisposable> _timers = new();
        /// <summary>The pictures it decoded for itself (wordmarks, glows): freed once it's gone.</summary>
        private readonly List<Bitmap> _bitmaps = new();
        private Action? _ended;
        private bool _built, _playing, _over;
        /// <summary>Its sound while it may still be playing (it ends with the picture, however that ends).</summary>
        private IDisposable? _sound;

        public OpeningStyle Style => _skin.Opening;

        /// <summary>
        /// How long before its end the page behind may ask for its rows (off the UI thread; it builds them once the opening is
        /// <see cref="Gone"/>): 0.6 s, where each opening holds still; Netflix moves until its closing ribbon is gone (3.95), so
        /// its page waits until then.
        /// </summary>
        public static TimeSpan NearlyOverLeadOf(string key) => key == "netflix" ? TimeSpan.FromSeconds(0.05) : TimeSpan.FromSeconds(0.6);

        /// <summary>This one's <see cref="NearlyOverLeadOf"/>.</summary>
        public TimeSpan NearlyOverLead => NearlyOverLeadOf(_skin.Key);
        /// <summary>
        /// Should no frame come (a headless or hidden top level), it starts on the wall clock once two waits this long pass in a
        /// row with no frame callback: the first wait may end only because a stall did (its timer runs late, after the stall), so
        /// it never starts the clock itself.
        /// </summary>
        private static readonly TimeSpan FirstFrameWait = TimeSpan.FromSeconds(0.5);
        private readonly TaskCompletionSource _nearlyOver = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _gone = new(TaskCreationOptions.RunContinuationsAsynchronously);
        /// <summary>The clock's time at OK, at its first frame and its last; NaN until then.</summary>
        private double _okAt = double.NaN, _start = double.NaN, _last = double.NaN;
        /// <summary>A frame callback has come (the frame it draws, t=0, is being laid out): the next one starts the clock.</summary>
        private bool _firstCalled;
        /// <summary>Frame callbacks so far (the wall-clock fallback starts it only while none come).</summary>
        private int _callbacks;
        private int _frames, _slowFrames;
        private double _slowest;
        /// <summary>The most slow frames whose time and gap the run's log lists (the rest are only counted).</summary>
        internal const int SlowListed = 30;
        /// <summary>Each listed slow frame's opening time and its gap, in seconds: filled in place, nothing allocated per frame.</summary>
        private readonly double[] _slowAt = new double[SlowListed], _slowGap = new double[SlowListed];
        private bool _wallClock;
        /// <summary>When its fade-out starts (the first moment the page beneath shows through), in seconds; never, until built.</summary>
        private double _fadeFrom = double.PositiveInfinity;
        private bool _uncovered;

        /// <summary>
        /// Raised once, on the UI thread, when the page beneath may be drawn again: its fade-out starts (it's opaque until then,
        /// so the page needn't be drawn under it), it's skipped, or it ends however it ends.
        /// </summary>
        public event Action? Uncovering;

        /// <summary>When its fade-out starts, in seconds (built on first use).</summary>
        internal double FadeFrom { get { Build(); return _fadeFrom; } }

        /// <summary>Whether it still covers the page wholly (opaque, playing or yet to play).</summary>
        public bool Covers => !_uncovered;

        /// <summary>
        /// Done when the page behind may start its own work: <see cref="NearlyOverLead"/> before the end, or at once when it's
        /// skipped or stopped.
        /// </summary>
        public Task NearlyOver => _nearlyOver.Task;

        /// <summary>Done once it's gone, however it ended (its end, a skip's fade, or <see cref="Stop"/>): background work may go on.</summary>
        public Task Gone => _gone.Task;

        /// <summary>When OK was pressed, on <see cref="Clock"/>'s scale (null: when it's played); for the log's start delay.</summary>
        internal double? OkAt { get; set; }

        /// <summary>Where each run's smoothness line goes.</summary>
        internal Action<string> Log { get; set; } = Console.WriteLine;

        /// <summary>The default <see cref="Clock"/>: a monotonic time in seconds.</summary>
        public static double Now() => System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency;

        /// <summary>Its picture's tracks (each style's builder registers on it).</summary>
        internal Timeline Timeline { get; } = new();

        /// <summary>How long it runs, start to gone.</summary>
        public TimeSpan Duration => DurationOf(_skin.Key);

        /// <summary>The time last drawn, in seconds.</summary>
        public double Time { get; private set; }

        /// <summary>A time in seconds (its zero anywhere); null: <see cref="Now"/>, with wall-clock backstops. Tests set it to drive <see cref="Frame"/>.</summary>
        internal Func<double>? Clock { get; set; }

        /// <summary>Where its sound is looked for; null: <see cref="ProviderAssets.SoundDirectories"/>.</summary>
        internal IEnumerable<string>? SoundDirectories { get; set; }

        /// <summary>How long each space's opening runs, start to gone (the sounds are cut to the same lengths).</summary>
        public static TimeSpan DurationOf(string key) => key switch
        {
            "netflix" => TimeSpan.FromSeconds(4.0),
            "disney" => TimeSpan.FromSeconds(4.9),
            "iplayer" => TimeSpan.FromSeconds(3.2),
            "itvx" => TimeSpan.FromSeconds(4.1),
            "channel4" => TimeSpan.FromSeconds(4.8),
            "prime" => TimeSpan.FromSeconds(5.2),
            _ => TimeSpan.FromSeconds(0.9),
        };

        /// <summary>
        /// Each opening's pace: anchors (tightened time → its time here) from the approved longer mockup's <c>WARP</c>
        /// (docs/superpowers/specs/2026-12-09-cinematic-openings/gen_mockup_long.py). Its builder is written on the tightened
        /// timings (the first mockup's) and puts every key time through these, so each follows the real ident's own pace.
        /// </summary>
        private static readonly (double Tight, double Long)[] NetflixPace = { (0, 0), (0.39, 0.39), (1.7, 1.8), (2.15, 2.3), (2.75, 3.6), (2.8, 4.0) };
        private static readonly (double Tight, double Long)[] DisneyPace = { (0, 0), (1.5, 1.9), (2.25, 2.7), (2.6, 3.25), (3.2, 4.6), (3.5, 4.9) };
        private static readonly (double Tight, double Long)[] IplayerPace = { (0, 0), (1.9, 2.0), (2.35, 2.9), (2.6, 3.2) };
        private static readonly (double Tight, double Long)[] ItvxPace =
            { (0, 0.1), (0.35, 0.6), (0.38, 0.9), (0.85, 1.4), (1.6, 2.2), (1.9, 2.45), (1.95, 2.5), (2.25, 3.0), (2.7, 3.8), (3.0, 4.1) };
        private static readonly (double Tight, double Long)[] Channel4Pace = { (0, 0), (0.05, 0.1), (1.6, 3.0), (1.75, 3.45), (2.2, 3.85), (2.35, 3.95), (2.9, 4.5), (3.2, 4.8) };
        private static readonly (double Tight, double Long)[] PrimePace = { (0, 0), (1.0, 1.4), (1.35, 1.9), (1.9, 2.9), (1.98, 3.0), (3.1, 4.9), (3.4, 5.2) };

        /// <summary>
        /// A tightened time <paramref name="t"/> on the longer timeline: linear between <paramref name="anchors"/> (ascending
        /// tightened times), at the real pace (slope 1) before the first and past the last, as the mockup's <c>W()</c>. A span
        /// [a, a + d] becomes [Warp(a), Warp(a + d)].
        /// </summary>
        internal static double Warp((double Tight, double Long)[] anchors, double t)
        {
            if (t <= anchors[0].Tight) return anchors[0].Long + (t - anchors[0].Tight);
            for (var i = 1; i < anchors.Length; i++)
            {
                if (t > anchors[i].Tight) continue;
                var (t0, l0) = anchors[i - 1];
                var (t1, l1) = anchors[i];
                return l0 + (t - t0) * (l1 - l0) / (t1 - t0);
            }
            var (tl, ll) = anchors[^1];
            return ll + (t - tl);
        }

        /// <summary>The space's warp (tightened time → its time here); unwarped for a space without an opening of its own.</summary>
        internal static Func<double, double> WarpOf(string key)
        {
            var anchors = key switch
            {
                "netflix" => NetflixPace,
                "disney" => DisneyPace,
                "iplayer" => IplayerPace,
                "itvx" => ItvxPace,
                "channel4" => Channel4Pace,
                "prime" => PrimePace,
                _ => null,
            };
            return anchors == null ? t => t : t => Warp(anchors, t);
        }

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

        /// <summary>
        /// Puts it at t=0 and asks for frames; its clock and sound start on the first frame presented (see <see cref="Frame"/>).
        /// <paramref name="ended"/> runs once it's gone, however it ended.
        /// </summary>
        public void Play(Action? ended = null)
        {
            if (_playing || _over) return;
            _ended = ended;
            Build(); // its parts and pictures, before it shows
            if (Clock == null)
            {
                Clock = Now;
                _wallClock = true;
                WaitForFirstFrame(_callbacks, false);
            }
            _okAt = OkAt ?? Clock();
            _playing = true;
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

        /// <summary>
        /// One frame: the picture at the clock's time, or the end once that's reached. The first call's frame (t=0) is still to
        /// be laid out and drawn; the second finds it on screen and starts the clock (and the sound) there.
        /// </summary>
        internal void Frame()
        {
            if (!_playing || Clock == null) return;
            _callbacks++;
            if (double.IsNaN(_start))
            {
                if (!_firstCalled) _firstCalled = true;
                else Begin();
                return;
            }
            var now = Clock();
            var gap = now - _last;
            _last = now;
            _frames++;
            if (gap > _slowest) _slowest = gap;
            var t = now - _start;
            if (gap > 0.025)
            {
                if (_slowFrames < SlowListed) { _slowAt[_slowFrames] = t; _slowGap[_slowFrames] = gap; }
                _slowFrames++;
            }
            if (t >= _fadeFrom) Uncover(); // this frame starts to fade: the page shows through from it
            if (t >= Duration.TotalSeconds - NearlyOverLead.TotalSeconds) _nearlyOver.TrySetResult();
            if (t >= Duration.TotalSeconds) Finish();
            else Seek(t);
        }

        /// <summary>
        /// The fallback for frames that never come: a wait that saw frame callbacks (or that may have ended with a stall) waits
        /// again; a second quiet one starts it.
        /// </summary>
        private void WaitForFirstFrame(int seen, bool waitedOnce) => _timers.Add(DispatcherTimer.RunOnce(() =>
        {
            if (!_playing || !double.IsNaN(_start)) return;
            if (waitedOnce && _callbacks == seen) Begin();
            else WaitForFirstFrame(_callbacks, true);
        }, FirstFrameWait));

        /// <summary>Its t=0 is on screen: the clock and the sound start now.</summary>
        private void Begin()
        {
            if (!_playing || !double.IsNaN(_start)) return;
            _start = _last = Clock!();
            _frames = 1;
            if (ProviderAssets.OpeningSound(_skin.Key, SoundDirectories) is { } sound) _sound = _sounds?.Play(sound);
            if (_wallClock)
            {
                // The page's cue and the end on the wall clock too, should frames stop coming (a headless or hidden top level).
                var cue = Duration - NearlyOverLead;
                _timers.Add(DispatcherTimer.RunOnce(() => _nearlyOver.TrySetResult(), cue > TimeSpan.Zero ? cue : TimeSpan.FromMilliseconds(1)));
                _timers.Add(DispatcherTimer.RunOnce(Finish, Duration));
            }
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
            _nearlyOver.TrySetResult(); // the page needn't wait for the fade
            Uncover(); // it fades now: the page shows through
            if (_over) return;
            _playing = false;
            Cancel();
            Transitions = new Transitions { new DoubleTransition { Property = OpacityProperty, Duration = SkipFade, Easing = T.Ease } };
            Opacity = 0;
            _timers.Add(DispatcherTimer.RunOnce(End, SkipFade));
        }

        /// <summary>The page is going: the opening ends (its sound with it), if it hadn't.</summary>
        public void Stop() => End();

        private void Uncover()
        {
            if (_uncovered) return;
            _uncovered = true;
            Uncovering?.Invoke();
        }

        private void StopSound()
        {
            _sound?.Dispose();
            _sound = null;
        }

        /// <summary>Runs as it builds (tests: an opening whose build fails).</summary>
        internal Action? Building { get; set; }

        private void Build()
        {
            if (_built) return;
            _built = true;
            Building?.Invoke();
            var end = Duration.TotalSeconds;
            switch (_skin.Opening)
            {
                case OpeningStyle.NetflixN: Netflix(Timeline); break;
                case OpeningStyle.DisneyArc: Disney(Timeline); break;
                case OpeningStyle.IPlayer2022: IPlayer(Timeline); break;
                case OpeningStyle.Itvx: Itvx(Timeline); break;
                case OpeningStyle.Channel4Blocks: Channel4(Timeline); break;
                case OpeningStyle.PrimeArcs: Prime(Timeline); break;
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
        private static readonly Easing CssEaseIn = CubicBezier(0.42, 0, 1, 1);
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

        private static readonly double[] EndOffsets = { 0, 0.25, 0.8, 1 };
        private static readonly double[] EndOpacity = { 0, 1, 1, 0 };
        private static readonly double[] EndTravel = { -120, 0, 520, 840 };
        private static readonly double[] EndWidth = { 0.6, 1, 2.2, 3 };

        /// <summary>
        /// Netflix (4.0 s), on black: the N builds in three parts on the "ta-dum" (left stem up from its foot, the diagonal down
        /// from the top, the right stem down from its top, landing at 0.39), pushes in slowly (to 1.8), then the camera dives
        /// into the left stem (1.80–2.30) as the diagonal and right stem fade, so one red stem fills the screen and fades; 40
        /// light ribbons burst outward from the centre (2.19–4.04, slowing as they spread); a last red ribbon sweeps across
        /// (3.45–3.95), and it fades out 3.8–4.0. Its key times are the tightened ones, put through <see cref="NetflixPace"/>;
        /// the closing ribbon and the fade-out are on the longer timeline as they are.
        /// </summary>
        private void Netflix(Timeline tl)
        {
            static double W(double t) => Warp(NetflixPace, t);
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

            // Each stem grows from a sliver (never scale 0: a singular matrix), unseen until it starts.
            tl.Add(left, new Key<TransformValue>(W(0.05), new TransformValue(ScaleY: 1e-4)), new Key<TransformValue>(W(0.21), new TransformValue(), Snap));
            tl.Add(left, OpacityProperty, new Key<double>(W(0.05), 0), new Key<double>(W(0.05), 1));
            double revealFrom = W(0.15), revealTo = W(0.35);
            tl.Add(t =>
            {
                var rect = new Rect(0, 0, 380, 600 * Timeline.Progress(t, revealFrom, revealTo, CssEaseOut));
                if (rect == reveal.Rect) return;
                reveal.Rect = rect;
                diagonal.InvalidateVisual(); // a clip's geometry changing in place doesn't redraw what it clips
            });
            tl.Add(right, new Key<TransformValue>(W(0.26), new TransformValue(ScaleY: 1e-4)), new Key<TransformValue>(W(0.39), new TransformValue(), Snap));
            tl.Add(diagonal, OpacityProperty, new Key<double>(W(1.72), 1), new Key<double>(W(1.90), 0, CssEase));
            tl.Add(right, OpacityProperty, new Key<double>(W(0.26), 0), new Key<double>(W(0.26), 1), new Key<double>(W(1.72), 1), new Key<double>(W(1.87), 0, CssEase));

            // The push-in (linear), then the dive (one ease-in over its three keyframes): to screen centre at ×14 by 85 %, then
            // stretched tall (×4, ×16) as it fades.
            var nMatrix = new MatrixTransform();
            n.RenderTransform = nMatrix;
            Easing dive = CubicBezier(0.6, 0, 0.9, 0.6);
            double pushFrom = W(0.39), diveFrom = W(1.7), diveTo = W(2.15);
            tl.Add(t =>
            {
                double sx, sy, x = 0, opacity = 1;
                if (t < diveFrom) sx = sy = Timeline.Lerp(1, 1.07, Timeline.Progress(t, pushFrom, diveFrom));
                else
                {
                    var g = Timeline.Progress(t, diveFrom, diveTo, dive);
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
            // Each fades by its brush, not its own opacity: one fill each, so no offscreen layer per ribbon per frame.
            var ribbons = new Border[RibbonColours.Length];
            var shades = new LinearGradientBrush[ribbons.Length];
            var moves = new MatrixTransform[ribbons.Length];
            var burstFrom = new double[ribbons.Length];
            var burstTo = new double[ribbons.Length];
            for (var i = 0; i < ribbons.Length; i++)
            {
                burstFrom[i] = W(2.05 + (i % 7) * 0.015);
                burstTo[i] = W(2.05 + (i % 7) * 0.015 + 0.7);
                var c = Color.Parse(RibbonColours[i]);
                var clear = Color.FromArgb(0, c.R, c.G, c.B);
                ribbons[i] = Place(stage, new Border
                {
                    Name = "netflixRibbon",
                    Width = 2 * (6 + (i * 7) % 18),
                    Height = 1160,
                    IsVisible = false,
                    RenderTransform = moves[i] = new MatrixTransform(),
                    Background = shades[i] = new LinearGradientBrush
                    {
                        Opacity = 0,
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
                    var g = Timeline.Progress(t, burstFrom[i], burstTo[i], CssEaseOut);
                    var dx = 2 * (i - 20) * (18 + (i % 5) * 6);
                    var opacity = Piece(g, RibbonOffsets, RibbonOpacity);
                    shades[i].Opacity = opacity;
                    ribbons[i].IsVisible = opacity > 0;
                    moves[i].Matrix = new TransformValue(dx * Piece(g, RibbonOffsets, RibbonTravel), 0, Piece(g, RibbonOffsets, RibbonWidth), 1).ToMatrix();
                }
            });

            // The closing ribbon: one wide red light sweeping in from the left of centre and away right, widening as it goes
            // (one ease-in over its keyframes); like the burst it fades by its brush.
            var red = Color.Parse("#E50914");
            var endShade = new LinearGradientBrush
            {
                Opacity = 0,
                StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(Color.FromArgb(0, red.R, red.G, red.B), 0), new GradientStop(red, 0.15), new GradientStop(Color.Parse("#FF3B2F"), 0.5),
                    new GradientStop(red, 0.85), new GradientStop(Color.FromArgb(0, red.R, red.G, red.B), 1),
                },
            };
            var endMove = new MatrixTransform();
            var end = Place(stage, new Border { Name = "netflixEnd", Width = 56, Height = 1160, IsVisible = false, Background = endShade, RenderTransform = endMove }, 932, -40);
            tl.Add(t =>
            {
                var g = Timeline.Progress(t, 3.45, 3.95, CssEaseIn);
                var opacity = Piece(g, EndOffsets, EndOpacity);
                endShade.Opacity = opacity;
                end.IsVisible = opacity > 0;
                endMove.Matrix = new TransformValue(Piece(g, EndOffsets, EndTravel), 0, Piece(g, EndOffsets, EndWidth), 1).ToMatrix();
            });
            FadeOut(3.8, 4.0);
        }

        private static readonly double[] GlowOffsets = { 0, 0.45, 1 };
        private static readonly double[] GlowOpacity = { 0, 1, 0.55 };
        private static readonly double[] GlowScale = { 0.2, 1.3, 1.6 };

        /// <summary>
        /// Disney+ (4.9 s), on near-black navy: a gold arc of light draws itself where the wordmark's arc will be (0.13–1.90);
        /// a cyan glow bursts behind the "+" (1.84–2.70) as the wordmark appears as a black silhouette against it (1.90–2.27);
        /// a teal haze rises (2.43–3.48) as the wordmark turns silver-white with a soft glow and the arc and glow fade; it holds,
        /// then fades out 4.6–4.9. The wordmark is drawn at its bitmap's size, never larger. Its key times are the tightened
        /// ones, put through <see cref="DisneyPace"/>.
        /// </summary>
        private void Disney(Timeline tl)
        {
            static double W(double t) => Warp(DisneyPace, t);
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
            tl.Add(haze, OpacityProperty, new Key<double>(W(2.0), 0), new Key<double>(W(2.7), 1, CssEaseInOut));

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
            double glowFrom = W(1.45), glowTo = W(2.25), glowOut = W(2.3), glowGone = W(2.9);
            tl.Add(t =>
            {
                var g = Timeline.Progress(t, glowFrom, glowTo, CssEaseOut);
                glowScale.Matrix = TransformValue.Scale(Piece(g, GlowOffsets, GlowScale)).ToMatrix();
                glow.Opacity = t >= glowOut ? Timeline.Lerp(0.55, 0, Timeline.Progress(t, glowOut, glowGone, CssEase)) : Piece(g, GlowOffsets, GlowOpacity);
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
                tl.Add(silhouette, OpacityProperty, new Key<double>(W(1.5), 0), new Key<double>(W(1.85), 1, CssEase));
                tl.Add(word, OpacityProperty, new Key<double>(W(2.0), 0), new Key<double>(W(2.6), 1, CssEaseInOut));
                if (halo != null) tl.Add(halo, OpacityProperty, new Key<double>(W(2.0), 0), new Key<double>(W(2.6), 1, CssEaseInOut));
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
            double drawFrom = W(0.1), drawTo = W(1.5), arcOut = W(2.1), arcGone = W(2.6);
            tl.Add(t =>
            {
                var p = Timeline.Progress(t, drawFrom, drawTo, draw);
                var opacity = p <= 0 ? 0 : 1 - Timeline.Progress(t, arcOut, arcGone, CssEase);
                foreach (var path in light)
                {
                    // Dash units are stroke thicknesses: a dash the curve's length, offset back so only p of it is on the curve.
                    path.StrokeDashOffset = (1 - p) * length / path.StrokeThickness;
                    path.Opacity = opacity;
                }
            });
            FadeOut(W(3.2), W(3.5));
        }

        /// <summary>A CSS radial-gradient(ellipse at cx cy) ground, edge to edge: its farthest-corner ellipse, keeping the
        /// farthest-side aspect, is √2 × the farthest sides (relative to the opening's own size, whatever that is).</summary>
        private static RadialGradientBrush RadialGround(double cx, double cy, params (string Colour, double At)[] stops)
        {
            var at = new RelativePoint(cx, cy, RelativeUnit.Relative);
            var brush = new RadialGradientBrush
            {
                Center = at,
                GradientOrigin = at,
                RadiusX = new RelativeScalar(Math.Sqrt(2) * Math.Max(cx, 1 - cx), RelativeUnit.Relative),
                RadiusY = new RelativeScalar(Math.Sqrt(2) * Math.Max(cy, 1 - cy), RelativeUnit.Relative),
            };
            foreach (var (colour, offset) in stops) brush.GradientStops.Add(new GradientStop(Color.Parse(colour), offset));
            return brush;
        }

        private static readonly double[] ThirdOffsets = { 0, 0.5, 1 };
        private static readonly double[] IplayerGlowOpacity = { 0, 1, 0.6 };
        /// <summary>Where each block's centre lands on the play triangle (from the stage's centre line) and its turn.</summary>
        private static readonly (double X, double Y, double Turn)[] IplayerCorners = { (-120, -90, 20), (-120, 90, -25), (60, 0, 45) };

        /// <summary>
        /// BBC iPlayer, 2022 (3.2 s, silent), dark with a purple bloom: three white BBC blocks (B, B, C in Reith Bold) slide in
        /// from the right (0.05/0.18/0.31); they turn pink as their letters vanish (0.79–0.95), then spin and shrink onto the
        /// corners of a play triangle (0.95–1.47) and go; the rounded pink→violet triangle lands (1.42–1.79), "iPLAYER" slides
        /// in beside it (1.63–2.0) with a pink glow swelling behind; it holds, then fades out 2.9–3.2. Its key times are the
        /// tightened ones, put through <see cref="IplayerPace"/>.
        /// </summary>
        private void IPlayer(Timeline tl)
        {
            static double W(double t) => Warp(IplayerPace, t);
            Background = RadialGround(0.7, 0.3, ("#3B1250", 0), ("#140B1F", 0.45), ("#0D0D0D", 0.8));
            var stage = Stage();
            var reith = ProviderAssets.TitleFont("iplayer");
            Color pink = Color.Parse("#FF4C98"), violet = Color.Parse("#B94FF0");

            // The glow: CSS radial-gradient(circle) in a 720×480 ellipse, a circle out to its farthest corner (432.7), clear at 70 %.
            var glow = Place(stage, new Avalonia.Controls.Shapes.Ellipse
            {
                Name = "iplayerGlow",
                Width = 720,
                Height = 480,
                Opacity = 0,
                Fill = new RadialGradientBrush
                {
                    Center = new RelativePoint(360, 240, RelativeUnit.Absolute),
                    GradientOrigin = new RelativePoint(360, 240, RelativeUnit.Absolute),
                    RadiusX = new RelativeScalar(432.7, RelativeUnit.Absolute),
                    RadiusY = new RelativeScalar(432.7, RelativeUnit.Absolute),
                    GradientStops = { new GradientStop(Color.FromArgb(115, pink.R, pink.G, pink.B), 0), new GradientStop(Color.FromArgb(0, pink.R, pink.G, pink.B), 0.7) },
                },
            }, 600, 300);
            double glowFrom = W(1.4), glowTo = W(2.2);
            tl.Add(t => glow.Opacity = Piece(Timeline.Progress(t, glowFrom, glowTo, CssEase), ThirdOffsets, IplayerGlowOpacity));

            // The blocks: 140 px squares, 180 apart, centred on the stage's centre line.
            var spin = CubicBezier(0.5, 0, 0.2, 1);
            double pinkFrom = W(0.75), spinFrom = W(0.9), spinTo = W(1.4), goneAt = W(1.6);
            for (var i = 0; i < 3; i++)
            {
                var ground = new SolidColorBrush(Colors.White);
                var ink = new SolidColorBrush(Colors.Black);
                var move = new MatrixTransform();
                var block = Place(stage, new Border
                {
                    Name = "iplayerBlock",
                    Width = 140,
                    Height = 140,
                    CornerRadius = new CornerRadius(8),
                    Background = ground,
                    Opacity = 0,
                    RenderTransform = move,
                    Child = new TextBlock
                    {
                        Text = i == 2 ? "C" : "B",
                        FontFamily = reith,
                        FontWeight = FontWeight.Bold,
                        FontSize = 88,
                        Foreground = ink,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                    },
                }, 720 + i * 180, 470);
                var (cx, cy, turn) = IplayerCorners[i];
                double inAt = W(0.05 + i * 0.12), landAt = W(0.05 + i * 0.12 + 0.3), dx = 960 + cx - (790 + i * 180);
                tl.Add(t =>
                {
                    var slide = Timeline.Progress(t, inAt, landAt, Snap);
                    var pinked = Timeline.Progress(t, pinkFrom, spinFrom, CssEase);
                    ground.Color = Timeline.Lerp(Colors.White, pink, pinked);
                    ink.Color = Color.FromArgb((byte)Math.Round(255 * (1 - pinked)), 0, 0, 0);
                    if (t < spinFrom) move.Matrix = new TransformValue(TranslateX: 280 * (1 - slide)).ToMatrix();
                    else
                    {
                        var g = Timeline.Progress(t, spinFrom, spinTo, spin);
                        var scale = Timeline.Lerp(1, 0.55, g);
                        move.Matrix = new TransformValue(dx * g, cy * g, scale, scale, (turn + 180) * g).ToMatrix();
                    }
                    block.Opacity = t < spinTo ? slide : 1 - Timeline.Progress(t, spinTo, goneAt, CssEase);
                });
            }

            // The play triangle: a rounded triangle (a round-joined stroke round its fill), pink to violet across it.
            var gradient = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                GradientStops = { new GradientStop(pink, 0), new GradientStop(violet, 1) },
            };
            var triangle = Place(stage, new Avalonia.Controls.Shapes.Path
            {
                Name = "iplayerTriangle",
                Width = 220,
                Height = 220,
                Data = Geometry.Parse("M 44,28 L 192,110 L 44,192 Z"),
                Fill = gradient,
                Stroke = gradient,
                StrokeThickness = 28,
                StrokeJoin = PenLineJoin.Round,
                Opacity = 0,
                RenderTransformOrigin = new RelativePoint(110, 110, RelativeUnit.Absolute),
            }, 636, 430);
            tl.Add(triangle, new Key<TransformValue>(W(1.35), new TransformValue(240, 0, 0.5, 0.5, -30)), new Key<TransformValue>(W(1.7), new TransformValue(), Snap));
            tl.Add(triangle, OpacityProperty, new Key<double>(W(1.35), 0), new Key<double>(W(1.7), 1, Snap));

            // iPLAYER beside it, sliding in from the left.
            var word = Place(stage, new TextBlock
            {
                Name = "iplayerWord",
                Text = "iPLAYER",
                FontFamily = reith,
                FontWeight = FontWeight.Bold,
                FontSize = 152,
                LetterSpacing = 4,
                Foreground = new SolidColorBrush(pink),
                Opacity = 0,
            }, 900, IplayerWordTop);
            tl.Add(word, new Key<TransformValue>(W(1.55), TransformValue.Translate(-60, 0)), new Key<TransformValue>(W(1.9), new TransformValue(), CssEaseOut));
            tl.Add(word, OpacityProperty, new Key<double>(W(1.55), 0), new Key<double>(W(1.9), 1, CssEaseOut));
            FadeOut(W(2.35), W(2.6));
        }

        /// <summary>The top of "iPLAYER"'s line box: the mockup's CSS top (228) ×2; its glyphs land within 1 px of the mockup's.</summary>
        private const double IplayerWordTop = 456;

        private static readonly double[] TwinkleScale = { 0, 1.6, 0.6 };
        private static readonly double[] TwinkleOpacity = { 0, 1, 0 };
        private static readonly double[] LandOffsets = { 0, 0.7, 1 };
        private static readonly double[] LandScale = { 0.4, 1.1, 1 };
        private static readonly double[] LandOpacity = { 0, 1, 1 };

        /// <summary>
        /// ITVX (4.1 s), dark teal-navy: a tiny lime × twinkles (0.1–0.6); the big X lands (0.9, ×0.4 → 1.1 → 1); four
        /// chevrons each side fly in from off-screen (0.92–1.52, staggered) and pulse (1.4–2.2), then collapse into the X
        /// (2.2–2.68); the X slides right into its place in the wordmark as the wordmark fades in (2.5–3.18); it holds, then
        /// fades out 3.8–4.1. The wordmark is drawn at its bitmap's size, never larger. Its key times are the tightened ones,
        /// put through <see cref="ItvxPace"/>.
        /// </summary>
        private void Itvx(Timeline tl)
        {
            static double W(double t) => Warp(ItvxPace, t);
            Background = RadialGround(0.5, 0.5, ("#12344A", 0), ("#0B2232", 0.7), ("#081A27", 1));
            var stage = Stage();
            var lime = new SolidColorBrush(Color.Parse("#DEEB52"));

            // The twinkle: a small ×, as the mockup's 40 px bold "×" glyph.
            var twinkle = Place(stage, new Avalonia.Controls.Shapes.Path
            {
                Name = "itvxTwinkle",
                Width = 40,
                Height = 40,
                Data = Geometry.Parse("M 12,12 L 28,28 M 28,12 L 12,28"),
                Stroke = lime,
                StrokeThickness = 5,
                StrokeLineCap = PenLineCap.Round,
                Opacity = 0,
                RenderTransform = new MatrixTransform(),
            }, 940, 520);
            var twinkleMove = (MatrixTransform)twinkle.RenderTransform!;
            double twinkleFrom = W(0), twinkleTo = W(0.35);
            tl.Add(t =>
            {
                var g = Timeline.Progress(t, twinkleFrom, twinkleTo, CssEase);
                twinkleMove.Matrix = TransformValue.Scale(Math.Max(Piece(g, ThirdOffsets, TwinkleScale), 1e-4)).ToMatrix(); // never a singular matrix
                twinkle.Opacity = Piece(g, ThirdOffsets, TwinkleOpacity);
            });

            // The X: lands with an overshoot, then slides right into the wordmark's X as it fades.
            var xMove = new MatrixTransform();
            var x = Place(stage, new Avalonia.Controls.Shapes.Path
            {
                Name = "itvxX",
                Width = 240,
                Height = 240,
                Data = Geometry.Parse("M 40,40 L 200,200 M 200,40 L 40,200"),
                Stroke = lime,
                StrokeThickness = 52,
                StrokeLineCap = PenLineCap.Round,
                Opacity = 0,
                RenderTransform = xMove,
            }, 840, 420);
            double landFrom = W(0.38), landTo = W(0.63), slideFrom = W(1.95), slideTo = W(2.25);
            tl.Add(t =>
            {
                if (t < slideFrom)
                {
                    var g = Timeline.Progress(t, landFrom, landTo, CssEaseOut);
                    xMove.Matrix = TransformValue.Scale(Piece(g, LandOffsets, LandScale)).ToMatrix();
                    x.Opacity = Piece(g, LandOffsets, LandOpacity);
                }
                else
                {
                    var g = Timeline.Progress(t, slideFrom, slideTo, CssEaseInOut);
                    var scale = Timeline.Lerp(1, 0.9, g);
                    xMove.Matrix = new TransformValue(220 * g, 0, scale, scale).ToMatrix();
                    x.Opacity = 1 - g;
                }
            });

            // Four chevrons each side, 140 px apart from 220 px out, pointing away from the X.
            var collapse = CubicBezier(0.6, 0, 0.9, 0.5);
            var chevrons = new Avalonia.Controls.Shapes.Polyline[8];
            var moves = new MatrixTransform[8];
            // Per chevron row: when it flies in and lands, when it pulses (each of its three pulses this long), when it collapses and is gone.
            double[] flyFrom = new double[4], flyTo = new double[4], pulseFrom = new double[4], pulseLength = new double[4], collapseFrom = new double[4], collapseTo = new double[4];
            for (var i = 0; i < 4; i++)
            {
                flyFrom[i] = W(0.4 + i * 0.07);
                flyTo[i] = W(0.4 + i * 0.07 + 0.35);
                pulseFrom[i] = W(0.85 + i * 0.05);
                pulseLength[i] = W(0.85 + i * 0.05 + 0.25) - pulseFrom[i];
                collapseFrom[i] = W(1.6 + (3 - i) * 0.04);
                collapseTo[i] = W(1.6 + (3 - i) * 0.04 + 0.3);
                foreach (var side in new[] { 1, -1 })
                {
                    var k = 2 * i + (side > 0 ? 0 : 1);
                    var centre = 960 + side * (220 + i * 140);
                    chevrons[k] = Place(stage, new Avalonia.Controls.Shapes.Polyline
                    {
                        Name = "itvxChevron",
                        Width = 120,
                        Height = 180,
                        Points = side > 0
                            ? new Points { new Point(24, 16), new Point(96, 90), new Point(24, 164) }
                            : new Points { new Point(96, 16), new Point(24, 90), new Point(96, 164) },
                        Stroke = lime,
                        StrokeThickness = 32,
                        StrokeLineCap = PenLineCap.Round,
                        StrokeJoin = PenLineJoin.Round,
                        Opacity = 0,
                        RenderTransform = moves[k] = new MatrixTransform(),
                    }, centre - 60, 450);
                }
            }
            tl.Add(t =>
            {
                for (var k = 0; k < 8; k++)
                {
                    int i = k / 2, side = k % 2 == 0 ? 1 : -1;
                    var fly = Timeline.Progress(t, flyFrom[i], flyTo[i], Snap);
                    double opacity = fly, dx = side * 1000 * (1 - fly), scale = 1;
                    if (t >= collapseFrom[i])
                    {
                        var g = Timeline.Progress(t, collapseFrom[i], collapseTo[i], collapse);
                        opacity = 1 - g;
                        dx = -side * (220 + i * 140) * g;
                        scale = Timeline.Lerp(1, 0.4, g);
                    }
                    else if (t >= pulseFrom[i]) opacity = Pulse((t - pulseFrom[i]) / pulseLength[i]);
                    chevrons[k].Opacity = opacity;
                    moves[k].Matrix = new TransformValue(dx, 0, scale, scale).ToMatrix();
                }
            });

            // The wordmark, where the mockup has it (its X where the big X slid to).
            if (Load(ProviderAssets.Wordmark(_skin.Key)) is { } mark)
            {
                double w = mark.Size.Width, h = mark.Size.Height;
                var word = Place(stage, new Image { Name = "openingWordmark", Source = mark, Width = w, Height = h, Stretch = Stretch.Fill, Opacity = 0 }, 960 - w / 2, 434);
                tl.Add(word, OpacityProperty, new Key<double>(W(2.0), 0), new Key<double>(W(2.35), 1, CssEase));
            }
            FadeOut(W(2.7), W(3.0));
        }

        /// <summary>The 4 from blocks, in a 520×600 box at (700, 240): stem, diagonal, crossbar, lower stem, two short pieces (left, top, width, height, turn).</summary>
        private static readonly (double X, double Y, double W, double H, double Turn)[] FourBlocks =
        {
            (1000, 260, 92, 400, 0), (820, 300, 92, 340, 32), (740, 580, 440, 92, 0), (1000, 672, 92, 160, 0), (1180, 580, 72, 92, 0), (1092, 260, 60, 92, 0),
        };
        /// <summary>Where each block pops in (its top-left on the stage) and its turn there.</summary>
        private static readonly (double X, double Y, double Turn)[] FourStarts = { (160, 120, 25), (1400, 160, -30), (240, 760, 40), (1480, 720, -20), (860, 80, 60), (1040, 840, -50) };
        private static readonly string[] FourColours = { "#1F3A93", "#7B2CBF", "#F4C20D", "#8ECAE6", "#E63946", "#2EC4B6" };
        private static readonly double[] PopScale = { 0, 1.15, 1 };

        /// <summary>
        /// Channel 4 (4.8 s), on black: six coloured blocks, each with a flat drop shadow, pop in one by one at scattered
        /// places and turns (about every 0.49 s from 0.1, ×0 → 1.15 → 1); 3.45–3.95 they fly together into the 4 (staggered)
        /// and turn Channel 4 green 3.76–3.95; it holds, then fades out 4.5–4.8. Its key times are the tightened ones, put
        /// through <see cref="Channel4Pace"/>.
        /// </summary>
        private void Channel4(Timeline tl)
        {
            static double W(double t) => Warp(Channel4Pace, t);
            Background = new SolidColorBrush(Colors.Black);
            var stage = Stage();
            var green = Color.Parse("#AAFF89");
            var fly = CubicBezier(0.6, 0, 0.2, 1);
            var shadow = BoxShadows.Parse("12 12 0 0 #59000000"); // CSS 6px 6px 0 rgba(0,0,0,.35), ×2
            double greenFrom = W(2.1), greenTo = W(2.35);
            for (var i = 0; i < FourBlocks.Length; i++)
            {
                var (x, y, w, h, turn) = FourBlocks[i];
                var (sx, sy, startTurn) = FourStarts[i];
                double x0 = sx - x, y0 = sy - y, popAt = W(0.05 + i * 0.26), popped = W(0.05 + i * 0.26 + 0.25), flyAt = W(1.75 + i * 0.03), landed = W(1.75 + i * 0.03 + 0.45);
                var colour = Color.Parse(FourColours[i]);
                var ground = new SolidColorBrush(colour);
                var move = new MatrixTransform();
                var block = Place(stage, new Border { Name = "channel4Block", Width = w, Height = h, Background = ground, BoxShadow = shadow, Opacity = 0, RenderTransform = move }, x, y);
                tl.Add(t =>
                {
                    if (t < flyAt)
                    {
                        var g = Timeline.Progress(t, popAt, popped, CssEaseOut);
                        var scale = Math.Max(Piece(g, LandOffsets, PopScale), 1e-4); // never a singular matrix
                        move.Matrix = new TransformValue(x0, y0, scale, scale, startTurn).ToMatrix();
                        block.Opacity = Piece(g, LandOffsets, LandOpacity);
                    }
                    else
                    {
                        var f = Timeline.Progress(t, flyAt, landed, fly);
                        move.Matrix = new TransformValue(x0 * (1 - f), y0 * (1 - f), 1, 1, Timeline.Lerp(startTurn, turn, f)).ToMatrix();
                        block.Opacity = 1;
                    }
                    ground.Color = Timeline.Lerp(colour, green, Timeline.Progress(t, greenFrom, greenTo, CssEase));
                });
            }
            FadeOut(W(2.9), W(3.2));
        }

        /// <summary>The prime arcs' centre, off the stage's top-left, and the first arc's radius (each next 140 out).</summary>
        private static readonly Point PrimeCentre = new(-400, -520);
        private const double PrimeRadius = 1120;

        /// <summary>
        /// Prime Video (5.2 s), on black: six thick concentric blue arcs, centred off the top-left, sweep in (−14° → 0,
        /// staggered 0.14, 0.07–1.9); 1.4–1.9 they scale up past the camera and vanish as a bright blue field fills the
        /// screen (1.61–1.99); the Amazon smile draws itself left to right (1.9–2.9); 3.0 a hard cut to the wordmark on
        /// black (on the sound's peak); it holds, then fades out 4.9–5.2. The wordmark is drawn at its bitmap's size, never
        /// larger. Its key times are the tightened ones, put through <see cref="PrimePace"/>.
        /// </summary>
        private void Prime(Timeline tl)
        {
            static double W(double t) => Warp(PrimePace, t);
            Background = new SolidColorBrush(Colors.Black);
            // The blue field, edge to edge under the stage.
            // It fades by its brush, not its own opacity (one fill: no full-screen offscreen layer per frame).
            var fieldGround = RadialGround(0.4, 0.5, ("#2D8CFF", 0), ("#0A4FD6", 0.45), ("#031A52", 1));
            fieldGround.Opacity = 0;
            var field = new Panel { Name = "primeField", IsVisible = false, Background = fieldGround };
            Children.Add(field);
            var stage = Stage();

            // The arcs: each a circle stroke in its own stage-sized layer, clipped to it (as the mockup's svgs are), turning
            // and scaling about the circles' centre. Each fades by its stroke's brush, not the layer's opacity: one stroke per
            // layer looks the same, and six full-screen offscreen layers a frame would cost the Pi dearly.
            var arcs = Place(stage, new Canvas { Name = "primeArcs", Width = 1920, Height = 1080 }, 0, 0);
            var fly = CubicBezier(0.6, 0, 0.9, 0.6);
            double flyFrom = W(1.0), flyTo = W(1.35), fadeFrom = W(1.25);
            for (var i = 0; i < 6; i++)
            {
                var r = PrimeRadius + i * 140;
                var shade = new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(PrimeCentre.X - r, PrimeCentre.Y - r, RelativeUnit.Absolute),
                    EndPoint = new RelativePoint(PrimeCentre.X + r, PrimeCentre.Y + r, RelativeUnit.Absolute),
                    GradientStops = { new GradientStop(Color.Parse("#0A3FB8"), 0), new GradientStop(Color.Parse("#1A7BFF"), 0.6), new GradientStop(Color.Parse("#0B1F4D"), 1) },
                    Opacity = 0,
                };
                var layer = Place(arcs, new Canvas
                {
                    Width = 1920,
                    Height = 1080,
                    ClipToBounds = true,
                    IsVisible = false,
                    RenderTransformOrigin = new RelativePoint(PrimeCentre, RelativeUnit.Absolute),
                    RenderTransform = new MatrixTransform(),
                }, 0, 0);
                Place(layer, new Avalonia.Controls.Shapes.Path
                {
                    Name = "primeArc",
                    Data = new EllipseGeometry { Center = PrimeCentre, RadiusX = r, RadiusY = r },
                    StrokeThickness = 88,
                    Stroke = shade, // across the circle's box, corner to corner (SVG objectBoundingBox 0,0 → 1,1)
                }, 0, 0);
                var move = (MatrixTransform)layer.RenderTransform!;
                double sweepFrom = W(0.05 + i * 0.1), sweepTo = W(0.05 + i * 0.1 + 0.8);
                tl.Add(t =>
                {
                    var s = Timeline.Progress(t, sweepFrom, sweepTo, Snap);
                    if (t < flyFrom) move.Matrix = new TransformValue(RotateDeg: -14 * (1 - s)).ToMatrix();
                    else
                    {
                        var f = Timeline.Progress(t, flyFrom, flyTo, fly);
                        var scale = Timeline.Lerp(1, 3.2, f);
                        move.Matrix = new TransformValue(0, 0, scale, scale, 4 * f).ToMatrix();
                    }
                    var opacity = t < fadeFrom ? s : 1 - Timeline.Progress(t, fadeFrom, flyTo, CssEase);
                    shade.Opacity = opacity;
                    layer.IsVisible = opacity > 0;
                });
            }
            tl.Add(arcs, OpacityProperty, new Key<double>(flyTo, 1), new Key<double>(flyTo, 0)); // gone past the camera: nothing left to draw
            double fieldFrom = W(1.15), fieldTo = W(1.4), cut = W(1.98);
            tl.Add(t =>
            {
                var opacity = t >= cut ? 0 : Timeline.Progress(t, fieldFrom, fieldTo, CssEase);
                fieldGround.Opacity = opacity;
                field.IsVisible = opacity > 0;
            });

            // The smile: a curve, light blue to the right, and its arrowhead; it opens out from its left end.
            var smile = Place(stage, new Canvas
            {
                Name = "primeSmile",
                Width = 760,
                Height = 320,
                ClipToBounds = true,
                Opacity = 0,
                RenderTransformOrigin = new RelativePoint(0, 140, RelativeUnit.Absolute),
            }, 600, 400);
            Color deep = Color.Parse("#0D5CFF"), light = Color.Parse("#7EC3FF");
            Place(smile, new Avalonia.Controls.Shapes.Path
            {
                Data = Geometry.Parse("M 20,80 Q 340,280 660,120"),
                StrokeThickness = 52,
                StrokeLineCap = PenLineCap.Round,
                Stroke = new LinearGradientBrush // across the curve's box, left to right
                {
                    StartPoint = new RelativePoint(20, 0, RelativeUnit.Absolute),
                    EndPoint = new RelativePoint(660, 0, RelativeUnit.Absolute),
                    GradientStops = { new GradientStop(deep, 0), new GradientStop(light, 1) },
                },
            }, 0, 0);
            Place(smile, new Avalonia.Controls.Shapes.Path
            {
                Data = Geometry.Parse("M 600,60 L 690,116 L 600,184"),
                StrokeThickness = 48,
                StrokeLineCap = PenLineCap.Round,
                StrokeJoin = PenLineJoin.Round,
                Stroke = new SolidColorBrush(light),
            }, 0, 0);
            tl.Add(smile, new Key<TransformValue>(W(1.35), new TransformValue(ScaleX: 0.1)), new Key<TransformValue>(W(1.9), new TransformValue(), Snap));
            tl.Add(smile, OpacityProperty, new Key<double>(W(1.35), 0), new Key<double>(W(1.9), 1, Snap), new Key<double>(cut, 1), new Key<double>(cut, 0));

            // The cut: the wordmark on black, at its bitmap's size, centred where the mockup has it.
            if (Load(ProviderAssets.Wordmark(_skin.Key)) is { } mark)
            {
                double w = mark.Size.Width, h = mark.Size.Height;
                var word = Place(stage, new Image { Name = "openingWordmark", Source = mark, Width = w, Height = h, Stretch = Stretch.Fill, Opacity = 0 }, 960 - w / 2, 460);
                tl.Add(word, OpacityProperty, new Key<double>(cut, 0), new Key<double>(cut, 1));
            }
            FadeOut(W(3.1), W(3.4));
        }

        /// <summary>The chevrons' pulse: three linear 1 → 0.35 → 1 dips, <paramref name="cycles"/> in; 1 after.</summary>
        private static double Pulse(double cycles)
        {
            if (cycles >= 3) return 1;
            var f = cycles - Math.Floor(cycles);
            return f < 0.5 ? Timeline.Lerp(1, 0.35, f / 0.5) : Timeline.Lerp(0.35, 1, (f - 0.5) / 0.5);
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
        private void FadeOut(double from, double to)
        {
            _fadeFrom = from;
            Timeline.Add(this, OpacityProperty, new Key<double>(from, 1), new Key<double>(to, 0, CssEase));
        }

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
                var bitmap = new Bitmap(stream);
                _bitmaps.Add(bitmap);
                return bitmap;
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
            _nearlyOver.TrySetResult();
            Uncover();
            _gone.TrySetResult();
            if (_over) return;
            _over = true;
            _playing = false;
            Cancel();
            if (!double.IsNaN(_start))
            {
                Log(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "[Opening] {0}: {1} frames in {2:0.00} s, slowest {3:0} ms, {4} over 25 ms, started {5:0} ms after OK",
                    _skin.Key, _frames, _last - _start, _slowest * 1000, _slowFrames, (_start - _okAt) * 1000));
                Log(SlowLine());
            }
            Transitions = null;
            (Parent as Panel)?.Children.Remove(this);
            foreach (var bitmap in _bitmaps) bitmap.Dispose(); // off screen now: nothing draws them again
            _bitmaps.Clear();
            _ended?.Invoke();
        }

        /// <summary>
        /// Where its frames were slow: "[Opening] key slow: 1.23s/45ms, …", each frame gap over 25 ms at the opening's time it
        /// drew (the first <see cref="SlowListed"/>; "none" if there were none).
        /// </summary>
        private string SlowLine()
        {
            var line = new System.Text.StringBuilder("[Opening] ").Append(_skin.Key).Append(" slow: ");
            var listed = Math.Min(_slowFrames, SlowListed);
            if (listed == 0) line.Append("none");
            for (var i = 0; i < listed; i++)
            {
                if (i > 0) line.Append(", ");
                line.Append(string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:0.00}s/{1:0}ms", _slowAt[i], _slowGap[i] * 1000));
            }
            return line.ToString();
        }

        private sealed class Disposer(Action dispose) : IDisposable
        {
            public void Dispose() => dispose();
        }
    }
}
