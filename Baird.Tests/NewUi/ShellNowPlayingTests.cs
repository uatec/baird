using System;
using System.Collections.Generic;
using System.Linq;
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
    /// <summary>The phone's Now playing over the real TV: what it reads is taken on the UI thread, and its buttons do what the TV's do.</summary>
    public class ShellNowPlayingTests
    {
        /// <summary>A TV: a real context over a fake engine.</summary>
        private sealed class Rig
        {
            public readonly NewUiContext Ctx;
            public readonly PlaybackControllerTests.FakeEngine Engine = new();
            public readonly PlaybackControllerTests.FakeTimers Timers = new();
            public readonly HomeData Home;
            public readonly Baird.Tests.Mocks.MockEpgService Epg;
            public int Changes;
            public readonly ShellNowPlaying Source;
            public bool CanCycleAudio = true;
            public GuideModel? Guide;

            public Rig()
            {
                var playback = new PlaybackController(Engine, a => a(), Timers, () => Timers.Now, null);
                var built = HomeDataTests.Build();
                (Home, Epg) = (built.Home, built.Epg);
                Ctx = new NewUiContext(new Navigator(), playback, Home, () => DateTimeOffset.UtcNow) { Timers = Timers };
                Source = new ShellNowPlaying(Ctx, () => CanCycleAudio, () => Guide);
                Source.Changed += () => Changes++;
            }
        }

        private static readonly CatalogueTitle Simpsons = new("Series:simp", TitleKind.Series, "The Simpsons", null, null, null,
            new[] { new TitleSource("Jellyfin", "simp", PlayVia.None) });

        private static Episode Ep(int n) => new(1, n, $"{n}. Episode {n}", null, null, EpisodeState.Available,
            new TitleSource("Jellyfin", $"s1e{n}", PlayVia.Mpv, $"http://stream/s1e{n}"));

        private static readonly ShowDetails Show = new(Simpsons, new[] { new Season(1, "Season 1", SeasonState.Available, "Jellyfin", new[] { Ep(1), Ep(2) }) });

        /// <summary>An episode's card as its show page plays it (with its show and code, which the TV's own card rewrites).</summary>
        private static HomeCard Episode(int n) => ShowActions.EpisodeCard(Show, Show.Seasons[0].Episodes[n - 1]) with { Show = "The Simpsons", Code = $"S1 E{n}" };

        private static HomeCard Film(string id) => new(CardKind.Film, id, "Alien", null, null, null, null, "Jellyfin", PlayVia.Mpv, $"http://stream/{id}");

        [Fact]
        public void Nothing_playing_is_no_snapshot()
        {
            var rig = new Rig();
            Assert.Null(rig.Source.Snapshot);
            rig.Source.Capture();
            Assert.Null(rig.Source.Snapshot);
        }

        [Fact]
        public void What_plays_is_the_card_as_played_taken_when_it_starts()
        {
            var rig = new Rig();
            var card = Episode(1);
            rig.Ctx.PlayItem(card);
            // Taken by itself as it starts (no push needed), as the card was played: the TV's own card is headed by the show instead.
            var s = rig.Source.Snapshot!;
            Assert.Equal("vod", s.Kind);
            Assert.Same(card, s.Current);
            Assert.NotEqual(card.Label, rig.Ctx.NowPlaying!.Label);

            rig.Ctx.StopPlaying();
            Assert.Null(rig.Source.Snapshot);
        }

        [Fact]
        public void Reading_is_a_snapshot_until_taken_again()
        {
            var rig = new Rig();
            rig.Ctx.PlayItem(Film("alien"));
            rig.Engine.Loaded();
            rig.Engine.Duration(3600);
            rig.Engine.TimePositionSeconds = 600;
            rig.Source.Capture();
            var first = rig.Source.Snapshot!;
            Assert.Equal(TimeSpan.FromMinutes(50), first.Remaining);
            Assert.True(first.SubtitlesOn);

            // Reading (from any thread) never looks at the player: only taking it again on the UI thread does.
            rig.Engine.TimePositionSeconds = 1200;
            Assert.Same(first, rig.Source.Snapshot);
            Assert.Same(first, Task.Run(() => rig.Source.Snapshot).Result);
            rig.Source.Capture();
            Assert.Equal(TimeSpan.FromMinutes(40), rig.Source.Snapshot!.Remaining);
        }

        [Fact]
        public void The_show_is_held_only_while_it_holds_what_plays()
        {
            var rig = new Rig();
            rig.Ctx.Follow(Show, "The Simpsons");
            rig.Ctx.PlayItem(Episode(2));
            var s = rig.Source.Snapshot!;
            Assert.Same(Show, s.Show);
            Assert.Equal(new[] { "s1e1", "s1e2" }, s.Following.Select(c => c.Id));

            rig.Ctx.PlayItem(Film("alien")); // Following stays the show's, but the film isn't on its page
            Assert.Null(rig.Source.Snapshot!.Show);
        }

        [Fact]
        public void Audio_is_offered_as_the_engine_can_and_remembers_the_track_chosen()
        {
            var rig = new Rig();
            var tracks = new Queue<string?>(new[] { "English", null });
            rig.Ctx.CycleAudio = () => tracks.Dequeue();
            rig.Ctx.PlayItem(Film("alien"));
            Assert.True(rig.Source.Snapshot!.CanCycleAudio);
            Assert.Null(rig.Source.Snapshot!.AudioLabel);

            // Changing track raises nothing on the TV: the label is taken at once.
            Assert.Equal("English", rig.Source.Controls.CycleAudio());
            Assert.Equal("English", rig.Source.Snapshot!.AudioLabel);
            Assert.Null(rig.Source.Controls.CycleAudio()); // one track: the label stays
            Assert.Equal("English", rig.Source.Snapshot!.AudioLabel);

            // Something else plays: its track isn't known yet; a browser service can't change it.
            rig.CanCycleAudio = false;
            rig.Ctx.PlayItem(Film("other"));
            Assert.Null(rig.Source.Snapshot!.AudioLabel);
            Assert.False(rig.Source.Snapshot!.CanCycleAudio);
        }

        [Fact]
        public void A_track_chosen_on_the_tv_is_taken_too()
        {
            var rig = new Rig();
            rig.Ctx.CycleAudio = () => "French";
            rig.Ctx.PlayItem(Film("alien"));
            var before = rig.Changes;
            // The info bar's Audio button and the hold-OK menu call the context's CycleAudio themselves.
            Assert.Equal("French", rig.Ctx.CycleAudio());
            Assert.Equal("French", rig.Ctx.AudioLabel);
            Assert.Equal("French", rig.Source.Snapshot!.AudioLabel);
            Assert.Equal(before + 1, rig.Changes); // the phones are told at once: nothing else changed on the TV
        }

        [Fact]
        public void Starting_or_tuning_tells_the_phones_what_now_plays()
        {
            // Playback's own change comes before the TV has named what started: the phones are told again once it has.
            var rig = new Rig();
            var told = new List<string?>();
            rig.Source.Changed += () => told.Add(rig.Source.Snapshot?.Current.Id);
            var card = Episode(1);
            rig.Ctx.PlayItem(card);
            Assert.Equal(card.Id, told.LastOrDefault());

            var channel = CatalogueTests.Channels[1];
            rig.Ctx.PlayLive(channel);
            Assert.Equal(channel.Id, told.LastOrDefault());
        }

        [Fact]
        public void Up_next_on_the_tv_says_a_videos_age_not_a_season()
        {
            // A YouTube channel's videos have no seasons to speak of: the TV's Up next card says how old the next one is.
            var rig = new Rig();
            var now = DateTimeOffset.UtcNow;
            var videos = new[] { 1, 3 }.Select(n => new Episode(1, n, $"Video {n}", null, null, EpisodeState.Available,
                new TitleSource("YouTube", $"yt{n}", PlayVia.Mpv, $"http://yt/{n}", Duration: TimeSpan.FromMinutes(12)), Published: now.AddDays(-n).AddHours(-1))).ToArray();
            var title = new CatalogueTitle("Series:tomscott", TitleKind.Series, "Tom Scott", null, null, null, new[] { new TitleSource("YouTube", "tomscott", PlayVia.None) });
            rig.Ctx.Follow(new ShowDetails(title, new[] { new Season(1, "All videos", SeasonState.Available, "YouTube", videos) }), "Tom Scott");
            Assert.Equal(("Video 3", "3 days ago · 12 min"), rig.Ctx.FollowingInfo["yt3"]);

            rig.Ctx.Follow(Show, "The Simpsons"); // a series' episode is still told by its season
            Assert.Equal(("Episode 2", "Season 1, episode 2"), rig.Ctx.FollowingInfo["s1e2"]);
        }

        [Fact]
        public async Task Up_next_found_after_starting_is_taken_at_once()
        {
            var rig = new Rig();
            var found = new TaskCompletionSource<(IReadOnlyList<HomeCard> Episodes, string Show)?>();
            rig.Ctx.FindFollowing = _ => found.Task;
            rig.Ctx.PlayItem(Episode(1)); // from Home: its show's episodes are looked for
            Assert.Empty(rig.Source.Snapshot!.Following);
            var before = rig.Changes;
            found.SetResult((new[] { Episode(1), Episode(2) }, "The Simpsons"));
            await Task.Yield();
            Assert.Equal(new[] { "s1e1", "s1e2" }, rig.Source.Snapshot!.Following.Select(c => c.Id));
            Assert.True(rig.Changes > before);
        }

        [Fact]
        public void Next_on_the_channel_comes_from_the_guide_already_held_for_whats_on()
        {
            var rig = new Rig();
            var now = DateTimeOffset.UtcNow;
            Baird.Models.EpgProgram P(string id, string title, int from, int to) => new()
            {
                Id = id,
                ChannelId = "ch4",
                Title = title,
                StartUnix = now.AddMinutes(from).ToUnixTimeSeconds(),
                StopUnix = now.AddMinutes(to).ToUnixTimeSeconds(),
            };
            // What the TV learnt asking what's on now (TvHeadend's schedule for the channel), with no guide opened.
            rig.Epg.MockSchedules["ch4"] = new() { P("a", "Countdown", -5, 10), P("b", "Hollyoaks", 10, 40), P("c", "News", 40, 60) };
            rig.Ctx.PlayLive(CatalogueTests.Channels[1]);
            rig.Ctx.Programme = HomeData.Map(rig.Epg.MockSchedules["ch4"][0]);
            rig.Source.Capture();
            Assert.Equal(new[] { "Hollyoaks", "News" }, rig.Source.Snapshot!.NextOnChannel.Select(p => p.Title));

            rig.Epg.MockSchedules.Remove("ch4"); // nothing held: nothing listed
            rig.Ctx.Programme = null;
            rig.Source.Capture();
            Assert.Empty(rig.Source.Snapshot!.NextOnChannel);
        }

        [Fact]
        public void Live_lists_follow_what_the_tv_learnt_since_the_guide_was_loaded()
        {
            var rig = new Rig();
            var now = DateTimeOffset.UtcNow;
            var (ch1, ch4) = (CatalogueTests.Channels[0], CatalogueTests.Channels[1]);
            Baird.Models.EpgProgram P(string ch, string id, string title, int from, int to) => new()
            {
                Id = id,
                ChannelId = ch,
                Title = title,
                StartUnix = now.AddMinutes(from).ToUnixTimeSeconds(),
                StopUnix = now.AddMinutes(to).ToUnixTimeSeconds(),
            };
            // The guide was loaded before the match overran (and before Channel 4's schedule came in at all).
            rig.Guide = new GuideModel(now.AddHours(-1), now.AddHours(2), new[]
            {
                new GuideChannel(ch1, new[] { new Programme("g1", "ch1", "Football", null, null, now.AddMinutes(-80), now.AddMinutes(-5)), new Programme("g2", "ch1", "News", null, null, now.AddMinutes(-5), now.AddMinutes(25)) }),
                new GuideChannel(ch4, new[] { new Programme("g3", "ch4", GuideData.NoInfoTitle, null, null, now.AddHours(-1), now.AddHours(2), NoInfo: true) }),
            });
            // Since then the TV has asked what's on (Home's On now, tuning): the schedules it holds now.
            rig.Epg.MockSchedules["ch1"] = new() { P("ch1", "f", "Football (extra time)", -80, 10), P("ch1", "n", "News", 10, 40) };
            rig.Epg.MockSchedules["ch4"] = new() { P("ch4", "a", "Countdown", -5, 10), P("ch4", "b", "Hollyoaks", 10, 40) };
            rig.Ctx.PlayLive(ch4);
            rig.Ctx.Programme = HomeData.Map(rig.Epg.MockSchedules["ch4"][0]);
            rig.Source.Capture();
            var s = rig.Source.Snapshot!;
            Assert.Equal(new[] { "Hollyoaks" }, s.NextOnChannel.Select(p => p.Title));     // not nothing, from a guide with no information
            var (channel, programme) = Assert.Single(s.OnNowElsewhere);
            Assert.Equal(("ch1", "Football (extra time)"), (channel.Id, programme.Title)); // not the News the old guide expected
        }

        [Fact]
        public void Live_lists_come_from_the_schedules_the_guide_service_holds()
        {
            var rig = new Rig();
            var now = DateTimeOffset.UtcNow;
            var (ch1, ch4) = (CatalogueTests.Channels[0], CatalogueTests.Channels[1]);
            Baird.Models.EpgProgram P(string ch, string id, string title, int from, int to) => new()
            {
                Id = id,
                ChannelId = ch,
                Title = title,
                StartUnix = now.AddMinutes(from).ToUnixTimeSeconds(),
                StopUnix = now.AddMinutes(to).ToUnixTimeSeconds(),
            };
            var held1 = rig.Epg.MockSchedules["ch1"];
            rig.Epg.MockSchedules.Remove("ch1"); // nothing held for BBC One yet
            rig.Epg.MockSchedules["ch4"] = new() { P("ch4", "a", "Countdown", -5, 10), P("ch4", "b", "Hollyoaks", 10, 40) };
            rig.Ctx.PlayLive(ch4);
            rig.Ctx.Programme = HomeData.Map(rig.Epg.MockSchedules["ch4"][0]);
            rig.Source.Capture();
            var bare = rig.Source.Snapshot!;
            Assert.Equal(("live", "ch4"), (bare.Kind, bare.Current.Channel!.Id));
            Assert.Equal(new[] { "Hollyoaks" }, bare.NextOnChannel.Select(p => p.Title)); // tuning held Channel 4's schedule: no guide needed
            Assert.Empty(bare.OnNowElsewhere); // no other channel known (no guide, no On now)
            Assert.Null(bare.Remaining);

            // The guide names the channels; what's on each is what's held (the guide's own load holds it: here it's held nothing for BBC One).
            GuideModel Guide() => new(now.AddHours(-1), now.AddHours(2), new[]
            {
                new GuideChannel(ch1, new[] { new Programme("d", "ch1", "News", null, null, now.AddMinutes(-20), now.AddMinutes(20)) }),
                new GuideChannel(ch4, Array.Empty<Programme>()),
            });
            rig.Guide = Guide();
            rig.Source.Capture();
            Assert.Empty(rig.Source.Snapshot!.OnNowElsewhere);
            rig.Epg.MockSchedules["ch1"] = new() { P("ch1", "d", "News", -20, 20) };
            rig.Guide = Guide();
            rig.Source.Capture();
            var (channel, programme) = Assert.Single(rig.Source.Snapshot!.OnNowElsewhere);
            Assert.Equal(("ch1", "News"), (channel.Id, programme.Title));

            // Without the guide, Home's On now row names the channels.
            rig.Guide = null;
            rig.Epg.MockSchedules["ch1"] = held1;
            _ = rig.Home.OnNowAsync(now).Result;
            rig.Source.Capture();
            Assert.Equal(new[] { "ch1" }, rig.Source.Snapshot!.OnNowElsewhere.Select(x => x.Channel.Id));
        }

        [Fact]
        public async Task Home_rows_are_what_home_last_loaded()
        {
            var rig = new Rig();
            Assert.Null(rig.Source.HeldUpNext);
            Assert.Null(rig.Source.HeldWatchlist);
            var upNext = await rig.Home.UpNextAsync();
            var watchlist = await rig.Home.WatchlistAsync();
            Assert.Same(upNext, rig.Source.HeldUpNext);
            Assert.Same(watchlist, rig.Source.HeldWatchlist);
        }

        [Fact]
        public void Stop_is_the_tvs_stop()
        {
            var rig = new Rig();
            rig.Ctx.OpenShow(Simpsons);
            rig.Ctx.PlayItem(Episode(1));
            Assert.True(rig.Ctx.Nav.State.AtVideo);
            rig.Source.Controls.Stop();
            // As the end card's "Back to the show": playing stops and the TV goes back to where the video was started from.
            Assert.Null(rig.Ctx.Playback.Current);
            Assert.Contains("stop", rig.Engine.Calls);
            Assert.False(rig.Ctx.Nav.State.AtVideo);
            Assert.Equal("show", Assert.Single(rig.Ctx.Nav.State.Pages).Name);
            Assert.Null(rig.Source.Snapshot);
        }

        [Fact]
        public void Jump_to_live_clears_behind_live()
        {
            var rig = new Rig();
            rig.Ctx.PlayLive(CatalogueTests.Channels[1]);
            rig.Engine.Loaded();
            rig.Ctx.Playback.SeekRelative(TimeSpan.FromMinutes(-5));
            rig.Source.Capture();
            Assert.Equal(TimeSpan.FromMinutes(5), rig.Source.Snapshot!.BehindLive);
            rig.Source.Controls.JumpToLive();
            Assert.Equal(TimeSpan.Zero, rig.Ctx.Playback.BehindLive);
            Assert.Equal(TimeSpan.Zero, rig.Source.Snapshot!.BehindLive);
        }

        [Fact]
        public void Subtitles_and_start_over_are_the_players()
        {
            var rig = new Rig();
            rig.Ctx.PlayItem(Film("alien"));
            rig.Engine.Loaded();
            var c = rig.Source.Controls;
            c.ToggleSubtitles();
            Assert.False(rig.Ctx.Playback.SubtitlesOn);
            Assert.False(rig.Source.Snapshot!.SubtitlesOn);
            c.StartOver();
            Assert.Contains("seek 0", rig.Engine.Calls);
        }

        [Fact]
        public async Task The_phone_sees_what_it_started()
        {
            // The whole way: the phone plays an episode from its page, and the pushed Now playing names it with More from and Up next.
            var rig = new Rig();
            var world = CatalogueTests.Build();
            var player = new ShellPhonePlayer(rig.Ctx, () => false, run => run().GetAwaiter().GetResult());
            var app = new PhoneApp(world.Search, world.Shows, null, () => CatalogueTests.Channels, () => DateTimeOffset.UtcNow, player, new PhoneRefs(), rig.Source);
            var link = new PhoneLink();
            await app.HandleAsync(link, new SearchRequest(1, "simpsons"));
            var simpsons = link.Last("results", 1).GetProperty("onDemand")[0].GetProperty("ref").GetString()!;
            await app.HandleAsync(link, new ShowRequest(2, simpsons));
            var e1 = link.Last("show", 2).GetProperty("seasons")[0].GetProperty("episodes")[0].GetProperty("ref").GetString()!;
            await app.HandleAsync(link, new PlayRequest(3, e1));
            var started = link.Last("done", 3).GetProperty("started").GetString();

            var info = app.NowPlayingOf()!;
            Assert.Equal(started, info.Ref);
            Assert.Equal("vod", info.Kind);
            Assert.StartsWith("The Simpsons · S1 E1", info.Subtitle);
            await app.HandleAsync(link, new NowPlayingRequest(4));
            var lists = link.Last("nowplaying", 4);
            Assert.Equal(System.Text.Json.JsonValueKind.Object, lists.GetProperty("upNext").ValueKind);
            Assert.Equal("playing", lists.GetProperty("moreFrom").GetProperty("items")[0].GetProperty("badge").GetString());

            await player.WatchAsync(CatalogueTests.Channels[1]);
            var live = app.NowPlayingOf()!;
            Assert.Equal("live", live.Kind);
            Assert.Equal("Channel 4", live.Channel);
        }

        [Theory]
        [InlineData("film")]
        [InlineData("episode from its page")]
        [InlineData("episode from search")]
        [InlineData("channel")]
        public async Task What_a_play_says_started_is_what_now_playing_names(string what)
        {
            // The phone says "Starting…" until the pushed ref is the one the play reply named: they must always match.
            var rig = new Rig();
            var episodes = new CatalogueTests.Library("Episodes"); // an episode found by search, outside its show page
            episodes.Items.Add(CatalogueTests.Item("s1e2", "The Simpsons", source: "Episodes", subtitle: "Bart the Genius"));
            var world = CatalogueTests.Build(episodes);
            var player = new ShellPhonePlayer(rig.Ctx, () => false, run => run().GetAwaiter().GetResult());
            var app = new PhoneApp(world.Search, world.Shows, null, () => CatalogueTests.Channels, () => DateTimeOffset.UtcNow, player, new PhoneRefs(), rig.Source);
            var link = new PhoneLink();
            string @ref;
            switch (what)
            {
                case "film":
                    await app.HandleAsync(link, new SearchRequest(1, "alien"));
                    @ref = Ref(link.Last("results", 1), "film");
                    break;
                case "episode from its page":
                    await app.HandleAsync(link, new SearchRequest(1, "simpsons"));
                    await app.HandleAsync(link, new ShowRequest(2, Ref(link.Last("results", 1), "series")));
                    @ref = link.Last("show", 2).GetProperty("seasons")[0].GetProperty("episodes")[1].GetProperty("ref").GetString()!;
                    break;
                case "episode from search":
                    await app.HandleAsync(link, new SearchRequest(1, "simpsons"));
                    @ref = Ref(link.Last("results", 1), "episode");
                    break;
                default:
                    await app.HandleAsync(link, new SearchRequest(1, "channel 4"));
                    @ref = Ref(link.Last("results", 1), "channel");
                    break;
            }
            await app.HandleAsync(link, new PlayRequest(9, @ref));
            var done = link.Last("done", 9);
            Assert.True(done.GetProperty("ok").GetBoolean(), done.GetProperty("message").GetString());
            var started = done.GetProperty("started").GetString();
            Assert.NotNull(started);
            Assert.Equal(started, app.NowPlayingOf()!.Ref);
        }

        /// <summary>The first result of this kind, wherever search put it.</summary>
        private static string Ref(System.Text.Json.JsonElement results, string kind)
        {
            var all = new List<System.Text.Json.JsonElement>();
            foreach (var group in new[] { "live", "onDemand", "onTv", "youTube" }) all.AddRange(results.GetProperty(group).EnumerateArray());
            return all.First(i => i.GetProperty("kind").GetString() == kind).GetProperty("ref").GetString()!;
        }

        private sealed class PhoneLink : IPhoneLink
        {
            public readonly List<string> Sent = new();
            public void Send(string json) { lock (Sent) Sent.Add(json); }
            public System.Text.Json.JsonElement Last(string t, int id)
            {
                lock (Sent)
                    return Sent.Select(s => System.Text.Json.JsonDocument.Parse(s).RootElement)
                        .Last(e => e.GetProperty("t").GetString() == t && e.GetProperty("id").GetInt32() == id);
            }
        }
    }
}
