using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Baird.NewUi.Model;
using Baird.Services;

namespace Baird.NewUi.Adapters
{
    /// <summary>A showing Radio Times recommends: one programme (<paramref name="Id"/>, shared by its repeats) on one of its channels.</summary>
    public sealed record RtPick(string Id, string ChannelTitle, string Title, DateTimeOffset Start, DateTimeOffset End, string? ImageUrl = null, string? Description = null);

    /// <summary>A channel in Radio Times' listings.</summary>
    public sealed record RtChannel(string Id, string Title);

    /// <summary>
    /// Radio Times' editors' picks for the TV day (06:00 to 06:00), on the channels we have. From radiotimes.com's own listings API
    /// (no key; undocumented, so read defensively): the recommended programme ids, each matched channel's schedule for the day, and
    /// each pick's details (picture, description). Fetched at most every <see cref="Fresh"/>, a few requests at a time, and kept on
    /// disk for the day. Never throws: a failure is logged once and answers what it had for the day (or nothing).
    /// </summary>
    public sealed class RadioTimesPicks
    {
        public const string BaseUrl = "https://www.radiotimes.com";
        /// <summary>How long a day's picks are used before they're fetched again.</summary>
        public static readonly TimeSpan Fresh = TimeSpan.FromHours(3);
        /// <summary>How long after a failed fetch before trying again.</summary>
        public static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(30);
        /// <summary>Requests in flight at once.</summary>
        public const int Parallel = 4;

        public static string DefaultPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".baird", "radiotimes-picks.json");

        private static readonly HttpClient Http = MakeClient();

        private static HttpClient MakeClient()
        {
            var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            // Without a browser-like user agent the site refuses (406) a run of schedule requests as a bot.
            http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (X11; Linux aarch64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0 Safari/537.36");
            http.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/json");
            return http;
        }

        private readonly Func<string, CancellationToken, Task<string>> _get;
        private readonly string? _path;
        private readonly SemaphoreSlim _one = new(1, 1);
        private RtDay? _day;
        private bool _loaded;
        private DateTimeOffset _failedAt = DateTimeOffset.MinValue;
        private bool _warned;

        /// <param name="get">Fetches a path on <see cref="BaseUrl"/> (tests pass fixtures); by default an HTTP GET.</param>
        /// <param name="path">Where the day's picks are kept between runs; null keeps them in memory only.</param>
        public RadioTimesPicks(Func<string, CancellationToken, Task<string>>? get = null, string? path = null)
        {
            _get = get ?? ((p, ct) => Http.GetStringAsync(BaseUrl + p, ct));
            _path = path;
        }

        /// <summary>The start of the TV day <paramref name="now"/> is in: 06:00 local (before 06:00, yesterday's).</summary>
        public static DateTimeOffset DayStart(DateTimeOffset now)
        {
            var six = new DateTimeOffset(now.Year, now.Month, now.Day, 6, 0, 0, now.Offset);
            return now < six ? six.AddDays(-1) : six;
        }

        /// <summary>The day's picks on the channels of <paramref name="channels"/> that Radio Times lists (all showings, repeats too).</summary>
        public async Task<IReadOnlyList<RtPick>> PicksAsync(IReadOnlyList<Channel> channels, DateTimeOffset now, CancellationToken ct = default)
        {
            try
            {
                await _one.WaitAsync(ct).ConfigureAwait(false);
                try { return await PicksLockedAsync(channels, now, ct).ConfigureAwait(false); }
                finally { _one.Release(); }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[RadioTimes] Picks failed: {ex.Message}");
                return Array.Empty<RtPick>();
            }
        }

        private async Task<IReadOnlyList<RtPick>> PicksLockedAsync(IReadOnlyList<Channel> channels, DateTimeOffset now, CancellationToken ct)
        {
            if (!_loaded) { _loaded = true; _day = Load(_path); }
            var day = DayStart(now);
            var kept = _day is { } d && d.Day == day ? d : null;
            if (kept != null && now - kept.At < Fresh && now >= kept.At) return kept.Picks;
            if (now - _failedAt < RetryAfter || !channels.Any(c => !c.IsRadio)) return kept?.Picks ?? (IReadOnlyList<RtPick>)Array.Empty<RtPick>(); // no channels yet isn't a failure
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromMinutes(2));
                var fetched = await FetchAsync(channels.Where(c => !c.IsRadio).ToList(), day, now, cts.Token).ConfigureAwait(false);
                _day = fetched;
                _warned = false;
                Save(_path, fetched);
                Console.WriteLine($"[RadioTimes] {fetched.Picks.Count} picks on {fetched.Channels.Count} channels for {day:yyyy-MM-dd}.");
                return fetched.Picks;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _failedAt = now;
                if (!_warned) { _warned = true; Console.WriteLine($"[RadioTimes] Couldn't fetch the picks ({ex.GetType().Name}: {ex.Message}); On TV today picks from the guide instead."); }
                return kept?.Picks ?? (IReadOnlyList<RtPick>)Array.Empty<RtPick>();
            }
        }

        private async Task<RtDay> FetchAsync(IReadOnlyList<Channel> channels, DateTimeOffset day, DateTimeOffset now, CancellationToken ct)
        {
            var recommended = ParseRecommended(await _get("/api/broadcast/posts/show/recommended", ct).ConfigureAwait(false)).ToHashSet(StringComparer.Ordinal);
            var listed = ParseChannels(await _get("/api/broadcast/broadcast/channels/video", ct).ConfigureAwait(false));
            var ours = MatchChannels(listed.Select(c => c.Title), channels);
            var wanted = listed.Where(c => ours.ContainsKey(c.Title)).GroupBy(c => c.Title).Select(g => g.First()).ToList();
            if (recommended.Count == 0 || wanted.Count == 0) throw new InvalidDataException($"{recommended.Count} recommended, {wanted.Count} of {listed.Count} channels ours");

            var from = Uri.EscapeDataString(day.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ"));
            var to = Uri.EscapeDataString(day.AddDays(1).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ"));
            var failed = 0;
            var schedules = await ForEachAsync(wanted, async c =>
            {
                try { return ParseSchedule(await _get($"/api/broadcast/broadcast/channels/{Uri.EscapeDataString(c.Id)}/schedule?from={from}&to={to}", ct).ConfigureAwait(false)); }
                catch (Exception ex) when (ex is not OperationCanceledException) { Interlocked.Increment(ref failed); return Array.Empty<RtShowing>(); }
            }, ct).ConfigureAwait(false);
            if (failed == wanted.Count) throw new InvalidDataException("every schedule failed");
            if (failed > 0) Console.WriteLine($"[RadioTimes] {failed} of {wanted.Count} schedules failed.");

            var showings = wanted.SelectMany((c, i) => schedules[i].Where(s => recommended.Contains(s.Id)).Select(s => (Channel: c.Title, S: s))).ToList();
            var ids = showings.Select(x => x.S.Id).Distinct().ToList();
            var details = await ForEachAsync(ids, async id =>
            {
                try { return ParseDetails(await _get($"/api/broadcast/broadcast/details/{Uri.EscapeDataString(id)}", ct).ConfigureAwait(false)); }
                catch (Exception ex) when (ex is not OperationCanceledException) { return (null, null); }
            }, ct).ConfigureAwait(false);
            var about = ids.Select((id, i) => (id, details[i])).ToDictionary(x => x.id, x => x.Item2);
            var picks = showings
                .Select(x => new RtPick(x.S.Id, x.Channel, x.S.Title, x.S.Start, x.S.End, about[x.S.Id].Image, about[x.S.Id].Description))
                .OrderBy(p => p.Start).ToList();
            return new RtDay(day, now, wanted.Select(c => c.Title).ToList(), picks);
        }

        /// <summary>Runs <paramref name="work"/> over <paramref name="items"/>, <see cref="Parallel"/> at a time; answers in order.</summary>
        private static async Task<T[]> ForEachAsync<TItem, T>(IReadOnlyList<TItem> items, Func<TItem, Task<T>> work, CancellationToken ct)
        {
            var results = new T[items.Count];
            using var gate = new SemaphoreSlim(Parallel);
            await Task.WhenAll(items.Select(async (item, i) =>
            {
                await gate.WaitAsync(ct).ConfigureAwait(false);
                try { results[i] = await work(item).ConfigureAwait(false); }
                finally { gate.Release(); }
            })).ConfigureAwait(false);
            return results;
        }

        // ------------------------------------------------------------------ parsing (lenient: anything unexpected is skipped)

        /// <summary>The recommended programme ids (a JSON array of strings).</summary>
        public static IReadOnlyList<string> ParseRecommended(string json)
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return Array.Empty<string>();
            return doc.RootElement.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!).Where(s => s.Length > 0).ToList();
        }

        /// <summary>The main channels (the listings' own ~100: no HD, +1 or regional copies, which are the same programmes).</summary>
        public static IReadOnlyList<RtChannel> ParseChannels(string json)
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return Array.Empty<RtChannel>();
            return doc.RootElement.EnumerateArray()
                .Where(e => e.ValueKind == JsonValueKind.Object && Str(e, "channelGroup") == "main" && Str(e, "media") is null or "video")
                .Select(e => (Id: Str(e, "id"), Title: Str(e, "title")))
                .Where(c => !string.IsNullOrEmpty(c.Id) && !string.IsNullOrEmpty(c.Title))
                .Select(c => new RtChannel(c.Id!, c.Title!))
                .ToList();
        }

        internal sealed record RtShowing(string Id, string Title, DateTimeOffset Start, DateTimeOffset End);

        /// <summary>A channel's schedule: its programmes (id, title, start, end); off-air stubs and anything without times skipped.</summary>
        internal static IReadOnlyList<RtShowing> ParseSchedule(string json)
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return Array.Empty<RtShowing>();
            var list = new List<RtShowing>();
            foreach (var e in doc.RootElement.EnumerateArray())
            {
                if (e.ValueKind != JsonValueKind.Object) continue;
                if (Str(e, "id") is not { Length: > 0 } id || Str(e, "title") is not { Length: > 0 } title) continue;
                if (!DateTimeOffset.TryParse(Str(e, "start"), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var start)) continue;
                if (!DateTimeOffset.TryParse(Str(e, "end"), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var end) || end <= start) continue;
                list.Add(new RtShowing(id, title.Trim(), start, end));
            }
            return list;
        }

        /// <summary>A programme's picture and description.</summary>
        public static (string? Image, string? Description) ParseDetails(string json)
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return (null, null);
            var image = root.TryGetProperty("image", out var img) && img.ValueKind == JsonValueKind.Object ? Str(img, "url") : null;
            if (image != null && !image.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) image = null;
            var text = Str(root, "description")?.Trim();
            return (string.IsNullOrEmpty(image) ? null : image, string.IsNullOrEmpty(text) ? null : text);
        }

        private static string? Str(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        // ------------------------------------------------------------------ channels

        private static readonly Regex Bracketed = new(@"\([^)]*\)", RegexOptions.Compiled);
        /// <summary>Regions Radio Times names its main channels after, where our list may have the plain name ("BBC One London" is our "BBC One").</summary>
        private static readonly string[] Regions = { "london", "england" };

        /// <summary>
        /// What says a Radio Times channel and one of ours are the same: <see cref="TvHeadendService.NameKey"/> without anything in
        /// brackets ("Blaze (Freeview)") or a trailing HD, and with the names the two spell differently made one ("Channel 5" is "5",
        /// "BBC News Channel" is "BBC News").
        /// </summary>
        public static string ChannelKey(string name)
        {
            var k = TvHeadendService.NameKey(Bracketed.Replace(name, " "));
            if (k.EndsWith("hd", StringComparison.Ordinal) && k.Length > 2) k = k[..^2];
            if (k.StartsWith("channel5", StringComparison.Ordinal)) k = "5" + k["channel5".Length..];
            if (k == "bbcnewschannel") k = "bbcnews";
            return k;
        }

        /// <summary>
        /// Our channel for each Radio Times channel title that we have (radio never): the same <see cref="ChannelKey"/>, or failing that
        /// the same without its region ("BBC Two England" is "BBC Two"). Where we list one twice, the first (lowest numbered) wins.
        /// </summary>
        public static Dictionary<string, Channel> MatchChannels(IEnumerable<string> rtTitles, IEnumerable<Channel> channels)
        {
            var byKey = new Dictionary<string, Channel>(StringComparer.Ordinal);
            foreach (var c in channels.Where(c => !c.IsRadio)) byKey.TryAdd(ChannelKey(c.Name), c);
            var map = new Dictionary<string, Channel>(StringComparer.Ordinal);
            foreach (var title in rtTitles.Distinct())
            {
                var k = ChannelKey(title);
                if (k.Length == 0) continue;
                if (byKey.TryGetValue(k, out var ch)) { map[title] = ch; continue; }
                foreach (var region in Regions)
                    if (k.EndsWith(region, StringComparison.Ordinal) && k.Length > region.Length && byKey.TryGetValue(k[..^region.Length], out var plain)) { map[title] = plain; break; }
            }
            return map;
        }

        // ------------------------------------------------------------------ the day on disk

        internal sealed record RtDay(DateTimeOffset Day, DateTimeOffset At, List<string> Channels, List<RtPick> Picks);

        private static RtDay? Load(string? path)
        {
            if (path == null || !File.Exists(path)) return null;
            try { return JsonSerializer.Deserialize(File.ReadAllText(path), RadioTimesJsonContext.Default.RtDay); }
            catch (Exception ex) { Console.WriteLine($"[RadioTimes] Couldn't read {path}: {ex.Message}"); return null; }
        }

        private static void Save(string? path, RtDay day)
        {
            if (path == null) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var tmp = path + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(day, RadioTimesJsonContext.Default.RtDay));
                File.Move(tmp, path, overwrite: true);
            }
            catch (Exception ex) { Console.WriteLine($"[RadioTimes] Couldn't save {path}: {ex.Message}"); }
        }
    }

    [JsonSerializable(typeof(RadioTimesPicks.RtDay))]
    internal sealed partial class RadioTimesJsonContext : JsonSerializerContext { }
}
