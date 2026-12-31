using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Baird.NewUi.Core;
using Baird.NewUi.Playback;
using Baird.Services;
using Xunit;

namespace Baird.Tests.NewUi
{
    public class VoiceHintTests
    {
        private static readonly TimeSpan Long = TimeSpan.FromMinutes(5);
        private readonly List<string?> _shown = new();

        [Fact]
        public void The_newest_live_lease_is_shown_and_each_takes_away_only_its_own()
        {
            var hint = new VoiceHint(_shown.Add);
            var first = hint.Take("one", Long);
            var second = hint.Take("two", Long);
            first.Update("one again", Long);
            second.Dispose();
            second.Dispose();
            first.Dispose();
            first.Update("too late", Long);

            Assert.Equal(new[] { "one", "two", "one again", null }, _shown);
        }

        [Fact]
        public void A_delay_that_ends_after_its_lease_was_renewed_clears_nothing()
        {
            var delays = new List<TaskCompletionSource>();
            var expired = 0;
            var hint = new VoiceHint(_shown.Add, (_, _) => { delays.Add(new TaskCompletionSource()); return delays[^1].Task; });
            var lease = hint.Take("Listening…", Long, () => expired++);
            lease.Update("Working it out…", Long, () => expired++);

            delays[0].SetResult(); // the first limit, ending despite having been cancelled

            Assert.True(lease.IsLive);
            Assert.Equal(0, expired);
            delays[1].SetResult();
            Assert.False(lease.IsLive);
            Assert.Equal(1, expired);
            Assert.Null(_shown.Last());
        }

        private sealed class Duck : IVoiceDuck
        {
            public Task DuckAsync() => Task.CompletedTask;
            public Task RestoreAsync() => Task.CompletedTask;
        }

        private sealed class Speech : ISpeechToTextService
        {
            public Task StartRecordingAsync() => Task.CompletedTask;
            public Task<string?> StopAndTranscribeAsync() => Task.FromResult<string?>("find loki");
        }

        private (WakeSession Wake, VoiceSearch Key) Both()
        {
            var hint = new VoiceHint(_shown.Add);
            return (new WakeSession(new Duck(), _ => Task.FromResult<string?>("find loki"), _ => Task.CompletedTask, _ => { },
                    _ => Task.CompletedTask, _ => { }, hint, Long),
                new VoiceSearch(new Speech(), _ => { }, _ => Task.CompletedTask, _ => Task.CompletedTask, _ => { }, hint));
        }

        [Fact]
        public async Task The_voice_key_finishing_leaves_the_wakes_hint()
        {
            var (wake, key) = Both();
            await wake.WokeAsync();
            await key.PressAsync();

            await key.ReleaseAsync();

            Assert.Equal("Listening…", _shown.Last());
            await wake.HeardAsync("said.wav");
            Assert.Null(_shown.Last());
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task The_wake_finishing_leaves_the_voice_keys_hint(bool heard)
        {
            var (wake, key) = Both();
            await key.PressAsync();
            await wake.WokeAsync();

            await (heard ? wake.HeardAsync("said.wav") : wake.NothingAsync());

            Assert.Equal("Listening…", _shown.Last());
            await key.ReleaseAsync();
            Assert.Null(_shown.Last());
        }
    }
}
