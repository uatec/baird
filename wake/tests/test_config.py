import sys
from pathlib import Path
import subprocess

import pytest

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


def test_echo_cancel_is_off_by_default(tmp_path):
    config = load(tmp_path, "[Baird]\nVoice=on\n")
    assert (config.echo_cancel, config.mic) == (False, "")


def test_echo_cancel_picks_its_source(tmp_path):
    assert load(tmp_path, "[Baird]\nVoiceEchoCancel=on\n").mic == "baird-voice-in"
    assert load(tmp_path, '[baird]\n voiceechocancel = "On"\n').echo_cancel is True
    # An explicit WakeMic wins.
    config = load(tmp_path, "[Baird]\nVoiceEchoCancel=on\nWakeMic=usb mic\n")
    assert (config.echo_cancel, config.mic) == (True, "usb mic")
    assert load(tmp_path, "[Baird]\nVoiceEchoCancel=off\n").mic == ""


def mic_of(command):
    return command[command.index("--target") + 1] if "--target" in command else ""


def test_the_echo_cancel_source_is_used_when_it_is_there(monkeypatch):
    monkeypatch.setattr(baird_wake, "pw_record_command", lambda: ["pw-record"])
    assert mic_of(baird_wake.record_command("baird-voice-in", exists=lambda name: True)) == "baird-voice-in"


def test_a_missing_echo_cancel_source_falls_back_to_the_default_mic_and_says_so_once(monkeypatch, capsys):
    monkeypatch.setattr(baird_wake, "pw_record_command", lambda: ["pw-record"])
    monkeypatch.setattr(baird_wake, "_echo_cancel_missing", False)
    missing = lambda name: False  # noqa: E731
    assert mic_of(baird_wake.record_command("baird-voice-in", exists=missing)) == ""
    assert mic_of(baird_wake.record_command("baird-voice-in", exists=missing)) == ""
    assert capsys.readouterr().out.count("baird-voice-in") == 1
    # Back again: used, and said so; a later outage is said again.
    assert mic_of(baird_wake.record_command("baird-voice-in", exists=lambda name: True)) == "baird-voice-in"
    assert mic_of(baird_wake.record_command("baird-voice-in", exists=missing)) == ""
    assert capsys.readouterr().out.count("baird-voice-in") == 2


def test_other_mics_are_not_looked_up(monkeypatch):
    monkeypatch.setattr(baird_wake, "pw_record_command", lambda: ["pw-record"])

    def never(name):
        raise AssertionError("looked up")

    assert mic_of(baird_wake.record_command("usb mic", exists=never)) == "usb mic"
    assert mic_of(baird_wake.record_command("", exists=never)) == ""


def test_an_unknown_answer_keeps_the_echo_cancel_source(monkeypatch):
    # pw-cli couldn't be asked: WirePlumber falls back by itself if the node is missing.
    monkeypatch.setattr(baird_wake, "pw_record_command", lambda: ["pw-record"])
    assert mic_of(baird_wake.record_command("baird-voice-in", exists=lambda name: None)) == "baird-voice-in"


@pytest.mark.parametrize("stdbuf, start", [("/usr/bin/stdbuf", ["stdbuf", "-o0", "pw-record"]), (None, ["pw-record"])])
def test_the_mic_is_recorded_unbuffered_when_stdbuf_is_there(monkeypatch, stdbuf, start):
    asked = []
    monkeypatch.setattr(subprocess, "run", lambda command, **k: asked.append(command) or
                        subprocess.CompletedProcess(command, 0, stdout=""))
    monkeypatch.setattr(baird_wake.shutil, "which", lambda name: stdbuf)
    assert baird_wake.record_command("") == [*start, "--rate", "16000", "--channels", "1", "--format", "s16", "-"]
    assert asked == [["pw-record", "--help"]]


def test_node_exists_reads_pw_cli():
    listing = '\tid 35, type PipeWire:Interface:Node/3\n \t\tnode.name = "baird-voice-in"\n'

    class Done:
        stdout = listing

    assert baird_wake.node_exists("baird-voice-in", run=lambda *a, **k: Done()) is True
    assert baird_wake.node_exists("baird-voice-out", run=lambda *a, **k: Done()) is False

    def fails(*a, **k):
        raise OSError("no pw-cli")

    assert baird_wake.node_exists("baird-voice-in", run=fails) is None


def models_loaded(tmp_path, monkeypatch, ini, installed):
    """The wake word models main() asks for, with config.ini as given and Hey Holly installed or not."""
    monkeypatch.setenv("HOME", str(tmp_path))
    (tmp_path / ".baird" / "wake" / "models").mkdir(parents=True)
    (tmp_path / ".baird" / "config.ini").write_text(ini)
    if installed:
        (tmp_path / ".baird" / "wake" / "models" / "hey_holly.onnx").write_bytes(b"model")
    asked = []

    def load(name):
        asked.append(name)
        raise RuntimeError("far enough")

    monkeypatch.setattr(baird_wake, "load_model", load)
    assert baird_wake.main(sleep=lambda seconds: None) == 1
    return asked


def test_hey_holly_is_the_default_wake_word(tmp_path, monkeypatch, capsys):
    asked = models_loaded(tmp_path, monkeypatch, "[Baird]\nVoice=on\n", installed=True)
    assert asked == ["~/.baird/wake/models/hey_holly.onnx"]
    assert "hey_jarvis" not in capsys.readouterr().out


def test_hey_jarvis_stands_in_when_hey_holly_is_not_installed(tmp_path, monkeypatch, capsys):
    asked = models_loaded(tmp_path, monkeypatch, "[Baird]\nVoice=on\n", installed=False)
    assert asked == ["hey_jarvis"]
    assert [line for line in capsys.readouterr().out.splitlines() if "isn't there" in line] == [
        "[wake] ~/.baird/wake/models/hey_holly.onnx isn't there; listening for hey_jarvis instead."
    ]


@pytest.mark.parametrize("model", ["hey_jarvis", "~/mine.onnx"])
def test_a_wake_model_that_is_named_is_not_replaced(tmp_path, monkeypatch, model):
    assert models_loaded(tmp_path, monkeypatch, f"[Baird]\nVoice=on\nWakeModel={model}\n", installed=False) == [model]
