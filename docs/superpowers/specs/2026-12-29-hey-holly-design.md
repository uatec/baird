# Voice, round two: "Hey Holly", a TV that can't wake itself, and better hearing

Date: 2026-12-29. Status: draft for the owner's approval. Builds on
`2026-12-27-voice-wake-word-design.md` (live on the Pi as v0.0.383).

## Why

A day of real use on the Pi (2026-12-28/29) showed:

- **The wake word fires on the TV.** Three false wakes on the morning of 29 Dec, all with live TV on, scores 0.53, 0.60
  and 0.81 against a threshold of 0.5. Real wakes scored 0.61–0.97, so a higher threshold alone would also miss the
  owner. Each false wake ducks the sound and shows "Listening…" for a few seconds.
- **The words after the wake word are heard poorly.** Whisper base.en on the Pi mishears ("John is... Clay Red Dwarf"
  for "Jarvis, play Red Dwarf") and is slow: 3 s of audio took 12 s with 2 threads. Base is the largest model the Pi can
  run at all.
- "TV off" said at 01:14 worked first time, so the command path itself is sound.

The owner (2026-12-29): the computer is addressed as **"Hey Holly"** (Red Dwarf's ship's computer; "Hey" added because
plain "Holly" is common on UK TV: Holly Willoughby, Hollyoaks). The TV must not wake it. Nobody — family or guests —
will record voice samples. Recognition may run on the home server **cuboid**, not the cloud.

## Goals

1. Wake word "Hey Holly", a custom openWakeWord model trained from synthetic speech (no human recordings).
2. The TV's own sound does not wake Holly, for anything Baird plays through the Pi's HDMI output.
3. Fewer one-frame blips: a wake needs a sustained score and actual speech.
4. Accurate, quicker recognition of the request, on cuboid, with the Pi's Whisper as fallback.
5. Evidence for tuning: with `VoiceKeepRecordings=on`, each wake (false or real) is kept with the 2 s before it, its
   scores and what Baird did.

## Non-goals

- Dynamic/streaming recognition (Vosk etc.) — parked by the owner.
- Speaker identification; any per-person enrolment or recording.
- Cancelling sound that doesn't pass through the Pi (another TV input, radio sent straight to the Sonos, people talking):
  goals 1, 3 and 4 still apply there, goal 2 can't.
- Cloud speech services.

## Anti-goals

- Anything that needs people to record their voice.
- The TV (or Baird's own toasts/sounds) waking Holly.
- Audio leaving the house. Audio to cuboid stays on the home network and isn't stored there.
- Voice getting slower or less reliable when cuboid is down: the Pi's own Whisper takes over within a short timeout.
- Hurting video playback on the Pi (it software-decodes H.264): the new listening work must stay a few percent of one
  core, measured with `BAIRD_AV_LOG`.

## Approaches considered

**Stopping the TV waking Holly**
1. *Echo cancellation in PipeWire* (`libpipewire-module-echo-cancel`, WebRTC AEC): Baird's audio goes out through the
   module's sink, whose signal is the reference subtracted from the mic. Well-established; how much it removes here is
   uncertain because the TV adds its own delay and processing before the speakers. Expect a large reduction, not zero.
2. *Reference check*: run the same wake model on what the Pi is playing (the output sink's monitor). If "Hey Holly"
   scored there just before the mic's wake, the TV said it: ignore the wake. Cheap and near-certain for Baird's audio.
3. *Threshold only*: rejected — real and false scores overlap.
Chosen: **1 and 2 together** (owner agreed 2026-12-29): 1 lowers the TV in the mic overall (helping recognition too);
2 catches what 1 leaves.

**Better recognition**
1. *Bigger Whisper on the Pi*: rejected — base already takes 12 s for 3 s.
2. *Whisper on cuboid* (8 x86 cores, 16 GB, no GPU; runs Jellyfin): faster-whisper `small.en` (or `medium.en` if quick
   enough) on CPU, int8. Estimated 1–3 s per request — unmeasured. Chosen (owner agreed).
3. *Vosk with a phrase list*: parked with dynamic listening.

**Wake word**: custom openWakeWord model trained with its synthetic-speech pipeline on the dev PC's RTX 2070 Super;
negatives include the false-wake clips collected under goal 5 when available. Chosen.

## Design

### A. Kept evidence (first, so tuning has data)
- With `VoiceKeepRecordings=on`, the wake service keeps a rolling 2 s of mic audio. On every wake it writes
  `~/.baird/voice/samples/<yyyyMMdd-HHmmss-fff>-wake.wav` (2 s before + the recording that follows) and a `.txt` note:
  mic score, reference score (B2), whether the wake was accepted or ignored and why, recording length, ended by
  silence/cap/no speech. Baird's existing per-request sample (`-wake.wav` / `-key.wav` with transcript) stays; notes are
  matched by timestamp.
- The same 1000-newest cap covers both writers.

### B. The TV can't wake Holly
1. **Echo cancellation.** A PipeWire config drop-in (shipped with Baird, installed by the install scripts) loads the
   echo-cancel module with WebRTC AEC, capture = the USB mic, playback = the HDMI output. The echo-cancel sink becomes the
   default output (so mpv and the browser engines play through it) and the echo-cancelled source is what the wake service
   and the Voice monitor read (`WakeMic` default points at it). If the module or mic is missing, everything falls back to
   today's direct mic and HDMI output. The ducking in `VoiceDuck` must act on whatever the default sink now is.
2. **Reference check.** The wake service also reads the default sink's monitor and runs a second instance of the wake
   model on it. A mic wake at time *t* is ignored if the reference scored ≥ the threshold within [*t* − 1.5 s, *t* + 0.3 s]
   (the TV's speakers lag the Pi's output). Ignored wakes send nothing to Baird (no duck, no toast) and are logged/kept.
3. **Sustained, spoken wake.** A wake needs the score ≥ threshold for at least 3 consecutive 80 ms frames (openWakeWord's
   `patience` if 0.6.0 supports it, else a counter), and openWakeWord's built-in Silero VAD gate
   (`vad_threshold`, default 0.5) must agree it's speech. Both are config keys (`WakePatienceFrames`, `WakeVadGate`).

### C. "Hey Holly"
- Train `hey_holly.onnx` with openWakeWord's automatic training (Piper synthetic speech, many voices/accents), on the dev
  PC's GPU; record the exact settings and versions in `wake/models/README.md`. Add negatives: openWakeWord's standard
  negative sets plus kept false-wake clips (A) when there are some, plus UK-TV-ish phrases ("Holly Willoughby",
  "Hollyoaks", "holly and ivy", "hey Polly", "hey Molly", "Hollywood").
- Ship the model in `wake/models/`; `WakeModel` default becomes it. Baird's parser strips "hey holly"/"holly" (and
  Whisper's likely spellings: "hey holy", "hey hollie", "hey ollie") like it does "hey jarvis" today. "Hey Jarvis" stays
  available via `WakeModel=hey_jarvis`.
- Acceptance before switching (Claude's call): fewer false wakes than "hey jarvis" on the kept evidence and a few hours
  of live TV, and "Hey Holly" from the sofa wakes it at least 9 times in 10 for the owner and at least one other member
  of the household (a live test only — nothing recorded for training). If it fails, retrain once with adjusted
  settings; if it still fails, "hey jarvis" stays the default and the owner decides.

### D. Recognition on cuboid
- A speech-to-text service on cuboid, deployed the way the owner's other cluster apps are (Flux/GitOps — use the
  `deploying-flux-app` skill): faster-whisper with `small.en` int8 on CPU behind a small HTTP API (an existing
  OpenAI-compatible faster-whisper server image is fine). Reachable on the home network/tailnet only; not exposed to the
  internet; it must not store audio or transcripts.
- Baird (`Baird:VoiceServer` URL; unset = today's behaviour) posts the WAV with an initial prompt that biases toward
  Baird's vocabulary: the wake phrase, the command verbs, and the titles most likely asked for (Continue watching, the
  provider spaces' top rows, channel names), within Whisper's prompt limit. Timeout 5 s, then the Pi's own Whisper.
- Log which recogniser answered and how long it took; the Voice monitor shows it.
- Choose `small.en` vs `medium.en` by measuring both on the kept samples (A) on cuboid: pick the most accurate that
  answers in ≤ 3 s for a 6 s request.

## Order and gates
1. A (evidence) and B3 (sustained wake) — small; ship off by default, owner switches on for the day of use.
2. D (cuboid recognition) — independent of the wake word; measured on kept samples.
3. B2 (reference check) first, then B1 (echo cancel) behind a switch (`Baird:VoiceEchoCancel`, default off) — Claude's
   call: B2 is cheap and near-certain; B1 reroutes all of Baird's sound, so it is added only after B2 and kept only if it
   lowers false wakes further or improves recognition, with no audible change to TV sound (lip sync, quality) and no
   added dropped frames. Pass mark for the pair (Claude's call): at most ~1 false wake per evening of normal TV.
4. C ("Hey Holly") — trained once A has some false-wake clips; switched on after its acceptance check.
Nothing reaches the Pi until the owner says so (2026-12-29: "Don't deploy yet"), each phase separately. Work stays on
the branch, not main: a merge to main cuts a release the Pi installs by itself.

## Left to the builder
- Exact PipeWire config syntax and node names; how the install scripts place the drop-in and restart PipeWire safely.
- The HTTP API shape of the cuboid service and its image; resource limits that leave Jellyfin unaffected.
- How the reference monitor stream is captured (`pw-record` on the sink monitor) and synchronised with the mic.
- Which titles go into the prompt, within the limit.
- Training hyperparameters (record them).
