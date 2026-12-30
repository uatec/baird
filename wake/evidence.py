"""
What the wake service holds on to for each wake: the audio just before it, how long the score stayed up, the last few
seconds of what the Pi itself was playing, and, with Baird:VoiceKeepRecordings=on, a recording and a note of
what was decided. It shares ~/.baird/voice/samples, and its cap, with Baird's VoiceSamples.
"""
import glob
import os
import threading
import wave
from collections import deque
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


class ReferenceBuffer:
    """
    The newest few seconds of what the Pi played, as the frames read, each with the time.monotonic() it was read at.
    Added to by the reference's thread and read on a wake from the microphone's.
    """

    def __init__(self, seconds=4.0):
        self._seconds = seconds
        self._frames = deque()  # (time, frame), oldest first
        self._lock = threading.Lock()
        self.running = False  # what the Pi plays is arriving
        self.down = False  # the current outage has been logged

    def add(self, at, frame):
        with self._lock:
            self._frames.append((at, frame))
            while self._frames[0][0] < at - self._seconds:
                self._frames.popleft()

    def between(self, start, end):
        """The (time, frame)s read from start to end, oldest first."""
        with self._lock:
            return [(at, frame) for at, frame in self._frames if start <= at <= end]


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
