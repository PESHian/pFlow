# Windows 0.1.45 test notes

Only Template, templar or templet as the first word selects a template for one take.
Use followed by a name or voice phrase remains ordinary narration. Settings help matches.
After Template, the full name, computed spoken name (notes for General notes), a voice
phrase, or more than half the name works with or without a pause and alone. A shorter
partial name (not a fragment of a voice phrase) needs sentence punctuation and following dictation. Small article-only
matches never count. Other narration keeps every word. Attached hyphens are narration;
leading articles also work when another template contains the article.

Intentional narrowing: Template general call Sam about the roof. and Template general.
alone are now narration. Template general. Call Sam about the roof. still works.
Template General notes and Template notes retain no-pause and command-only behavior.
VoiceTriggers remain compatible saved settings and now work after Template. Use stays narration.
Failure output and saved-default behavior are unchanged. Version stays 0.1.45.

## Passed for Round D fix 2

- Focused production spoken-template suite: 217 PASS assertions including shared checks.
- Full Core: 2,853 PASS lines plus final 244-check base count.
- Full pipeline: 84 production delivery and 46 routing checks, plus failure,
  cancellation, listener and readiness checks.
- Six mutants RED: longest name run, real pause, voice fragment, punctuated article,
  apostrophe token and distinct majority. Each removes only its production fix.
- Restored both original force-report body expectations: a completed voice phrase
  extends through the longest contiguous run of the template name, consuming report.
  Command-only Template force report. has no body.
- Kept full Level 5 before numeric dictation: the Round D rule requires a pause for
  a half-name partial. Added original partial numeric inputs as narration tests.
- Kept notes summary selecting Short summary: it is its complete explicit voice phrase,
  supported by the Round D rule. The old General notes expectation discarded that phrase.
- A dot requires following whitespace to be a pause; .5 and general.json are narration.
  Em/en dashes permit paused partials. A real pause may precede numeric dictation.
- A partial voice-phrase suffix cannot block another template's majority.
- Articles after comma/colon work with competing names.
- Apostrophes stay inside words (straight/curly equivalent); majority counts distinct
  name words so Sam's and repeated one alone remain narration.
- GPU57 carried unchanged from 0.1.44; NOT RUN again.
- Fresh package checks and SHA-256 are beside the installer and in the ledger.

## NOT RUN

- Round D fix 2 native checks: SSH to utm-windows timed out. All native items below remain NOT RUN.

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
