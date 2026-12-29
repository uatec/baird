#!/bin/bash
# Installs or updates the wake-word service's files and virtualenv in ~/.baird/wake.
set -euo pipefail

SOURCE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
TARGET="$HOME/.baird/wake"

mkdir -p "$TARGET"
python3 -m venv "$TARGET/venv"
"$TARGET/venv/bin/pip" install -r "$SOURCE/requirements.txt"
# On its own, without its dependencies: it asks for tflite-runtime, which has no wheels past Python 3.11. It is run
# with ONNX instead, and what that needs is in requirements.txt.
"$TARGET/venv/bin/pip" install --no-deps openwakeword==0.6.0
cp "$SOURCE/baird_wake.py" "$SOURCE/endpoint.py" "$SOURCE/evidence.py" "$TARGET/"
