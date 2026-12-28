using System;
using Avalonia.Controls;
using Avalonia.Threading;
using Baird.NewUi.Adapters;
using Baird.NewUi.Model;

namespace Baird.NewUi.Screens
{
    /// <summary>
    /// Keeps a screen's tiles saying what their titles' pages have learnt (<see cref="ShowData.Known(HomeCard)"/>): each tile as it's
    /// drawn, and again whenever something is learnt of a title (<see cref="ShowData.Changed"/>) while the screen is on show (and once
    /// more when it comes back). Screens keep the cards they were given and draw them through this, so nothing learnt sticks to a card.
    /// </summary>
    internal static class LearntTiles
    {
        /// <summary>The card as it should be drawn now.</summary>
        public static HomeCard Shown(NewUiContext ctx, HomeCard card) => ctx.Shows?.Known(card) ?? card;

        /// <summary>Does this card show the title with this key (null: any title)?</summary>
        public static bool Shows(HomeCard card, string? key) =>
            card.Kind is CardKind.Film or CardKind.Series && (key == null || ShowData.FromCard(card).Key == key);

        /// <summary>
        /// Calls <paramref name="redraw"/> on the UI thread with a title's key when something new is learnt of it, while
        /// <paramref name="view"/> is on screen; and with null when the view comes back on screen (anything may have been learnt meanwhile).
        /// </summary>
        public static void Follow(NewUiContext ctx, Control view, Action<string?> redraw)
        {
            if (ctx.Shows is not { } shows) return;
            void Changed(string key, ShowData.ShowChange change)
            {
                if (change != ShowData.ShowChange.Names) Dispatcher.UIThread.Post(() => redraw(key)); // names never show on a tile
            }
            view.AttachedToVisualTree += (_, _) => { shows.Changed += Changed; redraw(null); };
            view.DetachedFromVisualTree += (_, _) => shows.Changed -= Changed;
        }
    }
}
