using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Baird.NewUi.Adapters;
using Baird.NewUi.Model;
using Baird.NewUi.Screens;
using Baird.Services;
using Xunit;

namespace Baird.Tests.NewUi
{
    /// <summary>On TV today from Radio Times' picks: its API read defensively, its channels matched to ours, and its picks shown as the guide's programmes.</summary>
    public class RadioTimesPicksTests
    {
        private static readonly DateTimeOffset Now = new(2026, 12, 25, 18, 10, 0, TimeSpan.Zero);
        private static readonly Channel One = new("one", "101", "BBC One", "http://logo/one", "http://tvh/one");
        private static readonly Channel C4 = new("c4", "104", "Channel 4", "http://logo/c4", "http://tvh/c4");
        private static readonly Channel Five = new("five", "105", "Channel 5", "http://logo/5", "http://tvh/5");
        private static readonly Channel R4 = new("r4", "3104", "BBC R4", null, "http://tvh/r4", IsRadio: true);

        // ------------------------------------------------------------------ the API's answers (as seen 2026-12-25, trimmed)

        private const string Recommended = """["b-strictly","b-bake","b-film","b-elsewhere","b-tomorrow"]""";

        private const string Channels = """
            [{"id":"htpp","title":"BBC One London","media":"video","channelGroup":"main","scheduleUrl":"/api/broadcast/broadcast/channels/htpp/schedule"},
             {"id":"hthg","title":"Channel 4","media":"video","channelGroup":"main"},
             {"id":"hthk","title":"5","media":"video","channelGroup":"main"},
             {"id":"htxx","title":"Sky Atlantic","media":"video","channelGroup":"main"},
             {"id":"hthn","title":"5 HD","media":"video","channelGroup":null},
             {"title":"No id","channelGroup":"main"}, 42]
            """;

        private static string Item(string id, string title, string start, string end) =>
            $$"""{"id":"{{id}}","type":"episode","title":"{{title}}","dataUrl":"/api/broadcast/broadcast/details/{{id}}","start":"{{start}}","end":"{{end}}","duration":3600}""";

        private static readonly Dictionary<string, string> Schedules = new()
        {
            ["htpp"] = "[" + string.Join(",",
                Item("b-news", "BBC News", "2026-12-25T17:00:00Z", "2026-12-25T17:20:00Z"),
                Item("b-strictly", "Strictly Come Dancing Christmas Special", "2026-12-25T17:20:00Z", "2026-12-25T18:40:00Z"),
                Item("b-strictly", "Strictly Come Dancing Christmas Special", "2026-12-26T01:15:00Z", "2026-12-26T02:35:00Z"),
                """{"type":"offAir","title":"Channel Off Air","start":null,"end":null}""") + "]",
            ["hthg"] = "[" + string.Join(",",
                Item("b-bake", "The Great Christmas Bake Off 2026", "2026-12-25T20:10:00Z", "2026-12-25T21:25:00Z"),
                Item("b-bake", "The Great Christmas Bake Off 2026", "2026-12-26T04:35:00Z", "2026-12-26T05:50:00Z")) + "]",
            ["hthk"] = "[" + Item("b-film", "Paddington 2", "2026-12-25T21:00:00Z", "2026-12-25T23:00:00Z") + "]",
        };

        private static string Details(string id) => id == "b-film"
            ? """{"image":{"url":"https://img.rt/film.jpg","width":1024,"height":576},"description":"A bear.","labels":["Film"]}"""
            : $$"""{"image":{"url":"https://img.rt/{{id}}.jpg"},"description":"About {{id}}."}""";

        /// <summary>The API as a fake: the answers above, and what was asked.</summary>
        private sealed class FakeRt
        {
            public readonly List<string> Asked = new();
            public bool Down;
            public Task<string> Get(string path, CancellationToken ct)
            {
                lock (Asked) Asked.Add(path);
                if (Down) throw new System.Net.Http.HttpRequestException("502 Bad Gateway");
                if (path == "/api/broadcast/posts/show/recommended") return Task.FromResult(Recommended);
                if (path == "/api/broadcast/broadcast/channels/video") return Task.FromResult(Channels);
                if (path.StartsWith("/api/broadcast/broadcast/channels/", StringComparison.Ordinal))
                {
                    var id = path.Split('/')[5];
                    Assert.Contains("from=2026-12-25T06%3A00%3A00Z&to=2026-12-26T06%3A00%3A00Z", path); // the TV day
                    return Schedules.TryGetValue(id, out var s) ? Task.FromResult(s) : throw new InvalidOperationException($"not ours: {id}");
                }
                if (path.StartsWith("/api/broadcast/broadcast/details/", StringComparison.Ordinal)) return Task.FromResult(Details(path.Split('/').Last()));
                throw new InvalidOperationException(path);
            }
        }

        // ------------------------------------------------------------------ reading the API

        [Fact]
        public void Main_channels_only_and_nothing_odd()
        {
            var chs = RadioTimesPicks.ParseChannels(Channels);
            Assert.Equal(new[] { "BBC One London", "Channel 4", "5", "Sky Atlantic" }, chs.Select(c => c.Title));
            Assert.Equal("htpp", chs[0].Id);
        }

        [Fact]
        public void A_schedule_skips_off_air()
        {
            var s = RadioTimesPicks.ParseSchedule(Schedules["htpp"]);
            Assert.Equal(new[] { "b-news", "b-strictly", "b-strictly" }, s.Select(x => x.Id));
            Assert.Equal(new DateTimeOffset(2026, 12, 25, 17, 20, 0, TimeSpan.Zero), s[1].Start);
            Assert.Empty(RadioTimesPicks.ParseSchedule("""[{"type":"offAir","title":"Channel Off Air","start":null,"end":null}]"""));
            Assert.Empty(RadioTimesPicks.ParseSchedule("""{"error":"x"}"""));
        }

        [Fact]
        public void Details_give_a_picture_and_description()
        {
            Assert.Equal(("https://img.rt/film.jpg", "A bear."), RadioTimesPicks.ParseDetails(Details("b-film")));
            Assert.Equal((null, null), RadioTimesPicks.ParseDetails("""{"image":null,"description":""}"""));
            Assert.Equal(new[] { "a", "b" }, RadioTimesPicks.ParseRecommended("""["a",1,"b",""]"""));
        }

        [Theory]
        [InlineData("2026-12-25T18:10:00+00:00", "2026-12-25T06:00:00+00:00")]
        [InlineData("2026-12-26T02:00:00+00:00", "2026-12-25T06:00:00+00:00")] // after midnight: still the 25th's TV day
        [InlineData("2026-06-01T06:00:00+01:00", "2026-06-01T06:00:00+01:00")]
        public void The_tv_day_runs_six_to_six(string now, string start) =>
            Assert.Equal(DateTimeOffset.Parse(start), RadioTimesPicks.DayStart(DateTimeOffset.Parse(now)));

        // ------------------------------------------------------------------ channels

        private static IReadOnlyList<Channel> PiChannels() =>
            TvHeadendService.Distinct(RadioTimesFixtures.PiChannels.Select((c, i) => new TvHeadendEntry { Uuid = $"u{i}", Name = c.Name, Number = c.Number, Icon = "", IconPublicUrl = "" }))
                .Select(e => new Channel(e.Uuid, e.Number.ToString(), e.Name, null, "http://tvh/" + e.Uuid))
                .ToList();

        [Fact]
        public void Radio_times_channels_match_the_pis()
        {
            var ours = PiChannels();
            var map = RadioTimesPicks.MatchChannels(RadioTimesFixtures.RtMainChannels, ours);
            string? Of(string rt) => map.TryGetValue(rt, out var c) ? c.Name : null;
            Assert.Equal("BBC One", Of("BBC One London"));       // region dropped
            Assert.Equal("BBC Two", Of("BBC Two England"));
            Assert.Equal("ITV1 London", Of("ITV1 London"));
            Assert.Equal("Channel 5", Of("5"));
            Assert.Equal("BBCThree", Of("BBC Three"));
            Assert.Equal("More 4", Of("More4"));
            Assert.Equal("5 USA", Of("5USA"));
            Assert.Equal("U&Dave", Of("U&Dave"));
            Assert.Equal("GREAT! tv", Of("Great! TV"));
            Assert.Equal("Blaze", Of("Blaze (Freeview)"));
            Assert.Equal("BBC News Channel", Of("BBC News"));
            Assert.Equal("Film4", Of("Film4"));
            Assert.Null(Of("Sky Atlantic"));                    // not on Freesat
            Assert.Null(Of("Sky Sports Main Event"));
            var unmatched = RadioTimesFixtures.RtMainChannels.Where(t => !map.ContainsKey(t)).ToList();
            Assert.Equal(55, map.Count); // of 106: the other 51 aren't on the Pi (Sky, TNT, Discovery, pay kids' channels, Comedy Central, That's TV, U&Gold, U&Alibi, MTV)
            Assert.All(unmatched, t => Assert.DoesNotContain(t, new[] { "Channel 4", "BBC Four", "ITV2", "E4", "Film4", "Sky Arts", "Talking Pictures TV" }));
        }

        [Fact]
        public void Radio_never_matches()
        {
            var map = RadioTimesPicks.MatchChannels(new[] { "BBC R4" }, new[] { R4 });
            Assert.Empty(map);
        }

        // ------------------------------------------------------------------ fetching

        [Fact]
        public async Task Picks_come_from_our_channels_only_and_are_kept_for_a_while()
        {
            var rt = new FakeRt();
            var picks = new RadioTimesPicks(rt.Get);
            var got = await picks.PicksAsync(new[] { One, C4, Five, R4 }, Now);
            Assert.Equal(new[] { "b-strictly", "b-bake", "b-film", "b-strictly", "b-bake" }, got.Select(p => p.Id));
            Assert.Equal("BBC One London", got[0].ChannelTitle);
            Assert.Equal("https://img.rt/film.jpg", got[2].ImageUrl);
            Assert.Equal("A bear.", got[2].Description);
            Assert.DoesNotContain(rt.Asked, a => a.Contains("htxx"));               // Sky Atlantic isn't ours: never fetched
            Assert.Equal(3, rt.Asked.Count(a => a.Contains("/details/")));          // each programme once
            var asked = rt.Asked.Count;
            await picks.PicksAsync(new[] { One, C4, Five }, Now.AddHours(1));
            Assert.Equal(asked, rt.Asked.Count);                                   // fresh: not asked again
            await picks.PicksAsync(new[] { One, C4, Five }, Now + RadioTimesPicks.Fresh);
            Assert.True(rt.Asked.Count > asked);                                   // stale: asked again
        }

        [Fact]
        public async Task The_day_is_kept_on_disk()
        {
            var path = Path.Combine(Path.GetTempPath(), $"rt-{Guid.NewGuid():N}.json");
            try
            {
                await new RadioTimesPicks(new FakeRt().Get, path).PicksAsync(new[] { One, C4, Five }, Now);
                var rt = new FakeRt { Down = true };
                var got = await new RadioTimesPicks(rt.Get, path).PicksAsync(new[] { One, C4, Five }, Now.AddMinutes(30));
                Assert.Equal(5, got.Count);
                Assert.Empty(rt.Asked); // read from disk, not fetched
                var tomorrow = await new RadioTimesPicks(rt.Get, path).PicksAsync(new[] { One, C4, Five }, Now.AddDays(1));
                Assert.Empty(tomorrow); // yesterday's picks aren't today's
            }
            finally { File.Delete(path); }
        }

        [Fact]
        public async Task A_failure_answers_nothing_and_waits_before_trying_again()
        {
            var rt = new FakeRt { Down = true };
            var picks = new RadioTimesPicks(rt.Get);
            Assert.Empty(await picks.PicksAsync(new[] { One, C4 }, Now));
            var asked = rt.Asked.Count;
            Assert.Empty(await picks.PicksAsync(new[] { One, C4 }, Now.AddMinutes(1)));
            Assert.Equal(asked, rt.Asked.Count);
            rt.Down = false;
            Assert.NotEmpty(await picks.PicksAsync(new[] { One, C4 }, Now + RadioTimesPicks.RetryAfter));
        }

        [Fact]
        public async Task Garbage_answers_nothing()
        {
            var picks = new RadioTimesPicks((p, _) => Task.FromResult(p.Contains("recommended") ? "<html>Are you a robot?</html>" : "[]"));
            Assert.Empty(await picks.PicksAsync(new[] { One }, Now));
        }

        // ------------------------------------------------------------------ the row

        /// <summary>The guide around <paramref name="at"/>: Strictly on BBC One (on now), Bake Off on Channel 4 later (two minutes off Radio
        /// Times' time), and a film on 5 the guide's own picks would choose.</summary>
        private static GuideModel Guide(DateTimeOffset? at = null)
        {
            var now = at ?? Now;
            Programme P(string id, string ch, string title, int fromMin, int toMin, string? image = null, int? year = null) =>
                new(id, ch, title, null, null, now.AddMinutes(fromMin), now.AddMinutes(toMin), ImageUrl: image, Year: year);
            return new(now.AddDays(-1), now.AddDays(2), new[]
            {
                new GuideChannel(One, new[] { P("e1", "one", "Strictly Come Dancing", -50, 30, "http://epg/strictly"), P("e2", "one", "News", 30, 60) }),
                new GuideChannel(C4, new[] { P("e3", "c4", "The Great Christmas Bake Off", 122, 195) }),
                new GuideChannel(Five, new[] { P("e4", "five", "Jaws", -10, 120, year: 1975) }),
            });
        }

        private static IReadOnlyList<RtPick> Picks(DateTimeOffset? at = null)
        {
            var now = at ?? Now;
            RtPick R(string id, string ch, string title, int fromMin, int toMin, string? image = null, string? text = null) =>
                new(id, ch, title, now.AddMinutes(fromMin), now.AddMinutes(toMin), image, text);
            return new[]
            {
                R("b-over", "BBC One London", "Over", -200, -100),
                R("b-strictly", "BBC One London", "Strictly", -50, 30, "https://img.rt/s.jpg", "Dancing."),
                R("b-bake", "Channel 4", "Bake Off", 120, 195, "https://img.rt/b.jpg", "Cakes."),
                R("b-film", "5", "Paddington 2", 170, 290, "https://img.rt/p.jpg", "A bear."),
                R("b-bake", "Channel 4", "Bake Off", 625, 700),           // a repeat: once only
                R("b-late", "Channel 4", "Tomorrow", 12 * 60 + 5, 13 * 60), // after the TV day
                R("b-sky", "Sky Atlantic", "Not ours", 60, 120),
            };
        }

        [Fact]
        public void Picks_show_as_the_guides_programmes_on_now_first()
        {
            var cards = HomeData.TodayPicks(Guide(), Picks(), Now);
            Assert.Equal(new[] { "Strictly Come Dancing", "The Great Christmas Bake Off", "Paddington 2" }, cards.Select(c => c.Label));
            Assert.Equal(new[] { "e1", "e3", "rt:b-film" }, cards.Select(c => c.Programme!.Id)); // the guide's own where it has one
            Assert.Equal("BBC One · on now", cards[0].Sublabel);
            Assert.Equal("http://epg/strictly", cards[0].ImageUrl);           // the guide's picture first
            Assert.Equal("https://img.rt/b.jpg", cards[1].ImageUrl);          // Radio Times' where the guide has none
            Assert.Equal("Cakes.", cards[1].Synopsis);
            Assert.Equal("five", cards[2].Channel!.Id);
            Assert.Equal(Now.AddMinutes(170), cards[2].Programme!.Start);
        }

        [Fact]
        public void A_repeat_shows_when_the_first_showing_is_over()
        {
            var cards = HomeData.TodayPicks(Guide(), Picks(), Now.AddMinutes(200));
            Assert.Contains(cards, c => c.Label == "Bake Off" && c.Programme!.Start == Now.AddMinutes(625));
        }

        [Fact]
        public void No_picks_on_our_channels_is_no_row() =>
            Assert.Empty(HomeData.TodayPicks(Guide(), new[] { new RtPick("x", "Sky Atlantic", "X", Now, Now.AddHours(1)) }, Now));

        [AvaloniaFact]
        public async Task Home_shows_the_picks_and_falls_back_to_the_guide()
        {
            async Task<List<string>> TodayWith(bool radioTimes)
            {
                var rig = HomeScreenTests.Context();
                rig.Ctx.LoadGuide = now => Task.FromResult(Guide(now));
                // On now only: what's later may be past the TV day's end, depending on when this runs.
                rig.Ctx.EditorsPicks = (_, now) => Task.FromResult<IReadOnlyList<RtPick>>(radioTimes ? Picks(now).Where(p => p.Start <= now).ToList() : Array.Empty<RtPick>());
                var home = new HomeScreen(rig.Ctx);
                var w = new Window { Width = 1920, Height = 1080, Content = home.View };
                w.Show();
                for (var i = 0; i < 100 && !home.CurrentRows().Any(r => r.Title == HomeData.TodayRow); i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(20); }
                var row = home.CurrentRows().FirstOrDefault(r => r.Title == HomeData.TodayRow);
                w.Close();
                return row.Cards?.Select(c => c.Label).ToList() ?? new List<string>();
            }
            Assert.Equal(new[] { "Strictly Come Dancing" }, await TodayWith(radioTimes: true));
            Assert.Equal(new[] { "Jaws" }, await TodayWith(radioTimes: false)); // Radio Times has nothing: the guide's own picks
        }
    }
}
