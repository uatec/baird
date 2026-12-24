using System;
using System.Collections.Generic;
using System.Linq;

namespace Baird.NewUi.Model
{
    public enum TitleKind { Series, Film, Episode }

    /// <summary>
    /// Where a title stands: Play (something streams), Partial (Seerr: some of it is in the library), Requested (on its way),
    /// Library (Seerr says it's in the library but no source answered yet), Get (can be requested), None (nothing known).
    /// </summary>
    public enum Availability { Play, Partial, Requested, Library, Get, None }

    /// <summary>One place a title can be watched: a provider's item.</summary>
    /// <remarks><see cref="LastWatched"/>: when this copy was last watched (null: never), so the copy watched last says where you are.</remarks>
    public sealed record TitleSource(string Service, string ItemId, PlayVia Via, string? StreamUrl = null, TimeSpan Resume = default, double? Progress = null, TimeSpan Duration = default,
        DateTime? LastWatched = null);

    /// <summary>The title in Seerr (TMDB id). Status as Seerr reports it: 1 unknown, 2 pending, 3 processing, 4 partly available, 5 available.</summary>
    public sealed record SeerrRef(int TmdbId, string MediaType, int Status);

    /// <summary>
    /// One show or film, whatever services carry it (results are grouped by title, not by provider).
    /// <see cref="Sources"/> is ordered best first: your own Jellyfin copy, then other players, then the browser services.
    /// <see cref="PreferService"/>: opened inside that provider's page, whose copy comes first (<see cref="Preferring"/>).
    /// </summary>
    public sealed record CatalogueTitle(string Key, TitleKind Kind, string Name, int? Year, string? ImageUrl, string? Synopsis,
        IReadOnlyList<TitleSource> Sources, SeerrRef? Seerr = null, string? Subtitle = null, string? FocusItemId = null, string? PreferService = null)
    {
        /// <summary>
        /// Equal when everything about it is, its sources compared one by one (not as lists): a title worked out again from the same
        /// answers is the same title, so a tile drawn from it again (<c>ShowData.Known</c>) isn't redrawn.
        /// </summary>
        public bool Equals(CatalogueTitle? other) =>
            other is not null && (ReferenceEquals(this, other) || Key == other.Key && Kind == other.Kind && Name == other.Name && Year == other.Year
                && ImageUrl == other.ImageUrl && Synopsis == other.Synopsis && Seerr == other.Seerr && Subtitle == other.Subtitle
                && FocusItemId == other.FocusItemId && PreferService == other.PreferService && Sources.SequenceEqual(other.Sources));

        public override int GetHashCode() => HashCode.Combine(Key, Name, Sources.Count, Seerr);

        /// <summary>
        /// Opened inside a provider's page (<see cref="PreferService"/>): a copy with that service's sources first, the rest in their
        /// order, so <see cref="Best"/> (and the season a source wins) is the provider's whenever it has the title. Otherwise this title.
        /// </summary>
        public CatalogueTitle Preferring()
        {
            if (PreferService is not { } p) return this;
            var ordered = Sources.Where(s => s.Service == p).Concat(Sources.Where(s => s.Service != p)).ToList();
            return ordered.SequenceEqual(Sources) ? this : this with { Sources = ordered };
        }

        public Availability Availability =>
            Sources.Count > 0 ? (Seerr?.Status == 4 && Kind == TitleKind.Series ? Availability.Partial : Availability.Play)
            : Seerr == null ? Availability.None
            : Seerr.Status switch { 2 or 3 => Availability.Requested, 4 => Availability.Partial, 5 => Availability.Library, _ => Availability.Get };

        /// <summary>
        /// The copy to play (the first source), where the copy watched last left off: a film you stopped half-way through on Netflix
        /// resumes there when it plays from Jellyfin, and one you finished since plays from the start (as an episode's: <c>ShowData.Merge</c>).
        /// So every tile, page and Play reads the same place in it.
        /// </summary>
        public TitleSource? Best
        {
            get
            {
                if (Sources.Count == 0) return null;
                var b = Sources[0];
                var last = Sources.Where(s => s.LastWatched > (b.LastWatched ?? DateTime.MinValue)).MaxBy(s => s.LastWatched);
                return last == null ? b : b with { Resume = last.Resume, Progress = last.Progress, LastWatched = last.LastWatched };
            }
        }

        /// <summary>Where it can be watched, in a few words: "On Jellyfin · also on BBC iPlayer", "Not in your library".</summary>
        public string Where
        {
            get
            {
                var services = Sources.Select(s => s.Service).Distinct().ToList();
                if (services.Count > 0)
                    return $"On {services[0]}{(services.Count > 1 ? $" · also on {string.Join(", ", services.Skip(1))}" : "")}";
                return Availability switch
                {
                    Availability.Requested => "Requested",
                    Availability.Partial => "Partly in your library",
                    Availability.Library => "In your library",
                    Availability.Get => "Not in your library · can be requested",
                    _ => "Not available to stream",
                };
            }
        }
    }

    public enum SeasonState { Available, Partial, Requested, Missing }

    /// <summary>
    /// A season: what's in the library (its episodes) merged with what Seerr knows (<see cref="EpisodeCount"/>, requested,
    /// downloading). Episodes Seerr knows of that aren't in the library are listed as missing or downloading.
    /// <see cref="MoreId"/>: the library id of this season's next page of episodes, when it lists them a page at a time (YouTube); null when all are here.
    /// <see cref="Pending"/>: the service has the season, but its episodes haven't been listed yet (a service that drives the browser lists
    /// the season in view first, and the others one at a time afterwards): its state and episodes read "–" until they are.
    /// </summary>
    public sealed record Season(int Number, string Label, SeasonState State, string? Service, IReadOnlyList<Episode> Episodes,
        int? EpisodeCount = null, int InLibrary = 0, double? Download = null, string? MoreId = null, bool Pending = false)
    {
        /// <summary>A state, never a call to action: "Jellyfin", "6 of 10 on Jellyfin", "Downloading 40%", "Not streaming".</summary>
        public string StateLabel => Pending ? ShowDetails.Checking : State switch
        {
            SeasonState.Available => Service ?? "In your library",
            SeasonState.Partial => $"{InLibrary} of {EpisodeCount} on {Service ?? "Jellyfin"}",
            SeasonState.Requested => Download is { } d ? $"Downloading {d * 100:0}%" : "Requested",
            _ => "Not streaming",
        };
    }

    public enum EpisodeState { Available, Requested, Missing }

    public sealed record Episode(int Season, int Number, string Label, string? Sublabel, string? ImageUrl, EpisodeState State,
        TitleSource? Source = null, bool Watched = false, double? Download = null, string? Synopsis = null, DateTime? LastWatched = null,
        DateTimeOffset? Published = null)
    {
        public string Code => $"S{Season} E{Number}";
    }

    /// <summary>A show page's content: the title, its seasons (empty for a film), and Seerr's state of a film.</summary>
    /// <remarks><see cref="CheckingLibrary"/>: some library source hasn't answered yet, so nothing is called missing.</remarks>
    /// <remarks><see cref="Download"/>: how far what's downloading of the title has got, all of it (Seerr's own figure, the one Downloads shows).</remarks>
    public sealed record ShowDetails(CatalogueTitle Title, IReadOnlyList<Season> Seasons, SeasonState FilmState = SeasonState.Missing, double? Download = null,
        bool CheckingLibrary = false)
    {
        public const string Checking = "–";

        public IEnumerable<int> MissingSeasons => Seasons.Where(s => s.State == SeasonState.Missing).Select(s => s.Number);

        /// <summary>Something of it is on its way (a season, an episode, the film): a page showing it reads it again now and then.</summary>
        public bool Downloading => FilmState == SeasonState.Requested
            || Seasons.Any(s => s.State == SeasonState.Requested || s.Episodes.Any(e => e.State == EpisodeState.Requested));

        /// <summary>
        /// What the primary button plays: the episode you're part-way through (Resume), else the one after the last you
        /// finished (Next), else the first available (Play). Null when nothing in the show can play.
        /// </summary>
        public (Episode Episode, string Label)? Next
        {
            get
            {
                var all = Seasons.SelectMany(s => s.Episodes).ToList();
                var last = all.Where(e => e.LastWatched != null).OrderByDescending(e => e.LastWatched).FirstOrDefault();
                if (last != null && !last.Watched && last.Source != null) return (last, $"Resume {last.Code}");
                if (last != null)
                {
                    var next = all.Skip(all.IndexOf(last) + 1).FirstOrDefault(e => e.State == EpisodeState.Available && e.Source != null);
                    if (next != null) return (next, $"Next {next.Code}");
                }
                var first = all.FirstOrDefault(e => e.State == EpisodeState.Available && e.Source != null);
                return first != null ? (first, $"Play {first.Code}") : null;
            }
        }

        /// <summary>"Seasons 1–2 on Jellyfin · Season 3 downloading · Season 4 can be requested".</summary>
        public string Summary
        {
            get
            {
                if (CheckingLibrary && (Title.Sources.Count == 0 || Title.Kind == TitleKind.Series)) return Checking;
                // A film says where it stands in its title's words (as its tile), with how far a download has got.
                if (Title.Kind != TitleKind.Series || Seasons.Count == 0)
                    return Title.Sources.Count == 0 && FilmState == SeasonState.Requested && Download is { } d ? $"Downloading · {d * 100:0}%" : Title.Where;
                return SeriesSummary(Seasons);
            }
        }

        /// <summary>
        /// A short, scannable line about a series' seasons, grouped by state into ranges, at most three clauses: "All 33
        /// seasons on Disney+", "Seasons 1–14 on Disney+ · 3 partly · 15–33 to request", "Seasons 1–5 on Jellyfin ·
        /// 6–8 downloading". The details (how many episodes, which service) are on the season tabs.
        /// </summary>
        /// <param name="missing">What a missing season is called ("to request"; "not streaming" where nothing can be requested).</param>
        /// <param name="nothing">The line when no season streams and none is on its way.</param>
        public static string SeriesSummary(IReadOnlyList<Season> seasons, string missing = "to request", string nothing = "Not available to stream")
        {
            var real = seasons.Where(s => s.Number > 0).ToList(); // specials don't count towards "all"
            if (real.Count == 0) real = seasons.ToList();
            var watchable = real.Where(s => s.State is SeasonState.Available or SeasonState.Partial).ToList();
            // Where a season is: on the service that has it, or in your library when Seerr says so and no copy is listed.
            static string Where(string? service) => service == null ? "in your library" : $"on {service}";
            var byService = watchable.GroupBy(s => s.Service).OrderByDescending(g => g.Count()).ToList();
            if (byService.Count == 1 && watchable.Count == real.Count && watchable.All(s => s.State == SeasonState.Available))
                return real.Count == 1 ? char.ToUpperInvariant(Where(byService[0].Key)[0]) + Where(byService[0].Key)[1..] : $"All {real.Count} seasons {Where(byService[0].Key)}";

            // (rank, range, what): a range of season numbers and what's true of them; range null for a whole sentence.
            var clauses = new List<(int Rank, string? Range, string What)>();
            foreach (var g in byService) clauses.Add((g == byService[0] ? 0 : 3, Ranges(g.Select(s => s.Number)), Where(g.Key)));
            var partly = real.Where(s => s.State == SeasonState.Partial).Select(s => s.Number).ToList();
            if (partly.Count > 0) clauses.Add((4, Ranges(partly), "partly"));
            var coming = real.Where(s => s.State == SeasonState.Requested).Select(s => s.Number).ToList();
            if (coming.Count > 0) clauses.Add((1, Ranges(coming), "downloading"));
            var absent = real.Where(s => s.State == SeasonState.Missing).Select(s => s.Number).ToList();
            if (absent.Count > 0)
                clauses.Add(watchable.Count == 0 && coming.Count == 0 ? (2, null, nothing) : (2, Ranges(absent), missing));
            // At most three: the main service, what's coming and what can be requested first; "partly" and other services drop off first.
            var kept = clauses.OrderBy(c => c.Rank).Take(3).ToHashSet();
            var shown = clauses.Where(kept.Contains).ToList(); // in reading order: available, partly, downloading, to request
            return string.Join(" · ", shown.Select((c, i) =>
                c.Range == null ? c.What
                : i == 0 ? $"{(int.TryParse(c.Range, out _) ? "Season" : "Seasons")} {c.Range} {c.What}"
                : $"{c.Range} {c.What}"));
        }

        /// <summary>"1–14", "1–3, 5", "1–3, 5–7, 9–12…" (at most three runs).</summary>
        public static string Ranges(IEnumerable<int> numbers)
        {
            var runs = Runs(numbers).Split(", ");
            return runs.Length <= 3 ? string.Join(", ", runs) : string.Join(", ", runs.Take(3)) + "…";
        }

        /// <summary>"Season 3", "Seasons 1–2, 4".</summary>
        public static string Label(IEnumerable<int> numbers)
        {
            var ns = numbers.OrderBy(n => n).ToList();
            return $"{(ns.Count == 1 ? "Season" : "Seasons")} {Runs(ns)}";
        }

        public static string Runs(IEnumerable<int> numbers)
        {
            var runs = new List<(int A, int B)>();
            foreach (var n in numbers.OrderBy(n => n))
                if (runs.Count > 0 && n == runs[^1].B + 1) runs[^1] = (runs[^1].A, n); else runs.Add((n, n));
            return string.Join(", ", runs.Select(r => r.A == r.B ? $"{r.A}" : $"{r.A}–{r.B}"));
        }
    }

    public enum HitKind { Title, Channel, Listing, Recent }

    /// <summary>One search result, shown as a card. <see cref="Card"/> carries what playing it needs.</summary>
    public sealed record SearchHit(HitKind Kind, HomeCard Card, CatalogueTitle? Title = null, double Score = 0);

    /// <summary>
    /// Search results in four sections, always in this order: <see cref="Live"/> (TV and radio channels),
    /// <see cref="OnDemand"/> (titles on a library or streaming service, or only Seerr has), <see cref="OnTv"/> (guide
    /// listings) and <see cref="YouTube"/> (titles found only on YouTube). Nothing is lifted out of its section.
    /// </summary>
    /// <remarks><see cref="Pending"/>: the library sources still searching (results arrive source by source).</remarks>
    public sealed record SearchResults(string Query, IReadOnlyList<SearchHit> Live, IReadOnlyList<SearchHit> OnDemand, IReadOnlyList<SearchHit> OnTv,
        IReadOnlyList<SearchHit> YouTube, IReadOnlyList<string>? PendingSources = null)
    {
        public IReadOnlyList<string> Pending => PendingSources ?? Array.Empty<string>();
        public static readonly SearchResults Empty = new("", Array.Empty<SearchHit>(), Array.Empty<SearchHit>(), Array.Empty<SearchHit>(), Array.Empty<SearchHit>());
        public bool IsEmpty => Live.Count == 0 && OnDemand.Count == 0 && OnTv.Count == 0 && YouTube.Count == 0;
    }
}
