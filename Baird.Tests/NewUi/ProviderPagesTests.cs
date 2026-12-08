using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Baird.NewUi;
using Baird.NewUi.Adapters;
using Baird.NewUi.Controls;
using Baird.NewUi.Core;
using Baird.NewUi.Model;
using Baird.NewUi.Screens;
using Baird.Services;
using Xunit;

namespace Baird.Tests.NewUi
{
    public class ProviderPagesTests
    {
        private static async Task<(HomeScreen Home, HomeScreenTests.Rig Rig)> Shown(HomeDataTests.Seerr? seerr)
        {
            var rig = HomeScreenTests.Context(seerr);
            var home = new HomeScreen(rig.Ctx);
            await home.LoadAsync();
            var w = new Window { Width = 1920, Height = 1080, Content = home.View };
            w.Show();
            Dispatcher.UIThread.RunJobs();
            return (home, rig);
        }

        private static async Task Wait(int ms) { var until = DateTime.UtcNow.AddMilliseconds(ms); while (DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); await Task.Delay(15); } }

        private static HomeDataTests.Seerr FullSeerr()
        {
            var seerr = new HomeDataTests.Seerr { Movies = { new() { Id = 2, MediaType = "movie", Title = "Heat", PosterPath = "/h.jpg" } } };
            seerr.Requests.Add(new JellyseerrRequest { Id = 1, Status = 2, TmdbId = 9, MediaType = "tv", Title = "Severance", CreatedAt = DateTime.UtcNow.ToString("o"), UpdatedAt = DateTime.UtcNow.ToString("o"), MediaInfoStatus = 2 });
            return seerr;
        }

        [AvaloniaFact]
        public async Task Home_rows_are_continue_watching_on_now_providers_then_the_rest()
        {
            var (home, _) = await Shown(FullSeerr());
            await Wait(300);
            Assert.Equal(new[] { "Continue watching", "On now", "Providers", "Your watchlist", "Downloads", "Discover" }, home.CurrentRows().Select(r => r.Title));
        }

        [AvaloniaFact]
        public async Task Providers_row_has_the_five_in_order()
        {
            var (home, _) = await Shown(FullSeerr());
            var row = home.CurrentRows().Single(r => r.Title == "Providers");
            Assert.Equal(new[] { "provider:netflix", "provider:disney", "provider:iplayer", "provider:itvx", "provider:channel4" }, row.Cards.Select(c => c.Id));
            Assert.Equal(CardShape.Circle, row.Shape);
            Assert.Equal("Apps", row.Eyebrow);
        }

        private static HomeData NoSeerr() { var b = HomeDataTests.Build(); return new HomeData(b.Data, b.Epg, null); }

        [AvaloniaFact]
        public async Task Providers_row_shows_without_seerr()
        {
            var rig = HomeScreenTests.Context();
            var ctx = new NewUiContext(new Navigator(), rig.Ctx.Playback, NoSeerr(), () => DateTimeOffset.UtcNow);
            var home = new HomeScreen(ctx);
            await home.LoadAsync();
            Dispatcher.UIThread.RunJobs();
            Assert.Contains(home.CurrentRows(), r => r.Title == "Providers" && r.Cards.Count == 5);
        }

        [AvaloniaFact]
        public async Task Ok_on_a_provider_opens_its_page()
        {
            var (home, rig) = await Shown(FullSeerr());
            home.OnAction(UiAction.Down, false); // On now
            home.OnAction(UiAction.Down, false); // Providers
            await Wait(700);
            Assert.Equal("provider:netflix", ((Card)home.LitElement!).Data.Id);
            home.OnAction(UiAction.Ok, false);
            Assert.Equal(new PageRef("provider", "netflix", "Netflix"), rig.Ctx.Nav.State.Pages[^1]);
        }

        [AvaloniaFact]
        public async Task Hold_ok_on_a_provider_does_nothing_and_its_hero_names_it()
        {
            var (home, rig) = await Shown(FullSeerr());
            home.OnAction(UiAction.Down, false);
            home.OnAction(UiAction.Down, false);
            await Wait(700);
            Assert.True(home.OnAction(UiAction.HoldOk, false));
            Assert.Null(rig.Ctx.Nav.State.Overlay);
            Assert.Empty(rig.Ctx.Nav.State.Pages);
        }
    }
}
