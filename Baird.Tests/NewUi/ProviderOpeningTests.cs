using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Baird.NewUi;
using Baird.NewUi.Adapters;
using Baird.NewUi.Core;
using Baird.NewUi.Model;
using Baird.NewUi.Playback;
using Baird.NewUi.Screens;
using Baird.NewUi.Theme;
using Xunit;

namespace Baird.Tests.NewUi
{
    public class ProviderOpeningTests
    {
        private sealed class FakeSounds : ISoundPlayer
        {
            public List<string> Played { get; } = new();
            /// <summary>How many of the sounds played were stopped (each counted once however often it's stopped).</summary>
            public int Stopped { get; private set; }
            public IDisposable Play(string path)
            {
                Played.Add(path);
                var stopped = false;
                return new Stop(() => { if (!stopped) { stopped = true; Stopped++; } });
            }
            private sealed class Stop(Action stop) : IDisposable { public void Dispose() => stop(); }
        }

        private sealed class FakeScreen : IScreen
        {
            public Control View { get; } = new Border();
            public bool OnAction(UiAction a, bool repeat) => false;
        }

        private sealed class FakeRows(params ProviderRow[] rows) : IProviderRowSource
        {
            public Task<IReadOnlyList<ProviderRow>> RowsAsync(Provider p, System.Threading.CancellationToken ct) => Task.FromResult<IReadOnlyList<ProviderRow>>(rows);
        }

        private static HomeCard Discovered(int id) => new(CardKind.Series, $"tmdb:tv:{id}", $"Show {id}", "2024", null, null, null, "Seerr", PlayVia.None);

        private static ProviderRow[] Rows() => new[]
        {
            new ProviderRow("Trending", Enumerable.Range(1, 4).Select(Discovered).ToList(), ProviderRowKind.Trending),
        };

        private static async Task Wait(int ms) { var until = DateTime.UtcNow.AddMilliseconds(ms); while (DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); await Task.Delay(15); } }

        private sealed record Rig(NewUiContext Ctx, FakeSounds Sounds, List<ProviderPage> Pages, Window Window);

        /// <summary>A shell whose pages are real provider pages (and fake show pages), in a window.</summary>
        private static Rig Shell(Action<ProviderPage>? made = null)
        {
            var ctx = HomeScreenTests.Context().Ctx;
            var sounds = new FakeSounds();
            ctx.Sounds = sounds;
            ctx.Providers = new ProviderData(new IProviderRowSource[] { new FakeRows(Rows()) });
            var pages = new List<ProviderPage>();
            var shell = new Baird.NewUi.Shell.Shell(new Baird.NewUi.Shell.ShellDeps(new Border(), ctx.Nav, _ => new FakeScreen(),
                pr => ProviderPage.For(ctx, pr) is { } made ? Add(made) : new FakeScreen(), _ => new FakeScreen(), (_, _) => true, () => "x"));
            ProviderPage Add(ProviderPage page) { made?.Invoke(page); pages.Add(page); return page; }
            var w = new Window { Width = 1920, Height = 1080, Content = shell };
            w.Show();
            return new Rig(ctx, sounds, pages, w);
        }

        /// <summary>
        /// The test over: its pages go (as the shell lets a page go), then the window. A page left alive could still build the rows
        /// it asked for after the test, as Avalonia tears the test down with its fonts already gone, and that teardown, cut short,
        /// would leave every later test with no system fonts.
        /// </summary>
        private static void Close(Rig rig)
        {
            foreach (var page in rig.Pages) page.Destroy();
            rig.Window.Close();
        }

        private static bool HasOpening(ProviderPage page) => page.View.GetLogicalDescendants().OfType<ProviderOpening>().Any();

        [AvaloniaFact]
        public async Task Opening_shows_on_first_entry_and_plays_netflix_sound()
        {
            var rig = Shell();
            rig.Ctx.OpenProvider("netflix", "Netflix");
            Dispatcher.UIThread.RunJobs();
            var page = rig.Pages.Single();
            await Wait(300); // its first frame and sound (the page loads only at the very end, after the closing ribbon)
            Assert.True(HasOpening(page));
            var opening = page.View.GetLogicalDescendants().OfType<ProviderOpening>().Single();
            Assert.Equal(OpeningStyle.NetflixN, opening.Style);
            Assert.Equal(new[] { ProviderAssets.OpeningSound("netflix")! }, rig.Sounds.Played);

            await Wait((int)ProviderOpening.DurationOf("netflix").TotalMilliseconds + 400);
            Assert.True(page.Loaded.IsCompleted);
            Assert.False(HasOpening(page)); // it removes itself at the end
            Close(rig);
        }

        [AvaloniaFact]
        public async Task Opening_does_not_show_again_on_back()
        {
            var rig = Shell();
            rig.Ctx.OpenProvider("netflix", "Netflix");
            Dispatcher.UIThread.RunJobs();
            var page = rig.Pages.Single();
            await page.Loaded;
            await Wait((int)ProviderOpening.DurationOf("netflix").TotalMilliseconds + 400);
            Assert.False(HasOpening(page));

            rig.Ctx.Nav.OpenPage(new PageRef("show", null, "Stranger Things"));
            await Wait(400);
            rig.Ctx.Nav.Back();
            await Wait(100);
            Assert.Same(page, rig.Pages.Single());
            Assert.False(HasOpening(page));
            Assert.Single(rig.Sounds.Played);
            Close(rig);
        }

        [AvaloniaFact]
        public async Task A_key_skips_the_opening_and_is_not_acted_on()
        {
            var rig = Shell();
            rig.Ctx.OpenProvider("netflix", "Netflix");
            Dispatcher.UIThread.RunJobs();
            var page = rig.Pages.Single();
            await Wait(300); // on screen (its page loads only at its very end, after the closing ribbon)
            Assert.True(HasOpening(page));

            Assert.Equal(0, rig.Sounds.Stopped);
            Assert.True(page.OnAction(UiAction.Ok, false));
            Assert.Equal(1, rig.Sounds.Stopped); // the ta-dum stops with it
            Assert.Single(rig.Ctx.Nav.State.Pages); // OK opened nothing
            await Wait(400);
            Assert.False(HasOpening(page));
            await page.Loaded; // skipped: it loads once its 0.15 s fade is over

            Assert.True(page.OnAction(UiAction.Ok, false)); // now it's the page's: the lit card opens
            Assert.Equal("show", rig.Ctx.Nav.State.Pages[^1].Name);
            Close(rig);
        }

        [AvaloniaFact]
        public async Task The_sound_stops_when_the_picture_ends()
        {
            var rig = Shell();
            rig.Ctx.OpenProvider("netflix", "Netflix");
            Dispatcher.UIThread.RunJobs();
            var page = rig.Pages.Single();
            await Wait(300); // on screen (its page loads only at its very end, after the closing ribbon)
            Assert.True(HasOpening(page));
            Assert.Equal(0, rig.Sounds.Stopped);

            await Wait((int)ProviderOpening.DurationOf("netflix").TotalMilliseconds + 400);
            Assert.False(HasOpening(page));
            Assert.Equal(1, rig.Sounds.Stopped); // picture and sound end together

            rig.Ctx.Nav.Back(); // the page going later stops nothing more
            await Wait(100);
            Assert.Equal(1, rig.Sounds.Stopped);
            Close(rig);
        }

        [Theory]
        [InlineData("netflix")]
        [InlineData("disney")]
        [InlineData("itvx")]
        [InlineData("channel4")]
        [InlineData("prime")]
        public void Each_sound_is_cut_to_its_openings_length(string key)
        {
            var (audible, length) = Loudness(ProviderAssets.OpeningSound(key)!);
            var opening = ProviderOpening.DurationOf(key);
            Assert.InRange(Math.Abs((opening - length).TotalMilliseconds), 0, 25); // the same length
            // audible into the opening's last moments (the real idents' own tails, then a short fade), never past its end
            Assert.InRange(audible.TotalSeconds, opening.TotalSeconds - 0.7, opening.TotalSeconds);
        }

        [AvaloniaTheory] // builds an opening (Avalonia controls): on Avalonia's thread, not whichever one xUnit picks
        [InlineData("netflix", 4.0)]
        [InlineData("disney", 4.9)]
        [InlineData("iplayer", 3.2)]
        [InlineData("itvx", 4.1)]
        [InlineData("channel4", 4.8)]
        [InlineData("prime", 5.2)]
        public void Durations_match_the_spec(string key, double seconds)
        {
            Assert.Equal(TimeSpan.FromSeconds(seconds), ProviderOpening.DurationOf(key));
            Assert.Equal(TimeSpan.FromSeconds(seconds), new ProviderOpening(ProviderSkins.For(Providers.ByKey(key)!), null).Duration);
        }

        /// <summary>An opening on its own in a window, its clock in the test's hands.</summary>
        private sealed class Solo
        {
            public ProviderOpening Opening { get; }
            public Panel Host { get; } = new();
            public Window Window { get; }
            public FakeSounds Sounds { get; } = new();
            public double Now { get; set; }
            public int Ended { get; private set; }
            public Solo(string key, ISoundPlayer? sounds = null, IEnumerable<string>? soundDirectories = null)
            {
                Opening = new ProviderOpening(ProviderSkins.For(Providers.ByKey(key)!), sounds ?? Sounds) { Clock = () => Now };
                if (soundDirectories != null) Opening.SoundDirectories = soundDirectories;
                Host.Children.Add(Opening);
                Window = new Window { Width = 1920, Height = 1080, Content = Host };
                Window.Show();
            }
            public void Play() => Opening.Play(() => Ended++);
            /// <summary>Played, and its first frame on screen at <see cref="Now"/>: its clock starts there.</summary>
            public void Start() { Play(); Opening.Frame(); Opening.Frame(); }
        }

        [AvaloniaFact]
        public void The_clock_starts_on_the_first_presented_frame()
        {
            var solo = new Solo("disney");
            solo.Play(); // OK at 0
            solo.Now = 0.3; // the page took 300 ms to build: the first frame callback comes late
            solo.Opening.Frame(); // that frame draws t=0 (its own layout is still to come)
            Assert.Equal(0, solo.Opening.Time);
            solo.Now = 0.33;
            solo.Opening.Frame(); // the first frame is on screen: the clock starts here
            Assert.Equal(0, solo.Opening.Time);
            solo.Now = 0.346;
            solo.Opening.Frame();
            Assert.Equal(0.016, solo.Opening.Time, 6); // no stall time skipped
            solo.Now = 0.33 + solo.Opening.Duration.TotalSeconds - 0.01;
            solo.Opening.Frame();
            Assert.Equal(0, solo.Ended); // it runs its whole length from the first frame
            solo.Now = 0.33 + solo.Opening.Duration.TotalSeconds;
            solo.Opening.Frame();
            Assert.Equal(1, solo.Ended);
            solo.Window.Close();
        }

        [AvaloniaFact]
        public void The_sound_starts_with_the_first_frame()
        {
            var solo = new Solo("disney");
            solo.Play();
            Assert.Empty(solo.Sounds.Played); // not while the page is still being built
            solo.Now = 0.3;
            solo.Opening.Frame();
            Assert.Empty(solo.Sounds.Played);
            solo.Now = 0.33;
            solo.Opening.Frame(); // the first frame presented: picture and sound start together
            Assert.Equal(new[] { ProviderAssets.OpeningSound("disney")! }, solo.Sounds.Played);
            solo.Opening.Stop();
            Assert.Equal(1, solo.Sounds.Stopped);
            solo.Window.Close();
        }

        [AvaloniaFact]
        public void Each_run_logs_its_smoothness()
        {
            var solo = new Solo("netflix");
            var lines = new List<string>();
            solo.Opening.Log = lines.Add;
            solo.Play(); // OK at 0
            solo.Now = 0.03;
            solo.Opening.Frame();
            solo.Now = 0.05;
            solo.Opening.Frame(); // started 50 ms after OK
            var duration = solo.Opening.Duration.TotalSeconds;
            var frames = 1;
            double t = 0;
            var gaps = new List<double>();
            void Step(double gap) { t += gap; gaps.Add(gap); solo.Now = 0.05 + t; solo.Opening.Frame(); frames++; }
            Step(0.016);
            Step(0.040); // over 25 ms
            Step(0.016);
            Step(0.120); // the slowest, and over 25 ms
            while (t + 0.016 < duration) Step(0.016);
            Assert.Empty(lines); // nothing until it's over
            Step(duration - t + 0.004); // the last frame, past the end
            Assert.Equal(1, solo.Ended);
            Assert.Equal(2, lines.Count);
            Assert.Equal($"[Opening] netflix: {frames} frames in {t.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)} s, slowest 120 ms, 2 over 25 ms, started 50 ms after OK", lines[0]);
            Assert.Equal("[Opening] netflix slow: 0.06s/40ms, 0.19s/120ms", lines[1]); // where: the opening's time at each slow frame, and its gap
            solo.Opening.Stop();
            Assert.Equal(2, lines.Count); // once per run
            solo.Window.Close();
        }

        [AvaloniaFact]
        public void The_slow_frames_listed_are_only_those_over_25_ms_and_at_most_30()
        {
            var solo = new Solo("prime");
            var lines = new List<string>();
            solo.Opening.Log = lines.Add;
            solo.Start(); // its clock starts at 0
            double t = 0;
            void Step(double gap) { t += gap; solo.Now = t; solo.Opening.Frame(); }
            Step(0.020); // under 25 ms: not listed
            for (var i = 0; i < 40; i++) { Step(0.030); Step(0.016); } // 40 slow frames
            while (t < solo.Opening.Duration.TotalSeconds) Step(0.016);
            Assert.Equal(1, solo.Ended);
            Assert.Contains("40 over 25 ms", lines[0]); // all counted
            var listed = lines[1]["[Opening] prime slow: ".Length..].Split(", ");
            Assert.StartsWith("[Opening] prime slow: ", lines[1]);
            Assert.Equal(ProviderOpening.SlowListed, listed.Length); // the first 30 listed
            Assert.Equal("0.05s/30ms", listed[0]); // 0.020 + 0.030
            Assert.All(listed, entry => Assert.EndsWith("s/30ms", entry));
            solo.Window.Close();
        }

        [AvaloniaFact]
        public void A_smooth_run_logs_no_slow_frames()
        {
            var solo = new Solo("iplayer");
            var lines = new List<string>();
            solo.Opening.Log = lines.Add;
            solo.Start();
            double t = 0;
            while (t < solo.Opening.Duration.TotalSeconds) { t += 0.016; solo.Now = t; solo.Opening.Frame(); }
            Assert.Equal("[Opening] iplayer slow: none", lines[1]);
            solo.Window.Close();
        }

        [AvaloniaFact]
        public async Task The_page_asks_for_its_rows_when_the_opening_is_nearly_over_and_builds_them_once_it_is_gone()
        {
            double now = 0;
            var (rig, source) = Counted(page => page.OpeningClock = () => now);
            rig.Ctx.OpenProvider("netflix", "Netflix");
            Dispatcher.UIThread.RunJobs();
            var page = rig.Pages.Single();
            var opening = page.View.GetLogicalDescendants().OfType<ProviderOpening>().Single();
            opening.Frame();
            opening.Frame(); // its first frame on screen: its clock starts at 0
            var cue = (ProviderOpening.DurationOf("netflix") - ProviderOpening.NearlyOverLeadOf("netflix")).TotalSeconds;
            Assert.True(cue >= 3.95, $"cue at {cue}"); // after its closing ribbon (3.45–3.95), within its fade-out
            for (now = 0; now < cue - 0.01; now += 0.1) { opening.Frame(); await Wait(20); }
            now = cue - 0.001; // right up to the cue
            opening.Frame();
            await Wait(100);
            Assert.Equal(0, source.Asked); // no row, Seerr or picture work while it plays
            Assert.Empty(page.RowTitles);
            Assert.False(page.Loaded.IsCompleted);
            now = cue;
            opening.Frame(); // at the cue it asks for its rows, under the opening's fade-out
            await Wait(200);
            Assert.Equal(1, source.Asked);
            Assert.True(HasOpening(page));
            Assert.Empty(page.RowTitles); // but builds none while the opening still moves
            Assert.False(page.Loaded.IsCompleted);
            now = ProviderOpening.DurationOf("netflix").TotalSeconds;
            opening.Frame(); // gone: now they're built
            await page.Loaded;
            Dispatcher.UIThread.RunJobs();
            Assert.NotEmpty(page.RowTitles);
            Assert.Equal(1, source.Asked);
            Close(rig);
        }

        [AvaloniaFact]
        public async Task A_skipped_opening_lets_the_page_load_at_once()
        {
            var (rig, source) = Counted();
            rig.Ctx.OpenProvider("prime", "Prime Video");
            Dispatcher.UIThread.RunJobs();
            var page = rig.Pages.Single();
            await Wait(200);
            Assert.Equal(0, source.Asked);
            Assert.True(page.OnAction(UiAction.Ok, false)); // skipped
            await Wait(100);
            Assert.Equal(1, source.Asked); // asked for at once, built once its 0.15 s fade is over
            await Loads(page);
            Close(rig);
        }

        [AvaloniaFact]
        public async Task A_page_covered_mid_opening_still_loads()
        {
            var (rig, source) = Counted();
            rig.Ctx.OpenProvider("disney", "Disney+");
            Dispatcher.UIThread.RunJobs();
            var page = rig.Pages.Single();
            await Wait(200);
            rig.Ctx.Nav.OpenPage(new PageRef("show", null, "Andor")); // OnHide ends the opening
            await Loads(page);
            Assert.Equal(1, source.Asked);
            Dispatcher.UIThread.RunJobs();
            Assert.NotEmpty(page.RowTitles);
            Close(rig);
        }

        [AvaloniaFact]
        public async Task The_page_loads_at_once_when_there_is_no_opening()
        {
            // a brand page (scoped): no opening, so nothing waits
            var (rig, source) = Counted();
            var pixar = BrandTilesSource.Brands.Single(b => b.Name == "Pixar").Scope;
            rig.Ctx.Nav.OpenPage(new PageRef(Navigator.ProviderPage, new ProviderPageParams("disney", pixar), "Pixar"));
            Dispatcher.UIThread.RunJobs();
            await Wait(100);
            Assert.Equal(1, source.Asked);
            Assert.True(rig.Pages.Single().Loaded.IsCompleted);
            Close(rig);

            // Back to a space whose opening has played: its refresh is at once
            var (rig2, source2) = Counted();
            rig2.Ctx.OpenProvider("netflix", "Netflix");
            Dispatcher.UIThread.RunJobs();
            var page = rig2.Pages.Single();
            Assert.True(page.OnAction(UiAction.Ok, false)); // skip
            await page.Loaded;
            await Wait(300);
            rig2.Ctx.Nav.OpenPage(new PageRef("show", null, "Stranger Things"));
            await Wait(400);
            var before = source2.Asked;
            rig2.Ctx.Nav.Back();
            await Wait(100);
            Assert.False(HasOpening(page));
            Assert.Equal(before + 1, source2.Asked);
            rig2.Window.Close();
        }

        [AvaloniaFact]
        public async Task Warming_already_queued_waits_until_the_opening_ends()
        {
            double now = 0;
            var (rig, _) = Counted(page => page.OpeningClock = () => now);
            var gate = new WarmGate(() => false, () => 0, () => false, () => DateTimeOffset.Now, () => rig.Ctx.OpeningPlaying);
            using var work = new WorkQueue(rig.Ctx.Timers, gate);
            rig.Ctx.Work = work;
            Assert.Equal(WarmMode.Run, gate.Mode);
            rig.Ctx.OpenProvider("netflix", "Netflix");
            Dispatcher.UIThread.RunJobs();
            var page = rig.Pages.Single();
            var opening = page.View.GetLogicalDescendants().OfType<ProviderOpening>().Single();
            Assert.Equal(WarmMode.Paused, gate.Mode); // from the moment it's on
            var ran = 0;
            work.Submit(new[] { new WorkItem("home-warm", Rank.Page, _ => { Interlocked.Increment(ref ran); return Task.CompletedTask; }) }); // Home's warming, still queued
            opening.Frame();
            opening.Frame();
            var cue = (ProviderOpening.DurationOf("netflix") - ProviderOpening.NearlyOverLeadOf("netflix")).TotalSeconds;
            var end = ProviderOpening.DurationOf("netflix").TotalSeconds;
            now = cue;
            opening.Frame(); // nearly over: the page's own rows may build, but warming still waits
            await Wait(300);
            Assert.True(opening.NearlyOver.IsCompleted);
            Assert.Equal(0, ran);
            Assert.Equal(WarmMode.Paused, gate.Mode);
            now = end - 0.001;
            opening.Frame();
            await Wait(100);
            Assert.Equal(0, ran);
            now = end;
            opening.Frame(); // gone: the queue goes on at once
            await Wait(300);
            Assert.Equal(WarmMode.Run, gate.Mode);
            Assert.Equal(1, ran);
            Close(rig);
        }

        [AvaloniaFact]
        public async Task A_skipped_opening_lets_warming_go_on()
        {
            var (rig, _) = Counted();
            rig.Ctx.OpenProvider("prime", "Prime Video");
            Dispatcher.UIThread.RunJobs();
            var page = rig.Pages.Single();
            Assert.True(rig.Ctx.OpeningPlaying);
            Assert.True(page.OnAction(UiAction.Ok, false));
            await Wait(300); // gone once its 0.15 s fade is over
            Assert.False(rig.Ctx.OpeningPlaying);
            Close(rig);
        }

        [AvaloniaFact]
        public async Task A_page_covered_mid_opening_lets_warming_go_on()
        {
            var (rig, _) = Counted();
            rig.Ctx.OpenProvider("disney", "Disney+");
            Dispatcher.UIThread.RunJobs();
            Assert.True(rig.Ctx.OpeningPlaying);
            rig.Ctx.Nav.OpenPage(new PageRef("show", null, "Andor"));
            await Wait(50);
            Assert.False(rig.Ctx.OpeningPlaying);
            Close(rig);
        }

        /// <summary>The page's own content (header, hero, rows), under its opening.</summary>
        private static Control Content(ProviderPage page) => page.View.GetLogicalDescendants().OfType<Control>().Single(c => c.Name == "pageContent");

        private static ProviderOpening OpeningOf(ProviderPage page) => page.View.GetLogicalDescendants().OfType<ProviderOpening>().Single();

        /// <summary>Every colour a ground brush paints with is fully opaque (and so is the brush).</summary>
        private static bool Opaque(Avalonia.Media.IBrush? brush) => brush switch
        {
            Avalonia.Media.ISolidColorBrush solid => solid.Opacity == 1 && solid.Color.A == 255,
            Avalonia.Media.IGradientBrush gradient => gradient.Opacity == 1 && gradient.GradientStops.All(s => s.Color.A == 255),
            _ => false,
        };

        [AvaloniaTheory]
        [InlineData("netflix")]
        [InlineData("disney")]
        [InlineData("iplayer")]
        [InlineData("itvx")]
        [InlineData("channel4")]
        [InlineData("prime")]
        public void Each_openings_ground_is_opaque_until_its_fade_out(string key)
        {
            var solo = new Solo(key);
            var fade = solo.Opening.FadeFrom;
            Assert.InRange(fade, 0.3, solo.Opening.Duration.TotalSeconds - 0.1); // it fades out, near its end
            for (var t = 0.0; t < fade; t += 0.05)
            {
                solo.Opening.Seek(t);
                Assert.Equal(1, solo.Opening.Opacity);
                Assert.True(Opaque(solo.Opening.Background), $"{key} at {t}: its ground isn't opaque");
            }
            solo.Opening.Seek(fade + 0.05);
            Assert.True(solo.Opening.Opacity < 1); // fading
            solo.Window.Close();
        }

        [AvaloniaTheory]
        [InlineData("netflix")]
        [InlineData("disney")]
        [InlineData("iplayer")]
        [InlineData("itvx")]
        [InlineData("channel4")]
        [InlineData("prime")]
        public async Task The_page_beneath_is_not_drawn_while_the_opening_covers_it(string key)
        {
            double now = 0;
            var (rig, _) = Counted(page => page.OpeningClock = () => now);
            rig.Ctx.OpenProvider(key, key);
            Dispatcher.UIThread.RunJobs();
            var page = rig.Pages.Single();
            var opening = OpeningOf(page);
            Assert.False(Content(page).IsVisible); // from the moment it's on
            Assert.Null(((Panel)page.View).Background); // nor the page's own ground
            opening.Frame();
            opening.Frame(); // its clock starts at 0
            var fade = opening.FadeFrom;
            for (now = 0; now < fade - 0.01; now += 0.1) { opening.Frame(); await Wait(5); }
            now = fade - 0.001;
            opening.Frame();
            Assert.False(Content(page).IsVisible);
            Assert.True(opening.Covers);
            now = fade;
            opening.Frame(); // its fade-out starts: the page shows through it
            Assert.True(Content(page).IsVisible);
            Assert.NotNull(((Panel)page.View).Background);
            Assert.False(opening.Covers);
            now = opening.Duration.TotalSeconds;
            opening.Frame(); // gone
            Assert.False(HasOpening(page));
            Assert.True(Content(page).IsVisible);
            Close(rig);
        }

        [AvaloniaFact]
        public void The_page_shows_through_a_skip_at_once()
        {
            var (rig, _) = Counted(page => page.OpeningClock = () => 0);
            rig.Ctx.OpenProvider("disney", "Disney+");
            Dispatcher.UIThread.RunJobs();
            var page = rig.Pages.Single();
            Assert.False(Content(page).IsVisible);
            Assert.True(page.OnAction(UiAction.Ok, false)); // skipped: it fades, the page beneath it
            Assert.True(Content(page).IsVisible);
            Assert.NotNull(((Panel)page.View).Background);
            Close(rig);
        }

        [AvaloniaFact]
        public void The_page_is_drawn_again_when_covered_or_gone_mid_opening()
        {
            var (rig, _) = Counted(page => page.OpeningClock = () => 0);
            rig.Ctx.OpenProvider("prime", "Prime Video");
            Dispatcher.UIThread.RunJobs();
            var page = rig.Pages.Single();
            Assert.False(Content(page).IsVisible);
            rig.Ctx.Nav.OpenPage(new PageRef("show", null, "Reacher")); // OnHide ends it
            Dispatcher.UIThread.RunJobs();
            Assert.True(Content(page).IsVisible); // there when it's back
            Close(rig);

            var (rig2, _) = Counted(page => page.OpeningClock = () => 0);
            rig2.Ctx.OpenProvider("itvx", "ITVX");
            Dispatcher.UIThread.RunJobs();
            var page2 = rig2.Pages.Single();
            Assert.False(Content(page2).IsVisible);
            page2.Destroy();
            Assert.True(Content(page2).IsVisible);
            rig2.Window.Close();
        }

        [AvaloniaFact]
        public async Task An_opening_that_fails_to_build_leaves_the_page_drawn_and_loaded()
        {
            var (rig, source) = Counted(page =>
            {
                page.OpeningClock = () => 0;
                page.OpeningMade = o => o.Building = () => throw new InvalidOperationException("broken opening");
            });
            rig.Ctx.OpenProvider("disney", "Disney+");
            Dispatcher.UIThread.RunJobs();
            var page = rig.Pages.Single();
            Assert.False(HasOpening(page));
            Assert.True(Content(page).IsVisible);
            Assert.NotNull(((Panel)page.View).Background);
            await Loads(page);
            Assert.False(rig.Ctx.OpeningPlaying); // its hold on warming is let go
            Dispatcher.UIThread.RunJobs();
            Assert.NotEmpty(page.RowTitles);
            Assert.Equal(1, source.Asked);
            Assert.False(page.OnAction(UiAction.Back, false)); // keys are the page's: no opening left to skip
            Close(rig);
        }

        [AvaloniaFact]
        public async Task A_page_with_no_opening_is_drawn_from_the_start()
        {
            var (rig, _) = Counted();
            var pixar = BrandTilesSource.Brands.Single(b => b.Name == "Pixar").Scope;
            rig.Ctx.Nav.OpenPage(new PageRef(Navigator.ProviderPage, new ProviderPageParams("disney", pixar), "Pixar"));
            Dispatcher.UIThread.RunJobs();
            var page = rig.Pages.Single();
            Assert.True(Content(page).IsVisible);
            await page.Loaded;
            Assert.True(Content(page).IsVisible);
            Close(rig);
        }

        /// <summary>The page's rows are built within a few seconds (it never stays unloaded).</summary>
        private static async Task Loads(ProviderPage page)
        {
            var until = DateTime.UtcNow.AddSeconds(3);
            while (!page.Loaded.IsCompleted && DateTime.UtcNow < until) await Wait(20);
            Assert.True(page.Loaded.IsCompleted, "the page never loaded");
        }

        [AvaloniaTheory]
        [InlineData("netflix")]
        [InlineData("disney")]
        [InlineData("iplayer")]
        [InlineData("itvx")]
        [InlineData("channel4")]
        [InlineData("prime")]
        public async Task No_space_builds_its_rows_until_its_opening_is_gone(string key)
        {
            double now = 0;
            var (rig, source) = Counted(page => page.OpeningClock = () => now);
            rig.Ctx.OpenProvider(key, key);
            Dispatcher.UIThread.RunJobs();
            var page = rig.Pages.Single();
            var opening = OpeningOf(page);
            opening.Frame();
            opening.Frame();
            var end = opening.Duration.TotalSeconds;
            for (now = 0; now < end - 0.02; now += 0.1) { opening.Frame(); await Wait(5); }
            now = end - 0.01; // its last moment, the rows long asked for
            opening.Frame();
            await Wait(150);
            Assert.Equal(1, source.Asked);
            Assert.Empty(page.RowTitles);
            Assert.False(page.Loaded.IsCompleted);
            now = end;
            opening.Frame(); // gone
            await Loads(page);
            Dispatcher.UIThread.RunJobs();
            Assert.Single(page.RowTitles);
            Close(rig);
        }

        [AvaloniaFact]
        public async Task A_skipped_opening_builds_the_rows_once_its_fade_is_over()
        {
            var (rig, source) = Counted(page => page.OpeningClock = () => 0);
            rig.Ctx.OpenProvider("itvx", "ITVX");
            Dispatcher.UIThread.RunJobs();
            var page = rig.Pages.Single();
            Assert.True(page.OnAction(UiAction.Ok, false)); // skipped: it fades for 0.15 s
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(page.RowTitles); // not under its fade
            await Loads(page);
            Dispatcher.UIThread.RunJobs();
            Assert.NotEmpty(page.RowTitles);
            Assert.Equal(1, source.Asked);
            Close(rig);
        }

        [AvaloniaFact]
        public async Task A_page_gone_mid_opening_still_settles()
        {
            var (rig, _) = Counted(page => page.OpeningClock = () => 0);
            rig.Ctx.OpenProvider("channel4", "Channel 4");
            Dispatcher.UIThread.RunJobs();
            var page = rig.Pages.Single();
            rig.Ctx.Nav.Back(); // back to Home mid-opening: the page is destroyed
            Dispatcher.UIThread.RunJobs();
            await Loads(page); // nothing left waiting on an opening that's gone
            Close(rig);
        }

        /// <summary>Counts the times the page asks for its rows (any scope).</summary>
        private sealed class CountingRows : IProviderRowSource
        {
            public int Asked { get; private set; }
            public Task<IReadOnlyList<ProviderRow>> RowsAsync(Provider p, System.Threading.CancellationToken ct) { Asked++; return Task.FromResult<IReadOnlyList<ProviderRow>>(Rows()); }
            public Task<IReadOnlyList<ProviderRow>> RowsAsync(Provider p, ProviderScope? scope, System.Threading.CancellationToken ct) => RowsAsync(p, ct);
        }

        /// <summary>Rows that come only when let go.</summary>
        private sealed class HeldRows : IProviderRowSource
        {
            public readonly TaskCompletionSource<IReadOnlyList<ProviderRow>> Answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public Task<IReadOnlyList<ProviderRow>> RowsAsync(Provider p, System.Threading.CancellationToken ct) => Answer.Task;
            public Task<IReadOnlyList<ProviderRow>> RowsAsync(Provider p, ProviderScope? scope, System.Threading.CancellationToken ct) => Answer.Task;
        }

        [AvaloniaFact]
        public async Task Rows_that_come_after_the_page_has_gone_are_never_built()
        {
            var rig = Shell();
            var source = new HeldRows();
            rig.Ctx.Providers = new ProviderData(new IProviderRowSource[] { source });
            var pixar = BrandTilesSource.Brands.Single(b => b.Name == "Pixar").Scope; // a brand page: no opening, it asks at once
            rig.Ctx.Nav.OpenPage(new PageRef(Navigator.ProviderPage, new ProviderPageParams("disney", pixar), "Pixar"));
            Dispatcher.UIThread.RunJobs();
            var page = rig.Pages.Single();
            await Wait(50);
            page.Destroy();
            source.Answer.SetResult(Rows());
            await Loads(page); // it still settles
            Assert.Empty(page.RowTitles); // but builds nothing (nor, in a test, after the test is over)
            Close(rig);
        }

        private static (Rig, CountingRows) Counted(Action<ProviderPage>? made = null)
        {
            var rig = Shell(made);
            var source = new CountingRows();
            rig.Ctx.Providers = new ProviderData(new IProviderRowSource[] { source });
            return (rig, source);
        }

        [AvaloniaTheory]
        [InlineData("netflix")]
        [InlineData("disney")]
        [InlineData("iplayer")]
        [InlineData("itvx")]
        [InlineData("channel4")]
        [InlineData("prime")]
        public void Seek_past_the_end_is_the_last_frame(string key)
        {
            var solo = new Solo(key);
            solo.Opening.Seek(solo.Opening.Duration.TotalSeconds + 10);
            solo.Window.UpdateLayout();
            Assert.Equal(0, solo.Opening.Opacity); // the last frame: gone to nothing
            Assert.Contains(solo.Opening, solo.Host.Children); // seeking never ends it
            Assert.Empty(solo.Sounds.Played); // nor sounds it
            solo.Window.Close();
        }

        [AvaloniaFact]
        public void Late_frames_jump_to_the_right_time()
        {
            var solo = new Solo("disney");
            var seen = new List<double>();
            solo.Start();
            solo.Opening.Timeline.Add(seen.Add);
            solo.Now = 1.0; // a frame a whole second late (a slow Pi frame)
            solo.Opening.Frame();
            Assert.Equal(1.0, seen[^1], 6);
            Assert.Equal(1.0, solo.Opening.Time, 6);
            solo.Opening.Stop();
            solo.Window.Close();
        }

        [AvaloniaFact]
        public void The_sound_starts_with_the_picture_and_stops_at_the_end()
        {
            var solo = new Solo("disney");
            solo.Start();
            Assert.Equal(new[] { ProviderAssets.OpeningSound("disney")! }, solo.Sounds.Played);
            Assert.Equal(0, solo.Opening.Time); // the first frame drawn as the sound starts
            Assert.Equal(0, solo.Sounds.Stopped);

            var end = solo.Opening.Duration.TotalSeconds;
            solo.Now = end - 0.01;
            solo.Opening.Frame();
            Assert.Equal(0, solo.Sounds.Stopped);
            Assert.Equal(0, solo.Ended);

            solo.Now = end;
            solo.Opening.Frame();
            Assert.Equal(1, solo.Sounds.Stopped);
            Assert.Equal(1, solo.Ended);
            Assert.DoesNotContain(solo.Opening, solo.Host.Children);

            solo.Now = end + 0.5;
            solo.Opening.Frame(); // a stray frame after the end does nothing
            solo.Opening.Stop();
            Assert.Equal(1, solo.Ended);
            Assert.Equal(1, solo.Sounds.Stopped);
            solo.Window.Close();
        }

        [AvaloniaFact]
        public void A_missing_sound_is_a_silent_opening()
        {
            var dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "baird-no-sounds-" + Guid.NewGuid().ToString("N"));
            // no sound file for it
            var missing = new Solo("netflix", soundDirectories: new[] { dir });
            missing.Start();
            Assert.Empty(missing.Sounds.Played);
            missing.Now = missing.Opening.Duration.TotalSeconds;
            missing.Opening.Frame();
            Assert.Equal(1, missing.Ended); // same timing
            missing.Window.Close();

            // no pw-play to play it with
            var mute = new Solo("netflix", new PwPlaySoundPlayer(searchPath: "/nonexistent-baird-dir"));
            mute.Start();
            mute.Now = mute.Opening.Duration.TotalSeconds - 0.01;
            mute.Opening.Frame();
            Assert.Equal(0, mute.Ended);
            mute.Now = mute.Opening.Duration.TotalSeconds;
            mute.Opening.Frame();
            Assert.Equal(1, mute.Ended);
            mute.Window.Close();
        }

        [AvaloniaFact]
        public async Task Skip_stops_the_sound_and_consumes_the_key()
        {
            var rig = Shell();
            rig.Ctx.OpenProvider("disney", "Disney+");
            Dispatcher.UIThread.RunJobs();
            var page = rig.Pages.Single();
            await Wait(600); // mid-opening
            Assert.True(HasOpening(page));
            Assert.Equal(new[] { ProviderAssets.OpeningSound("disney")! }, rig.Sounds.Played);

            Assert.True(page.OnAction(UiAction.Right, false));
            Assert.Equal(1, rig.Sounds.Stopped); // at once
            Assert.Single(rig.Ctx.Nav.State.Pages);
            await Wait(400); // the 150 ms fade
            Assert.False(HasOpening(page));
            Assert.Equal(1, rig.Sounds.Stopped);
            Close(rig);
        }

        [AvaloniaFact]
        public async Task The_page_going_mid_opening_ends_it_once()
        {
            var rig = Shell();
            rig.Ctx.OpenProvider("prime", "Prime Video");
            Dispatcher.UIThread.RunJobs();
            var page = rig.Pages.Single();
            var opening = page.View.GetLogicalDescendants().OfType<ProviderOpening>().Single();
            await Wait(300); // mid-opening
            Assert.Equal(0, rig.Sounds.Stopped);

            page.Destroy();
            Assert.Equal(1, rig.Sounds.Stopped); // at once
            Assert.False(HasOpening(page));
            var time = opening.Time;
            await Wait(100);
            opening.Frame(); // a frame after it's gone draws nothing
            Assert.Equal(time, opening.Time);
            page.Destroy(); // going twice stops nothing more
            await Wait((int)ProviderOpening.DurationOf("prime").TotalMilliseconds); // nor does its wall-clock end
            Assert.Equal(1, rig.Sounds.Stopped);
            Close(rig);
        }

        [AvaloniaFact]
        public void Stopped_mid_opening_it_ends_once()
        {
            var solo = new Solo("disney");
            solo.Start();
            solo.Now = 1.2;
            solo.Opening.Frame();
            solo.Opening.Stop();
            Assert.Equal(1, solo.Sounds.Stopped);
            Assert.Equal(1, solo.Ended);
            Assert.DoesNotContain(solo.Opening, solo.Host.Children);

            solo.Now = 2;
            solo.Opening.Frame(); // a no-op now
            Assert.Equal(1.2, solo.Opening.Time, 6);
            solo.Opening.Stop();
            solo.Opening.Skip();
            Assert.Equal(1, solo.Ended);
            Assert.Equal(1, solo.Sounds.Stopped);
            solo.Window.Close();
        }

        [AvaloniaFact]
        public async Task A_video_started_mid_opening_ends_it_and_its_sound()
        {
            var rig = Shell();
            rig.Ctx.OpenProvider("netflix", "Netflix");
            Dispatcher.UIThread.RunJobs();
            var page = rig.Pages.Single();
            await Wait(300); // on screen (its page loads only at its very end, after the closing ribbon)
            Assert.True(HasOpening(page));

            rig.Ctx.Nav.Play(new VideoRef("test", "from the phone")); // the phone remote or Play on Baird, while the space enters
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, rig.Sounds.Stopped); // the ta-dum doesn't play over the video
            Assert.False(HasOpening(page));

            rig.Ctx.Nav.Back(); // back to the space: no second opening, nothing more stopped
            await Wait(100);
            Assert.Same(page, rig.Pages.Single());
            Assert.False(HasOpening(page));
            Assert.Single(rig.Sounds.Played);
            Assert.Equal(1, rig.Sounds.Stopped);
            Close(rig);
        }

        [AvaloniaFact]
        public async Task A_page_opened_over_it_mid_opening_ends_it()
        {
            var rig = Shell();
            rig.Ctx.OpenProvider("disney", "Disney+");
            Dispatcher.UIThread.RunJobs();
            var page = rig.Pages.Single();
            await Wait(300); // mid-opening
            Assert.True(HasOpening(page));

            rig.Ctx.Nav.OpenPage(new PageRef("show", null, "Andor"));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, rig.Sounds.Stopped);
            Assert.False(HasOpening(page));
            Close(rig);
        }

        [AvaloniaFact]
        public async Task A_held_key_skips_once()
        {
            var rig = Shell();
            rig.Ctx.OpenProvider("netflix", "Netflix");
            Dispatcher.UIThread.RunJobs();
            var page = rig.Pages.Single();
            await Wait(300); // on screen (its page loads only at its very end, after the closing ribbon)
            Assert.True(HasOpening(page));

            // OK held down from Home: its repeats keep coming
            Assert.True(page.OnAction(UiAction.Ok, true));
            for (var i = 0; i < 5; i++) { Assert.True(page.OnAction(UiAction.Ok, true)); await Wait(60); }
            Assert.Single(rig.Ctx.Nav.State.Pages); // nothing opened
            Assert.False(HasOpening(page));
            Assert.Equal(1, rig.Sounds.Stopped);
            await page.Loaded;

            Assert.True(page.OnAction(UiAction.Ok, false)); // a fresh press is the page's
            Assert.Equal("show", rig.Ctx.Nav.State.Pages[^1].Name);
            Close(rig);
        }

        /// <summary>
        /// Where a 16-bit PCM wav stops being audible (the end of its last 25 ms window louder than -50 dBFS RMS), and its length.
        /// </summary>
        internal static (TimeSpan Audible, TimeSpan Length) Loudness(string path)
        {
            var bytes = System.IO.File.ReadAllBytes(path);
            Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(bytes, 0, 4));
            Assert.Equal("WAVE", System.Text.Encoding.ASCII.GetString(bytes, 8, 4));
            int channels = 0, rate = 0, bits = 0, dataAt = -1, dataLength = 0;
            for (var at = 12; at + 8 <= bytes.Length;)
            {
                var id = System.Text.Encoding.ASCII.GetString(bytes, at, 4);
                var size = BitConverter.ToInt32(bytes, at + 4);
                if (id == "fmt ") { channels = BitConverter.ToInt16(bytes, at + 10); rate = BitConverter.ToInt32(bytes, at + 12); bits = BitConverter.ToInt16(bytes, at + 22); }
                if (id == "data") { dataAt = at + 8; dataLength = Math.Min(size, bytes.Length - dataAt); break; }
                at += 8 + size + (size & 1);
            }
            Assert.Equal(16, bits);
            Assert.True(dataAt > 0 && channels > 0 && rate > 0);
            var frames = dataLength / (2 * channels);
            var window = rate / 40;
            var lastLoud = -1;
            for (var w = 0; w * window < frames; w++)
            {
                double sum = 0; var n = 0;
                for (var f = w * window; f < Math.Min(frames, (w + 1) * window); f++)
                    for (var c = 0; c < channels; c++) { double x = BitConverter.ToInt16(bytes, dataAt + 2 * (f * channels + c)); sum += x * x; n++; }
                var rms = Math.Sqrt(sum / n) / 32768;
                if (rms > Math.Pow(10, -50 / 20.0)) lastLoud = w;
            }
            return (TimeSpan.FromSeconds((lastLoud + 1) * (double)window / rate), TimeSpan.FromSeconds(frames / (double)rate));
        }

        /// <summary>A named part of an opening (its Name, as the builders give it).</summary>
        private static T Part<T>(ProviderOpening opening, string name) where T : Control =>
            opening.GetLogicalDescendants().OfType<T>().Single(c => c.Name == name);

        private static Avalonia.Matrix TransformOf(Control c) => c.RenderTransform?.Value ?? Avalonia.Matrix.Identity;

        /// <summary>The opening at <paramref name="seconds"/>, drawn (seeked) in a 1920×1080 window.</summary>
        private static Solo At(string key, double seconds)
        {
            var solo = new Solo(key);
            solo.Opening.Seek(seconds);
            solo.Window.UpdateLayout();
            return solo;
        }

        [Theory]
        [InlineData("disney")]
        [InlineData("iplayer")]
        [InlineData("itvx")]
        [InlineData("channel4")]
        [InlineData("prime")]
        public void The_page_is_cued_0_6_s_before_the_end_in_a_still_hold(string key) =>
            Assert.Equal(TimeSpan.FromSeconds(0.6), ProviderOpening.NearlyOverLeadOf(key));

        [Fact]
        public void The_warp_maps_tightened_times_onto_the_longer_ones()
        {
            var anchors = new[] { (0.0, 0.1), (1.0, 2.1), (2.0, 2.6) };
            Assert.Equal(0.1, ProviderOpening.Warp(anchors, 0), 9); // anchors land exactly
            Assert.Equal(2.1, ProviderOpening.Warp(anchors, 1.0), 9);
            Assert.Equal(1.1, ProviderOpening.Warp(anchors, 0.5), 9); // linear between them
            Assert.Equal(2.35, ProviderOpening.Warp(anchors, 1.5), 9);
            Assert.Equal(2.9, ProviderOpening.Warp(anchors, 2.3), 9); // past the last: at the real pace (slope 1)
            Assert.Equal(-0.1, ProviderOpening.Warp(anchors, -0.2), 9); // before the first, likewise
        }

        [Theory]
        [InlineData("netflix", 2.8)]
        [InlineData("disney", 3.5)]
        [InlineData("iplayer", 2.6)]
        [InlineData("itvx", 3.0)]
        [InlineData("channel4", 3.2)]
        [InlineData("prime", 3.4)]
        public void Each_warp_ends_the_tightened_opening_at_its_longer_duration(string key, double tightened)
        {
            Assert.Equal(ProviderOpening.DurationOf(key).TotalSeconds, ProviderOpening.WarpOf(key)(tightened), 9);
        }

        [AvaloniaFact]
        public void Netflix_at_3_7_is_its_closing_red_ribbon()
        {
            var solo = At("netflix", 3.7);
            var o = solo.Opening;
            Assert.Equal(1, o.Opacity); // not yet fading out
            Assert.Equal(0, Part<Canvas>(o, "netflixN").Opacity);
            var end = Part<Border>(o, "netflixEnd");
            var shade = Assert.IsType<Avalonia.Media.LinearGradientBrush>(end.Background); // red light with transparent ends
            Assert.Equal(Avalonia.Media.Color.Parse("#FF3B2F"), shade.GradientStops[2].Color);
            Assert.Equal(0, shade.GradientStops[0].Color.A);
            Assert.True(Seen(end) > 0.95, $"closing ribbon at {Seen(end)}");
            // just right of centre, sweeping right and widening (3.45–3.95, unwarped)
            var m = TransformOf(end);
            Assert.InRange(m.M31, 20, 150);
            Assert.InRange(m.M11, 1.0, 1.5);
            // the burst has all but gone
            Assert.All(o.GetLogicalDescendants().OfType<Border>().Where(c => c.Name == "netflixRibbon"), r => Assert.True(Seen(r) < 0.5, $"burst ribbon at {Seen(r)}"));
            solo.Window.Close();
        }

        [AvaloniaFact]
        public void Netflix_draws_its_diagonal_as_it_is_revealed()
        {
            // drawn, not just laid out: the reveal changes its clip's geometry in place, which alone doesn't redraw it
            var solo = new Solo("netflix");
            solo.Opening.Seek(0.1);
            Dispatcher.UIThread.RunJobs();
            using (Avalonia.Headless.HeadlessWindowExtensions.CaptureRenderedFrame(solo.Window)) { }
            solo.Opening.Seek(0.62);
            Dispatcher.UIThread.RunJobs();
            using var frame = Avalonia.Headless.HeadlessWindowExtensions.CaptureRenderedFrame(solo.Window)!;
            using var buffer = new Avalonia.Media.Imaging.WriteableBitmap(frame.PixelSize, frame.Dpi, Avalonia.Platform.PixelFormat.Bgra8888, Avalonia.Platform.AlphaFormat.Premul);
            using (var locked = buffer.Lock())
            {
                frame.CopyPixels(new Avalonia.PixelRect(frame.PixelSize), locked.Address, locked.RowBytes * locked.Size.Height, locked.RowBytes);
                // the diagonal's middle, the screen's centre (clear of both stems): lit red, not the black ground
                var px = new byte[4];
                System.Runtime.InteropServices.Marshal.Copy(locked.Address + 540 * locked.RowBytes + 960 * 4, px, 0, 4);
                Assert.True(px[0] + px[1] + px[2] > 200, $"pixel {px[0]},{px[1]},{px[2]}");
            }
            solo.Window.Close();
        }

        [AvaloniaTheory]
        [InlineData(3.4)]
        [InlineData(4.0)]
        public void Netflix_closing_ribbon_is_unseen_outside_its_moment(double seconds)
        {
            var solo = At("netflix", seconds);
            Assert.Equal(0, Seen(Part<Border>(solo.Opening, "netflixEnd")));
            solo.Window.Close();
        }

        [AvaloniaFact]
        public void Netflix_at_0_2_shows_the_left_stem_only()
        {
            var solo = At("netflix", 0.2);
            var o = solo.Opening;
            Assert.Equal(Avalonia.Media.Colors.Black, ((Avalonia.Media.ISolidColorBrush)o.Background!).Color); // black, edge to edge
            Assert.Equal(1, o.Opacity);
            var left = Part<Avalonia.Controls.Shapes.Rectangle>(o, "netflixLeft");
            var right = Part<Avalonia.Controls.Shapes.Rectangle>(o, "netflixRight");
            var diagonal = Part<Avalonia.Controls.Shapes.Path>(o, "netflixDiagonal");
            Assert.Equal(Avalonia.Media.Color.Parse("#B1060F"), ((Avalonia.Media.ISolidColorBrush)left.Fill!).Color);
            Assert.Equal(Avalonia.Media.Color.Parse("#E50914"), ((Avalonia.Media.ISolidColorBrush)diagonal.Fill!).Color);
            Assert.True(TransformOf(left).M22 > 0.95, $"left stem at {TransformOf(left).M22} of its height"); // up, from its foot
            Assert.True(TransformOf(right).M22 < 1e-3); // the right stem hasn't started (0.26): a sliver, never a singular scale
            Assert.Equal(0, right.Opacity); // and unseen
            var revealed = ((Avalonia.Media.RectangleGeometry)diagonal.Clip!).Rect.Height / diagonal.Bounds.Height;
            Assert.InRange(revealed, 0.05, 0.5); // the diagonal is only starting down from the top
            Assert.All(o.GetLogicalDescendants().OfType<Control>().Where(c => c.Name == "netflixRibbon"), r => Assert.Equal(0, Seen(r)));
            solo.Window.Close();
        }

        [AvaloniaFact]
        public void Netflix_at_2_85_is_ribbons_with_no_N()
        {
            var solo = At("netflix", 2.85);
            var o = solo.Opening;
            Assert.Equal(0, Part<Canvas>(o, "netflixN").Opacity); // the dive is over: no N, no stem
            var ribbons = o.GetLogicalDescendants().OfType<Border>().Where(c => c.Name == "netflixRibbon").ToList();
            Assert.InRange(ribbons.Count, 36, 44);
            Assert.All(ribbons, r => Assert.IsType<Avalonia.Media.LinearGradientBrush>(r.Background)); // light with transparent ends
            Assert.True(ribbons.Count(r => Seen(r) > 0.5) >= 30, "most ribbons are lit");
            // spread outward from the centre: the outermost have moved further than the inner ones
            var first = TransformOf(ribbons[0]).M31; // i = 0 (left edge) moves left
            var last = TransformOf(ribbons[^1]).M31; // i = 39 moves right
            Assert.True(first < -200 && last > 200, $"{first} {last}");
            Assert.Equal(1, o.Opacity);
            solo.Window.Close();
        }

        [AvaloniaFact]
        public void Disney_at_1_3_is_the_gold_arc_alone()
        {
            var solo = At("disney", 1.3);
            var o = solo.Opening;
            var arc = Part<Avalonia.Controls.Shapes.Path>(o, "disneyArc");
            Assert.Equal(Avalonia.Media.Color.Parse("#FFC46B"), ((Avalonia.Media.ISolidColorBrush)arc.Stroke!).Color);
            Assert.Equal(1, arc.Opacity);
            var dash = arc.StrokeDashArray![0];
            var drawn = 1 - arc.StrokeDashOffset / dash;
            Assert.InRange(drawn, 0.5, 0.95); // drawing itself (0.13–1.90)
            Assert.Equal(0, Part<Control>(o, "disneyGlow").Opacity);
            Assert.Equal(0, Part<Control>(o, "disneySilhouette").Opacity);
            Assert.Equal(0, Part<Image>(o, "openingWordmark").Opacity);
            Assert.Equal(0, Part<Control>(o, "disneyHaze").Opacity);
            solo.Window.Close();
        }

        [AvaloniaFact]
        public void Disney_at_4_1_is_the_silver_wordmark_on_teal()
        {
            var solo = At("disney", 4.1);
            var o = solo.Opening;
            Assert.Equal(1, o.Opacity); // the fade out is 4.6–4.9
            Assert.Equal(1, Part<Control>(o, "disneyHaze").Opacity);
            var word = Part<Image>(o, "openingWordmark");
            Assert.Equal(1, word.Opacity);
            Assert.Equal(0, Part<Avalonia.Controls.Shapes.Path>(o, "disneyArc").Opacity);
            Assert.Equal(0, Part<Control>(o, "disneyGlow").Opacity);
            // never scaled above its bitmap
            var px = ((Avalonia.Media.Imaging.Bitmap)word.Source!).Size;
            Assert.True(word.Bounds.Width <= px.Width + 0.5 && word.Bounds.Height <= px.Height + 0.5, $"{word.Bounds} vs {px}");
            solo.Window.Close();
        }

        private static Avalonia.Media.Color ColourOf(Avalonia.Media.IBrush? brush) => ((Avalonia.Media.ISolidColorBrush)brush!).Color;

        /// <summary>How opaque a part is drawn: hidden is 0, else its opacity × its paint's (the parts that fade by their brush).</summary>
        private static double Seen(Control c)
        {
            if (!c.IsVisible) return 0;
            var brush = c switch
            {
                Avalonia.Controls.Shapes.Shape s => s.Stroke ?? s.Fill,
                Border b => b.Background,
                Panel p => p.Background,
                _ => null,
            };
            return c.Opacity * (brush?.Opacity ?? 1);
        }

        [AvaloniaFact]
        public void Iplayer_at_0_5_shows_white_bbc_blocks()
        {
            var solo = At("iplayer", 0.53);
            var o = solo.Opening;
            Assert.IsType<Avalonia.Media.RadialGradientBrush>(o.Background); // dark, with a purple bloom, edge to edge
            Assert.Equal(1, o.Opacity);
            var blocks = o.GetLogicalDescendants().OfType<Border>().Where(b => b.Name == "iplayerBlock").ToList();
            Assert.Equal(3, blocks.Count);
            Assert.All(blocks, b => Assert.Equal(Avalonia.Media.Colors.White, ColourOf(b.Background)));
            Assert.All(blocks, b => Assert.True(b.Opacity > 0.9, $"block at {b.Opacity}")); // the C (0.31–0.62) nearly in
            var letters = blocks.Select(b => (TextBlock)b.Child!).ToList();
            Assert.Equal(new[] { "B", "B", "C" }, letters.Select(l => l.Text));
            Assert.All(letters, l => Assert.Equal(Avalonia.Media.Colors.Black, ColourOf(l.Foreground)));
            Assert.All(letters, l => Assert.Equal(ProviderAssets.TitleFont("iplayer"), l.FontFamily)); // BBC Reith
            // The last block is still sliding in from the right; the first has landed.
            Assert.Equal(0, TransformOf(blocks[0]).M31, 3);
            Assert.True(TransformOf(blocks[2]).M31 > 0, $"{TransformOf(blocks[2]).M31}");
            Assert.Equal(0, Part<Control>(o, "iplayerTriangle").Opacity);
            Assert.Equal(0, Part<TextBlock>(o, "iplayerWord").Opacity);
            solo.Window.Close();
        }

        [AvaloniaFact]
        public void Iplayer_at_2_6_is_the_triangle_and_iplayer()
        {
            var solo = At("iplayer", 2.6);
            var o = solo.Opening;
            Assert.Equal(1, o.Opacity); // the fade out is 2.9–3.2
            Assert.All(o.GetLogicalDescendants().OfType<Border>().Where(b => b.Name == "iplayerBlock"), b => Assert.Equal(0, b.Opacity));
            var triangle = Part<Avalonia.Controls.Shapes.Path>(o, "iplayerTriangle");
            Assert.Equal(1, triangle.Opacity);
            Assert.Equal(Avalonia.Matrix.Identity, TransformOf(triangle)); // landed
            var fill = Assert.IsType<Avalonia.Media.LinearGradientBrush>(triangle.Fill); // pink → violet
            Assert.Equal(new[] { Avalonia.Media.Color.Parse("#FF4C98"), Avalonia.Media.Color.Parse("#B94FF0") }, fill.GradientStops.Select(s => s.Color));
            Assert.Equal(Avalonia.Media.PenLineJoin.Round, triangle.StrokeJoin); // rounded corners
            var word = Part<TextBlock>(o, "iplayerWord");
            Assert.Equal("iPLAYER", word.Text);
            Assert.Equal(1, word.Opacity);
            Assert.Equal(Avalonia.Media.Color.Parse("#FF4C98"), ColourOf(word.Foreground));
            Assert.Equal(ProviderAssets.TitleFont("iplayer"), word.FontFamily);
            Assert.True(Part<Control>(o, "iplayerGlow").Opacity > 0.5); // the pink glow behind
            Assert.True(word.Bounds.Left > triangle.Bounds.Right - 1, "iPLAYER beside the triangle");
            solo.Window.Close();
        }

        [AvaloniaFact]
        public void Itvx_at_1_55_shows_x_and_eight_chevrons()
        {
            var solo = At("itvx", 1.55);
            var o = solo.Opening;
            Assert.IsType<Avalonia.Media.RadialGradientBrush>(o.Background); // dark teal-navy
            var lime = Avalonia.Media.Color.Parse("#DEEB52");
            var x = Part<Avalonia.Controls.Shapes.Path>(o, "itvxX");
            Assert.Equal(1, x.Opacity);
            Assert.Equal(Avalonia.Matrix.Identity, TransformOf(x)); // landed (0.90–1.17)
            Assert.Equal(lime, ColourOf(x.Stroke));
            var chevrons = o.GetLogicalDescendants().OfType<Avalonia.Controls.Shapes.Polyline>().Where(c => c.Name == "itvxChevron").ToList();
            Assert.Equal(8, chevrons.Count);
            Assert.All(chevrons, c => Assert.Equal(lime, ColourOf(c.Stroke)));
            Assert.All(chevrons, c => Assert.True(c.Opacity >= 0.35, $"chevron at {c.Opacity}")); // in, pulsing
            Assert.All(chevrons, c => Assert.InRange(TransformOf(c).M31, -1, 1)); // flown in (the last lands at 1.52)
            Assert.Equal(4, chevrons.Count(c => c.Bounds.Center.X < 960));
            Assert.Equal(0, Part<Control>(o, "itvxTwinkle").Opacity);
            Assert.Equal(0, Part<Image>(o, "openingWordmark").Opacity);
            solo.Window.Close();
        }

        [AvaloniaFact]
        public void Itvx_at_3_45_is_the_wordmark()
        {
            var solo = At("itvx", 3.45);
            var o = solo.Opening;
            Assert.Equal(1, o.Opacity); // the fade out is 3.8–4.1
            var word = Part<Image>(o, "openingWordmark");
            Assert.Equal(1, word.Opacity);
            Assert.Equal(0, Part<Control>(o, "itvxX").Opacity);
            Assert.All(o.GetLogicalDescendants().OfType<Control>().Where(c => c.Name == "itvxChevron"), c => Assert.Equal(0, c.Opacity));
            var px = ((Avalonia.Media.Imaging.Bitmap)word.Source!).Size;
            Assert.True(word.Bounds.Width <= px.Width + 0.5 && word.Bounds.Height <= px.Height + 0.5, $"{word.Bounds} vs {px}"); // never above its bitmap
            Assert.InRange(word.Bounds.Width, 590, 600); // the mockup's size (298 px at 960)
            solo.Window.Close();
        }

        private static readonly string[] Channel4Colours = { "#1F3A93", "#7B2CBF", "#F4C20D", "#8ECAE6", "#E63946", "#2EC4B6" };

        [AvaloniaFact]
        public void Channel4_at_1_9_shows_four_coloured_blocks()
        {
            var solo = At("channel4", 1.9);
            var o = solo.Opening;
            Assert.Equal(Avalonia.Media.Colors.Black, ColourOf(o.Background));
            Assert.Equal(1, o.Opacity);
            var blocks = o.GetLogicalDescendants().OfType<Border>().Where(b => b.Name == "channel4Block").ToList();
            Assert.Equal(6, blocks.Count);
            // one by one, ~0.49 s apart from 0.10: four are in, the fifth (2.05) and sixth (2.53) not yet
            Assert.All(blocks.Take(4), b => Assert.True(b.Opacity > 0.9, $"block at {b.Opacity}"));
            Assert.All(blocks.Skip(4), b => Assert.Equal(0, b.Opacity));
            Assert.Equal(Channel4Colours.Select(Avalonia.Media.Color.Parse), blocks.Select(b => ColourOf(b.Background)));
            Assert.All(blocks, b => Assert.Equal(1, b.BoxShadow.Count)); // each with a flat drop shadow
            Assert.All(blocks.Take(4), b => Assert.NotEqual(Avalonia.Matrix.Identity, TransformOf(b))); // scattered, not yet in the 4
            solo.Window.Close();
        }

        [AvaloniaFact]
        public void Channel4_at_4_1_is_a_green_4()
        {
            var solo = At("channel4", 4.1);
            var o = solo.Opening;
            Assert.Equal(1, o.Opacity); // the fade out is 4.5–4.8
            var blocks = o.GetLogicalDescendants().OfType<Border>().Where(b => b.Name == "channel4Block").ToList();
            Assert.Equal(6, blocks.Count);
            var green = Avalonia.Media.Color.Parse("#AAFF89");
            Assert.All(blocks, b => Assert.Equal(green, ColourOf(b.Background)));
            Assert.All(blocks, b => Assert.Equal(1, b.Opacity));
            // in their places in the 4: only the diagonal is turned (32°), none moved
            for (var i = 0; i < 6; i++)
            {
                var m = TransformOf(blocks[i]);
                Assert.Equal(0, m.M31, 3);
                Assert.Equal(0, m.M32, 3);
                Assert.Equal(i == 1 ? Math.Sin(32 * Math.PI / 180) : 0, m.M12, 3);
            }
            solo.Window.Close();
        }

        [AvaloniaFact]
        public void Prime_at_1_25_is_blue_arcs()
        {
            var solo = At("prime", 1.25);
            var o = solo.Opening;
            Assert.Equal(Avalonia.Media.Colors.Black, ColourOf(o.Background));
            var arcs = o.GetLogicalDescendants().OfType<Avalonia.Controls.Shapes.Path>().Where(a => a.Name == "primeArc").ToList();
            Assert.Equal(6, arcs.Count);
            Assert.All(arcs, a =>
            {
                var stroke = Assert.IsType<Avalonia.Media.LinearGradientBrush>(a.Stroke);
                Assert.Equal(new[] { "#0A3FB8", "#1A7BFF", "#0B1F4D" }.Select(Avalonia.Media.Color.Parse), stroke.GradientStops.Select(s => s.Color));
            });
            // each turns in its own layer (clipped to the stage, as the mockup's svgs): all swept in (the last from 0.77), the first at rest;
            // each fades by its stroke's brush, the layers staying opaque (no offscreen layer per arc)
            var layers = arcs.Select(a => (Control)a.Parent!).ToList();
            Assert.Equal(1, Part<Control>(o, "primeArcs").Opacity);
            Assert.All(layers, l => { Assert.True(l.IsVisible); Assert.Equal(1, l.Opacity); });
            Assert.All(arcs, a => Assert.True(a.Stroke!.Opacity > 0.5, $"arc at {a.Stroke!.Opacity}"));
            Assert.Equal(1, arcs[0].Stroke!.Opacity);
            Assert.Equal(Avalonia.Matrix.Identity, TransformOf(layers[0]));
            Assert.Equal(0, Seen(Part<Control>(o, "primeField")));
            Assert.Equal(0, Part<Control>(o, "primeSmile").Opacity);
            Assert.Equal(0, Part<Image>(o, "openingWordmark").Opacity);
            solo.Window.Close();
        }

        [AvaloniaFact]
        public void Prime_at_3_9_is_the_wordmark_on_black()
        {
            var solo = At("prime", 3.9);
            var o = solo.Opening;
            Assert.Equal(1, o.Opacity); // the fade out is 4.9–5.2
            Assert.Equal(Avalonia.Media.Colors.Black, ColourOf(o.Background));
            var word = Part<Image>(o, "openingWordmark");
            Assert.Equal(1, word.Opacity);
            Assert.Equal(0, Seen(Part<Control>(o, "primeField"))); // a hard cut at 3.0: no blue, no smile, no arcs
            Assert.Equal(0, Part<Control>(o, "primeSmile").Opacity);
            Assert.Equal(0, Part<Control>(o, "primeArcs").Opacity);
            var px = ((Avalonia.Media.Imaging.Bitmap)word.Source!).Size;
            Assert.True(word.Bounds.Width <= px.Width + 0.5 && word.Bounds.Height <= px.Height + 0.5, $"{word.Bounds} vs {px}"); // never above its bitmap
            Assert.InRange(word.Bounds.Width, 500, 512); // the mockup's size (254 px at 960)
            Assert.InRange(word.Bounds.Center.X, 955, 965);
            solo.Window.Close();
        }

        [AvaloniaFact]
        public void A_provider_without_an_opening_of_its_own_fades_in_its_logo()
        {
            var other = new Provider("other", "Other", "Other", 0, Avalonia.Media.Colors.Black, Avalonia.Media.Colors.Black, Avalonia.Media.Colors.White, "O", Avalonia.Media.Colors.White);
            var opening = new ProviderOpening(ProviderSkins.For(other), null);
            var w = new Window { Width = 1920, Height = 1080, Content = new Panel { Children = { opening } } };
            w.Show();
            Assert.Equal(OpeningStyle.LogoFade, opening.Style);
            opening.Seek(0.5);
            Assert.Equal(1, opening.Opacity);
            opening.Seek(opening.Duration.TotalSeconds);
            Assert.Equal(0, opening.Opacity);
            w.Close();
        }

        [AvaloniaFact]
        public async Task Brand_pages_have_no_opening()
        {
            var rig = Shell();
            var pixar = BrandTilesSource.Brands.Single(b => b.Name == "Pixar").Scope;
            rig.Ctx.Nav.OpenPage(new PageRef(Navigator.ProviderPage, new ProviderPageParams("disney", pixar), "Pixar"));
            Dispatcher.UIThread.RunJobs();
            var page = rig.Pages.Single();
            Assert.True(page.Scoped);
            await page.Loaded;
            Dispatcher.UIThread.RunJobs();
            Assert.False(HasOpening(page));
            Assert.Empty(rig.Sounds.Played);
            Close(rig);
        }

        [Fact]
        public void PwPlay_missing_is_silent()
        {
            var player = new PwPlaySoundPlayer(searchPath: "/nonexistent-baird-dir");
            Assert.False(player.Available);
            player.Play("/nonexistent/tadum.wav").Dispose(); // doesn't throw
        }

        [Fact]
        public async Task PwPlay_stopping_kills_the_player()
        {
            if (!OperatingSystem.IsLinux()) return;
            var dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "baird-pwplay-" + Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(dir);
            try
            {
                // A stand-in pw-play: it writes its pid to the "sound" path and waits, as a long sound would.
                var fake = System.IO.Path.Combine(dir, "pw-play");
                System.IO.File.WriteAllText(fake, "#!/bin/sh\necho $$ > \"$1\"\nexec sleep 30\n");
                System.IO.File.SetUnixFileMode(fake, System.IO.UnixFileMode.UserRead | System.IO.UnixFileMode.UserWrite | System.IO.UnixFileMode.UserExecute);
                var pidFile = System.IO.Path.Combine(dir, "pid");
                var player = new PwPlaySoundPlayer(searchPath: dir);
                Assert.True(player.Available);

                var playing = player.Play(pidFile);
                var until = DateTime.UtcNow.AddSeconds(10);
                while ((!System.IO.File.Exists(pidFile) || System.IO.File.ReadAllText(pidFile).Trim().Length == 0) && DateTime.UtcNow < until) await Task.Delay(20);
                var pid = int.Parse(System.IO.File.ReadAllText(pidFile).Trim());
                Assert.True(System.IO.Directory.Exists($"/proc/{pid}"));

                playing.Dispose();
                until = DateTime.UtcNow.AddSeconds(5);
                while (IsRunning(pid) && DateTime.UtcNow < until) await Task.Delay(20);
                Assert.False(IsRunning(pid));
                playing.Dispose(); // a second stop does nothing
            }
            finally { System.IO.Directory.Delete(dir, true); }
        }

        /// <summary>Alive and not a zombie awaiting its parent.</summary>
        private static bool IsRunning(int pid)
        {
            try { return !System.IO.File.ReadAllText($"/proc/{pid}/stat").Split(' ')[2].StartsWith('Z'); }
            catch (System.IO.IOException) { return false; }
        }
    }
}
