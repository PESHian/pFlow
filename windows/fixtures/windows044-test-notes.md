# Windows 0.1.44 test notes

Saving template JSON keeps the current default. Spoken commands use the explicit Template opening or Use followed by the whole name
or voice phrase. This is / write as / format as openings remain narration. Browser live replacement sends plain
text; if its clipboard cannot be saved, a checked typing fallback uses spaces for line breaks.
History keeps the complete finished text. A template that cannot run leaves plain dictation
and one notice; finishing a take no longer opens Settings for a model download.

## Passed

- Linux Core: 244 checks passed, plus the spoken-template fixture assertions.
- Round 1 full Core run: 2,761 PASS assertions (including the 244-check base suite).
- Round 1 pipeline: 36 production delivery checks plus 18 preparation routing checks and
  readiness/failure/cancel/listener cases. Production DictationPipeline and the extracted
  InsertionTarget.Delivery partial run directly; OS capture, clipboard, send and read-back
  boundaries are fictional substitutes. Saved and spoken templates produce different text.
- Round 1 eight mutants RED: lease transfer, already-finished no-op, owned-word typing,
  pipeline Ready eligibility, pipeline refusal choice, flattening, ellipsis, legacy commands.
- Production preparation pipeline: 18 fresh/update/default/spoken/stale routing checks;
  model missing, disabled, ready and worker-error cases; cancellation and listener routing.
- GPU: 57 checks passed.
- Native Windows ARM64, private desktop: 54 template Settings checks, light/dark and
  fresh/reloaded settings; 11 replacement and notice checks. Delivery checks use fictional
  fields and a target that refuses rich text, not an actual browser.
- Removed fixes in separate source fixtures: command boundary, JSON save, plain live
  replacement, stale default and missing-model status each produced their expected failure.
- Release app and native test harness cross-compile on Linux.

## Round 2

- Production ReadBack.Shows compares both finished and existing words, including empty-editor
  residue and browser no-break spaces; 58 delivery checks pass through production delivery.
- Production Deliver ends owned selection in finally on success, refusal and cancellation.
- Ordinary-opening fixtures include General notes; write-as and format-as cannot pass vacuously.
- Three mutants RED: normalized comparison, selection collapse, restored write/format-as commands.
- Full Core and pipeline suites pass; GPU57 carried forward on unchanged code.

## Round 3 (final fix round)

- Replaces Round 2's unconditional collapse: InsertOverSelection carries a write marker,
  set at the paste/type send boundary before confirmation or clipboard restoration.
  Deliver collapses only when no write was sent; it never infers this from status text.
- Linux production delivery: 84 checks, including real replacement with no Collapse/card,
  typed/pasted writes followed by unconfirmed status, exception or cancellation, and
  no-op success, refusal and pre-write cancellation ending pFlow's selection.
- Both regression mutants RED: unconditional collapse fails the real-write check;
  disabled collapse fails the no-op check. Earlier Round 2 checks remain in this suite.
- Final full Core: 2,804 PASS lines including 244 base checks; full pipeline: 84 delivery
  checks plus 18 routing checks and report-failure/cancellation/listener cases PASS.
- Native Windows harness cross-build PASS (0 errors, 4 existing warnings); native r3
  assertion remains unchanged, with its fictional target reporting its write explicitly.
- GPU57 carried forward on unchanged code; no extra full GPU run.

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
