import sys
import wave
from datetime import datetime, timedelta
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

import evidence  # noqa: E402

FRAME = 2560  # 80 ms
STAMP = datetime(2026, 12, 29, 20, 15, 3, 45678)


def test_preroll_keeps_only_the_newest_two_seconds():
    preroll = evidence.PreRoll(2)
    frames = [bytes([number]) * FRAME for number in range(3 * 16000 * 2 // FRAME + 1)]  # just over 3 s
    for frame in frames:
        preroll.add(frame)
    assert len(preroll.audio()) == 2 * 16000 * 2
    assert preroll.audio().endswith(frames[-1])


def test_sustained_needs_three_frames_in_a_row():
    sustained = evidence.Sustained(3)
    fed = [sustained.feed(score, 0.5) for score in [0.9, 0.9, 0.2, 0.9, 0.9, 0.9]]
    assert fed == [False, False, False, False, False, True]


def test_sustained_starts_over_after_a_reset():
    sustained = evidence.Sustained(2)
    sustained.feed(0.9, 0.5)
    sustained.reset()
    assert sustained.feed(0.9, 0.5) is False
    assert sustained.feed(0.5, 0.5) is True


def test_keep_writes_wav_and_note(tmp_path):
    directory = tmp_path / "samples"
    note = {"mic score": "0.81", "decision": "ignored: reference 0.77 at -0.4 s"}
    evidence.keep(str(directory), STAMP, b"\x01\x02" * 100, note)
    assert sorted(path.name for path in directory.iterdir()) == [
        "20261229-201503-045-mic.txt",
        "20261229-201503-045-mic.wav",
    ]
    assert (directory / "20261229-201503-045-mic.txt").read_text() == (
        "mic score: 0.81\ndecision: ignored: reference 0.77 at -0.4 s\n"
    )
    with wave.open(str(directory / "20261229-201503-045-mic.wav")) as file:
        assert (file.getframerate(), file.getnchannels(), file.getsampwidth()) == (16000, 1, 2)
        assert file.readframes(file.getnframes()) == b"\x01\x02" * 100


def test_keep_caps_across_writers(tmp_path):
    names = []
    for number in range(1001):
        stamp = STAMP - timedelta(seconds=1001 - number)
        names.append(f"{stamp:%Y%m%d-%H%M%S}-000-{'wake' if number % 2 == 0 else 'mic'}")
        (tmp_path / f"{names[-1]}.wav").write_bytes(b"")
        (tmp_path / f"{names[-1]}.txt").write_text("")
    evidence.keep(str(tmp_path), STAMP, b"", {})
    assert len(list(tmp_path.glob("*.wav"))) == 1000
    assert len(list(tmp_path.glob("*.txt"))) == 1000
    for gone in names[:2]:
        assert not (tmp_path / f"{gone}.wav").exists() and not (tmp_path / f"{gone}.txt").exists()
    assert (tmp_path / f"{names[2]}.wav").exists()


def test_keep_never_raises(tmp_path, capsys):
    not_a_directory = tmp_path / "file"
    not_a_directory.write_text("")
    assert evidence.keep(str(not_a_directory), STAMP, b"", {}) is None
    assert capsys.readouterr().out.startswith("[wake] ")


def test_a_full_disk_leaves_nothing_half_written(tmp_path, monkeypatch):
    def full(*args):
        raise OSError(28, "No space left on device")

    monkeypatch.setattr(wave.Wave_write, "writeframes", full)
    assert evidence.keep(str(tmp_path), STAMP, b"\x00\x00", {}) is None
    assert list(tmp_path.iterdir()) == []
