#!/bin/bash
# (Re)create Baird's voice server on this PC (needs Docker and an NVIDIA GPU), then warm it up. The Pi asks it through
# Baird:VoiceServer=http://<this PC>:8000 and Baird:VoiceServerModel=Systran/faster-whisper-large-v3.
#
#   tools/voice/run_speech_server.sh
set -euo pipefail
MODEL=Systran/faster-whisper-large-v3

docker rm -f baird-speech >/dev/null 2>&1 || true
docker run -d --name baird-speech --restart unless-stopped --gpus all -p 8000:8000 \
  -v baird-speech-cache:/home/ubuntu/.cache/huggingface \
  -e LOG_LEVEL=info -e ENABLE_UI=false -e STT_MODEL_TTL=-1 \
  -e "PRELOAD_MODELS=[\"$MODEL\"]" -e WHISPER__COMPUTE_TYPE=float16 \
  ghcr.io/speaches-ai/speaches:0.9.0-rc.3-cuda

# Warm-up: the first request after a start takes ~8 s (the model loads), longer than the 5 s Baird waits, so the Pi would
# do the viewer's first request itself. Spend it on a second of silence here instead. Retried while the server comes up
# (the very first start downloads the model, which takes minutes).
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
python3 -I - "$work/silence.wav" <<'PY'
import sys, wave

with wave.open(sys.argv[1], "wb") as out:
    out.setnchannels(1)
    out.setsampwidth(2)
    out.setframerate(16000)
    out.writeframes(bytes(2 * 16000))
PY
echo "Waiting for the server to answer..."
curl --silent --show-error --fail --output /dev/null \
  --retry 300 --retry-delay 2 --retry-all-errors --retry-max-time 900 --max-time 120 \
  -F "file=@$work/silence.wav" -F "model=$MODEL" -F language=en -F response_format=json \
  http://localhost:8000/v1/audio/transcriptions
echo "Ready."
