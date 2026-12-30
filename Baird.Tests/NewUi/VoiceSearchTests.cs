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
                m => { if (m != "Listening…") did.Add(m); },
                _ => { });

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
            var voice = new VoiceSearch(new Speech { Heard = heard }, _ => { }, _ => Task.CompletedTask, _ => Task.CompletedTask, _ => { }, _ => { }, log);

            await voice.PressAsync();
            await voice.ReleaseAsync();

            Assert.Equal(expected, log.Entries.Select(e => e.Text));
        }

        [Fact]
        public async Task Holding_the_key_and_saying_play_plays_it()
        {
            var speech = new Speech { Heard = "Play Loki." }; var said = new List<string>(); var played = new List<string>(); var status = new List<string>();
            var voice = new VoiceSearch(speech, said.Add, q => { played.Add(q); return Task.CompletedTask; }, _ => Task.CompletedTask, status.Add, _ => { });
            await voice.PressAsync();
            await voice.ReleaseAsync();
            Assert.Equal(new[] { "Loki" }, played);
            Assert.Empty(said);
        }

        [Fact]
        public async Task A_command_with_nothing_to_act_on_says_so()
        {
            var speech = new Speech { Heard = "play" }; var said = new List<string>(); var status = new List<string>();
            var voice = new VoiceSearch(speech, said.Add, NeverPlays, NoPower, status.Add, _ => { });
            await voice.PressAsync();
            await voice.ReleaseAsync();
            Assert.Empty(said);
            Assert.Contains("Sorry, I didn't catch that.", status);
        }

        [Fact]
        public async Task Holding_the_voice_key_records_and_letting_go_searches_for_what_was_said()
        {
            var speech = new Speech(); var said = new List<string>(); var status = new List<string>();
            var voice = new VoiceSearch(speech, said.Add, NeverPlays, _ => Task.CompletedTask, status.Add, _ => { });
            await voice.PressAsync();
            await voice.PressAsync(); // key repeat while held: still one recording
            await voice.ReleaseAsync();
            Assert.Equal(new[] { "start", "stop" }, speech.Calls);
            Assert.Equal(new[] { "loki" }, said);
            Assert.Contains("Listening…", status);
        }

        [Theory]
        [InlineData("play loki", new[] { "Listening…", "hint Working it out…", "play Loki", "hint -" })]
        [InlineData("tv off", new[] { "Listening…", "hint Working it out…", "hint -", "Turning the TV off", "power off", "hint -" })]
        [InlineData(" ", new[] { "Listening…", "hint Working it out…", "Sorry, I didn't catch that. Hold the voice button and try again.", "hint -" })]
        public async Task Letting_go_of_the_key_shows_it_is_working_until_done(string heard, string[] expected)
        {
            var did = new List<string>();
            var voice = new VoiceSearch(new Speech { Heard = heard }, q => did.Add($"search {q}"),
                q => { did.Add($"play {(q == "loki" ? "Loki" : q)}"); return Task.CompletedTask; },
                on => { if (!on) did.Add("power off"); return Task.CompletedTask; },
                did.Add, h => did.Add($"hint {h ?? "-"}"));

            await voice.PressAsync();
            await voice.ReleaseAsync();

            Assert.Equal(expected, did);
        }

        [Fact]
        public async Task A_failed_action_still_takes_the_hint_away()
        {
            var hints = new List<string?>();
            var voice = new VoiceSearch(new Speech { Heard = "play loki" }, _ => { }, _ => Task.FromException(new System.InvalidOperationException("offline")),
                _ => Task.CompletedTask, _ => { }, hints.Add);
            await voice.PressAsync();

            await Assert.ThrowsAsync<System.InvalidOperationException>(voice.ReleaseAsync);

            Assert.Equal(new[] { "Working it out…", null }, hints);
        }

        [Fact]
        public async Task Nothing_heard_says_so_and_searches_nothing()
        {
            var speech = new Speech { Heard = "  " }; var said = new List<string>(); var status = new List<string>();
            var voice = new VoiceSearch(speech, said.Add, NeverPlays, NoPower, status.Add, _ => { });
            await voice.PressAsync();
            await voice.ReleaseAsync();
            Assert.Empty(said);
            Assert.Contains(status, s => s.Contains("didn't catch"));
        }
    }
}
