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


def test_node_exists_reads_pw_cli():
    listing = '\tid 35, type PipeWire:Interface:Node/3\n \t\tnode.name = "baird-voice-in"\n'

    class Done:
        stdout = listing

    assert baird_wake.node_exists("baird-voice-in", run=lambda *a, **k: Done()) is True
    assert baird_wake.node_exists("baird-voice-out", run=lambda *a, **k: Done()) is False

    def fails(*a, **k):
        raise OSError("no pw-cli")

    assert baird_wake.node_exists("baird-voice-in", run=fails) is None
