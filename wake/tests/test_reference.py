import io
import subprocess
import sys
import threading
import types

import pytest

# First: it puts wake/ on the path, and skips these without numpy.
from test_listen import CONFIG, COOLDOWN, FRAME, Model, gate_only, kept_seconds, note, quiet, sent  # noqa: F401

import baird_wake
import evidence

AFTER_FRAMES = 4  # 0.3 s, in whole 80 ms frames


def test_gate_ignores_a_wake_the_tv_said_just_before():
    gate = evidence.ReferenceGate()
    gate.note(10.0, 0.8, 0.5)
    assert gate.heard(11.2) == 0.8


def test_gate_allows_a_wake_long_after():
    gate = evidence.ReferenceGate()
    gate.note(10.0, 0.8, 0.5)
    assert gate.heard(11.6) is None


def test_gate_sees_a_reference_slightly_after():
    gate = evidence.ReferenceGate()
    gate.note(10.25, 0.7, 0.5)
    assert gate.heard(10.0) == 0.7
    assert gate.heard(9.9) is None


def test_gate_drops_scores_below_threshold():
    gate = evidence.ReferenceGate()
    gate.note(10.0, 0.4, 0.5)
    assert gate.heard(10.0) is None


def test_gate_gives_the_best_score_in_the_window_and_forgets_old_ones():
    gate = evidence.ReferenceGate()
    gate.note(10.0, 0.6, 0.5)
    gate.note(10.1, 0.9, 0.5)
    gate.note(10.2, 0.7, 0.5)
    assert gate.best(11.0) == (10.1, 0.9)
    gate.note(60.0, 0.6, 0.5)
    assert gate.heard(10.0) is None


class Clock:
    """A clock that says 80 ms have passed each time the mic model scores a frame."""

    def __init__(self):
        self.frames = 0

    def __call__(self):
        return 100 + self.frames * 0.08


class Ticking(Model):
    def __init__(self, clock, *scores):
        super().__init__(*scores)
        self.clock = clock
        self.fed = 0

    def predict(self, frame):
        self.clock.frames += 1
        self.fed += 1
        return super().predict(frame)


class Gate(evidence.ReferenceGate):
    """Notes what had been read from the mic when it was asked."""

    def __init__(self, model):
        super().__init__()
        self.model = model
        self.asked = []

    def best(self, at):
        self.asked.append((at, self.model.fed))
        return super().best(at)


def listen(model, clock, gate, vad, config, audio=bytes(FRAME * (3 + AFTER_FRAMES + COOLDOWN + 100))):
    stream = io.BytesIO(audio)
    with pytest.raises(baird_wake.StreamEnded):
        baird_wake.listen(stream, model, vad, config, gate, now=clock)


def test_listen_waits_for_the_after_window_then_ignores(sent, tmp_path, capsys):
    clock = Clock()
    model = Ticking(clock, 0.9, 0.9, 0.9)
    gate = Gate(model)
    gate.note(100.0 - 1.2, 0.8, 0.5)  # 1.2 s before the first of the sustained frames
    listen(model, clock, gate, gate_only(), CONFIG._replace(keep=True))

    assert sent == []
    [(at, fed)] = gate.asked
    assert at == pytest.approx(100.0) and fed == 3 + AFTER_FRAMES
    kept = note(tmp_path)
    assert kept["decision"] == "ignored: reference 0.80 at -1.2 s"
    assert kept["reference score"] == "0.80"
    assert kept_seconds(tmp_path) == pytest.approx((3 + AFTER_FRAMES) * 0.08)
    assert model.resets == 1 and model.fed == 3 + AFTER_FRAMES + COOLDOWN + 100
    assert "reference 0.80" in capsys.readouterr().out


def test_no_speech_is_checked_before_the_reference(sent, tmp_path):
    clock = Clock()
    model = Ticking(clock, 0.9, 0.9, 0.9)
    gate = evidence.ReferenceGate()
    gate.note(100.0, 0.8, 0.5)
    listen(model, clock, gate, quiet(), CONFIG._replace(keep=True))
    kept = note(tmp_path)
    assert (kept["decision"], kept["reference score"]) == ("ignored: no speech", "0.80")


def test_an_accepted_wake_records_the_after_window_too(sent, tmp_path):
    clock = Clock()
    model = Ticking(clock, 0.9, 0.9, 0.9)
    recorded = bytearray()

    def speech(frame, threshold):
        if threshold is None:
            recorded.extend(frame)
        return threshold is not None

    audio = b"".join(bytes([number]) * FRAME for number in range(1, 101))
    vad = gate_only()
    vad.speech = speech
    gate = evidence.ReferenceGate()
    gate.running = True
    listen(model, clock, gate, vad, CONFIG._replace(keep=True), audio)

    assert sent == [["woke", "nothing"]]
    assert recorded.startswith(audio[3 * FRAME:(3 + AFTER_FRAMES) * FRAME])  # nothing of the request is lost
    assert recorded == audio[3 * FRAME:3 * FRAME + len(recorded)]
    kept = note(tmp_path)
    assert (kept["decision"], kept["reference score"]) == ("accepted", "none")
    assert kept_seconds(tmp_path) == pytest.approx((3 * FRAME + len(recorded)) / 32000)


class Loud(Model):
    """A reference model that always hears the wake word."""

    def predict(self, frame):
        return {"hey_jarvis": 0.9}


def test_watch_reference_notes_what_it_hears_and_logs_the_end_once(capsys):
    gate = evidence.ReferenceGate()
    baird_wake.watch_reference(io.BytesIO(bytes(FRAME * 2)), Loud(), gate, 0.5, now=lambda: 7.0)
    assert gate.best(7.0) == (7.0, 0.9)
    assert capsys.readouterr().out.lower().count("reference") == 1


def test_a_reference_model_that_fails_is_logged_not_raised(capsys):
    class Broken:
        def predict(self, frame):
            raise RuntimeError("boom")

    baird_wake.watch_reference(io.BytesIO(bytes(FRAME * 3)), Broken(), evidence.ReferenceGate(), 0.5)
    assert capsys.readouterr().out.lower().count("reference") == 1


def test_no_reference_stream_still_wakes(sent, capsys):
    gate = evidence.ReferenceGate()
    baird_wake.watch_reference(io.BytesIO(), Model(), gate, 0.5)
    with pytest.raises(baird_wake.StreamEnded):
        baird_wake.listen(io.BytesIO(bytes(FRAME * 200)), Model(0.9, 0.9, 0.9), gate_only(), CONFIG, gate)
    assert sent == [["woke", "nothing"]]
    assert capsys.readouterr().out.lower().count("reference") == 1


def reference_lines(capsys):
    return [line for line in capsys.readouterr().out.splitlines() if "reference" in line.lower()]


def test_a_reference_that_cannot_start_is_logged_once(monkeypatch, capsys):
    def missing(*args, **kwargs):
        raise OSError("no pw-record")

    monkeypatch.setattr(baird_wake, "load_model", lambda name: Model())
    monkeypatch.setattr(subprocess, "run", missing)
    monkeypatch.setattr(subprocess, "Popen", missing)
    reference = baird_wake.Reference(CONFIG)
    reference.start()
    reference.start()
    reference.kill()
    assert not reference.gate.running
    assert len(reference_lines(capsys)) == 1


def test_a_reference_model_that_cannot_load_is_not_tried_again(monkeypatch, capsys):
    loads = []

    def broken(name):
        loads.append(name)
        raise RuntimeError("no model")

    monkeypatch.setattr(baird_wake, "load_model", broken)
    reference = baird_wake.Reference(CONFIG)
    reference.start()
    reference.start()
    assert len(loads) == 1 and not reference.gate.running
    assert len(reference_lines(capsys)) == 1


def test_a_wake_while_the_reference_is_down_says_off(sent, tmp_path):
    gate = evidence.ReferenceGate()
    baird_wake.watch_reference(io.BytesIO(bytes(FRAME)), Model(), gate, 0.5)
    with pytest.raises(baird_wake.StreamEnded):
        baird_wake.listen(io.BytesIO(bytes(FRAME * 200)), Model(0.9, 0.9, 0.9), gate_only(), CONFIG._replace(keep=True), gate)
    assert sent == [["woke", "nothing"]]
    assert note(tmp_path)["reference score"] == "off"


def test_main_starts_the_reference_again_when_the_mic_restarts(monkeypatch, capsys):
    """The reference stream ends, then the mic's: the reference is started again, and each outage is logged once."""
    # What the reference's pw-record gives each time it is started: nothing, nothing, a frame.
    streams = [b"", b"", bytes(FRAME)]
    started, killed, loaded, gates = [], [], [], []

    class Recorder:
        def __init__(self, command, **kwargs):
            self.is_reference = "-P" in command
            self.stdout = io.BytesIO(streams.pop(0) if self.is_reference else b"")
            if self.is_reference:
                started.append(self)

        def kill(self):
            if self.is_reference:
                killed.append(self)

        def wait(self):
            pass

        def __enter__(self):
            return self

        def __exit__(self, *exc):
            pass

    def listen(stream, model, is_speech, config, gate):
        for thread in threading.enumerate():
            if thread.name == "reference":
                thread.join(5)
        gates.append(gate)
        if len(gates) == 3:
            raise KeyboardInterrupt
        raise baird_wake.StreamEnded()

    vad = types.ModuleType("openwakeword.vad")
    vad.VAD = lambda: None
    monkeypatch.setitem(sys.modules, "openwakeword", types.ModuleType("openwakeword"))
    monkeypatch.setitem(sys.modules, "openwakeword.vad", vad)
    monkeypatch.setattr(baird_wake, "load_config", lambda path: CONFIG)
    monkeypatch.setattr(baird_wake, "load_model", lambda name: loaded.append(name) or Model())
    monkeypatch.setattr(baird_wake, "listen", listen)
    monkeypatch.setattr(baird_wake.time, "sleep", lambda seconds: None)
    monkeypatch.setattr(subprocess, "run", lambda *a, **k: subprocess.CompletedProcess(a, 0, stdout=""))
    monkeypatch.setattr(subprocess, "Popen", Recorder)
    with pytest.raises(KeyboardInterrupt):
        baird_wake.main()

    assert len(started) == 3 and set(started) <= set(killed)
    assert len(loaded) == 2  # the mic's model and the reference's, once each
    assert gates[0] is gates[1] is gates[2]
    lines = reference_lines(capsys)
    assert ["stopped" in line for line in lines] == [True, False, True]  # stopped, started again, stopped
    assert "started again" in lines[1]


def test_the_reference_records_what_the_default_sink_plays(monkeypatch):
    monkeypatch.setattr(subprocess, "run", lambda *a, **k: subprocess.CompletedProcess(a, 0, stdout="  -a, --raw"))
    command = baird_wake.reference_command()
    assert command[:7] == ["pw-record", "--rate", "16000", "--channels", "1", "--format", "s16"]
    assert "--raw" in command and "--target" not in command
    assert command[command.index("-P") + 1] == "{ stream.capture.sink = true }"
    assert command[-1] == "-"
