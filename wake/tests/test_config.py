import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

import baird_wake  # noqa: E402


def load(tmp_path, text):
    ini = tmp_path / "config.ini"
    ini.write_text(text)
    return baird_wake.load_config(str(ini))


def test_config_reads_new_keys(tmp_path):
    config = load(tmp_path, "[Baird]\nWakePatienceFrames=5\nWakeVadGate=0\nVoiceKeepRecordings=on\nWakeReference=off\n")
    assert (config.patience, config.vad_gate, config.keep, config.reference) == (5, 0, True, False)


def test_the_new_keys_have_defaults(tmp_path):
    config = load(tmp_path, "[Baird]\n")
    assert (config.patience, config.vad_gate, config.keep, config.reference) == (3, 0.5, False, True)
