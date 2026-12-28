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
    /// One search for everything: the providers (shows, films, channels), Seerr (titles you can request) and the guide
    /// (what's on). Results are grouped by title, not by provider: the same show on Jellyfin and iPlayer is one result
    /// that says where it's available, and a Seerr match for it adds what can be requested. Each source that fails or
    /// is slow contributes nothing rather than holding the rest back.
    /// </summary>
    public sealed class CatalogueSearch
    {
        private readonly IDataService _data;
        private readonly IEpgService _epg;
        private readonly IJellyseerrService? _seerr;
        private readonly ISearchHistoryService? _history;
        private readonly TimeSpan _timeout;
        private DateTimeOffset? _guideAsked;
        /// <summary>How often a search asks the guide service for the whole guide: as often as the Guide's own load (<see cref="GuideData.Fresh"/>).</summary>
        private static readonly TimeSpan GuideAskEvery = GuideData.Fresh;
        public const int MaxSeerrOnly = 12;

        public CatalogueSearch(IDataService data, IEpgService epg, IJellyseerrService? seerr, ISearchHistoryService? history = null, TimeSpan? timeout = null)
        {
            _data = data; _epg = epg; _seerr = seerr; _history = history; _timeout = timeout ?? TimeSpan.FromSeconds(15);
        }

        // ------------------------------------------------------------------ names, services
        /// <summary>"Jellyfin: host" → "Jellyfin"; TvHeadend's channels are "Live TV".</summary>
        public static string ServiceOf(string source) => source.Split(':')[0].Trim();

        /// <summary>Your own copy first, then other players, then the browser services.</summary>
        public static int ServiceRank(string service) => service switch
        {
            "Jellyfin" => 0,
            "BBC iPlayer" => 1,
            "YouTube" => 3,
            "Tubi" => 5, // free with adverts, and its DRM titles play in the browser: after every other copy
            _ => HomeData.ViaOf(service) == PlayVia.Browser ? 4 : 2,
        };

        public static int? YearOf(string? text) =>
            text is { Length: >= 4 } && int.TryParse(text[..4], out var y) && y > 1900 && y < 2200 ? y : null;

        /// <summary>
        /// A title found only on YouTube. Anyone can upload there under any name, so a name that matches is no evidence that a programme is
        /// on it: such a title is never the same as one from another service or from Seerr (each stays its own result).
        /// </summary>
        public static bool OnYouTube(CatalogueTitle t) => t.Sources.Count > 0 && t.Sources.All(s => s.Service == YouTubeService.SourceName);

        private static bool SameTitle(CatalogueTitle t, TitleKind kind, string name, int? year, string? subtitle = null) =>
            t.Kind == kind && SearchRelevance.Normalize(t.Name) == SearchRelevance.Normalize(name)
            && (t.Year == null || year == null || Math.Abs(t.Year.Value - year.Value) <= 1)
            && (kind != TitleKind.Episode || SearchRelevance.Normalize(t.Subtitle) == SearchRelevance.Normalize(subtitle));

        private static TitleKind KindOf(MediaItemViewModel m) =>
            m.Type is MediaType.Brand or MediaType.Folder ? TitleKind.Series : !string.IsNullOrWhiteSpace(m.Subtitle) ? TitleKind.Episode : TitleKind.Film;

        /// <summary>Where an item was left off, and how far through: nothing for one never started or finished (no bar; it plays from the start).</summary>
        public static (TimeSpan Resume, double? Progress) LeftOff(MediaItemViewModel m) =>
            m.History is { } h && !h.IsFinished && h.LastPosition > TimeSpan.Zero ? (m.LastPosition, m.Progress) : (TimeSpan.Zero, null);

        public static TitleSource SourceOf(MediaItemViewModel m)
        {
            var service = ServiceOf(m.Source);
            var (resume, progress) = LeftOff(m);
            return new TitleSource(service, m.Id, m.Type == MediaType.Brand ? HomeData.ViaOf(m.Source) : m.StreamUrl is { Length: > 0 } ? HomeData.ViaOf(m.Source) : PlayVia.None,
                m.StreamUrl is { Length: > 0 } s ? s : null, resume, progress, m.Duration, m.History?.LastWatched);
        }

        // ------------------------------------------------------------------ grouping
        /// <summary>
        /// Group provider items and Seerr results by title. Channels are returned separately. The same title from several
        /// providers merges (sources best first); a Seerr result for a title you have attaches to it, and one you don't
        /// becomes a title with nothing to play (requestable, requested, or in the library per Seerr).
        /// </summary>
        public static (List<CatalogueTitle> Titles, List<MediaItemViewModel> Channels) Group(IEnumerable<MediaItemViewModel> items, IEnumerable<JellyseerrSearchResult> seerr)
        {
            var titles = new List<CatalogueTitle>();
            var channels = new List<MediaItemViewModel>();
            foreach (var m in items)
            {
                if (m.IsLive || m.Type == MediaType.Channel)
                {
                    if (channels.All(c => c.Id != m.Id)) channels.Add(m);
                    continue;
                }
                if (m.Type == MediaType.Audio || string.IsNullOrWhiteSpace(m.Name)) continue;
                var kind = KindOf(m);
                var year = YearOf(m.Details);
                var src = SourceOf(m);
                var youTube = src.Service == YouTubeService.SourceName;
                var i = titles.FindIndex(t => OnYouTube(t) == youTube && SameTitle(t, kind, m.Name, year, m.Subtitle));
                if (i < 0)
                {
                    titles.Add(new CatalogueTitle($"{kind}:{SearchRelevance.Normalize(m.Name)}:{year}:{m.Id}", kind, m.Name, year,
                        string.IsNullOrEmpty(m.ImageUrl) ? null : m.ImageUrl, string.IsNullOrWhiteSpace(m.Synopsis) ? null : m.Synopsis,
                        new[] { src }, Subtitle: string.IsNullOrWhiteSpace(m.Subtitle) ? null : m.Subtitle));
                    continue;
                }
                var t = titles[i];
                if (t.Sources.Any(s => s.ItemId == src.ItemId)) continue;
                titles[i] = t with
                {
                    Year = t.Year ?? year,
                    ImageUrl = t.ImageUrl ?? (string.IsNullOrEmpty(m.ImageUrl) ? null : m.ImageUrl),
                    Synopsis = t.Synopsis ?? (string.IsNullOrWhiteSpace(m.Synopsis) ? null : m.Synopsis),
                    Sources = t.Sources.Append(src).OrderBy(s => ServiceRank(s.Service)).ToList(),
                };
            }

            var seerrOnly = 0;
            foreach (var r in seerr)
            {
                var kind = r.MediaType == "tv" ? TitleKind.Series : r.MediaType == "movie" ? TitleKind.Film : (TitleKind?)null;
                if (kind == null || string.IsNullOrWhiteSpace(r.Title)) continue;
                var year = YearOf(r.ReleaseDate);
                var poster = r.PosterPath is { Length: > 0 } pp ? $"https://image.tmdb.org/t/p/w500{pp}" : null;
                var seerrRef = new SeerrRef(r.Id, r.MediaType, r.MediaInfoStatus == 0 ? 1 : r.MediaInfoStatus);
                var i = titles.FindIndex(t => t.Seerr == null && !OnYouTube(t) && SameTitle(t, kind.Value, r.Title, year));
                if (i >= 0)
                {
                    var t = titles[i];
                    titles[i] = t with { Seerr = seerrRef, Year = t.Year ?? year, ImageUrl = t.ImageUrl ?? poster, Synopsis = t.Synopsis ?? r.Overview };
                    continue;
                }
                if (titles.Any(t => t.Seerr?.TmdbId == r.Id && t.Seerr.MediaType == r.MediaType) || seerrOnly >= MaxSeerrOnly) continue;
                seerrOnly++;
                titles.Add(new CatalogueTitle($"tmdb:{r.MediaType}:{r.Id}", kind.Value, r.Title, year, poster, string.IsNullOrWhiteSpace(r.Overview) ? null : r.Overview,
                    Array.Empty<TitleSource>(), seerrRef));
            }
            return (titles, channels);
        }

        /// <summary>
        /// Results inside a provider: only titles it has (a title it shares with Jellyfin stays; channels, listings and what only
        /// Seerr has go), each preferring its copy, so it opens (and plays) inside the provider. Each stays in its section. The TV's
        /// search inside a space and the phone's use it.
        /// </summary>
        public static SearchResults Inside(SearchResults r, string service)
        {
            List<SearchHit> Its(IEnumerable<SearchHit> hits) => hits
                .Where(h => h is { Title: { } t } && t.Sources.Any(s => s.Service == service))
                .Select(h =>
                {
                    var t = (h.Title! with { PreferService = service }).Preferring();
                    return h with { Card = CardOf(t), Title = t };
                })
                .ToList();
            return r with { Live = Array.Empty<SearchHit>(), OnDemand = Its(r.OnDemand), OnTv = Array.Empty<SearchHit>(), YouTube = Its(r.YouTube) };
        }

        // ------------------------------------------------------------------ cards
        /// <summary>A title's card. While the library is still answering (<paramref name="checking"/>), a title with nothing
        /// to play yet says so rather than "not in your library".</summary>
        public static HomeCard CardOf(CatalogueTitle t, bool checking = false)
        {
            var best = t.Best;
            var unsure = checking && t.Sources.Count == 0;
            var badge = unsure ? null : BadgeOf(t.Availability);
            var where = unsure ? ShowDetails.Checking : t.Where;
            var sub = t.Kind == TitleKind.Episode ? t.Subtitle : $"{(t.Year is { } y ? $"{y} · " : "")}{where}";
            return new HomeCard(t.Kind switch { TitleKind.Series => CardKind.Series, TitleKind.Episode => CardKind.Episode, _ => CardKind.Film },
                best?.ItemId ?? t.Key, t.Name, sub, t.ImageUrl, best?.Progress, badge, best?.Service ?? "Seerr",
                best?.Via ?? PlayVia.None, best?.StreamUrl, best?.Resume ?? TimeSpan.Zero, Synopsis: t.Synopsis, Title: t);
        }

        /// <summary>The pill a title's card wears for where it stands: none when it plays or is in the library.</summary>
        public static string? BadgeOf(Availability a) => a switch
        {
            Availability.Get => "get",
            Availability.Requested => "requested",
            Availability.Partial => "partial",
            _ => null,
        };

        /// <summary>A channel as search lists it: what's on now under its name.</summary>
        internal static HomeCard ChannelCard(Channel c, Programme? p, DateTimeOffset now, string? country = null) =>
            new(CardKind.Channel, c.Id, c.Label, p?.Title ?? (c.IsRadio ? country is { Length: > 0 } ? $"Radio · {country}" : "Radio" : null), c.LogoUrl, p?.ProgressAt(now),
                c.IsRadio ? "radio" : "live", "TV", PlayVia.Mpv, c.StreamUrl, Channel: c, Programme: p, Synopsis: p?.Synopsis);

        // ------------------------------------------------------------------ asking each source
        private Task<T> Within<T>(Func<CancellationToken, Task<T>> call, T fallback, string what, CancellationToken ct) =>
            Deadline.Within(call, fallback, _timeout, $"[CatalogueSearch] {what}", ct);

        /// <summary>One provider's search, shared by everyone asking the same thing (the show page reuses the search
        /// screen's), kept for a couple of minutes, and stopped when nobody is waiting for it any more.</summary>
        private sealed class Shared
        {
            public required Task<IReadOnlyList<MediaItemData>?> Task;
            public required CancellationTokenSource Cts;
            public required DateTimeOffset At;
            public int Waiters;
        }
        private readonly Dictionary<(string, string), Shared> _shared = new();
        private static readonly TimeSpan SharedFor = TimeSpan.FromMinutes(2);

        /// <summary>The library's providers in their usual order (TvHeadend, Jellyfin, iPlayer, ...).</summary>
        public IReadOnlyList<string> Sources => _data.Providers.Select(p => p.Name).ToList();

        /// <summary>
        /// Ask every library provider separately. Each task answers with that provider's results, or null when it
        /// failed or didn't answer within the timeout (slow ones don't hold the others back).
        /// </summary>
        public IReadOnlyList<(string Source, Task<IReadOnlyList<MediaItemViewModel>?> Results)> SearchSources(string query, CancellationToken ct = default, Func<string, bool>? only = null) =>
            _data.Providers.Where(p => only == null || only(p.Name)).Select(p => (p.Name, SearchSourceAsync(p, query.Trim(), ct))).ToList();

        private async Task<IReadOnlyList<MediaItemViewModel>?> SearchSourceAsync(IMediaProvider p, string q, CancellationToken ct)
        {
            var key = (p.Name, SearchRelevance.Normalize(q));
            Shared entry;
            lock (_shared)
            {
                var now = DateTimeOffset.UtcNow;
                foreach (var old in _shared.Where(e => e.Value.Task.IsCompleted && now - e.Value.At > SharedFor).Select(e => e.Key).ToList()) _shared.Remove(old);
                // A search that failed or timed out (null) is not worth remembering: Jellyfin is slow when cold, and a page opened then
                // would say "not in your library" for two minutes. Only answers are shared.
                if (!_shared.TryGetValue(key, out entry!) || entry.Task.IsCanceled || (entry.Task.IsCompletedSuccessfully && entry.Task.Result == null))
                {
                    var cts = new CancellationTokenSource();
                    entry = new Shared { Cts = cts, At = now, Task = RunSourceAsync(p, q, cts.Token) };
                    _shared[key] = entry;
                }
                entry.Waiters++;
            }
            try
            {
                var data = await entry.Task.WaitAsync(ct).ConfigureAwait(false);
                return data == null ? null : _data.UnifyAndHydrate(data.Select(d => new MediaItemViewModel(d))).ToList();
            }
            finally
            {
                lock (_shared)
                {
                    // Typing on: nobody wants this search any more, so stop it (Jellyfin is slow enough already).
                    if (--entry.Waiters == 0 && !entry.Task.IsCompleted && ct.IsCancellationRequested)
                    {
                        entry.Cts.Cancel();
                        if (_shared.TryGetValue(key, out var e) && e == entry) _shared.Remove(key);
                    }
                }
            }
        }

        private async Task<IReadOnlyList<MediaItemData>?> RunSourceAsync(IMediaProvider p, string q, CancellationToken ct)
        {
            await Task.Yield(); // never answer synchronously inside the lock above
            try
            {
                var task = p.SearchAsync(q, ct);
                // Raced with a timer: a provider that ignores its cancellation token is still cut off.
                var done = await Task.WhenAny(task, Task.Delay(_timeout, ct)).ConfigureAwait(false);
                if (done == task) return (await task.ConfigureAwait(false)).ToList();
                Console.WriteLine($"[CatalogueSearch] {p.Name} didn't answer \"{q}\" within {_timeout.TotalSeconds:0} s");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return null; }
            catch (Exception ex) { Console.WriteLine($"[CatalogueSearch] {p.Name} search failed: {ex.Message}"); }
            return null;
        }

        /// <summary>
        /// The film or series a programme on air is, found by its name in the library, on the streaming services and in Seerr
        /// (the guide doesn't say which it is; never on YouTube). An entry with an episode title is an episode of a series, so a series wins; else
        /// the best match. Null when nothing has that name.
        /// </summary>
        public async Task<CatalogueTitle?> FindProgrammeAsync(Programme programme, IReadOnlyList<Channel> channels, DateTimeOffset now, CancellationToken ct = default)
        {
            var results = await SearchAsync(programme.Title, channels, now, null, ct).ConfigureAwait(false);
            var wanted = SearchRelevance.Normalize(programme.Title);
            // Best match first. Never a title only YouTube has: anyone can upload under a programme's name (OnYouTube).
            var same = results.OnDemand.Where(h => h.Title != null).Select(h => h.Title!)
                .Where(t => t.Kind != TitleKind.Episode && SearchRelevance.Normalize(t.Name) == wanted)
                .ToList();
            return (string.IsNullOrWhiteSpace(programme.Subtitle) ? null : same.FirstOrDefault(t => t.Kind == TitleKind.Series)) ?? same.FirstOrDefault();
        }

        // ------------------------------------------------------------------ the search
        /// <summary>
        /// Search everything, reporting results as each source answers (<paramref name="progress"/>, in order, from any
        /// thread): Seerr, the guide and fast providers first, slow ones as they come. Until every library source has
        /// answered or timed out, a title with nothing to play shows "–". Returns the final results.
        /// </summary>
        public async Task<SearchResults> SearchAsync(string query, IReadOnlyList<Channel> channels, DateTimeOffset now, Action<SearchResults>? progress = null, CancellationToken ct = default)
        {
            var q = query.Trim();
            if (q.Length == 0) return SearchResults.Empty;
            var sources = SearchSources(q, ct);
            var library = new IReadOnlyList<MediaItemViewModel>?[sources.Count];
            var answered = new bool[sources.Count];
            IEnumerable<JellyseerrSearchResult> seerrResults = Array.Empty<JellyseerrSearchResult>();
            IReadOnlyList<(Channel, Programme)> listings = Array.Empty<(Channel, Programme)>();

            var seerr = _seerr == null || q.All(char.IsDigit)
                ? Task.FromResult<IEnumerable<JellyseerrSearchResult>>(Array.Empty<JellyseerrSearchResult>())
                : Within(c => _seerr.SearchAsync(q, 1, c), Enumerable.Empty<JellyseerrSearchResult>(), "Seerr search", ct);
            var guide = Within(c => ListingsAsync(q, channels, now, c), (IReadOnlyList<(Channel, Programme)>)Array.Empty<(Channel, Programme)>(), "Guide search", ct);

            var remaining = new List<Task> { seerr, guide };
            remaining.AddRange(sources.Select(s => (Task)s.Results));
            SearchResults Snapshot() => Assemble(q, library.Where(l => l != null).SelectMany(l => l!), seerrResults, listings, channels, now, NowOn(now),
                sources.Where((_, i) => !answered[i]).Select(s => s.Source).ToList());

            var results = Snapshot();
            while (remaining.Count > 0)
            {
                var done = await Task.WhenAny(remaining).ConfigureAwait(false);
                remaining.Remove(done);
                ct.ThrowIfCancellationRequested();
                if (done == seerr) seerrResults = seerr.Result;
                else if (done == guide) listings = guide.Result;
                else
                {
                    var i = sources.ToList().FindIndex(s => s.Results == done);
                    answered[i] = true;
                    library[i] = done.IsCompletedSuccessfully ? sources[i].Results.Result : null;
                }
                results = Snapshot();
                progress?.Invoke(results);
            }
            return results;
        }

        /// <summary>What's on a channel now, from the schedule the guide service holds (as Home's On now and the Guide read it).</summary>
        private Func<string, Programme?> NowOn(DateTimeOffset now) =>
            id => Held(id).FirstOrDefault(p => p.Start <= now && now < p.End);

        /// <summary>A channel's schedule as the guide service holds it: no network.</summary>
        private IEnumerable<Programme> Held(string channelId) => _epg.HeldSchedule(channelId).Select(HomeData.Map).OfType<Programme>();

        /// <summary>Builds the four sections (separate from the I/O so it can be tested on its own).</summary>
        public static SearchResults Assemble(string q, IEnumerable<MediaItemViewModel> library, IEnumerable<JellyseerrSearchResult> seerr,
            IReadOnlyList<(Channel Channel, Programme Programme)> listings, IReadOnlyList<Channel> channels, DateTimeOffset now,
            Func<string, Programme?>? nowOn = null, IReadOnlyList<string>? pending = null)
        {
            var checking = pending is { Count: > 0 };
            var (titles, liveItems) = Group(library, seerr);
            var digits = q.All(char.IsDigit);

            // Channels: the provider's live matches, as the channels we know (with what's on), else as they came.
            var chanHits = new List<SearchHit>();
            // Names of the channels this search returns (numbered, not radio:) that are tagged radio; if nothing is tagged
            // (the tag lookup failed) every one of them, so a twin is still dropped.
            var shown = liveItems.Where(m => !m.Id.StartsWith(RadioBrowserService.IdPrefix, StringComparison.Ordinal) && m.ChannelNumber is not (null or "" or "0")).ToList();
            bool Tagged(MediaItemViewModel m) => m.IsRadio || channels.Any(c => c.Id == m.Id && c.IsRadio);
            var tagLookupFailed = !channels.Any(c => c.IsRadio) && !liveItems.Any(m => m.IsRadio && !m.Id.StartsWith(RadioBrowserService.IdPrefix, StringComparison.Ordinal));
            var tvhNames = shown.Where(m => tagLookupFailed || Tagged(m)).Select(m => m.Name).ToList();
            foreach (var m in liveItems)
            {
                var internet = m.Id.StartsWith(RadioBrowserService.IdPrefix, StringComparison.Ordinal);
                if (internet && (digits || tvhNames.Any(n => StationNames.Same(n, m.Name)))) continue; // a number typed doesn't find numberless stations; the Freesat channel is the same station
                // TvHeadend's search is a substring of its short names ("UK - BBC R4"), so "radio 4" finds only the internet
                // station: show the Freesat radio channel we know in its place.
                var twin = internet ? channels.FirstOrDefault(x => x.IsRadio && x.Number is not ("" or "0") && StationNames.Same(x.Name, m.Name)) : null;
                if (twin != null) internet = false;
                var c = twin ?? channels.FirstOrDefault(x => x.Id == m.Id) ?? (m.StreamUrl is { Length: > 0 } s ? new Channel(m.Id, m.ChannelNumber ?? "", m.Name, string.IsNullOrEmpty(m.ImageUrl) ? null : m.ImageUrl, s, m.IsRadio, m.SonosUrl) : null);
                if (c == null || (!internet && c.Number is "" or "0")) continue;
                if (chanHits.Any(h => h.Card.Id == c.Id)) continue;
                var p = nowOn?.Invoke(c.Id) ?? listings.FirstOrDefault(l => l.Channel.Id == c.Id && l.Programme.Start <= now && now < l.Programme.End).Programme;
                var score = digits ? (c.Number == q ? 100 : c.Number.StartsWith(q, StringComparison.Ordinal) ? 90 - c.Number.Length : 0) : SearchRelevance.Score(twin != null ? m.Name : c.Name, q); // a twin scores by the name that was searched for
                if (score <= 0 && !digits) score = 1;
                chanHits.Add(new SearchHit(HitKind.Channel, ChannelCard(c, p, now, internet ? m.Details : null), Score: score));
            }
            // A number typed matches the channel numbers we know even if the provider didn't say so.
            if (digits)
                foreach (var c in channels.Where(c => c.Number.StartsWith(q, StringComparison.Ordinal) && chanHits.All(h => h.Card.Id != c.Id)))
                    chanHits.Add(new SearchHit(HitKind.Channel, ChannelCard(c, nowOn?.Invoke(c.Id), now), Score: c.Number == q ? 100 : 90 - c.Number.Length));
            chanHits = chanHits.OrderByDescending(h => h.Score).ThenBy(h => int.TryParse(h.Card.Channel?.Number, out var n) ? n : int.MaxValue).ToList();

            var titleHits = titles
                .Select(t => new SearchHit(HitKind.Title, CardOf(t, checking), t, SearchRelevance.Score(t.Name, q)))
                .Where(h => h.Score > 0 || h.Title!.Sources.Count > 0)
                .OrderByDescending(h => h.Score)
                .ThenBy(h => h.Title!.Availability is Availability.Play or Availability.Partial ? 0 : 1)
                .ThenBy(h => h.Title!.Best is { } b ? ServiceRank(b.Service) : 9)
                .ToList();

            var onTv = listings.Select(l =>
            {
                var live = l.Programme.Start <= now && now < l.Programme.End;
                var day = l.Programme.Start.LocalDateTime.Date == now.LocalDateTime.Date ? "" : l.Programme.Start.LocalDateTime.Date == now.LocalDateTime.Date.AddDays(1) ? "Tomorrow " : $"{l.Programme.Start.LocalDateTime:ddd} ";
                return new SearchHit(HitKind.Listing, new HomeCard(CardKind.Episode, l.Programme.Id, l.Programme.Title,
                    $"{l.Channel.Name} · {(live ? "on now" : $"{day}{l.Programme.Start.LocalDateTime:HH:mm}")}", l.Channel.LogoUrl,
                    live ? l.Programme.ProgressAt(now) : null, live ? "live" : null, "TV", PlayVia.Mpv, l.Channel.StreamUrl,
                    Channel: l.Channel, Programme: l.Programme, Synopsis: l.Programme.Synopsis), Score: SearchRelevance.Score(l.Programme.Title, q));
            }).ToList();

            // Four sections in a fixed order; what only YouTube has goes last (anyone can upload under any name).
            return new SearchResults(q, chanHits, titleHits.Where(h => !OnYouTube(h.Title!)).ToList(), onTv, titleHits.Where(h => OnYouTube(h.Title!)).ToList(), pending);
        }

        // ------------------------------------------------------------------ downloads
        private (DateTimeOffset At, IReadOnlyList<SearchHit> Hits)? _downloads;
        private static readonly TimeSpan DownloadsFor = TimeSpan.FromMinutes(2);

        /// <summary>
        /// Search's Downloads tag: what's been requested in Seerr and isn't here yet (newest request first), then
        /// everything in Jellyfin (newest added first), filtered by what's typed. Read once and kept for a couple of minutes.
        /// </summary>
        public async Task<IReadOnlyList<SearchHit>> DownloadsAsync(string query, CancellationToken ct = default)
        {
            var all = _downloads is { } d && DateTimeOffset.UtcNow - d.At <= DownloadsFor ? d.Hits : await ReadDownloadsAsync(ct).ConfigureAwait(false);
            var q = query.Trim();
            if (q.Length == 0) return all;
            var nq = SearchRelevance.Normalize(q);
            return all.Where(h => WordsMatch(q, h.Card.Label) || SearchRelevance.Normalize(h.Card.Label).Contains(nq, StringComparison.Ordinal)).ToList();
        }

        /// <summary>A requested title's card says where it's got to and which part (as Home's Downloads row does).</summary>
        private static HomeCard WithProgress(HomeCard card, JellyseerrRequest r, IReadOnlyDictionary<(string Type, int Tmdb), IReadOnlyList<int>> asked)
        {
            var view = HomeData.Describe(r, asked.TryGetValue((r.MediaType, r.TmdbId), out var seasons) ? seasons : Array.Empty<int>(), DateTime.Now);
            return card with { Badge = view.Badge, Progress = view.Progress ?? card.Progress, Sublabel = view.Scope.Length > 0 ? view.Scope : card.Sublabel };
        }

        /// <summary>Read Downloads afresh next time (something was deleted).</summary>
        public void ForgetDownloads()
        {
            _downloads = null;
            lock (_shared) _shared.Clear(); // searches remembered for a couple of minutes would still show it
        }

        private async Task<IReadOnlyList<SearchHit>> ReadDownloadsAsync(CancellationToken ct)
        {
            var asked = _seerr == null ? Task.FromResult(Enumerable.Empty<JellyseerrRequest>())
                : Within(c => _seerr.GetRequestsAsync(c), Enumerable.Empty<JellyseerrRequest>(), "Seerr requests", ct);
            var libraries = _data.Providers.OfType<IMediaLibrary>()
                .Select(l => Within(c => l.GetNewestAsync(c), Enumerable.Empty<MediaItemData>(), "Library listing", ct)).ToList();
            await Task.WhenAll(libraries.Cast<Task>().Append(asked)).ConfigureAwait(false);

            // The library, newest first: one title per film or series (a dictionary, not Group's pairwise matching: it's thousands).
            var titles = new List<CatalogueTitle>();
            var byName = new Dictionary<(TitleKind, string), int>();
            var items = _data.UnifyAndHydrate(libraries.SelectMany(l => l.Result).Select(m => new MediaItemViewModel(m)));
            foreach (var m in items)
            {
                if (m.IsLive || m.Type is MediaType.Channel or MediaType.Audio || string.IsNullOrWhiteSpace(m.Name)) continue;
                var kind = m.Type is MediaType.Brand or MediaType.Folder ? TitleKind.Series : TitleKind.Film;
                var key = (kind, SearchRelevance.Normalize(m.Name));
                if (byName.ContainsKey(key)) continue;
                byName[key] = titles.Count;
                titles.Add(new CatalogueTitle($"{kind}:{key.Item2}:{YearOf(m.Details)}:{m.Id}", kind, m.Name, YearOf(m.Details),
                    string.IsNullOrEmpty(m.ImageUrl) ? null : m.ImageUrl, string.IsNullOrWhiteSpace(m.Synopsis) ? null : m.Synopsis, new[] { SourceOf(m) }));
            }

            // Requests: one per title, newest first. Ones that have arrived are their Jellyfin copy; the rest go first.
            static DateTime When(string s) => DateTime.TryParse(s, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var d) ? d : DateTime.MinValue;
            var askedSeasons = HomeData.RequestedSeasonsByTitle(asked.Result);
            var waiting = new List<SearchHit>();
            var requestOf = new Dictionary<int, JellyseerrRequest>();
            foreach (var r in asked.Result.Where(r => r.MediaInfoStatus is not (6 or 7)).OrderByDescending(r => When(r.CreatedAt)).DistinctBy(r => (r.MediaType, r.TmdbId)))
            {
                var kind = r.MediaType == "tv" ? TitleKind.Series : r.MediaType == "movie" ? TitleKind.Film : (TitleKind?)null;
                if (kind == null || string.IsNullOrWhiteSpace(r.Title)) continue;
                var seerr = new SeerrRef(r.TmdbId, r.MediaType, r.MediaInfoStatus == 0 ? 1 : r.MediaInfoStatus);
                if (byName.TryGetValue((kind.Value, SearchRelevance.Normalize(r.Title)), out var i))
                {
                    titles[i] = titles[i] with { Seerr = seerr };
                    if (r.MediaInfoStatus == 4) requestOf[i] = r; // partly here: say which seasons, and what's downloading
                    continue;
                }
                if (r.MediaInfoStatus == 5) continue; // here, under another name: Jellyfin's copy is already listed
                var t = new CatalogueTitle($"tmdb:{r.MediaType}:{r.TmdbId}", kind.Value, r.Title, null,
                    r.PosterPath is { Length: > 0 } p ? $"https://image.tmdb.org/t/p/w500{p}" : null, null, Array.Empty<TitleSource>(), seerr);
                waiting.Add(new SearchHit(HitKind.Title, WithProgress(CardOf(t), r, askedSeasons), t));
            }
            var library = titles.Select((t, i) =>
            {
                var card = CardOf(t);
                return new SearchHit(HitKind.Title, requestOf.TryGetValue(i, out var r) ? WithProgress(card, r, askedSeasons) : card, t);
            });
            IReadOnlyList<SearchHit> hits = waiting.Concat(library).ToList();
            _downloads = (DateTimeOffset.UtcNow, hits);
            return hits;
        }

        // ------------------------------------------------------------------ the guide
        /// <summary>Every query word starts a word of the text ("doc wh" finds "Doctor Who").</summary>
        public static bool WordsMatch(string query, string text)
        {
            var q = SearchRelevance.Normalize(query).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var w = SearchRelevance.Normalize(text).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return q.Length > 0 && q.All(x => w.Any(y => y.StartsWith(x, StringComparison.Ordinal)));
        }

        /// <summary>
        /// Guide listings whose title matches: one per channel (what's on now, else the next showing), on now first.
        /// The schedules are read once and kept for a few minutes (the guide doesn't change while you type).
        /// </summary>
        public async Task<IReadOnlyList<(Channel, Programme)>> ListingsAsync(string query, IReadOnlyList<Channel> channels, DateTimeOffset now, CancellationToken ct = default)
        {
            if (channels.Count == 0) return Array.Empty<(Channel, Programme)>();
            await AskGuideAsync(channels, now, ct).ConfigureAwait(false);
            if (query.All(char.IsDigit)) return Array.Empty<(Channel, Programme)>();
            var found = new List<(Channel, Programme)>();
            foreach (var c in channels)
            {
                var best = Held(c.Id).Where(p => p.End > now && WordsMatch(query, p.Title))
                    .OrderBy(p => p!.Start).FirstOrDefault();
                if (best != null) found.Add((c, best));
            }
            return found.OrderBy(f => f.Item2.Start <= now ? 0 : 1).ThenBy(f => f.Item2.Start).Take(9).ToList();
        }

        /// <summary>
        /// Has the guide service been asked for the whole guide lately (as far ahead as the Guide reaches, so "On TV…" finds a showing the
        /// Guide lists)? If not, asks: what it answers is held there (<see cref="Held"/>), the one schedule Search, the Guide and Home read.
        /// </summary>
        private async Task AskGuideAsync(IReadOnlyList<Channel> channels, DateTimeOffset now, CancellationToken ct)
        {
            if (_guideAsked is { } at && now - at <= GuideAskEvery) return;
            await _epg.GetBulkScheduleAsync(channels.Select(c => c.Id), GuideData.Limit, ct).ConfigureAwait(false);
            _guideAsked = now;
        }

        private static string TitleKey(string title) => new(ProgrammeArt.Clean(title).Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

        /// <summary>
        /// The next time a title airs (on now counts), matching the guide's cleaned titles ("The Simpsons (New)" airs
        /// as "The Simpsons"). Null when it isn't in the guide (or there's no guide).
        /// </summary>
        public async Task<(Channel Channel, Programme Programme)?> NextShowingAsync(string name, IReadOnlyList<Channel> channels, DateTimeOffset now, CancellationToken ct = default)
        {
            if (channels.Count == 0 || string.IsNullOrWhiteSpace(name)) return null;
            try
            {
                await AskGuideAsync(channels, now, ct).ConfigureAwait(false);
                var key = TitleKey(name);
                (Channel, Programme)? best = null;
                foreach (var c in channels)
                {
                    var p = Held(c.Id).Where(p => p.End > now && TitleKey(p.Title) == key).OrderBy(p => p.Start).FirstOrDefault();
                    if (p != null && (best == null || p.Start < best.Value.Item2.Start)) best = (c, p);
                }
                return best;
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { Console.WriteLine($"[CatalogueSearch] Showings of {name} failed: {ex.Message}"); return null; }
        }

        /// <summary>"now", "18:00", "Tomorrow 18:00", "Wed 18:00".</summary>
        public static string When(Programme p, DateTimeOffset now)
        {
            if (p.Start <= now && now < p.End) return "now";
            var day = p.Start.LocalDateTime.Date;
            var today = now.LocalDateTime.Date;
            return day == today ? $"{p.Start.LocalDateTime:HH:mm}" : day == today.AddDays(1) ? $"Tomorrow {p.Start.LocalDateTime:HH:mm}" : $"{p.Start.LocalDateTime:ddd HH:mm}";
        }

        // ------------------------------------------------------------------ recent searches
        public async Task<IReadOnlyList<string>> RecentAsync()
        {
            if (_history == null) return Array.Empty<string>();
            try { return (await _history.GetSuggestedTermsAsync(6).ConfigureAwait(false)).ToList(); }
            catch (Exception ex) { Console.WriteLine($"[CatalogueSearch] Recent searches failed: {ex.Message}"); return Array.Empty<string>(); }
        }

        public void Remember(string query)
        {
            if (_history == null || string.IsNullOrWhiteSpace(query)) return;
            _ = Task.Run(async () =>
            {
                try { await _history.AddSearchTermAsync(query.Trim()).ConfigureAwait(false); }
                catch (Exception ex) { Console.WriteLine($"[CatalogueSearch] Saving the search failed: {ex.Message}"); }
            });
        }

        /// <summary>Seerr's entry for a title (same kind, same name, year within one), if any. Never for a YouTube title (<see cref="OnYouTube"/>).</summary>
        public async Task<SeerrRef?> FindInSeerrAsync(CatalogueTitle t, CancellationToken ct = default)
        {
            if (_seerr == null || t.Kind == TitleKind.Episode || OnYouTube(t)) return null;
            var results = await Within(c => _seerr.SearchAsync(t.Name, 1, c), Enumerable.Empty<JellyseerrSearchResult>(), "Seerr lookup", ct).ConfigureAwait(false);
            var type = t.Kind == TitleKind.Series ? "tv" : "movie";
            var match = results.FirstOrDefault(r => r.MediaType == type && SameTitle(t, t.Kind, r.Title, YearOf(r.ReleaseDate)));
            return match == null ? null : new SeerrRef(match.Id, match.MediaType, match.MediaInfoStatus == 0 ? 1 : match.MediaInfoStatus);
        }

        public static bool Matches(CatalogueTitle a, CatalogueTitle b) => OnYouTube(a) == OnYouTube(b) && SameTitle(a, b.Kind, b.Name, b.Year, b.Subtitle);

        /// <summary>A title's identity across search updates (kind and name; more sources or a year may arrive later).</summary>
        public static string IdentityOf(CatalogueTitle t) => $"title:{t.Kind}:{SearchRelevance.Normalize(t.Name)}:{SearchRelevance.Normalize(t.Subtitle)}";
    }
}
