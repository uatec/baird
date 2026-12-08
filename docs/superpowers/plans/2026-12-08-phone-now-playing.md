# Phone Now Playing, YouTube Dates, Playlist Chips Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** After Play the phone lands on a Now playing page with source-appropriate controls and things to watch next; YouTube videos show relative posted dates (TV and phone); phone playlist chips load on demand.

**Architecture:** YouTube dates come from yt-dlp's approximate dates into `MediaItemData.Published` and are rendered relative by one shared formatter used by `ShowData` episode labels (so TV and phone both get them). The phone's pushed `RemoteState` gains a `NowPlaying` block (small, changes rarely, pushed on change); the heavier lists are a `nowplaying` request answered by `PhoneApp` from data Baird already holds. New remote commands cover subtitles, audio, start over, stop and jump-to-live.

**Tech Stack:** .NET 9, Avalonia, xUnit; vanilla JS in `Baird/Resources/phone-app.js`/`.css`.

**Spec:** `docs/superpowers/specs/2026-12-08-phone-now-playing-design.md`

## Global Constraints

- Phone browsing never changes the TV; only buttons/plays do. No `ctx.Toast`/`Nav` from phone paths except the play path that already navigates.
- A control appears on the phone only when the TV offers it for the current playback (same source of truth as the TV's info bar / hold-OK menu); otherwise hidden.
- Relative YouTube dates only ("Today", "Yesterday", "N days ago", "N weeks ago", "N months ago", "N years ago"); never an exact date; computed at display time from the stored date.
- Phone requests never trigger Home row fetches or yt-dlp work for Continue watching / Watchlist — read what's already held; missing → row omitted.
- Never send stream URLs / item ids / provider URLs to the phone (opaque refs only).
- Commit trailer: `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.

## Review Focus

1. **YouTube video with no date** (old yt-dlp, a playlist entry without one) → label keeps the title without a number and no date, never "0 days ago" / crash. → Task 1 `No_date_means_no_age`.
2. **Phone opens Now playing while nothing plays** → "Nothing playing" plus whatever rows exist; no exceptions. → Task 3 `Nothing_playing_answers_rows_only`.
3. **Playing item changes under the page** (TV autoplays next episode) → the page re-asks for lists when `nowPlaying.ref` changes; no stale Up next. → Task 5 harness check.
4. **Browser-engine playback** (Netflix/ITVX/C4/Disney) → only the controls the TV offers for it appear (e.g. no Audio when `CycleAudio` returns null). → Task 3 `Capabilities_follow_the_source`.
5. **Chip tapped twice / for a season already listed** → one listing at most; already-listed → immediate re-send. → Task 2 `Season_request_is_idempotent`.

---

### Task 1: YouTube posted dates (TV and phone)

**Files:** Modify `Baird/Models/MediaItemData.cs` (add `public DateTimeOffset? Published { get; init; }`), `Baird/Services/YouTubeService.cs` (listing args add `--extractor-args youtubetab:approximate_date`; `ParseVideo` reads `timestamp` (Unix s) else `upload_date` (yyyyMMdd)), `Baird/NewUi/Adapters/ShowData.cs` (YouTube episodes: label without the `N. ` prefix; sublabel leads with the age), anything that persists episodes (`ShowStore`/`StoredEpisode`, `MediaDataCache`) so the date survives being kept. Create `Baird/NewUi/Model/RelativeAge.cs`.
**Interfaces:** `public static string? RelativeAge.Of(DateTimeOffset? published, DateTimeOffset now)` → "Today" (< 1 day, same or future), "Yesterday", "N days ago" (2–6), "1 week ago"/"N weeks ago" (7–29 days), "1 month ago"/"N months ago" (30–364 days, months = days/30), "1 year ago"/"N years ago" (days/365); null when `published` is null.
- [ ] Failing tests: `RelativeAgeTests` (each bucket boundary incl. 0, 1, 6, 7, 29, 30, 364, 365 days, future → "Today", null → null); `YouTubeServiceTests.ParseVideo_reads_timestamp_then_upload_date`; ShowData: `YouTube_episode_labels_carry_age_not_number` (label "My two worst fears, in one place.", sublabel starts "1 day ago · "), `No_date_means_no_age`, `Other_services_keep_numbers`; a store round-trip keeps `Published`.
- [ ] Run → fail; implement; full suite; format; commit `YouTube videos show when they were posted instead of a number`.

### Task 2: Playlist chips load on demand (phone)

**Files:** `Baird/Services/Remote/RemoteProtocol.cs` (`SeasonRequest(int Id, string Ref, int Number)` ← `{"t":"season","id":n,"ref":"…","number":n}`; routed as a request), `Baird/NewUi/Remote/PhoneApp.cs` + `PhoneAppJson.cs` (`PhoneSeason` gains `Pending` → JSON `"pending":bool`; on `SeasonRequest`: `ShowData.EnsureSeasonListedAsync(title, number)` then re-send the show page for that ref with the request's id), `Baird/Resources/phone-app.js` (tapping a chip whose season is `pending` sends `season`, shows "Loading…", renders the re-sent page keeping the selected chip and scroll).
- [ ] Tests: `Season_request_lists_then_resends_the_page`, `Season_request_is_idempotent`, `Unknown_ref_is_out_of_date`; protocol parse test; harness check (pending chip → request → filled).
- [ ] Commit `Phone: a playlist that isn't listed yet loads when you tap it`.

### Task 3: Now playing data and commands (headless)

**Files:** `Baird/Services/Remote/RemoteProtocol.cs`, `Baird/NewUi/Remote/PhoneRemote.cs`, `Baird/NewUi/Remote/PhoneApp.cs`, `PhoneAppJson.cs`; tests in the matching test files.
**Interfaces:**
- `public sealed record NowPlayingInfo(string Kind /*"vod"|"live"|"youtube"*/, string? Ref, string? Subtitle, string? EndsAt /*"HH:mm"*/, bool? SubtitlesOn /*null = not offered*/, string? Audio /*label or null = not offered*/, bool CanStartOver, bool CanJumpToLive, string? Channel)`; `RemoteState(..., InputEcho? Input = null, NowPlayingInfo? NowPlaying = null)` serialised as `"nowPlaying": null | {…}`. Pushed with the existing state (it's small).
- New commands (parsed into `RemoteCommand`s handled by `PhoneRemote` on the UI thread, each through the same TV-lifecycle gate as text/seek): `{"t":"subtitles"}`, `{"t":"audio"}` (replies via a `done`-style `{"t":"toast","message":…}` when the TV would toast, e.g. one track), `{"t":"startover"}`, `{"t":"stop"}`, `{"t":"live"}` (jump to live = `SeekBehindLive(0)`).
- `NowPlayingRequest(int Id)` ← `{"t":"nowplaying","id":n}` → `{"t":"nowplaying","id":n,"upNext":Item|null,"moreFrom":{"title","items":[Item]}|null,"nextOnChannel":[{"time","title"}],"onNowElsewhere":[Item],"continueWatching":[Item],"watchlist":[Item]}` (Item = the existing search item shape with refs; tapping uses existing `play`/`show`).
- `PlayRequest` replies gain `"started": ref|null` (the ref of what was started) so the phone can show "Starting …" until `nowPlaying.ref` matches.
- Data comes through a new `INowPlayingSource` (implemented in Task 4) — `PhoneApp` stays Avalonia-free: `HomeCard? Current`, `IReadOnlyList<HomeCard> Following`, `ShowDetails? CurrentShow` (for More from; YouTube: channel's newest), `IReadOnlyList<Programme> NextOnChannel`, `IReadOnlyList<(Channel, Programme)> OnNowElsewhere(int max)`, `IReadOnlyList<HomeCard>? HeldUpNext`, `IReadOnlyList<HomeCard>? HeldWatchlist`, plus capability getters used to build `NowPlayingInfo`.
- [ ] Tests: serialisation; `Nothing_playing_answers_rows_only`; `Capabilities_follow_the_source` (no Audio when the source can't cycle; no Start over on live; Jump to live only when behind live); `Up_next_is_the_following_episode`; `More_from_YouTube_is_the_channel_newest`; `Rows_are_read_not_fetched` (fake source counting fetches = 0); `Play_reply_names_what_started`; command parse + `PhoneRemote` dispatch tests (gate respected).
- [ ] Commit `Phone: now-playing information, lists and controls`.

### Task 4: Wire it into Baird

**Files:** `Baird/NewUi/Remote/ShellNowPlaying.cs` (implements `INowPlayingSource` over `NewUiContext`: `Playback`, `NowPlaying`, `Following`, `Programme`, EPG, `Shows`, Home's held rows, `CycleAudio`), `Baird/NewUi/NewShellView.cs` (pass it to `PhoneApp`/`PhoneRemote`; subtitles → `Playback.ToggleSubtitles`, audio → `ctx.CycleAudio`, start over → `Playback.StartOver`, stop → the TV's own Stop path, live → `Playback.SeekBehindLive(TimeSpan.Zero)`); if Home doesn't keep its last rows in memory, add a read-only "last loaded" snapshot to `HomeData` (no new fetches). Capability rules mirror `InfoBar.Buttons` / `ItemActions` for the current playback.
- [ ] Tests: `ShellNowPlayingTests` with a real context (as `ShellPhonePlayerTests` does): reads on the UI thread or thread-safe snapshots; stop matches the TV's Stop; jump to live clears behind-live.
- [ ] Commit `Phone now playing wired into Baird`.

### Task 5: The phone's Now playing page

**Files:** `Baird/Resources/phone-app.js`, `phone-app.css`, `phone-remote.html` (markup containers); `Baird.Tests/Services/CastTests.cs` page assertions.
- Look: approved mockup `.superpowers/brainstorm/1961600-1796730089/content/now-playing.html` (three page variants + strip), **without** the optional extras and **without** the live "Remind" button.
- After a phone play/watch: open Now playing with "Starting <title>…" until `state.nowPlaying.ref === started`, then render. Swipe right / ‹ returns to where you came from (history entry, like show pages).
- Strip above the tabs on every other page/tab when `nowPlaying` is set: title, "on the TV", progress line from `bar.fraction`, ❚❚/▶ (sends `playpause` key) — tap elsewhere opens the page.
- Page sends `nowplaying` on open and whenever `nowPlaying.ref` changes; renders only controls present in `nowPlaying` (hidden otherwise); scrub bar reuses the Remote tab's scrub logic; Vol/Mute/⏻/Ch± send the existing keys; toasts from `{"t":"toast"}`.
- [ ] Harness (Playwright, iPhone profile, mocked socket): play → Starting → page; nowPlaying.ref change → re-request; strip appears on Search and Remote; controls hidden per capability; YouTube relative date in subtitle; live variant shows Jump to live, Ch±, Next on, On now elsewhere; swipe back. CastTests: page contains `id="now-playing"` and `id="np-strip"`.
- [ ] Commit `Phone: Now playing page and strip`.

### Task 6: On the Pi

- [ ] Merge to main and release; the Pi auto-updates when idle (ask the owner before forcing an update).
- [ ] Probe via the phone protocol: play a YouTube video and a series episode → `play` reply `started`, state `nowPlaying` populated, `nowplaying` lists present; Tom Scott rows show relative dates; tap a pending playlist → filled.
