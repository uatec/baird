using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Baird.NewUi.Model;
using Baird.NewUi.Playback;
using Baird.NewUi.Remote;
using Baird.Services.Sonos;
using Xunit;

namespace Baird.Tests.NewUi
{
    public class SonosFinderTests
    {
        private sealed class Rig
        {
            public readonly PlaybackControllerTests.FakeTimers Timers = new();
            public readonly List<DateTimeOffset> Attempts = new();
            public readonly List<ISonosSpeaker> Found = new();
            public readonly List<string> Logs = new();
            public ISonosSpeaker? Answer;
            public readonly SonosFinder Finder;

            public Rig()
            {
                Finder = new SonosFinder(() => { Attempts.Add(Timers.Now); return Task.FromResult(Answer); }, Timers, () => Timers.Now, Found.Add, Logs.Add);
            }
        }

        [Fact]
        public void Retries_on_schedule_until_found_then_stops()
        {
            var r = new Rig();
            r.Finder.Start();
            Assert.Single(r.Attempts);                       // at once

            r.Timers.Advance(TimeSpan.FromSeconds(9));
            Assert.Single(r.Attempts);
            r.Timers.Advance(TimeSpan.FromSeconds(1));
            Assert.Equal(2, r.Attempts.Count);               // 10 s
            r.Timers.Advance(TimeSpan.FromSeconds(30));
            Assert.Equal(3, r.Attempts.Count);               // then 30 s
            r.Timers.Advance(TimeSpan.FromMinutes(4));
            Assert.Equal(3, r.Attempts.Count);
            r.Timers.Advance(TimeSpan.FromMinutes(1));
            Assert.Equal(4, r.Attempts.Count);               // then every 5 minutes
            r.Timers.Advance(TimeSpan.FromMinutes(5));
            Assert.Equal(5, r.Attempts.Count);
            Assert.Empty(r.Found);
            Assert.Single(r.Logs, l => l.Contains("none found"));   // said once, not at every retry

            var speaker = new PlaybackControllerSonosTests.FakeSpeaker();
            r.Answer = speaker;
            r.Timers.Advance(TimeSpan.FromMinutes(5));
            Assert.Equal(new ISonosSpeaker[] { speaker }, r.Found);
            Assert.Contains(r.Logs, l => l.Contains("found Living Room"));

            r.Timers.Advance(TimeSpan.FromHours(1));
            r.Finder.Nudge();
            Assert.Equal(6, r.Attempts.Count);               // no more looking once found
            Assert.Single(r.Found);
        }

        [Fact]
        public void A_radio_starting_looks_again_at_most_once_a_minute()
        {
            var r = new Rig();
            r.Finder.Start();
            r.Timers.Advance(TimeSpan.FromSeconds(10));
            r.Timers.Advance(TimeSpan.FromSeconds(30));
            Assert.Equal(3, r.Attempts.Count);               // now waiting 5 minutes

            r.Finder.Nudge();
            Assert.Equal(3, r.Attempts.Count);               // the last look was under a minute ago
            r.Timers.Advance(TimeSpan.FromSeconds(59));
            r.Finder.Nudge();
            Assert.Equal(3, r.Attempts.Count);
            r.Timers.Advance(TimeSpan.FromSeconds(1));
            r.Finder.Nudge();
            Assert.Equal(4, r.Attempts.Count);               // a minute on: looks now, well before the 5-minute look
            r.Finder.Nudge();
            Assert.Equal(4, r.Attempts.Count);
        }

        [Fact]
        public void Setting_the_speaker_tells_the_phone()
        {
            var rig = HomeScreenTests.Context();
            var radio = new Channel("r2", "702", "BBC Radio 2", null, "http://tvh/702", IsRadio: true, SonosUrl: "http://tvh/sonos/702");
            rig.Ctx.PlayLive(radio);
            rig.Timers.Advance(PlaybackController.TuneDebounce + TimeSpan.FromMilliseconds(1));
            rig.Engine.IsAudioOnly = true;
            rig.Engine.Loaded();
            var source = new ShellNowPlaying(rig.Ctx, () => true, () => null);
            source.Capture();
            Assert.Null(source.Snapshot!.ListenOn);

            var changes = 0;
            rig.Ctx.Playback.Changed += () => changes++;
            rig.Ctx.Playback.Speaker = new PlaybackControllerSonosTests.FakeSpeaker();
            Assert.Equal(1, changes);
            Assert.Equal("Listen on Living Room", source.Snapshot!.ListenOn); // taken again on the change, no push needed
        }
    }
}
