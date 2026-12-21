#!/usr/bin/env bash
# Builds artifacts/GitSplice-<version>-<runtime>.zip containing GitSplice.app. Run on macOS
# (needs iconutil, codesign, ditto). Usage: packaging/macos/build.sh osx-arm64|osx-x64
#
# The app is ad-hoc signed, not notarized (that needs a paid Apple Developer ID). macOS
# therefore blocks the first launch of a downloaded copy; see README for how to open it.
set -euo pipefail
cd "$(dirname "$0")/../.."
runtime="${1:-osx-arm64}"
version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' src/GitSplice.App/GitSplice.App.csproj)
work_folder="artifacts/macos-${runtime}"
app_folder="${work_folder}/GitSplice.app"
rm -rf "$work_folder"
mkdir -p "$app_folder/Contents/MacOS" "$app_folder/Contents/Resources"

# Not single-file: codesign needs to see every native library inside the bundle.
dotnet publish src/GitSplice.App/GitSplice.App.csproj -c Release -r "$runtime" --self-contained true \
  -p:UseAppHost=true -p:DebugType=none -o "$app_folder/Contents/MacOS"

# Icon: build an .iconset from the 256 px PNG.
iconset_folder="${work_folder}/GitSplice.iconset"
mkdir -p "$iconset_folder"
for size in 16 32 64 128 256; do
  sips -z "$size" "$size" src/GitSplice.App/Assets/gitsplice.png --out "$iconset_folder/icon_${size}x${size}.png" >/dev/null
done
cp "$iconset_folder/icon_32x32.png" "$iconset_folder/icon_16x16@2x.png"
cp "$iconset_folder/icon_64x64.png" "$iconset_folder/icon_32x32@2x.png"
cp "$iconset_folder/icon_256x256.png" "$iconset_folder/icon_128x128@2x.png"
rm "$iconset_folder/icon_64x64.png"
iconutil -c icns "$iconset_folder" -o "$app_folder/Contents/Resources/GitSplice.icns"

cat > "$app_folder/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleName</key><string>GitSplice</string>
  <key>CFBundleDisplayName</key><string>GitSplice</string>
  <key>CFBundleIdentifier</key><string>com.speedyjet.gitsplice</string>
  <key>CFBundleExecutable</key><string>GitSplice</string>
  <key>CFBundleIconFile</key><string>GitSplice</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleShortVersionString</key><string>${version}</string>
  <key>CFBundleVersion</key><string>${version}</string>
  <key>LSMinimumSystemVersion</key><string>12.0</string>
  <key>LSApplicationCategoryType</key><string>public.app-category.developer-tools</string>
  <key>NSHighResolutionCapable</key><true/>
  <key>NSPrincipalClass</key><string>NSApplication</string>
</dict>
</plist>
PLIST

# Ad-hoc signature: required for arm64 code to run at all.
codesign --force --deep --sign - "$app_folder"
codesign --verify --deep "$app_folder"

zip_path="artifacts/GitSplice-${version}-${runtime}.zip"
ditto -c -k --keepParent "$app_folder" "$zip_path"
echo "$zip_path"
