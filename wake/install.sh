#!/bin/bash
# Installs or updates the wake-word service's files and virtualenv in ~/.baird/wake.
set -euo pipefail

SOURCE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
TARGET="$HOME/.baird/wake"

mkdir -p "$TARGET"

# The virtualenv is only set up again when the requirements change. The hash is written last, so a failed or
# interrupted install is tried again.
STAMP="$TARGET/.requirements.sha256"
HASH="$(sha256sum <"$SOURCE/requirements.txt")"
if [ ! -x "$TARGET/venv/bin/python" ] || [ "$(cat "$STAMP" 2>/dev/null)" != "$HASH" ]; then
    rm -f "$STAMP"
    # A venv that works is kept: python3 may not be the one it was made with (the updater puts Homebrew's first).
    "$TARGET/venv/bin/python" -m pip --version >/dev/null 2>&1 || python3 -m venv "$TARGET/venv"
    "$TARGET/venv/bin/pip" install -r "$SOURCE/requirements.txt"
    # On its own, without its dependencies: it asks for tflite-runtime, which has no wheels past Python 3.11. It is run
    # with ONNX instead, and what that needs is in requirements.txt.
    "$TARGET/venv/bin/pip" install --no-deps openwakeword==0.6.0
    echo "$HASH" >"$STAMP"
fi

cp "$SOURCE/baird_wake.py" "$SOURCE/endpoint.py" "$SOURCE/evidence.py" "$TARGET/"
# Custom wake word models, if there are any.
if [ -d "$SOURCE/models" ]; then
    mkdir -p "$TARGET/models"
    cp -r "$SOURCE/models/." "$TARGET/models/"
fi
