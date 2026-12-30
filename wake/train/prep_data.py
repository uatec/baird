"""Augmentation data for openWakeWord's automatic training, as in its automatic_model_training notebook, under $WORK/data.

usage: prep_data.py rirs | audioset | fma HOURS | holdout
  rirs      MIT room impulse responses (HF davidscripka/MIT_environmental_impulse_responses) -> data/mit_rirs
  audioset  AudioSet balanced-train parquet shards already downloaded to data/audioset_parquet (HF agkphysics/AudioSet,
            data/bal_train/09-11.parquet; the notebook's bal_train09.tar no longer exists) -> data/audioset_16k
  fma       HOURS of FMA small (HF rudraml/fma, streamed, 30 s clips) -> data/fma
  holdout   moves every 10th AudioSet clip (sorted by name) and the last 30 FMA clips to eval/tv, kept out of training
"""
import io, os, shutil, sys
from pathlib import Path
import numpy as np, scipy.io.wavfile
from tqdm import tqdm

W = Path(os.environ.get("WORK", Path.home() / ".cache/hey-holly-training"))
D = W / "data"
what = sys.argv[1]

if what == "rirs":
    import datasets
    out = D / "mit_rirs"; out.mkdir(parents=True, exist_ok=True)
    for row in tqdm(datasets.load_dataset("davidscripka/MIT_environmental_impulse_responses", split="train", streaming=True)):
        scipy.io.wavfile.write(out / row['audio']['path'].split('/')[-1], 16000, (row['audio']['array'] * 32767).astype(np.int16))

elif what == "audioset":
    import librosa, pyarrow.parquet as pq, soundfile as sf
    out = D / "audioset_16k"; out.mkdir(parents=True, exist_ok=True)
    for p in sorted((D / "audioset_parquet").glob("*.parquet")):
        for row in tqdm(pq.read_table(p).to_pylist()):
            a = row["audio"]
            data, sr = sf.read(io.BytesIO(a["bytes"]), dtype="float32", always_2d=True)
            data = data.mean(axis=1)
            if sr != 16000:
                data = librosa.resample(data, orig_sr=sr, target_sr=16000)
            name = Path(a.get("path") or row.get("video_id")).stem + ".wav"
            scipy.io.wavfile.write(out / name, 16000, (np.clip(data, -1, 1) * 32767).astype(np.int16))

elif what == "fma":
    import datasets
    out = D / "fma"; out.mkdir(parents=True, exist_ok=True)
    ds = datasets.load_dataset("rudraml/fma", name="small", split="train", streaming=True)
    ds = iter(ds.cast_column("audio", datasets.Audio(sampling_rate=16000)))
    for _ in tqdm(range(int(sys.argv[2]) * 3600 // 30)):
        row = next(ds)
        scipy.io.wavfile.write(out / row['audio']['path'].split('/')[-1].replace(".mp3", ".wav"), 16000,
                               (row['audio']['array'] * 32767).astype(np.int16))

elif what == "holdout":
    e = W / "eval/tv"; e.mkdir(parents=True, exist_ok=True)
    for f in sorted((D / "audioset_16k").glob("*.wav"))[::10]:
        shutil.move(f, e / ("audioset_" + f.name))
    for f in sorted((D / "fma").glob("*.wav"))[-30:]:
        shutil.move(f, e / ("fma_" + f.name))
