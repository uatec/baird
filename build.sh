#!/bin/bash
set -euo pipefail

# Define output directory
OUTPUT_DIR="./publish"
mkdir -p "$OUTPUT_DIR"

echo "Cleaning previous builds..."
dotnet clean Baird/Baird.csproj
rm -rf "$OUTPUT_DIR"

echo "Building for Raspberry Pi (linux-arm64)..."
dotnet publish Baird/Baird.csproj \
    -c Release \
    -r linux-arm64 \
    --self-contained true \
    -p:PublishSingleFile=true \
    -p:PublishTrimmed=true \
    -p:Version="${BUILD_VERSION:-1.0.0}" \
    -o "$OUTPUT_DIR/linux-arm64"
    
cp 99-baird.rules "$OUTPUT_DIR/linux-arm64/"
cp install_deps.sh "$OUTPUT_DIR/linux-arm64/"
cp baird.service "$OUTPUT_DIR/linux-arm64/"
cp install_service.sh "$OUTPUT_DIR/linux-arm64/"
cp update_baird.sh "$OUTPUT_DIR/linux-arm64/"
cp update_ytdlp.sh "$OUTPUT_DIR/linux-arm64/"
cp baird-updater.service "$OUTPUT_DIR/linux-arm64/"
cp baird-updater.timer "$OUTPUT_DIR/linux-arm64/"
cp baird-wake.service "$OUTPUT_DIR/linux-arm64/"
# The wake-word service (install_service.sh installs it when Voice is on), without its tests.
cp -r wake "$OUTPUT_DIR/linux-arm64/wake"
rm -rf "$OUTPUT_DIR/linux-arm64/wake/tests"
find "$OUTPUT_DIR/linux-arm64/wake" \( -name __pycache__ -o -name .pytest_cache \) -prune -exec rm -rf {} +
cp configure_pi.sh "$OUTPUT_DIR/linux-arm64/"
cp -r pi/boot-splash "$OUTPUT_DIR/linux-arm64/boot-splash"

