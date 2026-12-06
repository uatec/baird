using System;
using Baird.NewUi.Model;

namespace Baird.NewUi.Playback
{
    /// <summary>
    /// The scrub bar as a value: where the playhead is (0..1) and the three labels under it. The TV's info bar and the phone remote
    /// both draw this, so they can never disagree about what the bar says.
    /// </summary>
    /// <param name="Live">Live TV (a timeshift scale whose right end is now) rather than an on-demand item.</param>
    /// <param name="Fraction">The playhead, 0 = left end, 1 = right end.</param>
    /// <param name="Length">On demand: the duration. Live: the width of the scale.</param>
    /// <param name="LeftEdge">Live only: the clock time at the bar's left end (default for on demand).</param>
    public readonly record struct ScrubBar(bool Live, double Fraction, TimeSpan Length, DateTimeOffset LeftEdge, string Left, string Mid, string Right)
    {
        /// <summary>The live bar's playhead (0 = left end, 1 = live) and the clock time at its left end.</summary>
        public readonly record struct LiveBar(double Fraction, DateTimeOffset LeftEdge);

        /// <summary>
        /// The scale of the live bar: from the start of the programme on air to now (live), but never narrower than ten minutes (a
        /// programme that has only just begun), thirty with no programme information, nor than how far behind you are.
        /// </summary>
        public static LiveBar LiveScale(TimeSpan behind, Programme? programme, DateTimeOffset now)
        {
            var minimum = TimeSpan.FromMinutes(programme == null ? 30 : 10);
            var window = programme != null && now - programme.Start > minimum ? now - programme.Start : minimum;
            if (behind > window) window = behind;
            return new LiveBar(window > TimeSpan.Zero ? Math.Clamp(1 - behind / window, 0, 1) : 1, now - window);
        }

        private static string Fmt(TimeSpan t) => t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");

        /// <summary>The bar for what is playing, or null when nothing is, or an on-demand item's length is not known yet.</summary>
        public static ScrubBar? Of(NowPlaying? now, TimeSpan position, TimeSpan duration, TimeSpan effectiveBehindLive, Programme? programme, DateTimeOffset nowClock)
        {
            if (now == null) return null;
            if (now.Kind == "live")
            {
                var behind = effectiveBehindLive;
                var scale = LiveScale(behind, programme, nowClock);
                return new ScrubBar(true, scale.Fraction, nowClock - scale.LeftEdge, scale.LeftEdge,
                    scale.LeftEdge.LocalDateTime.ToString("HH:mm"),
                    behind > TimeSpan.FromSeconds(30) ? $"{(int)behind.TotalMinutes} min behind live" : "Live",
                    nowClock.LocalDateTime.ToString("HH:mm"));
            }
            if (duration <= TimeSpan.Zero) return null;
            var remaining = duration - position;
            return new ScrubBar(false, position / duration, duration, default,
                Fmt(position), $"Ends at {(nowClock + remaining).LocalDateTime:HH:mm}", $"−{Fmt(remaining)}");
        }

        /// <summary>How far behind live a tap at this fraction of a live bar means (the right end is live).</summary>
        public static TimeSpan BehindAt(ScrubBar bar, double fraction) => (1 - Math.Clamp(fraction, 0, 1)) * bar.Length;

        /// <summary>The position a tap at this fraction of an on-demand bar means.</summary>
        public static TimeSpan PositionAt(ScrubBar bar, double fraction) => Math.Clamp(fraction, 0, 1) * bar.Length;
    }
}
