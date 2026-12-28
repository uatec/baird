# Radio stations, and listening on the Sonos

Date: 2026-12-08, revised 2026-12-09 after a spike on the Pi. Status: approved by the owner 2026-12-09.

## Why

The living room has a Sonos One SL (room name "Living Room"). It sounds better than the TV's speakers, and the Sonos app is poor, so the
owner wants Baird to be the way radio gets chosen and played. Two steps, in order:

1. **Radio stations in Baird**, from an internet directory, UK stations first.
2. **A switch to send a station's sound to the Sonos** instead of the TV, offered **only for audio-only streams**.
   TV and films always stay on the TV (Sonos over the network lags by seconds, so lip-sync is impossible).

Owner's framing: a radio station is "just like live TV". It uses the same Continue watching and Watchlist behaviour
as a channel; nothing radio-specific on Home.

## What exists today

- Freesat radio already plays: TvHeadend channels (`TvHeadendService`, `MediaType.Channel`, `IsLive`) go through mpv;
  `MpvPlayer.DetectAudioOnly` sets `IsAudioOnly`, and `RadioCard` (`NewUi/Screens/RadioCard.cs`) fills the screen with
  the logo, channel name and what's on.
- Channels already appear in Continue watching as channel tiles (`HomeData.ChannelCardAsync`,
  `DataService.GetContinueWatchingAsync` keeps live/channel entries). The agreed-but-unbuilt live-TV rule
  (2026-12-07: a non-episodic channel stays a channel tile showing what's on now) is consistent with stations.
- **Channels cannot go on the watchlist**: `CardActions.For` returns early for `CardKind.Channel` with only Watch now /
  Open "…" / This channel's schedule. The watchlist itself is a set of ids (`JsonWatchlistService`).
- Search fans out over `IMediaProvider`s (`LegacyServices`: Tvh, Jellyfin, iPlayer, YouTube) via `CatalogueSearch`.
- Volume/mute keys go to the TV over CEC (`TvLifecycle`), never mapped in `InputMap`.

## Goals

**Step 1 — Radio**
- A new **internet radio source** backed by radio-browser.info, searchable from Search (TV and phone app, since the
  phone uses the same search). UK stations rank first (GB country code, then by popularity); others follow.
- **One tile per station.** When an internet station is the same as a Freesat radio channel (matched by name), only
  the Freesat channel is shown; it plays from Freesat on the TV (no broadband dependency). (The Sonos plays Freesat
  stations through TvHeadend, so the twin is never needed.)
- Stations behave like channels: OK plays live; they appear in **Continue watching** as a channel tile with the Live
  pill; long-press offers **Add to / Remove from watchlist**, and watchlisted stations show in the Watchlist row.
- **Channels (TV and Freesat radio) also get Add to watchlist** (my call: same code path, costs nothing, keeps
  "just like live TV" true).
- While an internet station plays, the existing `RadioCard` shows. With no guide data, its title line shows the
  stream's **now-playing song** (ICY `StreamTitle` via mpv metadata) when the station sends one, otherwise the
  station name.

**Step 2 — Sonos**
- When an audio-only stream is playing, the playback menu offers **"Listen on Living Room"** (the speaker's room name
  from the Sonos), and **"Listen on the TV"** when on the Sonos.
- Baird controls the Sonos directly over the home network. The Sonos fetches the stream itself; Baird's mpv stops.
  - **Freesat stations:** the Sonos pulls from **TvHeadend**, which converts the satellite audio (MPEG-TS/MP2) to AAC
    through a dedicated stream profile (owner's choice, proven on the Pi 2026-12-09, see Spike results).
  - **Internet-only stations:** the Sonos plays the station's own stream URL.
- **The Sonos keeps playing until the viewer stops it** (owner, 2026-12-09): leaving the player for Home or a menu,
  the TV going to standby, the idle "Still watching?" prompt and the screensaver do not pause or stop it. Home shows a
  way back to what's playing (a Now playing tile). Play/pause pauses the Sonos and does **not** wake the TV.
- While on the Sonos: the TV shows the `RadioCard` with a line "Playing on Living Room"; the remote's **volume/mute
  keys control the Sonos**, not the TV.
- **The output stays on the Sonos across station changes** (owner, 2026-12-09): channel up/down, a station from
  Search, Continue watching or Watchlist all go to the Sonos. Anything with a picture, or a stream the Sonos can't
  play, goes to the TV instead, with a brief "Playing on the TV" notice; the output then is the TV until chosen again.

## Screens (agreed with the owner 2026-12-09, from mockups)

- **Radio screen (`RadioCard`):** a quiet hint at the bottom left, `[Hold OK] Listen on Living Room` (a key-cap
  outline plus text, Text2 colour), when the Sonos option is available; while on the Sonos it reads
  `[Hold OK] Listen on the TV`, and a pill under the channel line says `● Playing on Living Room` (green dot, Pill
  background). Hold OK opens the existing actions panel, whose first item is the switch. (Option A; the owner
  rejected an OK-opens-a-button-bar variant.)
- **Search:** radio stations are **mixed into the Channels row** with TV channels, ordered by match. A station's card
  has a grey `Radio` pill (Pill colour) where TV channels have the red `● Live` pill; its sub-line is
  `Radio · <country>` (e.g. `Radio · UK`, `Radio · Germany`). A station with no logo shows its name on a colour
  (as `RadioCard` already does for channels without logos).
- **Home:** a station tile in Continue watching / Watchlist has the grey `Radio` pill and the sub-line `Radio`
  (option A). The Now playing tile, while the Sonos plays, carries a small dark badge bottom-left: green dot +
  `Living Room`.
- **Fallback notice:** the existing toast, text `Playing on the TV`.
- **Phone app (my call, proposed to the owner, not mocked):** the Now playing page gets a `Listen on Living Room` /
  `Listen on the TV` button when the TV's actions panel would offer it; the phone's volume buttons already become
  the remote's volume keys, so they follow the Sonos automatically.

## Next, separately (owner 2026-12-09)

Search reorder, to start once this is deploying: fixed sections, same on TV and phone, empty ones hidden, no
"Top result" — **Live** (TV + radio) · **On demand** · **On TV** (guide listings) · **YouTube** (own row, last).
Its own design note and branch work; not part of this plan.

## Non-goals

- TV, films, YouTube, or any stream with a picture on the Sonos.
- A "Radio" row or page on Home, genre browsing, podcasts, Spotify, music libraries, Sonos grouping/multi-room.
- Following what someone starts from the Sonos app (Baird only reflects what Baird started).

## Anti-goals

- Search getting slower or failing because radio-browser is slow or down: the radio source is just another provider
  and its failure must not affect others' results.
- Duplicate tiles for the same station.
- The Sonos option appearing for something with a picture, or for a station it can't play.
- Volume keys silently doing nothing (e.g. Sonos unreachable): fall back to the TV over CEC.

## Approaches considered

- **A. Internet radio source + Baird controls the Sonos itself (chosen, with B's idea done by TvHeadend).** radio-browser.info for stations; Freesat
  matched by name; the Sonos is driven locally with UPnP/SOAP on port 1400 (AVTransport, RenderingControl), playing the
  twin's stream URL. Light on the Pi; as first drawn, Freesat-only stations couldn't go to the Sonos.
- **B. As A, but Baird re-streams the audio to the Sonos** (transcode whatever plays, Freesat included, and serve it
  over HTTP). Every audio-only station works, but ties up the tuner, costs CPU, adds delay and a failure point.
  The owner wanted Freesat-only stations covered and asked "why not use TvHeadend?": TvHeadend's own transcoder does
  the conversion instead of Baird, the Sonos pulls from TvHeadend directly, and Baird stays out of the audio path (the
  radio survives a Baird restart or update). Spiked and working, so **every Freesat station goes to the Sonos via
  TvHeadend**, which also removes the risk of BBC internet streams (HLS) not playing on the Sonos.
- **C. A hand-picked list of ~50 UK stations.** Reliable URLs, but search only finds what's listed and URLs need
  upkeep. Rejected.
- A separate Sonos service (node-sonos-http-api) alongside Baird was dropped: another process to run on the Pi.

The owner picked A.

## Design

### Radio source (`RadioBrowserService : IMediaProvider`)
- Talks to radio-browser's JSON API (discover a mirror via `all.api.radio-browser.info`, generic User-Agent, no personal
  details). Search: `stations/search` with `name=<q>`, `hidebroken=true`, `order=clickcount&reverse=true`; GB first
  (`countrycode=GB`), then a worldwide query to fill, de-duplicated by station uuid.
- Each station becomes `MediaItemData` with `Type = Channel`, `IsLive = true`, `Source = "Radio"`, `Id = "radio:<stationuuid>"`,
  `StreamUrl = url_resolved`, `ImageUrl = favicon` (may be empty; the card falls back to the name).
- `GetItemAsync("radio:<uuid>")` looks the station up by uuid (`stations/byuuid`) so Continue watching and Watchlist
  can rebuild a tile from the id alone; cached in `MediaDataCache` like other providers so Home doesn't wait on the
  network.
- `GetListingAsync` returns nothing (no browse).

### One tile per station
- A name normaliser (lower-case; strip "BBC", punctuation, "radio", "FM", "UK", "HD"... exact rules are the builder's,
  tested against the Pi's real TvHeadend channel list) compares internet stations with TvHeadend channel names.
- In search results, an internet station that matches a TvHeadend radio channel is dropped; the TvHeadend channel stays.
  TvHeadend's own search is a substring of its short names, so "radio 4" finds no TvHeadend hit: an internet station
  matching a known, numbered radio channel is shown **as that Freesat channel** (once). A TV channel never swallows a
  station.
- Matching is only for search de-duplication; the Sonos never needs a Freesat station's internet twin. TvHeadend's
  names are abbreviated ("UK - BBC R4", "UK - BBC R4 Ex", "UK - Classic FM"), so the normaliser must strip the "UK - "
  prefix and expand "R1".."R6"/"R4 Ex"/"R5L" style abbreviations.

### Watchlist for channels
- `CardActions.For` adds the Watchlist action for `CardKind.Channel` when `inWatchlist` is known. Watchlist row builds
  channel tiles the way Continue watching does (`ChannelCardAsync`), for both TvHeadend and `radio:` ids.

### Sonos (`SonosSpeaker`, `SonosDiscovery`, `SonosFinder`)
- `ISonosSpeaker`/`SonosSpeaker` drives one speaker; `SonosDiscovery` finds it; `SonosFinder` (in the shell) keeps
  looking in the background until it's found. All speaker commands go through one ordered queue in `PlaybackController`.
- Finds speakers with SSDP (`urn:schemas-upnp-org:device:ZonePlayer:1`); `config.ini` may set the speaker's address to
  skip discovery. Reads the room name for the menu label.
- Play: `SetAVTransportURI` with `x-rincon-mp3radio://<host:port/path>` and DIDL-Lite metadata (title = station name,
  class `object.item.audioItem.audioBroadcast`), then `Play`. Pause/stop via AVTransport; volume/mute via RenderingControl.
- Freesat URL for the Sonos: `http://<Pi LAN IP>:9981/stream/channel/<channel uuid>?profile=baird-radio-aac`, no
  credentials (see TvHeadend setup). The Pi's LAN IP is the source address of a socket to the speaker, not localhost.
- **The output is a sticky mode on `PlaybackController`** (TV / Sonos), not per play. With output Sonos, every play
  entry point (zapping, search, Home tiles, phone remote) asks: is it audio-only and Sonos-playable? Yes → Sonos; no →
  TV + notice + output resets to TV. Audio-only is known before playing for radio (radio-browser stations;
  TvHeadend radio channels by service type / channel tag), not only after mpv loads, since mpv isn't running.
- Switching to Sonos stops mpv and keeps `Current` (so `RadioCard`, Continue watching and history behave as if it's
  playing); `IsAudioOnly` must survive mpv stopping. Switching back starts mpv on the same stream.
- `Park`/`Release`, standby-pause, the idle prompt, the screensaver and key-wakes-TV get an exception while the output
  is Sonos (see Goals).
- `TvLifecycle` routes volume/mute to the Sonos through `PlaybackController` (as `ISonosVolume`, so they queue behind
  plays and stops) while the output is Sonos, falling back to CEC if the call fails.
- Baird notices the Sonos stopped or was taken over (someone pressed stop on the speaker, or used the Sonos app) and
  clears its Now playing / output state; polling transport state every few seconds is fine. A poll that says STOPPED
  while Baird has it paused is ignored (a Sonos may report a paused stream as stopped), as is a poll answered across a
  play/pause press. On "stopped elsewhere" the TV shows "Living Room stopped" and goes back to where the viewer started;
  a speaker that stopped answering is also told to stop (best effort).

### TvHeadend setup (`configure_pi.sh`)
Owned by provisioning so a reinstall keeps it; idempotent:
- Codec profile: AAC, **profile LC** (`"profile": 1`), 48 kHz stereo. The Sonos plays AAC-LC; it accepted but played
  **silence** for TvHeadend's default AAC "Main". Use a dedicated codec profile (e.g. `baird-aac-lc`) rather than
  changing the built-in `webtv-aac`, which the spike did.
- Stream profile `baird-radio-aac`: class `profile-transcode`, container 10 (raw audio stream), video disabled,
  audio = the LC codec profile. Output is `audio/aac` (ADTS), ~190 kbps.
- The profile must be **allowed by the access rules**: the `*` entry restricts profiles to `pass`, and TvHeadend
  silently falls back to pass-through for a disallowed profile. Add the new profile to that entry (what the spike did),
  or better, a dedicated anonymous entry limited to the speaker's address, streaming only, this profile only.
- This TvHeadend build has no `api/profile/create` and `api/codec_profile/create` returned 400, so provisioning writes
  the JSON files under `/var/lib/tvheadend/{codec,profile}` with TvHeadend **stopped**, then starts it.
- **Hazard:** a stream profile whose codec profile doesn't exist **crashes TvHeadend** (abort) when a stream uses it.
  Write the codec profile before the stream profile, and check both load after start.

## Spike results (on the Pi, 2026-12-09)

- SSDP discovery from the Pi finds the speaker: "Living Room", Sonos One SL, 192.168.50.148, S2 software 98.1.
- Freesat radio from TvHeadend is MPEG-TS with MP2 audio (BBC R4: 192 kbps); the Sonos can't play that.
- With the profile above, TvHeadend outputs AAC; the Sonos fetched it (`x-rincon-mp3radio://…`), started in ~4 s, and
  the owner heard Radio 4 from the Sonos once the codec was AAC-LC (AAC Main: "PLAYING" but silent).
- The Sonos opens two HTTP connections in quick succession when starting (TvHeadend shows two subscriptions); harmless.
- The `*` access entry allows anonymous streaming (and admin) from anywhere on the LAN, so the Sonos needs no
  password. That entry predates this work and is broader than this feature needs.

## Remaining risks

1. How well radio-browser's UK entries cover the stations the household listens to, and how many URLs are dead.
2. Internet stations' formats on the Sonos (HLS-only stations may not play); such a station counts as not
   Sonos-playable and goes to the TV.
3. While the Sonos plays a Freesat station the single satellite tuner is in use, so live TV on another mux can't play
   at the same time; with one-thing-at-a-time playback this only matters if TV is started on the TV while the Sonos
   plays (it then switches output to the TV, per Goals).

## Left to the builder

- Name-matching rules, cache durations, how many results per query, mirror fallback.
- Exact menu placement in the playback overlay, and how the "Playing on Living Room" line looks on `RadioCard`.
- Whether the anonymous TvHeadend access is the existing `*` entry or a new speaker-only entry (prefer the latter).

## Revision 2026-12-10 — connecting, pause as mute, a screen that moves (owner, after testing v0.0.355)

Owner's feedback: switching shows "Playing on Sonos" at once but the sound stops while the Sonos sorts itself out;
Pause is instant but Play lags (Sonos's native pause drops a live radio stream, so Play reconnects and buffers); on the
Sonos the TV looks frozen.

- **Connecting.** After the speaker accepts Play, the output is "connecting" until the speaker reports PLAYING (poll
  GetTransportInfo about every 500 ms, give up after 20 s → back to the TV with "Sonos isn't answering"). While
  connecting: the pill reads **"Connecting to Sonos…"** with a gentle pulse, and **the TV keeps playing the station**
  (mpv is stopped only once the Sonos is PLAYING — no silent gap; a second or two of overlap is accepted). Same state
  when a station change on the Sonos is tuning.
- **Pause on the Sonos = mute.** Pause sets the speaker's mute (stream keeps running); Play clears it — instant. This
  "pause mute" is tracked separately from the viewer's own mute key: neither undoes the other (resume only unmutes if
  Baird's pause muted it and the viewer hadn't muted). After **10 minutes paused** Baird stops the speaker for real
  (frees the tuner and broadband); Play then reconnects with the Connecting state. The poll treats a muted, playing
  speaker as paused (no "stopped elsewhere").
- **A screen that moves.** `RadioCard` shows an **animated equaliser** (three bars) beside the channel line whenever
  radio plays, on the TV or the Sonos; the bars stop when paused; while connecting the pill pulses instead. The station
  logo **drifts slowly** (a few tens of pixels over minutes, eased, looping) so a still screen never looks hung and
  doesn't burn in. Animations respect `Shell.Motion.Lite` (reduce to the equaliser only).
