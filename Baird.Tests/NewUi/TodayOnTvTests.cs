using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Baird.NewUi.Adapters;
using Baird.NewUi.Controls;
using Baird.NewUi.Core;
using Baird.NewUi.Model;
using Baird.NewUi.Screens;
using Baird.ViewModels;
using Xunit;

namespace Baird.Tests.NewUi
{
    /// <summary>Home's On TV today: picked from the guide, and OK watches what's on now or finds a later one in the guide.</summary>
    public class TodayOnTvTests
    {
        private static readonly DateTimeOffset Now = new(2026, 12, 25, 18, 10, 0, TimeSpan.Zero);
        private static readonly Channel C4 = new("c4", "104", "Channel 4", "http://logo/c4", "http://tvh/c4");
        private static readonly Channel Film4 = new("f4", "855", "Film4", "http://logo/f4", "http://tvh/f4");
        private static readonly Channel R4 = new("r4", "3104", "BBC R4", null, "http://tvh/r4", IsRadio: true);

        private static GuideModel Guide() => Guide(Now);

        /// <summary>The guide around <paramref name="now"/>.</summary>
        private static GuideModel Guide(DateTimeOffset now)
        {
            Programme P(string id, string ch, string title, int fromMin, int toMin, int? year = null) =>
                new(id, ch, title, null, null, now.AddMinutes(fromMin), now.AddMinutes(toMin), ImageUrl: $"http://img/{id}", Year: year);
            return new(now.AddDays(-1), now.AddDays(2), new[]
        {
            new GuideChannel(C4, new[]
            {
                P("news", "c4", "Channel 4 News", -10, 80, 2026),          // a year and long, but the news
                P("bake", "c4", "Bake Off", 80, 140),                     // something you watch
                P("film1", "c4", "Paddington 2", 140, 260, 2017),         // a film, later
                P("short", "c4", "Short Thing", 260, 290, 2020),          // too short for a film
            }),
            new GuideChannel(Film4, new[]
            {
                P("gone", "f4", "Heat", -200, -20, 1995),                // over
                P("film2", "f4", "Alien", -20, 100, 1979),               // a film, on now
                P("film3", "f4", "Paddington 2", 400, 520, 2017),        // shown earlier on Channel 4: once only
                P("far", "f4", "Jaws", 800, 930, 1975),                  // beyond today
            }),
            new GuideChannel(R4, new[] { P("play", "r4", "Afternoon Play", -10, 50, 2026) }), // radio: never
        });
        }

        [Fact]
        public void What_you_watch_comes_first_then_films_each_once_on_now_first()
        {
            var cards = HomeData.TodayOnTv(Guide(), new HashSet<string> { SearchRelevance.Normalize("Bake Off") }, Now);
            Assert.Equal(new[] { "Bake Off", "Alien", "Paddington 2" }, cards.Select(c => c.Label));
            Assert.Equal(new[] { "c4", "f4", "c4" }, cards.Select(c => c.Channel!.Id));
            Assert.Equal("Film4 · on now", cards[1].Sublabel);
            Assert.Equal("live", cards[1].Badge);
            Assert.Equal("http://img/film2", cards[1].ImageUrl); // the programme's picture, not the logo
        }

        [AvaloniaFact]
        public async Task Ok_watches_one_on_now_and_finds_a_later_one_in_the_guide()
        {
            var rig = HomeScreenTests.Context();
            var shown = new List<(string, DateTimeOffset)>();
            rig.Ctx.OpenGuide = (id, at) => shown.Add((id, at));
            rig.Ctx.LoadGuide = now => Task.FromResult(Guide(now));
            var home = new HomeScreen(rig.Ctx); // loads itself
            var w = new Window { Width = 1920, Height = 1080, Content = home.View };
            w.Show();
            for (var i = 0; i < 100 && !home.CurrentRows().Any(r => r.Title == HomeData.TodayRow); i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(20); }
            var rows = home.CurrentRows();
            var at = rows.FindIndex(r => r.Title == HomeData.TodayRow);
            Assert.True(at >= 0, string.Join(",", rows.Select(r => $"{r.Title}:{r.Cards.Count}")));
            Assert.Equal(rows.FindIndex(r => r.Title == "On now") + 1, at); // just after On now
            for (var i = 0; i < at; i++) home.OnAction(UiAction.Down, false);
            Dispatcher.UIThread.RunJobs();

            var cards = rows[at].Cards;
            var onNow = cards.Select((c, k) => (c, k)).First(x => x.c.Programme!.IsOnAt(rig.Ctx.Now()));
            var later = cards.Select((c, k) => (c, k)).First(x => x.c.Programme!.Start > rig.Ctx.Now());
            Go(home, onNow.k);
            home.OnAction(UiAction.Ok, false);
            Assert.Equal(onNow.c.Channel!.Id, rig.Ctx.Playback.Current?.Channel?.Id);

            rig.Ctx.Nav.Stop();
            Dispatcher.UIThread.RunJobs();
            Go(home, later.k);
            home.OnAction(UiAction.Ok, false);
            Assert.Equal((later.c.Channel!.Id, later.c.Programme!.Start), Assert.Single(shown));
        }

        private static void Go(HomeScreen home, int col)
        {
            for (var i = 0; i < 25; i++) home.OnAction(UiAction.Left, false);
            for (var i = 0; i < col; i++) home.OnAction(UiAction.Right, false);
            Dispatcher.UIThread.RunJobs();
        }
    }
}
