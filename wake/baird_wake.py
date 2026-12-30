#!/usr/bin/env python3
"""
The wake-word service: listens to the microphone for the wake word, records what is said next and tells Baird over
~/.baird/voice.sock. One connection per wake, carrying "woke" and then "heard <wav path>" or "nothing". A wake that the
same model also hears around then in what the Pi was playing was the TV talking, and is ignored (WakeReference).

openwakeword (which also brings the Silero voice activity detector) and numpy are imported where they are used, so the rest can be tested without them.
"""
import configparser
import math
import os
import shutil
import socket
import subprocess
import sys
import threading
import time
import uuid
import wave
from collections import deque
from datetime import datetime
from typing import NamedTuple

import evidence
from endpoint import Endpointer

CONFIG_PATH = "~/.baird/config.ini"
SOCKET_PATH = "~/.baird/voice.sock"
# "Hey Holly", put there by install.sh. Without it (a dev machine, a failed copy) openWakeWord's "hey jarvis" stands in.
DEFAULT_MODEL = "~/.baird/wake/models/hey_holly.onnx"
FALLBACK_MODEL = "hey_jarvis"
AUDIO_DIR = "~/.baird/voice"
SAMPLES_DIR = "~/.baird/voice/samples"

RATE = 16000
WAKE_BYTES = 1280 * 2  # 80 ms of 16-bit mono, what openWakeWord takes
VAD_MS = 30
VAD_BYTES = RATE * VAD_MS // 1000 * 2
COOLDOWN_FRAMES = 25  # 2 s of wake frames
PRE_ROLL_SECONDS = 2
# The request sent to Baird starts this long before the wake was first heard: the wake is only known once the word has
# ended, by which time the first word of the request may be over.
LEAD_IN_SECONDS = 1.5
GATE_BYTES = RATE * 2 // VAD_BYTES * VAD_BYTES  # the last second or so, in whole VAD frames
AFTER_FRAMES = math.ceil(0.3 * RATE * 2 / WAKE_BYTES)  # how long the reference has to catch up with the mic
# What the Pi played that is checked for the wake word, in seconds from the wake; the model is fed WARM_UP seconds
# before that too, as it scores nothing just after a reset and little until its buffers hold real audio.
REFERENCE_BEFORE = 1.5
REFERENCE_AFTER = 0.3
REFERENCE_WARM_UP = 1.0
REFERENCE_KEPT_SECONDS = 4.0  # enough for the warm-up and the window, read a little after the wake
SILENT = 4  # what the Pi plays is digital silence while every sample is below this (of 32768)
RESTART_SECONDS = 2
LOAD_RETRY_SECONDS = 600
# The echo-cancelled microphone that wake/pipewire/50-baird-echo-cancel.conf makes, when VoiceEchoCancel is on.
ECHO_CANCEL_SOURCE = "baird-voice-in"


class Config(NamedTuple):
    voice: bool
    model: str
    threshold: float
    silence_ms: int
    max_s: float
    no_speech_s: float
    mic: str
    vad_threshold: float = 0.5
    patience: int = 3  # wake frames in a row at or above the threshold
    vad_gate: float = 0.5  # how sure the VAD must be that the wake was speech; 0 doesn't ask it
    keep: bool = False
    reference: bool = True
    echo_cancel: bool = False


class StreamEnded(Exception):
    pass


def log(message):
    print(f"[wake] {message}", flush=True)


def load_config(path):
    """The [Baird] keys of Baird's config.ini, which .NET reads more leniently than configparser does."""
    lines = []
    try:
        with open(path, encoding="utf-8-sig", errors="replace") as file:
            # Baird's file starts with keys outside any section, and may indent lines or comment them with "/".
            lines = [line.strip() for line in file]
    except FileNotFoundError:
        pass
    except OSError as error:
        log(f"Couldn't read {path}: {error}")
    lines = [line for line in lines if line.startswith("[") or ("=" in line and not line.startswith(("#", ";", "/")))]

    parser = configparser.ConfigParser(interpolation=None, strict=False, delimiters=("=",))
    try:
        parser.read_string("\n".join(["[top level]", *lines]))
    except configparser.Error as error:
        log(f"Couldn't read {path}: {error}")
    values = {}
    for section in parser.sections():
        if section.lower() == "baird":
            values.update(parser[section])

    def text(key, default):
        value = values.get(key.lower(), "")
        if len(value) >= 2 and value[0] == value[-1] == '"':
            value = value[1:-1]
        return value.strip() or default

    def number(key, default, kind):
        value = text(key, str(default))
        try:
            return kind(value)
        except ValueError:
            log(f"{key}={value} isn't a number; using {default}.")
            return default

    echo_cancel = text("VoiceEchoCancel", "").lower() == "on"
    return Config(
        voice=text("Voice", "").lower() == "on",
        model=text("WakeModel", DEFAULT_MODEL),
        threshold=number("WakeThreshold", 0.5, float),
        silence_ms=number("WakeSilenceMs", 600, int),
        max_s=number("WakeMaxSeconds", 6, float),
        no_speech_s=number("WakeNoSpeechSeconds", 4, float),
        # Echo cancellation's source unless a microphone is named.
        mic=text("WakeMic", ECHO_CANCEL_SOURCE if echo_cancel else ""),
        vad_threshold=number("WakeVadThreshold", 0.5, float),
        patience=number("WakePatienceFrames", 3, int),
        vad_gate=number("WakeVadGate", 0.5, float),
        keep=text("VoiceKeepRecordings", "").lower() == "on",
        reference=text("WakeReference", "on").lower() != "off",
        echo_cancel=echo_cancel,
    )


def send(sock_path, lines):
    """
    Sends the lines to Baird over one connection, each as soon as it is produced. False when Baird isn't listening,
    in which case no line is asked for, so a generator that records the request never starts.
    """
    with socket.socket(socket.AF_UNIX, socket.SOCK_STREAM) as client:
        client.settimeout(5)
        try:
            client.connect(sock_path)
        except OSError as error:
            log(f"Baird isn't listening on {sock_path}: {error}")
            return False
        for line in lines:
            try:
                client.sendall(f"{line}\n".encode())
            except OSError as error:
                log(f"Lost the connection to Baird: {error}")
                return False
    return True


def read_frame(stream, size):
    frame = stream.read(size)
    if len(frame) < size:
        raise StreamEnded()
    return frame


class SileroSpeech:
    """Whether a frame is speech, from openWakeWord's Silero VAD. Music and noise score low, unlike with an energy-based one."""

    def __init__(self, vad, threshold):
        self._vad = vad
        self._threshold = threshold

    def __call__(self, frame, threshold=None):
        import numpy as np

        threshold = self._threshold if threshold is None else threshold
        return bool(self._vad.predict(np.frombuffer(frame, dtype=np.int16)) >= threshold)

    def reset(self):
        """The VAD carries state from frame to frame: called before the wake gate and before each recording."""
        self._vad.reset_states()


def record(stream, is_speech, config):
    """
    The audio of the request that follows the wake word, or None if nobody spoke, and how the recording ended:
    "silence", "cap" or "no speech".
    """
    endpointer = Endpointer(config.silence_ms, config.max_s, config.no_speech_s, VAD_MS)
    audio = bytearray()
    quiet_ms = 0
    while True:
        frame = read_frame(stream, VAD_BYTES)
        audio += frame
        speech = is_speech(frame)
        quiet_ms = 0 if speech else quiet_ms + VAD_MS
        result = endpointer.feed(speech)
        if result == "done":
            return bytes(audio), "silence" if quiet_ms >= config.silence_ms else "cap"
        if result:
            return None, "no speech"


def write_wav(path, audio):
    os.makedirs(os.path.dirname(path), mode=0o700, exist_ok=True)
    partial = path + ".part"
    with wave.open(partial, "wb") as file:
        file.setnchannels(1)
        file.setsampwidth(2)
        file.setframerate(RATE)
        file.writeframes(audio)
    os.replace(partial, path)


def request(stream, is_speech, config, audio_dir, on_done=None, lead_in=b""):
    """
    The lines of one wake, recording the request between the first and the second. on_done is told how the recording
    ended and how many seconds it lasted. lead_in, the audio just before the recording, goes in front of it in the file
    sent to Baird; it takes no part in deciding whether anyone spoke or when they finished.
    """
    yield "woke"
    try:
        frames = 0

        def counted(frame):
            nonlocal frames
            frames += 1
            return is_speech(frame)

        audio, ended = record(stream, counted, config)
        if on_done:
            on_done(ended, frames * VAD_MS / 1000)
        if audio is not None:
            # A new name each time: Baird deletes a recording when it has finished with it, which may be after the next.
            heard_path = os.path.join(audio_dir, f"heard-{uuid.uuid4().hex}.wav")
            write_wav(heard_path, lead_in + audio)
    except (StreamEnded, OSError):
        yield "nothing"  # so Baird turns the sound back up now
        raise
    log("Nothing heard." if audio is None else f"Heard {len(audio) / (RATE * 2):.1f} s.")
    yield "nothing" if audio is None else f"heard {heard_path}"


class Tee:
    """A stream that remembers what was read from it."""

    def __init__(self, stream):
        self._stream = stream
        self.audio = bytearray()

    def read(self, size):
        data = self._stream.read(size)
        self.audio += data
        return data


def spoken(audio, is_speech, config):
    """
    Whether there was speech in the last second of audio, which ends with the wake. The score peaks just after the
    wake word, so the VAD looks back, and hears it all in order as its answers depend on what came before.
    """
    if not config.vad_gate:
        return True
    is_speech.reset()
    window = audio[-GATE_BYTES:]
    first = len(window) % VAD_BYTES  # the chunks end where the wake does
    return any(is_speech(window[at:at + VAD_BYTES], config.vad_gate) for at in range(first, len(window), VAD_BYTES))


class Replay:
    """A stream that gives back what has already been read from another, then carries on reading it."""

    def __init__(self, audio, stream):
        self._audio = audio
        self._stream = stream

    def read(self, size):
        data, self._audio = self._audio[:size], self._audio[size:]
        return data + self._stream.read(size - len(data)) if len(data) < size else data


def wake(stream, is_speech, config, pre_roll, lead_in, after, is_spoken, score, reference, heard_by_reference):
    """
    Records and sends a wake that was spoken and not the TV's, ignores any other, and keeps the evidence of either if
    asked to. pre_roll is the audio up to and including the wake, lead_in the end of it that is sent with the request,
    and after what was read since, which starts the recording. reference is what the note says of the reference, and
    heard_by_reference why it rules the wake out.
    """
    stamp = datetime.now()
    recording = Tee(Replay(after, stream))
    how = {"seconds": 0.0, "ended": "n/a"}
    decision = "accepted"

    def done(ended, seconds):
        how.update(ended=ended, seconds=seconds)

    try:
        if not is_spoken:
            decision = "ignored: no speech"
            log("Ignored the wake: no speech.")
            return
        if heard_by_reference:
            decision = f"ignored: {heard_by_reference}"
            log(f"Ignored the wake: {heard_by_reference}.")
            return
        is_speech.reset()
        lines = request(recording, is_speech, config, os.path.expanduser(AUDIO_DIR), done, lead_in)
        if send(os.path.expanduser(SOCKET_PATH), lines) is False and not recording.audio:
            decision = "ignored: Baird isn't listening"
    except StreamEnded:
        how.update(ended="microphone stopped", seconds=len(recording.audio) / (RATE * 2))
        raise
    finally:
        if config.keep:
            audio = pre_roll + after + bytes(recording.audio[len(after):])
            evidence.keep(os.path.expanduser(SAMPLES_DIR), stamp, audio, {
                "time": f"{stamp:%Y-%m-%d %H:%M:%S}",
                "mic score": f"{score:.2f}",
                "reference score": reference,
                "decision": decision,
                "recording": f"{how['seconds']:.1f} s",
                "ended by": how["ended"],
            })


def listen(stream, model, is_speech, config, reference=None, now=time.monotonic):
    """reference is the Reference that checks what the Pi played around a wake, or None when it is off."""
    import numpy as np

    preroll = evidence.PreRoll(PRE_ROLL_SECONDS)
    sustained = evidence.Sustained(config.patience)
    recent = deque(maxlen=max(config.patience, 1))  # the scores sustained was last fed, and when

    def score():
        frame = read_frame(stream, WAKE_BYTES)
        at = now()
        preroll.add(frame)
        value = max(model.predict(np.frombuffer(frame, dtype=np.int16)).values())
        recent.append((value, at))
        return value, frame

    while True:
        if not sustained.feed(score()[0], config.threshold):
            continue
        peak = max(value for value, _ in recent)
        woke_at = recent[0][1]  # the first of the sustained frames
        log(f"Woke, score {peak:.2f}.")
        heard = preroll.audio()
        # recent has a score for each of the sustained frames, which end heard.
        lead_in = heard[-(int(LEAD_IN_SECONDS * RATE) * 2 + len(recent) * WAKE_BYTES):]
        is_spoken = spoken(heard, is_speech, config)
        after, said, why = b"", "n/a", None
        if reference is not None:
            after = b"".join(score()[1] for _ in range(AFTER_FRAMES))
            said, why = reference.check(woke_at)
        wake(stream, is_speech, config, heard, lead_in, after, is_spoken, peak, said, why)
        # Keep reading, so no stale audio queues up, and keep feeding the model, so the wake word leaves its buffers.
        for _ in range(COOLDOWN_FRAMES):
            score()
        model.reset()
        sustained.reset()


def pw_record_command():
    command = ["pw-record", "--rate", str(RATE), "--channels", "1", "--format", "s16"]
    # PipeWire 1.4 and later put an AU header in front of the samples on stdout unless told --raw; earlier ones don't
    # have the option.
    try:
        if "--raw" in subprocess.run(["pw-record", "--help"], capture_output=True, text=True, timeout=10).stdout:
            command.append("--raw")
    except (OSError, subprocess.SubprocessError) as error:
        log(f"Couldn't ask pw-record for its options: {error}")
    # Into a pipe pw-record buffers its output, giving audio a quarter of a second at a time; unbuffered it arrives every
    # 20 ms. That late audio delays the wake, and skews the times the reference check goes by.
    return ["stdbuf", "-o0", *command] if shutil.which("stdbuf") else command


def node_exists(name, run=subprocess.run):
    """Whether PipeWire has a node of that name; None when pw-cli can't be asked."""
    try:
        listing = run(["pw-cli", "ls", "Node"], capture_output=True, text=True, timeout=10).stdout
    except (OSError, subprocess.SubprocessError) as error:
        log(f"Couldn't ask pw-cli for PipeWire's nodes: {error}")
        return None
    return f'node.name = "{name}"' in listing


_echo_cancel_missing = False  # said once per outage


def record_command(mic, exists=node_exists):
    """
    Records the microphone. Echo cancellation's source is checked for first, as it is missing until PipeWire has loaded
    the drop-in (or if that failed): then the default microphone is recorded, which is what echo cancellation would
    have listened to.
    """
    global _echo_cancel_missing
    if mic == ECHO_CANCEL_SOURCE:
        if exists(mic) is False:
            if not _echo_cancel_missing:
                log(f"PipeWire has no {mic} (echo cancellation); listening on the default microphone instead.")
            _echo_cancel_missing = True
            mic = ""
        elif _echo_cancel_missing:
            log(f"{mic} (echo cancellation) is back; listening on it.")
            _echo_cancel_missing = False
    return [*pw_record_command(), *(["--target", mic] if mic else []), "-"]


def reference_command():
    """Records what the default sink is playing: its monitor."""
    return [*pw_record_command(), "-P", "{ stream.capture.sink = true }", "-"]


def trim_buffers(model):
    """
    Cuts openWakeWord 0.6.0's buffer of raw audio from 10 s to 1 s. Each frame it copies the whole buffer into a list
    to take the last 0.11 s of it, which was over a quarter of what listening cost on the Pi (7.2 ms a frame, 5.2 ms
    trimmed); nothing reads further back, so the scores are the same. Models without the buffer are left alone.
    """
    from collections import deque

    preprocessor = getattr(model, "preprocessor", None)
    buffer = getattr(preprocessor, "raw_data_buffer", None)
    if isinstance(buffer, deque):
        preprocessor.raw_data_buffer = deque(buffer, maxlen=RATE)  # reset() clears it, keeping the length


def load_model(name):
    import openwakeword
    import openwakeword.utils

    path = os.path.expanduser(name)
    custom = os.path.isfile(path)
    # The package ships without models: this fetches what is missing (the named model, and the two every model needs).
    openwakeword.utils.download_models([os.path.basename(path) if custom else name])
    # ONNX unless the model is a .tflite file: tflite-runtime isn't available for newer Pythons.
    framework = "tflite" if custom and path.endswith(".tflite") else "onnx"
    model = openwakeword.Model(wakeword_models=[path if custom else name], inference_framework=framework)
    trim_buffers(model)
    return model


def reference_down(buffer, message):
    """Says why the reference isn't running, once per outage."""
    buffer.running = False
    if not buffer.down:
        buffer.down = True
        log(message)


def watch_reference(stream, buffer, now=time.monotonic):
    """
    Keeps what the Pi plays in the buffer, until the stream ends. Nothing more: the model only listens to it on a wake.
    """
    try:
        while True:
            frame = read_frame(stream, WAKE_BYTES)
            at = now()
            buffer.running = True
            if buffer.down:
                buffer.down = False
                log("The reference started again.")
            buffer.add(at, frame)
    except StreamEnded:
        reference_down(buffer, "The reference recording stopped; carrying on without it.")
    except Exception as error:
        reference_down(buffer, f"The reference failed, carrying on without it: {type(error).__name__}: {error}")


def heard_in_reference(buffer, model, woke_at, threshold):
    """
    The (time, score) of the frame the model scores best, at or above the threshold, in what the Pi played from
    REFERENCE_BEFORE seconds before a wake at woke_at to REFERENCE_AFTER seconds after, or None. The model must be fresh
    (just loaded or reset); it is fed from REFERENCE_WARM_UP seconds earlier still, and isn't run at all if the Pi
    played silence, which leaves it fresh. Whether it was run.
    """
    import numpy as np

    start, end = woke_at - REFERENCE_BEFORE, woke_at + REFERENCE_AFTER
    frames = buffer.between(start - REFERENCE_WARM_UP, end)
    window = [(at, np.frombuffer(frame, dtype=np.int16)) for at, frame in frames if at >= start]
    if all(np.abs(samples.astype(np.int32)).max(initial=0) < SILENT for _, samples in window):
        return None, False
    best = None
    for at, frame in frames:
        value = max(model.predict(np.frombuffer(frame, dtype=np.int16)).values())
        if at >= start and value >= threshold and (best is None or value > best[1]):
            best = (at, value)
    return best, True


class Reference:
    """
    Keeps what the Pi plays, on a thread, and checks it with a model of its own when the microphone wakes. start()
    does nothing while the thread is running, so it can be called again to bring it back.
    """

    def __init__(self, config):
        self.buffer = evidence.ReferenceBuffer(REFERENCE_KEPT_SECONDS)
        self._threshold = config.threshold
        self._recorder = None
        self._thread = None
        # The model is reset after each check, on a thread of its own, so the next wake doesn't wait the 0.2 s that
        # takes on the Pi. The lock keeps the two apart; a check that finds it isn't fresh yet resets it itself.
        self._lock = threading.Lock()
        self._fresh = True  # as loaded
        try:
            self._model = load_model(config.model)
        except Exception as error:
            self._model = None
            reference_down(self.buffer, f"Couldn't load the reference model: {type(error).__name__}: {error}")

    def start(self):
        if self._model is None or (self._thread and self._thread.is_alive()):
            return
        try:
            self._recorder = subprocess.Popen(reference_command(), stdout=subprocess.PIPE)
        except Exception as error:
            reference_down(self.buffer, f"Couldn't start the reference: {type(error).__name__}: {error}")
            return
        self._thread = threading.Thread(target=self._watch, args=(self._recorder,), name="reference", daemon=True)
        self._thread.start()

    def _watch(self, recorder):
        watch_reference(recorder.stdout, self.buffer)
        recorder.kill()
        recorder.wait()

    def check(self, woke_at):
        """What the note says of the reference for a wake at woke_at, and why it rules the wake out (or None)."""
        if self._model is None:
            return "off", None
        try:
            with self._lock:
                if not self._fresh:
                    self._model.reset()
                    self._fresh = True
                best, ran = heard_in_reference(self.buffer, self._model, woke_at, self._threshold)
                self._fresh = not ran
        except Exception as error:
            self._fresh = False
            log(f"The reference check failed, so the wake isn't checked: {type(error).__name__}: {error}")
            return "off", None
        finally:
            if not self._fresh:
                threading.Thread(target=self._reset, name="reference reset", daemon=True).start()
        if best is None:
            return "none" if self.buffer.running else "off", None
        return f"{best[1]:.2f}", f"reference {best[1]:.2f} at {best[0] - woke_at:+.1f} s"

    def _reset(self):
        try:
            with self._lock:
                if not self._fresh:
                    self._model.reset()
                    self._fresh = True
        except Exception as error:
            log(f"Couldn't reset the reference model: {type(error).__name__}: {error}")

    def kill(self):
        if self._recorder:
            self._recorder.kill()


def main(sleep=time.sleep):
    config = load_config(os.path.expanduser(CONFIG_PATH))
    if not config.voice:
        log("Voice isn't on in config.ini; not listening.")
        return 0

    if config.model == DEFAULT_MODEL and not os.path.isfile(os.path.expanduser(DEFAULT_MODEL)):
        log(f"{DEFAULT_MODEL} isn't there; listening for {FALLBACK_MODEL} instead.")
        config = config._replace(model=FALLBACK_MODEL)

    try:
        model = load_model(config.model)  # also downloads the VAD's model
        from openwakeword.vad import VAD

        is_speech = SileroSpeech(VAD(), config.vad_threshold)
    except Exception as error:
        log(f"Couldn't load the wake word model {config.model}: {type(error).__name__}: {error}")
        log(f"Run install.sh again if something is missing. Trying again in {LOAD_RETRY_SECONDS} s.")
        sleep(LOAD_RETRY_SECONDS)  # so systemd doesn't restart it over and over
        return 1

    reference = Reference(config) if config.reference else None
    try:
        while True:
            try:
                if reference:
                    reference.start()  # again, if it stopped: PipeWire restarting ends both recordings
                command = record_command(config.mic)
                with subprocess.Popen(command, stdout=subprocess.PIPE) as recorder:
                    log(f"Listening for {config.model} (threshold {config.threshold}).")
                    try:
                        listen(recorder.stdout, model, is_speech, config, reference)
                    finally:
                        recorder.kill()
            except StreamEnded:
                log(f"pw-record stopped; restarting in {RESTART_SECONDS} s.")
            except OSError as error:
                log(f"{error}; restarting in {RESTART_SECONDS} s.")
            time.sleep(RESTART_SECONDS)
            model.reset()
    finally:
        if reference:
            reference.kill()


if __name__ == "__main__":
    sys.exit(main())
