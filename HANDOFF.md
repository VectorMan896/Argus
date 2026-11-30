# Session Handoff & Task State

Current state: **Argus 0.6.0 is released** (commit `dd228b8`, tag `v0.6.0`, GitHub release with the zip and checksum, CI green). 249 tests pass.
Network monitoring and the learning-window choices come after it and are not released.

## Pending Work Items
- [ ] Check-up phase 1 is built and **uncommitted**, together with the learning-window tick boxes (303 tests pass). Neither is released; the user's installed copy
  has neither. A 0.7.0 release would carry them and the network page. Then: the user corrects the optional-startup list in Checkup.cs, phase 2 (notices),
  phase 3 (defaults; needs decisions 2 and 3 in docs/CHECKUP-PLAN.md).
- [ ] Network monitoring (phases 1 and 2) is committed and pushed (7da7591, CI green), not released. Tune the rules from real findings before phases 3 and 4.
- [ ] Per-item choices in the learning window (and the narrow `window:program/class` exclusion) are built and **uncommitted**; 289 tests pass. The user's running
  copy does not have it yet, so they should not press Start in the old window. A 0.7.0 release would carry both.
- [ ] Disk monitoring second part, disk health, and the known-unwanted-software list are in `TODO.md` (all plans, nothing built).
- [ ] Privacy cleanup of the pushed repo, waiting on the user's GitHub noreply address: rewrite local history with it, drop
  `assets/source/ui-reference.webp` and the mentions of it, then the user recreates the repo and pushes again.
- [ ] The v0.4.0 release page notes are empty: the user can paste the output of `scripts\release-notes.ps1 -Version 0.4.0 | clip`.
- [ ] The real Windows administrator prompt (UAC) can only be checked by hand.

## Completed
- [x] 0.5.0: publisher check and signature-aware updates (`Authenticode.cs`), first-run learning mode (`Learning.cs`), administrator mode (`Elevation.cs`),
  programs that keep coming back (`Persistence.cs`). Released as v0.5.0.
- [x] 0.6.0: Disk card on the Performance page (`Disk.cs`, `DiskUi.cs`, `MainForm.Disk.cs`, `Perf.ThrottleDisk`, `--disk`), "What restarts it?" button, and the fix that
  makes every real close count towards "keeps coming back". Released as v0.6.0.
- [x] CI prints failed tests as annotations and in the run summary (`scripts/ci-test.ps1`), because GitHub shows raw logs only to signed-in users.

## Lessons worth keeping
- Never capture the screen to check the UI: another window on top gets captured too. Render only Argus's own window (PrintWindow with
  flag 2, or DrawToBitmap in a test).
- A test must never aim a real change at a real core Windows program. A mutation check once lowered `explorer.exe`'s disk priority (put back to Normal, and that test
  was removed). Prove a refusal on Argus's own process or a throwaway copy of `ping.exe` instead.
- A test must not assume the starting state a parent process passes down (disk priority, environment). GitHub's build machines start programs at Low disk priority.
  Run the suite from a shell at Low disk priority to check (`NtSetInformationProcess`, class 33, value 1 on the shell before running `dotnet test`).
- A published tag is never moved after a release exists. The v0.6.0 tag was moved only because its first release build failed and nothing had been released from it.
- Pass multi-line commit messages to git with `git commit -F file`; PowerShell 5.1 splits a quoted message at double quotes.

## Continuation Instructions
If context or usage limits halt this session, the next session must:
1. Read `HANDOFF.md` to identify the last uncompleted item.
2. Resume from the first unchecked item (for network monitoring, after the user's decisions).
3. Update this file as each task is done.
