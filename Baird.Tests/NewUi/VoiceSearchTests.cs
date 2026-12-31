using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Baird.NewUi.Core;
using Baird.Services;
using Xunit;

namespace Baird.Tests.NewUi
{
    public class VoiceSearchTests
    {
        private sealed class Speech : ISpeechToTextService
        {
            public readonly List<string> Calls = new();
            public string? Heard = "loki";
            public Task StartRecordingAsync() { Calls.Add("start"); return Task.CompletedTask; }
            public Task<string?> StopAndTranscribeAsync() { Calls.Add("stop"); return Task.FromResult(Heard); }
        }

        private sealed class Slow : ISpeechToTextService
        {
            public readonly Queue<TaskCompletionSource<string?>> Transcripts = new();
            public bool MicFails;
            public Task StartRecordingAsync() => MicFails ? Task.FromException(new System.InvalidOperationException("no mic")) : Task.CompletedTask;
            public Task<string?> StopAndTranscribeAsync()
            {
                var t = new TaskCompletionSource<string?>();
                Transcripts.Enqueue(t);
                return t.Task;
            }
        }

        private static VoiceSearch Hinting(Slow speech, List<string?> hints, System.TimeSpan? limit = null) =>
            new(speech, _ => { }, _ => Task.CompletedTask, _ => Task.CompletedTask, _ => { }, new VoiceHint(hints.Add), hintLimit: limit);

        private static async Task UntilCleared(List<string?> hints)
        {
            var deadline = System.DateTime.UtcNow.AddSeconds(5);
            while (hints.LastOrDefault("") != null)
            {
                Assert.True(System.DateTime.UtcNow < deadline, "timed out");
                await Task.Delay(10);
            }
        }

        [Fact]
        public async Task Listening_stays_up_while_the_key_is_held()
        {
            var hints = new List<string?>();

            await Hinting(new Slow(), hints).PressAsync();

            Assert.Equal(new[] { "Listening…" }, hints);
        }

        [Fact]
        public async Task A_transcription_that_never_ends_does_not_leave_the_hint_up()
        {
            var hints = new List<string?>();
            var voice = Hinting(new Slow(), hints, System.TimeSpan.FromMilliseconds(50));
            await voice.PressAsync();

            _ = voice.ReleaseAsync();

            await UntilCleared(hints);
        }

        [Fact]
        public async Task A_release_that_never_comes_does_not_leave_the_hint_up()
        {
            var hints = new List<string?>();

            await Hinting(new Slow(), hints, System.TimeSpan.FromMilliseconds(50)).PressAsync();

            await UntilCleared(hints);
        }

        [Fact]
        public async Task An_earlier_request_finishing_leaves_the_newer_press_listening()
        {
            var speech = new Slow(); var hints = new List<string?>();
            var voice = Hinting(speech, hints);
            await voice.PressAsync();
            var first = voice.ReleaseAsync();
            await voice.PressAsync();

            speech.Transcripts.Dequeue().SetResult("tv off");
            await first;

            Assert.Equal("Listening…", hints.Last());
        }

        [Fact]
        public async Task A_microphone_that_fails_takes_the_hint_away()
        {
            var hints = new List<string?>();

            await Hinting(new Slow { MicFails = true }, hints).PressAsync();

            Assert.Equal(new[] { "Listening…", null }, hints);
        }

        private static Task NeverPlays(string query) => throw new Xunit.Sdk.XunitException($"Played {query}");

        private static Task NoPower(bool on) => throw new Xunit.Sdk.XunitException($"Turned the TV {(on ? "on" : "off")}");

        [Theory]
        [InlineData("loki", new[] { "power on", "search loki" })]
        [InlineData("play loki", new[] { "power on", "play loki" })]
        [InlineData("tv off", new[] { "Turning the TV off", "power off" })]
        [InlineData("tv on", new[] { "Turning the TV on", "power on" })]
        [InlineData("play", new[] { "Sorry, I didn't catch that." })]
        public async Task A_command_turns_the_tv_on_before_it_is_acted_on(string heard, string[] expected)
        {
            var did = new List<string>();
            var voice = new VoiceSearch(new Speech { Heard = heard },
                q => did.Add($"search {q}"),
                q => { did.Add($"play {q}"); return Task.CompletedTask; },
                on => { did.Add(on ? "power on" : "power off"); return Task.CompletedTask; },
                did.Add,
                new VoiceHint(_ => { }));

            await voice.PressAsync();
            await voice.ReleaseAsync();

            Assert.Equal(expected, did);
        }

        [Theory]
        [InlineData("loki", new[] { "Voice key: heard \"loki\" → search \"loki\"" })]
        [InlineData("play Loki.", new[] { "Voice key: heard \"play Loki.\" → play \"Loki\"" })]
        [InlineData("play", new[] { "Voice key: heard \"play\" → not understood", "Sorry, I didn't catch that." })]
        [InlineData(" ", new[] { "Voice key: heard nothing", "Sorry, I didn't catch that. Hold the voice button and try again." })]
        public async Task What_the_voice_key_heard_is_logged(string heard, string[] expected)
        {
            var log = new VoiceLog();
            var voice = new VoiceSearch(new Speech { Heard = heard }, _ => { }, _ => Task.CompletedTask, _ => Task.CompletedTask, _ => { }, new VoiceHint(_ => { }), log);

            await voice.PressAsync();
            await voice.ReleaseAsync();

            Assert.Equal(expected, log.Entries.Select(e => e.Text));
        }

        [Fact]
        public async Task Holding_the_key_and_saying_play_plays_it()
        {
            var speech = new Speech { Heard = "Play Loki." }; var said = new List<string>(); var played = new List<string>(); var status = new List<string>();
            var voice = new VoiceSearch(speech, said.Add, q => { played.Add(q); return Task.CompletedTask; }, _ => Task.CompletedTask, status.Add, new VoiceHint(_ => { }));
            await voice.PressAsync();
            await voice.ReleaseAsync();
            Assert.Equal(new[] { "Loki" }, played);
            Assert.Empty(said);
        }

        [Fact]
        public async Task A_command_with_nothing_to_act_on_says_so()
        {
            var speech = new Speech { Heard = "play" }; var said = new List<string>(); var status = new List<string>();
            var voice = new VoiceSearch(speech, said.Add, NeverPlays, NoPower, status.Add, new VoiceHint(_ => { }));
            await voice.PressAsync();
            await voice.ReleaseAsync();
            Assert.Empty(said);
            Assert.Contains("Sorry, I didn't catch that.", status);
        }

        [Fact]
        public async Task Holding_the_voice_key_records_and_letting_go_searches_for_what_was_said()
        {
            var speech = new Speech(); var said = new List<string>(); var hints = new List<string?>();
            var voice = new VoiceSearch(speech, said.Add, NeverPlays, _ => Task.CompletedTask, _ => { }, new VoiceHint(hints.Add));
            await voice.PressAsync();
            await voice.PressAsync(); // key repeat while held: still one recording
            await voice.ReleaseAsync();
            Assert.Equal(new[] { "start", "stop" }, speech.Calls);
            Assert.Equal(new[] { "loki" }, said);
            Assert.Equal(new[] { "Listening…", "Working it out…", null }, hints);
        }

        [Theory]
        [InlineData("play loki", new[] { "hint Listening…", "hint Working it out…", "play Loki", "hint -" })]
        [InlineData("tv off", new[] { "hint Listening…", "hint Working it out…", "hint -", "Turning the TV off", "power off" })]
        [InlineData(" ", new[] { "hint Listening…", "hint Working it out…", "Sorry, I didn't catch that. Hold the voice button and try again.", "hint -" })]
        public async Task Letting_go_of_the_key_shows_it_is_working_until_done(string heard, string[] expected)
        {
            var did = new List<string>();
            var voice = new VoiceSearch(new Speech { Heard = heard }, q => did.Add($"search {q}"),
                q => { did.Add($"play {(q == "loki" ? "Loki" : q)}"); return Task.CompletedTask; },
                on => { if (!on) did.Add("power off"); return Task.CompletedTask; },
                did.Add, new VoiceHint(h => did.Add($"hint {h ?? "-"}")));

            await voice.PressAsync();
            await voice.ReleaseAsync();

            Assert.Equal(expected, did);
        }

        [Theory]
        [InlineData("play loki")]
        [InlineData("tv off")]
        public async Task A_failed_action_apologises_and_takes_the_hint_away(string heard)
        {
            var hints = new List<string?>(); var status = new List<string>();
            static Task Offline<T>(T _) => Task.FromException(new System.InvalidOperationException("offline"));
            var voice = new VoiceSearch(new Speech { Heard = heard }, _ => { }, Offline, Offline, status.Add, new VoiceHint(hints.Add));
            await voice.PressAsync();

            await voice.ReleaseAsync();

            Assert.Equal("Sorry, something went wrong.", status.Last());
            Assert.Null(hints.Last());
        }

        [Fact]
        public async Task One_request_finishing_leaves_anothers_working_hint_up()
        {
            var speech = new Slow(); var hints = new List<string?>();
            var voice = Hinting(speech, hints);
            await voice.PressAsync();
            var first = voice.ReleaseAsync();
            await voice.PressAsync();
            var second = voice.ReleaseAsync();

            speech.Transcripts.Dequeue().SetResult("play loki");
            await first;
            Assert.Equal("Working it out…", hints.Last());

            speech.Transcripts.Dequeue().SetResult("play loki");
            await second;
            Assert.Null(hints.Last());
        }

        [Fact]
        public async Task Nothing_heard_says_so_and_searches_nothing()
        {
            var speech = new Speech { Heard = "  " }; var said = new List<string>(); var status = new List<string>();
            var voice = new VoiceSearch(speech, said.Add, NeverPlays, NoPower, status.Add, new VoiceHint(_ => { }));
            await voice.PressAsync();
            await voice.ReleaseAsync();
            Assert.Empty(said);
            Assert.Contains(status, s => s.Contains("didn't catch"));
        }
    }
}
