using System.Collections.Generic;
using Avalonia;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Baird.NewUi.Shell;
using Xunit;

namespace Baird.Tests.NewUi
{
    public class TimelineTests
    {
        [AvaloniaFact]
        public void Timeline_interpolates_between_keys_with_easing()
        {
            var b = new Border();
            var tl = new Timeline();
            // linear 0 -> 1 over 1..2, then eased (quadratic in) 1 -> 0 over 2..4
            tl.Add(b, Visual.OpacityProperty, new Key<double>(1, 0), new Key<double>(2, 1), new Key<double>(4, 0, new QuadraticEaseIn()));
            tl.Add(b, Border.BackgroundProperty, new Key<IBrush?>(0, new SolidColorBrush(Colors.Black)), new Key<IBrush?>(1, new SolidColorBrush(Colors.White)));
            tl.Add(b, new Key<TransformValue>(0, new TransformValue()), new Key<TransformValue>(1, new TransformValue(TranslateX: 100, ScaleX: 3, ScaleY: 2)));
            var seen = new List<double>();
            tl.Add(seen.Add);
            Assert.Equal(4, tl.Duration);

            tl.Seek(1.5);
            Assert.Equal(0.5, b.Opacity, 6);
            tl.Seek(3); // halfway through the eased segment: 1 - 0.5² = 0.75
            Assert.Equal(0.75, b.Opacity, 6);

            tl.Seek(0.5);
            var c = Assert.IsAssignableFrom<ISolidColorBrush>(b.Background).Color;
            Assert.InRange(c.R, 127, 128);
            Assert.Equal(c.R, c.G);
            var m = b.RenderTransform!.Value;
            Assert.Equal(2, m.M11, 6); // scale x 1 -> 3, halfway
            Assert.Equal(1.5, m.M22, 6); // scale y 1 -> 2, halfway
            Assert.Equal(50, m.M31, 6); // translate x 0 -> 100, halfway
            Assert.Equal(new[] { 1.5, 3, 0.5 }, seen);
        }

        /// <summary>
        /// A frame of a value track costs what setting the value directly costs: no boxing of each double per frame (the
        /// typed StyledProperty path, not the object one).
        /// </summary>
        [AvaloniaFact]
        public void Seeking_a_value_track_does_not_box_its_values()
        {
            const int n = 2000;
            var direct = new Border();
            var tracked = new Border();
            var tl = new Timeline();
            tl.Add(tracked, Visual.OpacityProperty, new Key<double>(0, 0), new Key<double>(n, 1));
            for (var i = 0; i < 50; i++) { direct.SetValue(Visual.OpacityProperty, i / 100.0); tl.Seek(i); } // warm up

            var before = System.GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < n; i++) direct.SetValue(Visual.OpacityProperty, (i + 0.5) / n);
            var baseline = System.GC.GetAllocatedBytesForCurrentThread() - before;

            before = System.GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < n; i++) tl.Seek(i + 0.5);
            var seeking = System.GC.GetAllocatedBytesForCurrentThread() - before;

            // a boxed double is 24 bytes a frame; allow a little slack, not that
            Assert.True(seeking <= baseline + n * 8, $"seeking {seeking} B vs setting directly {baseline} B over {n} frames");
        }

        [AvaloniaFact]
        public void Timeline_holds_first_and_last_values()
        {
            var b = new Border { Opacity = 0.3 };
            var tl = new Timeline();
            tl.Add(b, Visual.OpacityProperty, new Key<double>(1, 0.2), new Key<double>(2, 0.9));
            tl.Add(b, Visual.IsVisibleProperty, new Key<bool>(1, false), new Key<bool>(1.5, true));
            tl.Seek(0);
            Assert.Equal(0.2, b.Opacity, 6);
            Assert.False(b.IsVisible);
            tl.Seek(1.4);
            Assert.False(b.IsVisible); // a non-numeric value steps at its key
            tl.Seek(1.5);
            Assert.True(b.IsVisible);
            tl.Seek(9);
            Assert.Equal(0.9, b.Opacity, 6);
            Assert.True(b.IsVisible);
            Assert.Equal(0.5, Timeline.Progress(1.5, 1, 2));
            Assert.Equal(0, Timeline.Progress(0.5, 1, 2));
            Assert.Equal(1, Timeline.Progress(3, 1, 2));
        }
    }
}
