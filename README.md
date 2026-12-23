# Baird

An Avalonia UI application for Linux Framebuffer (Raspberry Pi).

## Sign in to streaming services from a phone

Open **Settings → Sources** on the paired web remote and tap a provider. Settings shows the last known state. If a session has expired but still says **Signed in**, choose **Check sign-in again**. Stop browser playback before using another service in the shared browser.

| Provider | How sign-in works |
| --- | --- |
| Netflix | Uses `NETFLIX_USER` and `NETFLIX_PASS`. If prompted, paste or type the six-digit code and tap **Verify**. Reopen the row to finish a pending request. **Start a new sign-in** may trigger another code. |
| Disney+ | Checks the browser session and signs in with `DISNEY_USER` and `DISNEY_PASS` if needed. |
| ITVX | Settings checks Chromium for an existing ITVX session after restart. Sign-in uses `ITVX_USER` and `ITVX_PASS` and selects the password option if ITVX emails a code. After a password refusal, check the credentials and restart Baird. |
| Channel 4 | Tap **Channel 4** to open sign-in directly on your home network or through Tailscale. If private HTTPS is configured, follow the secure remote prompt. Enter each field, tap **Fill**, then tap the corresponding button in the live page. |
| Jellyfin | Renews the access token using `JELLYFIN_USER` and `JELLYFIN_PASS` at the configured Jellyfin server. |

Saved credentials come from `~/.baird/config.ini` on the Pi. Restart Baird after changing them. Channel 4 uses a dedicated connection to control the Pi’s browser. On HTTP the password and page images travel unencrypted between phone and Pi. Baird does not store the password. The other services use saved credentials. The Netflix verification code travels over the remote's WebSocket, which is unencrypted when the remote is opened over HTTP. Only use this feature on a trusted network.

### Optional private HTTPS for Channel 4

Use Tailscale Serve to proxy HTTPS on the Pi to the local Baird listener, for example `tailscale serve --bg http://127.0.0.1:8099`. Configure the Baird user service with `Environment=BAIRD_PHONE_HTTPS_HOST=baird.example.ts.net` in a `[Service]` drop-in, substituting the Pi’s full Tailscale DNS name without a trailing dot. Reload the user manager and restart Baird. Keep the endpoint private to the tailnet.

Once configured, only a paired phone using that HTTPS origin can open the interactive view. The session ends when you close it, disconnect, or reach the ten-minute limit. Channel 4 may still reject a sign-in or ask for further verification. Sign-in on the TV remains available from the playback screen.

## Prerequisites
- [.NET 9 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/9.0)
## Development

### Code Formatting

This repository uses `.editorconfig` to enforce consistent code formatting standards. All code must follow these formatting rules before being committed.

#### Setting Up Git Hooks (Recommended)

To automatically check code formatting before each commit, run the setup script:

```bash
./setup-hooks.sh
```

This configures git to use pre-commit hooks that will prevent you from committing code that doesn't follow the formatting standards.

#### Manual Formatting

To format your code manually, run:

```bash
dotnet format
```

To check if your code follows the formatting rules without making changes:

```bash
dotnet format --verify-no-changes
```

#### CI Formatting Checks

The CI pipeline automatically checks that all code follows the formatting standards. Pull requests with formatting issues will be rejected. If the CI reports formatting issues, run `dotnet format` locally and commit the changes.

## Configuration

Baird uses standard Microsoft.Extensions.Configuration for settings, prioritizing INI files. You can configure the application using:

1.  **`config.ini`**: Create a file named `config.ini` in the application directory OR in `~/.baird/config.ini`. See `config.example.ini` for a template.
2.  **Environment Variables**: Set environment variables matching the configuration keys.

### Key Configuration Options

| Key | Description | Default |
| :--- | :--- | :--- |
| `TVH_URL` | URL for TvHeadend server | `http://localhost:9981` |
| `TVH_USER` | TvHeadend username | `unknown` |
| `TVH_PASS` | TvHeadend password | `unknown` |
| `JELLYFIN_URL` | URL for Jellyfin server | `http://localhost:8096` |
| `JELLYFIN_USER` | Jellyfin username | `unknown` |
| `JELLYFIN_PASS` | Jellyfin password | `unknown` |
| `BAIRD_FULLSCREEN` | Set to `true` to force fullscreen mode | `false` |

## Testing on macOS
While the production environment runs on Linux as a fullscreen framebuffer application, you can test the application on macOS in desktop mode.

### Setup for macOS Testing
1. **Install Homebrew** (if not already installed):
   ```bash
   /bin/bash -c "$(curl -fsSL https://raw.githubusercontent.com/Homebrew/install/HEAD/install.sh)"
   ```

2. **Install Dependencies:**
   ```bash
   chmod +x install_deps.sh
   ./install_deps.sh
   ```
   This will automatically detect macOS and install libmpv via Homebrew.

3. **Run Application:**
   ```bash
   dotnet run --project Baird/Baird.csproj
   ```
   The application will automatically run in desktop mode on macOS.

**Note:** The application uses platform-specific libmpv bindings (`libmpv.2.dylib` on macOS, `libmpv.so.2` on Linux), so the same codebase works for both testing and production.

## Building for Deployment
Run the build script to create self-contained binaries for Raspberry Pi (Linux ARM64) and Generic Linux (x64):
```bash
./build.sh
```
Artifacts are created in `publish/`.

## Deployment

### Raspberry Pi (Linux ARM64)
1. **Transfer files:**
   ```bash
   scp publish/linux-arm64/Baird user@raspberrypi:/home/user/
   scp publish/linux-arm64/99-baird.rules user@raspberrypi:/home/user/
   scp publish/linux-arm64/install_deps.sh user@raspberrypi:/home/user/
   scp publish/linux-arm64/configure_pi.sh user@raspberrypi:/home/user/
   ```

2. **One-time Raspberry Pi OS setup:**
   Run the Pi configuration script to enable Full KMS, install required libraries, and apply system-level video playback optimisations:
   ```bash
   chmod +x configure_pi.sh
   sudo ./configure_pi.sh
   sudo reboot
   ```
   This script:
   - Enables the Full KMS overlay (`vc4-kms-v3d`) in `/boot/config.txt` for proper DRM/KMS and OpenGL support.
   - Installs `libmpv`, `libdrm`, and other required libraries.
   - Adds the current user to the `video` and `input` groups.
   - Configures contiguous GPU memory (CMA) and disables console blanking.

3. **Install Dependencies (One-time setup):**
    ```bash
    chmod +x install_deps.sh
    sudo ./install_deps.sh
    ```

4. **Configure Permissions (One-time setup):**
   On the Pi, install udev rules to allow non-root access to `/dev/dri/card0` and input devices:
   ```bash
   sudo cp 99-baird.rules /etc/udev/rules.d/
   sudo udevadm control --reload-rules && sudo udevadm trigger
   sudo usermod -aG video,input $USER
   # Logout and login again for group changes to take effect
   ```

5. **Run Application:**
   ```bash
   chmod +x Baird
   ./Baird
   ```
   *Note: Ensure no other display server (X11/Wayland) is holding the DRM device if running in framebuffer mode.*

#### Raspberry Pi hardware-decoding notes

Baird automatically uses the Raspberry Pi VideoCore hardware decoder (`hwdec=rpi`) when running on Linux ARM64.  If the firmware or kernel does not support this mode, mpv falls back to software decoding automatically.

Interpolation and display-resample sync are **disabled by default** on all platforms to reduce GPU load on the Pi.  If you have headroom, you can enable them by setting the relevant properties in `MpvPlayer.cs` (see comments in that file).

### Linux VM (x64)
1. **Transfer files:**
   ```bash
   scp publish/linux-x64/Baird user@vm:/home/user/
   ```

2. **Run Application:**
   ```bash
   chmod +x Baird
   ./Baird
   ```

## Smoke Testing

A simple smoke test strategy to verify the application is running and consuming resources.

### On Device (Pi/VM)

1. **Start the application in background:**
   ```bash
   ./Baird &
   PID=$!
   ```

2. **Verify Process:**
   Check if the process is still running after a few seconds:
   ```bash
   sleep 5
   ps -p $PID
   ```

3. **Verify GPU Usage (Raspberry Pi/Intel):**
   Install `IGT GPU Tools` (if available for your platform):
   ```bash
   sudo apt-get install intel-gpu-tools  # or platform equivalent
   sudo intel_gpu_top
   ```
   *Look for the `Baird` process in the client list.*

4. **Verify Input/Output:**
   - Ensure the "Hello World" text is visible on the connected display.
   - Click the "Exit" button to verify input handling and graceful shutdown.
