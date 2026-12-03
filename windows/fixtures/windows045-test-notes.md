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

## Passed for Round D fix 1

- Focused spoken-template suite: 199 PASS assertions (includes shared initial checks).
- Full Core: 2,835 PASS lines plus final 244-check base count.
- Full pipeline: 84 production delivery checks and 46 fresh/update routing checks,
  plus report failure, cancellation, listener and model readiness cases.
- Mutants: structural eligibility, attached hyphen, competing article, voice phrase,
  computed spoken name, required pause, voice-fragment guard and complete-prefix
  boundary each go RED when removed.
- GPU57 carried forward from 0.1.44, unchanged code; NOT RUN again in Round D.
- Package results and SHA-256 are recorded beside the installer and in the ledger.
- Earlier 0.1.44 native checks are historical only; no native run for Round D fix 1.
- Numeric preservation fixture now says the full Level 5 name before dictated numbers;
  partial Level without a pause is intentionally no longer a command. For the fixture named
  Use of force report with voice phrase force, Template force report selects through force
  and keeps Report in dictation: two of four name words are not a majority. A complete
  spoken name/phrase stays accepted when the next word belongs to a longer alias.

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
