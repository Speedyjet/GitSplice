# GitSplice

A desktop Git client in the spirit of SmartGit, built around the two things that are hardest to do
comfortably on the command line: **interactive rebase** and **worktrees**.

.NET 10 + Avalonia, Windows / Linux / macOS. Every operation runs the real `git` CLI, so hooks,
credential helpers, LFS, signing and your config behave exactly as in a terminal — the bottom panel
shows each command that was run.

## Features

**Interactive rebase**
- Rebase dialog: drag & drop reordering, pick / reword / edit / squash / fixup / drop, `exec` and
  `break` steps, live validation and a summary of the result.
- Messages are edited in the dialog: reword text and the combined message of a squash group — git
  never opens an editor.
- One-click history edits from the graph: reword, squash or fixup into parent, drop, move up/down,
  edit (stop to amend or split), "squash selected commits", create `fixup!` commit + autosquash.
- `--update-refs` for stacked branches (branches checked out in other worktrees are left alone),
  autostash, keep commit dates.
- While a rebase is stopped: banner with progress (step N/M), Continue / Skip / Abort, and
  **Edit steps…** to change the remaining todo list.
- Conflict resolver with per-region ours / theirs / both / base choices and an editable result;
  labels explain that during a rebase "ours" is the base and "theirs" is your commit.

**Worktrees**
- Sidebar with every worktree: branch or detached HEAD, staged/unstaged/untracked counts,
  ahead/behind, lock state and *in-progress rebase/merge in that worktree*.
- Add worktree from a new branch, existing branch, remote branch (tracking) or any commit;
  path suggested as `../<repo>.worktrees/<branch>`.
- Switch between worktrees in one click, lock/unlock, move, remove (with dirty-state warning),
  prune with preview, repair.
- Graph shows `⎇ worktree` badges, including detached HEADs of other worktrees; checking out a branch
  that is busy elsewhere offers to switch to that worktree.

**Diffs, history, recovery**
- Side-by-side diff with word-level highlighting, or inline; "whole file" mode. Line staging works in both.
- File history (follows renames) with the diff of each commit, and blame colored by age;
  "blame the version before this change" to dig further back.
- Reflog window: every position HEAD or a branch has been at; commits that are no longer on any branch
  are marked, and can be restored as a branch, cherry-picked, or used to undo a rebase/reset.

**GitHub pull requests**
- Open PRs in the sidebar; PR window with description, conversation, changed files with diffs.
- Comment, check out a PR as `pr/<n>` — or straight into a new worktree — and merge
  (merge / squash / rebase) on GitHub.
- Create a PR for the current branch (pushes it first if needed; fork-aware).
- Sign-in reuses your git login from Git Credential Manager, or a personal access token stored encrypted
  with Windows DPAPI.

**Everyday Git**
- Commit graph with lanes and ref badges, search, commit details and per-file diffs.
- Stage / unstage / discard by file, hunk or individual lines; amend; Ctrl+Enter to commit.
- Branches, remote branches, tags, stashes; fetch, pull (rebase or merge), push with
  force-with-lease fallback after history rewrites; merge, cherry-pick, revert, reset.
- Built-in git console.
- History search by message, author, or text a commit added or removed (`git log -S`); all plain text, no patterns.
- Compare two branches, tags or commits: commits only on each side and the files changed since they split.
- Bisect: find the commit that broke something. Start from two commits (or Repository > Bisect), answer
  Good / Bad / Skip in a banner; the graph marks good, bad, skipped and the commit under test.
- Commit signing (SSH, GPG or X.509) in Settings; commit details show whether a signature is verified.

## Install (Windows)

Download `GitSplice-Setup-<version>.exe` from [Releases](https://github.com/Speedyjet/GitSplice/releases).
The installer asks who to install for:

| Choice | Folder | Admin rights |
| --- | --- | --- |
| Just for me (default) | `%LOCALAPPDATA%\Programs\GitSplice` | No; updates install without prompts |
| All users | `%ProgramFiles%\GitSplice` | Yes, for install and each update |

GitSplice checks GitHub Releases on startup (at most every 12 hours, can be turned off in Settings)
and offers to install a newer version. The download is checked against the SHA-256 that GitHub publishes for the asset.

Silent install: `GitSplice-Setup-<version>.exe /S [/CURRENTUSER | /ALLUSERS] [/D=<folder>]`.
CI also produces winget manifests (`Speedyjet.GitSplice`, see `packaging/winget`).

## Install (Linux)

Download `GitSplice-<version>-linux-x64.tar.gz`, unpack it and run `./install.sh`. It installs for the
current user only (no root): the app goes to `~/.local/opt/gitsplice`, a `gitsplice` command to
`~/.local/bin` and an entry to the application menu. `uninstall.sh` removes it. Git must be installed.

## Install (macOS)

Download `GitSplice-<version>-osx-arm64.zip` (Apple Silicon) or `-osx-x64.zip` (Intel), unzip and move
`GitSplice.app` to Applications. The app is not notarized by Apple (that needs a paid developer account),
so the first launch is blocked: open **System Settings > Privacy & Security** and click **Open Anyway**,
or run `xattr -dr com.apple.quarantine /Applications/GitSplice.app` once. GitSplice uses Homebrew's git
when it is installed, otherwise the one from the Xcode command line tools.

On Linux and macOS, GitSplice shows when a new version is out and opens its release page.

## Build

```
dotnet build GitSplice.sln
dotnet run --project src/GitSplice.App
```

Tests run against real temporary repositories:

```
dotnet run --project tests/GitSplice.Core.Tests
```

Windows release build (single exe):

```
dotnet publish src/GitSplice.App -c Release -r win-x64 --self-contained -p:PublishSingleFile=true
```

Requires Git 2.38+ for `--update-refs` (everything else works with 2.31+).
