#!/bin/bash
# Installs/refreshes the Baird systemd user units from this package and
# (re)starts them. Run by update_baird.sh after every upgrade/rollback, and
# by hand for first-time setup.
set -euo pipefail

INSTALL_DIR="$HOME/.config/systemd/user"
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"

UNITS=(baird.service baird-updater.service baird-updater.timer)

mkdir -p "$INSTALL_DIR"

# 1. Copy every unit first...
for unit in "${UNITS[@]}"; do
    echo "Installing $unit..."
    cp "$SCRIPT_DIR/$unit" "$INSTALL_DIR/"
done

# 2. ...then reload once so systemd sees all of the new definitions before
#    anything is enabled or restarted.
systemctl --user daemon-reload

# A switch in config.ini (voice or echo_cancel), read by the wake service's own parser: prints on, off, or unknown when
# it couldn't be read (python3 or the parser failing), which is never taken as off.
wake_setting() {
    [ -d "$SCRIPT_DIR/wake" ] || {
        echo off
        return
    }
    local status=0
    python3 -I -B -c 'import os, sys
sys.path.insert(0, sys.argv[1])
import baird_wake
sys.exit(0 if getattr(baird_wake.load_config(os.path.expanduser(baird_wake.CONFIG_PATH)), sys.argv[2]) else 3)' \
        "$SCRIPT_DIR/wake" "$1" >&2 || status=$?
    case "$status" in
    0) echo on ;;
    3) echo off ;;
    *) echo unknown ;;
    esac
}
VOICE="$(wake_setting voice)"
ECHO_CANCEL="$(wake_setting echo_cancel)"

# Echo cancellation for the voice input (wake/pipewire/50-baird-echo-cancel.conf), when Voice and VoiceEchoCancel are
# both on; taken out again otherwise. Like the wake service, nothing here fails this script.
#
# Done before Baird and the wake service are (re)started, because PipeWire only reads its drop-ins when it starts:
# restarting it cuts off every stream, so Baird's mpv or browser would be left playing into a sink that has gone, and
# the wake service's recordings would stop. Baird and the wake service are restarted below anyway, after this, so they
# start against the new PipeWire. pipewire-pulse and wireplumber go with it: both are clients of the old daemon, and
# WirePlumber has to link the new nodes. Only when the file actually changed, as it interrupts the sound.
ECHO_CANCEL_SOURCE="$SCRIPT_DIR/wake/pipewire/50-baird-echo-cancel.conf"
ECHO_CANCEL_TARGET="$HOME/.config/pipewire/pipewire.conf.d/50-baird-echo-cancel.conf"
echo_cancel_changed=""
if [ "$VOICE" = off ]; then
    remove_echo_cancel=1
elif [ "$VOICE" = unknown ] || [ "$ECHO_CANCEL" = unknown ]; then
    remove_echo_cancel=""
    echo "WARNING: couldn't read Voice or VoiceEchoCancel from config.ini; PipeWire's echo cancellation is left as it is."
elif [ "$ECHO_CANCEL" = on ]; then
    remove_echo_cancel=""
    if ! cmp -s "$ECHO_CANCEL_SOURCE" "$ECHO_CANCEL_TARGET"; then
        if mkdir -p "$(dirname "$ECHO_CANCEL_TARGET")" && cp "$ECHO_CANCEL_SOURCE" "$ECHO_CANCEL_TARGET"; then
            echo "VoiceEchoCancel is on: installed $ECHO_CANCEL_TARGET."
            echo_cancel_changed=1
        else
            echo "WARNING: couldn't install PipeWire's echo cancellation; Voice listens to the microphone as it is."
        fi
    fi
else
    remove_echo_cancel=1
fi
if [ -n "$remove_echo_cancel" ] && [ -e "$ECHO_CANCEL_TARGET" ]; then
    if rm -f "$ECHO_CANCEL_TARGET"; then
        echo "VoiceEchoCancel or Voice is off: removed $ECHO_CANCEL_TARGET."
        echo_cancel_changed=1
    else
        echo "WARNING: couldn't remove $ECHO_CANCEL_TARGET."
    fi
fi
if [ -n "$echo_cancel_changed" ]; then
    if systemctl --user restart pipewire pipewire-pulse wireplumber; then
        echo "PipeWire restarted for the echo cancellation change."
    else
        echo "WARNING: couldn't restart PipeWire; the echo cancellation change applies after the next reboot."
    fi
fi

# 3. Enable and (re)start the app and the updater timer. The updater service
#    itself is not enabled; the timer triggers it.
# Automatic updates can be paused: touch ~/.baird/auto-update-paused (updates on demand, e.g. Settings → Update,
# still work, and leave the timer off).
PAUSED_MARKER="$HOME/.baird/auto-update-paused"
for unit in baird.service baird-updater.timer; do
    if [ "$unit" = baird-updater.timer ] && [ -e "$PAUSED_MARKER" ]; then
        systemctl --user disable --now "$unit" 2>/dev/null || true
        echo "Automatic updates are paused ($PAUSED_MARKER): $unit left off."
        continue
    fi
    systemctl --user enable "$unit"
    # Clear any start-limit-hit / failed state, otherwise restart is refused.
    systemctl --user reset-failed "$unit" 2>/dev/null || true
    systemctl --user restart "$unit"
    echo "$unit installed and restarted."
    echo "Status: systemctl --user status $unit"
    echo "----------------------------------------"
done

# 4. Install/refresh the yt-dlp mpv uses (non-fatal).
"$SCRIPT_DIR/update_ytdlp.sh"

# 5. The wake-word service, only when Voice is on in config.ini (read by the service's own parser). Nothing here
#    fails this script: update_baird.sh would roll Baird back over voice.
# Chained with && because set -e has no effect in a function called before ||.
install_wake() {
    # The time limit keeps a stuck download from holding up the updater.
    timeout -k 10 600 bash "$SCRIPT_DIR/wake/install.sh" &&
        cp "$SCRIPT_DIR/baird-wake.service" "$INSTALL_DIR/" &&
        systemctl --user daemon-reload &&
        systemctl --user enable baird-wake.service &&
        { systemctl --user reset-failed baird-wake.service 2>/dev/null || true; } &&
        systemctl --user restart baird-wake.service
}

if [ "$VOICE" = unknown ]; then
    echo "WARNING: couldn't read Voice from config.ini; the wake-word service is left as it is."
elif [ "$VOICE" = on ]; then
    echo "Voice is on: installing baird-wake.service..."
    if install_wake; then
        echo "baird-wake.service installed and restarted."
    else
        echo "WARNING: couldn't install the wake-word service; Baird carries on without it. Retried at the next install."
    fi
fi

echo "All services installed successfully."
