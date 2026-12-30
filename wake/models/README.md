# Wake word models

Custom openWakeWord models (e.g. `hey_holly.onnx`) live here. They ship with each release, and `wake/install.sh`
copies them to `~/.baird/wake/models/`.

## hey_holly.onnx

"Hey Holly", trained 2026-12-29 on the dev PC (RTX 2070 Super) from synthetic speech only: Piper TTS voices, no
recordings of anyone. Not the default yet: it goes live only after the owner's acceptance test on the Pi (Task 8,
steps 4-5). To try it: `WakeModel=~/.baird/wake/models/hey_holly.onnx`.

- File: 415 KB, sha256 `34222fab8f0ca1efca430c96daa814a780d66ddff4964693dc0d0cb4228934b3`. DNN, layer size 64,
  input 16 x 96 (openWakeWord's shared melspectrogram and embedding models, v0.5.1 resources).
- Loads with openwakeword 0.6.0 (the Pi's version) and onnxruntime:
  `openwakeword.Model(wakeword_models=[path], inference_framework="onnx")`.
- Config: [`wake/train/hey_holly.yml`](../train/hey_holly.yml) (paths relative to the training work directory,
  `~/.cache/hey-holly-training`, never the repo).

### How it was trained

openWakeWord's automatic training (`openwakeword/train.py --generate_clips`, `--augment_clips`, `--train_model`), as
in its `notebooks/automatic_model_training.ipynb`.

Versions:

| What | Version |
|---|---|
| openWakeWord (training code) | github.com/dscripka/openWakeWord commit `368c037` (package 0.6.0), one local patch, below |
| piper-sample-generator | github.com/rhasspy/piper-sample-generator tag v2.0.0 (`195e3bd`), the API `train.py` calls; generator `en_US-libritts_r-medium.pt` from its v2.0.0 release |
| Piper voices (extra positives, adversarial phrases, held-out test) | huggingface.co/rhasspy/piper-voices revision `b35e8d7`, run with piper-tts 1.2.0 |
| Python | 3.10.22 (uv) |
| torch / torchaudio | 2.5.1+cu124 |
| onnxruntime-gpu / onnx | 1.19.2 / 1.16.2 |
| numpy / scipy | 1.26.4 / 1.12.0 |
| audiomentations / torch-audiomentations | 0.33.0 / 0.11.0 |
| speechbrain / acoustics / torchmetrics / torchinfo | 0.5.14 / 0.2.6 / 1.2.0 / 1.8.0 |
| datasets / pronouncing / deep-phonemizer / piper-phonemize / mutagen | 2.14.6 / 0.2.0 / 0.0.19 / 1.1.0 / 1.47.0 |

TensorFlow and onnx_tf were not installed: no `.tflite` is made (the Pi uses ONNX). `train.py` then fails *after*
saving the `.onnx` (its `--convert_to_tflite` flag defaults to the string "False", which is true).

Local patch ([`wake/train/openwakeword-augment-on-cpu.patch`](../train/openwakeword-augment-on-cpu.patch)): `openwakeword/data.py` `augment_clips` runs its second augmentation pass on the CPU instead of CUDA.
torch's cuFFT crashed (`CUFFT_INTERNAL_ERROR`, then SIGSEGV in `cufftXtMakePlanMany`) on this machine's driver
(620.70). Feature extraction (onnxruntime CUDA) and training (torch CUDA) stayed on the GPU.

Data:

| Set | Count | Source |
|---|---|---|
| Positives, train | 50,000 | 20,000 from the pipeline (LibriTTS-R generator, speaker-blended); 20,000 UK Piper voices (`en_GB-vctk` speakers 0-79, `alba`, `northern_english_male`, `aru` 0-7, `semaine` 0-1); 10,000 other US Piper voices (`arctic` 18 speakers, `l2arctic` 24, `bryce`, `danny`, `hfc_female`, `hfc_male`, `joe`, `john`, `kathleen`, `kristin`, `kusal`, `ljspeech`, `mike`, `norman`, `reza_ibrahim`, `sam`). Texts "hey holly" with varied punctuation. |
| Positives, validation (early stopping) | 5,000 | 4,000 pipeline, 1,000 UK training voices |
| Adversarial negatives, train | 50,000 | 46,600 from the pipeline (its phoneme-overlap texts plus the config's `custom_negative_phrases`); 1,700 UK training voices + 1,700 LibriTTS-R generator saying the custom phrases (~200 each) |
| Adversarial negatives, validation | 3,840 | the same way, 170 + 170 seeded |
| Generic negatives | ~2,000 h | `openwakeword_features_ACAV100M_2000_hrs_16bit.npy` (huggingface.co/datasets/davidscripka/openwakeword_features, 17.3 GB) |
| False-positive validation | ~11 h (10.7) | `validation_set_features.npy`, same dataset |
| Room impulse responses | 270 | `davidscripka/MIT_environmental_impulse_responses` |
| Background audio | 3.7 h + 1.75 h | AudioSet balanced-train shards 09-11 (`agkphysics/AudioSet`, parquet; 1,350 clips kept) and FMA small (`rudraml/fma`, 210 x 30 s); 150 AudioSet and 30 FMA clips held back for testing |

Custom adversarial phrases (controller ruling R12; no real false-wake clips were kept yet): Holly Willoughby,
Hollyoaks, holly and ivy, the holly and the ivy, hey Polly, hey Molly, Hollywood, Holby City, jolly, hey honey,
hey Dolly, hey Wally, oh golly, on Hollyoaks tonight, a holly bush, jolly holiday, holly.

Settings (see the config): 50,000 steps, `max_negative_weight` 750, `target_false_positives_per_hour` 1.0, batch
1024 ACAV + 50 adversarial + 100 positive, layer size 64, clips 2.0 s. Clip generation 12 min, augmentation and
features ~20 min, training ~20 min on the GPU. The final run reused the features of the run before it.

What it took (each tried in turn, all scored on the held-out set below):

| Run | Change | Held-out recall at 0.5 |
|---|---|---|
| 1 | defaults + ~400 renderings each of 25 custom phrases, some sounding like the target ("hey hollie", "hello holly", "oh holly", "hey holland", "hey jolly", "hey ollie", ...) | 0.00 (validation recall 0.02) |
| 2 | dropped the phrases that sound like the target; ~200 renderings each | 0.53 |
| 3 | 20,000 UK-voice positives; positive batch 100; `max_negative_weight` 750 | 0.73 |
| 4 | + 10,000 positives from 16 more US Piper voices | 0.75 |
| 5 | `target_false_positives_per_hour` 1.0 | 0.73 |
| 6 (this model) | layer size 64 | **0.90** |

The same held-out set was used to choose between these runs. Its 0.90 is therefore slightly optimistic for this
model, even though its voices never trained any of them.

### Retraining

[`wake/train/recipe.sh`](../train/recipe.sh) redoes it, in the order it was actually done. Work directory
`$WORK` (default `~/.cache/hey-holly-training`), about 25 GB and 2 hours. Run it whole, or by step number
(`wake/train/recipe.sh 4 5`). The steps:

1. Set up the code and environment: openWakeWord at `368c037` plus the patch, piper-sample-generator v2.0.0 and its
   generator, a venv with the versions above, and the Piper voices at revision `b35e8d7`.
2. Get the datasets: the ACAV100M and validation features, and AudioSet shards 09-11. Convert them with
   `prep_data.py audioset`, then fetch the MIT RIRs, FMA small (2 h), and hold back the TV-like test clips
   (`prep_data.py holdout`).
3. Write the configs: `run1-v1.yml` (run 1's 25 phrases), `run1.yml` (final phrases) and `run6.yml` (this config).
4. Seed Piper clips (`gen_piper.py`):
   - 10,000 UK positives (seed 1) and 1,000 UK validation positives (seed 2);
   - 5,000 + 1,000 renderings of run 1's phrases (seeds 3, 4);
   - the held-out sets (seeds 11, 12).
5. Add 5,000 + 500 LibriTTS-R renderings of run 1's phrases (`gen_libritts_adv.py`). Then run `--generate_clips`,
   which fills each set up to 50,000 / 5,000.
6. Delete every seeded adversarial clip. Run 1 showed that some of those phrases sound like the target.
7. Re-seed the final phrases: 1,700 + 170 Piper (seeds 23, 24) and 1,700 + 170 LibriTTS-R. Then refill with
   `--generate_clips`. The pipeline names its test clips `0.wav`, `1.wav`, ..., so the refill overwrote clips
   instead of adding them, and `negative_test` ended at 3,840.
8. Delete 10,000 pipeline positives (`prune_positives.py`, seed 7) and add 10,000 UK (seed 5). Delete another
   10,000 (seed 8) and add 10,000 US (seed 6).
9. Run `--augment_clips --overwrite`, then `--train_model` with `run6.yml`. This reuses the features through a
   symlink.
10. Score the model (`score_clips.py`, `fp_validation.py`).

`gen_piper.py` gives every clip a seeded random length scale (0.8-1.25), noise scale U(0.5, 0.9) and noise width
U(0.6, 1.0). The texts for each set are in `recipe.sh`. The clips are random, so a rerun gives an equivalent model,
not the same bytes.

### Offline check (synthetic)

`tools/voice/score_clips.py <model> <dir>`, threshold 0.5, 3 frames in a row (the wake service's rule), 1 s of
silence around each clip. "Wakes" = clips that would have woken the service.

| Set | Clips | hey_jarvis wakes | hey_holly wakes |
|---|---|---|---|
| Held-out "Hey Holly" (voices never used in training: `en_GB-vctk` 80-108, `aru` 8-11, `semaine` 2-3, `alan`, `cori`, `jenny_dioco`, `southern_english_female`, `en_US-lessac`, `ryan`, `amy`; texts "hey holly", "Hey Holly.", "Hey Holly, play the news.", "Hey Holly, what's on BBC One?") | 1,000 | 0 | **904 (recall 0.90)** |
| Adversarial phrases, held-out voices (the custom list + "hey hollie", "hello holly", "oh holly", "hey holland", ...) | 840 (810 excluding "hey hollie") | 0 | 86; 30 of them "hey hollie" (a homophone: a correct wake), so **56/810** false. All 56 from "oh holly" 19, "hey ollie" 18, "hey holland" 17, "hey honey" 1, "a holly bush" 1. The six named in the brief: 0. |
| TV-like audio held back from training (150 AudioSet + 30 FMA, 40 min) | 180 | 0 | 0 (max frame score 0.03) |
| openWakeWord validation features (10.7 h speech, music, noise; used for hey_holly's model selection, so flattering) | 10.7 h | 2 (0.19/h) | 0 |

For comparison, hey_jarvis on the same held-out voices saying "Hey Jarvis" (400 clips): 373 (0.93).

Held-out recall per voice: vctk 632/678, aru 88/110, semaine 52/53, alan 24/25, cori 18/19, jenny_dioco 22/25,
lessac 26/26, ryan 16/17, amy 14/20, southern_english_female (a low-quality 16 kHz voice) 12/27. Per text: "hey
holly" 241/250, "Hey Holly." 245/250, "Hey Holly, play the news." 188/250, "Hey Holly, what's on BBC One?" 230/250.

All of this is synthetic. The real comparison, on kept false-wake evidence and live tries on the sofa, is the
acceptance test on the Pi.
