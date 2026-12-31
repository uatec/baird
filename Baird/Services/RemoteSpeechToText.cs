using System;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Baird.Services
{
    /// <summary>What a speech server made of a recording: its words, or why there are none. Exactly one is set.</summary>
    public sealed record RemoteResult(string? Text, string? Failure);

    /// <summary>
    /// Speech to text on another machine, through an OpenAI-compatible POST /v1/audio/transcriptions (Baird:VoiceServer).
    /// Every way it can go wrong is a <see cref="RemoteResult.Failure"/>, never an exception (unless the caller cancels), so
    /// there is always something to fall back from.
    /// </summary>
    public sealed class RemoteSpeechToText(HttpClient http, Uri server, string model, TimeSpan timeout)
    {
        public const string DefaultModel = "Systran/faster-whisper-small.en";
        public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(5);

        private readonly Uri _endpoint = new(server.AbsoluteUri.TrimEnd('/') + "/v1/audio/transcriptions");

        /// <summary>The server's name without scheme or port, to say who heard a request.</summary>
        public string Host => server.Host;

        /// <summary>The server of the Baird:VoiceServer setting, or null unless it is an absolute http(s) address.</summary>
        public static Uri? ServerFrom(string? setting) =>
            Uri.TryCreate(setting?.Trim(), UriKind.Absolute, out var server) && (server.Scheme == Uri.UriSchemeHttp || server.Scheme == Uri.UriSchemeHttps)
                ? server : null;

        public async Task<RemoteResult> TranscribeAsync(string wavPath, string prompt, CancellationToken ct)
        {
            // Covers the whole exchange: connecting, sending, the server's work and reading its answer.
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(timeout);
            try
            {
                var audio = new ByteArrayContent(await File.ReadAllBytesAsync(wavPath, limit.Token).ConfigureAwait(false));
                audio.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
                using var form = new MultipartFormDataContent
                {
                    { audio, "file", Path.GetFileName(wavPath) },
                    { new StringContent(model), "model" },
                    { new StringContent("en"), "language" },
                    { new StringContent(prompt), "prompt" },
                    { new StringContent("json"), "response_format" },
                };
                using var response = await http.PostAsync(_endpoint, form, limit.Token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode) return new(null, $"HTTP {(int)response.StatusCode}");
                var text = TextOf(await response.Content.ReadAsStringAsync(limit.Token).ConfigureAwait(false));
                return text == null ? new(null, "no text") : new(text, null);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return new(null, "timed out"); }
            catch (Exception ex) when (ex is not OperationCanceledException) { return new(null, ex.Message); }
        }

        /// <summary>The "text" of a {"text": "..."} answer, or null when it has none.</summary>
        private static string? TextOf(string body)
        {
            try
            {
                using var json = JsonDocument.Parse(body);
                if (json.RootElement.ValueKind != JsonValueKind.Object || !json.RootElement.TryGetProperty("text", out var text)
                    || text.ValueKind != JsonValueKind.String) return null;
                var heard = text.GetString()!.Trim();
                return heard.Length == 0 ? null : heard;
            }
            catch (JsonException) { return null; }
        }
    }
}
