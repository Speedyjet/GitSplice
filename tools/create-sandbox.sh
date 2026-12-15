#!/usr/bin/env bash
# Creates a throwaway repository with every situation GitSplice should handle:
# branches to rebase, a guaranteed conflict, stacked branches, a fixup! commit, worktrees,
# a "lost" commit in the reflog, a stash, a tag, local changes for line staging, and a
# local "remote" that is ahead of you (pull) and behind you (push).
#
# Usage:  bash create-sandbox.sh [target folder]
# Default target: ~/Desktop/GitSplice-Sandbox  (removed and recreated each run)
set -euo pipefail

ROOT="${1:-$HOME/Desktop/GitSplice-Sandbox}"
REPO="$ROOT/game"
REMOTE="$ROOT/remote.git"
OTHER="$ROOT/colleague"
WT="$ROOT/game.worktrees"

if [ -e "$ROOT" ]; then
  # Only ever delete a folder this script created.
  if [ ! -f "$ROOT/.gitsplice-sandbox" ]; then
    echo "Refusing to delete $ROOT: it exists and was not created by this script." >&2
    exit 1
  fi
  rm -rf "$ROOT"
fi
mkdir -p "$ROOT"
echo "Created by GitSplice tools/create-sandbox.sh - safe to delete" > "$ROOT/.gitsplice-sandbox"

g() { git -C "$REPO" "$@"; }
commit() { # file content message [date-offset-minutes]
  printf '%b' "$2" > "$REPO/$1"
  g add -- "$1"
  g -c user.name="${AUTHOR:-Oleh}" -c user.email="${EMAIL:-oleh@example.com}" commit -q -m "$3"
}

echo "Creating sandbox in $ROOT"
git init -q -b main "$REPO"
g config user.name "Oleh"
g config user.email "oleh@example.com"
g config core.autocrlf false
g config commit.gpgsign false

# --- main history -----------------------------------------------------------------
commit README.md "# Sandbox racing game\n\nUsed to try out GitSplice.\n" "Initial commit"
commit engine.cs "class Engine\n{\n    float friction = 0.80f;\n    float grip = 1.00f;\n    float topSpeed = 220f;\n}\n" "Add engine"
commit car.cs "class Car\n{\n    string name = \"Ferruccio\";\n    int horsepower = 450;\n}\n" "Add car model"
commit track.cs "class Track\n{\n    string name = \"Hometown\";\n    int laps = 3;\n}\n" "Add first track"
g tag -a v0.1 -m "First playable"

# --- a local "server" ---------------------------------------------------------------
git clone -q --bare "$REPO" "$REMOTE"
g remote add origin "$REMOTE"
g fetch -q origin
g branch -q --set-upstream-to=origin/main main

# --- feature/conflict: changes the same line as main -> conflict on rebase/merge --------
g switch -q -c feature/conflict
commit engine.cs "class Engine\n{\n    float friction = 0.95f; // sticky tyres\n    float grip = 1.00f;\n    float topSpeed = 220f;\n}\n" "Sticky tyres for drift mode"
g switch -q main
commit engine.cs "class Engine\n{\n    float friction = 0.70f; // slippery asphalt\n    float grip = 1.00f;\n    float topSpeed = 220f;\n}\n" "Slippery asphalt physics"

# --- feature/duel: messy history to clean up with interactive rebase ----------------
g switch -q -c feature/duel
commit duel.cs "class Duel\n{\n}\n" "Duel mode skeleton"
commit duel.cs "class Duel\n{\n    int bet;\n}\n" "WIP"
commit duel.cs "class Duel\n{\n    int bet;\n    Car winner;\n}\n" "add winnr field"
commit notes.txt "temporary debug notes\n" "debug notes (drop me)"
commit duel.cs "class Duel\n{\n    int bet;\n    Car winner;\n    void Start() { }\n}\n" "Duel start logic"
# stacked branch in the middle of feature/duel (for --update-refs)
g branch feature/duel-base HEAD~2
# a fixup! commit for "Duel mode skeleton"
printf 'class Duel // the car-wager race\n{\n    int bet;\n    Car winner;\n    void Start() { }\n}\n' > "$REPO/duel.cs"
g add duel.cs
g commit -q --fixup=":/Duel mode skeleton"
g switch -q main

# --- a lost commit (only reachable via the reflog) --------------------------------------
g switch -q -c experiment
commit turbo.cs "class Turbo { float boost = 1.5f; }\n" "Experimental turbo (lost on purpose)"
g switch -q main
g branch -q -D experiment

# --- remote is ahead (pull) and local is ahead (push) -------------------------------
git clone -q "$REMOTE" "$OTHER"
git -C "$OTHER" config user.name "Colleague"
git -C "$OTHER" config user.email "colleague@example.com"
printf '# Sandbox racing game\n\nUsed to try out GitSplice.\n\nCredits: the whole team.\n' > "$OTHER/README.md"
git -C "$OTHER" commit -q -am "Add credits to README"
git -C "$OTHER" push -q origin main
rm -rf "$OTHER"
g fetch -q origin
# local main already has "Slippery asphalt physics" that origin does not have -> ahead 1, behind 1

# --- worktrees -------------------------------------------------------------------------
g worktree add -q -b hotfix/lap-counter "$WT/hotfix-lap-counter" main
printf 'class Track\n{\n    string name = "Hometown";\n    int laps = 5; // uncommitted fix in the worktree\n}\n' > "$WT/hotfix-lap-counter/track.cs"
g worktree add -q "$WT/feature-conflict" feature/conflict

# --- stash ----------------------------------------------------------------------------------
printf 'class Car\n{\n    string name = "Ferruccio";\n    int horsepower = 520; // stashed tuning\n}\n' > "$REPO/car.cs"
g stash push -q -m "Engine tuning I am not sure about"

# --- local changes for line-by-line staging ---------------------------------------------
printf 'class Engine\n{\n    float friction = 0.72f; // slippery asphalt\n    float grip = 1.15f;\n    float topSpeed = 240f;\n    bool nitro = true;\n}\n' > "$REPO/engine.cs"
printf 'Ideas: night races, rain, police chases.\n' > "$REPO/ideas.txt"

cat <<EOF

Done. Open this folder in GitSplice:
  $REPO

What is inside:
  main               - 1 commit ahead and 1 behind origin (try Pull, then Push)
  feature/conflict   - edits the same line as main: rebase it onto main -> conflict
                       (it is also checked out in worktree $WT/feature-conflict,
                        so switch to that worktree first, or check it out detached)
  feature/duel       - messy history: WIP, typo, a commit to drop, a fixup! commit
  feature/duel-base  - stacked branch inside feature/duel (moves along with --update-refs)
  hotfix/lap-counter - worktree with an uncommitted change
  stash              - "Engine tuning I am not sure about"
  tag v0.1
  reflog             - "Experimental turbo (lost on purpose)" is on no branch: restore it
  working tree       - engine.cs has 4 changed lines (stage some of them), ideas.txt is new
EOF
