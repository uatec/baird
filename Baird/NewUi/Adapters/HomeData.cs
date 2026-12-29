using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Baird.Models;
using Baird.NewUi.Model;
using Baird.Services;
using Baird.ViewModels;

namespace Baird.NewUi.Adapters
{
    /// <summary>
    /// Home's rows from the existing services. The only place (with <see cref="HistoryWriter"/>) that touches the
    /// legacy view-model types. Every row survives a failing provider: it returns what it has.
    /// </summary>
    public sealed class HomeData
    {
        private readonly IDataService _data;
        private readonly IEpgService _epg;
        private readonly IJellyseerrService? _seerr;
        private static readonly TimeSpan EpgTimeout = TimeSpan.FromSeconds(4);

        private readonly ProgrammeArt? _art;
        /// <summary>How long On now waits for pictures it has to look up (cached after the first time).</summary>
        public static readonly TimeSpan ArtBudget = TimeSpan.FromSeconds(3);

        public HomeData(IDataService data, IEpgService epg, IJellyseerrService? seerr, ProgrammeArt? art = null)
        {
            _data = data; _epg = epg; _seerr = seerr; _art = art;
            if (_data != null) _data.WatchlistUpdated += (_, _) => WatchlistChanged?.Invoke();
        }

        /// <summary>The watchlist gained or lost a title (possibly raised off the UI thread).</summary>
        public event Action? WatchlistChanged;

        /// <summary>Fills in a picture for programmes the guide has none for, within <see cref="ArtBudget"/>.</summary>
        public async Task<Programme?[]> WithArtAsync(Programme?[] programmes)
        {
            if (_art == null) return programmes;
            using var cts = new CancellationTokenSource(ArtBudget);
            var looked = programmes.Select(async p =>
            {
                if (p == null || !string.IsNullOrEmpty(p.ImageUrl)) return p;
                try { return await _art.ForAsync(p, cts.Token).ConfigureAwait(false) is { } url ? p with { ImageUrl = url } : p; }
                catch { return p; }
            }).ToArray();
            await Task.WhenAny(Task.WhenAll(looked), Task.Delay(ArtBudget + TimeSpan.FromMilliseconds(200))).ConfigureAwait(false);
            // One slow title only goes without its picture: the rest (mostly answered at once from the cache) keep theirs, or every
            // On now card would lose its picture for a refresh and fade it back in at the next.
            return looked.Select((t, i) => t.IsCompletedSuccessfully ? t.Result : programmes[i]).ToArray();
        }

        public static PlayVia ViaOf(string source) =>
            source.StartsWith("Netflix", StringComparison.OrdinalIgnoreCase) || source.StartsWith("Disney", StringComparison.OrdinalIgnoreCase)
            || source == ItvxProvider.SourceName || source == Channel4Provider.SourceName ? PlayVia.Browser : PlayVia.Mpv; // Tubi: mpv, unless its engine finds DRM

        /// <summary>"S4 E2 · The Griffin Incident" when the provider says which episode it is, else the episode's title.</summary>
        private static string EpisodeLine(MediaItemViewModel m)
        {
            var title = !string.IsNullOrWhiteSpace(m.Subtitle) ? m.Subtitle : m.Name;
            var code = System.Text.RegularExpressions.Regex.Match(m.Details ?? "", @"^S(\d+)[ :]E(\d+)$");
            return code.Success ? $"S{code.Groups[1].Value} E{code.Groups[2].Value} · {title}" : title;
        }

        /// <summary>
        /// An episode is an episode when it names its show (every service does) or has a title of its own (Jellyfin history);
        /// its card is headed by the show, with the episode's number and title under it.
        /// </summary>
        private static HomeCard ItemCard(MediaItemViewModel m)
        {
            var series = m.Type == MediaType.Brand ? null : ShowData.SeriesOf(m.Data);
            var episode = m.Type != MediaType.Brand && (series != null || !string.IsNullOrWhiteSpace(m.Subtitle));
            var (resume, progress) = CatalogueSearch.LeftOff(m); // as search reads it: a finished item has no bar and plays from the start
            return new(m.Type == MediaType.Brand ? CardKind.Series : episode ? CardKind.Episode : CardKind.Film,
                m.Id, episode && series != null ? series.Name : m.Name,
                m.Type == MediaType.Brand ? m.Details : episode ? EpisodeLine(m) : m.Details,
                string.IsNullOrEmpty(m.ImageUrl) ? null : m.ImageUrl,
                progress,
                null, m.Source, m.StreamUrl is { Length: > 0 } ? ViaOf(m.Source) : PlayVia.None, m.StreamUrl, resume, Synopsis: m.Synopsis, Series: series);
        }

        /// <summary>Items taken off Continue watching (id → when), so they stay off until watched again. Null = not remembered.</summary>
        public string? HiddenPath { get; init; }
        public static string DefaultHiddenPath => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".baird", "up-next-hidden.json");
        private Dictionary<string, string>? _hidden;

        private Dictionary<string, string> Hidden()
        {
            if (_hidden != null) return _hidden;
            try
            {
                _hidden = HiddenPath != null && System.IO.File.Exists(HiddenPath)
                    ? System.Text.Json.JsonSerializer.Deserialize(System.IO.File.ReadAllText(HiddenPath), BairdJsonContext.Default.DictionaryStringString) ?? new()
                    : new();
            }
            catch (Exception ex) { Console.WriteLine($"[HomeData] Couldn't read hidden Continue watching items: {ex.Message}"); _hidden = new(); }
            return _hidden;
        }

        /// <summary>Takes an item off Continue watching (it comes back if it's watched again later).</summary>
        public Task HideFromUpNextAsync(string id)
        {
            var hidden = Hidden();
            hidden[id] = DateTime.Now.ToString("o", System.Globalization.CultureInfo.InvariantCulture);
            try
            {
                if (HiddenPath != null)
                {
                    System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(HiddenPath)!);
                    System.IO.File.WriteAllText(HiddenPath, System.Text.Json.JsonSerializer.Serialize(hidden, BairdJsonContext.Default.DictionaryStringString));
                }
            }
            catch (Exception ex) { Console.WriteLine($"[HomeData] Couldn't save hidden Continue watching items: {ex.Message}"); }
            return Task.CompletedTask;
        }

        private bool IsHidden(string id, DateTime lastWatched) =>
            Hidden().TryGetValue(id, out var at) && DateTime.TryParse(at, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var when) && when >= lastWatched;

        /// <summary>
        /// What comes after a finished episode (or null): set by the shell, which knows how to find the show. See <see cref="ShowData.FollowingAsync"/>.
        /// </summary>
        public Func<MediaItemViewModel, CancellationToken, Task<HomeCard?>>? FindNextAfter { get; set; }
        /// <summary>How many of the most recently finished items are asked about, and for how long each may take.</summary>
        public const int MaxFinishedLookups = 6;
        public static readonly TimeSpan NextLookupTimeout = TimeSpan.FromSeconds(8);
        private static readonly TimeSpan NextCacheFor = TimeSpan.FromMinutes(5);
        private readonly Dictionary<string, (DateTime When, HomeCard? Next)> _nextCache = new();

        // What was last read, for the phone's Now playing, which shows what Home has without asking again (any thread: each is a whole list,
        // swapped in when read and never changed after). Null until first read; a failed read keeps the last.
        private volatile IReadOnlyList<HomeCard>? _lastUpNext, _lastWatchlist, _lastOnNow;
        /// <summary>Continue watching as last read (null until it has been).</summary>
        public IReadOnlyList<HomeCard>? LastUpNext { get => _lastUpNext; private set => _lastUpNext = value; }
        /// <summary>The watchlist as last read (null until it has been).</summary>
        public IReadOnlyList<HomeCard>? LastWatchlist { get => _lastWatchlist; private set => _lastWatchlist = value; }
        /// <summary>On now as last read: each channel with what was on then (null until it has been).</summary>
        public IReadOnlyList<HomeCard>? LastOnNow { get => _lastOnNow; private set => _lastOnNow = value; }

        /// <summary>
        /// Continue watching: what you've watched for a minute or more, most recent first — channels, and videos you haven't finished.
        /// One entry per series: the episode watched last, to resume, or, when that one was finished, the episode after it (found
        /// through the library and Seerr). Episodes skimmed before it don't each ask to be resumed.
        /// </summary>
        public async Task<IReadOnlyList<HomeCard>> UpNextAsync()
        {
            try { return await UpNextOrThrowAsync().ConfigureAwait(false); }
            catch (Exception ex) { Console.WriteLine($"[HomeData] Continue watching failed: {ex.Message}"); return Array.Empty<HomeCard>(); }
        }

        /// <summary>
        /// Continue watching, or an exception if it couldn't be read. A refresh of what's already on screen uses this: a failure is not
        /// "nothing to continue", and must not take the row away.
        /// </summary>
        public async Task<IReadOnlyList<HomeCard>> UpNextOrThrowAsync()
        {
            {
                var watching = (await _data.GetContinueWatchingAsync().ConfigureAwait(false))
                    .Where(i => !IsHidden(i.Id, When(i))).OrderByDescending(When).ToList();
                var finished = FindNextAfter != null ? await FinishedAsync().ConfigureAwait(false) : new List<MediaItemViewModel>();

                // Each series is where it was watched last: only that episode counts, finished or not (most recent first, so the first seen wins).
                var taken = new HashSet<string>();
                bool Latest(MediaItemViewModel m) => SeriesKeyOf(m) is not { } k || taken.Add(k);
                var last = watching.Select(m => (m, Finished: false)).Concat(finished.Select(m => (m, Finished: true)))
                    .OrderByDescending(x => When(x.m)).Where(x => Latest(x.m)).ToList();
                var items = last.Where(x => !x.Finished).Select(x => x.m).ToList();
                var cards = await Task.WhenAll(items.Select(async i => i.IsLive || i.Type == MediaType.Channel ? await ChannelCardAsync(i).ConfigureAwait(false) : ItemCard(i))).ConfigureAwait(false);
                var list = items.Zip(cards, (m, c) => (When: When(m), Card: c)).Where(x => x.Card != null).Select(x => (x.When, Card: x.Card!)).ToList();

                if (FindNextAfter != null)
                    list.AddRange(await NextEpisodesAsync(last.Where(x => x.Finished).Select(x => x.m).Take(MaxFinishedLookups).ToList(), list.Select(x => x.Card.Id).ToHashSet()).ConfigureAwait(false));
                return LastUpNext = list.OrderByDescending(x => x.When).Select(x => x.Card).ToList();
            }
        }

        private static DateTime When(MediaItemViewModel m) => m.History?.LastWatched ?? DateTime.MinValue;

        /// <summary>
        /// The series an episode belongs to, by name (the same show on two services is one), so Continue watching keeps one entry for it.
        /// Null for anything that isn't an episode (a film, a channel): each of those is its own entry.
        /// </summary>
        internal static string? SeriesKeyOf(MediaItemViewModel m)
        {
            if (m.IsLive || m.Type is MediaType.Channel or MediaType.Brand) return null;
            var series = ShowData.SeriesOf(m.Data);
            if (series == null && string.IsNullOrWhiteSpace(m.Subtitle)) return null; // as ItemCard tells an episode from a film
            return SearchRelevance.Normalize(series?.Name ?? m.Name);
        }

        /// <summary>Videos watched to the end (not taken off Continue watching), most recent first: each may be followed by its next episode.</summary>
        private async Task<List<MediaItemViewModel>> FinishedAsync()
        {
            IEnumerable<MediaItemViewModel> history;
            try { history = await _data.GetHistoryItemsAsync().ConfigureAwait(false); }
            catch (Exception ex) { Console.WriteLine($"[HomeData] Finished episodes failed: {ex.Message}"); return new(); }
            return history.Where(i => i.History is { IsFinished: true } && !i.IsLive && i.Type == MediaType.Video && !IsHidden(i.Id, i.History!.LastWatched))
                .OrderByDescending(When).ToList();
        }

        private async Task<IReadOnlyList<(DateTime When, HomeCard Card)>> NextEpisodesAsync(IReadOnlyList<MediaItemViewModel> finished, HashSet<string> already)
        {
            var found = await Task.WhenAll(finished.Select(async m =>
            {
                var key = $"{m.Id}@{m.History!.LastWatched.Ticks}";
                lock (_nextCache)
                    if (_nextCache.TryGetValue(key, out var hit) && DateTime.UtcNow - hit.When < NextCacheFor) return hit.Next;
                try
                {
                    using var cts = new CancellationTokenSource(NextLookupTimeout);
                    var next = await FindNextAfter!(m, cts.Token).ConfigureAwait(false);
                    lock (_nextCache) _nextCache[key] = (DateTime.UtcNow, next);
                    return next;
                }
                catch (Exception ex)
                {
                    // A lookup that timed out says nothing about what's next: keep the last answer (stale) rather than drop the card for a refresh.
                    Console.WriteLine($"[HomeData] Next after {m.Name} failed: {ex.Message}");
                    lock (_nextCache) return _nextCache.TryGetValue(key, out var old) ? old.Next : null;
                }
            })).ConfigureAwait(false);

            var result = new List<(DateTime, HomeCard)>();
            var seen = new HashSet<string>(already);
            for (var k = 0; k < finished.Count; k++)
                if (found[k] is { } card && seen.Add(card.Id)) result.Add((finished[k].History!.LastWatched, card));
            return result;
        }

        /// <summary>A channel in Continue watching looks like its On now card (what's on now, no progress bar). Null if it can't be tuned any more.</summary>
        private async Task<HomeCard?> ChannelCardAsync(MediaItemViewModel m)
        {
            if (string.IsNullOrEmpty(m.StreamUrl)) return null;
            var channel = new Channel(m.Id, m.ChannelNumber ?? "", m.Name, string.IsNullOrEmpty(m.ImageUrl) ? null : m.ImageUrl, m.StreamUrl, m.IsRadio, m.SonosUrl);
            // A station has no guide: don't ask for one.
            var p = m.Id.StartsWith("radio:", StringComparison.Ordinal) ? null : await CurrentProgrammeAsync(m.Id).ConfigureAwait(false);
            var label = channel.Label;
            return new HomeCard(CardKind.Channel, m.Id, label, p?.Title ?? (channel.IsRadio ? "Radio" : null), channel.LogoUrl, null, channel.IsRadio ? "radio" : "live", "TV", PlayVia.Mpv, channel.StreamUrl, Channel: channel, Programme: p, Synopsis: p?.Synopsis);
        }

        /// <summary>Live channels in channel-number order, each with what's on now (when the guide answers in time).</summary>
        public Task<IReadOnlyList<HomeCard>> OnNowAsync(DateTimeOffset now) => OnNowAsync(now, null);

        /// <summary>As <see cref="OnNowAsync(DateTimeOffset)"/> for only the channels <paramref name="which"/> keeps: the guide and pictures are asked for those alone.</summary>
        public async Task<IReadOnlyList<HomeCard>> OnNowAsync(DateTimeOffset now, Func<Channel, bool>? which)
        {
            var channels = (await ChannelsAsync().ConfigureAwait(false)).Where(c => which == null || which(c)).ToList();
            var programmes = await WithArtAsync(await Task.WhenAll(channels.Select(c => CurrentProgrammeAsync(c.Id))).ConfigureAwait(false)).ConfigureAwait(false);
            var cards = channels.Select((c, k) =>
            {
                var p = programmes[k];
                return new HomeCard(CardKind.Channel, c.Id, c.Label, p?.Title ?? (c.IsRadio ? "Radio" : null), c.LogoUrl, p?.ProgressAt(now), c.IsRadio ? "radio" : "live",
                    "TV", PlayVia.Mpv, c.StreamUrl, Channel: c, Programme: p, Synopsis: p?.Synopsis);
            }).ToList();
            // Only every channel's row is Home's On now: a provider's live row (BBC channels alone) mustn't stand in for it on the phone.
            if (which == null) LastOnNow = cards;
            return cards;
        }

        /// <summary>Live channels that have a number (not 0) and a stream, in channel-number order (On now and the guide).</summary>
        public async Task<IReadOnlyList<Channel>> ChannelsAsync()
        {
            IEnumerable<MediaItemViewModel> listing;
            try { listing = await _data.GetListingAsync().ConfigureAwait(false); }
            catch (Exception ex) { Console.WriteLine($"[HomeData] Listing failed: {ex.Message}"); return Array.Empty<Channel>(); }

            return listing.Where(i => i.IsLive && !string.IsNullOrEmpty(i.ChannelNumber) && i.ChannelNumber != "0" && !string.IsNullOrEmpty(i.StreamUrl))
                .OrderBy(i => int.TryParse(i.ChannelNumber, out var n) ? n : int.MaxValue)
                .Select(i => new Channel(i.Id, i.ChannelNumber!, i.Name, string.IsNullOrEmpty(i.ImageUrl) ? null : i.ImageUrl, i.StreamUrl!, i.IsRadio, i.SonosUrl))
                .ToList();
        }

        public async Task<Programme?> CurrentProgrammeAsync(string channelId)
        {
            try
            {
                using var cts = new CancellationTokenSource(EpgTimeout);
                var task = _epg.GetCurrentProgrammeAsync(channelId);
                var done = await Task.WhenAny(task, Task.Delay(Timeout.Infinite, cts.Token)).ConfigureAwait(false);
                return done == task ? Map(await task.ConfigureAwait(false)) : null;
            }
            catch (Exception ex) { Console.WriteLine($"[HomeData] Guide for {channelId} failed: {ex.Message}"); return null; }
        }

        /// <summary>Home's row of what's worth watching on TV today (<see cref="TodayOnTv"/>).</summary>
        public const string TodayRow = "On TV today";
        /// <summary>How far ahead "today" looks.</summary>
        public static readonly TimeSpan TodayAhead = TimeSpan.FromHours(12);
        private const int MaxToday = 20;

        /// <summary>
        /// On TV today, from the guide: what's on now or starts in the next <see cref="TodayAhead"/>, picked from what the guide
        /// says (it has no genres or ratings). First, programmes of something you've watched (by name); then films (a release year,
        /// 75 minutes to four hours long, not the news). Each title once, at its earliest showing; radio never. In that order, then
        /// by start time, so what's on now leads each kind.
        /// </summary>
        public static IReadOnlyList<HomeCard> TodayOnTv(GuideModel guide, ISet<string> watched, DateTimeOffset now)
        {
            int? Kind(Programme p)
            {
                if (watched.Contains(SearchRelevance.Normalize(p.Title))) return 0;
                var length = p.End - p.Start;
                var film = p.Year != null && length >= TimeSpan.FromMinutes(75) && length <= TimeSpan.FromHours(4)
                    && !p.Title.Contains("news", StringComparison.OrdinalIgnoreCase);
                return film ? 1 : null;
            }
            return guide.Channels
                .Where(c => !c.Channel.IsRadio)
                .SelectMany(c => c.Schedule.Where(p => !p.NoInfo && p.End > now && p.Start < now + TodayAhead).Select(p => (c.Channel, P: p, Kind: Kind(p))))
                .Where(x => x.Kind != null)
                .OrderBy(x => x.P.Start)
                .GroupBy(x => SearchRelevance.Normalize(x.P.Title)).Select(g => g.First())
                .OrderBy(x => x.Kind).ThenBy(x => x.P.Start)
                .Take(MaxToday)
                .Select(x => TodayCard(x.Channel, x.P, now))
                .ToList();
        }

        /// <summary>How far a pick's start may be from the guide's for them to be one showing.</summary>
        public static readonly TimeSpan PickSlack = TimeSpan.FromMinutes(5);

        /// <summary>
        /// On TV today, from Radio Times' picks (<see cref="RadioTimesPicks"/>): those on our channels that are on now or start before
        /// the TV day ends (06:00), each programme once (its first showing not yet over), on now first, then by start. Each is the guide's
        /// own programme where it has one at that time (so it shows as the guide does), with Radio Times' picture and description where
        /// the guide has none; otherwise the pick as Radio Times lists it. Empty when nothing matches (the caller falls back to <see cref="TodayOnTv"/>).
        /// </summary>
        public static IReadOnlyList<HomeCard> TodayPicks(GuideModel guide, IReadOnlyList<RtPick> picks, DateTimeOffset now)
        {
            var until = RadioTimesPicks.DayStart(now).AddDays(1);
            var tv = guide.Channels.Where(c => !c.Channel.IsRadio).ToList();
            var ours = RadioTimesPicks.MatchChannels(picks.Select(p => p.ChannelTitle), tv.Select(c => c.Channel));
            var schedules = tv.GroupBy(c => c.Channel.Id).ToDictionary(g => g.Key, g => g.First().Schedule);
            return picks
                .Where(p => p.End > now && p.Start < until && ours.ContainsKey(p.ChannelTitle))
                .OrderBy(p => p.Start)
                .GroupBy(p => p.Id).Select(g => g.First())
                .Select(p =>
                {
                    var ch = ours[p.ChannelTitle];
                    var held = schedules.TryGetValue(ch.Id, out var s) ? s : Array.Empty<Programme>();
                    var prog = held.Where(x => !x.NoInfo && (x.Start - p.Start).Duration() <= PickSlack).OrderBy(x => (x.Start - p.Start).Duration()).FirstOrDefault();
                    prog = prog == null
                        ? new Programme($"rt:{p.Id}", ch.Id, p.Title, null, p.Description, p.Start, p.End, ImageUrl: p.ImageUrl)
                        : prog with { ImageUrl = prog.ImageUrl ?? p.ImageUrl, Synopsis = prog.Synopsis ?? p.Description };
                    return (Channel: ch, P: prog);
                })
                .Where(x => x.P.End > now)
                .OrderBy(x => x.P.IsOnAt(now) ? 0 : 1).ThenBy(x => x.P.Start)
                .Take(MaxToday)
                .Select(x => TodayCard(x.Channel, x.P, now))
                .ToList();
        }

        /// <summary>A programme on Home's On TV today: its picture, and where and when ("Channel 4 · on now", "Film4 · 21:00").</summary>
        public static HomeCard TodayCard(Channel ch, Programme p, DateTimeOffset now)
        {
            var on = p.IsOnAt(now);
            return new HomeCard(CardKind.Episode, $"today:{ch.Id}:{p.Id}", p.Title, $"{ch.Name} · {(on ? "on now" : CatalogueSearch.When(p, now))}",
                p.ImageUrl ?? ch.LogoUrl, on ? p.ProgressAt(now) : null, on ? "live" : null, "TV", PlayVia.Mpv, ch.StreamUrl,
                Channel: ch, Programme: p, Synopsis: p.Synopsis, BackdropUrl: p.ImageUrl);
        }

        /// <summary>Names of what you've watched (episodes by their series), for <see cref="TodayOnTv"/>.</summary>
        public async Task<ISet<string>> WatchedNamesAsync()
        {
            var names = new HashSet<string>();
            try
            {
                foreach (var m in await _data.GetHistoryItemsAsync().ConfigureAwait(false))
                {
                    if (m.IsLive || m.Type == MediaType.Channel) continue;
                    var key = SeriesKeyOf(m) ?? SearchRelevance.Normalize(m.Name ?? "");
                    if (key.Length > 0) names.Add(key);
                }
            }
            catch (Exception ex) { Console.WriteLine($"[HomeData] Watched names failed: {ex.Message}"); }
            return names;
        }

        /// <summary>The channel's programmes the guide service already holds (from asking what's on now), in order; never asks again.</summary>
        public IReadOnlyList<Programme> HeldSchedule(string channelId) =>
            _epg.HeldSchedule(channelId).Select(Map).OfType<Programme>().OrderBy(p => p.Start).ToList();

        /// <summary>The first programme starting after what's on now (for "Next: 18:30 Regional News").</summary>
        public async Task<Programme?> NextProgrammeAsync(string channelId, DateTimeOffset now)
        {
            try
            {
                using var cts = new CancellationTokenSource(EpgTimeout);
                var task = _epg.GetChannelScheduleAsync(channelId, 4);
                var done = await Task.WhenAny(task, Task.Delay(Timeout.Infinite, cts.Token)).ConfigureAwait(false);
                if (done != task) return null;
                return (await task.ConfigureAwait(false)).Select(Map).Where(p => p != null && p.Start > now).OrderBy(p => p!.Start).FirstOrDefault();
            }
            catch (Exception ex) { Console.WriteLine($"[HomeData] Next on {channelId} failed: {ex.Message}"); return null; }
        }

        public static Programme? Map(EpgProgram? p) => p == null || p.StartUnix <= 0 ? null :
            new Programme(p.Id, p.ChannelId, p.Title, string.IsNullOrWhiteSpace(p.Subtitle) ? null : p.Subtitle,
                string.IsNullOrWhiteSpace(p.DisplayDetails) ? null : p.DisplayDetails,
                DateTimeOffset.FromUnixTimeSeconds(p.StartUnix), DateTimeOffset.FromUnixTimeSeconds(p.StopUnix), ImageUrl: p.ImageUrl, Year: p.Year);

        public async Task<IReadOnlyList<HomeCard>> WatchlistAsync()
        {
            try { return await WatchlistOrThrowAsync().ConfigureAwait(false); }
            catch (Exception ex) { Console.WriteLine($"[HomeData] Watchlist failed: {ex.Message}"); return Array.Empty<HomeCard>(); }
        }

        /// <summary>The watchlist, or an exception if it couldn't be read (a refresh keeps what's shown rather than emptying the row).</summary>
        public async Task<IReadOnlyList<HomeCard>> WatchlistOrThrowAsync() =>
            LastWatchlist = (await Task.WhenAll((await _data.GetWatchlistItemsAsync().ConfigureAwait(false)).ToList()
                .Select(async i => i.IsLive || i.Type == MediaType.Channel ? await ChannelCardAsync(i).ConfigureAwait(false) ?? ItemCard(i) : ItemCard(i))).ConfigureAwait(false)).ToList();

        /// <summary>Seerr trending: titles you can request (or already have).</summary>
        public async Task<IReadOnlyList<HomeCard>> DiscoverAsync()
        {
            if (_seerr == null) return Array.Empty<HomeCard>();
            try
            {
                var results = await _seerr.GetTrendingAsync(1).ConfigureAwait(false);
                return results.Select(RequestableCard).ToList();
            }
            catch (Exception ex) { Console.WriteLine($"[HomeData] Discover failed: {ex.Message}"); return Array.Empty<HomeCard>(); }
        }

        /// <summary>
        /// Home's row of what's popular on a provider ("Popular on Netflix"), one per provider after Discover, in the icons' order. Choosing
        /// from one enters that provider's space (its opening, then the title's page inside it), so it's clearly part of that app.
        /// </summary>
        public static string ServiceRowTitle(Provider p) => $"Popular on {p.Name}";

        /// <summary>
        /// A provider's row on Home: Seerr's trending for it, or, for a provider with rows of its own (<see cref="Providers.NoTmdb"/>, Tubi),
        /// what <see cref="OwnPopular"/> gives (nothing when unset or when it fails).
        /// </summary>
        public async Task<IReadOnlyList<HomeCard>> ServiceRowAsync(Provider p)
        {
            if (p.TmdbId != Providers.NoTmdb) return await ServiceTrendingAsync(p.TmdbId).ConfigureAwait(false);
            if (OwnPopular is not { } own) return Array.Empty<HomeCard>();
            try { return await own(p).ConfigureAwait(false); }
            catch (Exception ex) { Console.WriteLine($"[HomeData] Popular on {p.Name} failed: {ex.Message}"); return Array.Empty<HomeCard>(); }
        }

        /// <summary>What's popular on a provider with rows of its own (set by the shell: Tubi's from <see cref="TubiRowSource"/>).</summary>
        public Func<Provider, Task<IReadOnlyList<HomeCard>>>? OwnPopular { get; set; }

        /// <summary>The provider whose Home row this is (<see cref="ServiceRowTitle"/>); null for any other row.</summary>
        public static Provider? ServiceOfRow(string? row) => row == null ? null : Providers.All.FirstOrDefault(p => ServiceRowTitle(p) == row);

        /// <summary>The providers row on Home: one round icon per provider, in order. Needs no network.</summary>
        public static IReadOnlyList<HomeCard> ProviderCards() => Providers.All
            .Select(p => new HomeCard(CardKind.Provider, $"provider:{p.Key}", p.Name, null, null, null, null, p.Service, PlayVia.None))
            .ToList();

        private const int ServiceRowCards = 20;
        /// <summary>How long a complete trending list is reused, so coming back to Home doesn't ask Seerr again.</summary>
        public TimeSpan ServiceCacheLifetime { get; init; } = TimeSpan.FromMinutes(30);
        /// <summary>How long an empty or half answer (movies or series missing) is reused before Seerr is asked again.</summary>
        public TimeSpan ServiceRetryLifetime { get; init; } = TimeSpan.FromMinutes(2);
        /// <summary>Each service's trending answer: films and series interleaved, and its series alone (in Seerr's order).</summary>
        private readonly System.Collections.Concurrent.ConcurrentDictionary<int, (DateTime At, TimeSpan Keep, ServiceTrending Trending)> _service = new();
        /// <summary>A service's trending pair while it's being asked for: a second caller waits for it rather than asking again.</summary>
        private readonly Dictionary<int, Task<ServiceTrending>> _serviceLoading = new();

        private sealed record ServiceTrending(IReadOnlyList<HomeCard> Cards, IReadOnlyList<HomeCard> Series)
        {
            public static readonly ServiceTrending None = new(Array.Empty<HomeCard>(), Array.Empty<HomeCard>());
        }

        /// <summary>Movies and series alternated (movie first), at most <paramref name="max"/> in all.</summary>
        internal static List<JellyseerrSearchResult> Interleave(IReadOnlyList<JellyseerrSearchResult> movies, IReadOnlyList<JellyseerrSearchResult> tv, int max)
        {
            var merged = new List<JellyseerrSearchResult>();
            for (var i = 0; i < Math.Max(movies.Count, tv.Count) && merged.Count < max; i++)
            {
                if (i < movies.Count) merged.Add(movies[i]);
                if (i < tv.Count && merged.Count < max) merged.Add(tv[i]);
            }
            return merged;
        }

        /// <summary>A Seerr result as a card wearing the pill for where it stands (<see cref="SeerrCard"/>): "get", "requested", "partial" or none.</summary>
        internal static HomeCard RequestableCard(JellyseerrSearchResult r)
        {
            var card = SeerrCard(r);
            return card with { Badge = CatalogueSearch.BadgeOf(card.Title!.Availability) };
        }

        /// <summary>
        /// A Seerr result as a card, nothing to play, no pill (a provider's space wears none): it carries Seerr's status as its title, so
        /// its pill, its page, its hold menu and Delete all read the same answer.
        /// </summary>
        internal static HomeCard SeerrCard(JellyseerrSearchResult r)
        {
            var kind = r.MediaType == "tv" ? TitleKind.Series : TitleKind.Film;
            var key = $"tmdb:{r.MediaType}:{r.Id}";
            var poster = r.PosterPath is { Length: > 0 } pp ? $"https://image.tmdb.org/t/p/w500{pp}" : null;
            var year = r.ReleaseDate is { Length: >= 4 } d ? d[..4] : null;
            var title = new CatalogueTitle(key, kind, r.Title, CatalogueSearch.YearOf(year), poster, r.Overview, Array.Empty<TitleSource>(),
                new SeerrRef(r.Id, r.MediaType, r.MediaInfoStatus == 0 ? 1 : r.MediaInfoStatus));
            return new(kind == TitleKind.Series ? CardKind.Series : CardKind.Film, key, r.Title, year, poster, null, null, "Seerr", PlayVia.None, Synopsis: r.Overview,
                BackdropUrl: r.BackdropPath is { Length: > 0 } bp ? $"https://image.tmdb.org/t/p/w780{bp}" : null,
                Rating: r.VoteAverage > 0 ? r.VoteAverage : null, Title: title);
        }

        /// <summary>
        /// The names in the trending lists already loaded (the top rows of the providers' spaces), never asking for any: each
        /// provider's first, then each one's second, and so on.
        /// </summary>
        public IReadOnlyList<string> HeldTrendingTitles()
        {
            var rows = Providers.All
                .Select(p => _service.TryGetValue(p.TmdbId, out var held) ? held.Trending.Cards : ServiceTrending.None.Cards).ToList();
            return Enumerable.Range(0, rows.Max(r => r.Count))
                .SelectMany(i => rows.Where(r => i < r.Count).Select(r => r[i].Label)).ToList();
        }

        /// <summary>What's popular on one streaming service in the UK (Seerr/TMDB): movies and series interleaved.</summary>
        public async Task<IReadOnlyList<HomeCard>> ServiceTrendingAsync(int providerId) => (await ServiceTrendingPairAsync(providerId).ConfigureAwait(false)).Cards;

        /// <summary>The series half of <see cref="ServiceTrendingAsync"/>'s answer, in Seerr's order (Netflix's Top 10): the same cached call.</summary>
        public async Task<IReadOnlyList<HomeCard>> ServiceTrendingSeriesAsync(int providerId) => (await ServiceTrendingPairAsync(providerId).ConfigureAwait(false)).Series;

        /// <summary>The cached pair while fresh; else one ask of Seerr (films and series), shared by everyone asking meanwhile.</summary>
        private Task<ServiceTrending> ServiceTrendingPairAsync(int providerId)
        {
            if (_seerr == null || providerId == Providers.NoTmdb) return Task.FromResult(ServiceTrending.None);
            if (_service.TryGetValue(providerId, out var hit) && DateTime.UtcNow - hit.At < hit.Keep) return Task.FromResult(hit.Trending);
            lock (_serviceLoading)
            {
                if (_serviceLoading.TryGetValue(providerId, out var loading)) return loading;
                var load = LoadServiceTrendingAsync(_seerr, providerId);
                if (load.IsCompleted) return load;
                _serviceLoading[providerId] = load;
                _ = load.ContinueWith(_ => { lock (_serviceLoading) _serviceLoading.Remove(providerId); }, TaskScheduler.Default);
                return load;
            }
        }

        private async Task<ServiceTrending> LoadServiceTrendingAsync(IJellyseerrService seerr, int providerId)
        {
            var failed = false;
            async Task<List<JellyseerrSearchResult>> Ask(string type)
            {
                try { return (await seerr.GetProviderTrendingAsync(providerId, type).ConfigureAwait(false)).ToList(); }
                catch (Exception ex) { failed = true; Console.WriteLine($"[HomeData] Trending {type} for provider {providerId} failed: {ex.Message}"); return new(); }
            }
            var movies = Ask("movie");
            var tv = Ask("tv");
            await Task.WhenAll(movies, tv).ConfigureAwait(false);
            var m = movies.Result; var t = tv.Result;
            var trending = new ServiceTrending(Interleave(m, t, ServiceRowCards).Select(SeerrCard).ToList(), t.Select(SeerrCard).ToList());
            // Only a full answer (movies and series, no errors) is kept for long; an empty or half answer is retried soon.
            var complete = !failed && m.Count > 0 && t.Count > 0;
            _service[providerId] = (DateTime.UtcNow, complete ? ServiceCacheLifetime : ServiceRetryLifetime, trending);
            return trending;
        }
        /// <summary>A Downloads tile's two messages: <see cref="Badge"/> is the state (the pill), <see cref="Scope"/> says which part.</summary>
        public sealed record DownloadView(string Badge, double? Progress, string Scope);

        /// <summary>A request nobody has found anything for after this long says "Not found" instead of "Searching".</summary>
        public static readonly TimeSpan NotFoundAfter = TimeSpan.FromDays(3);

        private static DateTime When(string s) => DateTime.TryParse(s, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var d) ? d : DateTime.MinValue;

        /// <summary>"S1–3", "S1, S3–4": season numbers as runs.</summary>
        public static string Runs(IEnumerable<int> numbers)
        {
            var parts = new List<string>();
            int? from = null, to = null;
            void Flush() { if (from != null) parts.Add(from == to ? $"S{from}" : $"S{from}–{to}"); }
            foreach (var n in numbers.Distinct().OrderBy(n => n))
            {
                if (from != null && n == to + 1) { to = n; continue; }
                Flush();
                from = to = n;
            }
            Flush();
            return string.Join(", ", parts);
        }

        /// <summary>The seasons asked for across all of a title's requests (a series can be requested a season at a time).</summary>
        public static Dictionary<(string Type, int Tmdb), IReadOnlyList<int>> RequestedSeasonsByTitle(IEnumerable<JellyseerrRequest> requests) =>
            requests.Where(r => r.MediaType == "tv").GroupBy(r => (r.MediaType, r.TmdbId))
                .ToDictionary(g => g.Key, g => (IReadOnlyList<int>)g.SelectMany(r => r.RequestedSeasons).Distinct().OrderBy(n => n).ToList());

        /// <summary>
        /// Where a request has got to. The pill: "requested" (awaiting approval), "searching", "out:18 Dec" (not released),
        /// "dl:42" (downloading, with a progress bar), "part" (some of what was asked for is here), "ready" (everything that was
        /// asked for is here, but not the whole show), "complete" (the whole show), "notfound" (nothing found for days) or
        /// "declined". The scope line says which seasons, and how many episodes are still to come.
        /// </summary>
        /// <param name="requested">The seasons asked for across the title's requests; empty when Seerr doesn't say (then the seasons it knows of stand in).</param>
        public static DownloadView Describe(JellyseerrRequest r, IReadOnlyCollection<int> requested, DateTime now)
        {
            var askedAt = When(r.CreatedAt);
            var asked = askedAt > DateTime.MinValue ? askedAt.ToLocalTime().ToString("d MMM") : null;
            var overall = r.DownloadProgress;
            var progress = overall / 100;
            string? notOut = DateTime.TryParse(r.ReleaseDate, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var rel) && rel.Date > now.Date
                ? $"out:{rel:d MMM}{(rel.Year != now.Year ? $" {rel.Year}" : "")}" : null;
            // Approved and being looked for (Seerr's media "processing" or further on), as against still awaiting approval.
            var looking = r.Status != 1 && r.MediaInfoStatus >= 3;
            var waitedLong = askedAt > DateTime.MinValue && now - askedAt >= NotFoundAfter;

            if (r.MediaType != "tv")
            {
                if (r.Status == 3) return new("declined", null, "Declined");
                if (r.MediaInfoStatus == 5) return new("ready", null, "Film");
                if (overall is { } pc) return new($"dl:{pc:0}", pc / 100, "Downloading");
                if (!looking) return new("requested", null, asked == null ? "Requested" : $"Asked {asked}");
                if (notOut != null) return new(notOut, null, "Not released yet");
                return waitedLong ? new("notfound", null, "Nothing found yet") : new("searching", null, "Looking for it");
            }

            var status = new Dictionary<int, int>();
            foreach (var s in r.Seasons) status[s.Number] = s.Status;
            int Of(int n) => status.TryGetValue(n, out var st) ? st : 1;
            var all = r.Seasons.Where(s => s.Number > 0).Select(s => s.Number).ToList();
            // A season deleted (7) or blocklisted (6) is neither here nor on the way, so it is no longer part of what was asked for.
            var asking = (requested.Count > 0 ? requested.Where(n => n > 0) : all.Where(n => Of(n) >= 2)).Where(n => Of(n) is not (6 or 7)).Distinct().OrderBy(n => n).ToList();
            var scope = asking.Count > 0 ? Runs(asking) : "";
            string With(string tail) => scope.Length == 0 ? tail : $"{scope} · {tail}";

            if (r.Status == 3) return new("declined", null, With("declined"));
            if (r.MediaInfoStatus == 5 || (all.Count > 0 && all.All(n => Of(n) == 5)))
                return new("complete", null, all.Count > 1 ? $"All {all.Count} seasons" : "The whole series");
            var ready = asking.Where(n => Of(n) == 5).ToList();
            var onTheWay = asking.Where(n => Of(n) != 5).ToList();
            if (asking.Count > 0 && onTheWay.Count == 0)
                return new("ready", null, all.Count > asking.Count ? $"{scope} of {all.Count} seasons" : scope);

            int Coming(IEnumerable<int> seasons) => r.Downloads.Where(d => d.Season is { } s && seasons.Contains(s)).Select(d => (d.Season, d.Episode)).Distinct().Count();
            string ToGo(int episodes) => episodes == 1 ? "1 episode to go" : $"{episodes} episodes to go";

            if (ready.Count > 0 || asking.Any(n => Of(n) == 4))
            {
                var eps = Coming(onTheWay);
                // Short words: the line has one row of a poster tile ("S1 ready · S2 6 to go" fits, "...6 episodes to go" doesn't).
                var rest = $"{Runs(onTheWay)} {(eps > 0 ? $"{eps} to go" : onTheWay.All(n => Of(n) == 4) ? "partly" : "coming")}";
                return new("part", progress, ready.Count > 0 ? $"{Runs(ready)} ready · {rest}" : rest);
            }
            if (overall is { } p)
            {
                var eps = Coming(asking);
                return new($"dl:{p:0}", p / 100, eps > 0 ? With(ToGo(eps)) : scope);
            }
            if (!looking) return new("requested", null, asked == null ? scope : With($"asked {asked}"));
            if (notOut != null) return new(notOut, null, With("not out yet"));
            return waitedLong ? new("notfound", null, With("not found yet")) : new("searching", null, With("looking for it"));
        }

        /// <summary>How long a request that has arrived stays in Downloads.</summary>
        public static readonly TimeSpan KeepArrivedFor = TimeSpan.FromDays(14);

        /// <summary>
        /// Downloads: what's been asked of Seerr, newest request first, one card per title, each saying where it's got to
        /// (requested, downloading n%, partly here, ready). Arrived titles drop off after <see cref="KeepArrivedFor"/>.
        /// </summary>
        public async Task<IReadOnlyList<HomeCard>> DownloadsAsync()
        {
            try { return await DownloadsOrThrowAsync().ConfigureAwait(false); }
            catch (Exception ex) { Console.WriteLine($"[HomeData] Downloads failed: {ex.Message}"); return Array.Empty<HomeCard>(); }
        }

        /// <summary>Downloads, or an exception if Seerr couldn't answer (a refresh keeps what's shown rather than emptying the row).</summary>
        public async Task<IReadOnlyList<HomeCard>> DownloadsOrThrowAsync()
        {
            if (_seerr == null) return Array.Empty<HomeCard>();
            {
                var cutoff = DateTime.UtcNow - KeepArrivedFor;
                var requests = (await _seerr.GetRequestsAsync().ConfigureAwait(false)).ToList();
                var asked = RequestedSeasonsByTitle(requests);
                return requests
                    .Where(r => r.MediaInfoStatus is not (6 or 7)) // deleted from the server, or blocklisted: nothing left to follow
                    .Where(r => r.MediaInfoStatus != 5 || When(r.UpdatedAt) >= cutoff)
                    .OrderByDescending(r => When(r.CreatedAt))
                    .DistinctBy(r => (r.MediaType, r.TmdbId))
                    .Select(r =>
                    {
                        var tv = r.MediaType == "tv";
                        var view = Describe(r, asked.TryGetValue((r.MediaType, r.TmdbId), out var seasons) ? seasons : Array.Empty<int>(), DateTime.Now);
                        var poster = r.PosterPath is { Length: > 0 } pp ? $"https://image.tmdb.org/t/p/w500{pp}" : null;
                        var kind = tv ? TitleKind.Series : TitleKind.Film;
                        var title = new CatalogueTitle($"tmdb:{r.MediaType}:{r.TmdbId}", kind, r.Title, CatalogueSearch.YearOf(r.ReleaseDate), poster, null,
                            Array.Empty<TitleSource>(), new SeerrRef(r.TmdbId, r.MediaType, r.MediaInfoStatus == 0 ? 1 : r.MediaInfoStatus));
                        return new HomeCard(tv ? CardKind.Series : CardKind.Film, $"tmdb:{r.MediaType}:{r.TmdbId}", r.Title, view.Scope, poster,
                            view.Progress, view.Badge, "Seerr", PlayVia.None, Title: title);
                    })
                    .ToList();
            }
        }
    }


    /// <summary>Saves watch progress through the legacy history service (which wants a MediaItemViewModel).</summary>
    public sealed class HistoryWriter
    {
        private readonly IDataService _data;
        public HistoryWriter(IDataService data) => _data = data;

        /// <summary>A trailer plays from YouTube: nothing in the catalogue to resume, so it stays out of watch history.</summary>
        public const string TrailerItemPrefix = "trailer:";

        /// <summary>Whether playing this item leaves progress behind. Phone links and trailers aren't in any catalogue.</summary>
        public static bool Tracks(string itemId) =>
            !itemId.StartsWith(NewShellView.PhoneItemPrefix, StringComparison.Ordinal) && !itemId.StartsWith(TrailerItemPrefix, StringComparison.Ordinal);

        public async Task SaveAsync(string itemId, TimeSpan position, TimeSpan duration)
        {
            try
            {
                var item = await _data.GetItemAsync(itemId).ConfigureAwait(false);
                if (item == null) { Console.WriteLine($"[HistoryWriter] Unknown item {itemId}; progress not saved."); return; }
                await _data.UpsertHistoryAsync(item, position, duration).ConfigureAwait(false);
            }
            catch (Exception ex) { Console.WriteLine($"[HistoryWriter] Save failed for {itemId}: {ex.Message}"); }
        }
    }
}
