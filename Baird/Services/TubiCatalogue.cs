using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Baird.Services
{
    public enum TubiKind { Film, Series, Episode }

    /// <summary>
    /// A Tubi title: a film, a series or an episode. <see cref="Protected"/> says how it plays: false for a clear HLS stream (yt-dlp and
    /// mpv play it), true for Widevine only (the shared browser plays it), null when the listing didn't say (search and the home rows
    /// don't; the title's own content does).
    /// </summary>
    public sealed record TubiTitle(TubiKind Kind, string Id, string Title, string Description, int? Year, double DurationSeconds,
        string? Poster, string? Landscape, bool? Protected = null, string? SeriesId = null, string? SeriesTitle = null, int Season = 0, int Episode = 0)
    {
        /// <summary>The page that plays it (a film's or an episode's); null for a series.</summary>
        public string? PlayUrl => Kind switch
        {
            TubiKind.Film => TubiCatalogue.MoviePageUrl(Id),
            TubiKind.Episode => TubiCatalogue.EpisodePageUrl(Id),
            _ => null,
        };
    }

    /// <summary>A series: its seasons (number and Tubi's label, in Tubi's order) and every episode in them.</summary>
    public sealed record TubiSeries(string Id, string Title, IReadOnlyList<(int Number, string Label)> Seasons, IReadOnlyList<TubiTitle> Episodes);

    /// <summary>One of Tubi's home rows (a "container"): its id ("featured", "drama"), its title and its films and series, in Tubi's order.</summary>
    public sealed record TubiRow(string Id, string Title, IReadOnlyList<TubiTitle> Titles);

    /// <summary>
    /// Tubi's catalogue over plain HTTP, as its website (tubitv.com, GB) uses it; hosts and shapes read from the web bundle
    /// (main.*.js) and measured on 2026-12-25. Every call carries an anonymous Bearer token (no account):
    /// <list type="bullet">
    /// <item><c>POST account…/device/anonymous/signing_key</c> <c>{challenge, version, platform, device_id}</c> answers <c>{id, key}</c>;
    /// <c>POST …/device/anonymous/token</c> <c>{verifier, id, platform, device_id}</c>, signed (<see cref="Sign"/>), answers
    /// <c>{access_token, refresh_token, expires_in}</c> (a day).</item>
    /// <item>Search: <c>GET search…/api/v3/search?search=TERM</c>: <c>contents</c> by id, in the order of <c>containers[0].items</c>.</item>
    /// <item>Home rows: <c>GET tensor-cdn…/api/v8/homescreen?platform=web[&amp;content_mode=movie|tv]</c>: <c>containers</c> (id, title,
    /// type, <c>children</c> ids) and <c>contents</c> by id. "linear" containers are live channels (left out).</item>
    /// <item>A title: <c>GET content-cdn…/api/v3/content?content_id=ID&amp;video_resources[]=…</c>: a film or episode with its
    /// <c>video_resources</c> (<c>hlsv6</c> is clear HLS; <c>hlsv6_widevine_nonclearlead</c>, PlayReady and FairPlay are DRM), or a
    /// series (<c>type</c> "s") whose <c>children</c> are seasons ("a") whose children are its episodes, each with its resources.
    /// Neither search nor the home rows say which titles are DRM; only this does.</item>
    /// </list>
    /// Contents: <c>type</c> "v" (a film or an episode) or "s" (a series; its id starts "0"), <c>title</c>, <c>description</c>,
    /// <c>year</c>, <c>duration</c> (s), <c>posterarts</c>, <c>landscape_images</c>, <c>thumbnails</c>, <c>needs_login</c>.
    /// </summary>
    public sealed class TubiCatalogue
    {
        public const string SiteUrl = "https://tubitv.com";
        public const string AccountUrl = "https://account.production-public.tubi.io";
        public const string SearchApiUrl = "https://search.production-public.tubi.io/api/v3/search";
        public const string HomescreenApiUrl = "https://tensor-cdn.production-public.tubi.io/api/v8/homescreen";
        public const string ContentApiUrl = "https://content-cdn.production-public.tubi.io/api/v3/content";
        public const string Platform = "web";
        public const string Algorithm = "TUBI-HMAC-SHA256";

        /// <summary>The stream kinds asked for: the web player's own list, so the answer says whether a title is clear or DRM.</summary>
        private static readonly string[] VideoResources = { "hlsv6_widevine_nonclearlead", "hlsv6_playready_psshv0", "hlsv6_fairplay", "hlsv6" };

        private readonly HttpClient _http;
        private readonly Func<DateTime> _utcNow;
        private readonly SemaphoreSlim _tokenGate = new(1, 1);
        private (string Token, DateTime Until)? _token;
        private readonly ConcurrentDictionary<string, (DateTime At, IReadOnlyList<TubiRow> Rows)> _rows = new();
        private readonly ConcurrentDictionary<string, (DateTime At, JsonElement Content)> _content = new();

        public TubiCatalogue(HttpClient? http = null, Func<DateTime>? utcNow = null)
        {
            _http = http ?? CreateHttpClient();
            _utcNow = utcNow ?? (() => DateTime.UtcNow);
        }

        private static HttpClient CreateHttpClient()
        {
            var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            http.DefaultRequestHeaders.Add("User-Agent", "Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/155.0.0.0 Safari/537.36");
            return http;
        }

        /// <summary>How long the home rows are kept before Tubi is asked again (the answer is ~800 KB).</summary>
        public TimeSpan RowsLifetime { get; init; } = TimeSpan.FromMinutes(30);
        /// <summary>How long a title's content (whether it's DRM, a series' episodes) is kept.</summary>
        public TimeSpan ContentLifetime { get; init; } = TimeSpan.FromHours(6);

        // ---- URLs -------------------------------------------------------------------------------------------------------------

        public static string MoviePageUrl(string id) => $"{SiteUrl}/movies/{id}";
        public static string EpisodePageUrl(string id) => $"{SiteUrl}/tv-shows/{id}";

        private static readonly Regex PlayPage = new(@"^https?://(www\.)?tubitv\.com/(movies|tv-shows)/(?<id>\d+)(/[^?#]*)?(\?[^#]*)?$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        /// <summary>True for a Tubi film or episode page (/movies/ID, /tv-shows/ID, with or without a slug).</summary>
        public static bool IsTubiUrl(string? url) => url != null && PlayPage.IsMatch(url);

        /// <summary>The film's or episode's id in its page URL.</summary>
        public static bool TryParsePlayUrl(string? url, out string id)
        {
            id = "";
            if (url == null) return false;
            var m = PlayPage.Match(url);
            if (!m.Success) return false;
            id = m.Groups["id"].Value;
            return true;
        }

        /// <summary>A series' id as the content API asks for it: "0" and the number (its own "id", and an episode's series_id, are the number alone).</summary>
        public static string SeriesApiId(string id) => id.StartsWith('0') ? id : "0" + id;

        // ---- The anonymous token --------------------------------------------------------------------------------------------------

        /// <summary>The challenge for a verifier: SHA-256, base64 with "+" and "/" made "-" and "_" (the padding kept), as the website makes it.</summary>
        public static string Challenge(string verifier) =>
            Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(verifier))).Replace('+', '-').Replace('/', '_');

        private static string Sha256Hex(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s))).ToLowerInvariant();

        /// <summary>
        /// The query that signs a POST of <paramref name="body"/> to <paramref name="path"/> with the signing key (base64) Tubi gave:
        /// SigV4 in Tubi's names. The canonical request is the method, the path, an empty query, the one signed header
        /// (<c>content-type:application/json</c>), its name and the body's SHA-256; the key is HMAC'd from "TUBI" + the key by the day
        /// and then "tubi_request"; the signature is the HMAC of "TUBI-HMAC-SHA256", the time and the canonical request's SHA-256.
        /// </summary>
        public static IReadOnlyList<(string Name, string Value)> Sign(string body, string keyBase64, string path, DateTime utc)
        {
            var canonical = $"POST\n{path}\n\ncontent-type:application/json\n\ncontent-type\n{Sha256Hex(body)}";
            var date = utc.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
            var toSign = $"{Algorithm}\n{date}\n{Sha256Hex(canonical)}";
            var key = Encoding.UTF8.GetBytes("TUBI").Concat(Convert.FromBase64String(keyBase64)).ToArray();
            key = HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(date[..8]));
            key = HMACSHA256.HashData(key, Encoding.UTF8.GetBytes("tubi_request"));
            var signature = Convert.ToHexString(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(toSign))).ToLowerInvariant();
            return new[]
            {
                ("X-Tubi-Algorithm", Algorithm), ("X-Tubi-Date", date), ("X-Tubi-Expires", "30"),
                ("X-Tubi-SignedHeaders", "content-type"), ("X-Tubi-Signature", signature),
            };
        }

        private static string Query(IEnumerable<(string Name, string Value)> parts) =>
            string.Join("&", parts.Select(p => $"{Uri.EscapeDataString(p.Name)}={Uri.EscapeDataString(p.Value)}"));

        private async Task<JsonElement> PostAsync(string url, string body, CancellationToken ct)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(body, Encoding.UTF8) };
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json"); // exactly as signed: no charset
            request.Headers.TryAddWithoutValidation("Origin", SiteUrl);
            using var response = await _http.SendAsync(request, ct);
            var text = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode) throw new HttpRequestException($"Tubi's token service answered HTTP {(int)response.StatusCode}.");
            return Parse(text) ?? throw new InvalidOperationException("Tubi's token service sent something that is not JSON.");
        }

        /// <summary>An anonymous token (a fresh one within ten minutes of the last one's end, or when <paramref name="renew"/>).</summary>
        private async Task<string> TokenAsync(bool renew, CancellationToken ct)
        {
            await _tokenGate.WaitAsync(ct);
            try
            {
                if (!renew && _token is { } t && _utcNow() < t.Until) return t.Token;
                var verifier = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
                var device = Guid.NewGuid().ToString();
                var keyBody = new JsonObject { ["challenge"] = Challenge(verifier), ["version"] = "1.0.0", ["platform"] = Platform, ["device_id"] = device }.ToJsonString();
                var key = await PostAsync($"{AccountUrl}/device/anonymous/signing_key", keyBody, ct);
                if (Str(key, "id") is not { } keyId || Str(key, "key") is not { } secret) throw new InvalidOperationException("Tubi's signing key answer had no id or key.");
                const string path = "/device/anonymous/token";
                var body = new JsonObject { ["verifier"] = verifier, ["id"] = keyId, ["platform"] = Platform, ["device_id"] = device }.ToJsonString();
                var answer = await PostAsync($"{AccountUrl}{path}?{Query(Sign(body, secret, path, _utcNow()))}", body, ct);
                if (Str(answer, "access_token") is not { Length: > 0 } token) throw new InvalidOperationException("Tubi's token answer had no access_token.");
                var lifetime = answer.TryGetProperty("expires_in", out var e) && e.TryGetDouble(out var s) ? TimeSpan.FromSeconds(s) : TimeSpan.FromHours(1);
                _token = (token, _utcNow() + lifetime - TimeSpan.FromMinutes(10));
                return token;
            }
            finally { _tokenGate.Release(); }
        }

        /// <summary>GETs <paramref name="url"/> with the token (renewed once if Tubi refuses it). Throws on any other failure.</summary>
        private async Task<string> GetAsync(string url, string what, CancellationToken ct)
        {
            for (var attempt = 0; ; attempt++)
            {
                var token = await TokenAsync(attempt > 0, ct);
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                request.Headers.TryAddWithoutValidation("Origin", SiteUrl);
                using var response = await _http.SendAsync(request, ct);
                if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden && attempt == 0) continue;
                if (!response.IsSuccessStatusCode) throw new HttpRequestException($"Tubi {what} answered HTTP {(int)response.StatusCode}.");
                return await response.Content.ReadAsStringAsync(ct);
            }
        }

        // ---- Search ---------------------------------------------------------------------------------------------------------------

        /// <summary>Searches Tubi: films and series, in Tubi's order. Throws on a failure.</summary>
        public async Task<IReadOnlyList<TubiTitle>> SearchAsync(string term, CancellationToken ct)
        {
            var body = await GetAsync($"{SearchApiUrl}?search={Uri.EscapeDataString(term)}", "search", ct);
            return ParseSearch(body) ?? throw new InvalidOperationException("Tubi search sent something that is not search results.");
        }

        /// <summary>The films and series of a search answer in Tubi's order (its containers'), or null when it isn't one.</summary>
        public static IReadOnlyList<TubiTitle>? ParseSearch(string? body)
        {
            var root = Parse(body);
            if (root is not { } r || !r.TryGetProperty("contents", out var contents) || contents.ValueKind != JsonValueKind.Object) return null;
            var order = new List<string>();
            if (r.TryGetProperty("containers", out var containers) && containers.ValueKind == JsonValueKind.Array)
                foreach (var c in containers.EnumerateArray())
                    if (c.ValueKind == JsonValueKind.Object && c.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
                        foreach (var i in items.EnumerateArray())
                            if (Str(i, "id") is { } id && !order.Contains(id)) order.Add(id);
            // Anything the containers don't place follows, in the answer's own order.
            order.AddRange(contents.EnumerateObject().Select(p => p.Name).Where(n => !order.Contains(n)).ToList());
            return order.Select(id => contents.TryGetProperty(id, out var c) ? ParseTitle(c) : null).OfType<TubiTitle>().ToList();
        }

        // ---- Home rows -------------------------------------------------------------------------------------------------------------

        /// <summary>
        /// Tubi's home rows (<paramref name="mode"/> "movie" or "tv" for its Movies or TV Shows page, null for its home), kept for
        /// <see cref="RowsLifetime"/>. Throws on a failure.
        /// </summary>
        public async Task<IReadOnlyList<TubiRow>> RowsAsync(string? mode, CancellationToken ct)
        {
            var key = mode ?? "";
            if (_rows.TryGetValue(key, out var hit) && _utcNow() - hit.At < RowsLifetime) return hit.Rows;
            var url = $"{HomescreenApiUrl}?platform={Platform}" + (mode != null ? $"&content_mode={Uri.EscapeDataString(mode)}" : "");
            var rows = ParseHomescreen(await GetAsync(url, "home rows", ct)) ?? throw new InvalidOperationException("Tubi's home rows were not rows.");
            _rows[key] = (_utcNow(), rows);
            return rows;
        }

        /// <summary>The rows of a homescreen answer, in Tubi's order: live channel rows and rows with no films or series left out. Null when it isn't one.</summary>
        public static IReadOnlyList<TubiRow>? ParseHomescreen(string? body)
        {
            var root = Parse(body);
            if (root is not { } r || !r.TryGetProperty("containers", out var containers) || containers.ValueKind != JsonValueKind.Array
                || !r.TryGetProperty("contents", out var contents) || contents.ValueKind != JsonValueKind.Object) return null;
            var rows = new List<TubiRow>();
            foreach (var c in containers.EnumerateArray())
            {
                if (c.ValueKind != JsonValueKind.Object || Str(c, "type") == "linear" || Str(c, "id") is not { } id) continue;
                if (!c.TryGetProperty("children", out var children) || children.ValueKind != JsonValueKind.Array) continue;
                var titles = children.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.String ? x.GetString() : null).OfType<string>()
                    .Select(x => contents.TryGetProperty(x, out var t) ? ParseTitle(t) : null).OfType<TubiTitle>().ToList();
                if (titles.Count > 0) rows.Add(new TubiRow(id, (Str(c, "title") ?? id).Trim(), titles));
            }
            return rows;
        }

        // ---- A title's content --------------------------------------------------------------------------------------------------

        private async Task<JsonElement> ContentAsync(string id, CancellationToken ct)
        {
            if (_content.TryGetValue(id, out var hit) && _utcNow() - hit.At < ContentLifetime) return hit.Content;
            var url = $"{ContentApiUrl}?content_id={Uri.EscapeDataString(id)}&platform={Platform}"
                + string.Concat(VideoResources.Select(v => $"&video_resources%5B%5D={v}"));
            var root = Parse(await GetAsync(url, "content", ct)) ?? throw new InvalidOperationException($"Tubi's content for {id} was not a title.");
            _content[id] = (_utcNow(), root);
            return root;
        }

        /// <summary>A film or episode, with whether it's DRM (<see cref="TubiTitle.Protected"/>). Throws on a failure.</summary>
        public async Task<TubiTitle> TitleAsync(string id, CancellationToken ct) =>
            ParseTitle(await ContentAsync(id, ct)) ?? throw new InvalidOperationException($"Tubi's content for {id} was not a film or an episode.");

        /// <summary>A series' seasons and episodes. Throws on a failure.</summary>
        public async Task<TubiSeries> SeriesAsync(string id, CancellationToken ct) =>
            ParseSeries(await ContentAsync(SeriesApiId(id), ct)) ?? throw new InvalidOperationException($"Tubi's content for {id} was not a series.");

        /// <summary>A series from its content: seasons in Tubi's order (a season with no episodes left out), each episode numbered.</summary>
        public static TubiSeries? ParseSeries(JsonElement s)
        {
            if (s.ValueKind != JsonValueKind.Object || Str(s, "type") != "s" || Str(s, "id") is not { } id) return null;
            var title = Str(s, "title") ?? "";
            var seasons = new List<(int, string)>();
            var episodes = new List<TubiTitle>();
            if (s.TryGetProperty("children", out var children) && children.ValueKind == JsonValueKind.Array)
            {
                var index = 0;
                foreach (var season in children.EnumerateArray())
                {
                    index++;
                    if (season.ValueKind != JsonValueKind.Object || !season.TryGetProperty("children", out var eps) || eps.ValueKind != JsonValueKind.Array) continue;
                    var number = int.TryParse(Str(season, "id"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : index;
                    var these = eps.EnumerateArray().Select(e => ParseTitle(e, id, title, number)).OfType<TubiTitle>().ToList();
                    if (these.Count == 0) continue;
                    seasons.Add((number, Str(season, "title") ?? $"Season {number}"));
                    episodes.AddRange(these);
                }
            }
            return new TubiSeries(id, title, seasons, episodes);
        }

        /// <summary>
        /// A film, series or episode from Tubi's content shape; null for anything else (a live channel), and for what needs an account.
        /// An episode ("v" with a <c>series_id</c>, or listed under a series) has its "S01:E02 - " prefix taken off its title.
        /// </summary>
        public static TubiTitle? ParseTitle(JsonElement c, string? seriesId = null, string? seriesTitle = null, int season = 0)
        {
            if (c.ValueKind != JsonValueKind.Object || Str(c, "id") is not { Length: > 0 } id || Str(c, "title") is not { Length: > 0 } title) return null;
            if (c.TryGetProperty("needs_login", out var login) && login.ValueKind == JsonValueKind.True) return null;
            var type = Str(c, "type");
            if (type is not ("v" or "s")) return null;
            seriesId ??= type == "v" && Str(c, "series_id") is { Length: > 0 } sid ? sid.TrimStart('0') : null; // as the series' own "id" (no leading "0")
            var kind = type == "s" ? TubiKind.Series : seriesId != null ? TubiKind.Episode : TubiKind.Film;
            var episode = c.TryGetProperty("episode_number", out var en) && en.ValueKind == JsonValueKind.Number ? en.GetInt32()
                : en.ValueKind == JsonValueKind.String && int.TryParse(en.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var ep) ? ep : 0;
            var prefix = EpisodePrefix.Match(title);
            if (kind == TubiKind.Episode && prefix.Success)
            {
                if (season == 0) season = int.Parse(prefix.Groups["s"].Value, CultureInfo.InvariantCulture);
                if (episode == 0) episode = int.Parse(prefix.Groups["e"].Value, CultureInfo.InvariantCulture);
                title = title[prefix.Length..].Trim();
            }
            return new TubiTitle(kind, id, title, Str(c, "description") ?? "",
                c.TryGetProperty("year", out var y) && y.ValueKind == JsonValueKind.Number && y.GetInt32() > 1800 ? y.GetInt32() : null,
                c.TryGetProperty("duration", out var d) && d.ValueKind == JsonValueKind.Number ? d.GetDouble() : 0,
                First(c, "posterarts"), First(c, "landscape_images") ?? First(c, "thumbnails"),
                kind == TubiKind.Series ? null : ProtectedOf(c), seriesId, kind == TubiKind.Episode ? seriesTitle ?? Str(c, "series_title") : null,
                kind == TubiKind.Episode ? season : 0, kind == TubiKind.Episode ? episode : 0);
        }

        private static readonly Regex EpisodePrefix = new(@"^S(?<s>\d+):E(?<e>\d+)\s*-\s*", RegexOptions.Compiled);

        /// <summary>false when there's a clear HLS stream ("hlsv6"), true when there are only DRM ones, null when the answer lists none.</summary>
        public static bool? ProtectedOf(JsonElement c)
        {
            if (!c.TryGetProperty("video_resources", out var vr) || vr.ValueKind != JsonValueKind.Array || vr.GetArrayLength() == 0) return null;
            return !vr.EnumerateArray().Any(r => r.ValueKind == JsonValueKind.Object && Str(r, "type") == "hlsv6");
        }

        /// <summary>Parses a JSON object (null for anything else, or for something that isn't JSON).</summary>
        public static JsonElement? Parse(string? body)
        {
            if (string.IsNullOrWhiteSpace(body)) return null;
            try
            {
                using var doc = JsonDocument.Parse(body);
                return doc.RootElement.ValueKind == JsonValueKind.Object ? doc.RootElement.Clone() : null;
            }
            catch (JsonException) { return null; }
        }

        private static string? First(JsonElement o, string name) =>
            o.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array && a.GetArrayLength() > 0 && a[0].ValueKind == JsonValueKind.String
                && a[0].GetString() is { Length: > 0 } s ? s : null;

        private static string? Str(JsonElement o, string name) => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    }
}
