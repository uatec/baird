using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Baird.Mpv;
using Baird.NewUi.Model;
using Baird.NewUi.Playback;
using Baird.Services.Sonos;
using Xunit;
using static Baird.Tests.NewUi.PlaybackControllerTests;

namespace Baird.Tests.NewUi
{
    public class PlaybackControllerSonosTests
    {
        private sealed class FakeSpeaker : ISonosSpeaker
        {
            public readonly List<string> Calls = new();
            public bool Answers = true;
            public string Room => "Living Room";
            public Task<bool> PlayAsync(string url, string title, CancellationToken ct = default) { Calls.Add($"play {url} {title}"); return Task.FromResult(Answers); }
            public Task<bool> PauseAsync(CancellationToken ct = default) { Calls.Add("pause"); return Task.FromResult(Answers); }
            public Task<bool> ResumeAsync(CancellationToken ct = default) { Calls.Add("resume"); return Task.FromResult(Answers); }
            public Task<bool> StopAsync(CancellationToken ct = default) { Calls.Add("stop"); return Task.FromResult(Answers); }
            public Task<(SonosState State, string? Uri)> GetStateAsync(CancellationToken ct = default) => Task.FromResult((SonosState.Playing, (string?)null));
            public Task<bool> ChangeVolumeAsync(int delta, CancellationToken ct = default) { Calls.Add($"vol {delta}"); return Task.FromResult(Answers); }
            public Task<bool> ToggleMuteAsync(CancellationToken ct = default) { Calls.Add("mute"); return Task.FromResult(Answers); }
        }

        private static readonly TimeSpan PastDebounce = PlaybackController.TuneDebounce + TimeSpan.FromMilliseconds(1);

        private static Channel Radio(string n) => new($"r{n}", n, $"Radio {n}", null, $"http://tvh/{n}", IsRadio: true, SonosUrl: $"http://tvh/sonos/{n}");
        private static Channel Tv(string n) => new($"ch{n}", n, $"Channel {n}", null, $"http://tvh/{n}");

        private static (PlaybackController C, FakeEngine E, FakeTimers T, FakeSpeaker S, List<(string, TimeSpan)> Saved, List<string> Notices) Build(bool speaker = true)
        {
            var e = new FakeEngine(); var t = new FakeTimers(); var saved = new List<(string, TimeSpan)>(); var notices = new List<string>();
            var c = new PlaybackController(e, a => a(), t, () => t.Now, (id, pos, dur) => saved.Add((id, pos)));
            var s = new FakeSpeaker();
            if (speaker) c.Speaker = s;
            c.Notice += notices.Add;
            return (c, e, t, s, saved, notices);
        }

        /// <summary>A radio station playing on the TV, then handed to the Sonos.</summary>
        private static async Task<(PlaybackController C, FakeEngine E, FakeTimers T, FakeSpeaker S, List<(string, TimeSpan)> Saved, List<string> Notices)> OnSonos()
        {
            var b = Build();
            b.C.PlayLive(Radio("701")); b.T.Advance(PastDebounce); b.E.IsAudioOnly = true; b.E.Loaded();
            await b.C.ListenOnSonosAsync();
            b.S.Calls.Clear(); b.E.Calls.Clear(); b.E.Plays.Clear(); b.Notices.Clear();
            return b;
        }

        [Fact]
        public async Task Listen_on_sonos_hands_the_stream_to_the_speaker_and_stops_mpv()
        {
            var (c, e, t, s, _, _) = Build();
            c.PlayLive(Radio("701")); t.Advance(PastDebounce); e.IsAudioOnly = true; e.Loaded();
            Assert.Equal(AudioOutput.Tv, c.Output);
            Assert.True(c.CanListenOnSonos);

            await c.ListenOnSonosAsync();

            Assert.Equal(new[] { "play http://tvh/sonos/701 Radio 701" }, s.Calls);
            Assert.Contains("stop", e.Calls);
            Assert.Equal(AudioOutput.Sonos, c.Output);
            Assert.True(c.IsAudioOnly);
            Assert.False(c.IsLoading);
            Assert.Null(c.Failure);
            Assert.False(c.CanListenOnSonos);
            Assert.Equal("r701", c.Current!.ItemId);

            // mpv saying it stopped is not a dropped stream to retune
            e.Ended();
            Assert.Empty(e.Plays.Skip(1));
            Assert.False(c.IsLoading);
        }

        [Fact]
        public async Task Speaker_failure_stays_on_tv_with_a_notice()
        {
            var (c, e, t, s, _, notices) = Build();
            c.PlayLive(Radio("701")); t.Advance(PastDebounce); e.IsAudioOnly = true; e.Loaded();
            s.Answers = false;

            await c.ListenOnSonosAsync();

            Assert.Equal(AudioOutput.Tv, c.Output);
            Assert.DoesNotContain("stop", e.Calls);
            Assert.Null(c.Failure);
            Assert.Equal(new[] { "Living Room isn't answering" }, notices);
        }

        [Fact]
        public async Task Next_radio_station_stays_on_sonos()
        {
            var (c, e, t, s, _, notices) = await OnSonos();

            c.PlayLive(Radio("702"));
            c.PlayLive(Radio("703")); // flicking: only the one rested on goes to the speaker
            t.Advance(PastDebounce);

            Assert.Equal(new[] { "play http://tvh/sonos/703 Radio 703" }, s.Calls);
            Assert.Empty(e.Plays);
            Assert.Equal(AudioOutput.Sonos, c.Output);
            Assert.Equal("r703", c.Current!.ItemId);
            Assert.False(c.IsLoading);
            Assert.True(c.IsAudioOnly);
            Assert.Empty(notices);
        }

        [Fact]
        public async Task Picture_while_on_sonos_falls_back_to_tv()
        {
            var (c, e, t, s, _, notices) = await OnSonos();

            c.PlayLive(Tv("101")); t.Advance(PastDebounce);

            Assert.Equal(new[] { "stop" }, s.Calls);
            Assert.Equal("http://tvh/101", e.Plays.Single().Url);
            Assert.Equal(AudioOutput.Tv, c.Output);
            Assert.Equal(new[] { "Playing on the TV" }, notices);
        }

        [Fact]
        public async Task A_station_the_sonos_cannot_play_or_a_video_falls_back_to_tv()
        {
            var (c, e, t, s, _, notices) = await OnSonos();
            c.PlayLive(Radio("709") with { SonosUrl = null }); t.Advance(PastDebounce);
            Assert.Equal(AudioOutput.Tv, c.Output);
            Assert.Equal("http://tvh/709", e.Plays.Single().Url);
            Assert.Equal(new[] { "Playing on the TV" }, notices);

            var (c2, e2, _, s2, _, notices2) = await OnSonos();
            c2.PlayItem("ep1", "http://jf/ep1", TimeSpan.Zero, "Loki");
            Assert.Equal(new[] { "stop" }, s2.Calls);
            Assert.Equal("http://jf/ep1", e2.Plays.Single().Url);
            Assert.Equal(AudioOutput.Tv, c2.Output);
            Assert.Equal(new[] { "Playing on the TV" }, notices2);
        }

        [Fact]
        public async Task Park_is_ignored_on_sonos()
        {
            var (c, e, t, s, _, _) = await OnSonos();

            c.Park(); t.Advance(PlaybackController.ParkGrace + TimeSpan.FromSeconds(1));

            Assert.Empty(s.Calls);
            Assert.Empty(e.Calls);
            Assert.False(c.Released);
            Assert.False(c.IsPaused);
            c.Unpark();
            Assert.Empty(e.Plays);
            Assert.Equal(AudioOutput.Sonos, c.Output);
        }

        [Fact]
        public async Task Pause_pauses_the_speaker()
        {
            var (c, e, _, s, _, _) = await OnSonos();

            c.TogglePause();
            Assert.Equal(new[] { "pause" }, s.Calls);
            Assert.True(c.IsPaused);
            Assert.Equal(PlaybackState.Paused, c.State);

            c.TogglePause();
            Assert.Equal(new[] { "pause", "resume" }, s.Calls);
            Assert.False(c.IsPaused);
            Assert.Equal(PlaybackState.Playing, c.State);
            Assert.Empty(e.Calls);
        }

        [Fact]
        public async Task Stop_stops_the_speaker()
        {
            var (c, _, _, s, _, _) = await OnSonos();

            c.Stop();

            Assert.Equal(new[] { "stop" }, s.Calls);
            Assert.Equal(AudioOutput.Tv, c.Output);
            Assert.Null(c.Current);
        }

        [Fact]
        public async Task Sixty_seconds_on_sonos_saves_history()
        {
            var (c, _, t, s, saved, _) = Build();
            c.PlayLive(Radio("701")); // straight to the Sonos before mpv ever loaded it
            await c.ListenOnSonosAsync();
            Assert.Equal(AudioOutput.Sonos, c.Output);
            t.Advance(PlaybackController.TuneDebounce + TimeSpan.FromSeconds(1));

            t.Advance(PlaybackController.WatchedAfter);

            Assert.Equal("r701", saved.Single().Item1);
        }

        [Fact]
        public async Task Next_station_on_sonos_counts_its_own_minute()
        {
            var (c, _, t, _, saved, _) = await OnSonos();
            c.PlayLive(Radio("702")); t.Advance(PastDebounce);
            t.Advance(PlaybackController.WatchedAfter);
            Assert.Contains(saved, x => x.Item1 == "r702");
        }

        [Fact]
        public async Task Listen_on_tv_stops_the_speaker_and_plays_on_mpv()
        {
            var (c, e, _, s, _, _) = await OnSonos();

            c.ListenOnTv();

            Assert.Equal(new[] { "stop" }, s.Calls);
            Assert.Equal("http://tvh/701", e.Plays.Single().Url);
            Assert.Equal(AudioOutput.Tv, c.Output);
            Assert.True(c.CanListenOnSonos);
        }

        [Fact]
        public async Task Speaker_stopped_elsewhere_forgets_what_played()
        {
            var (c, _, _, _, _, _) = await OnSonos();
            var changes = 0; c.Changed += () => changes++;

            c.SpeakerStoppedElsewhere();

            Assert.Equal(AudioOutput.Tv, c.Output);
            Assert.Null(c.Current);
            Assert.True(changes > 0);
        }

        [Fact]
        public void Cannot_listen_on_sonos_without_a_sonos_url_or_speaker()
        {
            var (c, e, t, _, _, _) = Build(speaker: false);
            c.PlayLive(Radio("701")); t.Advance(PastDebounce); e.IsAudioOnly = true; e.Loaded();
            Assert.False(c.CanListenOnSonos); // no speaker

            var (c2, e2, t2, _, _, _) = Build();
            c2.PlayLive(Radio("709") with { SonosUrl = null }); t2.Advance(PastDebounce); e2.IsAudioOnly = true; e2.Loaded();
            Assert.False(c2.CanListenOnSonos); // the Sonos can't play it

            var (c3, e3, t3, _, _, _) = Build();
            c3.PlayLive(Tv("101") with { SonosUrl = "http://tvh/sonos/101" }); t3.Advance(PastDebounce); e3.IsAudioOnly = false; e3.Loaded();
            Assert.False(c3.CanListenOnSonos); // it has a picture

            var (c4, _, _, _, _, _) = Build();
            c4.PlayItem("ep1", "http://jf/ep1", TimeSpan.Zero, "Loki");
            Assert.False(c4.CanListenOnSonos); // not live
        }
    }
}
