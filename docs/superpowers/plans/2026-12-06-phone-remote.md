# Phone Remote Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A paired phone drives Baird from a web page (touchpad, digit pad, buttons, scrub bar, keyboard) over one WebSocket per phone, on Wi-Fi and Tailscale.

**Architecture:** The existing phone server (`CastServer`, port 8099) gains `/phone/<token>/remote` (page, manifest, icon) and `/phone/<token>/remote/ws` (WebSocket). A `RemoteHub` owns the sockets: it parses phone messages into `RemoteCommand`s and broadcasts a `RemoteState` JSON. A UI-side `PhoneRemote` turns commands into the same synthetic key presses the CEC TV remote uses (`SyntheticKeyInput`), text into `Shell.TypeText`, seeks into `PlaybackController`, and pushes state from a shared `ScrubBar` model (also used by the TV's own info bar).

**Tech Stack:** .NET 9, Avalonia, `System.Net.HttpListener` WebSockets, `System.Text.Json`, xUnit; vanilla HTML/JS page as an embedded resource.

**Spec:** `docs/superpowers/specs/2026-12-06-phone-remote-design.md`

## Global Constraints

- New UI only (`NewShellView`); no classic UI work.
- Same server, port and pairing as Play on Baird; `POST /phone/<token>` and `GET /phone/<token>` behave exactly as today.
- Plain HTTP; the token in the path is the only credential; it is checked when the socket connects.
- Phone keys reach Baird as synthetic Avalonia key down/up through `SyntheticKeyInput.Raise` (same path as CEC) — hold-OK, repeat, TV-first power/volume and screensaver wake must behave exactly as with the physical remote.
- Typed text is sent as text, never as key codes. Digits from the pad are keys (`D0..D9`), not text.
- Phone text field: `autocorrect="off" autocapitalize="off" autocomplete="off" spellcheck="false"`; Return = OK.
- Page always opens in touchpad mode. Scrubbing only via the bar.
- Any number of phones; last command wins; all receive the same state.
- No new NuGet packages.

## Review Focus

1. **A phone vanishes mid-press** (screen locks, Wi-Fi drops while a finger is down) — Baird must release every key that phone still holds, so nothing repeats forever and OK doesn't turn into a phantom hold. → Task 3 test `Keys_still_down_are_released_when_a_phone_disconnects`.
2. **Forgotten or never-paired phones** — a WebSocket with an unknown token is refused (no upgrade), and "Forget phones" closes sockets already open. → Task 3 tests `Unpaired_token_is_refused`, `Forget_all_closes_open_remotes`.
3. **Junk from the socket** (bad JSON, unknown key names, huge frames, binary frames) — ignored; the connection and Baird carry on. → Task 2 tests `Malformed_messages_parse_to_null` and Task 3 `Junk_frames_do_not_close_the_socket`.
4. **Nothing to scrub** (nothing playing, a VOD with unknown/zero duration, live with no programme info) — no NaN/∞ in JSON, bar hidden or sensible, seek ignored. → Task 1 tests `Unknown_duration_has_no_bar`, `Live_without_programme_uses_thirty_minutes`; Task 4 test `Seek_with_nothing_playing_does_nothing`.
5. **Typing letters that are shortcuts** (h, g, space) when the TV isn't on a text field — they must jump to Search and appear as text, not open Home/Guide/pause. → Task 4 test `Typed_h_goes_to_search_not_home`.

---

### Task 1: Shared scrub-bar model + absolute seeks

**Files:**
- Create: `Baird/NewUi/Playback/ScrubBar.cs`
- Modify: `Baird/NewUi/Playback/PlaybackController.cs` (add two methods after `SeekRelative`, ~line 289)
- Modify: `Baird/NewUi/Screens/PlaybackOverlays.cs:214-226` (the `InfoBar` class there: use `ScrubBar.Of` instead of its inline maths; move `InfoBar.LiveScale`/`LiveBar` into `ScrubBar.cs` and keep `InfoBar.LiveScale` as a one-line forward — `Baird.Tests/NewUi/WatchingTests.cs:381` uses it)
- Test: `Baird.Tests/NewUi/ScrubBarTests.cs`, add to `Baird.Tests/NewUi/PlaybackControllerTests.cs`

**Interfaces:**
- Produces:
  - `public readonly record struct ScrubBar(bool Live, double Fraction, TimeSpan Length, DateTimeOffset LeftEdge, string Left, string Mid, string Right)` in `Baird.NewUi.Playback`. VOD: `Length` = duration, `LeftEdge` unused (default). Live: `Length` = window, `LeftEdge` = clock time at the left end.
  - `public static ScrubBar? ScrubBar.Of(NowPlaying? now, TimeSpan position, TimeSpan duration, TimeSpan effectiveBehindLive, Programme? programme, DateTimeOffset nowClock)` — null when nothing plays or a VOD's duration ≤ 0.
  - `public static TimeSpan ScrubBar.BehindAt(ScrubBar bar, double fraction)` = `(1 - clamp(fraction)) * bar.Length` (live) and `public static TimeSpan ScrubBar.PositionAt(ScrubBar bar, double fraction)` = `clamp(fraction) * bar.Length` (VOD).
  - `PlaybackController.SeekTo(TimeSpan position)` → `SeekRelative(position - Position)` for VOD; no-op when `Current == null` or `Current.Kind == "live"`.
  - `PlaybackController.SeekBehindLive(TimeSpan behind)` → `SeekRelative(EffectiveBehindLive - behind)` when live; no-op otherwise. (Same semantics as pressing ◂/▸ the TV way.)
- Labels are exactly the TV bar's today: VOD `Left = Fmt(position)`, `Right = "−" + Fmt(duration − position)`, `Mid = $"Ends at {local(now + remaining):HH:mm}"`; live `Left = LeftEdge local HH:mm`, `Right = now local HH:mm`, `Mid = behind > 30 s ? $"{(int)behind.TotalMinutes} min behind live" : "Live"`.

- [ ] **Step 1: Write failing tests** in `ScrubBarTests`:
  - `Vod_fraction_and_labels`: position 10:00, duration 40:00 → `Fraction == 0.25`, `Left == "10:00"`, `Right == "−30:00"`, `Live == false`.
  - `Unknown_duration_has_no_bar`: VOD, duration 0 → `null`; `now == null` → `null`.
  - `Live_uses_programme_start`: programme started 20 min ago, behind 5 min → `Length == 20 min`, `Fraction == 0.75`, `Mid == "5 min behind live"`.
  - `Live_without_programme_uses_thirty_minutes`: no programme, behind 0 → `Length == 30 min`, `Fraction == 1`, `Mid == "Live"`.
  - `BehindAt_and_PositionAt_clamp`: live 30-min bar, `BehindAt(bar, 0.5) == 15 min`, `BehindAt(bar, -1) == 30 min`; VOD 40-min bar `PositionAt(bar, 2) == 40 min`.
  In `PlaybackControllerTests`:
  - `SeekTo_seeks_by_the_difference`: VOD at 100 s → `SeekTo(160 s)` → engine call `"rel 60"`.
  - `SeekBehindLive_moves_towards_live`: live, `SeekRelative(-300 s)` then `SeekBehindLive(60 s)` → `BehindLive == 60 s`; `SeekBehindLive(-10 s)` → `BehindLive == 0`.
- [ ] **Step 2: Run** `dotnet test Baird.Tests --filter "FullyQualifiedName~ScrubBar|FullyQualifiedName~PlaybackControllerTests"` — expect compile failure.
- [ ] **Step 3: Implement** `ScrubBar` and the two controller methods; switch `InfoBar` to `ScrubBar.Of(...)` with `_ctx.Now()` as the clock (it used `DateTime.Now` for "Ends at"; one clock now).
- [ ] **Step 4: Run** `dotnet test Baird.Tests` — all pass (existing overlay/playback tests guard the refactor).
- [ ] **Step 5: Commit** `git commit -m "Scrub bar model shared by the TV bar and the phone; absolute seeks"`

---

### Task 2: Remote protocol (messages up, state down)

**Files:**
- Create: `Baird/Services/Remote/RemoteProtocol.cs`
- Test: `Baird.Tests/Services/RemoteProtocolTests.cs`

**Interfaces:**
- Produces (namespace `Baird.Services.Remote`):
  - `public abstract record RemoteCommand;` with `KeyCommand(RemoteKey Key, bool Down)`, `TextCommand(string Text)`, `BackspaceCommand()`, `SeekCommand(double Fraction)`.
  - `public enum RemoteKey { Up, Down, Left, Right, Ok, Back, Home, Guide, PlayPause, ChannelUp, ChannelDown, VolumeUp, VolumeDown, Mute, Power, D0, D1, D2, D3, D4, D5, D6, D7, D8, D9 }`
  - `public static RemoteCommand? RemoteProtocol.Parse(string json)` — wire names: `{"t":"key","key":"up|down|left|right|ok|back|home|guide|playpause|chup|chdown|volup|voldown|mute|power|0..9","down":bool}`, `{"t":"text","text":"…"}` (max 200 chars, else null; control chars stripped), `{"t":"backspace"}`, `{"t":"seek","fraction":0..1}` (clamped; NaN → null).
  - `public sealed record RemoteState(string? Title, string? Subtitle, bool Paused, ScrubBar? Bar)`; `public static string RemoteProtocol.Serialize(RemoteState s)` → `{"t":"state","title":…,"subtitle":…,"paused":…,"bar":null | {"live":…,"fraction":…,"lengthS":…,"leftEdgeMs":…,"left":…,"mid":…,"right":…}}`. `leftEdgeMs` = Unix ms, `null` for VOD. Numbers must be finite.
- Consumes: `ScrubBar` (Task 1).

- [ ] **Step 1: Write failing tests**: `Parses_each_key_name` (Theory over every wire name → `RemoteKey`, `down` true/false), `Parses_text_backspace_seek`, `Malformed_messages_parse_to_null` (Theory: `""`, `"{"`, `"[]"`, `{"t":"key","key":"nuke","down":true}`, `{"t":"seek","fraction":"x"}`, text of 201 chars, `{"t":"zzz"}`), `Seek_fraction_is_clamped` (1.7 → 1), `Serialize_vod_state` (round-trips through `JsonDocument`: `bar.live == false`, `bar.leftEdgeMs` is null, `bar.fraction == 0.25`), `Serialize_nothing_playing` (`bar` is JSON null, title null).
- [ ] **Step 2: Run** `dotnet test Baird.Tests --filter FullyQualifiedName~RemoteProtocol` — fails.
- [ ] **Step 3: Implement** with `JsonDocument` / `Utf8JsonWriter` (as `CastApi` does).
- [ ] **Step 4: Run** the filter — passes.
- [ ] **Step 5: Commit** `git commit -m "Phone remote: wire protocol"`

---

### Task 3: WebSocket hub, routes and pairing on the phone server

**Files:**
- Create: `Baird/Services/Remote/RemoteHub.cs`
- Create: `Baird/Resources/phone-remote.html` (placeholder `<!doctype html><title>Baird remote</title>` — Task 5 fills it), `Baird/Resources/phone-remote-icon.png` (180×180: `magick -size 180x180 xc:'#0a0a0c' -fill '#f4f4f6' -font DejaVu-Sans-Bold -pointsize 120 -gravity center -annotate 0 B Baird/Resources/phone-remote-icon.png`)
- Modify: `Baird/Baird.csproj` (two `EmbeddedResource` lines next to the existing ones)
- Modify: `Baird/Services/Cast/CastApi.cs` (route split, page/manifest/icon, setup-page link)
- Modify: `Baird/Services/Cast/CastServer.cs` (`ServeAsync`: upgrade WebSocket requests before reading a body)
- Modify: `Baird/Services/Cast/PhonePairings.cs` (`public event Action? Forgotten;` raised by `ForgetAll` after saving)
- Test: `Baird.Tests/Services/RemoteHubTests.cs`, add to `Baird.Tests/Services/CastTests.cs`

**Interfaces:**
- Consumes: `RemoteProtocol.Parse/Serialize`, `RemoteCommand`, `KeyCommand`, `RemoteState` (Task 2).
- Produces:
  - `public sealed class RemoteHub : IDisposable` — `RemoteHub(Action<RemoteCommand> onCommand)`; `Task RunAsync(WebSocket socket, CancellationToken ct)` (receive loop until close; text frames ≤ 4 KiB parsed, others ignored); `void Broadcast(RemoteState state)` (serialised once, sent to every open socket; per-socket send serialised with a `SemaphoreSlim`; a failing socket is dropped); `int Count`; `event Action? CountChanged`; `void CloseAll()`.
  - On a socket ending (any reason) the hub calls `onCommand(new KeyCommand(k, false))` for every key that socket sent down and never up.
  - A new socket immediately receives the last broadcast state (if any).
  - `CastApi`: `public CastApi(..., RemoteHub? remote = null)` (optional last parameter); `public bool AcceptsRemote(string token)` → `_pairings.Accept(token)`; `public RemoteHub? Remote`.
  - Routes (token = path segment after `/phone/`, rest = sub-path): `GET /phone/<t>/remote` → page (unknown token → existing "not connected" style page with status 403); `GET /phone/<t>/remote/manifest.webmanifest` → `{"name":"Baird remote","short_name":"Baird","start_url":"/phone/<t>/remote","display":"standalone","background_color":"#0a0a0c","theme_color":"#0a0a0c","icons":[{"src":"/phone/<t>/remote/icon.png","sizes":"180x180","type":"image/png"}]}`; `GET /phone/<t>/remote/icon.png`; WebSocket at `/phone/<t>/remote/ws`. `GET/POST /phone/<t>` unchanged.
  - Setup page gains `<a class="button" href="/phone/<t>/remote">Use this phone as a remote</a>` (SetupPage takes the token; the bare `/` page has no token and no link).
  - `CastServer.ServeAsync`: if `req.IsWebSocketRequest` and path matches `/phone/<t>/remote/ws`: if `!_api.AcceptsRemote(t)` or `_api.Remote == null` → 403 and close; else `AcceptWebSocketAsync(null)` and `await _api.Remote.RunAsync(ws.WebSocket, _stop.Token)`.
  - `PhonePairings.ForgetAll` raises `Forgotten`; whoever builds the hub subscribes `pairings.Forgotten += hub.CloseAll` (Task 4 wires it).

- [ ] **Step 1: Write failing tests.** `RemoteHubTests` start a real `CastServer` on a free port (find one with `new TcpListener(IPAddress.Loopback, 0)`) and connect with `ClientWebSocket` to `ws://127.0.0.1:<port>/phone/<token>/remote/ws`:
  - `Paired_phone_commands_arrive`: send `{"t":"key","key":"ok","down":true}` → `onCommand` receives `KeyCommand(RemoteKey.Ok, true)`.
  - `Unpaired_token_is_refused`: connect with `"nope"` → `ConnectAsync` throws `WebSocketException`.
  - `Broadcast_reaches_every_phone`: two clients; `Broadcast(new RemoteState("A", null, false, null))` → both receive JSON with `"title":"A"`.
  - `New_phone_gets_the_last_state`: broadcast, then connect → first frame has the title.
  - `Keys_still_down_are_released_when_a_phone_disconnects`: send `left` down, abort the client → `onCommand` gets `KeyCommand(Left, false)` within 2 s.
  - `Junk_frames_do_not_close_the_socket`: send `"{"`, a binary frame, then a valid key → the valid key arrives; socket still `Open`.
  - `Forget_all_closes_open_remotes`: connected client; `pairings.ForgetAll()` (with `Forgotten += hub.CloseAll`) → client's next receive returns `Close` within 2 s.
  In `CastApiTests`: `Remote_page_for_a_paired_phone` (200, `text/html`), `Remote_page_for_an_unknown_phone_is_403`, `Manifest_start_url_is_the_phones_remote` (parse JSON), `Setup_page_links_to_the_remote` (body contains `/phone/<t>/remote`), and the existing tests for `GET`/`POST /phone/<t>` still pass untouched.
- [ ] **Step 2: Run** `dotnet test Baird.Tests --filter "FullyQualifiedName~RemoteHub|FullyQualifiedName~CastApiTests"` — fails.
- [ ] **Step 3: Implement** hub, routes, server upgrade, `Forgotten` event, resources. Log connects/disconnects as `[Remote] Phone connected (n open)`.
- [ ] **Step 4: Run** `dotnet test Baird.Tests` — all pass.
- [ ] **Step 5: Commit** `git commit -m "Phone remote: WebSocket on the phone server, paired phones only"`

---

### Task 4: Drive the UI from the phone and push state

**Files:**
- Create: `Baird/NewUi/Remote/PhoneRemote.cs`
- Modify: `Baird/NewUi/NewShellView.cs` (~line 481 where `CastServer` is built; ~line 527 where `CecRemoteControl` is attached; dispose with `_tvRemote` ~line 550)
- Test: `Baird.Tests/NewUi/PhoneRemoteTests.cs`

**Interfaces:**
- Consumes: `RemoteHub`, `RemoteCommand`s, `RemoteState`, `RemoteProtocol` (Tasks 2–3); `ScrubBar.Of/BehindAt/PositionAt`, `PlaybackController.SeekTo/SeekBehindLive` (Task 1); `Shell.AcceptsText`, `Shell.TypeText(string?)`, `Shell.ShowPlace(Place)`, `Shell.PlaceScreen(Place)`, `SearchScreen.TypeText(string?)`.
- Produces: `public sealed class PhoneRemote : IDisposable` —
  `PhoneRemote(Action<Key, bool> raiseKey, Action<string?> typeText, Func<RemoteState> snapshot, Action<double> seekFraction, Action<Action> post)`;
  `void Handle(RemoteCommand c)` (called from any thread; marshals through `post`);
  `static Key KeyOf(RemoteKey k)`.
  Key map: Up/Down/Left/Right → same; Ok → `Enter`; Back → `Escape`; Home → `BrowserHome`; Guide → `Apps`; PlayPause → `MediaPlayPause`; ChannelUp → `PageUp`; ChannelDown → `PageDown`; VolumeUp/VolumeDown/Mute → `VolumeUp`/`VolumeDown`/`VolumeMute`; Power → `Sleep`; D0–D9 → `D0`–`D9`.
  `BackspaceCommand` → `typeText(null)`. `TextCommand` → `typeText(text)`.
- In `NewShellView`:
  - `raiseKey = (k, d) => SyntheticKeyInput.Raise(top, k, d)` (same as CEC).
  - `typeText = t => { if (_shell.AcceptsText) _shell.TypeText(t); else { _shell.ShowPlace(Place.Search); (_shell.PlaceScreen(Place.Search) as SearchScreen)?.TypeText(t); } }` — the voice-search pattern at ~line 433.
  - `snapshot` builds `RemoteState` from `_ctx.Playback.Current`, `_ctx.NowPlaying` (title = live: programme title or channel name; VOD: `Current.Title`; subtitle = live: channel name; VOD: `NowPlaying?.Sublabel`), `IsPaused`, and `ScrubBar.Of(...)` with `_ctx.Now()`.
  - `seekFraction = f => { var bar = …current ScrubBar…; if (bar is null) return; if (bar.Value.Live) playback.SeekBehindLive(ScrubBar.BehindAt(bar.Value, f)); else playback.SeekTo(ScrubBar.PositionAt(bar.Value, f)); }`.
  - Push: `playback.Changed += push` and a 1 s `DispatcherTimer` running only while `hub.Count > 0` (`hub.CountChanged`). `push = () => hub.Broadcast(snapshot())`.
  - Build `RemoteHub(cmd => phoneRemote.Handle(cmd))`, pass to `CastApi`, `pairings.Forgotten += hub.CloseAll`.

- [ ] **Step 1: Write failing tests** (pure `PhoneRemote` with recording delegates and `post = a => a()`):
  - `Keys_map_like_the_physical_remote` (Theory over every `RemoteKey` → expected `Key`).
  - `Key_down_and_up_pass_through`: `KeyCommand(Ok, true)` then `(Ok, false)` → raised `(Enter, true)`, `(Enter, false)`.
  - `Text_and_backspace_go_to_typing`: `TextCommand("gav")`, `BackspaceCommand()` → typeText got `"gav"`, `null`.
  - `Seek_forwards_the_fraction`: `SeekCommand(0.4)` → seekFraction got `0.4`.
  And a shell-level test in the style of `SearchAndShowTests`/`ShellTests` (reuse their fixture):
  - `Typed_h_goes_to_search_not_home`: on Home, invoke the `typeText` lambda (extract it as `internal static void TypeFromPhone(Shell shell, string? text)` in `PhoneRemote` so it is testable) with `"h"` → active place is Search and its query is `"h"`.
  - `Seek_with_nothing_playing_does_nothing`: controller with no `Current`, `SeekTo` / `SeekBehindLive` → no engine calls.
- [ ] **Step 2: Run** `dotnet test Baird.Tests --filter FullyQualifiedName~PhoneRemote` — fails.
- [ ] **Step 3: Implement** `PhoneRemote` (+ `TypeFromPhone`) and the `NewShellView` wiring.
- [ ] **Step 4: Run** `dotnet test Baird.Tests` and `dotnet build Baird` — pass, no new warnings.
- [ ] **Step 5: Commit** `git commit -m "Phone remote drives Baird like its own remote; state pushed to phones"`

---

### Task 5: The phone page

**Files:**
- Modify: `Baird/Resources/phone-remote.html` (single file: HTML + inline CSS + inline JS; no external requests)
- Test: `Baird.Tests/Services/CastTests.cs` (`Remote_page_has_the_controls`)

**Interfaces:**
- Consumes: the wire protocol from Task 2; routes from Task 3. WebSocket URL = `(location.protocol === "https:" ? "wss://" : "ws://") + location.host + location.pathname.replace(/\/$/, "") + "/ws"`.
- Layout and look: the agreed mockup C — `.superpowers/brainstorm/4023105-1796586027/content/remote-layouts.html` (card C) and the spec's sketch: header (title, subtitle, scrub bar with knob, left/mid/right labels), touchpad with a `123` toggle top-right, rows `Back ⏯ Home Guide` / `Vol− Mute Vol+` / `Ch− Ch+ ⏻`, keyboard field. Dark theme `#0a0a0c` / `#f4f4f6`. `<meta name="viewport" content="width=device-width, initial-scale=1, viewport-fit=cover, user-scalable=no">`, `<link rel="manifest">`, `<link rel="apple-touch-icon">`, `<meta name="apple-mobile-web-app-capable" content="yes">`.
- Behaviour (exact values):
  - Swipe: dominant axis, ≥ 30 px travel → send that arrow `down` then `up`. If the finger stays down ≥ 400 ms after the swipe, re-send `down` every 120 ms until lift, then `up`.
  - Tap / hold: nothing is sent at touchstart (it may become a swipe). If the finger has moved < 10 px after 200 ms, send `ok` down and keep re-sending `down` every 250 ms while held (so `HoldDetector.Stale`, 1 s, never fires); send `up` at lift — Baird's `HoldDetector` turns ≥ 500 ms into hold-OK. A lift before 200 ms with < 10 px travel sends `ok` down then `up` (a tap).
  - Buttons: `down` on pointerdown, `up` on pointerup/pointercancel/pointerleave.
  - Digit pad replaces the touchpad while toggled; digits send key down/up `0`–`9`.
  - Scrub: dragging the knob/bar updates the knob and shows a target label (VOD: `m:ss`/`h:mm:ss` of `fraction × lengthS`; live: clock `HH:mm` of `leftEdgeMs + fraction × lengthS×1000`); on release send `seek` once. Incoming state does not move the knob while dragging. Bar hidden when `bar` is null.
  - Keyboard field: `beforeinput` — `insertText`/`insertReplacementText`/`insertFromPaste`/`insertFromDictation` → `text` with `e.data` (or pasted text); `deleteContentBackward` → `backspace`; Enter → `ok` down/up; `preventDefault()` every event so the field never changes; it holds one permanent zero-width space so iOS still fires `deleteContentBackward` (it doesn't on an empty field).
  - ⏯ shows ❚❚/▶ from `paused`.
  - Connection: reconnect after 1 s, then backoff to max 5 s; show "Reconnecting…" over the header while closed; reconnect immediately on `visibilitychange` to visible. On `pagehide`/`visibilitychange` hidden, send `up` for any key held.
  - No haptics (iOS Safari doesn't support `navigator.vibrate`); give a 100 ms pressed highlight instead.

- [ ] **Step 1: Write failing test** `Remote_page_has_the_controls`: GET the page for a paired token; body contains `id="touchpad"`, `id="digits"`, `id="scrub"`, `autocorrect="off"`, `rel="manifest"`, and each wire key name `"chup"`, `"power"`, `"mute"`.
- [ ] **Step 2: Run** the test — fails (placeholder page).
- [ ] **Step 3: Build the page.**
- [ ] **Step 4: Run** `dotnet test Baird.Tests` — passes. Then run Baird locally (`dotnet run --project Baird`), open `http://localhost:8099/phone/<token>/remote` (issue a token via Settings › Connect a phone, or a test `PhonePairings` in `~/.baird/phones.json`) in a phone-sized browser window and exercise: swipe/hold repeat, tap OK, hold OK opens actions, digits, typing "hello" lands in Search, scrubbing a VOD.
- [ ] **Step 5: Commit** `git commit -m "Phone remote page: touchpad, digit pad, buttons, scrub bar, keyboard"`

---

### Task 6: On the Pi, over Wi-Fi and Tailscale

**Files:** none (verification); fix-ups go in the task that owns the code.

- [ ] **Step 1:** Deploy to the Pi the usual way (see memory `baird-pi-ops`; Pi tests are fine, keep them low-impact).
- [ ] **Step 2:** Pair a phone; open the remote from the setup page; add to home screen; confirm it launches full-screen.
- [ ] **Step 3:** Over Wi-Fi and then with Wi-Fi off on Tailscale (`http://baird:8099/...`): every button, swipe repeat, hold-OK, digits (channel number), Ch±, volume, power (TV off → on and on Baird's input), typing with H/G/space in the text, scrub VOD and live (can't pass live).
- [ ] **Step 4:** Lock the phone mid-swipe-hold → TV stops moving within ~1 s. Settings › Forget phones → open remote shows "Reconnecting…" and never reconnects.
- [ ] **Step 5:** With a phone connected during live TV, `BAIRD_AV_LOG=true` shows no extra dropped frames versus without (anti-goal: don't hurt playback).
- [ ] **Step 6:** Screenshot the TV for at least typing and scrubbing (don't trust logs alone — memory `feedback-verify-on-screen`).
