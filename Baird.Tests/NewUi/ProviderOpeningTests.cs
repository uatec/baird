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
        public async Task The_sound_rings_on_past_the_picture_and_stops_when_the_page_goes()
        {
            var rig = Shell();
            rig.Ctx.OpenProvider("netflix", "Netflix");
            Dispatcher.UIThread.RunJobs();
            var page = rig.Pages.Single();
            await page.Loaded;
            await Wait((int)ProviderOpening.DurationOf(OpeningStyle.NetflixN).TotalMilliseconds + 400);
            Assert.False(HasOpening(page));
            Assert.Equal(0, rig.Sounds.Stopped); // the second "dum" comes after the N has gone

            rig.Ctx.Nav.Back(); // the page is popped
            await Wait(100);
            Assert.Equal(1, rig.Sounds.Stopped);
            rig.Window.Close();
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
