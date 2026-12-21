#!/usr/bin/env bash
# Builds artifacts/GitSplice-<version>-linux-x64.tar.gz: a self-contained single executable,
# icon, .desktop entry and install/uninstall scripts (per-user, no root needed).
set -euo pipefail
cd "$(dirname "$0")/../.."
version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' src/GitSplice.App/GitSplice.App.csproj)
runtime="${1:-linux-x64}"
package_name="GitSplice-${version}-${runtime}"
package_folder="artifacts/${package_name}"
rm -rf "$package_folder"
mkdir -p "$package_folder"

dotnet publish src/GitSplice.App/GitSplice.App.csproj -c Release -r "$runtime" --self-contained true \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -o "$package_folder"
mv "$package_folder/GitSplice" "$package_folder/gitsplice"
cp src/GitSplice.App/Assets/gitsplice.png "$package_folder/gitsplice.png"
cp packaging/linux/install.sh packaging/linux/uninstall.sh "$package_folder/"
chmod +x "$package_folder/gitsplice" "$package_folder/install.sh" "$package_folder/uninstall.sh"
tar -C artifacts -czf "artifacts/${package_name}.tar.gz" "$package_name"
echo "artifacts/${package_name}.tar.gz"
