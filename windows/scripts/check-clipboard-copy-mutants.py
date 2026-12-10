#!/usr/bin/env python3
"""Immediate copy handoff regressions, using production Core decisions on Linux."""
from pathlib import Path
import subprocess
root = Path(__file__).resolve().parents[2]
source = root / 'windows/PFlow.Core/ClipboardHold.cs'
original = source.read_text()
mutants = {
 'old-responsive-wait': ('if (ExternalCopyPending && responsive) AbandonExternalCopy();', ''),
 'old-unsent-armed': ('!sent || now - externalStarted', 'now - externalStarted'),
 'old-hung-cap': ('now - externalStarted >= ClipboardReturn.LimitMs', 'now - externalStarted >= ClipboardReturn.LimitMs && answers()'),
 'foreign-copy-adoption': (' || !targetOwner', ''),
 'wrong-start-adoption': (' || before != SourceSequence', ''),
 'unchanged-copy-adoption': (' || current == before', ''),
 'old-1f5cf0b-pin': (original, subprocess.check_output(['git', 'show', '1f5cf0b:windows/PFlow.Core/ClipboardHold.cs'], cwd=root, text=True)),
}
try:
 for name, (old, new) in mutants.items():
  assert old in original
  source.write_text(original.replace(old, new))
  result = subprocess.run([str(Path.home()/'.cache/pflow-windows-tools/dotnet/dotnet'), 'run', '--project', str(root/'windows/PFlow.Tests'), '--', '--clipboard-only'], capture_output=True, text=True)
  if result.returncode == 0 or 'FAIL:' not in result.stderr: raise RuntimeError(name + ' did not fail an assertion: ' + (result.stdout+result.stderr)[-400:])
  print(name + ': RED', flush=True)
finally:
 source.write_text(original)
