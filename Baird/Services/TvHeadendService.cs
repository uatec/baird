using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using Baird.Models;

namespace Baird.Services
{
    public class TvHeadendService : IMediaProvider, IEpgService
    {
        public string Name => "TvHeadend";
        private readonly HttpClient _httpClient;
        private readonly string _serverUrl;
        private readonly string _username;
        private readonly string _password;

        // Channel listing cache
        private IEnumerable<MediaItemData>? _cachedListing;
        private DateTime _cacheExpiry = DateTime.MinValue;
        private readonly SemaphoreSlim _cacheLock = new SemaphoreSlim(1, 1);
        private readonly TimeSpan _cacheTimeout = TimeSpan.FromSeconds(60);

        // EPG schedule cache: channelId -> (programs, cache expiry)
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (IReadOnlyList<EpgProgram> Programs, DateTime Expiry, int Limit)> _scheduleCache = new();

        /// <summary>How long a programme is kept after it ends, for the guide's look back (TvHeadend lists only what hasn't ended).</summary>
        public static readonly TimeSpan HistoryKept = TimeSpan.FromHours(24);
        /// <summary>Where the history is kept between runs: ~/.baird/epg-history.json.</summary>
        public static string DefaultHistoryPath => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".baird", "epg-history.json");
        /// <summary>Every programme seen per channel, ended or not, until it has been over for <see cref="HistoryKept"/>.</summary>
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, IReadOnlyList<EpgProgram>> _seen = new();
        private readonly string? _historyPath;
        private readonly Func<DateTimeOffset> _now;
        private int _saving;
        private DateTime _savedAt = DateTime.MinValue;

        public TvHeadendService(Microsoft.Extensions.Configuration.IConfiguration config, string? historyPath = null, Func<DateTimeOffset>? now = null)
        {
            _historyPath = historyPath;
            _now = now ?? (() => DateTimeOffset.UtcNow);
            LoadHistory();
            // Load configuration
            string serverUrl = config["TVH_URL"] ?? "http://localhost:9981";
            string username = config["TVH_USER"] ?? "unknown";
            string password = config["TVH_PASS"] ?? "unknown";

            _serverUrl = serverUrl.TrimEnd('/');
            _username = username;
            _password = password;
            // Password ends up in stream URLs; keep it out of logs and the on-disk media cache.
            // Also register any credentials embedded in TVH_URL itself (http://user:pass@host).
            SecretRedactor.Register("TVH_PASS", _password);
            try
            {
                var userInfo = new Uri(_serverUrl).UserInfo;
                var colon = userInfo.IndexOf(':');
                if (colon >= 0) SecretRedactor.Register("TVH_URL_PASS", Uri.UnescapeDataString(userInfo[(colon + 1)..]));
            }
            catch (UriFormatException) { }

            Console.WriteLine($"[TvHeadendService] Attempting connection to: {SecretRedactor.Redact(_serverUrl)} as {_username}");

            // Configure Handler with Custom Digest Auth
            // TvHeadend often requires standard Digest processing which HttpClientHandler can struggle with
            // if headers aren't perfect, so we use a custom implementation.
            var handler = new DigestAuthHandler(_username, _password);

            _httpClient = new HttpClient(handler) { BaseAddress = new Uri(_serverUrl + "/") };

            Console.WriteLine($"[TvHeadendService] Initialized TVHeadend Service at {SecretRedactor.Redact(_serverUrl)} with Custom Digest Auth support");
        }


        public async Task<MediaItemData?> GetItemAsync(string id)
        {
            // TVHeadend doesn't have a direct lookup API easily exposed without grid
            // But we can fetch the grid and filter?
            // Or rely on search?
            // Let's fetch grid and find it. It's cached by TVH usually.
            var all = await GetListingAsync();
            return all.FirstOrDefault(x => x.Id == id);
        }

        public async Task<IEnumerable<MediaItemData>> GetListingAsync()
        {
            // Check if cache is valid
            if (_cachedListing != null && DateTime.UtcNow < _cacheExpiry)
            {
                return _cachedListing;
            }

            // Wait for the semaphore to ensure only one thread populates the cache
            await _cacheLock.WaitAsync().ConfigureAwait(false);
            try
            {
                // Double-check after acquiring lock (another thread might have populated it)
                if (_cachedListing != null && DateTime.UtcNow < _cacheExpiry)
                {
                    Console.WriteLine($"[TvHeadendService] Returning cached channels (acquired after lock)");
                    return _cachedListing;
                }

                // Populate the cache
                Console.WriteLine($"[TvHeadendService] Populating cache");

                try
                {
                    // API to get channel grid: /api/channel/grid
                    var url = "api/channel/grid?start=0&limit=9999";

                    Console.WriteLine($"[TvHeadendService] Fetching channels from: {url}");

                    var response = await _httpClient.GetAsync(url).ConfigureAwait(false);
                    response.EnsureSuccessStatusCode();

                    var json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    var radioTagIds = await GetRadioTagIdsAsync().ConfigureAwait(false);
                    var radioServiceIds = await GetRadioServiceIdsAsync().ConfigureAwait(false);

                    // Using Source Generator context
                    var grid = JsonSerializer.Deserialize(json, TvHeadendJsonContext.Default.TvHeadendGrid);

                    if (grid?.Entries != null)
                    {
                        Console.WriteLine($"[TvHeadendService] Fetched {grid.Entries.Count()} channels");
                        _cachedListing = Distinct(grid.Entries)
                            .Select(c => ToItem(c, radioTagIds, radioServiceIds, _serverUrl, GetStreamUrlInternal(c.Uuid), GetChannelImageUrl(c)))
                            .OrderBy(c => c.Name)
                            .ToList(); // Materialize to avoid re-execution

                        _cacheExpiry = DateTime.UtcNow.Add(_cacheTimeout);
                        return _cachedListing;
                    }

                    _cachedListing = Enumerable.Empty<MediaItemData>();
                    _cacheExpiry = DateTime.UtcNow.Add(_cacheTimeout);
                    return _cachedListing;
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[TvHeadendService] Failed to fetch TV channels: {ex.Message}");
                    Console.WriteLine($"[TvHeadendService] StackTrace: {ex.StackTrace}");
                    return Enumerable.Empty<MediaItemData>();
                }
            }
            finally
            {
                _cacheLock.Release();
            }
        }

        /// <summary>
        /// A channel's name as the viewer reads it: without the "UK - " TvHeadend's bouquet puts in front of most of them.
        /// </summary>
        public static string CleanName(string? name)
        {
            var n = (name ?? "").Trim();
            var m = System.Text.RegularExpressions.Regex.Match(n, @"^UK\s*-\s*(.+)$");
            return m.Success ? m.Groups[1].Value.Trim() : n;
        }

        /// <summary>What says two names are one channel: letters, digits and "+" only, any case ("More 4" is "More4").</summary>
        public static string NameKey(string? name) =>
            new string(CleanName(name).ToLowerInvariant().Where(c => char.IsLetterOrDigit(c) || c == '+').ToArray());

        /// <summary>
        /// Each channel once. The bouquet lists many twice: an unnumbered copy of a numbered channel ("ITV1 London" four times
        /// with no number), one name at two numbers ("Channel 4 +1" at 121 and 204, "TLC" at 133 and 828), and two names at one
        /// number (101: "BBC One" and "BBC One London"). One name keeps its lowest number (a numbered copy before an unnumbered
        /// one); one number keeps its shortest name. Names come back clean (<see cref="CleanName"/>).
        /// </summary>
        public static IReadOnlyList<TvHeadendEntry> Distinct(IEnumerable<TvHeadendEntry> entries)
        {
            static int Rank(TvHeadendEntry e) => e.Number > 0 ? e.Number : int.MaxValue;
            var byName = entries
                .Where(e => NameKey(e.Name).Length > 0)
                .GroupBy(e => NameKey(e.Name))
                .Select(g => g.OrderBy(Rank).ThenBy(e => e.Uuid, StringComparer.Ordinal).First());
            var numbered = byName.Where(e => e.Number > 0)
                .GroupBy(e => e.Number)
                .Select(g => g.OrderBy(e => CleanName(e.Name).Length).ThenBy(e => e.Uuid, StringComparer.Ordinal).First())
                .OrderBy(e => e.Number);
            return numbered.Concat(byName.Where(e => e.Number <= 0))
                .Select(e => new TvHeadendEntry { Uuid = e.Uuid, Name = CleanName(e.Name), Number = e.Number, Icon = e.Icon, IconPublicUrl = e.IconPublicUrl, Tags = e.Tags, Services = e.Services })
                .ToList();
        }

        /// <summary>The channel tag TvHeadend files radio services under.</summary>
        private const string RadioTagName = "Radio channels";

        /// <summary>Ids of the radio tag(s). If the lookup fails no channel is radio (logged), and the listing still returns.</summary>
        private async Task<ISet<string>> GetRadioTagIdsAsync()
        {
            try
            {
                var json = await _httpClient.GetStringAsync("api/channeltag/list").ConfigureAwait(false);
                var tags = JsonSerializer.Deserialize(json, TvHeadendJsonContext.Default.TvHeadendTagList);
                return (tags?.Entries ?? Array.Empty<TvHeadendTag>())
                    .Where(t => t.Name == RadioTagName)
                    .Select(t => t.Key)
                    .ToHashSet();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[TvHeadendService] Channel tag lookup failed, no channel will be marked radio: {ex.Message}");
                return new HashSet<string>();
            }
        }

        /// <summary>
        /// Ids of the radio services (DVB service type 2 or 10). This is what says a channel is radio: on the Pi, numbered radio
        /// channels (Classic FM, BBC R4…) carry only a bouquet tag, and "Radio channels" tags just one unnumbered duplicate.
        /// If the lookup fails, the tag is all there is to go on (logged), and the listing still returns.
        /// </summary>
        private async Task<ISet<string>> GetRadioServiceIdsAsync()
        {
            try
            {
                var json = await _httpClient.GetStringAsync("api/mpegts/service/grid?start=0&limit=99999").ConfigureAwait(false);
                var grid = JsonSerializer.Deserialize(json, TvHeadendJsonContext.Default.TvHeadendServiceGrid);
                return RadioServiceIds(grid?.Entries ?? Array.Empty<TvHeadendServiceEntry>());
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[TvHeadendService] Service lookup failed, radio is known by its tag only: {ex.Message}");
                return new HashSet<string>();
            }
        }

        internal static ISet<string> RadioServiceIds(IEnumerable<TvHeadendServiceEntry> services) =>
            services.Where(s => s.ServiceType is 2 or 10).Select(s => s.Uuid).ToHashSet();

        internal static MediaItemData ToItem(TvHeadendEntry e, ISet<string> radioTagIds, ISet<string> radioServiceIds, string baseUrl, string streamUrl, string imageUrl)
        {
            // A channel with no tags or services list is still a channel.
            var isRadio = (e.Services ?? []).Any(radioServiceIds.Contains) || (e.Tags ?? []).Any(radioTagIds.Contains);
            return new MediaItemData
            {
                Id = e.Uuid,
                Name = e.Name,
                Details = "", // Channel number moved to ChannelNumber
                ChannelNumber = e.Number > 0 ? e.Number.ToString() : "",
                ImageUrl = imageUrl,
                IsLive = true,
                StreamUrl = streamUrl,
                Source = "Live TV",
                Type = MediaType.Channel,
                Subtitle = "",
                Synopsis = "",
                IsRadio = isRadio,
                SonosUrl = isRadio ? SonosUrlFor(baseUrl, e.Uuid) : null,
            };
        }

        /// <summary>Where the Sonos fetches a radio channel: AAC-transcoded, with no credentials (an access entry lets the speaker in).</summary>
        public static string SonosUrlFor(string baseUrl, string channelUuid)
        {
            var uri = new Uri(baseUrl);
            var root = $"{uri.Scheme}://{uri.Host}:{uri.Port}"; // no user:pass
            return $"{root}/stream/channel/{channelUuid}?profile=baird-radio-aac";
        }

        public async Task<IEnumerable<MediaItemData>> SearchAsync(string query, System.Threading.CancellationToken cancellationToken = default)
        {
            var all = await GetListingAsync();
            if (string.IsNullOrWhiteSpace(query)) return all;

            var q = query.Trim();

            // Use the same logic as before but inside the provider
            // Search by channel number first
            var channelMatches = all
                .Where(i => i.ChannelNumber != null && i.ChannelNumber.StartsWith(q, StringComparison.OrdinalIgnoreCase))
                .OrderBy(i => i.ChannelNumber?.Length)
                .ThenBy(i => i.ChannelNumber);

            var nameMatches = all
                .Where(i => i.Name != null && i.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)
                .Where(i => i.ChannelNumber == null || !i.ChannelNumber.StartsWith(q, StringComparison.OrdinalIgnoreCase));

            return channelMatches.Concat(nameMatches);
        }

        public Task<IEnumerable<MediaItemData>> GetChildrenAsync(string id)
        {
            return Task.FromResult(Enumerable.Empty<MediaItemData>());
        }

        public async Task<string?> GetCurrentProgrammeNameAsync(string channelId)
        {
            var prog = await GetCurrentProgrammeAsync(channelId).ConfigureAwait(false);
            return string.IsNullOrWhiteSpace(prog?.Title) ? null : prog.Title;
        }

        /// <summary>The tuner's idle-time guide grab can't beat playback, so opening the guide asks for one when nothing is being watched.</summary>
        private static readonly TimeSpan GrabEvery = TimeSpan.FromMinutes(30);
        private DateTime _lastGrabRequest = DateTime.MinValue;

        public void RequestGrab() => _ = RequestGrabAsync();

        public async Task RequestGrabAsync()
        {
            lock (_scheduleCache)
            {
                if (DateTime.UtcNow - _lastGrabRequest < GrabEvery) return;
                _lastGrabRequest = DateTime.UtcNow;
            }
            try
            {
                var json = await _httpClient.GetStringAsync("api/status/subscriptions").ConfigureAwait(false);
                using var doc = JsonDocument.Parse(json);
                // The tuner's own housekeeping ("scan", "epggrab") yields to a grab; a person watching or recording does not.
                var busy = doc.RootElement.TryGetProperty("entries", out var entries) && entries.EnumerateArray().Any(e =>
                    e.TryGetProperty("title", out var t) && t.GetString() is not ("scan" or "epggrab"));
                if (busy) { Console.WriteLine("[TvHeadendService] EPG grab skipped: the tuner is in use"); return; }
                (await _httpClient.GetAsync("api/epggrab/ota/trigger?trigger=600").ConfigureAwait(false)).EnsureSuccessStatusCode();
                Console.WriteLine("[TvHeadendService] EPG over-the-air grab requested");
            }
            catch (Exception ex) { Console.WriteLine($"[TvHeadendService] EPG grab request failed: {ex.Message}"); }
        }

        public async Task<EpgProgram?> GetCurrentProgrammeAsync(string channelId)
        {
            var schedule = await GetChannelScheduleAsync(channelId, limit: 5).ConfigureAwait(false);
            return OnAt(schedule, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        }

        /// <summary>
        /// The programme on at <paramref name="nowUnix"/>, or null in a gap (off air, or no guide yet): never the next one, so Home,
        /// the info bar and the phone say what the guide says.
        /// </summary>
        public static EpgProgram? OnAt(IEnumerable<EpgProgram> schedule, long nowUnix) =>
            schedule.FirstOrDefault(e => e.StartUnix <= nowUnix && nowUnix < e.StopUnix);

        /// <summary>
        /// What was on the channel in the last <see cref="HistoryKept"/> and has ended, oldest first: TvHeadend forgets a programme
        /// once it's over, so without these the guide's look back is a gap. No network.
        /// </summary>
        public IReadOnlyList<EpgProgram> PastSchedule(string channelId)
        {
            if (!_seen.TryGetValue(channelId, out var seen)) return Array.Empty<EpgProgram>();
            var now = _now().ToUnixTimeSeconds();
            var from = now - (long)HistoryKept.TotalSeconds;
            return seen.Where(p => p.StopUnix <= now && p.StopUnix > from).ToList();
        }

        /// <summary>
        /// Keep what an answer lists: before its first programme, what was seen earlier (it has ended, so TvHeadend no longer lists
        /// it); from there on, the answer. Anything over for longer than <see cref="HistoryKept"/> goes.
        /// </summary>
        private void Remember(string channelId, IReadOnlyList<EpgProgram> list)
        {
            if (list.Count == 0) return;
            var from = _now().ToUnixTimeSeconds() - (long)HistoryKept.TotalSeconds;
            var first = list[0].StartUnix;
            _seen.AddOrUpdate(channelId, _ => list.ToList(), (_, before) =>
                before.Where(p => p.StopUnix <= first && p.StopUnix > from).Concat(list).ToList());
            SaveHistorySoon();
        }

        /// <summary>Read the history kept by the last run (missing or unreadable: none, logged).</summary>
        private void LoadHistory()
        {
            if (_historyPath == null || !System.IO.File.Exists(_historyPath)) return;
            try
            {
                var grid = JsonSerializer.Deserialize(System.IO.File.ReadAllText(_historyPath), TvHeadendJsonContext.Default.TvHeadendEpgGrid);
                var from = _now().ToUnixTimeSeconds() - (long)HistoryKept.TotalSeconds;
                foreach (var g in (grid?.Entries ?? Array.Empty<TvHeadendEpgEvent>()).Where(e => e.Stop > from && !string.IsNullOrEmpty(e.ChannelUuid)).GroupBy(e => e.ChannelUuid!))
                    _seen[g.Key] = g.Select(e => MapToEpgProgram(e, g.Key)).OrderBy(p => p.StartUnix).ToList();
                Console.WriteLine($"[TvHeadendService] Guide history: {_seen.Values.Sum(v => v.Count)} programmes on {_seen.Count} channels");
            }
            catch (Exception ex) { Console.WriteLine($"[TvHeadendService] Guide history unreadable, starting afresh: {ex.Message}"); }
        }

        /// <summary>
        /// Write the history (at most every five minutes, one write at a time, off the caller's thread): what has started, and the
        /// next two hours, so a restart loses nothing that will have ended by the time the guide asks again.
        /// </summary>
        private void SaveHistorySoon()
        {
            if (_historyPath == null || DateTime.UtcNow - _savedAt < TimeSpan.FromMinutes(5)) return;
            if (System.Threading.Interlocked.Exchange(ref _saving, 1) == 1) return;
            _savedAt = DateTime.UtcNow;
            _ = Task.Run(() =>
            {
                try { SaveHistory(); }
                catch (Exception ex) { Console.WriteLine($"[TvHeadendService] Couldn't keep the guide history: {ex.Message}"); }
                finally { System.Threading.Interlocked.Exchange(ref _saving, 0); }
            });
        }

        private readonly object _saveLock = new();

        internal void SaveHistory()
        {
            if (_historyPath == null) return;
            lock (_saveLock) WriteHistory(_historyPath);
        }

        private void WriteHistory(string path)
        {
            var until = _now().ToUnixTimeSeconds() + 2 * 3600;
            var entries = _seen.SelectMany(kv => kv.Value.Where(p => p.StartUnix <= until).Select(p => new TvHeadendEpgEvent
            {
                EventId = long.TryParse(p.Id, out var id) ? id : 0,
                ChannelUuid = kv.Key,
                ChannelNumber = p.ChannelNumber,
                ChannelName = p.ChannelName,
                Title = p.Title,
                Subtitle = p.Subtitle,
                Summary = p.Summary,
                Description = p.Description,
                Start = p.StartUnix,
                Stop = p.StopUnix,
                Image = p.ImageUrl,
                CopyrightYear = p.Year,
            })).ToArray();
            var dir = System.IO.Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) System.IO.Directory.CreateDirectory(dir);
            var tmp = path + ".tmp";
            System.IO.File.WriteAllText(tmp, JsonSerializer.Serialize(new TvHeadendEpgGrid { Entries = entries, TotalCount = entries.Length }, TvHeadendJsonContext.Default.TvHeadendEpgGrid));
            System.IO.File.Move(tmp, path, overwrite: true);
        }

        /// <summary>The schedule held for a channel, as far as any ask has reached (never shortened by a shorter ask): no network.</summary>
        public IReadOnlyList<EpgProgram> HeldSchedule(string channelId) =>
            _scheduleCache.TryGetValue(channelId, out var held) ? held.Programs : Array.Empty<EpgProgram>();

        public async Task<IReadOnlyList<EpgProgram>> GetChannelScheduleAsync(string channelId, int limit = 20)
        {
            // Reuse a cached schedule only if it was fetched with at least this limit (a 5-programme lookup for "what's
            // on now" mustn't truncate a guide's day-long request).
            if (_scheduleCache.TryGetValue(channelId, out var cached) && DateTime.UtcNow < cached.Expiry && cached.Limit >= limit)
                return cached.Programs.Count <= limit ? cached.Programs : cached.Programs.Take(limit).ToList();

            try
            {
                var url = $"api/epg/events/grid?channel={channelId}&limit={limit}";
                var response = await _httpClient.GetAsync(url).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();

                var json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                var grid = JsonSerializer.Deserialize(json, TvHeadendJsonContext.Default.TvHeadendEpgGrid);

                var list = grid?.Entries != null
                    ? grid.Entries.Select(e => MapToEpgProgram(e, channelId)).OrderBy(e => e.StartUnix).ToList()
                    : new List<EpgProgram>();

                var nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                var currentEvent = OnAt(list, nowUnix);
                // What's held never shrinks on a shorter ask (what's on now asks for 5): this answer is the truth as far as it reaches, and
                // when the limit cut it short, what an earlier, longer ask held beyond it is kept. The entry still records this ask (its limit,
                // its expiry), so the next longer ask really asks. So the guide, the phone's Next on and the info bar read one schedule.
                if (cached.Programs is { Count: > 0 } before && list.Count >= limit && list.Count > 0)
                {
                    var reach = list[^1].StopUnix;
                    list = list.Concat(before.Where(e => e.StartUnix >= reach && e.StopUnix > nowUnix)).ToList();
                }
                var cacheExpiry = currentEvent != null && currentEvent.StopUnix > nowUnix
                    ? new[] { DateTimeOffset.FromUnixTimeSeconds(currentEvent.StopUnix).UtcDateTime, DateTime.UtcNow.AddSeconds(120) }.Min()
                    : DateTime.UtcNow.AddSeconds(60);

                _scheduleCache[channelId] = (list, cacheExpiry, limit);
                Remember(channelId, list);
                return list.Count <= limit ? list : list.Take(limit).ToList();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[TvHeadendService] EPG fetch failed for {channelId}: {ex.Message}");
                _scheduleCache[channelId] = (Array.Empty<EpgProgram>(), DateTime.UtcNow.AddSeconds(30), int.MaxValue); // back off whatever the limit
                return Array.Empty<EpgProgram>();
            }
        }

        public async Task<IReadOnlyDictionary<string, IReadOnlyList<EpgProgram>>> GetBulkScheduleAsync(
            IEnumerable<string> channelIds,
            int limitPerChannel = 10,
            CancellationToken cancellationToken = default)
        {
            var dict = new Dictionary<string, IReadOnlyList<EpgProgram>>();
            var tasks = channelIds.Select(async id =>
            {
                var schedule = await GetChannelScheduleAsync(id, limitPerChannel).ConfigureAwait(false);
                return (id, schedule);
            });

            var results = await Task.WhenAll(tasks).ConfigureAwait(false);
            foreach (var (id, schedule) in results)
            {
                dict[id] = schedule;
            }
            return dict;
        }

        public static EpgProgram MapToEpgProgram(TvHeadendEpgEvent e, string fallbackChannelId)
        {
            return new EpgProgram
            {
                Id = e.EventId > 0 ? e.EventId.ToString() : $"{fallbackChannelId}_{e.Start}",
                ChannelId = !string.IsNullOrEmpty(e.ChannelUuid) ? e.ChannelUuid : fallbackChannelId,
                ChannelName = CleanName(e.ChannelName),
                ChannelNumber = e.ChannelNumber,
                Title = e.Title ?? string.Empty,
                Subtitle = e.Subtitle,
                Summary = e.Summary,
                Description = e.Description,
                StartUnix = e.Start,
                StopUnix = e.Stop,
                ImageUrl = string.IsNullOrWhiteSpace(e.Image) ? null : e.Image,
                Year = e.CopyrightYear is > 1880 and < 3000 ? e.CopyrightYear : null,
            };
        }

        private string GetChannelImageUrl(TvHeadendEntry channel)
        {
            // Priority:
            // 1. Use icon_public_url if it's a complete URL
            // 2. Use icon field via imagecache endpoint with auth
            // 3. Use imagecache with UUID as fallback

            if (!string.IsNullOrEmpty(channel.IconPublicUrl))
            {
                // If icon_public_url is already a complete URL, use it
                if (Uri.TryCreate(channel.IconPublicUrl, UriKind.Absolute, out _))
                {
                    return channel.IconPublicUrl;
                }
                // If it's a relative URL from this server
                if (channel.IconPublicUrl.StartsWith("imagecache"))
                {
                    return $"{_serverUrl}/{channel.IconPublicUrl}";
                }
            }

            if (!string.IsNullOrEmpty(channel.Icon))
            {
                // Icon field typically contains the imagecache ID
                // TVHeadend serves icons via /imagecache/{id} endpoint
                // This endpoint requires authentication
                var iconPath = channel.Icon.TrimStart('/');
                return $"{_serverUrl}/imagecache/{iconPath}";
            }

            // Fallback: try to use UUID (though this rarely works)
            return $"{_serverUrl}/imagecache/{channel.Uuid}";
        }

        private string GetStreamUrlInternal(string itemId)
        {
            // Stream URL format: http://user:pass@host:port/stream/channel/{uuid}
            // We embed credentials in URL for mpv to handle auth easily

            // Parse host/port from serverUrl
            Uri uri = new Uri(_serverUrl);
            var host = uri.Host;
            var port = uri.Port;
            var scheme = uri.Scheme;

            // Escape credentials so passwords containing &, #, @ or : survive the query string
            var user = Uri.EscapeDataString(_username);
            var pass = Uri.EscapeDataString(_password);
            return $"{scheme}://{host}:{port}/stream/channel/{itemId}?auth={user}:{pass}&profile=pass";
        }

        // Custom Digest Auth Handler
        private class DigestAuthHandler : DelegatingHandler
        {
            private readonly string _username;
            private readonly string _password;
            private string _realm = null!;
            private string _nonce = null!;
            private string _opaque = null!;
            private string _algorithm = null!;
            private string _qop = null!;
            private int _nc = 0;
            private string _cnonce = null!;
            private string _lastNonce = null!;
            private string? _cachedHa1;
            private string? _cachedHa1Realm;

            public DigestAuthHandler(string username, string password) : base(new HttpClientHandler())
            {
                _username = username;
                _password = password;
            }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, System.Threading.CancellationToken cancellationToken)
            {
                // Check if we have cached info to send pre-emptive auth
                if (!string.IsNullOrEmpty(_nonce) && !string.IsNullOrEmpty(_realm))
                {
                    var headerValue = GetDigestHeader(request.Method.Method, request.RequestUri?.PathAndQuery ?? "/");
                    request.Headers.Authorization = new AuthenticationHeaderValue("Digest", headerValue);
                }

                // Send initial request
                var response = await base.SendAsync(request, cancellationToken);

                // Check for 401 Unauthorized with Digest challenge
                if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized && response.Headers.WwwAuthenticate.Any(h => h.Scheme.Equals("Digest", StringComparison.OrdinalIgnoreCase)))
                {
                    Console.WriteLine($"[TvHeadendService] 401 Unauthorized with Digest challenge");
                    var authHeader = response.Headers.WwwAuthenticate.First(h => h.Scheme.Equals("Digest", StringComparison.OrdinalIgnoreCase));
                    ParseHeader(authHeader.Parameter ?? "");

                    var headerValue = GetDigestHeader(request.Method.Method, request.RequestUri?.PathAndQuery ?? "/");

                    request.Headers.Authorization = new AuthenticationHeaderValue("Digest", headerValue);

                    // Retry with auth
                    response = await base.SendAsync(request, cancellationToken);
                    Console.WriteLine($"[TvHeadendService] Digest retry response received ({response.StatusCode})");
                }

                return response;
            }

            private void ParseHeader(string parameter)
            {
                var parts = parameter.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
                foreach (var part in parts)
                {
                    var p = part.Trim();
                    if (p.StartsWith("realm=")) _realm = p.Substring(6).Trim('"');
                    else if (p.StartsWith("nonce=")) _nonce = p.Substring(6).Trim('"');
                    else if (p.StartsWith("opaque=")) _opaque = p.Substring(7).Trim('"');
                    else if (p.StartsWith("algorithm=")) _algorithm = p.Substring(10).Trim('"');
                    else if (p.StartsWith("qop=")) _qop = p.Substring(4).Trim('"');
                }
            }

            private string GetDigestHeader(string method, string uri)
            {
                if (_nonce != _lastNonce)
                {
                    _nc = 0; // Reset nonce count if nonce has changed
                    _lastNonce = _nonce;
                }
                _nc++;

                _cnonce = GenerateCNonce();

                string ha1 = GetHa1(_username, _realm, _password);
                string ha2 = CalculateMd5($"{method}:{uri}");
                string response;

                if (!string.IsNullOrEmpty(_qop))
                {
                    // qop=auth
                    response = CalculateMd5($"{ha1}:{_nonce}:{_nc:x8}:{_cnonce}:{_qop}:{ha2}");
                }
                else
                {
                    // Legacy Digest
                    response = CalculateMd5($"{ha1}:{_nonce}:{ha2}");
                }

                var header = $"username=\"{_username}\", realm=\"{_realm}\", nonce=\"{_nonce}\", uri=\"{uri}\", response=\"{response}\"";

                if (!string.IsNullOrEmpty(_opaque)) header += $", opaque=\"{_opaque}\"";
                if (!string.IsNullOrEmpty(_algorithm)) header += $", algorithm=\"{_algorithm}\"";
                if (!string.IsNullOrEmpty(_qop)) header += $", qop=\"{_qop}\", nc={_nc:x8}, cnonce=\"{_cnonce}\"";

                return header;
            }

            private string GetHa1(string username, string realm, string password)
            {
                if (_cachedHa1 == null || _cachedHa1Realm != realm)
                {
                    _cachedHa1 = CalculateMd5($"{username}:{realm}:{password}");
                    _cachedHa1Realm = realm;
                }
                return _cachedHa1;
            }

            private string GenerateCNonce()
            {
                return Convert.ToBase64String(Guid.NewGuid().ToByteArray()); // Simple cnonce
            }

            private string CalculateMd5(string input)
            {
                using (var md5 = System.Security.Cryptography.MD5.Create())
                {
                    var bytes = System.Text.Encoding.ASCII.GetBytes(input);
                    var hash = md5.ComputeHash(bytes);
                    var sb = new System.Text.StringBuilder();
                    for (int i = 0; i < hash.Length; i++)
                    {
                        sb.Append(hash[i].ToString("x2"));
                    }
                    return sb.ToString();
                }
            }
        }
    }

    // Data models for TVHeadend JSON
    public class TvHeadendGrid
    {
        [JsonPropertyName("entries")]
        public TvHeadendEntry[] Entries { get; set; } = null!;

        [JsonPropertyName("totalCount")]
        public int TotalCount { get; set; }
    }

    public class TvHeadendEntry
    {
        [JsonPropertyName("uuid")]
        public string Uuid { get; set; } = null!;

        [JsonPropertyName("name")]
        public string Name { get; set; } = null!;

        [JsonPropertyName("number")]
        public int Number { get; set; }

        [JsonPropertyName("icon")]
        public string Icon { get; set; } = null!;

        [JsonPropertyName("icon_public_url")]
        public string IconPublicUrl { get; set; } = null!;

        /// <summary>Uuids of the channel tags this channel carries ("Radio channels", "HDTV", ...).</summary>
        [JsonPropertyName("tags")]
        public string[] Tags { get; set; } = Array.Empty<string>();

        [JsonPropertyName("services")]
        public string[] Services { get; set; } = Array.Empty<string>();
    }

    public class TvHeadendServiceGrid
    {
        [JsonPropertyName("entries")]
        public TvHeadendServiceEntry[] Entries { get; set; } = Array.Empty<TvHeadendServiceEntry>();
    }

    /// <summary>A DVB service, for its type: 2 is a radio service, 10 an advanced-codec radio service (EN 300 468).</summary>
    public class TvHeadendServiceEntry
    {
        [JsonPropertyName("uuid")]
        public string Uuid { get; set; } = "";

        [JsonPropertyName("dvb_servicetype")]
        public int ServiceType { get; set; }
    }

    public class TvHeadendTagList
    {
        [JsonPropertyName("entries")]
        public TvHeadendTag[] Entries { get; set; } = Array.Empty<TvHeadendTag>();
    }

    public class TvHeadendTag
    {
        [JsonPropertyName("key")]
        public string Key { get; set; } = "";

        [JsonPropertyName("val")]
        public string Name { get; set; } = "";
    }

    public class TvHeadendEpgGrid
    {
        [JsonPropertyName("entries")]
        public TvHeadendEpgEvent[] Entries { get; set; } = Array.Empty<TvHeadendEpgEvent>();

        [JsonPropertyName("totalCount")]
        public int TotalCount { get; set; }
    }

    public class TvHeadendEpgEvent
    {
        [JsonPropertyName("eventId")]
        public long EventId { get; set; }

        [JsonPropertyName("channelUuid")]
        public string? ChannelUuid { get; set; }

        [JsonPropertyName("channelNumber")]
        public string? ChannelNumber { get; set; }

        [JsonPropertyName("channelName")]
        public string? ChannelName { get; set; }

        [JsonPropertyName("title")]
        public string Title { get; set; } = "";

        [JsonPropertyName("subtitle")]
        public string? Subtitle { get; set; }

        [JsonPropertyName("summary")]
        public string? Summary { get; set; }

        [JsonPropertyName("description")]
        public string? Description { get; set; }

        [JsonPropertyName("start")]
        public long Start { get; set; }

        /// <summary>The programme's image, when the guide source has one (an XMLTV grabber's poster/still URL).</summary>
        [JsonPropertyName("image")]
        public string? Image { get; set; }

        [JsonPropertyName("copyright_year")]
        public int? CopyrightYear { get; set; }

        [JsonPropertyName("stop")]
        public long Stop { get; set; }
    }

    [JsonSerializable(typeof(TvHeadendGrid))]
    [JsonSerializable(typeof(TvHeadendEpgGrid))]
    [JsonSerializable(typeof(TvHeadendTagList))]
    [JsonSerializable(typeof(TvHeadendServiceGrid))]
    internal partial class TvHeadendJsonContext : JsonSerializerContext
    {
    }
}
