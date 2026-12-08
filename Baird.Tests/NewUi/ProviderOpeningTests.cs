using System;
using System.Collections.Generic;
using System.Linq;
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
        private static Rig Shell()
        {
            var ctx = HomeScreenTests.Context().Ctx;
            var sounds = new FakeSounds();
            ctx.Sounds = sounds;
            ctx.Providers = new ProviderData(new IProviderRowSource[] { new FakeRows(Rows()) });
            var pages = new List<ProviderPage>();
            var shell = new Baird.NewUi.Shell.Shell(new Baird.NewUi.Shell.ShellDeps(new Border(), ctx.Nav, _ => new FakeScreen(),
                pr => ProviderPage.For(ctx, pr) is { } made ? Add(made) : new FakeScreen(), _ => new FakeScreen(), (_, _) => true, () => "x"));
            ProviderPage Add(ProviderPage made) { pages.Add(made); return made; }
            var w = new Window { Width = 1920, Height = 1080, Content = shell };
            w.Show();
            return new Rig(ctx, sounds, pages, w);
        }

        private static bool HasOpening(ProviderPage page) => page.View.GetLogicalDescendants().OfType<ProviderOpening>().Any();

        [AvaloniaFact]
        public async Task Opening_shows_on_first_entry_and_plays_netflix_sound()
        {
            var rig = Shell();
            rig.Ctx.OpenProvider("netflix", "Netflix");
            Dispatcher.UIThread.RunJobs();
            var page = rig.Pages.Single();
            await page.Loaded;
            Dispatcher.UIThread.RunJobs();
            Assert.True(HasOpening(page));
            var opening = page.View.GetLogicalDescendants().OfType<ProviderOpening>().Single();
            Assert.Equal(OpeningStyle.NetflixN, opening.Style);
            Assert.Equal(new[] { ProviderAssets.OpeningSound("netflix")! }, rig.Sounds.Played);

            await Wait((int)ProviderOpening.DurationOf(OpeningStyle.NetflixN).TotalMilliseconds + 400);
            Assert.False(HasOpening(page)); // it removes itself at the end
            rig.Window.Close();
        }

        [AvaloniaFact]
        public async Task Opening_does_not_show_again_on_back()
        {
            var rig = Shell();
            rig.Ctx.OpenProvider("netflix", "Netflix");
            Dispatcher.UIThread.RunJobs();
            var page = rig.Pages.Single();
            await page.Loaded;
            await Wait((int)ProviderOpening.DurationOf(OpeningStyle.NetflixN).TotalMilliseconds + 400);
            Assert.False(HasOpening(page));

            rig.Ctx.Nav.OpenPage(new PageRef("show", null, "Stranger Things"));
            await Wait(400);
            rig.Ctx.Nav.Back();
            await Wait(100);
            Assert.Same(page, rig.Pages.Single());
            Assert.False(HasOpening(page));
            Assert.Single(rig.Sounds.Played);
            rig.Window.Close();
        }

        [AvaloniaFact]
        public async Task A_key_skips_the_opening_and_is_not_acted_on()
        {
            var rig = Shell();
            rig.Ctx.OpenProvider("netflix", "Netflix");
            Dispatcher.UIThread.RunJobs();
            var page = rig.Pages.Single();
            await page.Loaded;
            Dispatcher.UIThread.RunJobs();
            Assert.True(HasOpening(page));

            Assert.Equal(0, rig.Sounds.Stopped);
            Assert.True(page.OnAction(UiAction.Ok, false));
            Assert.Equal(1, rig.Sounds.Stopped); // the ta-dum stops with it
            Assert.Single(rig.Ctx.Nav.State.Pages); // OK opened nothing
            await Wait(400);
            Assert.False(HasOpening(page));

            Assert.True(page.OnAction(UiAction.Ok, false)); // now it's the page's: the lit card opens
            Assert.Equal("show", rig.Ctx.Nav.State.Pages[^1].Name);
            rig.Window.Close();
        }

        [AvaloniaFact]
        public async Task The_sound_stops_when_the_picture_ends()
        {
            var rig = Shell();
            rig.Ctx.OpenProvider("netflix", "Netflix");
            Dispatcher.UIThread.RunJobs();
            var page = rig.Pages.Single();
            await page.Loaded;
            Dispatcher.UIThread.RunJobs();
            Assert.True(HasOpening(page));
            Assert.Equal(0, rig.Sounds.Stopped);

            await Wait((int)ProviderOpening.DurationOf(OpeningStyle.NetflixN).TotalMilliseconds + 400);
            Assert.False(HasOpening(page));
            Assert.Equal(1, rig.Sounds.Stopped); // picture and sound end together

            rig.Ctx.Nav.Back(); // the page going later stops nothing more
            await Wait(100);
            Assert.Equal(1, rig.Sounds.Stopped);
            rig.Window.Close();
        }

        [Fact]
        public void The_netflix_opening_lasts_as_long_as_its_sound_is_audible()
        {
            var audible = AudibleLength(ProviderAssets.OpeningSound("netflix")!);
            var opening = ProviderOpening.DurationOf(OpeningStyle.NetflixN);
            Assert.InRange(Math.Abs((opening - audible).TotalMilliseconds), 0, 150);
        }

        /// <summary>
        /// Where a 16-bit PCM wav stops being audible: the end of its last 25 ms window louder than -50 dBFS (RMS).
        /// </summary>
        internal static TimeSpan AudibleLength(string path)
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
            return TimeSpan.FromSeconds((lastLoud + 1) * (double)window / rate);
        }

        [AvaloniaFact]
        public void The_disney_opening_shows_its_wordmark_with_the_glint_inside_it()
        {
            var opening = new ProviderOpening(ProviderSkins.For(Providers.ByKey("disney")!), null);
            var w = new Window { Width = 1920, Height = 1080, Content = new Panel { Children = { opening } } };
            w.Show();
            opening.Play();
            Dispatcher.UIThread.RunJobs();
            w.UpdateLayout();
            Assert.Equal(OpeningStyle.Sparkle, opening.Style);
            var images = opening.GetLogicalDescendants().OfType<Image>().ToList();
            Assert.DoesNotContain(images, i => i.Name == "openingLogo"); // no square app icon
            var wordmark = Assert.Single(images, i => i.Name == "openingWordmark");
            Assert.NotNull(wordmark.Source);

            var glint = opening.GetLogicalDescendants().OfType<Control>().Single(c => c.Name == "openingGlint");
            Assert.True(glint.ClipToBounds);
            Assert.IsType<Avalonia.Media.ImageBrush>(glint.OpacityMask); // the light only shows where the logo is
            Assert.True(glint.Bounds.Width > 0 && glint.Bounds.Height > 0);
            Assert.True(glint.Bounds.Width <= wordmark.Bounds.Width + 0.5, $"{glint.Bounds} vs {wordmark.Bounds}");
            Assert.True(glint.Bounds.Height <= wordmark.Bounds.Height + 0.5, $"{glint.Bounds} vs {wordmark.Bounds}");
            // the logo's drawn size is the bitmap's shape, not a 600x340 box
            var px = ((Avalonia.Media.Imaging.Bitmap)wordmark.Source!).Size;
            Assert.Equal(px.Width / px.Height, wordmark.Bounds.Width / wordmark.Bounds.Height, 0.01);
            opening.Stop();
            w.Close();
        }

        [AvaloniaTheory]
        [InlineData("itvx", "openingWordmark")]
        [InlineData("prime", "openingWordmark")]
        [InlineData("iplayer", "openingLogo")]
        [InlineData("channel4", "openingLogo")]
        public void A_logo_fade_shows_the_wordmark_where_there_is_one(string key, string shown)
        {
            var opening = new ProviderOpening(ProviderSkins.For(Providers.ByKey(key)!), null);
            var w = new Window { Width = 1920, Height = 1080, Content = new Panel { Children = { opening } } };
            w.Show();
            opening.Play();
            Assert.Equal(OpeningStyle.LogoFade, opening.Style);
            Assert.Equal(new[] { shown }, opening.GetLogicalDescendants().OfType<Image>().Select(i => i.Name));
            opening.Stop();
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
            rig.Window.Close();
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
