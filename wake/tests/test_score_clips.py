import importlib.util
from pathlib import Path

_PATH = Path(__file__).resolve().parents[2] / "tools" / "voice" / "score_clips.py"
_spec = importlib.util.spec_from_file_location("score_clips", _PATH)
score_clips = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(score_clips)


def test_sustained_peak_is_the_best_score_held_for_patience_frames():
    scores = [0.6, 0.6, 0.4, 0.7, 0.7, 0.7]
    assert score_clips.sustained_peak(scores, 3) == 0.7
    assert score_clips.woke_by_rule(scores, 0.5, 3)


def test_a_dip_below_the_threshold_starts_the_count_again():
    scores = [0.9, 0.9, 0.4, 0.9, 0.9]
    assert score_clips.sustained_peak(scores, 3) == 0.4
    assert not score_clips.woke_by_rule(scores, 0.5, 3)
    assert score_clips.woke_by_rule(scores, 0.4, 3)


def test_too_few_frames_never_wake():
    assert score_clips.sustained_peak([0.9, 0.9], 3) == 0.0
    assert not score_clips.woke_by_rule([0.9, 0.9], 0.5, 3)
