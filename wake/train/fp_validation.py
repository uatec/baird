"""False wakes per hour on openWakeWord's ~11 h validation_set_features.npy (speech, music, noise), with the wake
service's sustained rule: PATIENCE consecutive 80 ms frames >= THRESHOLD; after a wake, 25 frames (2 s) cooldown.
usage: fp_validation.py MODEL.onnx [THRESHOLD] [FEATURES.npy]"""
import os, sys, numpy as np, onnxruntime as ort
model, thr, pat = sys.argv[1], float(sys.argv[2]) if len(sys.argv) > 2 else 0.5, 3
X = np.load(sys.argv[3] if len(sys.argv) > 3 else os.path.join(os.environ.get("WORK", os.path.expanduser("~/.cache/hey-holly-training")), "data/validation_set_features.npy"))
s = ort.InferenceSession(model, providers=["CPUExecutionProvider"])
name = s.get_inputs()[0].name
win = np.lib.stride_tricks.sliding_window_view(X, (16, X.shape[1]))[:, 0].astype(np.float32)
scores = np.concatenate([s.run(None, {name: win[i:i + 4096]})[0].reshape(-1) for i in range(0, len(win), 4096)]) \
    if s.get_inputs()[0].shape[0] in (None, "batch_size") or not isinstance(s.get_inputs()[0].shape[0], int) \
    else np.array([s.run(None, {name: w[None]})[0].reshape(-1)[0] for w in win])
hours = len(X) * 0.08 / 3600
wakes, run, cool, raw = 0, 0, 0, int((scores >= thr).sum())
for v in scores:
    if cool: cool -= 1; continue
    run = run + 1 if v >= thr else 0
    if run >= pat: wakes += 1; run = 0; cool = 25
print(f"{model}: {hours:.2f} h, frames>=thr {raw}, sustained wakes {wakes} ({wakes / hours:.2f}/h) at {thr}")
