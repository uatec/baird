"""
What the wake service holds on to for each wake: the audio just before it, how long the score stayed up, and, with
Baird:VoiceKeepRecordings=on, a recording and a note of what was decided. It shares ~/.baird/voice/samples, and its cap,
with Baird's VoiceSamples.
"""
import glob
import os
import wave
from datetime import datetime


class PreRoll:
    """The newest few seconds of 16-bit mono audio."""

    def __init__(self, seconds, rate=16000):
        self._size = int(seconds * rate) * 2
        self._audio = bytearray()

    def add(self, frame):
        self._audio += frame
        del self._audio[:-self._size]

    def audio(self):
        return bytes(self._audio)


class Sustained:
    """True once the score has been at or above the threshold for this many frames in a row."""

    def __init__(self, frames):
        self._frames = frames
        self._count = 0

    def feed(self, score, threshold):
        self._count = self._count + 1 if score >= threshold else 0
        return self._count > 0 and self._count >= self._frames

    def reset(self):
        self._count = 0


def keep(directory, stamp: datetime, audio, note, max_kept=1000):
    """Writes <stamp>-mic.wav and its .txt, then drops the oldest recordings over the cap. Never raises."""
    path = os.path.join(directory, f"{stamp:%Y%m%d-%H%M%S}-{stamp.microsecond // 1000:03d}-mic.wav")
    partial = path + ".part"
    try:
        os.makedirs(directory, mode=0o700, exist_ok=True)
        # Opened here: wave.open given a path it can't finish writing complains a second time when it is collected.
        with open(partial, "wb") as raw, wave.open(raw, "wb") as file:
            file.setnchannels(1)
            file.setsampwidth(2)
            file.setframerate(16000)
            file.writeframes(audio)
        os.replace(partial, path)
        with open(path.removesuffix(".wav") + ".txt", "w", encoding="utf-8") as file:
            file.writelines(f"{key}: {value}\n" for key, value in note.items())
        # By name, newest first, as VoiceSamples.cs does: every recording counts, whoever wrote it.
        for old in sorted(glob.glob(os.path.join(glob.escape(directory), "*.wav")), reverse=True)[max_kept:]:
            for gone in (old, old.removesuffix(".wav") + ".txt"):
                try:
                    os.remove(gone)
                except FileNotFoundError:
                    pass  # Baird prunes the same directory
    except Exception as error:
        print(f"[wake] Couldn't keep {path}: {error}", flush=True)
        try:
            os.remove(partial)
        except OSError:
            pass
