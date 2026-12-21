#!/usr/bin/env bash
# Writes winget manifests for one release into artifacts/winget/<version>/.
# Usage: packaging/winget/generate.sh <version> <path to GitSplice-Setup-<version>.exe> [release tag, default v<version>]
# Submit them with `wingetcreate submit artifacts/winget/<version>` or a PR to microsoft/winget-pkgs
# (manifests/s/Speedyjet/GitSplice/<version>/).
set -euo pipefail
cd "$(dirname "$0")/../.."

version="$1"
setup_path="$2"
release_tag="${3:-v$1}"
setup_sha256=$(sha256sum "$setup_path" | cut -d' ' -f1 | tr 'a-f' 'A-F')
setup_url="https://github.com/Speedyjet/GitSplice/releases/download/${release_tag}/$(basename "$setup_path")"
output_folder="artifacts/winget/${version}"
package_id="Speedyjet.GitSplice"
mkdir -p "$output_folder"

cat > "$output_folder/${package_id}.yaml" <<YAML
# yaml-language-server: \$schema=https://aka.ms/winget-manifest.version.1.9.0.schema.json
PackageIdentifier: ${package_id}
PackageVersion: ${version}
DefaultLocale: en-US
ManifestType: version
ManifestVersion: 1.9.0
YAML

cat > "$output_folder/${package_id}.installer.yaml" <<YAML
# yaml-language-server: \$schema=https://aka.ms/winget-manifest.installer.1.9.0.schema.json
PackageIdentifier: ${package_id}
PackageVersion: ${version}
InstallerType: nullsoft
Platform:
- Windows.Desktop
MinimumOSVersion: 10.0.17763.0
UpgradeBehavior: install
ReleaseDate: $(date -u +%Y-%m-%d)
Installers:
- Architecture: x64
  Scope: user
  InstallerUrl: ${setup_url}
  InstallerSha256: ${setup_sha256}
  InstallerSwitches:
    Custom: /CURRENTUSER
- Architecture: x64
  Scope: machine
  InstallerUrl: ${setup_url}
  InstallerSha256: ${setup_sha256}
  InstallerSwitches:
    Custom: /ALLUSERS
ManifestType: installer
ManifestVersion: 1.9.0
YAML

cat > "$output_folder/${package_id}.locale.en-US.yaml" <<YAML
# yaml-language-server: \$schema=https://aka.ms/winget-manifest.defaultLocale.1.9.0.schema.json
PackageIdentifier: ${package_id}
PackageVersion: ${version}
PackageLocale: en-US
Publisher: Speedyjet
PublisherUrl: https://github.com/Speedyjet
PackageName: GitSplice
PackageUrl: https://github.com/Speedyjet/GitSplice
License: MIT
LicenseUrl: https://github.com/Speedyjet/GitSplice/blob/main/LICENSE
ShortDescription: Desktop Git client focused on interactive rebase and worktrees.
Description: GitSplice is a Git GUI built around safe history rewriting (interactive rebase with detection of silently dropped commits) and first-class git worktree support, plus line staging, side-by-side diff, blame, reflog and GitHub pull requests.
Moniker: gitsplice
Tags:
- git
- git-client
- rebase
- worktree
- version-control
ReleaseNotesUrl: https://github.com/Speedyjet/GitSplice/releases/tag/${release_tag}
ManifestType: defaultLocale
ManifestVersion: 1.9.0
YAML

echo "winget manifests written to $output_folder"
