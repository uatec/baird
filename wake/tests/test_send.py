import socket
import sys
from pathlib import Path

import pytest

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

import baird_wake  # noqa: E402


@pytest.fixture
def server(tmp_path):
    with socket.socket(socket.AF_UNIX, socket.SOCK_STREAM) as s:
        s.bind(str(tmp_path / "voice.sock"))
        s.listen()
        s.settimeout(5)
        yield s


def received(server):
    client, _ = server.accept()
    with client:
        client.settimeout(5)
        data = b""
        while chunk := client.recv(4096):
            data += chunk
    return data


def test_no_baird_returns_false_logs_and_never_asks_for_lines(tmp_path, capsys):
    asked = []

    def lines():
        asked.append(True)
        yield "woke"

    assert baird_wake.send(str(tmp_path / "missing.sock"), lines()) is False
    assert asked == []
    assert capsys.readouterr().out.startswith("[wake] ")


def test_a_line_reaches_baird(server):
    assert baird_wake.send(server.getsockname(), ["woke"]) is True
    assert received(server) == b"woke\n"


def test_one_connection_carries_the_whole_wake(server):
    assert baird_wake.send(server.getsockname(), iter(["woke", "heard /a b/heard.wav"])) is True
    assert received(server) == b"woke\nheard /a b/heard.wav\n"


def test_config_reads_the_baird_section_of_a_file_that_starts_without_one(tmp_path):
    ini = tmp_path / "config.ini"
    ini.write_text(
        "TVH_PASS=50%\n/ a comment\n# another\n[baird]\n  Voice = On\n  WakeThreshold=0.7\n"
        'WakeSilenceMs=nonsense\nWakeMic="usb mic"\n[Other]\nWakeModel=not_this\n'
    )
    config = baird_wake.load_config(str(ini))
    assert config.voice is True
    assert config.threshold == 0.7
    assert config.silence_ms == 600
    assert config.mic == "usb mic"
    assert config.model == "~/.baird/wake/models/hey_holly.onnx"
    assert (config.max_s, config.no_speech_s, config.vad_threshold) == (6, 4, 0.5)


def test_the_vad_threshold_is_read(tmp_path):
    ini = tmp_path / "config.ini"
    ini.write_text("[Baird]\nWakeVadThreshold=0.8\n")
    assert baird_wake.load_config(str(ini)).vad_threshold == 0.8


def test_voice_is_off_without_a_config_file(tmp_path):
    assert baird_wake.load_config(str(tmp_path / "none.ini")).voice is False
