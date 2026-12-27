# Voice wake word Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** "Hey Baird, play The Simpsons" plays it hands-free; "find X" opens Search.

**Architecture:** A Python service (`baird-wake`, openWakeWord) owns the USB mic, hears the wake word, records until
speech ends, and tells Baird over a Unix socket (`woke`, then the WAV path). Baird ducks the sound, transcribes with
its existing Whisper model, parses the words into an intent, and plays through the same rules the phone app and show
page use (`CatalogueSearch`, `ShowData.DetailsAsync`, `ShowActions.For`, `IPhonePlayer`).

**Tech Stack:** C# / .NET / Avalonia, Whisper.net 1.7.2, xUnit; Python 3 + openwakeword + webrtcvad, PipeWire
(`pw-record`, `wpctl`), systemd user units.

**Spec:** `docs/superpowers/specs/2026-12-27-voice-wake-word-design.md`

## Global Constraints

- Offline and free: no cloud speech, no accounts or keys.
- Off unless `Baird:Voice=on` in `~/.baird/config.ini`; a missing mic, model or service never affects Baird.
- The socket is a Unix domain socket at `~/.baird/voice.sock`; nothing listens on the network.
- After a wake, only "play/watch/put on X", "search for/find X" act; anything else toasts
  `Sorry, I didn't catch that.` and changes nothing. The hold-to-talk key keeps "bare words open Search".
- Voice never requests a download and never plays a trailer.
- "play X" plays what the title's page's first Play/Resume would (page's own copy choice), else opens the page with
  `{Name} isn't available to play.`
- Toast copy: `Listening…` on wake; `Playing {Name}` / `Watching {Channel}` on success; `I couldn't find {query}.`
  when nothing matches.
- The duck is always undone: on the result, on "nothing heard", and after 15 s regardless.
- Tunables come from `[Baird]` in config: `WakeModel` (default `hey_jarvis`), `WakeThreshold` (0.5),
  `WakeSilenceMs` (800), `WakeMaxSeconds` (8), `WakeNoSpeechSeconds` (4), `WakeMic` (optional PipeWire target),
  `VoiceDuckPercent` (25).

## Review Focus

1. Whisper hearing the wake word itself ("Hey Baird, play Loki", "Baird play Loki") — must still parse as Play("loki"). Test in Task 1.
2. A query that is a prefix of a longer title ("play simpsons" when only "The Simpsons Movie" is found) — must not play the movie; opens Search. Test in Task 2.
3. A second `woke` while a request is being handled, or `heard` with no `woke` before it — ignored / handled without double-ducking. Test in Task 4.
4. The service sending `woke` and then dying — duck must still be undone by the 15 s timeout. Test in Task 4.
5. Baird not running when the service wakes (socket missing) — service logs and keeps listening, never crashes. Test in Task 7.

---

### Task 1: Voice command parser

**Files:**
- Create: `Baird/NewUi/Core/VoiceCommand.cs`
- Test: `Baird.Tests/NewUi/VoiceCommandTests.cs`

**Interfaces:**
- Produces: `abstract record VoiceIntent; sealed record PlayIntent(string Query) : VoiceIntent; sealed record SearchIntent(string Query) : VoiceIntent; sealed record UnknownIntent(string Heard) : VoiceIntent;`
  and `static class VoiceCommand { static VoiceIntent Parse(string heard, bool fromWake); }`

- [ ] **Step 1: Write the failing tests** (`[Theory]`s)
  - `Parse("Play The Simpsons.", true)` → `PlayIntent("The Simpsons")`
  - `Parse("Hey Baird, play Loki!", true)`, `Parse("Baird play Loki", true)`, `Parse("hey bird play loki", true)` → `PlayIntent("Loki")` (Whisper's spellings of the wake word: `hey baird`, `baird`, `hey bird`, `hey jarvis`)
  - `Parse("Can you put on Bluey please", true)`, `Parse("watch bluey", true)` → `PlayIntent` with query `Bluey`/`bluey` (case kept as heard)
  - `Parse("Search for Loki", true)`, `Parse("find loki", true)` → `SearchIntent("Loki")`/`("loki")`
  - `Parse("Simpsons", true)` → `UnknownIntent`; `Parse("Simpsons", false)` → `SearchIntent("Simpsons")`
  - `Parse("play", true)` → `UnknownIntent` (no query)

- [ ] **Step 2: Run** `dotnet test Baird.Tests --filter VoiceCommandTests` — Expected: FAIL (type not defined)
- [ ] **Step 3: Implement** — strip trailing `.!?`, a leading wake phrase and its comma, fillers (`can you`, `could you`, `please`, `for me`), then match leading verb (`play`, `put on`, `watch` → Play; `search for`, `search`, `find` → Search), case-insensitively.
- [ ] **Step 4: Run tests** — Expected: PASS
- [ ] **Step 5: Commit** `Voice: parse what was said into play or search`

### Task 2: Acting on a play request

**Files:**
- Create: `Baird/NewUi/Core/VoicePlay.cs`
- Test: `Baird.Tests/NewUi/VoicePlayTests.cs`

**Interfaces:**
- Consumes: `CatalogueSearch.SearchAsync`, `ShowData.DetailsAsync`, `ShowActions.For`, `ShowActions.EpisodeCard`, `IPhonePlayer`, `SearchRelevance.Normalize`.
- Produces:
  ```csharp
  public sealed class VoicePlay
  {
      public VoicePlay(Func<string, Task<SearchResults>> search, Func<CatalogueTitle, Task<ShowDetails>> details,
          IPhonePlayer player, Func<DateTimeOffset> now, Action<CatalogueTitle> openPage, Action<string> openSearch, Action<string> toast);
      public Task PlayAsync(string query);
      public static bool Confident(string query, string name); // pure
  }
  ```

- [ ] **Step 1: Write the failing tests** (fake `IPhonePlayer` recording calls; search/details as lambdas returning canned `SearchResults`/`ShowDetails`)
  - `Confident`: ("the simpsons","The Simpsons") true; ("simpsons","The Simpsons") true; ("simpsons","The Simpsons Movie") false; ("bbc one","BBC One") true; ("loki","Loki") true; ("doctor who","Doctor Who (2005)") true (trailing year in brackets ignored).
  - Series with a `d.Next` episode → `player.PlayAsync(episodeCard, details)` once; toast `Playing The Simpsons`.
  - Film with `Best` resume → plays `a.Card`.
  - Title whose first action is `RequestSeasons`/`Requested`/`InLibrary`/trailer-only → no play, `openPage(title)`, toast `The Simpsons isn't available to play.`; never calls anything that requests.
  - Live hit `HitKind.Channel` "BBC One" for "bbc one" → `player.WatchAsync(channel)`, toast `Watching BBC One`.
  - No on-demand title, `OnTv` listing on now for "the simpsons" → `WatchAsync(listing channel)`.
  - Only "The Simpsons Movie" found for "simpsons" → `openSearch("simpsons")`, no play.
  - Empty results → toast `I couldn't find loki.`
- [ ] **Step 2: Run** `dotnet test Baird.Tests --filter VoicePlayTests` — Expected: FAIL
- [ ] **Step 3: Implement.** `Confident`: normalise both, drop a leading `the `, drop a trailing `(yyyy)`, compare equal. Order: first confident `Live` channel → watch; else first confident `OnDemand` title → details → `ShowActions.For(d, ShowActions.Checking(d), canRequest: false, inWatchlist: null, deleter: null, onTv: null, now())`, first `Play` → `player.PlayAsync(a.Card ?? ShowActions.EpisodeCard(d, a.Episode!), d)`; else first confident `OnTv` hit whose programme is on now → watch; else any non-empty results → `openSearch(query)`; else the couldn't-find toast. `details` must be the final (settled) details: `ShowData.DetailsAsync` awaited without `progress`.
- [ ] **Step 4: Run tests** — Expected: PASS
- [ ] **Step 5: Commit** `Voice: "play X" plays what its page would`

### Task 3: Whisper transcribes a given file; ducking

**Files:**
- Modify: `Baird/Services/WhisperSpeechToTextService.cs` (split steps 3–4 of `StopAndTranscribeAsync` out)
- Create: `Baird/NewUi/Playback/VoiceDuck.cs`
- Test: `Baird.Tests/NewUi/VoiceDuckTests.cs`

**Interfaces:**
- Produces: `Task<string?> WhisperSpeechToTextService.TranscribeFileAsync(string wavPath)` (does not delete the file; `StopAndTranscribeAsync` calls it then deletes its temp file). Builder uses `.WithThreads(2)` so two cores stay with the video decoder.
- Produces: `public interface IVoiceDuck { Task DuckAsync(); Task RestoreAsync(); }` and `public sealed class VoiceDuck : IVoiceDuck` with ctor `(Func<bool> onSonos, Func<int, Task<bool>> changeSonosVolume, Func<string, Task> run, int percent)`. Not on Sonos: `run("wpctl set-volume @DEFAULT_AUDIO_SINK@ {percent}%")`, restore `... 100%` (what `baird.service` pins). On Sonos: `changeSonosVolume(-10)` then `+10`. Restore without a prior duck does nothing; a second duck before restore does nothing.

- [ ] **Step 1: Write failing tests** for `VoiceDuck`: duck→restore issues the two wpctl commands in order; double duck issues one; restore alone issues none; on Sonos uses −10/+10 and no wpctl.
- [ ] **Step 2: Run** `dotnet test Baird.Tests --filter VoiceDuckTests` — Expected: FAIL
- [ ] **Step 3: Implement** both; existing `VoiceSearchTests` must still pass.
- [ ] **Step 4: Run** `dotnet test Baird.Tests --filter "VoiceDuckTests|VoiceSearchTests"` — Expected: PASS
- [ ] **Step 5: Commit** `Voice: transcribe a recording handed in; turn the sound down while listening`

### Task 4: Wake session (what Baird does on woke / heard / nothing)

**Files:**
- Create: `Baird/NewUi/Core/WakeSession.cs`
- Test: `Baird.Tests/NewUi/WakeSessionTests.cs`

**Interfaces:**
- Consumes: `VoiceCommand.Parse`, `VoicePlay.PlayAsync`, `IVoiceDuck`.
- Produces:
  ```csharp
  public sealed class WakeSession
  {
      public WakeSession(IVoiceDuck duck, Func<string, Task<string?>> transcribe, Func<string, Task> play,
          Action<string> search, Action<string> toast, TimeSpan timeout); // production timeout 15 s
      public Task WokeAsync();
      public Task HeardAsync(string wavPath);
      public Task NothingAsync();
  }
  ```

- [ ] **Step 1: Write failing tests**
  - `WokeAsync` → duck once, toast `Listening…`; second `WokeAsync` while busy → nothing more.
  - `HeardAsync` with transcript "play loki" → restore **before** `play("loki")` (sound back as it starts).
  - Transcript "find loki" → `search("loki")`; "Simpsons" → toast `Sorry, I didn't catch that.`, no search; null transcript → same toast.
  - `NothingAsync` → restore, no toast.
  - `HeardAsync` without `WokeAsync` → still handled, no restore call (none ducked).
  - `WokeAsync` then nothing for `timeout` (use 50 ms in test) → restore called; session accepts a new `WokeAsync` afterwards.
- [ ] **Step 2: Run** `dotnet test Baird.Tests --filter WakeSessionTests` — Expected: FAIL
- [ ] **Step 3: Implement** with `fromWake: true` parsing; busy from `WokeAsync` until handled/nothing/timeout.
- [ ] **Step 4: Run tests** — Expected: PASS
- [ ] **Step 5: Commit** `Voice: the wake session`

### Task 5: Socket listener

**Files:**
- Create: `Baird/Services/VoiceSocket.cs`
- Test: `Baird.Tests/Services/VoiceSocketTests.cs`

**Interfaces:**
- Produces: `public sealed class VoiceSocket : IDisposable { VoiceSocket(string path, string audioDir, Func<Task> woke, Func<string, Task> heard, Func<Task> nothing); void Start(); }`
- Protocol (UTF-8 lines, client → Baird, one connection per wake): `woke`, then `heard <absolute wav path>` or `nothing`. Unknown lines ignored. A `heard` path outside `audioDir` (production: `~/.baird/voice/`) is ignored.

- [ ] **Step 1: Write failing tests** with a temp socket path: send `woke\nheard {dir}/a.wav\n` → callbacks in order; `heard /etc/passwd` → ignored; stale socket file present at start → replaced; file mode is 0600.
- [ ] **Step 2: Run** `dotnet test Baird.Tests --filter VoiceSocketTests` — Expected: FAIL
- [ ] **Step 3: Implement** with `Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified)` + `UnixDomainSocketEndPoint`; delete a stale file first; `File.SetUnixFileMode(path, UserRead|UserWrite)`.
- [ ] **Step 4: Run tests** — Expected: PASS
- [ ] **Step 5: Commit** `Voice: a private socket for the wake service`

### Task 6: Wire it into the shell; hold-to-talk uses the parser

**Files:**
- Modify: `Baird/NewUi/NewShellView.cs:475-480` (voice construction), `Baird/NewUi/Core/VoiceSearch.cs`, `Baird/config.example.ini`
- Test: `Baird.Tests/NewUi/VoiceSearchTests.cs`

**Interfaces:**
- Consumes: Tasks 1–5; `ShellPhonePlayer` as the `IPhonePlayer`; `_ctx.Search.SearchAsync(q, _ctx.Channels, now)`; `_ctx.Shows!.DetailsAsync`; `_shell.Toast`; the existing search-opening lambda; opening a title's page as Search does.
- `VoiceSearch` ctor gains `Func<string, Task> play`; on release it runs `VoiceCommand.Parse(heard, fromWake: false)`: Play → `play(q)`, Search → existing `_search(q)`.

- [ ] **Step 1: Add failing test** `Holding_the_key_and_saying_play_plays_it`: heard "play loki" → `play("loki")`, no search. Existing two tests updated for the new ctor and still pass.
- [ ] **Step 2: Run** `dotnet test Baird.Tests --filter VoiceSearchTests` — Expected: FAIL
- [ ] **Step 3: Implement.** In `NewShellView`, build one `WhisperSpeechToTextService` and one `VoicePlay` shared by the key and, when `Baird:Voice` is `on`, a `WakeSession` + `VoiceSocket(~/.baird/voice.sock, …, ~/.baird/voice/)` started at startup and disposed with the view. All UI calls marshalled to the UI thread as `ShellPhonePlayer` does. Add the `[Baird]` voice keys from Global Constraints to `config.example.ini`, commented, with one line each.
- [ ] **Step 4: Run** `dotnet test Baird.Tests` — Expected: all PASS; `dotnet format --verify-no-changes` clean (CI `format-check.yml`).
- [ ] **Step 5: Commit** `Voice: wake word and the voice key both play what you ask for`

### Task 7: The wake service

**Files:**
- Create: `wake/baird_wake.py`, `wake/endpoint.py`, `wake/requirements.txt` (`openwakeword`, `webrtcvad-wheels`, `numpy`), `wake/tests/test_endpoint.py`, `wake/tests/test_send.py`, `baird-wake.service`

**Interfaces:**
- Produces: `endpoint.Endpointer(silence_ms=800, max_s=8, no_speech_s=4, frame_ms=30)` with `feed(is_speech: bool) -> str | None` returning `"done"`, `"nothing"` or `None`; `baird_wake.send(sock_path, lines) -> bool` (False, logged, when Baird isn't listening).
- Loop: `pw-record --rate 16000 --channels 1 --format s16 [--target WakeMic] -` → 80 ms frames into `openwakeword.Model(wakeword_models=[WakeModel])`; score ≥ `WakeThreshold` → send `woke`, record frames through `webrtcvad` (mode 2) and the `Endpointer`, write `~/.baird/voice/heard.wav` (16 kHz mono s16), send `heard <path>` or `nothing`; 2 s cooldown; `model.reset()`. Logs each wake with its score (for the trial). Reads `[Baird]` from `~/.baird/config.ini` with `configparser`; exits 0 if `Voice` isn't `on`.
- `baird-wake.service`: user unit, `PartOf=graphical-session.target`, `ExecStart=%h/.baird/wake/venv/bin/python %h/.baird/wake/baird_wake.py`, `Restart=always`, `RestartSec=5`, `Nice=10`, `SyslogIdentifier=baird-wake`.

- [ ] **Step 1: Write failing tests** — `Endpointer`: speech then 800 ms silence → `"done"`; 4 s of no speech → `"nothing"`; continuous speech → `"done"` at 8 s. `send` to a missing socket path → returns False, no exception; to a temp `socket.AF_UNIX` server → server receives `woke\n`.
- [ ] **Step 2: Run** `python3 -m pytest wake/tests -q` — Expected: FAIL
- [ ] **Step 3: Implement** both files and the unit.
- [ ] **Step 4: Run** `python3 -m pytest wake/tests -q` — Expected: PASS
- [ ] **Step 5: Commit** `Voice: the wake-word service`

### Task 8: Pi trial with "hey jarvis" (gate — manual, not released)

Coordinate before restarting Baird on the Pi (see the Pi ops notes). Deploy the branch build by hand; copy `wake/` to
a temporary directory on the Pi and run `install.sh` from it (it builds the venv and copies the service into
`~/.baird/wake/`), install the unit, set `Voice=on`.

- [ ] **Step 1:** Say "hey jarvis, play The Simpsons", "hey jarvis, play BBC One", "hey jarvis, find Loki" — each does what the spec says; check on screen (screenshot), not from logs alone.
- [ ] **Step 2:** One evening of normal live TV with `BAIRD_AV_LOG=true`: count `baird-wake` wake log lines (`journalctl --user -u baird-wake`) and compare `vo_drops` with a night without the service.
- [ ] **Step 3:** Gate: ≤ ~1 false wake per evening and no added drops while idle-listening. Report numbers to the owner; stop here if it fails.

### Task 9: "Hey Baird" and packaging (after the gate)

**Files:**
- Modify: `install_deps.sh` (create venv, pip install), `install_service.sh` (add `baird-wake.service` to `UNITS`; enable/restart only when `Voice=on`, else `disable --now`), `.github/workflows/release.yml` (copy `wake/` and `baird-wake.service` into `publish/linux-arm64` before "Zip Application"), `Baird/config.example.ini` (`WakeModel` path to the custom model)
- Create: `wake/models/hey_baird.onnx` (trained with openWakeWord's synthetic-speech training notebook; record the notebook settings in `wake/README.md`)

- [ ] **Step 1:** Train `hey_baird.onnx`; repeat Task 8 Steps 1–3 with it.
- [ ] **Step 2:** Packaging changes; run `bash -n install_service.sh install_deps.sh`; CI green on the branch.
- [ ] **Step 3:** Commit `Voice: "Hey Baird", shipped off by default`.
