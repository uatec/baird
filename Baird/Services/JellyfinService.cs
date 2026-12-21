using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Kiota.Abstractions.Authentication;
using Microsoft.Kiota.Http.HttpClientLibrary;
using Jellyfin.Sdk; // Keeping for now if minimal types needed, but trying to avoid usage
using Baird.Models;

namespace Baird.Services
{
    public class JellyfinService : IMediaProvider, IMediaLibrary, IMediaDeleter
    {
        public string Name => "Jellyfin";
        private readonly string _serverUrl;
        private readonly HttpClient _httpClient;
        private readonly HttpClientRequestAdapter _requestAdapter;
        private readonly string _serverHostname;
        private readonly string _username;
        private readonly string _password; // Store for lazy auth
        private volatile string _accessToken = "";
        private string _userId = "";
        private readonly SemaphoreSlim _authGate = new(1, 1);
        internal bool Configured { get; }
        private readonly string _clientHeader;

        public bool IsAuthenticated => !string.IsNullOrEmpty(_accessToken);

        // Name under which the access token is registered with SecretRedactor; persisted
        // stream URLs store "{{secret:JELLYFIN_TOKEN}}" instead of the token itself.
        public const string AccessTokenSecretName = "JELLYFIN_TOKEN";

        public JellyfinService(Microsoft.Extensions.Configuration.IConfiguration config)
            : this(config, new DebugHttpHandler(), LoadOrCreateDeviceId()) { }

        internal JellyfinService(Microsoft.Extensions.Configuration.IConfiguration config, HttpMessageHandler handler, string deviceId)
        {
            // Load configuration
            string serverUrl = config["JELLYFIN_URL"] ?? "http://localhost:8096";
            string username = config["JELLYFIN_USER"] ?? "unknown";
            string password = config["JELLYFIN_PASS"] ?? "unknown";

            _serverUrl = serverUrl.TrimEnd('/');
            try { _serverHostname = new Uri(_serverUrl).Host; } catch { _serverHostname = "Jellyfin"; }
            Configured = !string.IsNullOrWhiteSpace(config["JELLYFIN_USER"]) && config["JELLYFIN_PASS"] != null;
            _username = username;
            _password = password; // Store for lazy authentication
            SecretRedactor.Register("JELLYFIN_PASS", _password);

            // Generate a stable DeviceId so Jellyfin sees a single session rather than
            // creating orphaned sessions on every launch / auth call.
            _clientHeader = $"MediaBrowser Client=\"Baird Media Player\", Device=\"Baird Device\", DeviceId=\"{deviceId}\", Version=\"1.0.0\"";

            // 1. Setup Request Adapter with Debug Logging
            var authProvider = new AnonymousAuthenticationProvider();

            // Keep the debug handler for visibility
            _httpClient = new HttpClient(new AuthorizationHandler(this, handler));
            // Configure base address so relative URLs work
            _httpClient.BaseAddress = new Uri(_serverUrl + "/");

            _requestAdapter = new HttpClientRequestAdapter(authProvider, null, null, _httpClient);
            _requestAdapter.BaseUrl = _serverUrl;

            Console.WriteLine($"[JellyfinService] JellyfinService configured for {SecretRedactor.Redact(_serverUrl)} (authentication will happen on first use)");
        }

        // A failed login is retried on a later call, but not more often than this.
        private static readonly TimeSpan AuthRetryInterval = TimeSpan.FromSeconds(30);
        private DateTime _lastAuthFailure = DateTime.MinValue;

        /// <summary>
        /// Logs in if needed. Never throws: on failure callers see !IsAuthenticated and return
        /// nothing, and the login is retried on a later call (at most every AuthRetryInterval)
        /// instead of Jellyfin staying empty until Baird restarts.
        /// </summary>
        private Task<bool> EnsureAuthenticatedAsync() => AuthenticateIfNeededAsync(false, CancellationToken.None);

        internal async Task<string> SignInFromPhoneAsync(CancellationToken ct)
        {
            if (!Configured) return "unconfigured";
            return await AuthenticateIfNeededAsync(true, ct) ? "signedIn" : "failed";
        }

        private async Task<bool> AuthenticateIfNeededAsync(bool renew, CancellationToken ct)
        {
            await _authGate.WaitAsync(ct);
            try
            {
                if (!renew && IsAuthenticated) return true;
                if (DateTime.UtcNow - _lastAuthFailure < AuthRetryInterval) return false;
                await AuthenticateAsync(_username, _password, ct);
                Console.WriteLine($"[JellyfinService] Jellyfin authenticated at {SecretRedactor.Redact(_serverUrl)}");
                return true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _lastAuthFailure = DateTime.UtcNow;
                Console.WriteLine($"[JellyfinService] Jellyfin Authentication Failed (retrying after {AuthRetryInterval.TotalSeconds:0}s): {ex.Message}");
                return false;
            }
            finally { _authGate.Release(); }
        }

        private async Task AuthenticateAsync(string username, string password, CancellationToken ct)
        {
            Console.WriteLine("[JellyfinService] Authenticating via manual HTTP request...");

            var authUrl = $"{_serverUrl}/Users/AuthenticateByName";
            // Use Source Generated serialization to support AOT/Trimming
            var authBody = new AuthRequest { Username = username, Pw = password };
            var jsonBody = JsonSerializer.Serialize(authBody, AppJsonContext.Default.AuthRequest);

            using var request = new HttpRequestMessage(HttpMethod.Post, authUrl);
            request.Headers.TryAddWithoutValidation("Authorization", _clientHeader); // Never send the expired token to login.
            request.Content = new StringContent(jsonBody, System.Text.Encoding.UTF8, "application/json");

            using var response = await _httpClient.SendAsync(request, ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            var respContent = await response.Content.ReadAsStringAsync().ConfigureAwait(false);

            // Parse manually
            using var doc = JsonDocument.Parse(respContent);
            var root = doc.RootElement;

            if (!root.TryGetProperty("AccessToken", out var tokenProp) || string.IsNullOrEmpty(tokenProp.GetString()))
                throw new InvalidOperationException("Jellyfin did not return an access token.");
            _accessToken = tokenProp.GetString()!;
            // Register immediately: the token is embedded in stream URLs (logs, media cache)
            SecretRedactor.Register(AccessTokenSecretName, _accessToken);

            if (root.TryGetProperty("User", out var userProp) && userProp.TryGetProperty("Id", out var idProp))
            {
                _userId = idProp.GetString() ?? "";
            }

            Console.WriteLine($"[JellyfinService] Auth Success. Token received: {!string.IsNullOrEmpty(_accessToken)} User: {_userId}");
        }

        // Set each request's token independently. A phone can renew the session while
        // library reads are in flight, so shared default headers must stay immutable.
        private sealed class AuthorizationHandler(JellyfinService service, HttpMessageHandler inner) : DelegatingHandler(inner)
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            {
                if (!request.Headers.Contains("Authorization"))
                {
                    var token = service._accessToken;
                    var header = token.Length == 0 ? service._clientHeader : $"{service._clientHeader}, Token=\"{token}\"";
                    request.Headers.TryAddWithoutValidation("Authorization", header);
                }
                return base.SendAsync(request, ct);
            }
        }

        // Every provider is asked about every id (e.g. a BBC pid like "m000vbrk"); Jellyfin answers
        // 400 for ids that aren't its own 32-hex-digit GUIDs, so don't ask.
        private const string SourcePrefix = "Jellyfin: ";
        public static bool IsJellyfinSource(string source) => source.StartsWith(SourcePrefix, StringComparison.Ordinal);

        private static bool IsJellyfinId(string id) => Guid.TryParseExact(id, "N", out _);

        private static string LoadOrCreateDeviceId()
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".baird");
            var path = Path.Combine(dir, "device_id");
            try
            {
                if (File.Exists(path))
                {
                    var existing = File.ReadAllText(path).Trim();
                    if (Guid.TryParse(existing, out _))
                        return existing;
                }
                Directory.CreateDirectory(dir);
                var id = Guid.NewGuid().ToString();
                File.WriteAllText(path, id);
                return id;
            }
            catch
            {
                return Guid.NewGuid().ToString();
            }
        }

        public async Task<IEnumerable<MediaItemData>> GetListingAsync()
        {
            await EnsureAuthenticatedAsync();
            if (!IsAuthenticated) return Enumerable.Empty<MediaItemData>();

            try
            {
                // Manual HTTP GET for Items
                // Endpoint: /Users/{UserId}/Items
                var url = $"Users/{_userId}/Items?IncludeItemTypes=Movie,Series,Episode&Recursive=true&SortBy=SortName&Fields=ProductionYear,ProviderIds,RunTimeTicks";

                Console.WriteLine($"[JellyfinService] Fetching movies and shows from: {url}");

                var response = await _httpClient.GetAsync(url).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();

                var json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                var result = JsonSerializer.Deserialize(json, AppJsonContext.Default.MovieQueryResult);

                if (result?.Items != null)
                {
                    return result.Items.Select(MapJellyfinItem);
                }
                return Enumerable.Empty<MediaItemData>();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[JellyfinService] Failed to fetch movies: {ex.Message}");
                Console.WriteLine($"[JellyfinService] StackTrace: {ex.StackTrace}");
                return Enumerable.Empty<MediaItemData>();
            }
        }

        /// <summary>Deletes an item and its files (the account needs Jellyfin's "allow media deletion").</summary>
        public async Task<bool> DeleteItemAsync(string itemId, System.Threading.CancellationToken cancellationToken = default)
        {
            await EnsureAuthenticatedAsync();
            if (!IsAuthenticated) return false;
            try
            {
                var response = await _httpClient.DeleteAsync($"Items/{Uri.EscapeDataString(itemId)}", cancellationToken).ConfigureAwait(false);
                if (response.IsSuccessStatusCode || response.StatusCode == System.Net.HttpStatusCode.NotFound)
                {
                    Console.WriteLine($"[JellyfinService] Deleted item {itemId} ({(int)response.StatusCode})");
                    return true;
                }
                Console.WriteLine($"[JellyfinService] Deleting item {itemId} failed: {response.StatusCode}");
                return false;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Console.WriteLine($"[JellyfinService] Deleting item {itemId} error: {ex.Message}");
                return false;
            }
        }

        /// <summary>Every film and series, newest added first (Search's Downloads tag).</summary>
        public async Task<IEnumerable<MediaItemData>> GetNewestAsync(System.Threading.CancellationToken cancellationToken = default)
        {
            await EnsureAuthenticatedAsync();
            if (!IsAuthenticated) return Enumerable.Empty<MediaItemData>();
            try
            {
                var url = $"Users/{_userId}/Items?IncludeItemTypes=Movie,Series&Recursive=true&SortBy=DateCreated,SortName&SortOrder=Descending&Fields=ProductionYear,RunTimeTicks";
                var response = await _httpClient.GetAsync(url, cancellationToken).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                var result = JsonSerializer.Deserialize(json, AppJsonContext.Default.MovieQueryResult);
                return result?.Items?.Select(MapJellyfinItem).ToList() ?? Enumerable.Empty<MediaItemData>();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Console.WriteLine($"[JellyfinService] Listing the library failed: {ex.Message}");
                return Enumerable.Empty<MediaItemData>();
            }
        }

        public async Task<IEnumerable<MediaItemData>> SearchAsync(string query, System.Threading.CancellationToken cancellationToken = default)
        {
            await EnsureAuthenticatedAsync();
            if (!IsAuthenticated || string.IsNullOrWhiteSpace(query))
                return await GetListingAsync();

            try
            {
                var q = Uri.EscapeDataString(query.Trim());
                var url = $"Users/{_userId}/Items?IncludeItemTypes=Movie,Series&Recursive=true&SortBy=SortName&Fields=ProductionYear,RunTimeTicks,Overview&SearchTerm={q}";

                Console.WriteLine($"[JellyfinService] Searching Jellyfin movies and shows with query '{query}': {url}");

                var response = await _httpClient.GetAsync(url, cancellationToken).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();

                var json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                var result = JsonSerializer.Deserialize(json, AppJsonContext.Default.MovieQueryResult);

                if (result?.Items != null)
                {
                    return result.Items.Select(MapJellyfinItem);
                }
                return Enumerable.Empty<MediaItemData>();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[JellyfinService] Jellyfin search failed: {ex.Message}");
                return Enumerable.Empty<MediaItemData>();
            }
        }

        /// <summary>One item by id. Null means the server answered and hasn't got it (404); an unreachable or erroring server throws, so callers can tell "gone" from "can't tell".</summary>
        public async Task<MediaItemData?> GetItemAsync(string id)
        {
            if (!IsJellyfinId(id)) return null;
            await EnsureAuthenticatedAsync();
            if (!IsAuthenticated) throw new InvalidOperationException("Jellyfin is not signed in");

            var url = $"Users/{_userId}/Items/{id}?Fields=ProductionYear,RunTimeTicks,ProviderIds,Overview";
            var response = await _httpClient.GetAsync(url).ConfigureAwait(false);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
            response.EnsureSuccessStatusCode();

            var json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            var item = JsonSerializer.Deserialize(json, AppJsonContext.Default.MovieItem);
            return item == null ? null : MapJellyfinItem(item);
        }

        /// <summary>An item's poster.</summary>
        public string ImageUrlOf(string itemId) => $"{_serverUrl.TrimEnd('/')}/Items/{itemId}/Images/Primary";

        /// <summary>An episode's series (id and name), or null for anything that isn't an episode.</summary>
        public async Task<(string Id, string Name)?> GetSeriesOfAsync(string episodeId)
        {
            if (!IsJellyfinId(episodeId)) return null;
            await EnsureAuthenticatedAsync();
            if (!IsAuthenticated) return null;
            try
            {
                var json = await _httpClient.GetStringAsync($"Users/{_userId}/Items/{episodeId}").ConfigureAwait(false);
                using var doc = JsonDocument.Parse(json);
                var r = doc.RootElement;
                return r.TryGetProperty("SeriesId", out var id) && id.GetString() is { Length: > 0 } sid
                    && r.TryGetProperty("SeriesName", out var name) && name.GetString() is { Length: > 0 } sname
                    ? (sid, sname) : null;
            }
            catch (Exception ex) { Console.WriteLine($"[JellyfinService] Series lookup failed for {episodeId}: {ex.Message}"); return null; }
        }

        public async Task<IEnumerable<MediaItemData>> GetChildrenAsync(string id)
        {
            if (!IsJellyfinId(id)) return Enumerable.Empty<MediaItemData>();
            await EnsureAuthenticatedAsync();
            if (!IsAuthenticated) return Enumerable.Empty<MediaItemData>();

            try
            {
                // Parse ID for Season filtering (Format: itemId|seasonNumber)
                string itemId = id;
                string? targetSeason = null;

                if (id.Contains("|"))
                {
                    var parts = id.Split('|');
                    itemId = parts[0];
                    if (parts.Length > 1) targetSeason = parts[1];
                }

                // Changed to non-recursive to support Season folders
                // IncludeItemTypes: Season, Episode, Movie, Folder (for other structures)
                // Added ParentIndexNumber to Fields for manual grouping
                var url = $"Users/{_userId}/Items?ParentId={itemId}&IncludeItemTypes=Season,Episode,Movie,Folder&Recursive=false&SortBy=ParentIndexNumber,IndexNumber,SortName&Fields=ProductionYear,ParentIndexNumber,RunTimeTicks,Overview";
                // Console.WriteLine($"[Jellyfin] Fetching children for {itemId} with URL: {url}");

                var response = await _httpClient.GetAsync(url).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();

                var json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);

                var result = JsonSerializer.Deserialize(json, AppJsonContext.Default.MovieQueryResult);

                if (result?.Items == null) return Enumerable.Empty<MediaItemData>();

                var items = result.Items;

                // 1. If we are looking for a SPECIFIC Virtual Season (targetSeason != null)
                if (targetSeason != null)
                {
                    if (int.TryParse(targetSeason, out int seasonNum))
                    {
                        return items
                           .Where(i => (i.ParentIndexNumber ?? 1) == seasonNum)
                           .Select(MapJellyfinItem);
                    }
                    return Enumerable.Empty<MediaItemData>();
                }

                // 2. If we found actual Seasons/Folders, just return them (Native Structure)
                if (items.Any(i => i.Type.Equals("Season", StringComparison.OrdinalIgnoreCase) ||
                                   i.Type.Equals("Folder", StringComparison.OrdinalIgnoreCase)))
                {
                    return items.Select(MapJellyfinItem);
                }

                // 3. We found only Episodes (flat library). Check if we need to group them.
                var seasons = items
                    .Select(i => i.ParentIndexNumber ?? 1)
                    .Distinct()
                    .OrderBy(x => x)
                    .ToList();

                if (seasons.Count > 1)
                {
                    // Create Virtual Season Folders
                    return seasons.Select(s => new MediaItemData
                    {
                        Id = $"{itemId}|{s}",
                        Name = $"Season {s}",
                        Details = $"{items.Count(x => (x.ParentIndexNumber ?? 1) == s)} Episodes",
                        // Use Series image for the folder
                        ImageUrl = $"{_serverUrl.TrimEnd('/')}/Items/{itemId}/Images/Primary",
                        Type = MediaType.Brand,
                        Source = SourcePrefix + _serverHostname,
                        IsLive = false,
                        Synopsis = "Season " + s,
                        Subtitle = "Season " + s,  // TODO: should this stuff just be nullable or expicitly empty? or a subtype for Groupings
                    });
                }

                // 4. Otherwise (Single season or just episodes), return as is
                return items.Select(MapJellyfinItem);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[JellyfinService] Jellyfin GetChildren failed: {ex.Message}");
                return Enumerable.Empty<MediaItemData>();
            }
        }

        /// <summary>Jellyfin's description of the item ("" when it has none, or when the listing didn't ask for it).</summary>
        internal static string SynopsisOf(MovieItem m) => string.IsNullOrWhiteSpace(m.Overview) ? "" : m.Overview.Trim();

        private MediaItemData MapJellyfinItem(MovieItem m)
        {
            // Treat Series, Season, and generic Folder as "Brand" (navigable container)
            var isContainer = m.Type != null && (
                m.Type.Equals("Series", StringComparison.OrdinalIgnoreCase) ||
                m.Type.Equals("Season", StringComparison.OrdinalIgnoreCase) ||
                m.Type.Equals("Folder", StringComparison.OrdinalIgnoreCase)
            );

            var type = isContainer ? MediaType.Brand : MediaType.Video;

            // Console.WriteLine($"[Jellyfin] Mapping: {m.Name}, Type={m.Type} -> {type}");

            // Convert RunTimeTicks to TimeSpan
            // Jellyfin uses ticks where 1 tick = 100 nanoseconds = 0.0000001 seconds
            // So we divide by 10,000,000 to get seconds
            var duration = m.RunTimeTicks.HasValue
                ? TimeSpan.FromTicks(m.RunTimeTicks.Value)
                : TimeSpan.Zero;

            // An episode is named as other providers name one: the series, with the episode's title as its subtitle and
            // "S4 E2" as its details (so it's an episode everywhere, not a film called after its file).
            var episode = string.Equals(m.Type, "Episode", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(m.SeriesName);
            var code = m.ParentIndexNumber is { } sn && m.IndexNumber is { } en ? $"S{sn} E{en}" : null;
            return new MediaItemData
            {
                Id = m.Id,
                Name = episode ? m.SeriesName! : m.Name,
                Details = episode && code != null ? code : m.ProductionYear?.ToString() ?? "",
                ImageUrl = $"{_serverUrl.TrimEnd('/')}/Items/{m.Id}/Images/Primary",
                IsLive = false,
                StreamUrl = isContainer ? "" : GetStreamUrlInternal(m.Id),
                Source = SourcePrefix + _serverHostname,
                Type = type,
                Subtitle = episode ? EpisodeTitle(m.Name) : "",
                Synopsis = SynopsisOf(m),
                Duration = duration,
                SeriesId = m.Type?.Equals("Episode", StringComparison.OrdinalIgnoreCase) == true && !string.IsNullOrEmpty(m.SeriesId) ? m.SeriesId : null,
                SeriesName = m.Type?.Equals("Episode", StringComparison.OrdinalIgnoreCase) == true && !string.IsNullOrEmpty(m.SeriesName) ? m.SeriesName : null,
            };
        }

        private static readonly System.Text.RegularExpressions.Regex EpisodeCode = new(@"\bS(\d{1,3})E(\d{1,4})\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);
        private static readonly System.Text.RegularExpressions.Regex Release = new(@"[\s._-]+(WEB[-. ]?Rip|WEB[-. ]?DL|HDTV|Blu-?Ray|BDRip|DVDRip|Remux|\d{3,4}p|x26[45]|HEVC)\b.*$", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

        /// <summary>
        /// The episode's title from what Jellyfin calls it. Without metadata Jellyfin uses the file name
        /// ("Show - S04E02 - The Griffin Incident WEBRip-1080p"): that becomes "The Griffin Incident" ("Episode 2" if
        /// there's no title in it). A real title is left alone.
        /// </summary>
        public static string EpisodeTitle(string name)
        {
            var code = EpisodeCode.Match(name);
            if (!code.Success) return name;
            var rest = Release.Replace(name[(code.Index + code.Length)..], "").Trim(' ', '-', '.', '_');
            return rest.Length > 0 ? rest : $"Episode {int.Parse(code.Groups[2].Value)}";
        }

        private string GetStreamUrlInternal(string itemId)
        {
            return $"{_serverUrl}/Videos/{itemId}/stream?api_key={_accessToken}&static=true";
        }

        // Inner Debug Handler
        private class DebugHttpHandler : DelegatingHandler
        {
            public DebugHttpHandler() : base(new HttpClientHandler()) { }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, System.Threading.CancellationToken cancellationToken)
            {
                // Console.WriteLine($"REQ: {request.Method} {request.RequestUri}");
                if (request.Content != null)
                {
                    var content = await request.Content.ReadAsStringAsync();
                    //  Console.WriteLine($"REQ BODY: {content}");
                }

                var response = await base.SendAsync(request, cancellationToken);

                // Console.WriteLine($"RESP: {response.StatusCode}");
                if (response.Content != null)
                {
                    var content = await response.Content.ReadAsStringAsync();
                    //  Console.WriteLine($"RESP BODY: {content}");
                    // Re-create content so it can be read again
                    response.Content = new StringContent(content, System.Text.Encoding.UTF8, response.Content.Headers.ContentType?.MediaType ?? "application/json");
                    foreach (var h in response.Headers) response.Content.Headers.TryAddWithoutValidation(h.Key, h.Value);
                }
                return response;
            }
        }
    }

    // Source Generator Support Types
    public class AuthRequest
    {
        public string Username { get; set; } = null!;
        public string Pw { get; set; } = null!;
    }

    public class MovieQueryResult
    {
        public MovieItem[] Items { get; set; } = null!;
        public int TotalRecordCount { get; set; }
    }

    public class MovieItem
    {
        public string Name { get; set; } = null!;
        public string Id { get; set; } = null!;
        public int? ProductionYear { get; set; }
        public string Type { get; set; } = null!;
        public int? ParentIndexNumber { get; set; }
        public int? IndexNumber { get; set; }
        public string? SeriesName { get; set; }
        public string? SeriesId { get; set; }
        public long? RunTimeTicks { get; set; }
        public string? Overview { get; set; }
    }

    [JsonSerializable(typeof(AuthRequest))]
    [JsonSerializable(typeof(MovieQueryResult))]
    internal partial class AppJsonContext : JsonSerializerContext
    {
    }
}
