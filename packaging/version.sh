#!/usr/bin/env bash
# Prints the app version as MSBuild evaluates it (<Version> in GitSplice.App.csproj),
# so formatting, comments or imported properties in the project file cannot confuse it.
set -euo pipefail
cd "$(dirname "$0")/.."
dotnet msbuild src/GitSplice.App/GitSplice.App.csproj -getProperty:Version -nologo | tr -d '[:space:]'
