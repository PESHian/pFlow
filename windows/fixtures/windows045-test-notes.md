# Windows 0.1.45 test notes

Only Template, templar or templet as the first word selects a template for one take.
Use followed by a name or voice phrase remains ordinary narration. Settings help matches.
Both Windows misfires existed: Template of the month with Use of force report, and
Template's notes with Sam's notes. Both now keep every word, including curly apostrophes.
Saved defaults, command-only takes, no-pause matching and failure output keep their behavior.

## Passed for Round D

- Focused spoken-template suite: 172 PASS assertions (also runs shared initial checks).
- Full Core: 2,808 PASS lines plus final 244-check base count.
- Full pipeline: 84 production delivery checks and 26 fresh/update routing checks,
  plus report failure, cancellation, listener and model readiness cases.
- Three mutants RED: restored Use command, removed small-word guard, removed possessive guard.
- GPU57 carried forward from 0.1.44, unchanged code; NOT RUN again in Round D.
- Package results and SHA-256 are recorded beside the installer and in the ledger.
- Earlier 0.1.44 native checks are historical only; no native run for Round D.

## NOT RUN

- Round 3 PFlow.WindowsTests RoundOneChecks native run: SSH to utm-windows timed out; NOT RUN.
- Round 2 native browser execution: SSH to utm-windows timed out; no live-take browser check.
- Round 1 native execution: VM SSH returned No route to host; prior native results below
  carry only for unchanged code. Current native tests cross-compile; no current native run.
- Interactive Chrome/Edge Gmail, Docs and Chat style fields, including clicks, typing,
  app switches and a missing/busy clipboard: the shared VM console was active with no idle
  time. No interactive test took over that session.
- Positive foreground Collapse control: the private test desktop has no foreground window.
- Full microphone/model/audio tests and native x64/x86 execution: no idle test session or
  those Windows architectures was available for this task.
- In-app update, installation and restart: no installation on the owner's machine is allowed.
- agent/verify.sh: absent in this product checkout (exit 127).
- Signed-feed read and three-minute model timeout: no native session; not exercised.
- Independent review: the orchestrator runs the requested review after this handoff.

Existing valid saved defaults remain selected. Version 0.1.43 stored no record of whether
that default came from the choice list or from saving JSON, so those historical actions
cannot be distinguished. Stale IDs return to Plain dictation. No new setting was added.
