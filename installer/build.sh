#!/usr/bin/env bash
# Builds GitSplice.exe + installer for Windows (runs on Linux or in Git Bash).
# Signing is optional: set SIGN_PFX and SIGN_PASS to sign both files (needs osslsigncode).
# Do not add `set -x` here: it would print the signing command.
set -euo pipefail
cd "$(dirname "$0")/.."
version="$(./packaging/version.sh)"
output_folder=artifacts
publish_folder=$output_folder/publish
rm -rf "$output_folder"; mkdir -p "$publish_folder"

dotnet publish src/GitSplice.App/GitSplice.App.csproj -c Release -r win-x64 --self-contained true \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -o "$publish_folder"

# The password goes to osslsigncode through a private temporary file (-readpass), not the
# command line, where other processes on the machine could see it.
password_file=""
cleanup() { [ -n "$password_file" ] && rm -f "$password_file"; }
trap cleanup EXIT
if [ -n "${SIGN_PFX:-}" ]; then
  password_file="$(umask 077 && mktemp)"
  printf '%s' "${SIGN_PASS:-}" > "$password_file"
fi

sign() {
  [ -n "${SIGN_PFX:-}" ] || return 0
  osslsigncode sign -pkcs12 "$SIGN_PFX" -readpass "$password_file" -n "GitSplice" -i "https://github.com/Speedyjet/GitSplice" \
    -h sha256 ${SIGN_TS:+-ts "$SIGN_TS"} -in "$1" -out "$1.signed" && mv "$1.signed" "$1"
}

sign "$publish_folder/GitSplice.exe"
makensis -V2 -DVERSION="$version" -DSRCDIR="$(realpath "$publish_folder")" \
  -DOUTFILE="$(realpath "$output_folder")/GitSplice-Setup-$version.exe" installer/GitSplice.nsi
sign "$output_folder/GitSplice-Setup-$version.exe"
(cd "$publish_folder" && zip -q9 "../GitSplice-$version-win-x64-portable.zip" GitSplice.exe)
ls -la "$output_folder"
