using System;
using System.Collections.Generic;
using System.Linq;
using Baird.NewUi.Model;

namespace Baird.NewUi.Adapters
{
    public enum TitleActionKind { Checking, Play, Requested, RequestSeasons, InLibrary, Trailer, OnTv, Watchlist, Delete, Discard, NotAvailable }

    /// <summary>
    /// One of a show page's buttons: what it is and says, and what it acts on (the card to play, delete or discard, the
    /// episode to play, the showing on TV). What pressing it does is up to the screen.
    /// </summary>
    public sealed record TitleAction(TitleActionKind Kind, string Label, bool Primary, HomeCard? Card = null, Episode? Episode = null,
        (Channel Channel, Programme Programme)? Air = null);

    /// <summary>One place a film can play from, for the "Play from…" sheet: its label, a resume hint, and the source.</summary>
    public sealed record PlayFromEntry(string Label, string? Hint, TitleSource Source);

    /// <summary>
    /// The show page's rules, without a screen: which buttons a show or film has, and the cards it plays. The TV's show
    /// page draws them; the phone lists the same ones.
    /// </summary>
    public static class ShowActions
    {
        /// <summary>
        /// A library source hasn't answered yet, so nothing may be called missing. A series card's own source doesn't say
        /// which seasons are there (a kept record lists them all as unknown); a film's does.
        /// </summary>
        public static bool Checking(ShowDetails d) =>
            d.CheckingLibrary && (d.Title.Sources.Count == 0 || d.Title.Kind == TitleKind.Series);

        /// <summary>
        /// The buttons, in order. <paramref name="inWatchlist"/> is null when the watchlist can't be read (no button for it);
        /// <paramref name="canRequest"/> is whether Seerr can take a request for this title; <paramref name="trailerKey"/> is a film's
        /// YouTube trailer, when Seerr lists one.
        /// </summary>
        public static IReadOnlyList<TitleAction> For(ShowDetails d, bool checking, bool canRequest, bool? inWatchlist, Deletion? deleter,
            (Channel Channel, Programme Programme)? onTv, DateTimeOffset now, string? trailerKey = null)
        {
            var list = new List<TitleAction>();
            var t = d.Title;
            if (checking)
            {
                // Never "not in your library" (nor Request) while a library source is still answering.
                list.Add(new(TitleActionKind.Checking, ShowDetails.Checking, true));
                return list;
            }
            if (t.Kind == TitleKind.Series && d.Seasons.Count > 0)
            {
                if (d.Next is { } n) list.Add(new(TitleActionKind.Play, n.Label, true, Episode: n.Episode));
                var downloading = d.Seasons.Where(s => s.State == SeasonState.Requested).ToList();
                if (list.Count == 0 && downloading.Count > 0)
                {
                    // The title's figure, as its Downloads tile says it (each season's own is on its tab).
                    list.Add(new(TitleActionKind.Requested, $"Requested{(d.Download is { } p ? $" · {p * 100:0}%" : "")}", true));
                }
                // In the library by Seerr's word, with no copy listed to play (as a film that is).
                if (list.Count == 0 && d.Seasons.Any(s => s.State == SeasonState.Available && s.Service == null))
                    list.Add(new(TitleActionKind.InLibrary, "In your library", true));
                if (canRequest && d.MissingSeasons.Any()) list.Add(new(TitleActionKind.RequestSeasons, "Request…", list.Count == 0));
            }
            else if (t.Best is { } b)
                list.Add(new(TitleActionKind.Play, b.Resume > TimeSpan.Zero ? "Resume" : "Play", true, FilmCard(t, b)));
            else if (d.FilmState == SeasonState.Requested)
                list.Add(new(TitleActionKind.Requested, $"Requested{(d.Download is { } p ? $" · {p * 100:0}%" : "")}", true));
            else if (d.FilmState is SeasonState.Available or SeasonState.Partial)
                list.Add(new(TitleActionKind.InLibrary, d.FilmState == SeasonState.Partial ? "Partly in your library" : "In your library", true)); // as its summary says
            else if (canRequest)
                list.Add(new(TitleActionKind.RequestSeasons, "Request…", true));
            if (t.Kind == TitleKind.Film && trailerKey is { Length: > 0 } key)
            {
                if (list.Count == 0) list.Add(new(TitleActionKind.NotAvailable, "Not available", false));
                list.Add(new(TitleActionKind.Trailer, "Trailer", false, TrailerCard(t, key)));
            }

            if (onTv is { } air)
                list.Add(new(TitleActionKind.OnTv, $"On TV {CatalogueSearch.When(air.Programme, now)} · {air.Channel.Name}", false, Air: air));
            if (t.Best != null && inWatchlist is { } on)
                list.Add(new(TitleActionKind.Watchlist, on ? "In watchlist" : "Watchlist", false));
            // What's in Jellyfin can be deleted from the server too (Seerr's record goes with it): by the rule its tile's Hold OK uses.
            if (t.Kind is TitleKind.Film or TitleKind.Series && t.Best is { Service: "Jellyfin" } jf && deleter != null
                && (t.Kind == TitleKind.Film ? FilmCard(t, jf) : SeriesCard(t, jf)) with { Title = t } is var card && deleter.CanDelete(card))
                list.Add(new(TitleActionKind.Delete, "Delete…", false, card));
            // A download in progress (nothing of it in the library yet) can be dropped without waiting for it to finish.
            if (t.Seerr is { Status: 2 or 3 } sr && t.Sources.Count == 0 && deleter != null
                && (t.Kind == TitleKind.Film ? d.FilmState == SeasonState.Requested
                    : d.Seasons.Any(s => s.State == SeasonState.Requested) && d.Seasons.All(s => s.State is not (SeasonState.Available or SeasonState.Partial)))
                && new HomeCard(t.Kind == TitleKind.Film ? CardKind.Film : CardKind.Series, $"tmdb:{sr.MediaType}:{sr.TmdbId}", t.Name, null, t.ImageUrl, null, null, "Seerr", PlayVia.None, Title: t) is var asked
                && deleter.CanDiscard(asked))
                list.Add(new(TitleActionKind.Discard, "Discard download…", false, asked));
            if (list.Count == 0) list.Add(new(TitleActionKind.NotAvailable, "Not available", false));
            return list;
        }

        /// <summary>
        /// Seerr could still take a request for the title: a film it hasn't got nor been asked for (by its Seerr status, as a film that
        /// streams somewhere reads as available; and none of it in Jellyfin), a series with a season it hasn't. Whether Seerr is there is
        /// the caller's to check.
        /// </summary>
        public static bool Requestable(ShowDetails d) => d.Title.Kind switch
        {
            TitleKind.Series => d.MissingSeasons.Any(),
            TitleKind.Film => d.Title.Seerr is { Status: not (2 or 3 or 4 or 5) } && d.FilmState != SeasonState.Requested
                && d.Title.Sources.All(s => s.Service != "Jellyfin"),
            _ => false,
        };

        /// <summary>The id an episode's card has (what plays it, or its show and code when nothing does): how a playing card is matched to its episode.</summary>
        public static string EpisodeId(ShowDetails d, Episode e) => e.Source?.ItemId ?? $"{d.Title.Key}:{e.Code}";

        /// <summary>An episode as a card to play (or act on): its progress, badge and "Up next" from the show around it.</summary>
        public static HomeCard EpisodeCard(ShowDetails d, Episode e)
        {
            var title = d.Title;
            var next = d.Next?.Episode;
            var sub = string.Join("  ·  ", new[] { e.Sublabel, e.Watched ? "Watched" : e == next ? "Up next" : null }.Where(x => x != null));
            var badge = e.State switch
            {
                EpisodeState.Requested => e.Download is { } dl ? $"dl:{dl * 100:0}" : "requested",
                EpisodeState.Missing => Checking(d) || d.Seasons.FirstOrDefault(x => x.Number == e.Season)?.Pending == true ? null : "missing",
                _ => e.Watched ? "watched" : null,
            };
            var src = e.Source;
            return new HomeCard(CardKind.Episode, EpisodeId(d, e), e.Label, sub.Length > 0 ? sub : null, e.ImageUrl,
                e.Watched ? 1 : src?.Progress, badge, src?.Service ?? "", src?.Via ?? PlayVia.None, src?.StreamUrl, src?.Resume ?? TimeSpan.Zero, Synopsis: e.Synopsis, Show: title.Name, Code: e.Code);
        }

        /// <summary>A film's YouTube trailer as a card to play in mpv. Its id is not a catalogue item, so it isn't kept in history.</summary>
        public static HomeCard TrailerCard(CatalogueTitle t, string youTubeKey) =>
            new(CardKind.Film, HistoryWriter.TrailerItemPrefix + youTubeKey, $"{t.Name} \u00B7 Trailer", null, t.ImageUrl, null, null,
                "YouTube", PlayVia.Mpv, $"https://www.youtube.com/watch?v={youTubeKey}");

        /// <summary>
        /// Every place a title plays from, in <c>t.Sources</c> order (best first; the provider's own copy first inside a provider).
        /// Outside a provider Jellyfin reads "Your library"; inside, the provider's own copy is named for it and the others say where.
        /// </summary>
        public static IReadOnlyList<PlayFromEntry> PlayFrom(CatalogueTitle t, Provider? provider) =>
            t.Sources.Select(s => new PlayFromEntry(
                provider != null
                    ? SourceNote(s.Service, provider) ?? provider.Name
                    : s.Service == "Jellyfin" ? "Your library" : s.Service,
                ResumeHint(s.Resume), s)).ToList();

        /// <summary>
        /// Where something plays, inside a provider, when it isn't the provider ("From your library", "On BBC iPlayer"); null when it
        /// is the provider's own (or there's no provider or source). The same rule as the show page's play labels.
        /// </summary>
        public static string? SourceNote(string? service, Provider? provider) =>
            provider == null || service is null or "" || service == provider.Service ? null
            : service == "Jellyfin" ? "From your library"
            : $"On {service}";

        /// <summary>"Resume from 42 min"; none under a minute in (never "Resume from 0 min").</summary>
        private static string? ResumeHint(TimeSpan r) =>
            r.TotalMinutes < 1 ? null
            : r.TotalMinutes >= 60 ? $"Resume from {(int)r.TotalHours} h {r.Minutes} min" : $"Resume from {(int)r.TotalMinutes} min";

        /// <summary>A film's source as a card to play.</summary>
        public static HomeCard FilmCard(CatalogueTitle title, TitleSource b) =>
            new(CardKind.Film, b.ItemId, title.Name, null, title.ImageUrl, b.Progress, null, b.Service, b.Via, b.StreamUrl, b.Resume, Synopsis: title.Synopsis);

        /// <summary>A series' copy as its tile has it (what Delete acts on).</summary>
        private static HomeCard SeriesCard(CatalogueTitle title, TitleSource b) =>
            new(CardKind.Series, b.ItemId, title.Name, null, title.ImageUrl, null, null, b.Service, b.Via, b.StreamUrl, Synopsis: title.Synopsis);
    }
}
