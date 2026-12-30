import io
import sys
import wave
from pathlib import Path

import pytest

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

import baird_wake  # noqa: E402

pytest.importorskip("numpy")

CONFIG = baird_wake.Config(True, "hey_jarvis", 0.5, 300, 8, 1, "")
FRAME = baird_wake.WAKE_BYTES
COOLDOWN = baird_wake.COOLDOWN_FRAMES


class Model:
    """Scores the given frames in turn, then 0.1."""

    def __init__(self, *scores):
        self.scores = list(scores)
        self.resets = 0

    def predict(self, frame):
        return {"hey_jarvis": self.scores.pop(0) if self.scores else 0.1}

    def reset(self):
        self.resets += 1


class Vad:
    def __init__(self, speech):
        self.speech = speech
        self.calls = []

    def __call__(self, frame, threshold=None):
        self.calls.append((len(frame), threshold))
        return self.speech(frame, threshold)

    def reset(self):
        self.calls.append("reset")


@pytest.fixture
def sent(monkeypatch, tmp_path):
    """The lines sent to Baird, one list per wake."""
    monkeypatch.setattr(baird_wake, "AUDIO_DIR", str(tmp_path / "voice"))
    monkeypatch.setattr(baird_wake, "SAMPLES_DIR", str(tmp_path / "samples"))
    wakes = []
    monkeypatch.setattr(baird_wake, "send", lambda path, lines: wakes.append(list(lines)) or True)
    return wakes


def listen(model, vad, config=CONFIG, audio=bytes(FRAME * (4 + COOLDOWN + 100))):
    with pytest.raises(baird_wake.StreamEnded):
        baird_wake.listen(io.BytesIO(audio), model, vad, config)


def quiet():
    return Vad(lambda frame, threshold: False)


def gate_only():
    """Speech when the wake gate asks (it names a threshold), silence while recording."""
    return Vad(lambda frame, threshold: threshold is not None)


def note(tmp_path):
    [path] = (tmp_path / "samples").glob("*-mic.txt")
    return dict(line.split(": ", 1) for line in path.read_text().splitlines())


def kept_seconds(tmp_path):
    [path] = (tmp_path / "samples").glob("*-mic.wav")
    with wave.open(str(path)) as file:
        return file.getnframes() / 16000


def test_listen_ignores_a_one_frame_blip(sent):
    model = Model(0.9)
    listen(model, gate_only())
    assert sent == [] and model.resets == 0


def test_listen_needs_speech_when_vad_gate_set(sent):
    model, vad = Model(0.9, 0.9, 0.9), quiet()
    listen(model, vad)
    assert sent == []
    assert vad.calls == ["reset"] + [(960, 0.5)] * 8  # all there is of the pre-roll, three frames
    assert model.resets == 1 and model.scores == []


def test_a_spoken_wake_is_sent_with_a_fresh_vad_for_the_recording(sent):
    vad = gate_only()
    listen(Model(0.9, 0.9, 0.9), vad)
    assert sent == [["woke", "nothing"]]
    assert vad.calls[:4] == ["reset", (960, 0.5), "reset", (960, None)]  # the gate stops at the first speech


class LookBack:
    """A gate VAD that notes what the gate feeds it, and takes chunks of one byte value for speech."""

    def __init__(self, speech_byte):
        self.speech = bytes([speech_byte]) * baird_wake.VAD_BYTES
        self.fed = []

    def __call__(self, frame, threshold=None):
        if threshold is None:
            return False  # the recording
        self.fed.append(frame)
        return frame == self.speech

    def reset(self):
        pass


def numbered_wake():
    """A wake on frames 18 to 20 (1.6 s in), each frame filled with its own number."""
    audio = b"".join(bytes([number]) * FRAME for number in range(1, 21)) + bytes(FRAME * (COOLDOWN + 100))
    return Model(*[0.1] * 17, 0.9, 0.9, 0.9), audio


def test_the_gate_looks_back_through_the_last_second_in_order(sent):
    model, audio = numbered_wake()
    vad = LookBack(12)  # said about half a second before the sustained frames
    listen(model, vad, audio=audio)
    assert len(sent) == 1
    heard = b"".join(vad.fed)
    wake_end = FRAME * 20
    start = wake_end - 33 * baird_wake.VAD_BYTES  # 0.99 s, whole chunks
    assert heard == audio[start:start + len(heard)]  # in order, from a second back
    assert vad.fed[-1] == vad.speech


def test_speech_more_than_a_second_back_does_not_count(sent):
    model, audio = numbered_wake()
    vad = LookBack(3)
    listen(model, vad, audio=audio)
    assert sent == []
    assert b"".join(vad.fed) == audio[FRAME * 20 - 33 * baird_wake.VAD_BYTES:FRAME * 20]


def test_a_vad_gate_of_zero_skips_it(sent):
    listen(Model(0.9, 0.9, 0.9), quiet(), CONFIG._replace(vad_gate=0))
    assert len(sent) == 1


def test_nothing_is_kept_unless_asked(sent, tmp_path):
    listen(Model(0.9, 0.9, 0.9), gate_only())
    assert not (tmp_path / "samples").exists()


def test_an_accepted_wake_is_kept_with_what_came_before(sent, tmp_path):
    listen(Model(0.1, 0.6, 0.9, 0.7), gate_only(), CONFIG._replace(keep=True))
    kept = note(tmp_path)
    assert kept.pop("time")
    assert kept == {
        "mic score": "0.90",
        "reference score": "n/a",
        "decision": "accepted",
        "recording": "1.0 s",
        "ended by": "no speech",
    }
    assert kept_seconds(tmp_path) == pytest.approx(4 * 0.08 + 1.02)


@pytest.mark.parametrize("speaking, ended", [(lambda n: n <= 30, "silence"), (lambda n: True, "cap")])
def test_the_note_says_how_the_recording_ended(sent, tmp_path, speaking, ended):
    recorded = []

    def speech(frame, threshold):
        if threshold is None:
            recorded.append(frame)
            return speaking(len(recorded))
        return True

    listen(Model(0.9, 0.9, 0.9), Vad(speech), CONFIG._replace(keep=True, max_s=2), bytes(FRAME * 200))
    assert note(tmp_path)["ended by"] == ended
    assert sent[0][1].startswith("heard ")


def test_an_ignored_wake_is_kept_with_why(sent, tmp_path):
    listen(Model(0.9, 0.9, 0.9), quiet(), CONFIG._replace(keep=True))
    kept = note(tmp_path)
    assert (kept["decision"], kept["recording"], kept["ended by"]) == ("ignored: no speech", "0.0 s", "n/a")
    assert kept_seconds(tmp_path) == pytest.approx(3 * 0.08)


def test_a_wake_baird_could_not_hear_of_says_so(sent, tmp_path, monkeypatch):
    monkeypatch.setattr(baird_wake, "send", lambda path, lines: False)
    listen(Model(0.9, 0.9, 0.9), gate_only(), CONFIG._replace(keep=True))
    assert note(tmp_path)["decision"] == "ignored: Baird isn't listening"


def test_the_microphone_stopping_mid_recording_still_keeps_the_wake(sent, tmp_path):
    listen(Model(0.9, 0.9, 0.9), gate_only(), CONFIG._replace(keep=True), bytes(FRAME * 4))
    assert note(tmp_path)["ended by"] == "microphone stopped"


def test_an_unwritable_samples_directory_does_not_stop_the_wake(sent, tmp_path):
    (tmp_path / "samples").write_text("")
    model = Model(0.9, 0.9, 0.9)
    listen(model, gate_only(), CONFIG._replace(keep=True))
    assert sent == [["woke", "nothing"]] and model.resets == 1


class Preprocessor:
    """openWakeWord's AudioFeatures, as far as trim_buffers is concerned."""

    def __init__(self):
        from collections import deque

        self.raw_data_buffer = deque(range(20000), maxlen=16000 * 10)


def test_the_models_raw_audio_buffer_is_cut_to_what_it_reads():
    model = Model()
    model.preprocessor = Preprocessor()
    baird_wake.trim_buffers(model)
    buffer = model.preprocessor.raw_data_buffer
    assert buffer.maxlen == baird_wake.RATE and list(buffer) == list(range(20000 - baird_wake.RATE, 20000))


def test_a_model_without_that_buffer_is_left_alone():
    model = Model()
    baird_wake.trim_buffers(model)
    assert not hasattr(model, "preprocessor")


def test_load_model_trims_the_buffer(monkeypatch):
    import types

    package = types.ModuleType("openwakeword")
    package.utils = types.ModuleType("openwakeword.utils")
    package.utils.download_models = lambda names: None

    def made(**kwargs):
        model = Model()
        model.preprocessor = Preprocessor()
        return model

    package.Model = made
    monkeypatch.setitem(sys.modules, "openwakeword", package)
    monkeypatch.setitem(sys.modules, "openwakeword.utils", package.utils)
    assert baird_wake.load_model("hey_jarvis").preprocessor.raw_data_buffer.maxlen == baird_wake.RATE


def test_a_trimmed_model_scores_exactly_as_before():
    """With the real openWakeWord, over more than the 10 s its buffer held: the trim changes nothing but the cost."""
    openwakeword = pytest.importorskip("openwakeword")
    import numpy as np

    try:
        plain, trimmed = (openwakeword.Model(wakeword_models=["hey_jarvis"], inference_framework="onnx") for _ in range(2))
    except Exception as error:  # the models aren't downloaded
        pytest.skip(f"no openWakeWord models: {error}")
    baird_wake.trim_buffers(trimmed)
    for model in (plain, trimmed):
        model.preprocessor.feature_buffer = plain.preprocessor.feature_buffer.copy()  # it starts from random audio
    random = np.random.default_rng(7)
    audio = (np.sin(np.arange(14 * 16000) / 9) * 3000 + random.normal(0, 800, 14 * 16000)).astype(np.int16)
    for start in range(0, len(audio), 1280):
        frame = audio[start:start + 1280]
        assert plain.predict(frame) == trimmed.predict(frame)
    assert len(trimmed.preprocessor.raw_data_buffer) < len(plain.preprocessor.raw_data_buffer)
