"""Deletes COUNT of the pipeline's own (LibriTTS-R) positive training clips, chosen with random.Random(SEED), to make
room for seeded Piper clips (whose names start ukpos/uspos). usage: prune_positives.py DIR COUNT SEED"""
import random, sys
from pathlib import Path

d, count, seed = Path(sys.argv[1]), int(sys.argv[2]), int(sys.argv[3])
pipeline = sorted(f for f in d.glob("*.wav") if not f.name.startswith(("ukpos", "uspos")))
random.Random(seed).shuffle(pipeline)
for f in pipeline[:count]:
    f.unlink()
print(len(list(d.glob("*.wav"))), "left")
