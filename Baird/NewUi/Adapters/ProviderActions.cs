using System.Collections.Generic;
using System.Linq;
using Baird.NewUi.Model;

namespace Baird.NewUi.Adapters
{
    public enum TileOptionKind { Looking, PlayNext, PlaySource, MoreInfo, Watchlist, Request, Forget }

    /// <summary>One line of a tile's options inside a provider: what it is and says, and what it acts on (the film's source, or the series' next episode).</summary>
    public sealed record TileOption(TileOptionKind Kind, string Label, TitleSource? Source = null, Episode? Episode = null);

    /// <summary>
    /// The rules for a provider space (Netflix, Disney+…), without a screen: what a title's buttons and a tile's Hold OK options are
    /// inside it (owner, 2026-12-10). The TV's show page and item actions draw them; the phone lists the same ones.
    /// </summary>
    public static class ProviderActions
    {
        /// <summary>What a tile's options say while where the title plays is still being looked up.</summary>
        public const string Looking = "Looking for where it plays…";

        /// <summary>
        /// A play button's label inside a provider: as it is when it plays the provider's copy (or there is no provider), else where it
        /// plays ("Play from your library", "Resume on BBC iPlayer").
        /// </summary>
        public static string PlayLabel(string label, string? service, Provider? provider) =>
            provider == null || service == null || service == provider.Service ? label
            : service == "Jellyfin" ? $"{label} from your library"
            : $"{label} on {service}";

        /// <summary>
        /// The buttons inside a provider (owner, 2026-12-10). A play button says where it plays when that isn't the provider, and stays
        /// first; when Seerr can take a request (<paramref name="canRequest"/>: it knows the title, and nothing of it is in the library or
        /// asked for), "Request…" comes right after it as the alternative. When nothing can play it, Request is the only button (after a
        /// request already made, which says so); with nothing to request either, the first button says it isn't on the provider (before
        /// a Trailer, as "Not available" is outside). Nothing waiting in the library is offered, nor deleting or discarding anything.
        /// </summary>
        public static List<TitleAction> Inside(IReadOnlyList<TitleAction> actions, CatalogueTitle t, Provider p, bool canRequest)
        {
            var list = actions
                .Where(a => a.Kind is not (TitleActionKind.InLibrary or TitleActionKind.Discard or TitleActionKind.Delete
                    or TitleActionKind.NotAvailable or TitleActionKind.RequestSeasons))
                .Select(a => a.Kind == TitleActionKind.Play
                    ? a with { Label = PlayLabel(a.Label, a.Episode?.Source?.Service ?? a.Card?.Source ?? t.Best?.Service, p) }
                    : a)
                .ToList();
            if (list.Any(a => a.Kind == TitleActionKind.Checking)) return list;
            var request = new TitleAction(TitleActionKind.RequestSeasons, "Request…", false);
            var play = list.FindIndex(a => a.Kind == TitleActionKind.Play);
            if (play >= 0)
            {
                if (canRequest) list.Insert(play + 1, request);
                return list;
            }
            var asked = list.FirstOrDefault(a => a.Kind == TitleActionKind.Requested);
            if (canRequest) return asked != null ? new() { asked, request } : new() { request with { Primary = true } };
            if (asked == null) list.Insert(0, new(TitleActionKind.NotAvailable, $"Not on {p.Name} right now", list.Count == 0));
            return list;
        }

        /// <summary>A play option's words inside a provider: on its own copy, "Play on Netflix"; else where it plays ("Play from your library").</summary>
        public static string PlayOn(string label, string? service, Provider p) =>
            service == null || service == p.Service ? $"{label} on {p.Name}" : PlayLabel(label, service, p);

        /// <summary>
        /// A film or series tile's options inside a provider space, once <paramref name="d"/> (its page's answer, the provider's copy
        /// first) is known; till then (null) a line saying it's being looked up. In order: play it from each place it plays (the
        /// provider's copy first, "Play on Netflix"; the others say where), More info (its page inside the space), Add to / Remove from
        /// watchlist (<paramref name="inWatchlist"/> null when there's no copy to add or the watchlist can't be read), Request…
        /// (<paramref name="canRequest"/>: Seerr can take requests and knows the title; and nothing of it is in the library or asked
        /// for), and, from Continue watching, Forget this.
        /// </summary>
        public static IReadOnlyList<TileOption> TileOptions(HomeCard card, Provider p, ShowDetails? d, bool? inWatchlist, bool canRequest, bool fromUpNext)
        {
            var items = new List<TileOption>();
            var t = d?.Title ?? ShowData.FromCard(card);
            if (d == null) items.Add(new(TileOptionKind.Looking, Looking));
            else if (t.Kind == TitleKind.Series)
            {
                if (d.Next is { } n)
                    items.Add(new(TileOptionKind.PlayNext, PlayOn(n.Label, n.Episode.Source?.Service, p), Episode: n.Episode));
            }
            else
                foreach (var s in t.Sources)
                    items.Add(new(TileOptionKind.PlaySource, PlayOn(s.Resume > System.TimeSpan.Zero ? "Resume" : "Play", s.Service, p), Source: s));
            items.Add(new(TileOptionKind.MoreInfo, "More info"));
            if (inWatchlist is { } on) items.Add(new(TileOptionKind.Watchlist, on ? "Remove from watchlist" : "Add to watchlist"));
            if (canRequest && d != null && !ShowActions.Checking(d) && ShowActions.Requestable(d))
                items.Add(new(TileOptionKind.Request, "Request…"));
            if (fromUpNext && card.Badge != "playing") items.Add(new(TileOptionKind.Forget, "Forget this"));
            return items;
        }
    }
}
