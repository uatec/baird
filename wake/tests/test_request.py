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


def test_the_microphone_stopping_mid_request_still_says_nothing(tmp_path):
    request = lines(SPEECH * 3, tmp_path)
    assert [next(request), next(request)] == ["woke", "nothing"]
    with pytest.raises(baird_wake.StreamEnded):
        next(request)


def test_a_model_that_will_not_load_is_logged_and_waits_before_failing(monkeypatch, capsys):
    def broken(name):
        raise RuntimeError("no model")

    monkeypatch.setitem(sys.modules, "webrtcvad", type(sys)("webrtcvad"))
    monkeypatch.setattr(baird_wake, "load_config", lambda path: CONFIG)
    monkeypatch.setattr(baird_wake, "load_model", broken)
    slept = []

    assert baird_wake.main(sleep=slept.append) == 1
    assert slept == [600]
    out = capsys.readouterr().out
    assert out.startswith("[wake] ") and "no model" in out


def test_a_missing_vad_package_waits_before_failing(monkeypatch, capsys):
    monkeypatch.setitem(sys.modules, "webrtcvad", None)  # makes the import fail
    monkeypatch.setattr(baird_wake, "load_config", lambda path: CONFIG)
    slept = []

    assert baird_wake.main(sleep=slept.append) == 1
    assert slept == [600]
    assert capsys.readouterr().out.startswith("[wake] ")
