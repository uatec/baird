# Phone app: Now playing, YouTube dates, playlist chips — design

2026-12-08 · approved by the owner (mockups `.superpowers/brainstorm/1961600-1796730089/content/now-playing.html`,
minus the optional extras and the live "Remind" button, which the owner declined).

## Why

Tapping Play on the phone today shows a toast and leaves you on the show page with no control over what's now playing.
The owner wants to land on a **Now playing** page with controls specific to what's on the TV, and something to watch
next. Separately: YouTube videos have no episode numbers — when they were posted is what matters — and a channel's
playlists open empty on the phone.

## Goals

1. **Now playing page** on the phone, about whatever the TV is showing (whoever started it — phone, TV remote, CEC).
   - Opens automatically after Play/Watch from the phone. Swipe right / ‹ goes back to where you came from.
   - From any other page/tab: a **now-playing strip** above the tabs (title, "on the TV", progress line, ❚❚/▶); tap → page,
     ❚❚ → pause without opening. Hidden when nothing plays.
   - Content, top to bottom (as mocked):
     - art, title, subtitle line (series/episode or channel · service · "ends HH:MM"; YouTube: channel · "1 day ago");
     - scrub bar (drag to seek; live: behind-live scale, "N min behind live", **Jump to live**);
     - ↺10 · play/pause · 30↻;
     - visible buttons (what the TV hides in hold-OK menus): Subtitles on/off, Audio (next track, shows current where known),
       Start over, Stop, Vol −, Mute, Vol +, TV ⏻; live: Ch −, Ch + instead of Start over;
     - **Up next** (series): the next episode with **Play next** (the TV's existing Up next / Following);
     - **More from this**: the rest of the season (link to the show page) or, for YouTube, the channel's newest videos;
       tap → plays on TV (and the page follows);
     - live: **Next on <channel>** (next programmes, no actions) and **On now elsewhere** (tap → watch; link to the Guide tab
       is out of scope until the Guide stage — show the list only);
     - **Continue watching** and **From your watchlist** rows (Baird's existing Home rows; tap → plays / opens show page
       per the same rules as search results).
2. **YouTube posted dates** instead of episode numbers, on the **TV** (show page episode cards) and the **phone** (episode
   rows, More from, Now playing subtitle). Relative wording: "Today", "Yesterday", "3 days ago", "2 weeks ago",
   "5 months ago", "8 years ago" — computed when shown (listings are kept for a while). Dates come from yt-dlp's
   `youtubetab:approximate_date` (measured on the Pi: no extra cost; approximate — day-accurate when recent, roughly
   year-accurate when old, hence relative wording, never an exact date). Other services keep "1. Title".
3. **Playlist chips load on demand** on the phone: tapping a season/playlist chip that isn't listed yet asks Baird to list
   it (what lighting a season tab does on the TV) and the page updates when it arrives.

## Non-goals

Sleep timer, reminders, open-on-phone/share, who's watching, a recommender beyond Baird's own rows, Guide tab (later stage),
choosing a specific audio language from a list (later stage).

## Anti-goals

- The phone page and TV disagreeing about what's playing, paused, or where the playhead is.
- Phone browsing (opening Now playing, scrolling its rows) changing the TV. Only its buttons/plays do.
- Fake precision in YouTube dates.

## Approaches

1. **Extend the existing state push + PhoneApp requests** — *chosen*. The playback state phones already receive (title,
   bar, paused, input) grows a `nowPlaying` block (kind, subtitle, ends-at, subtitles on, audio label, live channel/next,
   ref of the playing title for "More from" / show page). Lists that are heavier or change rarely (Up next, More from,
   Next on channel, On now elsewhere, Continue watching, Watchlist) are a `nowplaying` request answered by PhoneApp, asked
   when the page opens and again when the playing item changes. Buttons are the existing remote commands where one exists
   (play/pause, seek, volume, channel, power) plus new ones for subtitles, audio, start over, stop, jump to live.
2. Everything in the 1 s state push — rejected: re-sends long lists every second.
3. A separate Now playing socket/endpoint — rejected: two channels to keep in step.

## Decided details

- Phone "Play next"/"More from"/row taps go through the same play path as search (wake, play on UI thread, Up next set).
- After a phone-initiated play, the phone navigates to Now playing (not a toast). Errors still show as a toast.
- Stop returns the TV to where the TV's own Stop goes; the phone page then shows "Nothing playing" with the Continue
  watching / Watchlist rows still useful.
- YouTube relative date replaces the "N. " prefix in the episode label and leads the sublabel ("1 day ago · 16 min").
- Playlist chip request: `{"t":"season","id":n,"ref":<show ref>,"number":n}` → `ShowData.EnsureSeasonListedAsync`, then
  the show page is re-sent.

## Calls made after the builder check

- **Per-source capability**: the page offers exactly what the TV's own info bar / hold-OK menu offers for the current
  playback (browser engines included); a control the TV doesn't offer for that source is hidden, not disabled.
- **Subtitles / Audio** mirror the TV's state (`PlaybackController.SubtitlesOn`, the TV's audio label) and are pushed on
  change. Audio with one track behaves as on the TV: the reply ("There's only one audio track") shows as a phone toast.
- **Vol −/+, Mute, TV ⏻** are fire-and-forget (the existing remote keys); no volume/mute state is shown.
- **After Play**: the phone shows Now playing at once with "Starting <title>…" until the pushed state's playing item
  matches what was asked for (play replies carry the ref of the item started), then the real page.
- **Continue watching / Watchlist rows** are read from what Home already holds in memory; a phone request never triggers
  their fetch or any yt-dlp work. Missing → the row is left out.

## Left to the builder

Exact field names, how Up next is read from the context (`Following`), which Home rows are reused and how, styling within
the mockups, relative-date thresholds (sensible YouTube-like buckets).
