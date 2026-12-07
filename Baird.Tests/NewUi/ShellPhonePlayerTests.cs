using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Baird.NewUi;
using Baird.NewUi.Adapters;
using Baird.NewUi.Core;
using Baird.NewUi.Model;
using Baird.NewUi.Playback;
using Baird.NewUi.Remote;
using Baird.Services.Remote;
using Xunit;

namespace Baird.Tests.NewUi
{
    /// <summary>The phone app on the TV: play and watch wake it first and run on the UI thread; browsing never moves it.</summary>
    public class ShellPhonePlayerTests
    {
        private sealed class Link : IPhoneLink
        {
            public readonly ConcurrentQueue<string> Sent = new();
            public void Send(string json) => Sent.Enqueue(json);
            public JsonElement Last(string t, int id) => Sent.Select(s => JsonDocument.Parse(s).RootElement)
                .Last(e => e.GetProperty("t").GetString() == t && e.GetProperty("id").GetInt32() == id);
        }

        /// <summary>A TV: a real context over a fake engine, with what happened (and whether on the "UI thread") written down.</summary>
        private sealed class Rig
        {
            public readonly List<string> Log = new();
            public readonly NewUiContext Ctx;
            public readonly PlaybackControllerTests.FakeEngine Engine = new();
            public readonly ShellPhonePlayer Player;
            public readonly CatalogueTests.World World = CatalogueTests.Build();
            public readonly PhoneApp App;
            public readonly Link Link = new();
            public bool OnUi;
            public int NavChanges;

            public Rig()
            {
                var timers = new PlaybackControllerTests.FakeTimers();
                var playback = new PlaybackController(Engine, a => a(), timers, () => timers.Now, null);
                Ctx = new NewUiContext(new Navigator(), playback, HomeDataTests.Build().Home, () => DateTimeOffset.UtcNow) { Timers = timers };
                Ctx.Nav.Changed += () => { NavChanges++; Log.Add($"nav ui={OnUi}"); };
                Ctx.LibraryChanged += () => Log.Add($"library ui={OnUi}");
                Player = new ShellPhonePlayer(Ctx, () => { Log.Add($"wake ui={OnUi}"); return true; }, run =>
                {
                    OnUi = true;
                    try { run().GetAwaiter().GetResult(); }
                    finally { OnUi = false; }
                });
                App = new PhoneApp(World.Search, World.Shows, new Deletion(World.Data, World.Seerr, World.Search), () => CatalogueTests.Channels,
                    () => DateTimeOffset.UtcNow, Player, new PhoneRefs());
            }

            public async Task<JsonElement> AskAsync(RemoteCommand request, string answer, int id)
            {
                await App.HandleAsync(Link, request);
                return Link.Last(answer, id);
            }

            public static string RefOf(JsonElement results, string title) =>
                new[] { results.GetProperty("top") }.Where(e => e.ValueKind == JsonValueKind.Object)
                    .Concat(results.GetProperty("titles").EnumerateArray())
                    .First(e => e.GetProperty("title").GetString() == title).GetProperty("ref").GetString()!;
        }

        private static HomeCard Film(string id) => new(CardKind.Film, id, "Alien", null, null, null, null, "Jellyfin", PlayVia.Mpv, $"http://stream/{id}");

        [Fact]
        public async Task Play_without_a_stream_faults_and_leaves_the_TV_alone()
        {
            var rig = new Rig();
            await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Player.PlayAsync(Film("alien") with { StreamUrl = null }));
            Assert.Null(rig.Ctx.Playback.Current);
        }

        [Fact]
        public async Task Play_wakes_then_plays_on_the_ui_thread()
        {
            var rig = new Rig();
            await rig.Player.PlayAsync(Film("alien"));
            // Wakes even though the wake "used up" the press (returned true): Play is an explicit intent.
            Assert.Equal(new[] { "wake ui=True", "nav ui=True" }, rig.Log);
            Assert.Equal("alien", rig.Ctx.Playback.Current?.ItemId);
            Assert.Equal("alien", rig.Player.PlayingId);
            Assert.Equal("http://stream/alien", Assert.Single(rig.Engine.Plays).Url);
            Assert.True(rig.Ctx.Nav.State.AtVideo);
        }

        [Fact]
        public async Task Playing_an_episode_sets_following()
        {
            var rig = new Rig();
            var results = await rig.AskAsync(new SearchRequest(1, "simpsons"), "results", 1);
            var show = await rig.AskAsync(new ShowRequest(2, Rig.RefOf(results, "The Simpsons")), "show", 2);
            var e1 = show.GetProperty("seasons")[0].GetProperty("episodes")[0].GetProperty("ref").GetString()!;
            Assert.True((await rig.AskAsync(new PlayRequest(3, e1), "done", 3)).GetProperty("ok").GetBoolean());

            Assert.Equal("s1e1", rig.Ctx.Playback.Current?.ItemId);
            // As the show page does: the show's playable episodes in order, so the end card offers the next one.
            Assert.Equal(new[] { "s1e1", "s1e2", "s2e1" }, rig.Ctx.Following.Select(c => c.Id));
            Assert.Equal("The Simpsons", rig.Ctx.FollowingShow);
            Assert.Equal("s1e2", rig.Ctx.NextEpisode()?.Id);
            Assert.True(rig.Ctx.FollowingInfo.ContainsKey("s1e2"));
        }

        [Fact]
        public async Task Watch_plays_live()
        {
            var rig = new Rig();
            await rig.Player.WatchAsync(CatalogueTests.Channels[1]);
            Assert.Equal(new[] { "wake ui=True", "nav ui=True" }, rig.Log);
            Assert.Equal("live", rig.Ctx.Playback.Current?.Kind);
            Assert.Equal("ch4", rig.Ctx.Playback.Current?.Channel?.Id);
        }

        [Fact]
        public void Library_changed_is_raised_on_the_ui_thread()
        {
            var rig = new Rig();
            rig.Player.LibraryChanged();
            Assert.Equal(new[] { "library ui=True" }, rig.Log); // no wake, no navigation
        }

        [Fact]
        public async Task Series_of_asks_the_context()
        {
            var rig = new Rig();
            var episode = Film("s1e2") with { Kind = CardKind.Episode };
            Assert.Null(await rig.Player.SeriesOfAsync(episode)); // not wired yet: no series
            var series = new CatalogueTitle("Series:simp", TitleKind.Series, "The Simpsons", null, null, null, Array.Empty<TitleSource>());
            rig.Ctx.SeriesOf = c => Task.FromResult<CatalogueTitle?>(c.Id == "s1e2" ? series : null);
            Assert.Same(series, await rig.Player.SeriesOfAsync(episode));
        }

        [Fact]
        public async Task Nothing_navigates_except_play()
        {
            var rig = new Rig();
            var results = await rig.AskAsync(new SearchRequest(1, "simpsons"), "results", 1);
            var show = await rig.AskAsync(new ShowRequest(2, Rig.RefOf(results, "The Simpsons")), "show", 2);
            Assert.True(show.GetProperty("done").GetBoolean());
            var alien = await rig.AskAsync(new SearchRequest(3, "alien"), "results", 3);
            await rig.AskAsync(new ShowRequest(4, Rig.RefOf(alien, "Alien")), "show", 4);

            // Searching and show pages: the TV doesn't move, wake, play or refresh.
            Assert.Empty(rig.Log);
            Assert.Equal(0, rig.NavChanges);
            Assert.Null(rig.Ctx.Playback.Current);
            Assert.Empty(rig.Engine.Plays);

            // Play does: that's the moment the TV goes to the video.
            await rig.AskAsync(new PlayRequest(5, Rig.RefOf(alien, "Alien")), "done", 5);
            Assert.Equal(new[] { "wake ui=True", "nav ui=True" }, rig.Log);
            Assert.Equal("alien", rig.Ctx.Playback.Current?.ItemId);
        }
    }
}
