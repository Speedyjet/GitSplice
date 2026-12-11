#!/usr/bin/env bash
# Builds GitSplice.exe + installer for Windows (runs on Linux or in Git Bash).
# Signing is optional: set SIGN_PFX and SIGN_PASS to sign both files (needs osslsigncode).
set -euo pipefail
cd "$(dirname "$0")/.."
VERSION=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' src/GitSplice.App/GitSplice.App.csproj)
OUT=artifacts
PUB=$OUT/publish
rm -rf "$OUT"; mkdir -p "$PUB"

dotnet publish src/GitSplice.App/GitSplice.App.csproj -c Release -r win-x64 --self-contained true \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -o "$PUB"

sign() {
  [ -n "${SIGN_PFX:-}" ] || return 0
  osslsigncode sign -pkcs12 "$SIGN_PFX" -pass "$SIGN_PASS" -n "GitSplice" -i "https://github.com/Speedyjet/GitSplice" \
    -h sha256 ${SIGN_TS:+-ts "$SIGN_TS"} -in "$1" -out "$1.signed" && mv "$1.signed" "$1"
}

sign "$PUB/GitSplice.exe"
makensis -V2 -DVERSION="$VERSION" -DSRCDIR="$(realpath "$PUB")" -DOUTFILE="$(realpath "$OUT")/GitSplice-Setup-$VERSION.exe" installer/GitSplice.nsi
sign "$OUT/GitSplice-Setup-$VERSION.exe"
(cd "$PUB" && zip -q9 "../GitSplice-$VERSION-win-x64-portable.zip" GitSplice.exe)
ls -la "$OUT"
