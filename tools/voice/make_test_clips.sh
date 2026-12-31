#!/bin/bash
# Make the 12 synthetic voice requests used for the "Measured" table in
# docs/superpowers/specs/2026-12-29-hey-holly-design.md, so a re-measure uses the same clips.
# Piper's synthesis varies slightly from run to run, so the clips are equivalent, not byte-identical
# (07 came out 5.95 s the first time, 6.03 s on a rerun). Synthetic (Piper TTS), not anyone's voice. Writes NAME.wav (16 kHz mono s16) + NAME.txt.
#
#   tools/voice/make_test_clips.sh [out-dir]     # default /tmp/hey-holly-tts/samples
#   tools/voice/measure_server.py --url http://practical.local:8000 [out-dir]
#
# Needs ffmpeg/ffprobe and uv. Piper and its voices go in a scratch dir ($WORK), never the repo.
# Don't commit the audio.
set -euo pipefail
OUT=${1:-/tmp/hey-holly-tts/samples}
WORK=${WORK:-/tmp/hey-holly-tts}
mkdir -p "$WORK/raw" "$OUT"

if [ ! -x "$WORK/.venv/bin/python" ]; then
  uv venv -q -p 3.12 "$WORK/.venv"
  uv pip install -q -p "$WORK/.venv" piper-tts
fi
"$WORK/.venv/bin/python" -m piper.download_voices --data-dir "$WORK/voices" \
  en_GB-alan-medium en_GB-southern_english_female-low en_GB-northern_english_male-medium

declare -A VOICE=([alan]=en_GB-alan-medium [female]=en_GB-southern_english_female-low
                  [northern]=en_GB-northern_english_male-medium)

# name | voice | mix (none/noise/music) | padded length in s | text
CLIPS=$(cat <<'EOF'
01_jarvis_red_dwarf|alan|none|3|Hey Jarvis, play Red Dwarf.
02_holly_simpsons|female|none|3|Hey Holly, play The Simpsons.
03_holly_tv_off|northern|none|3|Hey Holly, TV off.
04_holly_bbc_one|alan|none|3|Hey Holly, put on BBC One.
05_holly_stranger_things|female|none|6|Hey Holly, play Stranger Things on Netflix.
06_holly_long_bake_off|northern|none|6|Hey Holly, can you play the latest episode of The Great British Bake Off please.
07_holly_long_detectorists|alan|none|3|Hey Holly, I would like to watch Detectorists from the beginning, series one episode one.
08_holly_channel4_noise|female|noise|3|Hey Holly, put on Channel 4.
09_jarvis_blackadder_music|northern|music|6|Hey Jarvis, play Blackadder Goes Forth.
10_holly_itv_music|alan|music|3|Hey Holly, switch to ITV.
11_holly_mandalorian_noise|northern|noise|6|Hey Holly, play The Mandalorian on Disney Plus.
12_holly_bluey_music|female|music|3|Hey Holly, play Bluey.
EOF
)

while IFS='|' read -r name voice mix pad text; do
  echo "$text" | "$WORK/.venv/bin/python" -m piper -m "$WORK/voices/${VOICE[$voice]}.onnx" -f "$WORK/raw/$name.wav" 2>/dev/null
  # 0.4 s lead-in, at least 3 s long, 16 kHz mono 16-bit
  ffmpeg -loglevel error -y -i "$WORK/raw/$name.wav" -af "adelay=400,apad=whole_dur=3" \
    -ar 16000 -ac 1 -sample_fmt s16 "$WORK/raw/${name}_16k.wav"
  dur=$(ffprobe -v error -show_entries format=duration -of csv=p=0 "$WORK/raw/${name}_16k.wav")
  case $mix in
    none) cp "$WORK/raw/${name}_16k.wav" "$WORK/raw/${name}_mix.wav" ;;
    noise) # pink noise under the voice
      ffmpeg -loglevel error -y -i "$WORK/raw/${name}_16k.wav" -f lavfi -i "anoisesrc=c=pink:a=0.06:r=16000:d=$dur" \
        -filter_complex "[0][1]amix=inputs=2:duration=first:normalize=0" \
        -ar 16000 -ac 1 -sample_fmt s16 "$WORK/raw/${name}_mix.wav" ;;
    music) # a pulsing A-major chord + brown noise, standing in for TV sound
      ffmpeg -loglevel error -y -i "$WORK/raw/${name}_16k.wav" \
        -f lavfi -i "sine=f=220:r=16000:d=$dur" -f lavfi -i "sine=f=277:r=16000:d=$dur" \
        -f lavfi -i "sine=f=330:r=16000:d=$dur" -f lavfi -i "anoisesrc=c=brown:a=0.03:r=16000:d=$dur" \
        -filter_complex "[1][2][3]amix=inputs=3,tremolo=f=2:d=0.7,volume=0.35[m];[0][m][4]amix=inputs=3:duration=first:normalize=0" \
        -ar 16000 -ac 1 -sample_fmt s16 "$WORK/raw/${name}_mix.wav" ;;
  esac
  # pad with silence to the clip's length (6 s for the "long request" clips)
  ffmpeg -loglevel error -y -i "$WORK/raw/${name}_mix.wav" -af "apad=whole_dur=$pad" \
    -ar 16000 -ac 1 -sample_fmt s16 "$OUT/$name.wav"
  echo "$text" > "$OUT/$name.txt"
  printf '%s %.2fs\n' "$name" "$(ffprobe -v error -show_entries format=duration -of csv=p=0 "$OUT/$name.wav")"
done <<< "$CLIPS"
