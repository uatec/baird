import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

from endpoint import Endpointer  # noqa: E402


def run(endpointer, frames):
    """Feeds frames until one ends the request; returns (result, milliseconds fed)."""
    for count, speech in enumerate(frames, 1):
        result = endpointer.feed(speech)
        if result:
            return result, count * 30
    return None, len(frames) * 30


def test_speech_then_800ms_of_silence_is_done():
    assert run(Endpointer(), [True] * 20 + [False] * 100) == ("done", 600 + 810)


def test_a_shorter_pause_does_not_end_it():
    frames = [True] * 10 + [False] * 26 + [True] * 10 + [False] * 26
    assert run(Endpointer(), frames)[0] is None


def test_four_seconds_without_speech_is_nothing():
    assert run(Endpointer(), [False] * 300) == ("nothing", 4020)


def test_continuous_speech_is_done_at_8_seconds():
    assert run(Endpointer(), [True] * 400) == ("done", 8010)


def test_a_limit_reached_before_anyone_speaks_is_nothing():
    assert run(Endpointer(max_s=2), [False] * 300) == ("nothing", 2010)


def test_the_times_are_configurable():
    assert run(Endpointer(silence_ms=300, grace_ms=0), [True] + [False] * 100) == ("done", 330)
    assert run(Endpointer(no_speech_s=1), [False] * 100) == ("nothing", 1020)


def test_the_tail_of_the_wake_word_does_not_start_the_request():
    frames = [True] * 10 + [False] * 67 + [True] * 20 + [False] * 100  # 300 ms burst, 2 s pause, the request
    assert run(Endpointer(), frames) == ("done", (10 + 67 + 20) * 30 + 810)


def test_a_burst_inside_the_grace_alone_is_nothing():
    assert run(Endpointer(), [True] * 16 + [False] * 300) == ("nothing", 4020)


def test_speech_running_on_past_the_grace_counts():
    assert run(Endpointer(), [True] * 50 + [False] * 100) == ("done", 1500 + 810)


def test_the_grace_is_configurable():
    assert run(Endpointer(grace_ms=900), [True] * 30 + [False] * 300)[0] == "nothing"
