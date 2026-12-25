using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Baird.NewUi.Model;
using Baird.NewUi.Theme;
using Baird.Services;

namespace Baird.NewUi.Adapters
{
    /// <summary>One titled row on a provider page; <paramref name="Kind"/> is what it is, which the space orders and names it by.</summary>
    public sealed record ProviderRow(string Title, IReadOnlyList<HomeCard> Cards, ProviderRowKind Kind);

    /// <summary>
    /// Part of a provider's catalogue a page shows instead of the whole: a brand (Disney+'s Pixar: films from a TMDB studio, series
    /// from a TMDB network) or a category (iPlayer's Drama: a TMDB genre, given as the film genre; the series genre follows).
    /// <see cref="Key"/> names it (the brand tile's or category pill's card id) and keeps its cached rows apart.
    /// </summary>
    public sealed record ProviderScope(string Key, int? Genre, int? MovieCompany, int? TvCompany)
    {
        /// <summary>"movie" or "tv" for a scope of one kind only (iPlayer's Films); null for both.</summary>
        public string? MediaType { get; init; }

        /// <summary>The menu word this scope is the page of (null: a brand's or a category's).</summary>
        public MenuTarget? Kind { get; init; }

        /// <summary>
        /// Each space's own series' TMDB network, which its Originals page lists (on that provider). Disney+'s (2739) was checked
        /// on the owner's Seerr, GB, 2026-12-09: discover tv with network 2739 on Disney+ finds Loki, Andor, The Mandalorian...
        /// </summary>
        private static readonly Dictionary<string, int> OriginalsNetwork = new() { ["disney"] = 2739 };

        /// <summary>
        /// The page a space's menu word opens: Series and Films are its catalogue of that kind; Originals its own network's series
        /// (none for a space without one); Watchlist, Live and Categories are marked by <see cref="Kind"/> for the sources that know
        /// them; Home is the whole page. Keyed "menu:&lt;target&gt;", so each is cached apart.
        /// </summary>
        public static ProviderScope For(MenuTarget target, Provider p)
        {
            var key = $"menu:{target.ToString().ToLowerInvariant()}";
            return target switch
            {
                MenuTarget.Series => new(key, null, null, null) { MediaType = "tv", Kind = target },
                MenuTarget.Films => new(key, null, null, null) { MediaType = "movie", Kind = target },
                MenuTarget.Originals => new(key, null, null, OriginalsNetwork.TryGetValue(p.Key, out var network) ? network : null) { Kind = target },
                _ => new(key, null, null, null) { Kind = target },
            };
        }

        /// <summary>The scope a brand tile or category pill opens; null for any other card, and for Featured (the whole page).</summary>
        public static ProviderScope? Of(HomeCard card) => card.Kind switch
        {
            CardKind.Brand => BrandTilesSource.Brands.FirstOrDefault(b => b.Scope.Key == card.Id).Scope,
            CardKind.Category => CategoryPillsSource.Categories.Append(CategoryPillsSource.Kids).FirstOrDefault(c => c.Id == card.Id).Scope,
            _ => null,
        };
    }

    /// <summary>Somewhere a provider page's rows come from.</summary>
    public interface IProviderRowSource
    {
        Task<IReadOnlyList<ProviderRow>> RowsAsync(Provider p, CancellationToken ct);

        /// <summary>The rows for part of the catalogue (null: the whole page). A source with nothing to say about a scope has no rows for it.</summary>
        Task<IReadOnlyList<ProviderRow>> RowsAsync(Provider p, ProviderScope? scope, CancellationToken ct) =>
            scope == null ? RowsAsync(p, ct) : Task.FromResult<IReadOnlyList<ProviderRow>>(Array.Empty<ProviderRow>());
    }

    /// <summary>
    /// Netflix's "Top 10 TV Shows" (its trending series, first ten) and Prime's "Top 10" (its trending films and series, first ten),
    /// in rank order. Other providers have none, and nobody has one without Seerr. Both are taken from HomeData's trending answer
    /// (cached, and asked once however many ask at once), so the Top 10 costs no call of its own.
    /// </summary>
    public sealed class Top10Source(HomeData home) : IProviderRowSource
    {
        public const int Count = 10;

        public async Task<IReadOnlyList<ProviderRow>> RowsAsync(Provider p, CancellationToken ct)
        {
            IReadOnlyList<HomeCard> cards = p.Key switch
            {
                "netflix" => (await home.ServiceTrendingSeriesAsync(p.TmdbId).ConfigureAwait(false)).Take(Count).ToList(),
                "prime" => (await home.ServiceTrendingAsync(p.TmdbId).ConfigureAwait(false)).Take(Count).ToList(),
                _ => Array.Empty<HomeCard>(),
            };
            return cards.Count == 0 ? Array.Empty<ProviderRow>() : new[] { new ProviderRow("Top 10", cards, ProviderRowKind.Top10) };
        }
    }

    /// <summary>
    /// The provider's own live channels from TvHeadend, as On now shows them (what's on, its progress; OK plays the channel):
    /// BBC ones on iPlayer, ITV ones on ITVX, Channel 4's on Channel 4. No row when none of them are tuned.
    /// </summary>
    public sealed class LiveChannelsSource(HomeData home) : IProviderRowSource
    {
        private static readonly Dictionary<string, System.Text.RegularExpressions.Regex> Names = new()
        {
            ["iplayer"] = new(@"^(BBC|CBBC|CBeebies)", System.Text.RegularExpressions.RegexOptions.IgnoreCase),
            ["itvx"] = new(@"^ITV", System.Text.RegularExpressions.RegexOptions.IgnoreCase),
            ["channel4"] = new(@"^(Channel 4|E4|More4|Film4|4seven)", System.Text.RegularExpressions.RegexOptions.IgnoreCase),
        };

        public async Task<IReadOnlyList<ProviderRow>> RowsAsync(Provider p, CancellationToken ct)
        {
            if (!Names.TryGetValue(p.Key, out var name)) return Array.Empty<ProviderRow>();
            var cards = await home.OnNowAsync(DateTimeOffset.Now, c => name.IsMatch(c.Name)).ConfigureAwait(false); // the guide is asked about these alone
            return cards.Count == 0 ? Array.Empty<ProviderRow>() : new[] { new ProviderRow("Live channels", cards, ProviderRowKind.LiveChannels) };
        }

        /// <summary>The live row on the space's page and on its Live page; none on any other.</summary>
        public Task<IReadOnlyList<ProviderRow>> RowsAsync(Provider p, ProviderScope? scope, CancellationToken ct) =>
            scope == null || scope.Kind == MenuTarget.Live ? RowsAsync(p, ct) : Task.FromResult<IReadOnlyList<ProviderRow>>(Array.Empty<ProviderRow>());
    }

    /// <summary>
    /// Disney+'s brand tiles (no network needed): each opens a page of that brand's titles on Disney+, films by TMDB studio and
    /// series by TMDB network (checked on the owner's Seerr, GB, 2026-12-08: each has titles on Disney+). A brand with no network
    /// of its own (Pixar, Marvel, Star Wars) has films only.
    /// </summary>
    public sealed class BrandTilesSource : IProviderRowSource
    {
        public static IReadOnlyList<(string Name, ProviderScope Scope)> Brands { get; } = new (string, ProviderScope)[]
        {
            ("Disney", new("brand:disney", null, 2, 54)),                     // Walt Disney Pictures; Disney Channel
            ("Pixar", new("brand:pixar", null, 3, null)),                     // Pixar
            ("Marvel", new("brand:marvel", null, 420, null)),                 // Marvel Studios
            ("Star Wars", new("brand:starwars", null, 1, null)),              // Lucasfilm Ltd.
            ("National Geographic", new("brand:natgeo", null, 7521, 43)),     // National Geographic (studio; network)
            ("Star", new("brand:star", null, 25, 453)),                       // 20th Century Fox; Hulu
        };

        public Task<IReadOnlyList<ProviderRow>> RowsAsync(Provider p, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<ProviderRow>>(p.Key != "disney" ? Array.Empty<ProviderRow>() : new[]
            {
                new ProviderRow("Brands", Brands.Select(b => new HomeCard(CardKind.Brand, b.Scope.Key, b.Name, null, null, null, null, p.Service, PlayVia.None)).ToList(), ProviderRowKind.BrandTiles),
            });
    }

    /// <summary>
    /// iPlayer's category pills (no network needed), and the same pills (Kids for CBBC and CBeebies) atop the Categories page of
    /// any space whose menu has one.
    /// Featured is the whole page; the others are a TMDB genre (CBBC and CBeebies the Kids & family one), Films is films only.
    /// (No Sport: TMDB has no sport genre to choose it by.)
    /// </summary>
    public sealed class CategoryPillsSource : IProviderRowSource
    {
        private const int KidsGenre = 10751;
        public static IReadOnlyList<(string Id, string Label, ProviderScope? Scope)> Categories { get; } = new (string, string, ProviderScope?)[]
        {
            ("category:featured", "Featured", null),
            ("category:drama", "Drama", new("category:drama", 18, null, null)),
            ("category:comedy", "Comedy", new("category:comedy", 35, null, null)),
            ("category:documentaries", "Documentaries", new("category:documentaries", 99, null, null)),
            ("category:films", "Films", new("category:films", null, null, null) { MediaType = "movie" }),
            ("category:cbbc", "CBBC", new("category:cbbc", KidsGenre, null, null)),
            ("category:cbeebies", "CBeebies", new("category:cbeebies", KidsGenre, null, null)),
        };

        /// <summary>Other spaces' one pill in place of CBBC and CBeebies (the BBC's own brands): the Kids & family genre.</summary>
        public static (string Id, string Label, ProviderScope? Scope) Kids { get; } = ("category:kids", "Kids", new("category:kids", KidsGenre, null, null));

        /// <summary>The pills a space shows: iPlayer's own, or for any other the same with Kids for CBBC and CBeebies.</summary>
        public static IReadOnlyList<(string Id, string Label, ProviderScope? Scope)> For(Provider p) => p.Key == "iplayer" ? Categories
            : Categories.Where(c => c.Id is not ("category:cbbc" or "category:cbeebies")).Append(Kids).ToList();

        public Task<IReadOnlyList<ProviderRow>> RowsAsync(Provider p, CancellationToken ct) =>
            Task.FromResult(p.Key != "iplayer" ? Array.Empty<ProviderRow>() : Pills(p));

        public Task<IReadOnlyList<ProviderRow>> RowsAsync(Provider p, ProviderScope? scope, CancellationToken ct) =>
            scope == null ? RowsAsync(p, ct)
            : Task.FromResult(scope.Kind == MenuTarget.Categories && ProviderSkins.For(p).Menu.Any(m => m.Target == MenuTarget.Categories) ? Pills(p) : Array.Empty<ProviderRow>());

        private static IReadOnlyList<ProviderRow> Pills(Provider p) => new[]
        {
            new ProviderRow("Categories", For(p).Select(c => new HomeCard(CardKind.Category, c.Id, c.Label, null, null, null, null, p.Service, PlayVia.None)).ToList(), ProviderRowKind.CategoryPills),
        };
    }

    /// <summary>
    /// A space's watchlist page: the Baird watchlist's titles from this provider, in one row under the space's own word for it
    /// ("My List", "My ITVX"). Not cached: it follows the watchlist.
    /// </summary>
    public sealed class WatchlistSource(HomeData home) : IProviderRowSource
    {
        public Task<IReadOnlyList<ProviderRow>> RowsAsync(Provider p, CancellationToken ct) => Task.FromResult<IReadOnlyList<ProviderRow>>(Array.Empty<ProviderRow>());

        public async Task<IReadOnlyList<ProviderRow>> RowsAsync(Provider p, ProviderScope? scope, CancellationToken ct)
        {
            if (scope?.Kind != MenuTarget.Watchlist) return Array.Empty<ProviderRow>();
            var cards = (await home.WatchlistAsync().ConfigureAwait(false)).Where(c => Providers.ForSource(c.Source) == p).ToList();
            var label = ProviderSkins.For(p).Menu.FirstOrDefault(m => m.Target == MenuTarget.Watchlist)?.Label ?? "Watchlist";
            return cards.Count == 0 ? Array.Empty<ProviderRow>() : new[] { new ProviderRow(label, cards, ProviderRowKind.Genre) };
        }
    }

    /// <summary>Continue watching, limited to this provider's own items. Not cached: it follows history.</summary>
    public sealed class ContinueWatchingSource(HomeData home) : IProviderRowSource
    {
        public async Task<IReadOnlyList<ProviderRow>> RowsAsync(Provider p, CancellationToken ct)
        {
            var cards = (await home.UpNextAsync().ConfigureAwait(false)).Where(c => Providers.ForSource(c.Source) == p).ToList();
            return cards.Count == 0 ? Array.Empty<ProviderRow>() : new[] { new ProviderRow("Continue watching", cards, ProviderRowKind.ContinueWatching) };
        }
    }

    /// <summary>Trending, new and per-genre rows for one provider, from Seerr (TMDB discover).</summary>
    public sealed class SeerrProviderSource(HomeData home, IJellyseerrService? seerr, Func<DateTimeOffset> now) : IProviderRowSource
    {
        private const int RowCards = 20;
        private static readonly (string Title, int Movie, int Tv)[] Genres =
        {
            ("Comedy", 35, 35), ("Drama", 18, 18), ("Crime", 80, 80), ("Documentaries", 99, 99),
            ("Kids & family", 10751, 10762), ("Action & adventure", 28, 10759),
        };

        private readonly SemaphoreSlim _gate = new(4);
        private readonly ConcurrentDictionary<string, (DateTime At, TimeSpan Keep, IReadOnlyList<ProviderRow> Rows)> _cache = new();
        private readonly Dictionary<string, Task<IReadOnlyList<ProviderRow>>> _loading = new();

        /// <summary>
        /// How long one load may take in all. A load belongs to no single page: a page that gives up (or a second page that
        /// joins it) doesn't cancel it, so a slow Seerr still fills the cache for the next visit.
        /// </summary>
        public TimeSpan LoadTimeout { get; init; } = TimeSpan.FromSeconds(30);

        public Task<IReadOnlyList<ProviderRow>> RowsAsync(Provider p, CancellationToken ct) => RowsAsync(p, null, ct);

        /// <summary>
        /// The provider's rows (or a scope's), from the cache while fresh; each scope is cached apart. Loads are shared: asking
        /// again while a load is under way (Back and straight back in) waits for that load rather than queueing a second one behind it on the gate.
        /// </summary>
        public Task<IReadOnlyList<ProviderRow>> RowsAsync(Provider p, ProviderScope? scope, CancellationToken ct)
        {
            // A provider with rows of its own (Tubi) has no TMDB id to ask Seerr by.
            if (seerr == null || p.TmdbId == Providers.NoTmdb) return Task.FromResult<IReadOnlyList<ProviderRow>>(Array.Empty<ProviderRow>());
            // Categories' page is the pills over the whole page's rows (the same load); the watchlist, live and search aren't Seerr's.
            if (scope?.Kind is MenuTarget.Home or MenuTarget.Categories) scope = null;
            if (scope?.Kind is MenuTarget.Watchlist or MenuTarget.Live or MenuTarget.Search) return Task.FromResult<IReadOnlyList<ProviderRow>>(Array.Empty<ProviderRow>());
            var key = scope == null ? p.Key : $"{p.Key}|{scope.Key}";
            if (_cache.TryGetValue(key, out var hit) && DateTime.UtcNow - hit.At < hit.Keep) return Task.FromResult(hit.Rows);
            Task<IReadOnlyList<ProviderRow>> load;
            lock (_loading)
            {
                if (!_loading.TryGetValue(key, out load!))
                {
                    load = Task.Run(() => LoadAsync(p, scope, key, seerr));
                    _loading[key] = load;
                    _ = load.ContinueWith(t => { lock (_loading) { if (_loading.TryGetValue(key, out var cur) && cur == t) _loading.Remove(key); } }, TaskScheduler.Default);
                }
            }
            return load.WaitAsync(ct);
        }

        /// <summary>The series genre for a film genre where TMDB's differ (Kids & family, Action & adventure, Sci-fi & fantasy, War).</summary>
        private static int? TvGenre(int? movieGenre) => movieGenre switch { 10751 => 10762, 28 or 12 => 10759, 878 or 14 => 10765, 10752 => 10768, var g => g };

        private async Task<IReadOnlyList<ProviderRow>> LoadAsync(Provider p, ProviderScope? scope, string key, IJellyseerrService seerr)
        {
            using var cts = new CancellationTokenSource(LoadTimeout);
            var ct = cts.Token;
            var failed = false;
            var cutoff = now().ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

            // Seerr's discover answers empty for a refused or timed-out call rather than throwing, so emptiness is read as failure below.
            async Task<List<JellyseerrSearchResult>> Ask(string type, string sort, int? genre, string? before, int? company = null)
            {
                try { await _gate.WaitAsync(ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { failed = true; return new(); }
                try { return (await seerr.GetProviderDiscoverAsync(p.TmdbId, type, sort, genre, before, company, ct).ConfigureAwait(false)).ToList(); }
                catch (Exception ex) { failed = true; Console.WriteLine($"[ProviderData] {p.Name} {type} {sort} {genre}: {ex.Message}"); return new(); }
                finally { _gate.Release(); }
            }
            async Task<ProviderRow> Row(ProviderRowKind kind, string title, string movieSort, string tvSort, int? movieGenre, int? tvGenre, string? before)
            {
                var movies = Ask("movie", movieSort, movieGenre, before);
                var tv = Ask("tv", tvSort, tvGenre, before);
                await Task.WhenAll(movies, tv).ConfigureAwait(false);
                // Neither films nor series for a whole row is far likelier a Seerr hiccup than a genre the provider lacks.
                if (movies.Result.Count == 0 && tv.Result.Count == 0) failed = true;
                return new ProviderRow(title, HomeData.Interleave(movies.Result, tv.Result, RowCards).Select(HomeData.SeerrCard).ToList(), kind);
            }

            // A load that ran out of time isn't kept at all (its empties are the timeout's, not Seerr's answer). A complete
            // answer (nothing failed or came back empty, something found) is kept for the full lifetime; anything less is retried soon.
            IReadOnlyList<ProviderRow> Keep(IReadOnlyList<ProviderRow> rows, bool complete)
            {
                if (!ct.IsCancellationRequested) _cache[key] = (DateTime.UtcNow, complete && !failed ? home.ServiceCacheLifetime : home.ServiceRetryLifetime, rows);
                return rows;
            }

            if (scope is { Kind: MenuTarget.Series or MenuTarget.Films, MediaType: { } only })
            {
                // Series or Films: the whole page's rows, of that kind alone.
                async Task<ProviderRow> OfKind(ProviderRowKind kind, string title, string sort, int? genre, string? before)
                {
                    var found = await Ask(only, sort, genre, before).ConfigureAwait(false);
                    if (found.Count == 0) failed = true;
                    return new ProviderRow(title, found.Take(RowCards).Select(HomeData.SeerrCard).ToList(), kind);
                }
                var ofKind = await Task.WhenAll(new[]
                {
                    OfKind(ProviderRowKind.Trending, $"Trending on {p.Name}", "popularity.desc", null, null),
                    OfKind(ProviderRowKind.New, $"New on {p.Name}", only == "tv" ? "first_air_date.desc" : "primary_release_date.desc", null, cutoff),
                }.Concat(Genres.Select(g => OfKind(ProviderRowKind.Genre, g.Title, "popularity.desc", only == "tv" ? g.Tv : g.Movie, null)))).ConfigureAwait(false);
                return Keep(ofKind, ofKind.Any(r => r.Cards.Count > 0));
            }
            if (scope is { MovieCompany: not null } or { TvCompany: not null })
            {
                // A brand: its films and its series on this provider. A brand with no company for one kind has no row of that kind.
                async Task<ProviderRow?> OneKind(string title, string type, int? company) => company == null ? null
                    : new ProviderRow(title, (await Ask(type, "popularity.desc", type == "tv" ? TvGenre(scope.Genre) : scope.Genre, null, company).ConfigureAwait(false))
                        .Take(RowCards).Select(HomeData.SeerrCard).ToList(), ProviderRowKind.Genre);
                var brand = (await Task.WhenAll(OneKind("Films", "movie", scope.MovieCompany), OneKind(scope.Kind == MenuTarget.Originals ? "Originals" : "Series", "tv", scope.TvCompany)).ConfigureAwait(false))
                    .OfType<ProviderRow>().ToList();
                return Keep(brand, brand.Any(r => r.Cards.Count > 0));
            }
            if (scope != null)
            {
                // A category: what's popular and what's new in it. One with nothing to choose by has no rows.
                if (scope.Genre == null && scope.MediaType == null) return Array.Empty<ProviderRow>();
                async Task<ProviderRow> Category(ProviderRowKind kind, string title, string movieSort, string tvSort, string? before)
                {
                    var movies = scope.MediaType is null or "movie" ? Ask("movie", movieSort, scope.Genre, before) : Task.FromResult(new List<JellyseerrSearchResult>());
                    var tv = scope.MediaType is null or "tv" ? Ask("tv", tvSort, TvGenre(scope.Genre), before) : Task.FromResult(new List<JellyseerrSearchResult>());
                    await Task.WhenAll(movies, tv).ConfigureAwait(false);
                    return new ProviderRow(title, HomeData.Interleave(movies.Result, tv.Result, RowCards).Select(HomeData.SeerrCard).ToList(), kind);
                }
                var category = await Task.WhenAll(
                    Category(ProviderRowKind.Trending, "Popular", "popularity.desc", "popularity.desc", null),
                    Category(ProviderRowKind.New, "New", "primary_release_date.desc", "first_air_date.desc", cutoff)).ConfigureAwait(false);
                return Keep(category, category.All(r => r.Cards.Count > 0));
            }

            // Trending is HomeData's own (cached) pair of calls; only this source's discover calls go through the gate.
            var trending = home.ServiceTrendingAsync(p.TmdbId);
            var others = new List<Task<ProviderRow>> { Row(ProviderRowKind.New, $"New on {p.Name}", "primary_release_date.desc", "first_air_date.desc", null, null, cutoff) };
            others.AddRange(Genres.Select(g => Row(ProviderRowKind.Genre, g.Title, "popularity.desc", "popularity.desc", g.Movie, g.Tv, null)));
            var trendingCards = await trending.ConfigureAwait(false);
            var rest = await Task.WhenAll(others).ConfigureAwait(false);

            var rows = new List<ProviderRow> { new($"Trending on {p.Name}", trendingCards, ProviderRowKind.Trending) };
            rows.AddRange(rest);
            return Keep(rows, trendingCards.Count > 0 && rows.Any(r => r.Cards.Count > 0));
        }
    }

    /// <summary>Gathers a provider page's rows from several sources at once; a slow or broken source costs only its own rows.</summary>
    public sealed class ProviderData(IReadOnlyList<IProviderRowSource> sources)
    {
        public TimeSpan SourceTimeout { get; init; } = TimeSpan.FromSeconds(8);

        /// <summary>
        /// All the sources' rows, in source order, empty rows left out and a repeated title kept only the first time.
        /// <paramref name="progress"/>, if given, is told the rows so far (the same rules, over the sources finished so far)
        /// each time a source finishes, in the order they finish, so a page can show quick rows without waiting for slow ones.
        /// </summary>
        public Task<IReadOnlyList<ProviderRow>> RowsAsync(Provider p, CancellationToken ct = default, Action<IReadOnlyList<ProviderRow>>? progress = null) =>
            RowsAsync(p, null, ct, progress);

        /// <summary>
        /// As <see cref="RowsAsync(Provider, CancellationToken, Action{IReadOnlyList{ProviderRow}}?)"/>, for part of the catalogue
        /// (a brand or a category; null for the whole page): only sources that know the scope have rows for it.
        /// </summary>
        public async Task<IReadOnlyList<ProviderRow>> RowsAsync(Provider p, ProviderScope? scope, CancellationToken ct = default, Action<IReadOnlyList<ProviderRow>>? progress = null)
        {
            if (scope?.Kind == MenuTarget.Home) scope = null; // Home is the whole page
            var pillsFirst = scope?.Kind == MenuTarget.Categories; // the Categories page: its pills, then Featured below them
            var done = new IReadOnlyList<ProviderRow>?[sources.Count];
            var tasks = sources.Select(async (s, i) =>
            {
                var rows = await One(s, p, scope, ct).ConfigureAwait(false);
                if (progress == null) { done[i] = rows; return; }
                lock (done) // one at a time, so the snapshots arrive in the order they were taken
                {
                    done[i] = rows;
                    progress(Merge(done, pillsFirst));
                }
            }).ToList();
            await Task.WhenAll(tasks).ConfigureAwait(false);
            return Merge(done, pillsFirst);
        }

        private static IReadOnlyList<ProviderRow> Merge(IEnumerable<IReadOnlyList<ProviderRow>?> results, bool pillsFirst)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var rows = results.Where(r => r != null).SelectMany(r => r!).Where(r => r.Cards.Count > 0 && seen.Add(r.Title)).ToList();
            if (pillsFirst) rows = rows.OrderBy(r => r.Kind == ProviderRowKind.CategoryPills ? 0 : 1).ToList(); // stable: the rest keep their order
            return WithoutTop10InTrending(rows);
        }

        /// <summary>
        /// A Top 10 that is the start of the trending row (Prime's: both are its trending list) isn't shown twice: the trending row
        /// goes on from the eleventh (and goes, if that's all it had). Netflix's (its series alone) isn't the start of its trending row.
        /// </summary>
        private static List<ProviderRow> WithoutTop10InTrending(List<ProviderRow> rows)
        {
            if (rows.FirstOrDefault(r => r.Kind == ProviderRowKind.Top10) is not { } top) return rows;
            var i = rows.FindIndex(r => r.Kind == ProviderRowKind.Trending);
            if (i < 0) return rows;
            var trending = rows[i];
            if (trending.Cards.Count < top.Cards.Count || !trending.Cards.Take(top.Cards.Count).Select(c => c.Id).SequenceEqual(top.Cards.Select(c => c.Id))) return rows;
            var rest = trending.Cards.Skip(top.Cards.Count).ToList();
            if (rest.Count == 0) rows.RemoveAt(i);
            else rows[i] = trending with { Cards = rest };
            return rows;
        }

        private async Task<IReadOnlyList<ProviderRow>> One(IProviderRowSource source, Provider p, ProviderScope? scope, CancellationToken ct)
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(SourceTimeout);
                var work = Task.Run(() => source.RowsAsync(p, scope, cts.Token), CancellationToken.None);
                var done = await Task.WhenAny(work, Task.Delay(SourceTimeout, ct)).ConfigureAwait(false);
                if (done != work)
                {
                    cts.Cancel();
                    _ = work.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                    ct.ThrowIfCancellationRequested();
                    Console.WriteLine($"[ProviderData] {source.GetType().Name} timed out for {p.Name}");
                    return Array.Empty<ProviderRow>();
                }
                return await work.ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) { Console.WriteLine($"[ProviderData] {source.GetType().Name} failed for {p.Name}: {ex.Message}"); return Array.Empty<ProviderRow>(); }
        }
    }
}
