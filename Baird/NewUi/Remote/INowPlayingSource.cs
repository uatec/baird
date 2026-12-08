using System;
using System.Collections.Generic;
using Baird.NewUi.Model;

namespace Baird.NewUi.Remote
{
    /// <summary>
    /// What the TV is playing and holds around it, for the phone's Now playing page. Read on the UI thread when the state is pushed
    /// and on a phone's reading thread for its lists, so every member returns a snapshot: values and immutable lists captured on the
    /// UI thread, never live UI objects. Reading never fetches: what isn't held is null or empty (Home's rows are only what Home has
    /// already loaded; no yt-dlp, no library calls).
    /// </summary>
    public interface INowPlayingSource
    {
        /// <summary>
        /// What is playing, as the card that was played (its <see cref="HomeCard.Id"/> is the item playing): a channel card (Kind
        /// Channel, with its <see cref="HomeCard.Channel"/>) for live TV; null when nothing plays.
        /// </summary>
        HomeCard? Current { get; }

        /// <summary>The episodes Up next follows, in order (the TV's <c>Following</c>), or empty.</summary>
        IReadOnlyList<HomeCard> Following { get; }

        /// <summary>
        /// The page of the show being watched, when held (for More from and an episode's subtitle): a series' seasons; for YouTube,
        /// the channel's page, whose first season ("All videos") is its newest videos. Null when not held.
        /// </summary>
        ShowDetails? CurrentShow { get; }

        /// <summary>Live: what's on the channel now (for "ends HH:MM"); null otherwise or when the guide doesn't say.</summary>
        Programme? Programme { get; }

        /// <summary>Live: what's on the channel after <see cref="Programme"/>, in order, as held; empty otherwise.</summary>
        IReadOnlyList<Programme> NextOnChannel { get; }

        /// <summary>Live: what's on now on other channels, at most <paramref name="max"/>, as held.</summary>
        IReadOnlyList<(Channel Channel, Programme Programme)> OnNowElsewhere(int max);

        /// <summary>Home's Continue watching row as last loaded, or null when Home hasn't loaded it.</summary>
        IReadOnlyList<HomeCard>? HeldUpNext { get; }

        /// <summary>Home's watchlist row as last loaded, or null when Home hasn't loaded it.</summary>
        IReadOnlyList<HomeCard>? HeldWatchlist { get; }

        /// <summary>Whether subtitles are on; null when the TV doesn't offer them for this playback.</summary>
        bool? SubtitlesOn { get; }

        /// <summary>Whether the TV offers Next audio track for this playback (an engine that can change track).</summary>
        bool CanCycleAudio { get; }

        /// <summary>The audio track's label as the TV last showed it, or null when not known yet.</summary>
        string? AudioLabel { get; }

        /// <summary>On demand: how long is left to play; null when the length isn't known (or live).</summary>
        TimeSpan? Remaining { get; }

        /// <summary>Live: how far behind live the picture is (counting a pause); zero otherwise.</summary>
        TimeSpan BehindLive { get; }
    }
}
