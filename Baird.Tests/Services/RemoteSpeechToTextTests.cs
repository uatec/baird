using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Baird.Services;
using Xunit;

namespace Baird.Tests.Services
{
    public class RemoteSpeechToTextTests : IDisposable
    {
        private readonly string _wav = Path.Combine(Path.GetTempPath(), $"baird-remote-{Guid.NewGuid():N}.wav");
        private Uri? _asked;
        private string _sent = "";

        public RemoteSpeechToTextTests() => File.WriteAllText(_wav, "RIFFaudio");

        public void Dispose() => File.Delete(_wav);

        private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> answer) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => answer(request, ct);
        }

        private RemoteSpeechToText Remote(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> answer,
            TimeSpan? timeout = null, string server = "http://practical.local:8000") =>
            new(new HttpClient(new Handler(answer)), new Uri(server), "the-model", timeout ?? TimeSpan.FromSeconds(5));

        private RemoteSpeechToText Answering(string body, HttpStatusCode status = HttpStatusCode.OK) => Remote(async (request, ct) =>
        {
            _asked = request.RequestUri;
            _sent = await request.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(status) { Content = new StringContent(body) };
        });

        private Task<RemoteResult> Ask(RemoteSpeechToText remote, string prompt = "Hey Holly, play") =>
            remote.TranscribeAsync(_wav, prompt, CancellationToken.None);

        [Fact]
        public async Task Returns_the_text()
        {
            var result = await Ask(Answering("{\"text\":\" Hey Holly, play Red Dwarf.\"}"));

            Assert.Equal(new RemoteResult("Hey Holly, play Red Dwarf.", null), result);
            Assert.Equal("http://practical.local:8000/v1/audio/transcriptions", _asked!.AbsoluteUri);
        }

        [Fact]
        public async Task Sends_the_prompt_language_and_model()
        {
            await Ask(Answering("{\"text\":\"x\"}"), "Hey Holly, play, Red Dwarf");

            foreach (var (name, value) in new[] { ("language", "en"), ("prompt", "Hey Holly, play, Red Dwarf"), ("model", "the-model"), ("response_format", "json") })
                Assert.Matches($"name=\"?{name}\"?\r\n\r\n{value}\r\n", _sent);
            Assert.Matches("name=\"?file\"?; filename=", _sent);
            Assert.Contains("RIFFaudio", _sent);
        }

        [Fact]
        public async Task Times_out_after_the_timeout()
        {
            var remote = Remote(async (_, ct) =>
            {
                await Task.Delay(TimeSpan.FromSeconds(10), ct);
                return new HttpResponseMessage();
            }, TimeSpan.FromMilliseconds(50));
            var took = Stopwatch.StartNew();

            var result = await Ask(remote);

            Assert.Equal(new RemoteResult(null, "timed out"), result);
            Assert.True(took.Elapsed < TimeSpan.FromSeconds(1), $"took {took.Elapsed}");
        }

        [Fact]
        public async Task Server_error_is_a_failure() =>
            Assert.Equal(new RemoteResult(null, "HTTP 500"), await Ask(Answering("{\"text\":\"x\"}", HttpStatusCode.InternalServerError)));

        [Theory]
        [InlineData("")]
        [InlineData("<html>")]
        [InlineData("{}")]
        [InlineData("[1]")]
        [InlineData("{\"text\":3}")]
        [InlineData("{\"text\":\"  \"}")]
        public async Task Empty_or_non_json_is_a_failure(string body) =>
            Assert.Equal(new RemoteResult(null, "no text"), await Ask(Answering(body)));

        [Fact]
        public async Task A_refused_connection_is_a_failure_saying_why() =>
            Assert.Equal(new RemoteResult(null, "Connection refused"),
                await Ask(Remote((_, _) => throw new HttpRequestException("Connection refused"))));

        [Theory]
        [InlineData("http://192.168.1.10:8000", "http://192.168.1.10:8000/")]
        [InlineData(" https://practical/speech/ ", "https://practical/speech/")]
        [InlineData("practical:8000", null)]
        [InlineData("192.168.1.10", null)]
        [InlineData("/srv/speech", null)]
        [InlineData("", null)]
        [InlineData(null, null)]
        public void Only_an_absolute_http_address_is_a_server(string? setting, string? server) =>
            Assert.Equal(server, RemoteSpeechToText.ServerFrom(setting)?.AbsoluteUri);
    }
}
