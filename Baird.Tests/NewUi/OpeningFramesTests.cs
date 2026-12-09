using System;
using System.Globalization;
using System.IO;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Threading;
using Baird.NewUi;
using Baird.NewUi.Model;
using Baird.NewUi.Screens;
using Baird.NewUi.Theme;
using Xunit;

namespace Baird.Tests.NewUi
{
    public class OpeningFramesTests
    {
        /// <summary>The check times on the tightened timings, each drawn at its place on the longer one (see <see cref="ProviderOpening.WarpOf"/>).</summary>
        private static readonly (string Key, double[] Times)[] Checks =
        {
            ("netflix", new[] { 0.1, 0.25, 0.6, 1.8, 1.95, 2.35 }),
            ("disney", new[] { 0.5, 1.2, 1.7, 2.4, 3.0 }),
            ("iplayer", new[] { 0.3, 1.0, 1.6, 2.2 }),
            ("itvx", new[] { 0.2, 0.6, 1.2, 2.0, 2.5 }),
            ("channel4", new[] { 0.3, 1.0, 2.0, 2.5 }),
            ("prime", new[] { 0.5, 1.15, 1.6, 2.5 }),
        };

        /// <summary>BAIRD_OPENING_FRAMES=/dir renders each opening at its check times to /dir/&lt;key&gt;-&lt;t&gt;.png (1920x1080), to compare with the mockup. Without it this does nothing.</summary>
        [AvaloniaFact]
        public void Renders_the_frames_when_asked()
        {
            if (Environment.GetEnvironmentVariable("BAIRD_OPENING_FRAMES") is not { Length: > 0 } dir) return;
            Directory.CreateDirectory(dir);
            foreach (var (key, times) in Checks)
            {
                var opening = new ProviderOpening(ProviderSkins.For(Providers.ByKey(key)!), null);
                var w = new Window { Width = 1920, Height = 1080, Content = opening, Background = Brushes.Black };
                w.Show();
                var warp = ProviderOpening.WarpOf(key);
                var at = new System.Collections.Generic.List<double>();
                foreach (var tight in times) at.Add(Math.Round(warp(tight), 2));
                if (key == "netflix") at.Add(3.7); // its closing ribbon (unwarped)
                foreach (var t in at)
                {
                    opening.Seek(t);
                    Dispatcher.UIThread.RunJobs();
                    using var frame = HeadlessWindowExtensions.CaptureRenderedFrame(w);
                    frame!.Save(Path.Combine(dir, $"{key}-{t.ToString("0.##", CultureInfo.InvariantCulture)}.png"));
                }
                w.Close();
            }
        }
    }
}
