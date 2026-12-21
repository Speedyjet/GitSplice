#!/usr/bin/env bash
# Installs GitSplice for the current user: ~/.local/opt/gitsplice, a `gitsplice` command
# in ~/.local/bin, and a menu entry. Run again to update. Needs git installed.
set -euo pipefail
source_folder="$(cd "$(dirname "$0")" && pwd)"
install_folder="$HOME/.local/opt/gitsplice"
bin_folder="$HOME/.local/bin"
applications_folder="${XDG_DATA_HOME:-$HOME/.local/share}/applications"
icon_folder="${XDG_DATA_HOME:-$HOME/.local/share}/icons/hicolor/256x256/apps"

mkdir -p "$install_folder" "$bin_folder" "$applications_folder" "$icon_folder"
install -m 755 "$source_folder/gitsplice" "$install_folder/gitsplice"
install -m 644 "$source_folder/gitsplice.png" "$icon_folder/gitsplice.png"
install -m 755 "$source_folder/uninstall.sh" "$install_folder/uninstall.sh"
ln -sf "$install_folder/gitsplice" "$bin_folder/gitsplice"

cat > "$applications_folder/gitsplice.desktop" <<DESKTOP
[Desktop Entry]
Type=Application
Name=GitSplice
Comment=Git client focused on interactive rebase and worktrees
Exec=$install_folder/gitsplice %f
Icon=gitsplice
Terminal=false
Categories=Development;RevisionControl;
StartupWMClass=GitSplice
DESKTOP

command -v update-desktop-database >/dev/null && update-desktop-database "$applications_folder" >/dev/null 2>&1 || true
command -v git >/dev/null || echo "Note: git is not installed. Install it with your package manager (e.g. sudo apt install git)."
echo "GitSplice installed. Start it from the application menu or run: gitsplice [repository folder]"
case ":$PATH:" in *":$bin_folder:"*) ;; *) echo "Add $bin_folder to PATH to use the gitsplice command." ;; esac
