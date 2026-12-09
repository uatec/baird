using System.Collections.Generic;
using Baird.NewUi.Model;

namespace Baird.NewUi.Adapters
{
    public enum CardActionKind { WatchNow, OpenProgramme, ChannelSchedule, Resume, PlayFromStart, Play, OpenPage, OpenSeries, Watchlist, Forget, Discard, Delete }

    /// <summary>One entry of a card's actions: what it is and says. What choosing it does is up to the screen.</summary>
    public sealed record CardAction(CardActionKind Kind, string Label);

    /// <summary>
    /// A card's rules, without a screen: what holding OK on a Home card, an episode or a search result offers. The TV's
    /// panel draws them; the phone lists the same ones.
    /// </summary>
    public static class CardActions
    {
        /// <summary>
        /// The actions, in order. <paramref name="inWatchlist"/> is null when the watchlist can't be read (no entry for it).
        /// What only the screen knows comes in as flags: <paramref name="canFindProgramme"/> (what is on a channel can be looked
        /// up), <paramref name="hasSchedule"/> (a guide to open), <paramref name="onItsPage"/> (already looking at this title's
        /// page), <paramref name="canOpenPages"/> (titles can be opened) and <paramref name="canFindSeries"/> (an episode's series
        /// can be found, and nothing is open to cover it).
        /// </summary>
        public static IReadOnlyList<CardAction> For(HomeCard card, bool? inWatchlist, Deletion? deleter, bool fromUpNext,
            bool canFindProgramme = false, bool hasSchedule = false, bool onItsPage = false, bool canOpenPages = false, bool canFindSeries = false)
        {
            var list = new List<CardAction>();
            var playable = card.Via != PlayVia.None && card.StreamUrl != null && card.Kind != CardKind.Series;
            if (card.Kind == CardKind.Channel && card.Channel != null)
            {
                list.Add(new(CardActionKind.WatchNow, "Watch now"));
                // What is on is often a film or an episode of a series: go straight to its page, or to the guide.
                if (card.Programme is { NoInfo: false } prog && !string.IsNullOrWhiteSpace(prog.Title) && canFindProgramme)
                    list.Add(new(CardActionKind.OpenProgramme, $"Open “{prog.Title}”"));
                if (hasSchedule) list.Add(new(CardActionKind.ChannelSchedule, "This channel's schedule"));
                if (inWatchlist is { } onList) list.Add(new(CardActionKind.Watchlist, onList ? "Remove from watchlist" : "Add to watchlist"));
                return list;
            }
            if (playable && card.Resume > System.TimeSpan.Zero)
            {
                list.Add(new(CardActionKind.Resume, "Resume"));
                list.Add(new(CardActionKind.PlayFromStart, "Play from the start"));
            }
            else if (playable) list.Add(new(CardActionKind.Play, "Play"));
            // An episode from watch history doesn't know its show, so it can't open the show's page.
            if (canOpenPages && card.Kind != CardKind.Episode && !onItsPage)
                list.Add(new(CardActionKind.OpenPage, "Open the page"));
            // An episode: its series' page, opened on that season and that episode.
            else if (canOpenPages && card.Kind == CardKind.Episode && canFindSeries)
                list.Add(new(CardActionKind.OpenSeries, "Open the series"));
            if (inWatchlist is { } on && card.Source != "Seerr")
                list.Add(new(CardActionKind.Watchlist, on ? "Remove from watchlist" : "Add to watchlist"));
            else if (card.Source == "Seerr")
                list.Add(new(CardActionKind.OpenPage, card.Badge == "get" ? "Open the page to request it" : "Open the page"));
            if (deleter != null && deleter.CanDiscard(card) && card.Badge != "playing")
                list.Add(new(CardActionKind.Discard, "Discard this download…"));
            else if (deleter != null && deleter.CanDelete(card) && card.Badge != "playing")
                list.Add(new(CardActionKind.Delete, "Delete from the server…"));
            if (fromUpNext && card.Badge != "playing")
                list.Add(new(CardActionKind.Forget, "Forget this"));
            return list;
        }
    }
}
