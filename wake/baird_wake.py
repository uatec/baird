#!/usr/bin/env python3
"""
The wake-word service: listens to the microphone for the wake word, records what is said next and tells Baird over
~/.baird/voice.sock. One connection per wake, carrying "woke" and then "heard <wav path>" or "nothing".

openwakeword (which also brings the Silero voice activity detector) and numpy are imported where they are used, so the rest can be tested without them.
"""
import configparser
import os
import socket
import subprocess
import sys
import time
import uuid
import wave
from typing import NamedTuple

from endpoint import Endpointer

CONFIG_PATH = "~/.baird/config.ini"
SOCKET_PATH = "~/.baird/voice.sock"
AUDIO_DIR = "~/.baird/voice"

RATE = 16000
WAKE_BYTES = 1280 * 2  # 80 ms of 16-bit mono, what openWakeWord takes
VAD_MS = 30
VAD_BYTES = RATE * VAD_MS // 1000 * 2
COOLDOWN_FRAMES = 25  # 2 s of wake frames
RESTART_SECONDS = 2
LOAD_RETRY_SECONDS = 600


class Config(NamedTuple):
    voice: bool
    model: str
    threshold: float
    silence_ms: int
    max_s: float
    no_speech_s: float
    mic: str
    vad_threshold: float = 0.5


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

    return Config(
        voice=text("Voice", "").lower() == "on",
        model=text("WakeModel", "hey_jarvis"),
        threshold=number("WakeThreshold", 0.5, float),
        silence_ms=number("WakeSilenceMs", 600, int),
        max_s=number("WakeMaxSeconds", 6, float),
        no_speech_s=number("WakeNoSpeechSeconds", 4, float),
        mic=text("WakeMic", ""),
        vad_threshold=number("WakeVadThreshold", 0.5, float),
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

    def __call__(self, frame):
        import numpy as np

        return bool(self._vad.predict(np.frombuffer(frame, dtype=np.int16)) >= self._threshold)

    def reset(self):
        """The VAD carries state from frame to frame: called between requests."""
        self._vad.reset_states()


def record(stream, is_speech, config):
    """The audio of the request that follows the wake word, or None if nobody spoke."""
    endpointer = Endpointer(config.silence_ms, config.max_s, config.no_speech_s, VAD_MS)
    audio = bytearray()
    while True:
        frame = read_frame(stream, VAD_BYTES)
        audio += frame
        result = endpointer.feed(is_speech(frame))
        if result:
            return bytes(audio) if result == "done" else None


def write_wav(path, audio):
    os.makedirs(os.path.dirname(path), mode=0o700, exist_ok=True)
    partial = path + ".part"
    with wave.open(partial, "wb") as file:
        file.setnchannels(1)
        file.setsampwidth(2)
        file.setframerate(RATE)
        file.writeframes(audio)
    os.replace(partial, path)


def request(stream, is_speech, config, audio_dir):
    """The lines of one wake, recording the request between the first and the second."""
    yield "woke"
    try:
        audio = record(stream, is_speech, config)
        if audio is not None:
            # A new name each time: Baird deletes a recording when it has finished with it, which may be after the next.
            heard_path = os.path.join(audio_dir, f"heard-{uuid.uuid4().hex}.wav")
            write_wav(heard_path, audio)
    except (StreamEnded, OSError):
        yield "nothing"  # so Baird turns the sound back up now
        raise
    log("Nothing heard." if audio is None else f"Heard {len(audio) / (RATE * 2):.1f} s.")
    yield "nothing" if audio is None else f"heard {heard_path}"


def listen(stream, model, is_speech, config):
    import numpy as np

    def score():
        frame = np.frombuffer(read_frame(stream, WAKE_BYTES), dtype=np.int16)
        return max(model.predict(frame).values())

    while True:
        woke = score()
        if woke < config.threshold:
            continue
        log(f"Woke, score {woke:.2f}.")
        is_speech.reset()
        send(os.path.expanduser(SOCKET_PATH),
             request(stream, is_speech, config, os.path.expanduser(AUDIO_DIR)))
        # Keep reading, so no stale audio queues up, and keep feeding the model, so the wake word leaves its buffers.
        for _ in range(COOLDOWN_FRAMES):
            score()
        model.reset()


def record_command(mic):
    command = ["pw-record", "--rate", str(RATE), "--channels", "1", "--format", "s16"]
    # PipeWire 1.4 and later put an AU header in front of the samples on stdout unless told --raw; earlier ones don't
    # have the option.
    try:
        if "--raw" in subprocess.run(["pw-record", "--help"], capture_output=True, text=True, timeout=10).stdout:
            command.append("--raw")
    except (OSError, subprocess.SubprocessError) as error:
        log(f"Couldn't ask pw-record for its options: {error}")
    if mic:
        command += ["--target", mic]
    return [*command, "-"]


def load_model(name):
    import openwakeword
    import openwakeword.utils

    path = os.path.expanduser(name)
    custom = os.path.isfile(path)
    # The package ships without models: this fetches what is missing (the named model, and the two every model needs).
    openwakeword.utils.download_models([os.path.basename(path) if custom else name])
    # ONNX unless the model is a .tflite file: tflite-runtime isn't available for newer Pythons.
    framework = "tflite" if custom and path.endswith(".tflite") else "onnx"
    return openwakeword.Model(wakeword_models=[path if custom else name], inference_framework=framework)


def main(sleep=time.sleep):
    config = load_config(os.path.expanduser(CONFIG_PATH))
    if not config.voice:
        log("Voice isn't on in config.ini; not listening.")
        return 0

    try:
        model = load_model(config.model)  # also downloads the VAD's model
        from openwakeword.vad import VAD

        is_speech = SileroSpeech(VAD(), config.vad_threshold)
    except Exception as error:
        log(f"Couldn't load the wake word model {config.model}: {type(error).__name__}: {error}")
        log(f"Run install.sh again if something is missing. Trying again in {LOAD_RETRY_SECONDS} s.")
        sleep(LOAD_RETRY_SECONDS)  # so systemd doesn't restart it over and over
        return 1

    while True:
        try:
            command = record_command(config.mic)
            with subprocess.Popen(command, stdout=subprocess.PIPE) as recorder:
                log(f"Listening for {config.model} (threshold {config.threshold}).")
                try:
                    listen(recorder.stdout, model, is_speech, config)
                finally:
                    recorder.kill()
        except StreamEnded:
            log(f"pw-record stopped; restarting in {RESTART_SECONDS} s.")
        except OSError as error:
            log(f"{error}; restarting in {RESTART_SECONDS} s.")
        time.sleep(RESTART_SECONDS)
        model.reset()


if __name__ == "__main__":
    sys.exit(main())
