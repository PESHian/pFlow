#!/usr/bin/env python3
"""Run the small stand-in checks against broken production rules; restore every file."""
from pathlib import Path
import argparse
import shutil
import subprocess

parser = argparse.ArgumentParser()
parser.add_argument('--dotnet', default=shutil.which('dotnet'))
parser.add_argument('--only', help='Run mutation names containing this text')
args = parser.parse_args()
if not args.dotnet:
    parser.error('--dotnet is required when dotnet is not on PATH')
root = Path(__file__).resolve().parents[2]
mutants = [
    ('blind Backspace instead of selection', 'windows/PFlow.Core/BlindLive.cs', 'new(0x25)', 'new(0x08)', 'PFlow.PipelineTests', '--blind-live-only'),
    ('blind restore skipped', 'windows/PFlow.Core/BlindLanding.cs', 'await restore();', '', 'PFlow.PipelineTests', '--blind-live-only'),
    ('blind compare skipped', 'windows/PFlow.Core/BlindLanding.cs', 'copied == null || !BlindLive.Matches(copied, typed[^plan.SelectCount..])', 'copied == null', 'PFlow.PipelineTests', '--blind-live-only'),
    ('blind take watch skipped', 'windows/PFlow.Core/BlindLive.cs', '!uncertain && !personActed && focused', '!uncertain && focused', 'PFlow.PipelineTests', '--blind-live-only'),
    ('blind pre-paste watch skipped', 'windows/PFlow.Core/BlindLanding.cs', 'if (!safe()) return false;\n            await paste', 'await paste', 'PFlow.PipelineTests', '--blind-live-only'),
    ('blind field offered elsewhere', 'windows/PFlow.Core/BlindLive.cs', 'standIn && enabled', 'enabled', 'PFlow.Tests', '--blind-live-only'),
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
    if args.only and args.only not in name:
        continue
    path = root / relative
    original = path.read_text()
    if original.count(old) != 1:
        raise SystemExit('Mutation anchor changed: ' + name)
    try:
        path.write_text(original.replace(old, new))
        result = subprocess.run([args.dotnet, 'run', '--project', str(root / 'windows' / project), '--', flag], cwd=root, capture_output=True, text=True)
        output = result.stdout + result.stderr
        if result.returncode == 0 or 'error CS' in output or not ('Stand-in rule failed' in output or 'FAIL delivery:' in output or 'Blind pipeline failed' in output or 'Blind guard failed' in output or 'Blind live check' in output):
            raise SystemExit('Mutant did not fail its assertion: ' + name + '\n' + output[-1000:])
        print(name + ': RED')
    finally:
        path.write_text(original)
