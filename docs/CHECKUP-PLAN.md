# First-run check-up: plan

Status: **phase 1 built** (written and built 2026-12-01, not yet released), with decisions 1 and 4 as recommended. Phase 2 (notices) and phase 3 (defaults, decisions 2 and 3) are
not started. The optional-startup list is in `Checkup.cs` and is waiting for your corrections.

## The problem

On a new machine Argus looks as if it does nothing:

- it speaks only when a rule trips, and on a healthy-looking PC most rules never do;
- a fresh install is in learning mode, so the three categories that act (analytics, resource hogs, click-blocking windows) only record;
- its advice is a few fixed checks on the Performance page, which says "Nothing stands out" when none trips;
- it does not start with Windows unless that is switched on.

## Goal

The first time it opens, Argus examines the PC and says in plain words **what it checked, what is fine, and what would help**, each with a button where Argus can safely
do something. It is an advisor on top of the guard, not a "booster": no promises of speed, nothing done without a press.

## What the check-up looks at

Every check is listed in the result, including the ones that pass, so the user can see that work was done.

| Check | Needs attention when | Button (all use what Argus already does) |
|---|---|---|
| Space on the system drive | under 15% free; **serious** under 10% | *Open Windows storage settings* (Windows owns cleanup of its own files) |
| Old temporary files | more than 1 GB older than the temp-age setting | the existing temp cleanup, with its confirmation |
| Startup entries pointing at a missing file | any that are still switched on | *Switch off* (the Task Manager switch; reversible) |
| Optional programs that start with Windows | a switched-on entry is on the short list of launchers, chat apps and updaters | *Switch off* per entry; nothing is switched off in bulk without being listed |
| Memory | under 6 GB installed, or 80% or more in use | the existing *Free up memory* |
| Time since restart | 7 days or more | none: advice only |
| Type of system drive | a spinning hard disk | *Show disk activity* (the Disk card) |
| Argus starting with Windows | off | *Turn on* |
| Waiting for a decision | any finding | *Open* |
| Learning mode | on | *Review what it would do* |

Windows security, drivers and anything matching the existing "sensitive" startup rule are never suggested for switching off. Programs not on the short list get no opinion.
Disk health joins the table when it is built (see TODO).

## Where it appears

- **A check-up window**, like the learning window: grouped as *Worth fixing* and *Fine*, serious first. It opens once on the first start.
- **A *Check-up* button in the Overview's main card**, next to *Open decisions*, showing how many things are worth fixing. No new sidebar page (the sidebar is full at the
  smallest window size).
- **The Performance page's "What would help most"** shows the same results, so there is one source of advice.
- **A tray notice only for serious items** (today: system drive under 10% free): once when it starts, and again only after it has been fixed and returns.

The check runs when the window or button is used and once at start. The cheap checks (space, memory, uptime) repeat every few hours for the notice. The temporary-file scan can
take a while on an old hard disk, so it runs in the background and its row says "checking".

## How it fits the code

- `Checkup.cs` (new): gathers the facts with what exists (`Perf.Summary`, `Perf.StartupItems`, `Perf.TempFiles` without deleting, `DiskType`, settings, findings) and turns
  them into a list of results: id, severity (fine / worth fixing / serious), one sentence, optional action. The judging is a pure function of the facts, so it is testable.
- It **replaces `Perf.Tips`**, which has the same job with less structure, and takes over its tests.
- `CheckupUi.cs` (new): the window. Its buttons call the existing functions; no new way of changing anything.
- The startup helpers now private to the window (`IsStartupEnabled`, `SetStartup`, the "sensitive" rule) move next to the other startup code so both places share them.
- `Argus.exe --checkup` prints the same results read-only, which also makes it easy to try on other machines.

## Phases

1. **Check-up:** `Checkup.cs`, the window, the button, the Performance card, `--checkup`, first-start opening. Tests: every row of the table on made-up facts at and around its
   threshold, passing checks still listed, no action offered for sensitive startup entries, the window drawing.
2. **Notices:** the serious-item tray notice and the repeat of cheap checks. Tests: once per occurrence.
3. **Better defaults** (only what is decided below): learning mode and the hog threshold, with the README and SAFETY wording.

Build 1 first and try it on at least one other PC before 2 and 3.

## Not planned

Registry "cleaning", deleting anything outside the user's temp folder, defragmenting, driver updates, a speed score, or any network use.

## Decisions needed

1. **Open the check-up by itself on the first start**, and once after updating for people who already have Argus? Recommended: yes to both.
2. **Learning mode holds back only closing.** Making a window click-through, hiding a stuck popup and slowing a hog are reversible and would then happen from day one.
   Recommended: yes, but it changes what SAFETY.md promises about learning mode, so it is your call.
3. **Judge hogs per processor on new installs.** Today a program must use 25% of the whole PC, which on a 12-processor PC is three processors flat out. Proposed: about three
   quarters of one processor (never above 25%). Existing settings are not changed. Recommended: yes.
4. **The short list of optional startup programs.** I will draft it (game launchers, chat apps, common updaters); you decide what stays.
