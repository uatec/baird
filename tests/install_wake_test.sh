#!/bin/bash
# Tests the wake-word step of install_service.sh (and wake/install.sh) against a temp $HOME, with venv, pip and
# systemctl stubbed. Run: bash tests/install_wake_test.sh
set -uo pipefail

REPO="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT
FAILED=0
export REAL_PYTHON3 LOG="$WORK/calls.log"
# The interpreter itself, not a version manager's shim, which would find the stub again.
REAL_PYTHON3="$(python3 -c 'import sys; print(sys.executable)')"

# ------------------------------------------------------------------ stubs ---
mkdir -p "$WORK/bin"
cat >"$WORK/bin/python3" <<'STUB'
#!/bin/bash
# "python3 -m venv DIR" makes a fake venv whose pip only logs; anything else is the real python3.
if [ "${1:-}" = -m ] && [ "${2:-}" = venv ]; then
    echo "venv $3" >>"$LOG"
    mkdir -p "$3/bin"
    printf '#!/bin/bash\necho "pip $*" >>"$LOG"\n[ -z "${PIP_FAILS:-}" ]\n' >"$3/bin/pip"
    printf '#!/bin/bash\n' >"$3/bin/python"
    chmod +x "$3/bin/pip" "$3/bin/python"
    exit 0
fi
exec "$REAL_PYTHON3" "$@"
STUB
printf '#!/bin/bash\necho "systemctl $*" >>"$LOG"\n[ -z "${PIPEWIRE_FAILS:-}" ] || [[ "$*" != *pipewire* ]]\n' >"$WORK/bin/systemctl"
chmod +x "$WORK/bin/"*
export PATH="$WORK/bin:$PATH"

# A package laid out as the release zip is, with a yt-dlp updater that doesn't go to the network.
PKG="$WORK/pkg"
mkdir -p "$PKG"
cp "$REPO"/install_service.sh "$REPO"/*.service "$REPO"/*.timer "$PKG/"
cp -r "$REPO/wake" "$PKG/wake"
printf '#!/bin/bash\n' >"$PKG/update_ytdlp.sh"
chmod +x "$PKG/install_service.sh" "$PKG/update_ytdlp.sh"
mkdir -p "$PKG/wake/models"
echo model >"$PKG/wake/models/test.onnx"

# ---------------------------------------------------------------- helpers ---
check() { # description, command...
    local what="$1"
    shift
    if "$@"; then echo "ok   - $what"; else
        echo "FAIL - $what"
        FAILED=1
    fi
}
new_home() { # config.ini contents, or nothing for no config.ini
    export HOME="$WORK/home$((++HOMES))"
    mkdir -p "$HOME/.baird"
    [ $# = 0 ] || printf '%b' "$1" >"$HOME/.baird/config.ini"
}
HOMES=0
install() {
    : >"$LOG"
    "$PKG/install_service.sh" >"$WORK/out.log" 2>&1
}
called() { grep -qF -- "$1" "$LOG"; }
not_called() { ! called "$1"; }
UNIT=.config/systemd/user/baird-wake.service
DROPIN=.config/pipewire/pipewire.conf.d/50-baird-echo-cancel.conf
RESTART_PIPEWIRE="systemctl --user restart pipewire pipewire-pulse wireplumber"
# The line number of the first call that has $1 in it, or nothing.
line_of() { grep -nF -- "$1" "$LOG" | head -1 | cut -d: -f1; }

# --------------------------------------------------------------- Voice on ---
new_home '[Baird]\nVoice=on\n'
check "first install succeeds" install
check "first install runs pip on the requirements" called "pip install -r $PKG/wake/requirements.txt"
check "first install adds openwakeword without dependencies" called "pip install --no-deps openwakeword==0.6.0"
check "Python files copied" cmp -s "$PKG/wake/baird_wake.py" "$HOME/.baird/wake/baird_wake.py"
check "models copied" test -f "$HOME/.baird/wake/models/test.onnx"
check "requirements hash written" test -s "$HOME/.baird/wake/.requirements.sha256"
check "unit copied" cmp -s "$PKG/baird-wake.service" "$HOME/$UNIT"
check "unit enabled" called "systemctl --user enable baird-wake.service"
check "unit restarted" called "systemctl --user restart baird-wake.service"

echo "# changed" >>"$PKG/wake/endpoint.py"
echo model2 >"$PKG/wake/models/test.onnx"
check "second install succeeds" install
check "second install doesn't run pip" not_called "pip "
check "second install refreshes the Python files" cmp -s "$PKG/wake/endpoint.py" "$HOME/.baird/wake/endpoint.py"
check "second install refreshes the models" cmp -s "$PKG/wake/models/test.onnx" "$HOME/.baird/wake/models/test.onnx"
check "second install restarts the unit" called "systemctl --user restart baird-wake.service"

echo "# changed" >>"$PKG/wake/requirements.txt"
install
check "changed requirements run pip again" called "pip install -r"
check "a working venv is kept, not made again" not_called "venv "

rm "$HOME/.baird/wake/venv/bin/python"
install
check "a venv with no python is made again" called "venv "
check "and has pip run in it" called "pip install -r"

# ------------------------------------------------- the config, as .NET reads ---
new_home 'Other=1\n  [baird]\n   voice = "On"\n'
install
check "indented, quoted, any-case Voice is on" test -f "$HOME/$UNIT"

# ---------------------------------------------------------------- failures ---
new_home '[Baird]\nVoice=on\n'
export PIP_FAILS=1
check "a failing pip doesn't fail install_service.sh" install
check "a failing pip is logged" grep -q "WARNING: .*wake" "$WORK/out.log"
check "a failing pip leaves no hash" test ! -e "$HOME/.baird/wake/.requirements.sha256"
check "a failing pip doesn't touch the unit" test ! -e "$HOME/$UNIT"
check "Baird is still restarted" called "systemctl --user restart baird.service"
unset PIP_FAILS
install
check "the next install tries pip again" called "pip install -r"

# -------------------------------------------------------------- Voice off ---
for config in none '[Baird]\nVoice=off\n' '[Baird]\n;Voice=on\n' '[Baird]\n/Voice=on\n' 'Voice=on\n' '[Other]\nVoice=on\n'; do
    if [ "$config" = none ]; then new_home; else new_home "$config"; fi
    check "Voice off ($config): install succeeds" install
    check "Voice off ($config): no ~/.baird/wake" test ! -e "$HOME/.baird/wake"
    check "Voice off ($config): no wake unit or systemctl call" not_called baird-wake
    check "Voice off ($config): no unit file" test ! -e "$HOME/$UNIT"
done

# ---------------------------------------------------------- echo cancel ---
new_home '[Baird]\nVoice=on\n'
install
check "echo cancel off by default: no drop-in" test ! -e "$HOME/$DROPIN"
check "echo cancel off by default: PipeWire left alone" not_called pipewire

new_home '[Baird]\nVoice=on\nVoiceEchoCancel=on\n'
check "echo cancel on: install succeeds" install
check "echo cancel on: the drop-in is installed" cmp -s "$PKG/wake/pipewire/50-baird-echo-cancel.conf" "$HOME/$DROPIN"
check "echo cancel on: PipeWire restarted" called "$RESTART_PIPEWIRE"
check "echo cancel on: PipeWire restarted before Baird, so Baird starts on the new sink" \
    test "$(line_of "$RESTART_PIPEWIRE")" -lt "$(line_of "restart baird.service")"
check "echo cancel on: PipeWire restarted before the wake service" \
    test "$(line_of "$RESTART_PIPEWIRE")" -lt "$(line_of "restart baird-wake.service")"
install
check "echo cancel still on: the drop-in is kept" test -f "$HOME/$DROPIN"
check "echo cancel unchanged: PipeWire not restarted" not_called pipewire

echo "# changed" >>"$PKG/wake/pipewire/50-baird-echo-cancel.conf"
install
check "a changed drop-in is installed" cmp -s "$PKG/wake/pipewire/50-baird-echo-cancel.conf" "$HOME/$DROPIN"
check "a changed drop-in restarts PipeWire" called "$RESTART_PIPEWIRE"

printf '[Baird]\nVoice=on\nVoiceEchoCancel=off\n' >"$HOME/.baird/config.ini"
install
check "echo cancel switched off: the drop-in is removed" test ! -e "$HOME/$DROPIN"
check "echo cancel switched off: PipeWire restarted" called "$RESTART_PIPEWIRE"
install
check "echo cancel still off: PipeWire not restarted" not_called pipewire

printf '[Baird]\nVoice=on\nVoiceEchoCancel=on\n' >"$HOME/.baird/config.ini"
install
printf '[Baird]\nVoice=off\nVoiceEchoCancel=on\n' >"$HOME/.baird/config.ini"
install
check "Voice switched off: the drop-in is removed" test ! -e "$HOME/$DROPIN"
check "Voice switched off: PipeWire restarted" called "$RESTART_PIPEWIRE"

new_home '[Baird]\nVoiceEchoCancel=on\n'
install
check "echo cancel without Voice: no drop-in" test ! -e "$HOME/$DROPIN"
check "echo cancel without Voice: PipeWire left alone" not_called pipewire

mkdir -p "$HOME/.config/pipewire/pipewire.conf.d"
echo mine >"$HOME/.config/pipewire/pipewire.conf.d/60-owner.conf"
install
check "other drop-ins are left alone" test -f "$HOME/.config/pipewire/pipewire.conf.d/60-owner.conf"

# A setting that can't be read (the parser failing) is never taken as off.
new_home '[Baird]\nVoice=on\nVoiceEchoCancel=on\n'
install
cp "$PKG/wake/baird_wake.py" "$WORK/baird_wake.py.good"
echo "raise ImportError('broken')" >>"$PKG/wake/baird_wake.py"
check "an unreadable setting: install succeeds" install
check "an unreadable setting: the drop-in is kept" test -f "$HOME/$DROPIN"
check "an unreadable setting: PipeWire not restarted" not_called pipewire
check "an unreadable setting is logged" grep -q "WARNING: couldn't read Voice or VoiceEchoCancel" "$WORK/out.log"
check "an unreadable setting: the wake service is left as it is" not_called baird-wake
check "an unreadable setting: Baird is still restarted" called "systemctl --user restart baird.service"
cp "$WORK/baird_wake.py.good" "$PKG/wake/baird_wake.py"

new_home '[Baird]\nVoice=on\nVoiceEchoCancel=on\n'
export PIPEWIRE_FAILS=1
check "a failing PipeWire restart doesn't fail install_service.sh" install
check "a failing PipeWire restart is logged" grep -q "WARNING: .*PipeWire" "$WORK/out.log"
check "Baird is still restarted after a failing PipeWire restart" called "systemctl --user restart baird.service"
unset PIPEWIRE_FAILS

check "nothing written into the package" test -z "$(find "$PKG" -name __pycache__ -newer "$PKG/update_ytdlp.sh")"

[ "$FAILED" = 0 ] && echo "PASS" || echo "FAILED"
exit "$FAILED"
