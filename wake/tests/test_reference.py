import io
import subprocess
import sys
import wave
import threading
import types

import pytest

# First: it puts wake/ on the path, and skips these without numpy.
from test_listen import CONFIG, COOLDOWN, FRAME, Model, gate_only, kept_seconds, note, quiet, sent  # noqa: F401

import numpy as np

import baird_wake
import evidence

AFTER_FRAMES = 4  # 0.3 s, in whole 80 ms frames
WOKE_AT = 100.0  # when the first of the mic's sustained frames is read, by Clock


def test_the_buffer_keeps_only_the_newest_seconds_in_order():
    buffer = evidence.ReferenceBuffer(seconds=1.0)
    for number in range(30):
        buffer.add(10 + number * 0.08, bytes([number]) * FRAME)
    kept = buffer.between(0, 100)
    assert [at for at, _ in kept] == pytest.approx([10 + number * 0.08 for number in range(17, 30)])
    assert kept[-1][1] == bytes([29]) * FRAME


def test_the_buffer_gives_the_frames_between_two_times():
    buffer = evidence.ReferenceBuffer()
    for number in range(10):
        buffer.add(10.0 + number * 0.1, bytes([number]) * FRAME)
    assert [frame[0] for _, frame in buffer.between(10.3, 10.55)] == [3, 4, 5]


def tv_frame(number):
    """80 ms of what the Pi played, every sample the number, so the reference model can tell frames apart."""
    return np.full(FRAME // 2, number, dtype=np.int16).tobytes()


class Heard(Model):
    """A reference model: scores a frame by its number, 0.1 for any other, and counts what it is fed."""

    def __init__(self, scores=None):
        super().__init__()
        self.by_number = scores or {}
        self.fed = []
        self.events = []  # what it was fed, and "reset"

    def predict(self, frame):
        self.fed.append(int(frame[0]))
        self.events.append(int(frame[0]))
        return {"hey_jarvis": self.by_number.get(int(frame[0]), 0.1)}

    def reset(self):
        super().reset()
        self.events.append("reset")


def playing(buffer, silent=False):
    """
    Fills the buffer with what the Pi played from 3 s before the wake to 0.4 s after, a frame every 80 ms, each numbered
    1000 + k for the frame k frames from the wake (silence when silent). Gives the numbers by k.
    """
    numbers = {}
    for k in range(-38, 6):
        numbers[k] = 0 if silent else 1000 + k
        buffer.add(round(WOKE_AT + k * 0.08, 2), tv_frame(numbers[k]))
    buffer.running = True
    return numbers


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


@pytest.fixture
def reference(monkeypatch):
    """A Reference with a fake model, that notes when it was asked about a wake and how much the mic had read."""
    model = Heard()
    monkeypatch.setattr(baird_wake, "load_model", lambda name: model)
    made = baird_wake.Reference(CONFIG)
    made.model = model
    made.asked = []
    check = made.check

    def asked(woke_at):
        made.asked.append((woke_at, made.mic.fed if hasattr(made, "mic") else None))
        return check(woke_at)

    made.check = asked
    return made


def resets_finish():
    for thread in threading.enumerate():
        if thread.name == "reference reset":
            thread.join(5)


def listen(model, clock, reference, vad, config, audio=bytes(FRAME * (3 + AFTER_FRAMES + COOLDOWN + 100))):
    stream = io.BytesIO(audio)
    with pytest.raises(baird_wake.StreamEnded):
        baird_wake.listen(stream, model, vad, config, reference, now=clock)


def test_listen_waits_for_the_after_window_then_ignores_what_the_tv_said(sent, tmp_path, capsys, reference):
    numbers = playing(reference.buffer)
    reference.model.by_number = {numbers[-15]: 0.8}  # 1.2 s before the first of the sustained frames
    clock = Clock()
    model = reference.mic = Ticking(clock, 0.9, 0.9, 0.9)
    listen(model, clock, reference, gate_only(), CONFIG._replace(keep=True))

    assert sent == []
    [(at, fed)] = reference.asked
    assert at == pytest.approx(WOKE_AT) and fed == 3 + AFTER_FRAMES
    kept = note(tmp_path)
    assert kept["decision"] == "ignored: reference 0.80 at -1.2 s"
    assert kept["reference score"] == "0.80"
    assert kept_seconds(tmp_path) == pytest.approx((3 + AFTER_FRAMES) * 0.08)
    assert model.resets == 1 and model.fed == 3 + AFTER_FRAMES + COOLDOWN + 100
    assert "reference 0.80" in capsys.readouterr().out


def test_the_check_runs_a_fresh_model_once_over_the_window_and_the_warm_up_before_it(reference):
    numbers = playing(reference.buffer)
    reference.check(WOKE_AT)
    model = reference.model
    # From a second before the window (the model scores nothing until it has warmed up) to its end.
    fed = [numbers[k] for k in range(-31, 4)]  # 2.48 s before to 0.24 s after
    assert model.events[:len(fed)] == fed  # as loaded, so fresh
    reference.check(WOKE_AT)
    resets_finish()
    assert model.events == [*fed, "reset", *fed, "reset"]  # ready for the next, by a thread or the check itself


@pytest.mark.parametrize("k, ignored", [
    (-18, True), (0, True), (3, True),  # in the window, 1.5 s before to 0.3 s after: at its edges and the wake
    (-19, False), (-31, False), (-35, False),  # before it: in the warm-up, or not even that
    (4, False),  # after it
])
def test_only_the_tv_saying_it_in_the_window_counts(reference, k, ignored):
    numbers = playing(reference.buffer)
    reference.model.by_number = {numbers[k]: 0.7}
    label, why = reference.check(WOKE_AT)
    if ignored:
        assert (label, why) == ("0.70", f"reference 0.70 at {k * 0.08:+.1f} s")
    else:
        assert (label, why) == ("none", None)


def test_a_score_below_the_threshold_is_none(reference):
    numbers = playing(reference.buffer)
    reference.model.by_number = {numbers[-5]: 0.4}
    assert reference.check(WOKE_AT) == ("none", None)


def test_the_best_score_in_the_window_is_the_one_given(reference):
    numbers = playing(reference.buffer)
    reference.model.by_number = {numbers[-5]: 0.6, numbers[-4]: 0.9, numbers[0]: 0.7}
    assert reference.check(WOKE_AT) == ("0.90", "reference 0.90 at -0.3 s")


def test_silence_from_the_tv_skips_the_model(reference):
    playing(reference.buffer, silent=True)
    assert reference.check(WOKE_AT) == ("none", None)
    assert reference.model.fed == [] and reference.model.resets == 0


def test_a_quiet_hiss_is_still_checked(reference):
    for step in range(40):
        reference.buffer.add(WOKE_AT - 2.6 + step * 0.08, tv_frame(0 if step % 2 else 200))
    reference.buffer.running = True
    reference.check(WOKE_AT)
    assert reference.model.fed


def test_the_model_runs_only_on_a_wake(sent, reference):
    playing(reference.buffer)
    clock = Clock()
    mic = reference.mic = Ticking(clock, *[0.1] * 50)  # no wake
    listen(mic, clock, reference, gate_only(), CONFIG)
    assert reference.model.fed == [] and reference.asked == []


def test_a_model_that_fails_on_a_wake_is_logged_and_the_wake_goes_ahead(sent, tmp_path, reference, capsys):
    def broken(frame):
        raise RuntimeError("boom")

    playing(reference.buffer)
    reference.model.predict = broken
    clock = Clock()
    listen(Ticking(clock, 0.9, 0.9, 0.9), clock, reference, gate_only(), CONFIG._replace(keep=True))
    assert sent == [["woke", "nothing"]]
    assert note(tmp_path)["reference score"] == "off"
    assert "boom" in capsys.readouterr().out


def test_no_speech_is_checked_before_the_reference(sent, tmp_path, reference):
    numbers = playing(reference.buffer)
    reference.model.by_number = {numbers[0]: 0.8}
    clock = Clock()
    listen(Ticking(clock, 0.9, 0.9, 0.9), clock, reference, quiet(), CONFIG._replace(keep=True))
    kept = note(tmp_path)
    assert (kept["decision"], kept["reference score"]) == ("ignored: no speech", "0.80")


def test_an_accepted_wake_records_the_after_window_too(sent, tmp_path, reference):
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
    reference.buffer.running = True
    listen(model, clock, reference, vad, CONFIG._replace(keep=True), audio)

    assert sent == [["woke", "nothing"]]
    assert recorded.startswith(audio[3 * FRAME:(3 + AFTER_FRAMES) * FRAME])  # nothing of the request is lost
    assert recorded == audio[3 * FRAME:3 * FRAME + len(recorded)]
    kept = note(tmp_path)
    assert (kept["decision"], kept["reference score"]) == ("accepted", "none")
    assert kept_seconds(tmp_path) == pytest.approx((3 * FRAME + len(recorded)) / 32000)


@pytest.mark.parametrize("checked", [True, False], ids=["with the after window", "no reference"])
def test_the_request_starts_a_lead_in_before_the_wake(sent, tmp_path, reference, checked):
    """Byte for byte: the pre-roll from 1.5 s before the first sustained frame, then all that was read after the wake."""
    clock = Clock()
    model = Ticking(clock, *[0.1] * 25, 0.9, 0.9, 0.9)  # sustained from frame 25, 2 s in
    recorded = bytearray()

    def speech(frame, threshold):
        if threshold is None:
            recorded.extend(frame)
            return len(recorded) <= 30 * len(frame)
        return True

    audio = b"".join(bytes([number % 251, number // 251]) * (FRAME // 2) for number in range(1, 201))
    vad = gate_only()
    vad.speech = speech
    reference.buffer.running = True
    listen(model, clock, reference if checked else None, vad, CONFIG._replace(keep=True), audio)

    [[woke, heard]] = sent
    with wave.open(heard.removeprefix("heard ")) as file:
        request = file.readframes(file.getnframes())
    wake_end = 28 * FRAME
    assert request == audio[25 * FRAME - 48000:wake_end + len(recorded)]
    # The kept evidence is as it was: the 2 s pre-roll, then the recording.
    [mic] = (tmp_path / "samples").glob("*-mic.wav")
    with wave.open(str(mic)) as file:
        assert file.readframes(file.getnframes()) == audio[wake_end - 64000:wake_end + len(recorded)]


def test_watch_reference_keeps_what_the_pi_plays_and_logs_the_end_once(capsys):
    buffer = evidence.ReferenceBuffer()
    times = iter([7.0, 7.08])
    baird_wake.watch_reference(io.BytesIO(tv_frame(5) + tv_frame(6)), buffer, now=lambda: next(times))
    assert buffer.between(0, 10) == [(7.0, tv_frame(5)), (7.08, tv_frame(6))]
    assert not buffer.running
    assert capsys.readouterr().out.lower().count("reference") == 1


def test_the_reference_thread_runs_no_model(monkeypatch, reference):
    """All the thread does is keep what the Pi plays: the model is only run on a wake."""

    class Recorder:
        def __init__(self, command, **kwargs):
            self.stdout = io.BytesIO(b"".join(tv_frame(1000 + number) for number in range(50)))

        def kill(self):
            pass

        def wait(self):
            pass

    monkeypatch.setattr(subprocess, "run", lambda *a, **k: subprocess.CompletedProcess(a, 0, stdout=""))
    monkeypatch.setattr(subprocess, "Popen", Recorder)
    reference.start()
    reference._thread.join(5)
    assert len(reference.buffer.between(0, float("inf"))) == 50
    assert reference.model.fed == [] and reference.model.resets == 0


def test_no_reference_stream_still_wakes(sent, capsys):
    buffer = evidence.ReferenceBuffer()
    baird_wake.watch_reference(io.BytesIO(), buffer)
    reference = types.SimpleNamespace(check=lambda woke_at: ("off", None))
    with pytest.raises(baird_wake.StreamEnded):
        baird_wake.listen(io.BytesIO(bytes(FRAME * 200)), Model(0.9, 0.9, 0.9), gate_only(), CONFIG, reference)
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
    assert not reference.buffer.running
    assert reference.check(WOKE_AT) == ("off", None)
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
    assert len(loads) == 1 and not reference.buffer.running
    assert reference.check(WOKE_AT) == ("off", None)
    assert len(reference_lines(capsys)) == 1


def test_a_wake_while_the_reference_is_down_says_off(sent, tmp_path, reference):
    baird_wake.watch_reference(io.BytesIO(tv_frame(1000)), reference.buffer)
    with pytest.raises(baird_wake.StreamEnded):
        baird_wake.listen(io.BytesIO(bytes(FRAME * 200)), Model(0.9, 0.9, 0.9), gate_only(), CONFIG._replace(keep=True),
                          reference)
    assert sent == [["woke", "nothing"]]
    assert note(tmp_path)["reference score"] == "off"


def test_main_starts_the_reference_again_when_the_mic_restarts(monkeypatch, capsys):
    """The reference stream ends, then the mic's: the reference is started again, and each outage is logged once."""
    # What the reference's pw-record gives each time it is started: nothing, nothing, a frame.
    streams = [b"", b"", bytes(FRAME)]
    started, killed, loaded, references = [], [], [], []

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

    def listen(stream, model, is_speech, config, reference):
        for thread in threading.enumerate():
            if thread.name == "reference":
                thread.join(5)
        references.append(reference)
        if len(references) == 3:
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
    assert references[0] is references[1] is references[2] and references[0] is not None
    lines = reference_lines(capsys)
    assert ["stopped" in line for line in lines] == [True, False, True]  # stopped, started again, stopped
    assert "started again" in lines[1]


def test_the_reference_records_what_the_default_sink_plays(monkeypatch):
    monkeypatch.setattr(subprocess, "run", lambda *a, **k: subprocess.CompletedProcess(a, 0, stdout="  -a, --raw"))
    monkeypatch.setattr(baird_wake.shutil, "which", lambda name: f"/usr/bin/{name}")
    command = baird_wake.reference_command()
    # Unbuffered: into a pipe pw-record would otherwise give its audio a quarter of a second at a time.
    assert command[:9] == ["stdbuf", "-o0", "pw-record", "--rate", "16000", "--channels", "1", "--format", "s16"]
    assert "--raw" in command and "--target" not in command
    assert command[command.index("-P") + 1] == "{ stream.capture.sink = true }"
    assert command[-1] == "-"
