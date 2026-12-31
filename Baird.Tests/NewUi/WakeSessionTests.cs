using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Baird.NewUi.Core;
using Baird.NewUi.Playback;
using Xunit;

namespace Baird.Tests.NewUi
{
    public class WakeSessionTests
    {
        private const string Listening = "hint Listening…";
        private const string WorkingItOut = "hint Working it out…";
        private const string Gone = "hint -";
        private const string Sorry = "toast Sorry, I didn't catch that.";
        private static readonly TimeSpan Never = TimeSpan.FromMinutes(5);

        private sealed class FakeDuck(List<string> log) : IVoiceDuck
        {
            public bool DuckFails;

            public Task DuckAsync()
            {
                log.Add("duck");
                return DuckFails ? Task.FromException(new InvalidOperationException("no sink")) : Task.CompletedTask;
            }

            public Task RestoreAsync()
            {
                log.Add("restore");
                return Task.CompletedTask;
            }
        }

        private readonly List<string> _log = new();
        private readonly FakeDuck _duck;
        private readonly VoiceLog _voiceLog = new();
        private IEnumerable<string> Logged => _voiceLog.Entries.Select(e => e.Text);
        private Func<string, Task<string?>> _transcribe = _ => Task.FromResult<string?>("play loki");
        private Func<string, Task> _play;

        public WakeSessionTests()
        {
            _duck = new FakeDuck(_log);
            _play = query => { _log.Add($"play {query}"); return Task.CompletedTask; };
        }

        private WakeSession Session(TimeSpan? timeout = null, TimeSpan? handlingTimeout = null) => new(
            _duck,
            path => _transcribe(path),
            query => _play(query),
            query => _log.Add($"search {query}"),
            on => { _log.Add(on ? "power on" : "power off"); return Task.CompletedTask; },
            message => _log.Add($"toast {message}"),
            new VoiceHint(text => _log.Add($"hint {text ?? "-"}")),
            timeout ?? Never,
            _voiceLog,
            handlingTimeout);

        private void Hears(string? heard) => _transcribe = _ => Task.FromResult(heard);

        [Fact]
        public async Task Waking_turns_the_sound_down_and_says_it_is_listening()
        {
            await Session().WokeAsync();

            Assert.Equal(new[] { Listening, "duck" }, _log);
        }

        [Fact]
        public async Task A_wake_alone_leaves_the_tv_alone()
        {
            var session = Session();
            await session.WokeAsync();
            await session.NothingAsync();

            Assert.DoesNotContain("power on", _log);
        }

        [Fact]
        public async Task Waking_again_while_busy_does_nothing()
        {
            var session = Session();
            Assert.True(await session.WokeAsync());
            _log.Clear();

            Assert.False(await session.WokeAsync());

            Assert.Empty(_log);
        }

        [Fact]
        public async Task The_recording_is_transcribed_and_the_sound_is_back_before_it_plays()
        {
            string? transcribed = null;
            _transcribe = path => { transcribed = path; return Task.FromResult<string?>("play loki"); };
            var session = Session();
            await session.WokeAsync();
            _log.Clear();

            await session.HeardAsync("/tmp/said.wav");

            Assert.Equal("/tmp/said.wav", transcribed);
            Assert.Equal(new[] { "restore", WorkingItOut, "power on", "play loki", Gone }, _log);
        }

        [Fact]
        public async Task The_sound_is_back_as_soon_as_the_recording_ends_before_the_words_are_understood()
        {
            _transcribe = _ => { _log.Add("transcribe"); return Task.FromResult<string?>("play loki"); };
            var session = Session();
            await session.WokeAsync();
            _log.Clear();

            await session.HeardAsync("said.wav");

            Assert.Equal(new[] { "restore", WorkingItOut, "transcribe", "power on", "play loki", Gone }, _log);
        }

        [Theory]
        [InlineData("find loki", new[] { "power on", "search loki", Gone })]
        [InlineData("tv off", new[] { Gone, "toast Turning the TV off", "power off" })]
        [InlineData("turn on the telly", new[] { Gone, "toast Turning the TV on", "power on" })]
        [InlineData("Simpsons", new[] { Gone, Sorry })]
        [InlineData(null, new[] { Gone, Sorry })]
        public async Task What_was_heard_is_acted_on_or_apologised_for(string? heard, string[] expected)
        {
            Hears(heard);
            var session = Session();
            await session.WokeAsync();
            _log.Clear();

            await session.HeardAsync("said.wav");

            Assert.Equal(new[] { "restore", WorkingItOut }.Concat(expected), _log);
        }

        [Fact]
        public async Task Nothing_said_puts_the_sound_back_and_says_so_briefly()
        {
            var session = Session();
            await session.WokeAsync();
            _log.Clear();

            await session.NothingAsync();
            Assert.Equal(new[] { Gone, "toast Didn't catch that", "restore" }, _log);

            await session.WokeAsync();
            Assert.Contains("duck", _log);
        }

        [Fact]
        public async Task A_recording_without_a_wake_is_still_handled()
        {
            await Session().HeardAsync("said.wav");

            Assert.Equal(new[] { WorkingItOut, "power on", "play loki", Gone }, _log);
        }

        [Fact]
        public async Task Hearing_nothing_back_frees_the_session_and_a_late_recording_still_plays()
        {
            var session = Session(TimeSpan.FromMilliseconds(50));
            await session.WokeAsync();

            await Until(() => _log.Contains("restore"));
            _log.Clear();
            await session.HeardAsync("said.wav");
            Assert.Equal(new[] { WorkingItOut, "power on", "play loki", Gone }, _log);

            _log.Clear();
            await Until(async () =>
            {
                await session.WokeAsync();
                return _log.Contains("duck");
            });
        }

        [Fact]
        public async Task A_transcription_that_never_ends_does_not_keep_the_sound_down()
        {
            _transcribe = _ => new TaskCompletionSource<string?>().Task;
            var session = Session(TimeSpan.FromMilliseconds(50));
            await session.WokeAsync();

            _ = session.HeardAsync("said.wav");

            await Until(() => _log.Contains("restore"));
        }

        [Fact]
        public async Task A_wake_while_a_recording_is_being_handled_is_ignored()
        {
            var playing = new TaskCompletionSource();
            _play = _ => playing.Task;
            var session = Session();
            Assert.True(await session.WokeAsync());
            var old = session.HeardAsync("said.wav");
            _log.Clear();

            Assert.False(await session.WokeAsync());
            Assert.Empty(_log);

            playing.SetResult();
            await old;
            Assert.True(await session.WokeAsync());
        }

        [Fact]
        public async Task The_sound_coming_back_on_time_out_does_not_let_a_second_request_in()
        {
            var transcript = new TaskCompletionSource<string?>();
            var transcriptions = 0;
            _transcribe = _ => { transcriptions++; return transcript.Task; };
            var session = Session(TimeSpan.FromMilliseconds(50));
            await session.WokeAsync();
            var old = session.HeardAsync("said.wav");
            await Until(() => _log.Contains("restore"));
            _log.Clear();

            Assert.False(await session.WokeAsync());
            await session.HeardAsync("another.wav");
            Assert.Empty(_log);
            Assert.Equal(1, transcriptions);

            transcript.SetResult("play loki");
            await old;
            Assert.Equal(new[] { "power on", "play loki", Gone }, _log);
            Assert.True(await session.WokeAsync());
        }

        [Fact]
        public async Task A_failed_transcription_apologises_and_frees_the_session()
        {
            _transcribe = _ => Task.FromException<string?>(new InvalidOperationException("bad wav"));
            var session = Session();
            await session.WokeAsync();
            _log.Clear();

            await session.HeardAsync("said.wav");

            Assert.Equal(new[] { "restore", WorkingItOut, Gone, Sorry }, _log);
            await session.WokeAsync();
            Assert.Contains("duck", _log);
        }

        [Fact]
        public async Task A_failed_play_frees_the_session()
        {
            _play = _ => Task.FromException(new InvalidOperationException("offline"));
            var session = Session();
            await session.WokeAsync();
            _log.Clear();

            await session.HeardAsync("said.wav");

            Assert.Equal(new[] { "restore", WorkingItOut, "power on", Gone, "toast Sorry, something went wrong." }, _log);
            await session.WokeAsync();
            Assert.Contains("duck", _log);
        }

        [Fact]
        public async Task A_failed_duck_is_restored_and_frees_the_session()
        {
            _duck.DuckFails = true;
            var session = Session();

            await session.WokeAsync();
            Assert.Equal(new[] { Listening, "duck", "restore" }, _log);

            _duck.DuckFails = false;
            _log.Clear();
            await session.WokeAsync();
            Assert.Contains("duck", _log);
        }

        [Fact]
        public async Task The_hint_stays_while_a_slow_transcription_outlasts_the_wake()
        {
            var transcript = new TaskCompletionSource<string?>();
            _transcribe = _ => transcript.Task;
            var session = Session(TimeSpan.FromMilliseconds(50));
            await session.WokeAsync();
            var handling = session.HeardAsync("said.wav");

            await Task.Delay(200);
            Assert.DoesNotContain(Gone, _log);

            transcript.SetResult("find loki");
            await handling;
            Assert.Equal(Gone, _log.Last());
        }

        [Fact]
        public async Task A_wake_the_service_never_follows_up_says_nothing_was_caught_at_the_time_out()
        {
            var session = Session(TimeSpan.FromMilliseconds(50));
            await session.WokeAsync();

            await Until(() => _log.Contains("restore"));

            Assert.Equal(new[] { Listening, "duck", Gone, "toast Didn't catch that", "restore" }, _log);
            _log.Clear();
            await session.NothingAsync();
            Assert.DoesNotContain("toast Didn't catch that", _log);
        }

        [Fact]
        public async Task The_hint_is_cleared_when_handling_never_ends()
        {
            _transcribe = _ => new TaskCompletionSource<string?>().Task;
            var session = Session(handlingTimeout: TimeSpan.FromMilliseconds(50));
            await session.WokeAsync();

            _ = session.HeardAsync("said.wav");

            await Until(() => _log.Contains(Gone));
        }

        [Fact]
        public async Task A_failed_duck_still_shows_it_is_listening_until_the_recording_ends()
        {
            _duck.DuckFails = true;
            var session = Session();
            await session.WokeAsync();
            Assert.DoesNotContain(Gone, _log);

            await session.NothingAsync();

            Assert.Contains(Gone, _log);
        }

        [Fact]
        public async Task A_failed_power_change_apologises()
        {
            Hears("tv off");
            var session = new WakeSession(_duck, path => _transcribe(path), _play, _ => { },
                _ => Task.FromException(new InvalidOperationException("no CEC")), message => _log.Add($"toast {message}"),
                new VoiceHint(_ => { }), Never, _voiceLog);

            await session.HeardAsync("said.wav");

            Assert.Equal("toast Sorry, something went wrong.", _log.Last());
        }

        [Fact]
        public async Task A_wake_and_an_ignored_one_are_logged()
        {
            var session = Session();
            await session.WokeAsync();
            await session.WokeAsync();

            Assert.Equal(new[] { "Wake word heard", "Wake word heard while busy — ignored" }, Logged);
        }

        [Theory]
        [InlineData("play loki", new[] { "Heard \"play loki\" → play \"loki\"" })]
        [InlineData("find loki", new[] { "Heard \"find loki\" → search \"loki\"" })]
        [InlineData("TV off", new[] { "Heard \"TV off\" → tv off" })]
        [InlineData("TV on", new[] { "Heard \"TV on\" → tv on" })]
        [InlineData("Simpsons", new[] { "Heard \"Simpsons\" → not understood", "Sorry, I didn't catch that." })]
        [InlineData(null, new[] { "Heard nothing", "Sorry, I didn't catch that." })]
        public async Task What_was_heard_is_logged_with_what_it_meant(string? heard, string[] expected)
        {
            Hears(heard);

            await Session().HeardAsync("said.wav");

            Assert.Equal(expected, Logged);
        }

        [Fact]
        public async Task Nothing_said_is_logged()
        {
            var session = Session();
            await session.WokeAsync();

            await session.NothingAsync();

            Assert.Equal("Nothing said", Logged.Last());
        }

        private static Task Until(Func<bool> done) => Until(() => Task.FromResult(done()));

        private static async Task Until(Func<Task<bool>> done)
        {
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (!await done())
            {
                Assert.True(DateTime.UtcNow < deadline, "timed out");
                await Task.Delay(10);
            }
        }
    }
}
