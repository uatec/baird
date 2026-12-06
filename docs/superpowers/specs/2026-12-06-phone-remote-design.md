# Phone remote — design

2026-12-06 · status: decisions agreed with the owner; awaiting sign-off of this write-up

## Why

Two everyday problems with the physical remote:

1. **It gets lost.** Then nothing can drive Baird.
2. **Typing is slow.** Search waits 2 s after each key because remote typing is slow; entering a title with the remote is painful.

A phone that's always in your pocket fixes both: it has to do *everything* the remote does (lost-remote case), and it
has a real keyboard (typing case). A scrub bar comes along because the phone can show where you are in what's playing.

## Goals

- A phone web page that drives Baird: touchpad (swipe = arrows, tap = OK, hold = hold-OK), Back, Play/Pause, Home,
  Guide, volume −/+ and mute, a live scrub bar, and a keyboard that types straight into Baird's search.
- Works on the home Wi-Fi **and away from home over Tailscale**, same page, same address.
- Only phones paired through Settings › Connect a phone can use it.
- Opens like an app from the phone's home screen, so it's there when the remote is lost.

## Non-goals

- Native app or iPhone Shortcut (signing dead end — see the Play on Baird history).
- Mirroring the TV picture or the UI on the phone.
- Pointer/mouse control of the TV.
- "Who's in control" arbitration between phones — last command wins.
- Pairing a phone without the remote.
- HTTPS / stronger auth than today's paired token.
- Android-specific features (it should work in any modern mobile browser, but iPhone Safari is the target).

## Anti-goals (failure even if it "works")

- Laggy controls: a swipe or tap that takes a noticeable time to land on the TV, or that lands twice.
- The phone and TV disagreeing about what's playing / paused / where the playhead is.
- Anyone on the network (or the tailnet) who hasn't paired being able to drive the TV.
- Hurting playback (dropped frames) on the Pi while the remote is connected.

## Constraints and what exists

- **Phone server**: `Baird/Services/Cast/CastServer.cs` — `HttpListener` on `http://+:8099/` (all interfaces, so the
  Tailscale interface too). Routes in `CastApi.HandleAsync`. Phones are addressed as `/phone/<token>`; tokens issued
  and checked by `PhonePairings` (`Issue`, `Accept`, persisted in `~/.baird/phones.json`). The QR's base URL is
  `http://<hostname>:8099` (`CastServer.BaseUrl`), which MagicDNS resolves over Tailscale.
- **Key injection**: `SyntheticKeyInput.Raise(top, key, down)` raises a key the way a real keyboard does; the CEC TV
  remote already uses it (`NewShellView.cs` ~line 527, `CecRemoteControl`). Keys map to actions in
  `NewUi/Core/InputMap.cs`; hold-OK is detected from OK down/up timing (`InputMap` hold detector).
- **Playback state**: `NewUi/Playback/PlaybackController` — `Current` (kind `live`/`vod`, title), `Position`,
  `Duration`, `IsPaused`, `EffectiveBehindLive`, `SeekRelative`, `TogglePause`, and a `Changed` event. Every engine
  (mpv, Netflix, ITVX, C4, Disney) sits behind it, so position/seek work uniformly.
- **Live timeshift scale**: `PlaybackOverlays.LiveScale(behind, programme, now)` — the TV's own info bar range for
  live (left edge = programme start, at least 10 min back; right edge = live).
- **Search with text**: voice search already does "go to Search, set the query": `_shell.ShowPlace(Place.Search)` then
  `SearchScreen.SetQuery(text)` (`NewShellView.cs` ~line 433).
- **Volume**: `ICecService.VolumeUpAsync/VolumeDownAsync/MuteAsync` (sent as User Control to the Panasonic).
- The new UI (`NewShellView`) is the only UI; no need to support the classic UI.

## Approaches considered

1. **REST endpoints per button** on the existing phone server. Cheapest, but no live state for a scrub bar, held-key
   repeat is clumsy, and it would be thrown away once a live connection exists.
2. **One WebSocket per phone on the existing phone server** — *chosen by the owner*. Commands go up, playback state comes
   down; same server, same pairing, same address, nothing new to install on the Pi. Enables a real scrub bar.
3. **Shortcut / native app** — ruled out (signing).

## Design (decided with the owner)

### Layout — "C · Touchpad" (picked from three mockups)

```
┌───────────────────────────┐
│ Gavin & Stacey            │  title + subtitle (live: channel · programme)
│ S2 E4 · BBC iPlayer       │
│ ━━━━━━━━●──────────────── │  scrub bar: drag the knob
│ 21:14            −34:02   │
│ ┌───────────────────[123]┐│  [123] toggles touchpad ⇄ 0–9 pad
│ │   swipe = arrows      │ │
│ │   tap   = OK          │ │
│ │   hold  = actions     │ │
│ └───────────────────────┘ │
│  Back   ⏯   Home   Guide  │
│  Vol−   Mute   Vol+       │
│  Ch−    Ch+    ⏻          │
│ [ Type…               ⌨︎ ] │
└───────────────────────────┘
```

### Behaviour

- **Touchpad**: a swipe sends one arrow step in its dominant direction. Keeping the finger down after a swipe repeats
  that arrow (like holding the key). Tap = OK. Hold = hold-OK (actions panel). Same key path as the physical remote.
- **Digit mode**: a toggle in the touchpad's corner swaps the touchpad for a 0–9 pad; everything else stays. Digits
  are the remote's digit keys (`UiAction.Digit0..9`: channel-number entry, code boxes…), not text. The page always
  opens in touchpad mode.
- **Scrub bar**: scrubbing is done by dragging the bar, **not** by sideways drags on the touchpad (left/right already
  mean things during playback). Drag shows the target time live on the phone; release seeks there.
  VOD: 0 → duration. Live: the same range as the TV's info bar (`LiveScale`), can't pass live. Hidden when nothing plays.
- **Keyboard — drives input, not state**: the phone sends what's typed as *text* (characters, and backspace as delete)
  into the TV's focused text field, as a USB keyboard does on Search (`Shell.TypeText`). Not raw key codes: outside a
  text field letters are shortcuts (H = Home, G = Guide, Space = pause). If no text field has focus, the first
  character jumps to Search, then typing continues there. The phone's field is input-only (the TV is the display):
  autocorrect / autocapitalise / predictive text off (word replacements can't be replayed as keystrokes); Return = OK.
- **Volume −/+, Mute**: via CEC to the TV.
- **Ch−/Ch+**: the remote's channel keys (`UiAction.PageUp/PageDown`).
- **Power ⏻**: TV off → power on *and* make Baird the active input (`PowerOnAsync` + `ChangeInputToThisDeviceAsync`);
  TV on → off.
- **Live state**: title, position/duration (or behind-live), paused — pushed to every connected phone.
- **Several phones**: any number may connect; last command wins; all see the same state.
- **Reach**: `http://baird:8099/phone/<token>/remote` on Wi-Fi and over Tailscale (MagicDNS). One WebSocket per phone.
- **Pairing & security**: only paired tokens (checked on connect). Phones are set up ahead of time (scan the QR in
  Settings › Connect a phone, save the remote to the home screen); no pairing without the remote. Plain HTTP as today;
  "Forget phones" immediately closes open remote connections.
- **Getting to it**: the setup page opened from the Connect-a-phone QR gets a "Remote" link; the remote page is
  home-screen-installable (web app manifest + icon) so it opens full-screen.
- **Play on Baird** (`POST /phone/<token>`, used by the Shortcut) stays exactly as it is.

## Left to the builder

- WebSocket message shapes (JSON), state push cadence (owner heard "about once a second"; push on `Changed` plus a
  1 s tick while playing is fine), and reconnect behaviour on the phone (auto-reconnect, show "Reconnecting…").
- How key events are injected: through `SyntheticKeyInput` (same as CEC) vs straight into the UI's action dispatcher.
  Whatever keeps hold-OK and key-repeat behaving exactly like the physical remote.
- Swipe thresholds, repeat rate, hold timing.
- Absolute seek: `PlaybackController` only has `SeekRelative`; compute the delta or add a `SeekTo`.
- Tests in `Baird.Tests` for the API routing, token checks, message parsing and the state snapshot.
