using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Baird.NewUi.Adapters;
using Baird.NewUi.Model;
using Baird.NewUi.Remote;
using Baird.NewUi.Screens;
using Baird.Services;
using Baird.Services.Remote;
using Baird.Tests.Services;
using Baird.Tests.ViewModels;
using Xunit;

namespace Baird.Tests.NewUi
{
    /// <summary>The phone's Home, Guide and Settings tabs, its recent searches and what holding something offers.</summary>
    public class PhoneBrowseTests
    {
        private sealed class Link : IPhoneLink
        {
            public readonly ConcurrentQueue<string> Sent = new();
            public void Send(string json) => Sent.Enqueue(json);
            public JsonElement Last(string t, int id) =>
                Sent.Select(s => JsonDocument.Parse(s).RootElement).Last(e => e.GetProperty("t").GetString() == t && e.GetProperty("id").GetInt32() == id);
        }

        private sealed class Player : IPhonePlayer
        {
            public readonly List<HomeCard> Played = new(), Forgotten = new();
            public string? PlayingId => null;
            public Task PlayAsync(HomeCard card, ShowDetails? show = null) { Played.Add(card); return Task.CompletedTask; }
            public Task WatchAsync(Channel channel) => Task.CompletedTask;
            public void LibraryChanged() { }
            public Task<CatalogueTitle?> SeriesOfAsync(HomeCard episode) => Task.FromResult<CatalogueTitle?>(null);
            public Task ForgetAsync(HomeCard card) { Forgotten.Add(card); return Task.CompletedTask; }
        }

        private sealed record Rig(PhoneApp App, Link Link, Player Player, CatalogueTests.World World);

        private static readonly HomeCard Film = new(CardKind.Film, "alien", "Alien", "1979", null, null, null, "Jellyfin", PlayVia.Mpv, "http://jf/alien");
        private static readonly HomeCard Episode = new(CardKind.Episode, "s1e2", "Bart the Genius", "S1 E2", null, 0.4, null, "Jellyfin", PlayVia.Mpv, "http://jf/s1e2",
            TimeSpan.FromMinutes(5));

        private static Rig Build(PhoneBrowse? browse = null, NetflixSession? netflix = null)
        {
            var w = CatalogueTests.Build();
            var player = new Player();
            var rows = new List<(string, IReadOnlyList<HomeCard>)>
            {
                ("Continue watching", new[] { Episode }),
                ("Apps", new[] { Film }),
                ("Your watchlist", new[] { Film }),
                ("Discover", Array.Empty<HomeCard>()),
            };
            var now = DateTimeOffset.UtcNow;
            var guide = new GuideModel(now.AddMinutes(-30), now.AddHours(2), new[]
            {
                new GuideChannel(CatalogueTests.Channels[0], new[]
                {
                    new Programme("p1", "ch1", "News", null, null, now.AddMinutes(-15), now.AddMinutes(15)),
                    new Programme("p2", "ch1", "Weather", null, null, now.AddMinutes(15), now.AddMinutes(20)),
                }),
                new GuideChannel(CatalogueTests.Channels[1], new[] { new Programme("gap", "ch4", GuideData.NoInfoTitle, null, null, now.AddHours(-1), now.AddHours(1), NoInfo: true) }),
            });
            browse ??= new PhoneBrowse(() => Task.FromResult<IReadOnlyList<(string, IReadOnlyList<HomeCard>)>>(rows), _ => Task.FromResult(guide));
            var app = new PhoneApp(w.Search, w.Shows, new Deletion(w.Data, w.Seerr, w.Search), () => CatalogueTests.Channels, () => DateTimeOffset.UtcNow, player,
                new PhoneRefs(), null, browse, new PhoneAccounts(netflix));
            return new Rig(app, new Link(), player, w);
        }

        private static IEnumerable<string> Ids(JsonElement e) => e.GetProperty("actions").EnumerateArray().Select(a => a.GetProperty("id").GetString()!);

        [Fact]
        public async Task Netflix_sign_in_resumes_the_same_challenge_and_never_echoes_secrets()
        {
            var browser = new MockCdpBrowserService
            {
                SessionSequence = NetflixSessionTests.SignedOut,
                AuthStatusToReturn = NetflixSessionTests.VerifyPage(),
            };
            var session = new NetflixSession(browser, new NetflixCredentials("viewer@example.com", "secret"))
            {
                PollInterval = TimeSpan.FromMilliseconds(1),
                SettleDelay = TimeSpan.FromMilliseconds(1),
            };
            var model = new SettingsModel(1, _ => { });
            var rig = Build(new PhoneBrowse(Settings: () => model, OnUi: work => Task.FromResult(work())), session);
            async Task<string?> Submit(int id, string? code = null)
            {
                await rig.App.HandleAsync(rig.Link, new SignInRequest(id, "Netflix", code));
                return rig.Link.Last("signIn", id).GetProperty("status").GetString();
            }

            session.IsPlaybackActive = true;
            Assert.Equal("busy", await Submit(1));
            Assert.False(browser.LaunchCalled);
            session.IsPlaybackActive = false;
            Assert.Equal("code", await Submit(2));
            Assert.Equal("code", await Submit(3));
            await rig.App.HandleAsync(rig.Link, new SettingsRequest(4, false));
            Assert.Equal("code", rig.Link.Last("settings", 4).GetProperty("accounts").GetProperty("Netflix").GetString());
            Assert.Equal("refused", await Submit(5, "000000"));
            session.Hub.PageOwner = "Disney+";
            Assert.Equal("expired", await Submit(6, "012345"));
            Assert.Equal("000000", browser.LastSubmittedPin);
            Assert.Equal("code", await Submit(7));
            Assert.Equal(2, browser.SubmitCredentialsCalls);

            browser.AuthStatusToReturn = new AuthPageStatus(NetflixSession.BrowseUrl, "Netflix", false, false, false, 0);
            browser.SessionSequence = NetflixSessionTests.Member;
            Assert.Equal("signedIn", await Submit(8, "012345"));
            Assert.Equal("012345", browser.LastSubmittedPin);
            Assert.True(session.IsSignedIn);
            Assert.Equal("expired", await Submit(9, "999999"));
            Assert.Equal("012345", browser.LastSubmittedPin);
            Assert.DoesNotContain(rig.Link.Sent, s => s.Contains("012345") || s.Contains("secret") || s.Contains("viewer@example.com"));
            Assert.Empty(rig.Player.Played);
        }

        [Fact]
        public async Task Home_lists_the_TVs_rows_without_Apps_or_empty_rows()
        {
            var rig = Build();
            await rig.App.HandleAsync(rig.Link, new HomeRequest(1));
            var rows = rig.Link.Last("home", 1).GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("title").GetString()).ToList();
            Assert.Equal(new[] { "Continue watching", "Your watchlist" }, rows);
        }

        [Fact]
        public async Task Holding_continue_watching_offers_forget_and_the_series()
        {
            var rig = Build();
            await rig.App.HandleAsync(rig.Link, new HomeRequest(1));
            var ep = rig.Link.Last("home", 1).GetProperty("rows")[0].GetProperty("items")[0].GetProperty("ref").GetString()!;
            await rig.App.HandleAsync(rig.Link, new HoldRequest(2, ep));
            var ids = Ids(rig.Link.Last("hold", 2)).ToList();
            Assert.Contains("resume", ids);
            Assert.Contains("playstart", ids);
            Assert.Contains("series", ids);
            Assert.Contains("forget", ids);
            await rig.App.HandleAsync(rig.Link, new ActionRequest(3, ep, "forget", false, null));
            Assert.True(rig.Link.Last("done", 3).GetProperty("ok").GetBoolean());
            Assert.Single(rig.Player.Forgotten);
        }

        [Fact]
        public async Task Holding_a_watchlist_film_offers_its_page_but_not_forget()
        {
            var rig = Build();
            await rig.App.HandleAsync(rig.Link, new HomeRequest(1));
            var film = rig.Link.Last("home", 1).GetProperty("rows")[1].GetProperty("items")[0].GetProperty("ref").GetString()!;
            await rig.App.HandleAsync(rig.Link, new HoldRequest(2, film));
            var ids = Ids(rig.Link.Last("hold", 2)).ToList();
            Assert.Contains("play", ids);
            Assert.Contains("open", ids);
            Assert.DoesNotContain("forget", ids);
            await rig.App.HandleAsync(rig.Link, new ActionRequest(3, film, "forget", false, null));
            Assert.False(rig.Link.Last("done", 3).GetProperty("ok").GetBoolean());
        }

        [Fact]
        public async Task Holding_a_film_on_two_services_offers_where_to_play_it_from()
        {
            var rig = Build();
            rig.World.IPlayer.Items.Add(CatalogueTests.Item("ip-alien", "Alien", source: "BBC iPlayer", details: "1979"));
            await rig.App.HandleAsync(rig.Link, new SearchRequest(1, "alien"));
            var results = rig.Link.Last("results", 1);
            var alien = results.GetProperty("onDemand").EnumerateArray()
                .First(e => e.GetProperty("title").GetString() == "Alien" && e.GetProperty("kind").GetString() == "film")
                .GetProperty("ref").GetString()!;
            await rig.App.HandleAsync(rig.Link, new HoldRequest(2, alien));
            var hold = rig.Link.Last("hold", 2);
            var labels = hold.GetProperty("actions").EnumerateArray().Select(a => a.GetProperty("label").GetString()).ToList();
            Assert.Contains("Play from Your library", labels);
            Assert.Contains("Play from BBC iPlayer", labels);
            var from = hold.GetProperty("actions").EnumerateArray().First(a => a.GetProperty("label").GetString() == "Play from BBC iPlayer").GetProperty("id").GetString()!;
            await rig.App.HandleAsync(rig.Link, new ActionRequest(3, alien, from, false, null));
            Assert.True(rig.Link.Last("done", 3).GetProperty("ok").GetBoolean());
            Assert.Equal("ip-alien", Assert.Single(rig.Player.Played).Id);
        }

        [Fact]
        public async Task Guide_lists_now_and_next_and_a_channel_holds_its_programme_and_schedule()
        {
            var rig = Build();
            await rig.App.HandleAsync(rig.Link, new GuideRequest(1));
            var channels = rig.Link.Last("guide", 1).GetProperty("channels").EnumerateArray().ToList();
            Assert.Equal(2, channels.Count);
            Assert.Equal("News", channels[0].GetProperty("now").GetProperty("title").GetString());
            Assert.Equal("Weather", channels[0].GetProperty("next").GetProperty("title").GetString());
            Assert.True(channels[0].GetProperty("now").GetProperty("progress").GetDouble() is > 0.4 and < 0.6);
            Assert.Equal(JsonValueKind.Null, channels[1].GetProperty("now").ValueKind); // no programme information: says nothing
            var bbc = channels[0].GetProperty("ref").GetString()!;
            await rig.App.HandleAsync(rig.Link, new HoldRequest(2, bbc));
            Assert.Equal(new[] { "watch", "programme", "schedule" }, Ids(rig.Link.Last("hold", 2)));
            await rig.App.HandleAsync(rig.Link, new ScheduleRequest(3, bbc));
            var items = rig.Link.Last("schedule", 3).GetProperty("items").EnumerateArray().Select(i => i.GetProperty("title").GetString()).ToList();
            Assert.Equal(new[] { "News", "Weather" }, items);
        }

        [Fact]
        public async Task The_guide_at_a_later_time_says_what_is_on_then_with_no_progress()
        {
            var rig = Build();
            var later = DateTimeOffset.UtcNow.AddMinutes(16).ToUnixTimeSeconds(); // swiped on: the weather is on then
            await rig.App.HandleAsync(rig.Link, new GuideRequest(1, later));
            var bbc = rig.Link.Last("guide", 1).GetProperty("channels").EnumerateArray().First();
            Assert.Equal("Weather", bbc.GetProperty("now").GetProperty("title").GetString());
            Assert.False(bbc.GetProperty("now").TryGetProperty("progress", out var p) && p.ValueKind == JsonValueKind.Number); // not on yet
        }

        [Fact]
        public async Task Holding_a_channel_finds_the_programme_on_it()
        {
            var rig = Build();
            await rig.App.HandleAsync(rig.Link, new SearchRequest(1, "channel 4"));
            var results = rig.Link.Last("results", 1);
            var ch4 = results.GetProperty("live").EnumerateArray()
                .First(e => e.GetProperty("kind").GetString() == "channel").GetProperty("ref").GetString()!;
            await rig.App.HandleAsync(rig.Link, new ActionRequest(2, ch4, "programme", false, null));
            var done = rig.Link.Last("done", 2);
            Assert.True(done.GetProperty("ok").GetBoolean());
            Assert.Equal("The Simpsons", done.GetProperty("open").GetProperty("title").GetString());
            await rig.App.HandleAsync(rig.Link, new ShowRequest(3, done.GetProperty("open").GetProperty("ref").GetString()!));
            Assert.Equal("The Simpsons", rig.Link.Last("show", 3).GetProperty("title").GetString());
        }

        [Fact]
        public async Task Settings_are_the_TVs_rows_and_using_one_changes_it()
        {
            var subtitles = true;
            var rebooted = 0;
            var model = new SettingsModel(1.0, _ => { }, options: new SettingsOptions(() => subtitles, v => subtitles = v, () => true, _ => { },
                RestartDevice: () => rebooted++));
            var rig = Build(new PhoneBrowse(Settings: () => model, OnUi: work => Task.FromResult(work())));
            await rig.App.HandleAsync(rig.Link, new SettingsRequest(1, true));
            var rows = rig.Link.Last("settings", 1).GetProperty("rows").EnumerateArray().ToList();
            var subs = rows.First(r => r.GetProperty("id").GetString() == "subtitles");
            Assert.Equal("Subtitles by default", subs.GetProperty("label").GetString());
            Assert.Equal("On", subs.GetProperty("value").GetString());
            Assert.Equal("choice", subs.GetProperty("kind").GetString());

            await rig.App.HandleAsync(rig.Link, new SettingCommand(2, "subtitles", "next", false));
            Assert.False(subtitles);
            Assert.Equal("Off", rig.Link.Last("settings", 2).GetProperty("rows").EnumerateArray().First(r => r.GetProperty("id").GetString() == "subtitles")
                .GetProperty("value").GetString());

            // Restarting the device asks on the phone first.
            await rig.App.HandleAsync(rig.Link, new SettingCommand(3, "reboot", "ok", false));
            Assert.False(string.IsNullOrEmpty(rig.Link.Last("done", 3).GetProperty("confirm").GetString()));
            Assert.Equal(0, rebooted);
            await rig.App.HandleAsync(rig.Link, new SettingCommand(4, "reboot", "ok", true));
            Assert.Equal(1, rebooted);
        }

        [Fact]
        public async Task The_phone_cannot_open_the_Voice_monitor_on_the_TV()
        {
            var opened = 0;
            var model = new SettingsModel(1.0, _ => { }, options: new SettingsOptions(() => true, _ => { }, () => true, _ => { },
                VoiceMonitor: () => opened++));
            var rig = Build(new PhoneBrowse(Settings: () => model, OnUi: work => Task.FromResult(work())));

            await rig.App.HandleAsync(rig.Link, new SettingCommand(1, SettingsModel.VoiceMonitor, "ok", false));

            Assert.Equal(0, opened);
        }

        [Fact]
        public void New_messages_parse()
        {
            Assert.Equal(new HomeRequest(3), RemoteProtocol.Parse("""{"t":"home","id":3}"""));
            Assert.Equal(new GuideRequest(4), RemoteProtocol.Parse("""{"t":"guide","id":4}"""));
            Assert.Equal(new GuideRequest(4, 1767225600), RemoteProtocol.Parse("""{"t":"guide","id":4,"at":1767225600}"""));
            Assert.Equal(new ScheduleRequest(5, "abc"), RemoteProtocol.Parse("""{"t":"schedule","id":5,"ref":"abc"}"""));
            Assert.Equal(new RecentRequest(6), RemoteProtocol.Parse("""{"t":"recent","id":6}"""));
            Assert.Equal(new RememberCommand("bluey"), RemoteProtocol.Parse("""{"t":"remember","q":" bluey "}"""));
            Assert.Null(RemoteProtocol.Parse("""{"t":"remember","q":"  "}"""));
            Assert.Equal(new HoldRequest(7, "abc"), RemoteProtocol.Parse("""{"t":"hold","id":7,"ref":"abc"}"""));
            Assert.Equal(new SettingsRequest(8, true), RemoteProtocol.Parse("""{"t":"settings","id":8,"refresh":true}"""));
            Assert.Equal(new SettingCommand(9, "saver", "prev", false), RemoteProtocol.Parse("""{"t":"setting","id":9,"row":"saver","op":"prev"}"""));
            Assert.Null(RemoteProtocol.Parse("""{"t":"setting","id":9,"row":"saver","op":"sideways"}"""));
            Assert.All(new RemoteCommand[] { new HomeRequest(1), new RememberCommand("x"), new SettingCommand(1, "a", "ok", false) },
                c => Assert.True(RemoteProtocol.IsAppRequest(c)));
            Assert.False(RemoteProtocol.IsAppRequest(new KeyCommand(RemoteKey.Ok, true)));
        }
    }
}
