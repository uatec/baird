# Voice: "Hey Baird, play The Simpsons"

Date: 2026-12-27. Status: draft for the owner's approval.

## Intent

The owner sits with the TV, says a wake word and then a request ("Hey Baird, play The Simpsons"), and Baird starts
playing it without anyone touching the remote. The remote may be nearby, but typing on the IR remote is a faff;
voice replaces typing. A USB microphone is plugged into the Pi 5.

## What exists today

- `Baird/NewUi/Core/VoiceSearch.cs`: push-to-talk. Holding `VOICE_COMMAND_KEY` records with `arecord`; letting go
  transcribes on the Pi with Whisper.net (`WHISPER_MODEL_PATH`, `WhisperSpeechToTextService`) and opens Search with
  the words typed in. It never plays anything. Wired in `NewShellView.cs` (~line 476).
- Search ranks copies of a title by service (`CatalogueSearch.ServiceRank`): Jellyfin, iPlayer, other players,
  browser services, Tubi last.
- A series' show page already works out "carry on where you left off" for its first Play/Resume action
  (`ShowActions`).
- The Pi runs PipeWire (`wpctl` in `baird.service`), so two processes can share the mic.
- Baird ships via Homebrew; `install_service.sh` installs the systemd user units on every upgrade.

## Goals

- Hands-free: wake word "Hey Baird", then a spoken request, then it acts.
- "play X": play X straight away.
  - A series carries on where the household left off: exactly what the show page's first Play/Resume button would
    do (same code path, so it can never disagree with the page). Never-watched series start at episode 1.
  - A film plays, resuming if part-watched, again as its page's first button would.
  - The copy chosen is the one the title's page would choose (its own preferred-service order,
    `CatalogueTitle.Preferring()`), so voice and page can never disagree.
  - The page's first action isn't a Play/Resume (Request…, In your library, Not available, still Checking): never
    request a download or play a trailer by voice. Wait for Checking to settle (up to the page's own timeout), then
    open the title's page with a toast "The Simpsons isn't available to play". (Claude's call.)
  - Not on demand anywhere, but on one of our channels right now: tune to that channel (Claude's proposal; the owner
    hasn't objected).
  - Nothing found: say so ("I couldn't find The Simpsons").
- "search for X" / "find X" after the wake word: open Search with X.
- Anything else after the wake word (no recognised verb, e.g. TV dialogue picked up after a false wake): do nothing
  but a brief "Sorry, I didn't catch that" toast; the screen doesn't change. (Claude's call: after a wake word Baird
  only acts on words clearly addressed to it, so a false wake can never open Search over a programme. The hold-to-talk
  key is a deliberate press, so there bare words still open Search, as today.)
- "play <channel name>" ("play BBC One"): tune to that channel. (Claude's call; Search already finds channels.)
- Clear feedback on screen: a "Listening…" toast on wake, then what it heard and did ("Playing The Simpsons on
  Disney+"). A mishearing must be obvious.
- The TV's sound is turned down while listening, then put back.
- Fully offline and free: no cloud speech, no accounts or keys.

## Non-goals

- Other commands (pause, volume, channel numbers, "what's on"). The parser should make adding them easy later, but
  only "play" and "search" ship now.
- Voice on the phone app.
- Speaker identification, multiple languages.

## Anti-goals (a failure even if it works)

- The TV's own sound waking Baird during a programme. Occasional false wakes are tolerable only if they do nothing
  visible beyond a brief toast and the sound coming back.
- Hurting video playback: listening for the wake word must not cause dropped frames (the Pi already
  software-decodes H.264; see the A/V tuning notes). A brief stutter while transcribing a request is acceptable (the
  sound is ducked and something is about to change anyway); transcription runs at lowered CPU priority and the
  service only sends audio when voice-activity detection heard speech, so silent false wakes cost nothing. (Claude's
  call.)
- Playing the wrong thing confidently. When the match is doubtful, open Search with the words instead of guessing.
- Breaking the existing hold-to-talk key; it stays and shares the new "what did they say → do it" path.

## Approaches considered

1. **openWakeWord as a separate listening service (chosen by the owner).** Free, open source, offline, a few percent
   of one core. Ready-made words for testing ("hey jarvis"); a custom "Hey Baird" trained from synthetic voices.
   Python, so a second systemd user unit. The owner expects "Baird" to be a distinctive word, which suits a custom
   model.
2. Porcupine (Picovoice) inside Baird via its .NET SDK: no second service, very accurate, but needs an account and
   an access key checked online, on terms Picovoice can change. Rejected: an outside dependency for something that
   should always work.
3. Whisper transcribing continuously: no new parts, but steals the CPU the video decoder needs. Rejected.

## Design

### The listening service (`baird-wake`)

- Python, openWakeWord, in a venv under `~/.baird/wake/`; a systemd user unit `baird-wake.service`, installed and
  restarted by `install_service.sh` alongside `baird.service`; dependencies by `install_deps.sh`.
- Reads the default PipeWire source (the USB mic); a config key may name a specific source.
- On wake: tells Baird "woke", then records until the speaker stops (voice-activity detection: end after ~0.8 s of
  silence, hard cap ~8 s, give up after ~4 s if nothing is said), then hands Baird the audio (16 kHz mono WAV, the
  format Whisper.net already takes).
- Talks to Baird only over a Unix domain socket in `~/.baird/` (not the home-network phone server on :8099), so
  nothing on the network can inject voice commands.
- Ignores wakes while a previous request is still being handled.
- Wake model, threshold and the end-of-speech timings come from config so they can be tuned on the Pi without a
  release.

### Inside Baird

- A small socket listener receives "woke" and audio.
- On "woke": show "Listening…" and duck: set the Pi's PipeWire output down (covers mpv and the browser engines
  alike), or the Sonos volume when playing on the Sonos. Restore on the result, on giving up, and on a timeout so a
  lost message can never leave the TV quiet.
- Transcribe with the existing `WhisperSpeechToTextService` model (refactor it so it can transcribe a given WAV as
  well as its own recording).
- A pure, unit-tested **voice command parser** turns text into an intent: `Play(query)` for "play …" (also "put on
  …", "watch …"), else `Search(text)`. Strips the wake word if Whisper heard it, trailing punctuation, and fillers
  ("can you", "please").
- `Play(query)` runs the normal catalogue search and takes the top result only if it is a confident match for the
  query (the title matches the words closely); then does what that title's page's first action does. If not
  confident, `Search(query)` instead.
- The hold-to-talk key feeds the same parser, so holding the key and saying "play The Simpsons" also plays it.

### Rollout

- Phase 1, run by hand on the Pi (not released): the service with a ready-made word ("hey jarvis") alongside a
  normal evening of live TV, logging wakes. Gate to continue (Claude's call): at most about one false wake per
  evening of TV, and no added dropped frames while listening (`BAIRD_AV_LOG`).
- Phase 2: train "Hey Baird", repeat the measurement, then package and release (off by default).
- Off unless enabled in config (a missing mic or model must not affect Baird).

## Left to the builder

- Socket message format; how the service is packaged inside the Homebrew release.
- The "confident match" test, provided it is unit-tested against real titles (The Simpsons vs The Simpsons Movie,
  Loki, Bluey).
- Exact duck level.
- How the custom "Hey Baird" model is trained (openWakeWord's synthetic-speech notebook) and where the model file
  lives.
