#!/usr/bin/env bash
# Fails when a release tag does not match the version in GitSplice.App.csproj, so a release
# never ships installers, update checks or winget manifests that report another version.
# Usage: packaging/check-release-tag.sh <tag>   (accepts "0.5.1" and "v0.5.1")
set -euo pipefail
release_tag="$1"
tag_version="${release_tag#v}"
tag_version="${tag_version#V}"
project_version="$("$(dirname "$0")/version.sh")"
if [ "$tag_version" != "$project_version" ]; then
  echo "::error::Release tag '$release_tag' does not match <Version>$project_version</Version> in GitSplice.App.csproj. Update the project version or the tag."
  exit 1
fi
echo "Release tag '$release_tag' matches project version $project_version."
