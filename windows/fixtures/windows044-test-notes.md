# Windows 0.1.44 test notes

Saving template JSON keeps the current default. Spoken commands other than the explicit
Template opening must end after the template name. Browser live replacement sends plain
text; if its clipboard cannot be saved, a checked typing fallback uses spaces for line breaks.
History keeps the complete finished text. A template that cannot run leaves plain dictation
and one notice; finishing a take no longer opens Settings for a model download.

## Passed

- Linux Core: 244 checks passed, plus the spoken-template fixture assertions.
- Spoken-template focused run: 287 assertions, including eight ordinary sentence openings.
- Production preparation pipeline: 18 fresh/update/default/spoken/stale routing checks;
  model missing, disabled, ready and worker-error cases; cancellation and listener routing.
- GPU: 57 checks passed.
- Native Windows ARM64, private desktop: 54 template Settings checks, light/dark and
  fresh/reloaded settings; 11 replacement and notice checks. Delivery checks use fictional
  fields and a target that refuses rich text, not an actual browser.
- Removed fixes in separate source fixtures: command boundary, JSON save, plain live
  replacement, stale default and missing-model status each produced their expected failure.
- Release app and native test harness cross-compile on Linux.

## NOT RUN

- Interactive Chrome/Edge Gmail, Docs and Chat style fields, including clicks, typing,
  app switches and a missing/busy clipboard: the shared VM console was active with no idle
  time. No interactive test took over that session.
- Positive foreground Collapse control: the private test desktop has no foreground window.
- Full microphone/model/audio tests and native x64/x86 execution: no idle test session or
  those Windows architectures was available for this task.
- In-app update, installation and restart: no installation on the owner's machine is allowed.
- agent/verify.sh: absent in this product checkout (exit 127).
- Independent review: the orchestrator runs the requested review after this handoff.

Existing valid saved defaults remain selected. Version 0.1.43 stored no record of whether
that default came from the choice list or from saving JSON, so those historical actions
cannot be distinguished. Stale IDs return to Plain dictation. No new setting was added.
