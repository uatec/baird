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
            public void Play(string path) => Played.Add(path);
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

            Assert.True(page.OnAction(UiAction.Ok, false));
            Assert.Single(rig.Ctx.Nav.State.Pages); // OK opened nothing
            await Wait(400);
            Assert.False(HasOpening(page));

            Assert.True(page.OnAction(UiAction.Ok, false)); // now it's the page's: the lit card opens
            Assert.Equal("show", rig.Ctx.Nav.State.Pages[^1].Name);
            rig.Window.Close();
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
            player.Play("/nonexistent/tadum.wav"); // doesn't throw
        }
    }
}
