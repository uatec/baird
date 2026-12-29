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
    assert vad.calls == ["reset", (960, 0.5), (960, 0.5), (960, 0.5)]
    assert model.resets == 1 and model.scores == []


def test_a_spoken_wake_is_sent_with_a_fresh_vad_for_the_recording(sent):
    vad = gate_only()
    listen(Model(0.9, 0.9, 0.9), vad)
    assert sent == [["woke", "nothing"]]
    assert vad.calls[:6] == ["reset", (960, 0.5), (960, 0.5), (960, 0.5), "reset", (960, None)]


def test_the_gate_takes_the_end_of_any_sustained_frame(sent):
    loud = b"\x01" * 960
    audio = bytes(FRAME * 2 - 960) + loud + bytes(FRAME * (2 + COOLDOWN + 100))
    listen(Model(0.9, 0.9, 0.9), Vad(lambda frame, threshold: threshold is not None and frame == loud), audio=audio)
    assert len(sent) == 1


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
