"""Seed negative_train/negative_test with LibriTTS-R generator renderings of a config's custom_negative_phrases.

usage: gen_libritts_adv.py CONFIG.yml N_TRAIN N_TEST    (run from $WORK; writes $WORK/<output_dir>/<model_name>/...)
Same generator settings as openWakeWord's train.py uses for its adversarial clips; files are named ltadv_<uuid>.wav.
"""
import os, sys, uuid, yaml
from pathlib import Path

W = Path(os.environ.get("WORK", Path.home() / ".cache/hey-holly-training"))
os.chdir(W)
sys.path.insert(0, str(W / "psg-v2"))
from generate_samples import generate_samples  # noqa: E402

cfg = yaml.safe_load(open(sys.argv[1]))
phrases = cfg["custom_negative_phrases"]
for sub, n in (("negative_train", int(sys.argv[2])), ("negative_test", int(sys.argv[3]))):
    out = W / cfg["output_dir"] / cfg["model_name"] / sub
    generate_samples(text=phrases, max_samples=n, batch_size=25, noise_scales=[0.98], noise_scale_ws=[0.98],
                     length_scales=[0.75, 1.0, 1.25], output_dir=str(out), auto_reduce_batch_size=True,
                     file_names=[f"ltadv_{uuid.uuid4().hex}.wav" for _ in range(n)])
print("done")
