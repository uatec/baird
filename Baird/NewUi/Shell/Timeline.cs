using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Animation.Easings;
using Avalonia.Media;

namespace Baird.NewUi.Shell
{
    /// <summary>
    /// A keyframe: at <paramref name="At"/> seconds the value is <paramref name="Value"/>. <paramref name="Ease"/> shapes the
    /// segment that arrives at this key (from the key before); null is linear.
    /// </summary>
    public readonly record struct Key<T>(double At, T Value, Easing? Ease = null);

    /// <summary>
    /// A 2D transform as its parts, so it can be interpolated: scaled and rotated about the visual's
    /// <see cref="Visual.RenderTransformOrigin"/> (its centre unless set), then translated, as CSS's
    /// <c>translate(x, y) rotate(r) scale(sx, sy)</c>. Note <c>default(TransformValue)</c> has scale 0 (draws nothing): use
    /// <c>new TransformValue()</c> (the identity) or the named factories.
    /// </summary>
    public readonly record struct TransformValue(double TranslateX = 0, double TranslateY = 0, double ScaleX = 1, double ScaleY = 1, double RotateDeg = 0)
    {
        public TransformValue() : this(0, 0, 1, 1, 0) { }

        public static TransformValue Scale(double s) => new(ScaleX: s, ScaleY: s);
        public static TransformValue Translate(double x, double y) => new(TranslateX: x, TranslateY: y);

        public Matrix ToMatrix() =>
            Matrix.CreateScale(ScaleX, ScaleY) * Matrix.CreateRotation(RotateDeg * Math.PI / 180) * Matrix.CreateTranslation(TranslateX, TranslateY);

        public static TransformValue Lerp(TransformValue a, TransformValue b, double p) => new(
            Timeline.Lerp(a.TranslateX, b.TranslateX, p), Timeline.Lerp(a.TranslateY, b.TranslateY, p),
            Timeline.Lerp(a.ScaleX, b.ScaleX, p), Timeline.Lerp(a.ScaleY, b.ScaleY, p), Timeline.Lerp(a.RotateDeg, b.RotateDeg, p));
    }

    /// <summary>
    /// Tracks of keyframed property values (and raw callbacks) evaluated at an exact time: <see cref="Seek"/> puts every
    /// track at t seconds, so the same t always draws the same picture whatever came before (late frames just jump). Before a
    /// track's first key it holds its first value; after its last, its last. Doubles, colours, solid brushes and
    /// <see cref="TransformValue"/>s interpolate (colours per channel in straight alpha: to fade a colour out, key it to the
    /// same colour with α 0, not to <see cref="Colors.Transparent"/>, whose own RGB would tint the fade); anything else (bool, a gradient brush) steps at the next key. Give a property
    /// one track (merge its keys) — two tracks on the same property would both write it.
    /// </summary>
    public sealed class Timeline
    {
        private readonly List<Action<double>> _tracks = new();

        /// <summary>The last key's time, over all tracks.</summary>
        public double Duration { get; private set; }

        /// <summary>Puts every track at <paramref name="seconds"/>, in the order they were added.</summary>
        public void Seek(double seconds)
        {
            foreach (var track in _tracks) track(seconds);
        }

        /// <summary>A property driven by keys. A styled property, so each frame's value is set typed (not boxed).</summary>
        public void Add<T>(AvaloniaObject target, StyledProperty<T> property, params Key<T>[] keys)
        {
            var sorted = Sorted(keys);
            if (typeof(IBrush).IsAssignableFrom(typeof(T)))
            {
                var brushes = sorted.Select(k => new Key<IBrush?>(k.At, (IBrush?)(object?)k.Value, k.Ease)).ToArray();
                var own = new SolidColorBrush();
                _tracks.Add(t =>
                {
                    var (a, b, p) = At(brushes, t);
                    if (a is ISolidColorBrush ca && b is ISolidColorBrush cb && p > 0 && p < 1)
                    {
                        own.Color = Lerp(ca.Color, cb.Color, p);
                        own.Opacity = Lerp(ca.Opacity, cb.Opacity, p);
                        if (!ReferenceEquals(target.GetValue(property), own)) target.SetValue(property, (T)(object)own);
                    }
                    else target.SetValue(property, (T)(object?)(p >= 1 ? b : a)!);
                });
            }
            else
            {
                var lerp = LerpOf<T>();
                _tracks.Add(t =>
                {
                    var (a, b, p) = At(sorted, t);
                    target.SetValue(property, lerp(a, b, p));
                });
            }
        }

        /// <summary>A visual's <see cref="Visual.RenderTransform"/> driven by keys.</summary>
        public void Add(Visual target, params Key<TransformValue>[] keys)
        {
            var sorted = Sorted(keys);
            var own = new MatrixTransform();
            _tracks.Add(t =>
            {
                var (a, b, p) = At(sorted, t);
                own.Matrix = TransformValue.Lerp(a, b, p).ToMatrix();
                if (!ReferenceEquals(target.RenderTransform, own)) target.RenderTransform = own;
            });
        }

        /// <summary>Anything else (a clip's or a dash's progress): called with t at every seek. See <see cref="Progress"/>.</summary>
        public void Add(Action<double> onTime) => _tracks.Add(onTime);

        /// <summary>How far t is through [from, to], 0..1 (clamped), shaped by <paramref name="ease"/>.</summary>
        public static double Progress(double t, double from, double to, Easing? ease = null)
        {
            var p = to <= from ? (t >= to ? 1 : 0) : Math.Clamp((t - from) / (to - from), 0, 1);
            return ease?.Ease(p) ?? p;
        }

        public static double Lerp(double a, double b, double p) => a + (b - a) * p;

        public static Color Lerp(Color a, Color b, double p) => Color.FromArgb(
            Channel(a.A, b.A, p), Channel(a.R, b.R, p), Channel(a.G, b.G, p), Channel(a.B, b.B, p));

        private static byte Channel(byte a, byte b, double p) => (byte)Math.Clamp(Math.Round(Lerp(a, b, p)), 0, 255);

        private Key<T>[] Sorted<T>(Key<T>[] keys)
        {
            if (keys.Length == 0) throw new ArgumentException("A track needs at least one key.", nameof(keys));
            var sorted = keys.OrderBy(k => k.At).ToArray(); // stable: keys at the same time keep their order
            Duration = Math.Max(Duration, sorted[^1].At);
            return sorted;
        }

        /// <summary>The keys either side of t and the (eased) way between them; p is 0 or 1 outside the keys.</summary>
        private static (T A, T B, double P) At<T>(Key<T>[] keys, double t)
        {
            if (t <= keys[0].At) return (keys[0].Value, keys[0].Value, 0);
            if (t >= keys[^1].At) return (keys[^1].Value, keys[^1].Value, 1);
            var i = 0;
            while (keys[i + 1].At <= t) i++;
            var (a, b) = (keys[i], keys[i + 1]);
            var p = (t - a.At) / (b.At - a.At);
            return (a.Value, b.Value, b.Ease?.Ease(p) ?? p);
        }

        private static Func<T, T, double, T> LerpOf<T>()
        {
            if (typeof(T) == typeof(double)) return (Func<T, T, double, T>)(object)(Func<double, double, double, double>)Lerp;
            if (typeof(T) == typeof(Color)) return (Func<T, T, double, T>)(object)(Func<Color, Color, double, Color>)Lerp;
            if (typeof(T) == typeof(TransformValue)) return (Func<T, T, double, T>)(object)(Func<TransformValue, TransformValue, double, TransformValue>)TransformValue.Lerp;
            return (a, b, p) => p >= 1 ? b : a;
        }
    }
}
