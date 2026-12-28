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
        internal sealed class FakeSpeaker : ISonosSpeaker
        {
            public readonly List<string> Calls = new();
            public bool Answers = true;
            public string Room => "Living Room";
            public (SonosState State, string? Uri)? Reports;
            public string? LastUri { get; private set; }
            public Task<bool> PlayAsync(string url, string title, CancellationToken ct = default)
            {
                Calls.Add($"play {url} {title}");
                if (Answers) LastUri = SonosSpeaker.ToSonosUri(url, "192.168.1.5");
                return Task.FromResult(Answers);
            }
            public Task<bool> PauseAsync(CancellationToken ct = default) { Calls.Add("pause"); return Task.FromResult(Answers); }
            public Task<bool> ResumeAsync(CancellationToken ct = default) { Calls.Add("resume"); return Task.FromResult(Answers); }
            public Task<bool> StopAsync(CancellationToken ct = default) { Calls.Add("stop"); return Task.FromResult(Answers); }
            public Task<(SonosState State, string? Uri)> GetStateAsync(CancellationToken ct = default) { Calls.Add("state"); return Task.FromResult(Reports ?? (SonosState.Playing, LastUri)); }
            public Task<bool> ChangeVolumeAsync(int delta, CancellationToken ct = default) { Calls.Add($"vol {delta}"); return Task.FromResult(Answers); }
            public Task<bool> ToggleMuteAsync(CancellationToken ct = default) { Calls.Add("mute"); if (Answers) Muted = !Muted; return Task.FromResult(Answers); }
            /// <summary>The speaker's mute, as set by Baird or the viewer.</summary>
            public bool Muted;
            public bool MuteReadFails;
            public Task<bool?> GetMuteAsync(CancellationToken ct = default) { Calls.Add("getmute"); return Task.FromResult<bool?>(Answers && !MuteReadFails ? Muted : null); }
            public Task<bool> SetMuteAsync(bool muted, CancellationToken ct = default) { Calls.Add(muted ? "mute on" : "mute off"); if (Answers) Muted = muted; return Task.FromResult(Answers); }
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

            Assert.Equal(new[] { "play http://tvh/sonos/701 Radio 701", "state" }, s.Calls); // taken, then asked whether it plays yet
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
            Assert.Equal(new[] { "Sonos isn't answering" }, notices);
        }

        [Fact]
        public async Task Next_radio_station_stays_on_sonos()
        {
            var (c, e, t, s, _, notices) = await OnSonos();

            c.PlayLive(Radio("702"));
            c.PlayLive(Radio("703")); // flicking: only the one rested on goes to the speaker
            t.Advance(PastDebounce);

            Assert.Equal(new[] { "play http://tvh/sonos/703 Radio 703", "state" }, s.Calls);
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
        public async Task Pause_mutes_the_speaker_and_play_unmutes_it_at_once()
        {
            var (c, e, _, s, _, _) = await OnSonos();

            c.TogglePause();
            // A Sonos's own pause drops a live stream (Play then reconnects and buffers): the stream keeps running, muted.
            Assert.Equal(new[] { "getmute", "mute on" }, s.Calls);
            Assert.True(c.IsPaused);
            Assert.Equal(PlaybackState.Paused, c.State);

            c.TogglePause();
            Assert.Equal(new[] { "getmute", "mute on", "mute off" }, s.Calls); // no Play: nothing to reconnect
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

        /// <summary>A speaker whose answers are released by hand, so slow answers and overlapping commands can be tested.</summary>
        private sealed class SlowSpeaker : ISonosSpeaker
        {
            public readonly List<(string Call, TaskCompletionSource<bool> Answer)> Pending = new();
            public readonly List<string> Calls = new();
            public string Room => "Living Room";
            public string? LastUri => null;
            private Task<bool> Call(string c) { var t = new TaskCompletionSource<bool>(); Calls.Add(c); Pending.Add((c, t)); return t.Task; }
            /// <summary>Answers the oldest unanswered call. Done outside the test framework's SynchronizationContext, so what
            /// follows the answer runs here and now instead of being sent to the thread pool.</summary>
            public void Answer(bool ok)
            {
                var p = Pending[0]; Pending.RemoveAt(0);
                var context = SynchronizationContext.Current;
                SynchronizationContext.SetSynchronizationContext(null);
                try { p.Answer.SetResult(ok); }
                finally { SynchronizationContext.SetSynchronizationContext(context); }
            }
            public Task<bool> PlayAsync(string url, string title, CancellationToken ct = default) => Call($"play {title}");
            public Task<bool> PauseAsync(CancellationToken ct = default) => Call("pause");
            public Task<bool> ResumeAsync(CancellationToken ct = default) => Call("resume");
            public Task<bool> StopAsync(CancellationToken ct = default) => Call("stop");
            /// <summary>Set to make the next poll wait for <see cref="Report"/>.</summary>
            public TaskCompletionSource<(SonosState State, string? Uri)>? State;
            public Task<(SonosState State, string? Uri)> GetStateAsync(CancellationToken ct = default)
            {
                Calls.Add("state");
                return State?.Task ?? Task.FromResult((SonosState.Playing, (string?)null));
            }
            /// <summary>Answers the waiting poll (outside the test's SynchronizationContext, as <see cref="Answer"/>).</summary>
            public void Report(SonosState state, string? uri = null)
            {
                var t = State!; State = null;
                var context = SynchronizationContext.Current;
                SynchronizationContext.SetSynchronizationContext(null);
                try { t.SetResult((state, uri)); }
                finally { SynchronizationContext.SetSynchronizationContext(context); }
            }
            public Task<bool> ChangeVolumeAsync(int delta, CancellationToken ct = default) => Call($"vol {delta}");
            public Task<bool> ToggleMuteAsync(CancellationToken ct = default) => Call("mute");
            /// <summary>Set to make the next mute read wait for <see cref="ReportMute"/>; else it answers at once: not muted.</summary>
            public TaskCompletionSource<bool?>? Mute;
            public Task<bool?> GetMuteAsync(CancellationToken ct = default) { Calls.Add("getmute"); return Mute?.Task ?? Task.FromResult<bool?>(false); }
            public void ReportMute(bool? muted)
            {
                var t = Mute!; Mute = null;
                var context = SynchronizationContext.Current;
                SynchronizationContext.SetSynchronizationContext(null);
                try { t.SetResult(muted); }
                finally { SynchronizationContext.SetSynchronizationContext(context); }
            }
            public Task<bool> SetMuteAsync(bool muted, CancellationToken ct = default) => Call(muted ? "mute on" : "mute off");
        }

        private static (PlaybackController C, FakeEngine E, FakeTimers T, SlowSpeaker S, List<string> Notices) BuildSlow()
        {
            var e = new FakeEngine(); var t = new FakeTimers(); var notices = new List<string>();
            var c = new PlaybackController(e, a => a(), t, () => t.Now, null);
            var s = new SlowSpeaker();
            c.Speaker = s;
            c.Notice += notices.Add;
            c.PlayLive(Radio("701")); t.Advance(PastDebounce); e.IsAudioOnly = true; e.Loaded();
            return (c, e, t, s, notices);
        }

        private static async Task<(PlaybackController C, FakeEngine E, FakeTimers T, SlowSpeaker S, List<string> Notices)> OnSonosSlow()
        {
            var b = BuildSlow();
            var listen = b.C.ListenOnSonosAsync();
            b.S.Answer(true);
            await listen;
            Assert.Equal(AudioOutput.Sonos, b.C.Output);
            b.S.Calls.Clear(); b.E.Plays.Clear(); b.E.Calls.Clear();
            return b;
        }

        [Fact]
        public async Task A_play_the_speaker_takes_after_leaving_for_the_tv_is_stopped_after_it()
        {
            var (c, e, t, s, _) = await OnSonosSlow();
            c.PlayLive(Radio("702")); t.Advance(PastDebounce);
            Assert.Equal(new[] { "play Radio 702" }, s.Calls); // still on its way
            c.PlayLive(Tv("101")); t.Advance(PastDebounce);
            Assert.Equal(new[] { "play Radio 702" }, s.Calls); // the stop waits its turn behind the play

            s.Answer(true);

            Assert.Equal(new[] { "play Radio 702", "stop" }, s.Calls);
            s.Answer(true);
            Assert.Equal(AudioOutput.Tv, c.Output);
            Assert.Equal("http://tvh/101", e.Plays.Single().Url);
        }

        [Fact]
        public async Task A_hand_over_that_lands_after_something_else_started_on_the_tv_is_stopped()
        {
            var (c, _, _, s, _) = BuildSlow();
            var listen = c.ListenOnSonosAsync();
            c.PlayLive(Radio("702")); // on the TV, while the speaker is still answering

            s.Answer(true); await listen;

            Assert.Equal(new[] { "play Radio 701", "stop" }, s.Calls);
            Assert.Equal(AudioOutput.Tv, c.Output);
        }

        [Fact]
        public async Task Listening_twice_while_the_speaker_answers_sends_one_play()
        {
            var (c, _, _, s, _) = BuildSlow();
            var first = c.ListenOnSonosAsync();
            Assert.False(c.CanListenOnSonos);
            var second = c.ListenOnSonosAsync();

            s.Answer(true); await first; await second;

            Assert.Equal(new[] { "play Radio 701", "state" }, s.Calls);
            Assert.Equal(AudioOutput.Sonos, c.Output);
        }

        [Fact]
        public async Task Speaker_failing_on_a_station_change_plays_it_on_the_tv()
        {
            var (c, e, t, s, notices) = await OnSonosSlow();
            c.PlayLive(Radio("702")); t.Advance(PastDebounce);

            s.Answer(false);

            Assert.Equal(AudioOutput.Tv, c.Output);
            Assert.Equal("http://tvh/702", e.Plays.Single().Url);
            Assert.Equal(new[] { SonosWords.NotAnswering }, notices);
        }

        [Fact]
        public async Task Flicking_stations_on_the_sonos_ends_on_the_last_one()
        {
            var (c, e, t, s, _) = await OnSonosSlow();
            c.PlayLive(Radio("702")); t.Advance(TimeSpan.FromMilliseconds(300));
            c.PlayLive(Radio("703")); t.Advance(TimeSpan.FromMilliseconds(300));
            Assert.Equal(new[] { "play Radio 702" }, s.Calls);

            s.Answer(true);
            s.Answer(true);

            Assert.Equal(new[] { "play Radio 702", "play Radio 703", "state" }, s.Calls);
            Assert.Equal(AudioOutput.Sonos, c.Output);
            Assert.Equal("r703", c.Current!.ItemId);
            Assert.Empty(e.Plays);
        }

        [Fact]
        public async Task Pause_shows_at_once_and_comes_back_if_the_speaker_fails()
        {
            var (c, _, _, s, _) = await OnSonosSlow();
            c.TogglePause();
            Assert.True(c.IsPaused);
            s.Answer(false);
            Assert.False(c.IsPaused);
        }
        [Theory]
        [InlineData(SonosState.Playing, "x-rincon-mp3radio://192.168.1.5:9981/sonos/701", 0, false)]
        [InlineData(SonosState.Paused, "x-rincon-mp3radio://192.168.1.5:9981/sonos/701", 0, false)]
        [InlineData(SonosState.Transitioning, "x-rincon-mp3radio://192.168.1.5:9981/sonos/701", 0, false)]
        [InlineData(SonosState.Playing, null, 0, false)]                                    // no URI given: nothing to compare
        [InlineData(SonosState.Stopped, "x-rincon-mp3radio://192.168.1.5:9981/sonos/701", 0, true)]
        [InlineData(SonosState.Playing, "x-sonos-spotify:spotify%3atrack%3a123", 0, true)] // its app put something else on
        [InlineData(SonosState.Unknown, null, 1, false)]
        [InlineData(SonosState.Unknown, null, 2, false)]
        [InlineData(SonosState.Unknown, null, 3, true)]                                     // three polls without an answer
        public void Sonos_watch_decides_when_the_speaker_has_moved_on(SonosState state, string? uri, int unknownStreak, bool stop)
        {
            Assert.Equal(stop, SonosWatch.ShouldStop(state, uri, "x-rincon-mp3radio://192.168.1.5:9981/sonos/701", unknownStreak));
        }

        [Fact]
        public void Sonos_watch_ignores_stopped_while_paused()
        {
            // A Sonos may report a paused radio stream as STOPPED: paused by Baird, that is not "stopped elsewhere".
            Assert.False(SonosWatch.ShouldStop(SonosState.Stopped, "x-rincon-mp3radio://h:1/s", "x-rincon-mp3radio://h:1/s", 0, paused: true));
            Assert.True(SonosWatch.ShouldStop(SonosState.Playing, "x-sonos-spotify:x", "x-rincon-mp3radio://h:1/s", 0, paused: true)); // something else on
        }

        [Fact]
        public async Task A_paused_sonos_reporting_stopped_stays_on_the_sonos()
        {
            var (c, _, _, s, _, _) = await OnSonos();
            c.TogglePause();
            Assert.True(c.IsPaused);
            s.Reports = (SonosState.Stopped, s.LastUri);
            await c.CheckSonosAsync();
            Assert.Equal(AudioOutput.Sonos, c.Output);
            Assert.NotNull(c.Current);
        }

        [Fact]
        public void Sonos_watch_compares_uris_unescaped()
        {
            Assert.False(SonosWatch.ShouldStop(SonosState.Playing, "x-rincon-mp3radio://h:1/s?a=1&amp;b=2", "x-rincon-mp3radio://h:1/s?a=1&b=2", 0));
        }

        [Fact]
        public async Task Speaker_stopped_elsewhere_clears_sonos_output()
        {
            var (c, _, _, s, _, _) = await OnSonos();
            await c.CheckSonosAsync();
            Assert.Equal(AudioOutput.Sonos, c.Output); // playing what Baird gave it
            Assert.Equal(new[] { "state" }, s.Calls);

            s.Reports = (SonosState.Stopped, s.LastUri);
            await c.CheckSonosAsync();
            Assert.Equal(AudioOutput.Tv, c.Output);
            Assert.Null(c.Current);
            Assert.DoesNotContain("stop", s.Calls); // it stopped already

            var (c2, _, _, s2, _, _) = await OnSonos();
            s2.Reports = (SonosState.Playing, "x-sonos-spotify:spotify%3atrack%3a123");
            await c2.CheckSonosAsync();
            Assert.Equal(AudioOutput.Tv, c2.Output);
            Assert.DoesNotContain("stop", s2.Calls); // someone else is using it: not ours to stop

            var (c3, _, _, s3, _, _) = await OnSonos();
            s3.Reports = (SonosState.Unknown, null);
            await c3.CheckSonosAsync(); await c3.CheckSonosAsync();
            Assert.Equal(AudioOutput.Sonos, c3.Output); // a missed answer or two is the network
            s3.Reports = null;
            await c3.CheckSonosAsync();                 // an answer breaks the run
            s3.Reports = (SonosState.Unknown, null);
            await c3.CheckSonosAsync(); await c3.CheckSonosAsync();
            Assert.Equal(AudioOutput.Sonos, c3.Output);
            await c3.CheckSonosAsync();
            Assert.Equal(AudioOutput.Tv, c3.Output);
            Assert.Equal("stop", s3.Calls.Last()); // not answering may still be playing: told to stop, in case it hears
        }

        [Fact]
        public async Task Stopped_elsewhere_says_so_and_tells_the_shell()
        {
            var (c, _, _, s, _, notices) = await OnSonos();
            var told = 0; c.StoppedElsewhere += () => told++;
            s.Reports = (SonosState.Stopped, s.LastUri);

            await c.CheckSonosAsync();

            Assert.Equal(new[] { "Sonos stopped" }, notices);
            Assert.Equal(1, told);
        }

        [Fact]
        public async Task A_poll_answered_across_a_resume_does_not_stop_baird_or_the_resume()
        {
            var (c, _, _, s, _) = await OnSonosSlow();
            c.TogglePause(); s.Answer(true);           // paused on the Sonos
            Assert.True(c.IsPaused);
            s.State = new TaskCompletionSource<(SonosState, string?)>();
            var poll = c.CheckSonosAsync();            // asked while paused…
            c.TogglePause();                           // …the viewer presses play; the resume waits behind the poll
            Assert.False(c.IsPaused);

            s.Report(SonosState.Stopped);              // the answer is about the pause
            s.Answer(true);                            // the resume
            await poll;

            Assert.Equal(new[] { "getmute", "mute on", "state", "mute off" }, s.Calls);
            Assert.Equal(AudioOutput.Sonos, c.Output);
            Assert.NotNull(c.Current);
            Assert.False(c.IsPaused);
        }

        [Fact]
        public async Task Sonos_is_not_polled_and_volume_not_sent_while_on_the_tv()
        {
            var (c, _, _, s, _, _) = Build();
            c.PlayLive(Radio("701"));
            await c.CheckSonosAsync();
            Assert.False(await c.ChangeSonosVolumeAsync(2));
            Assert.False(await c.ToggleSonosMuteAsync());
            Assert.Empty(s.Calls);
        }

        [Fact]
        public async Task Volume_and_mute_wait_their_turn_behind_a_play()
        {
            var (c, _, t, s, _) = await OnSonosSlow();
            c.PlayLive(Radio("702")); t.Advance(PastDebounce);
            var vol = c.ChangeSonosVolumeAsync(2);
            var mute = c.ToggleSonosMuteAsync();
            Assert.Equal(new[] { "play Radio 702" }, s.Calls);

            s.Answer(true);
            Assert.Equal(new[] { "play Radio 702", "vol 2" }, s.Calls);
            s.Answer(true);
            Assert.True(await vol);
            Assert.Equal(new[] { "play Radio 702", "vol 2", "mute" }, s.Calls);
            s.Answer(false);
            Assert.False(await mute);
        }

        [Fact]
        public async Task Stopped_elsewhere_while_a_play_is_on_its_way_stops_that_play_after_it()
        {
            var (c, _, t, s, _) = await OnSonosSlow();
            c.PlayLive(Radio("702")); t.Advance(PastDebounce);
            _ = c.ChangeSonosVolumeAsync(2);  // a later command that is not a play or a stop
            c.SpeakerStoppedElsewhere();
            Assert.Equal(AudioOutput.Tv, c.Output);

            s.Answer(true);                   // the speaker took 702 after all…
            s.Answer(true);

            Assert.Equal(new[] { "play Radio 702", "vol 2", "stop" }, s.Calls); // …and is stopped again
            Assert.Equal(AudioOutput.Tv, c.Output);
        }

        // ---- Connecting: the TV plays on until the Sonos says PLAYING ----------------------------------------------------

        private static readonly TimeSpan Poll = PlaybackController.SonosConnectPoll;

        /// <summary>A radio station playing on the TV, the Sonos set up but not yet playing whatever it's given.</summary>
        private static (PlaybackController C, FakeEngine E, FakeTimers T, FakeSpeaker S, List<(string, TimeSpan)> Saved, List<string> Notices) OnTvSlowToStart()
        {
            var b = Build();
            b.C.PlayLive(Radio("701")); b.T.Advance(PastDebounce); b.E.IsAudioOnly = true; b.E.Loaded();
            b.S.Reports = (SonosState.Transitioning, null);
            b.E.Calls.Clear(); b.E.Plays.Clear();
            return b;
        }

        [Fact]
        public async Task Handing_over_is_connecting_until_the_sonos_plays_and_the_tv_plays_on_meanwhile()
        {
            var (c, e, t, s, _, notices) = OnTvSlowToStart();
            var changes = 0; c.Changed += () => changes++;

            await c.ListenOnSonosAsync();

            Assert.True(c.SonosConnecting);
            Assert.Equal(AudioOutput.Tv, c.Output);
            Assert.DoesNotContain("stop", e.Calls);  // no silent gap: mpv plays until the Sonos does
            Assert.False(c.CanListenOnSonos);
            Assert.True(c.CanListenOnTv);            // the way back while it's still connecting
            Assert.True(changes > 0);

            t.Advance(Poll);
            Assert.True(c.SonosConnecting);
            Assert.Equal(2, s.Calls.Count(x => x == "state")); // asked about every half second

            s.Reports = null; // now PLAYING what it was given
            changes = 0;
            t.Advance(Poll);

            Assert.False(c.SonosConnecting);
            Assert.Equal(AudioOutput.Sonos, c.Output);
            Assert.Contains("stop", e.Calls);
            Assert.True(changes > 0);
            Assert.Empty(notices);
        }

        [Fact]
        public async Task A_sonos_that_never_plays_is_given_up_after_twenty_seconds()
        {
            var (c, e, t, s, _, notices) = OnTvSlowToStart();
            await c.ListenOnSonosAsync();

            t.Advance(Poll);
            t.Advance(PlaybackController.SonosConnectTimeout);

            Assert.False(c.SonosConnecting);
            Assert.Equal(AudioOutput.Tv, c.Output);
            Assert.Equal("stop", s.Calls.Last());          // told to stop, in case it starts after all
            Assert.DoesNotContain("stop", e.Calls);        // the TV never stopped
            Assert.Equal(new[] { SonosWords.NotAnswering }, notices);
            Assert.True(c.CanListenOnSonos);

            var polls = s.Calls.Count(x => x == "state");
            t.Advance(TimeSpan.FromSeconds(5));
            Assert.Equal(polls, s.Calls.Count(x => x == "state")); // no more asking
        }

        [Fact]
        public async Task A_station_change_on_the_sonos_is_connecting_and_falls_back_to_the_tv_if_it_never_plays()
        {
            var (c, e, t, s, _, notices) = await OnSonos();
            s.Reports = (SonosState.Transitioning, null);

            c.PlayLive(Radio("702")); t.Advance(PastDebounce);

            Assert.True(c.SonosConnecting);
            Assert.Equal(AudioOutput.Sonos, c.Output);
            Assert.False(c.IsLoading);

            t.Advance(PlaybackController.SonosConnectTimeout);

            Assert.False(c.SonosConnecting);
            Assert.Equal(AudioOutput.Tv, c.Output);
            Assert.Equal("http://tvh/702", e.Plays.Single().Url);
            Assert.Equal(new[] { SonosWords.NotAnswering }, notices);
        }

        [Fact]
        public async Task A_connect_superseded_by_another_play_is_dropped_and_the_speaker_stopped()
        {
            var (c, e, t, s, _, notices) = OnTvSlowToStart();
            await c.ListenOnSonosAsync();

            c.PlayLive(Radio("702")); t.Advance(PastDebounce); e.Loaded(); // on the TV, while the Sonos is still connecting

            Assert.False(c.SonosConnecting);
            Assert.Contains("stop", s.Calls);
            s.Reports = null;                                   // the Sonos gets going after all
            t.Advance(Poll); t.Advance(PlaybackController.SonosConnectTimeout);
            Assert.Equal(AudioOutput.Tv, c.Output);
            Assert.Equal("http://tvh/702", e.Plays.Single().Url);
            Assert.DoesNotContain("stop", e.Calls);
            Assert.Empty(notices);
        }

        [Fact]
        public async Task Play_on_tv_while_connecting_cancels_and_the_tv_carries_on()
        {
            var (c, e, t, s, _, notices) = OnTvSlowToStart();
            await c.ListenOnSonosAsync();

            c.ListenOnTv();

            Assert.False(c.SonosConnecting);
            Assert.Equal(AudioOutput.Tv, c.Output);
            Assert.Equal("stop", s.Calls.Last());
            Assert.Empty(e.Plays);                 // it never stopped, so nothing to tune again
            s.Reports = null;
            t.Advance(Poll); t.Advance(PlaybackController.SonosConnectTimeout);
            Assert.Equal(AudioOutput.Tv, c.Output);
            Assert.Empty(notices);
        }

        [Fact]
        public async Task The_watch_poll_does_not_run_while_connecting()
        {
            var (c, _, t, s, _, _) = await OnSonos();
            s.Reports = (SonosState.Transitioning, null);
            c.PlayLive(Radio("702")); t.Advance(PastDebounce);
            s.Calls.Clear();
            s.Reports = (SonosState.Stopped, null);

            await c.CheckSonosAsync();

            Assert.Empty(s.Calls);
            Assert.Equal(AudioOutput.Sonos, c.Output);
            Assert.NotNull(c.Current);
        }

        // ---- Pause on the Sonos is mute ----------------------------------------------------------------------------------

        [Fact]
        public async Task The_viewers_own_mute_survives_a_pause()
        {
            var (c, _, _, s, _, _) = await OnSonos();
            Assert.True(await c.ToggleSonosMuteAsync()); // the viewer mutes
            Assert.True(s.Muted);
            s.Calls.Clear();

            c.TogglePause();
            c.TogglePause();

            Assert.DoesNotContain("mute on", s.Calls);
            Assert.DoesNotContain("mute off", s.Calls); // Baird's resume doesn't undo the viewer's mute
            Assert.True(s.Muted);
            Assert.False(c.IsPaused);
        }

        [Fact]
        public async Task Muting_while_paused_does_not_unpause_and_resume_keeps_it_muted()
        {
            var (c, _, _, s, _, _) = await OnSonos();
            c.TogglePause();
            Assert.True(s.Muted);
            s.Calls.Clear();

            Assert.True(await c.ToggleSonosMuteAsync()); // handled: the speaker stays muted, the pause holds it

            Assert.Empty(s.Calls);
            Assert.True(s.Muted);
            Assert.True(c.IsPaused);

            c.TogglePause();                              // play: the viewer's mute stays
            Assert.False(c.IsPaused);
            Assert.True(s.Muted);
            Assert.DoesNotContain("mute off", s.Calls);
        }

        [Fact]
        public async Task Unmuting_while_paused_does_not_unpause_but_resume_then_unmutes()
        {
            var (c, _, _, s, _, _) = await OnSonos();
            await c.ToggleSonosMuteAsync();               // the viewer mutes
            c.TogglePause();
            await c.ToggleSonosMuteAsync();               // and unmutes while paused
            Assert.True(s.Muted);                         // still paused: silent

            c.TogglePause();

            Assert.False(s.Muted);
            Assert.Equal("mute off", s.Calls.Last());
        }

        [Fact]
        public async Task A_paused_sonos_still_playing_muted_is_not_stopped_elsewhere()
        {
            var (c, _, _, s, _, _) = await OnSonos();
            c.TogglePause();
            s.Reports = (SonosState.Playing, s.LastUri);

            await c.CheckSonosAsync();

            Assert.Equal(AudioOutput.Sonos, c.Output);
            Assert.True(c.IsPaused);
            Assert.NotNull(c.Current);
        }

        [Fact]
        public async Task Ten_minutes_paused_stops_the_speaker_and_play_then_reconnects()
        {
            var (c, e, t, s, _, _) = await OnSonos();
            c.TogglePause();
            s.Calls.Clear();

            t.Advance(PlaybackController.SonosPausedStopAfter);

            Assert.Equal(new[] { "stop", "mute off" }, s.Calls); // stopped for real, and not left muted for the Sonos app
            Assert.Equal(AudioOutput.Sonos, c.Output);
            Assert.NotNull(c.Current);
            Assert.True(c.IsPaused);

            s.Calls.Clear();
            s.Reports = (SonosState.Stopped, null);
            await c.CheckSonosAsync();                          // stopped by Baird: nothing to watch
            Assert.Equal(AudioOutput.Sonos, c.Output);
            Assert.Empty(s.Calls);

            s.Reports = (SonosState.Transitioning, null);
            c.TogglePause();

            Assert.False(c.IsPaused);
            Assert.True(c.SonosConnecting);
            Assert.Contains("play http://tvh/sonos/701 Radio 701", s.Calls);
            Assert.Empty(e.Plays);

            s.Reports = null;
            t.Advance(Poll);
            Assert.False(c.SonosConnecting);
            Assert.Equal(AudioOutput.Sonos, c.Output);
        }

        [Fact]
        public async Task Resuming_within_ten_minutes_keeps_the_stream()
        {
            var (c, _, t, s, _, _) = await OnSonos();
            c.TogglePause();
            t.Advance(TimeSpan.FromMinutes(5));
            c.TogglePause();
            t.Advance(TimeSpan.FromMinutes(6));
            c.TogglePause();
            t.Advance(TimeSpan.FromMinutes(6));

            Assert.DoesNotContain("stop", s.Calls);
        }

        [Fact]
        public async Task Leaving_or_changing_station_while_paused_unmutes_what_the_pause_muted()
        {
            var (c, _, t, s, _, _) = await OnSonos();
            c.TogglePause();
            c.PlayLive(Radio("702")); t.Advance(PastDebounce);
            Assert.False(s.Muted);
            Assert.False(c.IsPaused);
            Assert.True(s.Calls.IndexOf("mute off") > s.Calls.IndexOf("play http://tvh/sonos/702 Radio 702")); // the old station never heard again

            var (c2, _, _, s2, _, _) = await OnSonos();
            c2.TogglePause();
            c2.ListenOnTv();
            Assert.False(s2.Muted);
            Assert.True(s2.Calls.IndexOf("stop") < s2.Calls.IndexOf("mute off"));

            var (c3, _, _, s3, _, _) = await OnSonos();
            c3.TogglePause();
            c3.Stop();
            Assert.False(s3.Muted);
        }

        // ---- Review fixes ---------------------------------------------------------------------------------------------------

        internal sealed class FakeMemory : ISonosPauseMemory
        {
            public SonosPause? Saved;
            public SonosPause? Load() => Saved;
            public void Save(SonosPause pause) => Saved = pause;
            public void Forget() => Saved = null;
        }

        [Fact]
        public async Task A_mute_read_that_fails_counts_as_not_muted_so_play_unmutes()
        {
            var (c, _, _, s, _, _) = await OnSonos();
            await c.ToggleSonosMuteAsync();  // the viewer muted once…
            s.Muted = false;                 // …and unmuted from the Sonos app
            s.MuteReadFails = true;
            c.TogglePause();                 // the read fails; the mute itself works
            Assert.True(c.IsPaused);
            Assert.True(s.Muted);
            c.TogglePause();
            Assert.False(s.Muted);
            Assert.Equal("mute off", s.Calls.Last());
        }

        [Fact]
        public async Task Leaving_before_the_mute_read_answers_decides_the_unmute_when_it_runs()
        {
            var (c, _, _, s, _) = await OnSonosSlow();
            s.Mute = new TaskCompletionSource<bool?>();
            c.TogglePause();                 // asks whether it's muted…
            c.ListenOnTv();                  // …and the viewer leaves before the answer
            s.ReportMute(true);              // it was muted already (the Sonos app): the pause needed nothing
            s.Answer(true);                  // the stop

            Assert.DoesNotContain("mute on", s.Calls);
            Assert.DoesNotContain("mute off", s.Calls); // their mute stays
        }

        [Fact]
        public async Task Resuming_before_the_mute_read_answers_leaves_the_viewers_mute()
        {
            var (c, _, _, s, _) = await OnSonosSlow();
            s.Mute = new TaskCompletionSource<bool?>();
            c.TogglePause();
            c.TogglePause();
            s.ReportMute(true);

            Assert.DoesNotContain("mute off", s.Calls);
            Assert.False(c.IsPaused);
        }

        [Fact]
        public async Task A_pause_mute_is_remembered_until_it_is_undone()
        {
            var (c, _, t, s, _, _) = await OnSonos();
            var memory = new FakeMemory();
            c.PauseMemory = memory;

            c.TogglePause();
            Assert.Equal(new SonosPause(s.LastUri!, Unmute: true), memory.Saved);
            c.TogglePause();
            Assert.Null(memory.Saved);

            c.TogglePause();
            c.ListenOnTv();
            Assert.Null(memory.Saved);

            var (c2, _, t2, _, _, _) = await OnSonos();
            var memory2 = new FakeMemory();
            c2.PauseMemory = memory2;
            c2.TogglePause();
            t2.Advance(PlaybackController.SonosPausedStopAfter);
            Assert.Null(memory2.Saved);
        }

        [Fact]
        public void A_speaker_left_paused_by_a_restart_is_stopped_and_unmuted_when_found()
        {
            var (c, _, _, _, _, _) = Build(speaker: false);
            var s = new FakeSpeaker { Muted = true, Reports = (SonosState.Playing, "x-rincon-mp3radio://192.168.1.5:9981/sonos/701") };
            var memory = new FakeMemory { Saved = new SonosPause("x-rincon-mp3radio://192.168.1.5:9981/sonos/701", Unmute: true) };
            c.PauseMemory = memory;

            c.Speaker = s;

            Assert.Equal(new[] { "state", "stop", "mute off" }, s.Calls);
            Assert.False(s.Muted);
            Assert.Null(memory.Saved);

            // Playing something else now (someone used the Sonos app): not Baird's to stop.
            var (c2, _, _, _, _, _) = Build(speaker: false);
            var s2 = new FakeSpeaker { Muted = true, Reports = (SonosState.Playing, "x-sonos-spotify:x") };
            c2.PauseMemory = new FakeMemory { Saved = new SonosPause("x-rincon-mp3radio://192.168.1.5:9981/sonos/701", Unmute: true) };
            c2.Speaker = s2;
            Assert.Equal(new[] { "state" }, s2.Calls);
            Assert.Null(c2.PauseMemory.Load());
        }

        [Fact]
        public void Pausing_the_tv_mid_hand_over_says_it_stays_on_the_tv()
        {
            var (c, e, _, s, _, notices) = OnTvSlowToStart();
            _ = c.ListenOnSonosAsync();

            c.TogglePause();

            Assert.False(c.SonosConnecting);
            Assert.Equal(new[] { SonosWords.StayingOnTv }, notices);
            Assert.Contains("pause", e.Calls);
            Assert.Equal("stop", s.Calls.Last());
        }
    }
}
