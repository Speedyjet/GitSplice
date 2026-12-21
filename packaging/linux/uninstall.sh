#!/usr/bin/env bash
# Removes GitSplice installed by install.sh. Settings in ~/.config/GitSplice are kept.
set -euo pipefail
rm -f "$HOME/.local/bin/gitsplice"
rm -f "${XDG_DATA_HOME:-$HOME/.local/share}/applications/gitsplice.desktop"
rm -f "${XDG_DATA_HOME:-$HOME/.local/share}/icons/hicolor/256x256/apps/gitsplice.png"
rm -rf "$HOME/.local/opt/gitsplice"
echo "GitSplice removed. Settings in ~/.config/GitSplice were kept."
