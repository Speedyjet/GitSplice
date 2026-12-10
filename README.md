# GitSplice

A desktop Git client in the spirit of SmartGit, built around the two things that are hardest to do
comfortably on the command line: **interactive rebase** and **worktrees**.

.NET 8 + Avalonia, Windows / Linux / macOS. Every operation runs the real `git` CLI, so hooks,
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

**Everyday Git**
- Commit graph with lanes and ref badges, search, commit details and per-file diffs.
- Stage / unstage / discard by file, hunk or individual lines; amend; Ctrl+Enter to commit.
- Branches, remote branches, tags, stashes; fetch, pull (rebase or merge), push with
  force-with-lease fallback after history rewrites; merge, cherry-pick, revert, reset.
- Built-in git console.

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
