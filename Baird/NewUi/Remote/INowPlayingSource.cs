using System;
using System.Collections.Generic;
using Baird.NewUi.Model;

namespace Baird.NewUi.Remote
{
    /// <summary>
    /// What the TV was playing at one moment, and what it held around it, taken together on the UI thread so a phone's reading never
    /// mixes two items. Values and immutable lists only, never live UI objects.
    /// </summary>
    /// <param name="Kind">The playback's own kind: "live" or "vod" (what the TV's buttons go by).</param>
    /// <param name="Current">
    /// The card that was played (its <see cref="HomeCard.Id"/> is the item playing); for live TV the channel's card, with its
    /// <see cref="HomeCard.Channel"/>.
    /// </param>
    /// <param name="Following">The episodes Up next follows, in order (the TV's <c>Following</c>), or empty.</param>
    /// <param name="Show">
    /// The page of the show being watched, only when held and it holds what plays (for More from and an episode's subtitle): a series'
    /// seasons; for YouTube, the channel's page, whose first season ("All videos") is its newest videos.
    /// </param>
    /// <param name="Programme">Live: what's on the channel now (for "ends HH:MM"); null otherwise or when the guide doesn't say.</param>
    /// <param name="NextOnChannel">Live: what's on the channel after <paramref name="Programme"/>, in order, as held; empty otherwise.</param>
    /// <param name="OnNowElsewhere">Live: what's on now on other channels, in channel order, as held; empty otherwise.</param>
    /// <param name="SubtitlesOn">Whether subtitles are on; null when the TV doesn't offer them for this playback.</param>
    /// <param name="CanCycleAudio">Whether the TV can change audio track for this playback (an engine that can).</param>
    /// <param name="AudioLabel">The audio track's label as last chosen, or null when not known yet.</param>
    /// <param name="Remaining">On demand: how long is left to play; null when the length isn't known (or live).</param>
    /// <param name="BehindLive">Live: how far behind live the picture is (counting a pause); zero otherwise.</param>
    /// <param name="ListenOn">The hold-OK menu's switch, "Play on Sonos" or "Play on TV"; null when it isn't offered.</param>
    /// <param name="SonosConnecting">The Sonos has the stream but isn't playing it yet (the TV may still be).</param>
    public sealed record NowPlayingSnapshot(
        string Kind,
        HomeCard Current,
        IReadOnlyList<HomeCard> Following,
        ShowDetails? Show,
        Programme? Programme,
        IReadOnlyList<Programme> NextOnChannel,
        IReadOnlyList<(Channel Channel, Programme Programme)> OnNowElsewhere,
        bool? SubtitlesOn,
        bool CanCycleAudio,
        string? AudioLabel,
        TimeSpan? Remaining,
        TimeSpan BehindLive,
        string? ListenOn = null,
        bool SonosConnecting = false)
    {
        public bool IsLive => Kind == "live";
    }

    /// <summary>
    /// What the TV is playing and holds around it, for the phone's Now playing page. Read from any thread (the UI thread for the push,
    /// a phone's reading thread for its lists): each member is a snapshot taken on the UI thread. Reading never fetches: what isn't held
    /// is null or empty (Home's rows are only what Home has already loaded; no yt-dlp, no library calls).
    /// </summary>
    public interface INowPlayingSource
    {
        /// <summary>What plays, as last taken; null when nothing plays. Read it once per answer.</summary>
        NowPlayingSnapshot? Snapshot { get; }

        /// <summary>Home's Continue watching row as last loaded, or null when Home hasn't loaded it.</summary>
        IReadOnlyList<HomeCard>? HeldUpNext { get; }

        /// <summary>Home's watchlist row as last loaded, or null when Home hasn't loaded it.</summary>
        IReadOnlyList<HomeCard>? HeldWatchlist { get; }

        /// <summary>Whether Up next plays by itself when what plays ends (Settings' autoplay).</summary>
        bool Autoplay { get; }
    }
}
