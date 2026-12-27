import io
import sys
import wave
from pathlib import Path

import pytest

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

import baird_wake  # noqa: E402

CONFIG = baird_wake.Config(True, "hey_jarvis", 0.5, 300, 8, 1, "")
SPEECH, SILENCE = b"\x01" * 960, bytes(960)


def lines(audio, heard):
    return baird_wake.request(io.BytesIO(audio), lambda frame: frame == SPEECH, CONFIG, str(heard))


def test_a_request_is_recorded_as_16khz_mono_16_bit_wav(tmp_path):
    heard = tmp_path / "voice" / "heard.wav"
    assert list(lines(SPEECH * 10 + SILENCE * 50, heard)) == ["woke", f"heard {heard}"]
    with wave.open(str(heard)) as file:
        assert (file.getframerate(), file.getnchannels(), file.getsampwidth()) == (16000, 1, 2)
        assert file.readframes(file.getnframes()) == SPEECH * 10 + SILENCE * 10


def test_nobody_speaking_is_nothing(tmp_path):
    heard = tmp_path / "heard.wav"
    assert list(lines(SILENCE * 50, heard)) == ["woke", "nothing"]
    assert not heard.exists()


def test_the_microphone_stopping_mid_request_still_says_nothing(tmp_path):
    request = lines(SPEECH * 3, tmp_path / "heard.wav")
    assert [next(request), next(request)] == ["woke", "nothing"]
    with pytest.raises(baird_wake.StreamEnded):
        next(request)
