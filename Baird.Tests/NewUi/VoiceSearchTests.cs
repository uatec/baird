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

        [Theory]
        [InlineData("loki", new[] { "Voice key: heard \"loki\" → search \"loki\"" })]
        [InlineData("play Loki.", new[] { "Voice key: heard \"play Loki.\" → play \"Loki\"" })]
        [InlineData("play", new[] { "Voice key: heard \"play\" → not understood", "Sorry, I didn't catch that." })]
        [InlineData(" ", new[] { "Voice key: heard nothing", "Sorry, I didn't catch that. Hold the voice button and try again." })]
        public async Task What_the_voice_key_heard_is_logged(string heard, string[] expected)
        {
            var log = new VoiceLog();
            var voice = new VoiceSearch(new Speech { Heard = heard }, _ => { }, _ => Task.CompletedTask, _ => { }, log);

            await voice.PressAsync();
            await voice.ReleaseAsync();

            Assert.Equal(expected, log.Entries.Select(e => e.Text));
        }

        [Fact]
        public async Task Holding_the_key_and_saying_play_plays_it()
        {
            var speech = new Speech { Heard = "Play Loki." }; var said = new List<string>(); var played = new List<string>(); var status = new List<string>();
            var voice = new VoiceSearch(speech, said.Add, q => { played.Add(q); return Task.CompletedTask; }, status.Add);
            await voice.PressAsync();
            await voice.ReleaseAsync();
            Assert.Equal(new[] { "Loki" }, played);
            Assert.Empty(said);
        }

        [Fact]
        public async Task A_command_with_nothing_to_act_on_says_so()
        {
            var speech = new Speech { Heard = "play" }; var said = new List<string>(); var status = new List<string>();
            var voice = new VoiceSearch(speech, said.Add, NeverPlays, status.Add);
            await voice.PressAsync();
            await voice.ReleaseAsync();
            Assert.Empty(said);
            Assert.Contains("Sorry, I didn't catch that.", status);
        }

        [Fact]
        public async Task Holding_the_voice_key_records_and_letting_go_searches_for_what_was_said()
        {
            var speech = new Speech(); var said = new List<string>(); var status = new List<string>();
            var voice = new VoiceSearch(speech, said.Add, NeverPlays, status.Add);
            await voice.PressAsync();
            await voice.PressAsync(); // key repeat while held: still one recording
            await voice.ReleaseAsync();
            Assert.Equal(new[] { "start", "stop" }, speech.Calls);
            Assert.Equal(new[] { "loki" }, said);
            Assert.Contains("Listening…", status);
        }

        [Fact]
        public async Task Nothing_heard_says_so_and_searches_nothing()
        {
            var speech = new Speech { Heard = "  " }; var said = new List<string>(); var status = new List<string>();
            var voice = new VoiceSearch(speech, said.Add, NeverPlays, status.Add);
            await voice.PressAsync();
            await voice.ReleaseAsync();
            Assert.Empty(said);
            Assert.Contains(status, s => s.Contains("didn't catch"));
        }
    }
}
