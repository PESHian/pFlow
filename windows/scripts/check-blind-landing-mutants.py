#!/usr/bin/env python3
"""Mutate production landing/clipboard rules; each must fail a Linux regression assertion."""
from pathlib import Path
import subprocess
import sys
root = Path(__file__).resolve().parents[2]
dotnet = str(Path.home()/'.cache/pflow-windows-tools/dotnet/dotnet')
mutants = [
 ('unfocused-key', 'App/InsertionTarget.Blind.cs', 'if (!Safe()) { guard =', 'if (!Safe()) { Native.Send(Native.Key(0x10, true)); guard =', 'PipelineTests', '--blind-live-only'),
 ('keep-preserve', 'App/DictationPipeline.cs', 'preferences.CopyDictationToClipboard && !target.StandIn', 'preferences.CopyDictationToClipboard', 'PipelineTests', '--blind-live-only'),
 ('copy-adoption', 'Core/ClipboardHold.cs', 'InstalledSequence = current; ExternalCopyPending = false;', 'ExternalCopyPending = false;', 'Tests', '--clipboard-only'),
 ('copy-pending', 'Core/ClipboardHold.cs', '!ExternalCopyPending && (restored || clipboard != InstalledSequence)', '(restored || clipboard != InstalledSequence)', 'Tests', '--clipboard-only'),
 ('copy-begin', 'Core/ClipboardHold.cs', 'ExternalCopyPending = true; Installed = true;', 'ExternalCopyPending = true; Installed = false;', 'Tests', '--clipboard-only'),
 ('partial-selection', 'Core/BlindLanding.cs', 'highlighted = true;\n                if (!select(plan.SelectCount)) return false;', 'if (!select(plan.SelectCount)) return false;\n                highlighted = true;', 'PipelineTests', '--blind-live-only'),
 ('post-paste-arrow', 'Core/BlindLanding.cs', 'dispatched?.Invoke() != true && ', '', 'PipelineTests', '--blind-live-only'),
 ('paste-settle', 'App/InsertionTarget.Blind.cs', 'if (!busy) await Task.Delay(500);', '', 'PipelineTests', '--blind-live-only'),
 ('paste-defer', 'App/InsertionTarget.Blind.cs', '}, () => busy,', '}, () => false,', 'PipelineTests', '--blind-live-only'),
 ('full-copy', 'App/InsertionTarget.Blind.cs', 'ClipboardLease.KeepCopy(owner, final);', 'ClipboardLease.KeepCopy(owner, "suffix");', 'PipelineTests', '--blind-live-only'),
 ('keep-refusal', 'App/InsertionTarget.Blind.cs', 'if (landed && keep)', 'if (keep)', 'PipelineTests', '--blind-live-only'),
 ('zero-selection-arrow', 'App/InsertionTarget.Blind.cs', '() => selectedKeys && field.CleanupSafe', '() => field.CleanupSafe', 'PipelineTests', '--blind-live-only'),
 ('heavy-batches', 'App/InsertionTarget.Blind.cs', 'try { return !cancel.IsCancellationRequested && field.Safe; }', 'try { Validate(); return !cancel.IsCancellationRequested && field.Safe; }', 'PipelineTests', '--blind-live-only'),
 ('uia-exception', 'App/InsertionTarget.Blind.cs', 'or COMException', '', 'PipelineTests', '--blind-live-only'),
 ('short-clipboard-wait', 'App/DictationPipeline.cs', '(!target.StandIn && (typing?.Typed() == true || target.CanType(text)))', '(typing?.Typed() == true || target.CanType(text))', 'PipelineTests', '--blind-live-only'),
]
for filename, project in [('Core/BlindLive.cs', 'Tests'), ('App/InsertionTarget.Blind.cs', 'PipelineTests')]:
 source = root / ('windows/PFlow.' + filename)
 previous = subprocess.check_output(['git', 'show', 'c45d65b:windows/PFlow.' + filename], cwd=root, text=True)
 # Keep the old implementation's call compatible with the current native-test adapter.
 if project == 'PipelineTests': previous = previous.replace('BeginExternalCopy(process)', 'BeginExternalCopy(process, app)')
 mutants.append(('old-' + project, filename, source.read_text(), previous, project, '--blind-live-only'))
for name, filename, old, new, project, argument in mutants:
 if len(sys.argv) > 1 and name not in sys.argv[1:]: continue
 source = root / ('windows/PFlow.' + filename)
 original = source.read_text()
 try:
  assert old in original, name
  source.write_text(original.replace(old, new))
  result = subprocess.run([dotnet, 'run', '--project', str(root/('windows/PFlow.'+project)), '--', argument], capture_output=True, text=True)
  if result.returncode == 0 or 'error CS' in result.stdout or 'error CS' in result.stderr:
   raise RuntimeError(name + ' did not fail a regression assertion: ' + (result.stdout+result.stderr)[-700:])
  print(name + ': RED', flush=True)
 finally:
  source.write_text(original)
