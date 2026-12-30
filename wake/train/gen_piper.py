"""Render phrases with Piper ONNX voices (CPU) to 16 kHz mono 16-bit WAVs, for training/testing the Hey Holly model.

usage: gen_piper.py OUT_DIR N --voices SPEC [SPEC...] --texts T [T...] [--seed S] [--prefix P] [--workers W]
SPEC is voice.onnx or voice.onnx:FIRST-LAST (speaker ids, inclusive); voices are read from $WORK/voices
(WORK defaults to ~/.cache/hey-holly-training). Clip i uses text i mod len(texts); the first len(pool) clips take each
voice/speaker once, the rest a seeded random choice. Each clip gets a seeded random length scale (0.8/0.9/1.0/1.1/1.25),
noise scale U(0.5, 0.9) and noise width U(0.6, 1.0). Needs piper-tts 1.2.0. See wake/models/README.md.
"""
import argparse, os, random, wave
from multiprocessing import Pool
from pathlib import Path
import numpy as np
from scipy.signal import resample_poly

VOICE_DIR = Path(os.environ.get("WORK", Path.home() / ".cache/hey-holly-training")) / "voices"
_voices = {}

def voice(name):
    if name not in _voices:
        import onnxruntime
        from piper.voice import PiperVoice
        from piper.config import PiperConfig
        import json
        opts = onnxruntime.SessionOptions()
        opts.intra_op_num_threads = 1
        opts.inter_op_num_threads = 1
        path = VOICE_DIR / name
        cfg = PiperConfig.from_dict(json.load(open(f"{path}.json", encoding="utf-8")))
        _voices[name] = PiperVoice(config=cfg, session=onnxruntime.InferenceSession(
            str(path), sess_options=opts, providers=["CPUExecutionProvider"]))
    return _voices[name]

def render(job):
    out, name, spk, text, ls, ns, nw = job
    v = voice(name)
    audio = b"".join(v.synthesize_stream_raw(text, speaker_id=spk, length_scale=ls, noise_scale=ns, noise_w=nw))
    x = np.frombuffer(audio, dtype=np.int16).astype(np.float32)
    sr = v.config.sample_rate
    if sr != 16000:
        g = np.gcd(16000, sr)
        x = resample_poly(x, 16000 // g, sr // g)
    with wave.open(out, "wb") as f:
        f.setnchannels(1); f.setsampwidth(2); f.setframerate(16000)
        f.writeframes(np.clip(x, -32768, 32767).astype(np.int16).tobytes())
    return out

def main():
    p = argparse.ArgumentParser()
    p.add_argument("out"); p.add_argument("n", type=int)
    p.add_argument("--voices", nargs="+", required=True)
    p.add_argument("--texts", nargs="+", required=True)
    p.add_argument("--seed", type=int, default=0)
    p.add_argument("--prefix", default="")
    p.add_argument("--workers", type=int, default=10)
    a = p.parse_args()
    pool = []
    for spec in a.voices:
        name, _, rng = spec.partition(":")
        if rng:
            lo, hi = map(int, rng.split("-")); pool += [(name, s) for s in range(lo, hi + 1)]
        else:
            pool.append((name, None))
    rnd = random.Random(a.seed)
    os.makedirs(a.out, exist_ok=True)
    jobs = []
    for i in range(a.n):
        name, spk = pool[i % len(pool)] if i < len(pool) else rnd.choice(pool)
        text = a.texts[i % len(a.texts)]
        jobs.append((os.path.join(a.out, f"{a.prefix}{i:05d}_{Path(name).stem}_{spk}.wav"), name, spk, text,
                     rnd.choice([0.8, 0.9, 1.0, 1.1, 1.25]), rnd.uniform(0.5, 0.9), rnd.uniform(0.6, 1.0)))
    with Pool(a.workers) as pl:
        for k, _ in enumerate(pl.imap_unordered(render, jobs, chunksize=8)):
            if k % 1000 == 0:
                print(k, flush=True)
    print("done", a.n)

if __name__ == "__main__":
    main()
