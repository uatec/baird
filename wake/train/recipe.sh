#!/bin/bash
# How wake/models/hey_holly.onnx (run 6) was made, step by step in the order it was actually done, on a Linux PC with an
# NVIDIA GPU. Synthetic speech only. Everything goes under $WORK (default ~/.cache/hey-holly-training), never the repo:
# about 25 GB. Takes roughly 2 hours of machine time.
#
#   wake/train/recipe.sh            # all steps
#   wake/train/recipe.sh 5 6        # just those steps (each step expects the earlier ones done)
#
# The clips are random (Piper, augmentation, uuid names), so a rerun gives an equivalent model, not the same bytes.
# Steps 4 and 5 seed clips that step 6 deletes again: that is what happened (run 1's adversarial phrases included some
# that sound like "hey holly" and ruined recall). Runs 1-5 trained models too; only run 6's training is repeated here.
set -euo pipefail
REPO=$(cd "$(dirname "$0")/../.." && pwd)
TRAIN=$REPO/wake/train
export WORK=${WORK:-$HOME/.cache/hey-holly-training}
mkdir -p "$WORK" && cd "$WORK"
PY=$WORK/venv/bin/python
OWW_COMMIT=368c03716d1e92591906a84949bc477f3a834455
VOICES_REV=b35e8d70c72a6e090b48d2886a80bce91d8a9593
HF=https://huggingface.co

# The voices behind each seeded set. HELD_V never trains; it is only for the held-out test (step 10).
TRAIN_V="en_GB-vctk-medium.onnx:0-79 en_GB-alba-medium.onnx en_GB-northern_english_male-medium.onnx en_GB-aru-medium.onnx:0-7 en_GB-semaine-medium.onnx:0-1"
US_V="en_US-arctic-medium.onnx:0-17 en_US-l2arctic-medium.onnx:0-23 en_US-bryce-medium.onnx en_US-danny-medium.onnx en_US-hfc_female-medium.onnx en_US-hfc_male-medium.onnx en_US-joe-medium.onnx en_US-john-medium.onnx en_US-kathleen-medium.onnx en_US-kristin-medium.onnx en_US-kusal-medium.onnx en_US-ljspeech-medium.onnx en_US-norman-medium.onnx en_US-reza_ibrahim-medium.onnx en_US-sam-medium.onnx en_US-mike-medium.onnx"
HELD_V="en_GB-vctk-medium.onnx:80-108 en_GB-aru-medium.onnx:8-11 en_GB-semaine-medium.onnx:2-3 en_GB-alan-medium.onnx en_GB-cori-medium.onnx en_GB-jenny_dioco-medium.onnx en_GB-southern_english_female-low.onnx en_US-lessac-medium.onnx en_US-ryan-medium.onnx en_US-amy-medium.onnx"

# Run 1's adversarial phrases, for Piper (step 4) and for the config (run1-v1.yml, steps 5-6). Superseded in step 7.
ADV_V1=("holly willoughby" "hollyoaks" "holly and ivy" "the holly and the ivy" "hey polly" "hey molly" "hollywood" "holby city" "jolly" "hey honey" "hey dolly" "hey ollie" "hey wally" "hey hollie" "hello holly" "oh holly" "holly" "hey jolly" "hey holland" "hey hello" "oh golly" "hey, hold it" "Holly Willoughby and Phillip Schofield" "on Hollyoaks tonight" "a holly bush" "jolly holiday" "hey Lolly" "hey Polly, put the kettle on")
CONFIG_V1_PHRASES='["holly willoughby", "hollyoaks", "holly and ivy", "the holly and the ivy", "hey polly", "hey molly", "hollywood", "holby city", "jolly", "hey honey", "hey dolly", "hey ollie", "hey wally", "hello holly", "oh holly", "holly", "hey jolly", "hey holland", "hey hello", "oh golly", "hey, hold it", "on hollyoaks tonight", "a holly bush", "jolly holiday", "hey lolly"]'
# The final phrases (the same as custom_negative_phrases in hey_holly.yml).
ADV_V2=("holly willoughby" "hollyoaks" "holly and ivy" "the holly and the ivy" "hey polly" "hey molly" "hollywood" "holby city" "jolly" "hey honey" "hey dolly" "hey wally" "oh golly" "on hollyoaks tonight" "a holly bush" "jolly holiday" "holly")

piper() { "$PY" -I "$TRAIN/gen_piper.py" "$@"; }
oww() { "$PY" openWakeWord/openwakeword/train.py --training_config "$@"; }
D=run1/hey_holly

step1() { # Code, environment and models
  [ -d openWakeWord ] || git clone https://github.com/dscripka/openWakeWord
  git -C openWakeWord checkout -q $OWW_COMMIT
  git -C openWakeWord apply --check "$TRAIN/openwakeword-augment-on-cpu.patch" 2>/dev/null \
    && git -C openWakeWord apply "$TRAIN/openwakeword-augment-on-cpu.patch"
  [ -d piper-sample-generator ] || git clone https://github.com/rhasspy/piper-sample-generator
  [ -d psg-v2 ] || git -C piper-sample-generator worktree add ../psg-v2 v2.0.0
  [ -f psg-v2/models/en_US-libritts_r-medium.pt ] || curl -fL -o psg-v2/models/en_US-libritts_r-medium.pt \
    https://github.com/rhasspy/piper-sample-generator/releases/download/v2.0.0/en_US-libritts_r-medium.pt
  [ -x "$PY" ] || uv venv --python 3.10 venv
  uv pip install --python "$PY" torch==2.5.1 torchaudio==2.5.1 --index-url https://download.pytorch.org/whl/cu124
  uv pip install --python "$PY" "numpy<2" onnxruntime-gpu==1.19.2 onnx==1.16.2 tqdm "scipy<1.13" scikit-learn \
    requests pyyaml mutagen==1.47.0 torchinfo==1.8.0 torchmetrics==1.2.0 speechbrain==0.5.14 audiomentations==0.33.0 \
    torch-audiomentations==0.11.0 acoustics==0.2.6 pronouncing==0.2.0 datasets==2.14.6 deep-phonemizer==0.0.19 \
    piper-phonemize==1.1.0 webrtcvad soundfile "pyarrow<15" "fsspec<=2023.10.0" piper-tts==1.2.0 \
    librosa==0.10.2.post1 "setuptools<70"
  uv pip install --python "$PY" --no-deps -e ./openWakeWord
  "$PY" -c "import openwakeword.utils as u; u.download_models(['hey_jarvis'])"  # also the melspectrogram/embedding models
  mkdir -p voices
  for v in $TRAIN_V $US_V $HELD_V; do
    f=${v%%:*}; [ -f voices/$f ] && continue
    IFS=- read -r lang name quality <<< "${f%.onnx}"
    for ext in onnx onnx.json; do
      curl -fL -o voices/${f%.onnx}.$ext "$HF/rhasspy/piper-voices/resolve/$VOICES_REV/en/$lang/$name/$quality/${f%.onnx}.$ext"
    done
  done
}

step2() { # Datasets (about 20 GB)
  mkdir -p data/audioset_parquet
  for f in openwakeword_features_ACAV100M_2000_hrs_16bit.npy validation_set_features.npy; do
    [ -f data/$f ] || curl -fL -o data/$f "$HF/datasets/davidscripka/openwakeword_features/resolve/main/$f"
  done
  for n in 09 10 11; do
    [ -f data/audioset_parquet/$n.parquet ] || curl -fL -o data/audioset_parquet/$n.parquet \
      "$HF/datasets/agkphysics/AudioSet/resolve/main/data/bal_train/$n.parquet"
  done
  "$PY" -I "$TRAIN/prep_data.py" rirs
  "$PY" -I "$TRAIN/prep_data.py" audioset
  "$PY" -I "$TRAIN/prep_data.py" fma 2
  "$PY" -I "$TRAIN/prep_data.py" holdout
}

step3() { # Configs. run1-v1: run 1's phrases (steps 5-6). run1: the final phrases (steps 7-9). run6: training (step 9).
  "$PY" - "$TRAIN/hey_holly.yml" "$CONFIG_V1_PHRASES" <<'EOF'
import json, sys, yaml
cfg = yaml.safe_load(open(sys.argv[1]))
cfg["output_dir"] = "./run1"
yaml.safe_dump(cfg, open("run1.yml", "w"), sort_keys=False)
cfg["custom_negative_phrases"] = json.loads(sys.argv[2])
yaml.safe_dump(cfg, open("run1-v1.yml", "w"), sort_keys=False)
EOF
  cp "$TRAIN/hey_holly.yml" run6.yml
  mkdir -p run1/hey_holly run6 && ln -sfn ../run1/hey_holly run6/hey_holly  # run 6 trains on run 1's features
}

step4() { # Seed Piper clips: UK positives, run 1's adversarial phrases, and the held-out test sets
  piper $D/positive_train 10000 --voices $TRAIN_V --texts "hey holly" "hey, holly" "Hey Holly." --seed 1 --prefix ukpos_
  piper $D/positive_test 1000 --voices $TRAIN_V --texts "hey holly" "Hey Holly." --seed 2 --prefix ukpos_
  piper $D/negative_train 5000 --voices $TRAIN_V --texts "${ADV_V1[@]}" --seed 3 --prefix ukadv_
  piper $D/negative_test 1000 --voices $TRAIN_V --texts "${ADV_V1[@]}" --seed 4 --prefix ukadv_
  piper eval/heldout_pos 1000 --voices $HELD_V --texts "hey holly" "Hey Holly." "Hey Holly, play the news." "Hey Holly, what's on BBC One?" --seed 11
  piper eval/adversarial 840 --voices $HELD_V --texts "${ADV_V1[@]}" --seed 12
  piper eval/jarvis_pos 400 --voices $HELD_V --texts "hey jarvis" "Hey Jarvis." "Hey Jarvis, play the news." "Hey Jarvis, what's on BBC One?" --seed 11
}

step5() { # LibriTTS-R renderings of run 1's phrases, then the pipeline fills each set up to 50,000 / 5,000
  "$PY" -I "$TRAIN/gen_libritts_adv.py" run1-v1.yml 5000 500
  oww run1-v1.yml --generate_clips
}

step6() { # Drop every seeded adversarial clip (run 1's phrases); the pipeline's own 40,000 + 3,500 stay
  rm -f $D/negative_train/ukadv_* $D/negative_train/ltadv_* $D/negative_test/ukadv_* $D/negative_test/ltadv_*
}

step7() { # Re-seed the final phrases (~100 Piper + ~100 LibriTTS-R each), then refill. The pipeline names its test
          # clips 0.wav, 1.wav, ..., so its refill of negative_test overwrites rather than adds: 3,840 in the end.
  piper $D/negative_train 1700 --voices $TRAIN_V --texts "${ADV_V2[@]}" --seed 23 --prefix ukadv_
  piper $D/negative_test 170 --voices $TRAIN_V --texts "${ADV_V2[@]}" --seed 24 --prefix ukadv_
  "$PY" -I "$TRAIN/gen_libritts_adv.py" run1.yml 1700 170
  oww run1.yml --generate_clips
}

step8() { # Swap 20,000 pipeline positives for more Piper voices: 10,000 UK (run 3), 10,000 US (run 4)
  "$PY" -I "$TRAIN/prune_positives.py" $D/positive_train 10000 7
  piper $D/positive_train 10000 --voices $TRAIN_V --texts "hey holly" "Hey Holly!" "Hey, Holly." "hey holly?" --seed 5 --prefix ukpos2_
  "$PY" -I "$TRAIN/prune_positives.py" $D/positive_train 10000 8
  piper $D/positive_train 10000 --voices $US_V --texts "hey holly" "Hey Holly!" "Hey, Holly." "hey holly?" "Hey Holly." --seed 6 --prefix uspos_
}

step9() { # Augment and compute features (run 4), then train run 6 on them. train.py exits 1 after saving the .onnx
          # (it then tries a tflite conversion that needs TensorFlow, which isn't installed).
  oww run1.yml --augment_clips --overwrite
  oww run6.yml --train_model || [ -f run6/hey_holly.onnx ]
  echo "model: $WORK/run6/hey_holly.onnx"
}

step10() { # Offline check, in a venv like the Pi's (openwakeword 0.6.0, --no-deps, as wake/install.sh does)
  [ -x oww060/bin/python ] || { uv venv --python 3.12 oww060
    uv pip install --python oww060/bin/python -r "$REPO/wake/requirements.txt"
    uv pip install --python oww060/bin/python --no-deps openwakeword==0.6.0; }
  for model in hey_jarvis "$WORK/run6/hey_holly.onnx"; do
    for set in heldout_pos adversarial tv; do
      oww060/bin/python "$REPO/tools/voice/score_clips.py" "$model" eval/$set | tail -1
    done
  done
  oww060/bin/python "$REPO/tools/voice/score_clips.py" hey_jarvis eval/jarvis_pos | tail -1
  oww060/bin/python -I "$TRAIN/fp_validation.py" openWakeWord/openwakeword/resources/models/hey_jarvis_v0.1.onnx
  oww060/bin/python -I "$TRAIN/fp_validation.py" run6/hey_holly.onnx
}

steps=("$@"); [ ${#steps[@]} -gt 0 ] || steps=(1 2 3 4 5 6 7 8 9 10)
for s in "${steps[@]}"; do echo "== step $s"; "step$s"; done
