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
    assert run(Endpointer(silence_ms=300), [True] + [False] * 100) == ("done", 330)
    assert run(Endpointer(no_speech_s=1), [False] * 100) == ("nothing", 1020)
