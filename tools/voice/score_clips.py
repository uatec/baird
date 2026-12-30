#!/usr/bin/env python3
"""Score every WAV in a directory with a wake-word model, the way the wake service would, and print per clip
`name,peak,sustained,woke`:

  peak       the highest single 80 ms frame score;
  sustained  the highest score held for --patience frames in a row (the lowest of those frames), so the clip wakes the
             service at any threshold up to this value;
  woke       whether the clip wakes it at --threshold, using the wake service's own rule (evidence.Sustained).

A last line totals the clips that woke. Used to compare models offline (Hey Holly, Task 8):

    tools/voice/score_clips.py hey_jarvis ~/.baird/voice/samples
    tools/voice/score_clips.py wake/models/hey_holly.onnx ~/.baird/voice/samples

The model is loaded as wake/baird_wake.py loads it: a built-in openWakeWord name or a path to a .onnx/.tflite file.
Clips must be 16 kHz mono 16-bit WAVs (what Baird keeps). Each is scored from a fresh model state, with --pad seconds
of silence before and after, so a wake word at the very start or end of a short clip still fills the model's window.
Needs openwakeword and numpy (the wake service's venv has both).
"""

import argparse
import sys
import wave
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "wake"))

import evidence  # noqa: E402

FRAME = 1280  # samples: 80 ms at 16 kHz, what openWakeWord takes
RATE = 16000


def sustained_peak(scores, frames):
    """The highest value that `frames` scores in a row all reach: the highest threshold the clip still wakes at."""
    if frames < 1 or len(scores) < frames:
        return 0.0
    return max(min(scores[i:i + frames]) for i in range(len(scores) - frames + 1))


def woke_by_rule(scores, threshold, patience):
    """Whether these scores wake the service: its own rule, evidence.Sustained, fed every frame."""
    rule = evidence.Sustained(patience)
    return any([rule.feed(score, threshold) for score in scores])


def read_clip(path):
    with wave.open(str(path), "rb") as file:
        if (file.getframerate(), file.getnchannels(), file.getsampwidth()) != (RATE, 1, 2):
            raise ValueError(
                f"{file.getframerate()} Hz, {file.getnchannels()} channel(s), {8 * file.getsampwidth()}-bit; "
                "want 16000 Hz mono 16-bit")
        return file.readframes(file.getnframes())


def score_clip(model, audio, pad_seconds):
    import numpy as np

    silence = np.zeros(int(pad_seconds * RATE), dtype=np.int16)
    samples = np.concatenate([silence, np.frombuffer(audio, dtype=np.int16), silence])
    samples = np.pad(samples, (0, -len(samples) % FRAME))
    np.random.seed(0)  # openWakeWord's reset() fills its buffers with random noise: same clip, same scores
    model.reset()
    return [float(max(model.predict(samples[i:i + FRAME]).values())) for i in range(0, len(samples), FRAME)]


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("model", help="openWakeWord model name (e.g. hey_jarvis) or path to a .onnx/.tflite")
    parser.add_argument("clips", help="directory of 16 kHz mono 16-bit *.wav")
    parser.add_argument("--threshold", type=float, default=0.5, help="WakeThreshold (default 0.5)")
    parser.add_argument("--patience", type=int, default=3, help="WakePatienceFrames (default 3)")
    parser.add_argument("--pad", type=float, default=1.0, help="seconds of silence around each clip (default 1)")
    parser.add_argument("--recursive", action="store_true", help="also score WAVs in subdirectories")
    args = parser.parse_args()

    directory = Path(args.clips).expanduser()
    wavs = sorted(directory.rglob("*.wav") if args.recursive else directory.glob("*.wav"))
    if not wavs:
        print(f"no .wav files in {directory}", file=sys.stderr)
        return 1

    from baird_wake import load_model

    model = load_model(args.model)
    woke_count = scored = 0
    print("name,peak,sustained,woke")
    for wav in wavs:
        try:
            audio = read_clip(wav)
        except (ValueError, wave.Error, EOFError) as error:
            print(f"skipping {wav.name}: {error}", file=sys.stderr)
            continue
        scores = score_clip(model, audio, args.pad)
        woke = woke_by_rule(scores, args.threshold, args.patience)
        woke_count += woke
        scored += 1
        name = wav.relative_to(directory)
        print(f"{name},{max(scores):.3f},{sustained_peak(scores, args.patience):.3f},{'yes' if woke else 'no'}")
    print(f"# {woke_count}/{scored} clips woke at threshold {args.threshold} "
          f"({args.patience} frames in a row), model {args.model}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
