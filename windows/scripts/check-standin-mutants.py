#!/usr/bin/env python3
"""Run the small stand-in checks against broken production rules; restore every file."""
from pathlib import Path
import argparse
import shutil
import subprocess

parser = argparse.ArgumentParser()
parser.add_argument('--dotnet', default=shutil.which('dotnet'))
args = parser.parse_args()
if not args.dotnet:
    parser.error('--dotnet is required when dotnet is not on PATH')
root = Path(__file__).resolve().parents[2]
mutants = [
    ('unnamed Documents count as pages', 'windows/PFlow.Core/StandInEditor.cs', 'if (page(node) is { Length: > 0 } address) pages.Add(address);', 'pages.Add(page(node));', 'PFlow.Tests', '--stand-in-only'),
    ('short ancestor walk', 'windows/PFlow.Core/StandInEditor.cs', 'seen++ < 256', 'seen++ < 8', 'PFlow.Tests', '--stand-in-only'),
    ('own capsule click counts', 'windows/PFlow.Core/StandInEditor.cs', 'buttonPress && (!ownWindow || clickThrough)', 'buttonPress', 'PFlow.Tests', '--stand-in-only'),
    ('click-through preview ignored', 'windows/PFlow.Core/StandInEditor.cs', '(!ownWindow || clickThrough)', '!ownWindow', 'PFlow.Tests', '--stand-in-only'),
    ('mouse move counts', 'windows/PFlow.Core/StandInEditor.cs', 'buttonPress && (!ownWindow || clickThrough)', '(!ownWindow || clickThrough)', 'PFlow.Tests', '--stand-in-only'),
    ('rule disabled', 'windows/PFlow.Core/StandInEditor.cs', 'pages.Count >= 2', 'false && pages.Count >= 2', 'PFlow.Tests', '--stand-in-only'),
    ('all Docs paths', 'windows/PFlow.Core/StandInEditor.cs', '"/document/"', '"/"', 'PFlow.Tests', '--stand-in-only'),
    ('blank frame optional', 'windows/PFlow.Core/StandInEditor.cs', 'pages[0] == "about:blank"', 'true', 'PFlow.Tests', '--stand-in-only'),
    ('stand-in typed fallback enabled', 'windows/PFlow.App/InsertionTarget.Delivery.cs', 'cancel, null, null);', 'cancel, null, words => TypeFallback(words, words, cancel));', 'PFlow.PipelineTests', '--delivery-only'),
    ('paste reports failure', 'windows/PFlow.App/InsertionTarget.Delivery.cs', 'return busy ? Pasted + BusyNote : Pasted;', 'return Unconfirmed;', 'PFlow.PipelineTests', '--delivery-only'),
]
for name, relative, old, new, project, flag in mutants:
    path = root / relative
    original = path.read_text()
    if original.count(old) != 1:
        raise SystemExit('Mutation anchor changed: ' + name)
    try:
        path.write_text(original.replace(old, new))
        result = subprocess.run([args.dotnet, 'run', '--project', str(root / 'windows' / project), '--', flag], cwd=root, capture_output=True, text=True)
        output = result.stdout + result.stderr
        if result.returncode == 0 or 'error CS' in output or not ('Stand-in rule failed' in output or 'FAIL delivery:' in output):
            raise SystemExit('Mutant did not fail its assertion: ' + name + '\n' + output[-1000:])
        print(name + ': RED')
    finally:
        path.write_text(original)
