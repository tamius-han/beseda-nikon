#!/usr/bin/env bash
set -euo pipefail

PROJECT_DIR="$(cd "$(dirname "$0")" && pwd)"
cd "$PROJECT_DIR"

DIST_DIR="$PROJECT_DIR/dist"
LINUX_DIR="$DIST_DIR/linux"
APPIMAGE_DIR="$DIST_DIR/linux-appimage"

APP_NAME="Beseda Nikon"
APP_ID="BesedaNikon"

BUILD_DEPS="$PROJECT_DIR/build-deps"
LINUXDEPLOY="$BUILD_DEPS/linuxdeploy-x86_64.AppImage"

APPDIR="$APPIMAGE_DIR/${APP_ID}.AppDir"
DESKTOP_FILE="$APPIMAGE_DIR/${APP_ID}.desktop"
ICON_SRC="$PROJECT_DIR/img/app-meta/icon.png"
ICON_FILE="$APPIMAGE_DIR/${APP_ID}.png"
OUTPUT="$APPIMAGE_DIR/${APP_ID}-x86_64.AppImage"

LINUXDEPLOY_URL="https://github.com/linuxdeploy/linuxdeploy/releases/download/continuous/linuxdeploy-x86_64.AppImage"

# Check dependencies
mkdir -p "$BUILD_DEPS" "$DIST_DIR"
# Stop Godot from importing (and exporting) our own build folders
touch "$BUILD_DEPS/.gdignore" "$DIST_DIR/.gdignore"

if [[ ! -f "$LINUXDEPLOY" ]]; then
    echo "==> linuxdeploy not found. Downloading..."

    wget -O "$LINUXDEPLOY" "$LINUXDEPLOY_URL"
fi

chmod +x "$LINUXDEPLOY"

# Export Godot project
echo "==> Exporting Godot project..."

# Start clean, so a failed export cannot leave old files behind to be packaged
rm -rf "$LINUX_DIR"
mkdir -p "$LINUX_DIR" "$APPIMAGE_DIR"

"${GODOT:-godot-mono}" \
    --headless \
    --path "$PROJECT_DIR" \
    --export-release "Linux" \
    "$LINUX_DIR/${APP_NAME}.x86_64"

# Prepare AppDir
echo "==> Preparing AppDir..."

rm -rf "$APPDIR" "$OUTPUT"
mkdir -p "$APPDIR/usr/bin"

# Copy executable and PCK
cp "$LINUX_DIR/${APP_NAME}.x86_64" \
   "$APPDIR/usr/bin/${APP_ID}.x86_64"

cp "$LINUX_DIR/${APP_NAME}.pck" \
   "$APPDIR/usr/bin/${APP_ID}.pck"

# The .NET assemblies and runtime: the app will not start without them
DATA_DIRS=("$LINUX_DIR"/data_*)
if [[ ! -d "${DATA_DIRS[0]}" ]]; then
    echo "ERROR: .NET data folder missing from the Godot export."
    exit 1
fi
cp -r "${DATA_DIRS[@]}" "$APPDIR/usr/bin/"

# Optional LTTng tracing library: needs an old liblttng-ust that linuxdeploy cannot find
rm -f "$APPDIR"/usr/bin/data_*/libcoreclrtraceptprovider.so

# Copy icon (linuxdeploy places it inside the AppDir)
cp "$ICON_SRC" "$ICON_FILE"

# Create desktop entry
cat > "$DESKTOP_FILE" <<EOF
[Desktop Entry]
Name=$APP_NAME
Exec=$APP_ID.x86_64
Icon=$APP_ID
Type=Application
Categories=Game;
Terminal=false
EOF

# Generate AppImage
echo "==> Generating AppImage..."

# NO_STRIP: linuxdeploy's bundled strip fails on libraries from newer distros
# APPIMAGE_EXTRACT_AND_RUN: run linuxdeploy without needing FUSE
# LDAI_OUTPUT / OUTPUT: where to write the AppImage (new / old variable name)
NO_STRIP=1 APPIMAGE_EXTRACT_AND_RUN=1 LDAI_OUTPUT="$OUTPUT" OUTPUT="$OUTPUT" \
"$LINUXDEPLOY" \
    --appdir "$APPDIR" \
    --executable "$APPDIR/usr/bin/${APP_ID}.x86_64" \
    --desktop-file "$DESKTOP_FILE" \
    --icon-file "$ICON_FILE" \
    --output appimage

rm -f "$DESKTOP_FILE" "$ICON_FILE"

if [[ ! -f "$OUTPUT" ]]; then
    echo "ERROR: AppImage was not generated."
    exit 1
fi

echo "==> Build complete!"
echo "AppImage: $OUTPUT"
