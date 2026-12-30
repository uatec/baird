import io
import sys
import wave
from pathlib import Path

import pytest

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

import baird_wake  # noqa: E402

CONFIG = baird_wake.Config(True, "hey_jarvis", 0.5, 300, 8, 1, "")
SPEECH, SILENCE = b"\x01" * 960, bytes(960)


def lines(audio, directory):
    return baird_wake.request(io.BytesIO(audio), lambda frame: frame == SPEECH, CONFIG, str(directory))


def test_a_request_is_recorded_as_16khz_mono_16_bit_wav(tmp_path):
    directory = tmp_path / "voice"
    woke, heard = lines(SPEECH * 30 + SILENCE * 50, directory)
    path = Path(heard.removeprefix("heard "))
    assert woke == "woke" and heard.startswith("heard ")
    assert path.parent == directory and path.name.startswith("heard-") and path.suffix == ".wav"
    assert list(directory.iterdir()) == [path]
    with wave.open(str(path)) as file:
        assert (file.getframerate(), file.getnchannels(), file.getsampwidth()) == (16000, 1, 2)
        assert file.readframes(file.getnframes()) == SPEECH * 30 + SILENCE * 10


def test_each_wake_gets_its_own_file(tmp_path):
    audio = SPEECH * 30 + SILENCE * 50
    first, second = list(lines(audio, tmp_path))[1], list(lines(audio, tmp_path))[1]
    assert first != second
    assert len(list(tmp_path.iterdir())) == 2


def test_nobody_speaking_is_nothing(tmp_path):
    assert list(lines(SILENCE * 50, tmp_path)) == ["woke", "nothing"]
    assert list(tmp_path.iterdir()) == []


def test_the_lead_in_is_not_taken_for_speech(tmp_path):
    request = baird_wake.request(
        io.BytesIO(SILENCE * 50), lambda frame: frame == SPEECH, CONFIG, str(tmp_path), lead_in=SPEECH * 50
    )
    assert list(request) == ["woke", "nothing"]
    assert list(tmp_path.iterdir()) == []


def test_the_microphone_stopping_mid_request_still_says_nothing(tmp_path):
    request = lines(SPEECH * 3, tmp_path)
    assert [next(request), next(request)] == ["woke", "nothing"]
    with pytest.raises(baird_wake.StreamEnded):
        next(request)


def fail_to_start(monkeypatch):
    monkeypatch.setattr(baird_wake, "load_config", lambda path: CONFIG)
    slept = []
    assert baird_wake.main(sleep=slept.append) == 1
    assert slept == [600]


def test_a_model_that_will_not_load_is_logged_and_waits_before_failing(monkeypatch, capsys):
    def broken(name):
        raise RuntimeError("no model")

    monkeypatch.setattr(baird_wake, "load_model", broken)
    fail_to_start(monkeypatch)
    out = capsys.readouterr().out
    assert out.startswith("[wake] ") and "no model" in out


def test_a_vad_that_will_not_load_waits_before_failing(monkeypatch, capsys):
    monkeypatch.setitem(sys.modules, "openwakeword.vad", None)  # makes the import fail
    monkeypatch.setattr(baird_wake, "load_model", lambda name: object())
    fail_to_start(monkeypatch)
    assert capsys.readouterr().out.startswith("[wake] ")


class FakeVad:
    def __init__(self, *probabilities):
        self.probabilities = iter(probabilities)
        self.fed = []
        self.resets = 0

    def predict(self, samples):
        self.fed.append((samples.dtype.name, len(samples)))
        return next(self.probabilities)

    def reset_states(self):
        self.resets += 1


def test_a_frame_is_speech_from_the_threshold_up():
    pytest.importorskip("numpy")
    vad = FakeVad(0.49, 0.5, 0.9)
    speech = baird_wake.SileroSpeech(vad, 0.5)
    assert [speech(SILENCE) for _ in range(3)] == [False, True, True]
    assert vad.fed[0] == ("int16", 480)


def test_the_vad_forgets_the_last_request_before_the_next(monkeypatch, tmp_path):
    pytest.importorskip("numpy")

    class Model:
        def predict(self, frame):
            return {"hey_jarvis": 0.9}

        def reset(self):
            pass

    vad = FakeVad()
    resets = []
    monkeypatch.setattr(baird_wake, "send", lambda path, lines: resets.append(vad.resets))
    frames = io.BytesIO(bytes(baird_wake.WAKE_BYTES * (2 + 2 * baird_wake.COOLDOWN_FRAMES)))
    with pytest.raises(baird_wake.StreamEnded):
        baird_wake.listen(frames, Model(), baird_wake.SileroSpeech(vad, 0.5), CONFIG._replace(vad_gate=0))
    assert resets == [1, 2]
