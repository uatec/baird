using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Baird.Services;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Baird.Tests.Services
{
    public class WhisperSpeechToTextServiceTests
    {
        [Theory]
        [InlineData(null, 2)]
        [InlineData("", 2)]
        [InlineData("lots", 2)]
        [InlineData("3", 3)]
        [InlineData("0", 1)]
        [InlineData("16", 4)]
        public void The_thread_count_comes_from_the_setting_within_1_to_4(string? setting, int threads) =>
            Assert.Equal(threads, WhisperSpeechToTextService.ThreadsFrom(setting));

        // The Homebrew release runs Baird from ~/.cache/baird while Whisper's native files stay in its libexec, which the
        // launcher puts on LD_LIBRARY_PATH: Whisper.net only looks beside the program, so it must be told where they are.
        private const string Libexec = "/home/linuxbrew/.linuxbrew/Cellar/baird/0.0.382/libexec";
        private static readonly string InLibexec = Libexec + "/runtimes/linux-arm64/libggml-whisper.so";

        [Fact]
        public void Whispers_files_beside_the_program_need_no_help() =>
            Assert.Null(WhisperSpeechToTextService.NativeLibraryRoot("/app", Libexec, "linux-arm64",
                f => f == "/app/runtimes/linux-arm64/libggml-whisper.so" || f == InLibexec));

        [Fact]
        public void Whispers_files_are_found_on_the_library_path() =>
            Assert.Equal(Libexec + "/", WhisperSpeechToTextService.NativeLibraryRoot("/home/uatec/.cache/baird", "/usr/lib:" + Libexec + ":", "linux-arm64",
                f => f == InLibexec));

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("/usr/lib")]
        public void Nowhere_to_find_them_leaves_Whisper_to_look_for_itself(string? libraryPath) =>
            Assert.Null(WhisperSpeechToTextService.NativeLibraryRoot("/home/uatec/.cache/baird", libraryPath, "linux-arm64", f => f == InLibexec));

        private sealed class Answer(HttpStatusCode status, string body) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
                Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
        }

        /// <summary>A service with no local model, asking a voice server that answers like this.</summary>
        private static async Task<(string? Heard, List<string> Recognised)> Transcribe(HttpStatusCode status, string body, Func<string>? prompt = null)
        {
            var wav = Path.Combine(Path.GetTempPath(), $"baird-stt-{Guid.NewGuid():N}.wav");
            File.WriteAllText(wav, "RIFFaudio");
            try
            {
                using var speech = new WhisperSpeechToTextService(new ConfigurationBuilder().Build())
                {
                    Remote = new RemoteSpeechToText(new HttpClient(new Answer(status, body)), new Uri("http://practical.local:8000"), "m", TimeSpan.FromSeconds(5)),
                    Prompt = prompt,
                };
                var recognised = new List<string>();
                speech.Recognised += recognised.Add;
                return (await speech.TranscribeFileAsync(wav), recognised);
            }
            finally { File.Delete(wav); }
        }

        [Fact]
        public async Task What_the_remote_heard_is_the_answer()
        {
            var (heard, recognised) = await Transcribe(HttpStatusCode.OK, "{\"text\":\"Play Bluey.\"}");

            Assert.Equal("Play Bluey.", heard);
            Assert.Matches(@"^practical\.local, \d+\.\d s$", Assert.Single(recognised));
        }

        [Fact]
        public async Task Falls_back_to_the_Pi_when_the_remote_fails()
        {
            var (heard, recognised) = await Transcribe(HttpStatusCode.InternalServerError, "");

            Assert.Null(heard); // there is no local model here
            Assert.Matches(@"^Pi, \d+\.\d s \(practical\.local: HTTP 500\)$", Assert.Single(recognised));
        }

        [Fact]
        public async Task A_prompt_that_cannot_be_built_falls_back_too()
        {
            var (_, recognised) = await Transcribe(HttpStatusCode.OK, "{\"text\":\"x\"}", () => throw new InvalidOperationException("no titles"));

            Assert.Contains("practical.local: no titles", Assert.Single(recognised));
        }
    }
}
