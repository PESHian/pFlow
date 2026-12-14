#!/usr/bin/env python3
"""Production mutations; restore the source even if a check fails."""
from pathlib import Path
import subprocess
root = Path(__file__).resolve().parents[2]
source = root / 'windows/PFlow.Core/BlindLive.cs'
original = source.read_text()
mutants = {
 'proof': ('if (common == typed.Length && common > 0) common = Math.Max(0, common - 32);', 'if (common == typed.Length) return new(0, final[common..]);'),
 'word': ('while (common > 0 && !char.IsWhiteSpace(typed[common - 1])) common--;', ''),
 'compare': ('Fold(copied) == Fold(expected)', 'true'),
 'select': ('new(typed.Length - common, final[common..])', 'new(typed.Length - common + 1, final[common..])'),
 'allowed': ('text.Length <= Cap && text.All', 'true || text.Length <= Cap && text.All'),
 'cap': ('text.Length <= Cap && text.All', 'text.All'),
}
try:
 for name, (old, new) in mutants.items():
  assert old in original
  source.write_text(original.replace(old, new))
  result = subprocess.run([str(Path.home()/'.cache/pflow-windows-tools/dotnet/dotnet'), 'run', '--project', str(root/'windows/PFlow.Tests'), '--', '--blind-live-only'], capture_output=True, text=True)
  if result.returncode == 0 or 'Blind live check' not in result.stderr: raise RuntimeError(name + ' did not fail its assertion')
  print(name + ': RED')
finally:
 source.write_text(original)
