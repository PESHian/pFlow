"""W6: package-universal.py packages only the release build. Fictional payloads in a temporary folder; nothing is
built or copied from a real build. Run: python3 -I windows/scripts/test-package-identity.py"""
from pathlib import Path
import subprocess
import sys
import tempfile

packager = Path(__file__).resolve().parent / 'package-universal.py'


def mark(kind):
    """An app assembly stand-in carrying the PFlowIdentity mark as the build stores it (see build_identity)."""
    key = b'PFlowIdentity'
    return b'MZ fictional assembly ' + b'\x01\x00' + bytes([len(key)]) + key + bytes([len(kind)]) + kind.encode() + b'\x00\x00' + b' end'


def run(layout):
    with tempfile.TemporaryDirectory(prefix='pflow-package-identity-fictional-') as temp:
        root = Path(temp)
        artifacts, out = root / 'artifacts', root / 'out'
        for architecture in ('arm64', 'x64', 'x86'):
            payload = artifacts / 'payloads' / ('win-' + architecture)
            payload.mkdir(parents=True)
            for name, data in layout(architecture).items():
                (payload / name).write_bytes(data)
        out.mkdir()
        result = subprocess.run([sys.executable, '-I', str(packager), str(artifacts), str(out)], capture_output=True, text=True)
        return result.returncode, result.stdout + result.stderr, sorted(path.name for path in out.iterdir())


failures = 0


def check(name, ok):
    global failures
    print(('PASS: ' if ok else 'FAIL: ') + name)
    failures += not ok


dev = {'pFlowDev.exe': b'MZ', 'pFlowDev.dll': mark('dev')}
release = {'pFlow.exe': b'MZ', 'pFlow.dll': mark('release')}
code, said, made = run(lambda architecture: dev)
check('a dev build (pFlowDev) is refused before anything is staged', code != 0 and 'is pFlow Dev, a test build' in said and made == [])
code, said, made = run(lambda architecture: {'pFlow.exe': b'MZ', 'pFlow.dll': mark('dev')})
check('a dev build renamed to pFlow.exe is still refused by its mark', code != 0 and 'is pFlow Dev, a test build' in said and made == [])
code, said, made = run(lambda architecture: {'pFlow.exe': b'MZ', 'pFlow.dll': b'MZ fictional assembly without a mark'})
check('an app assembly without the release mark is refused', code != 0 and 'is not a marked release build' in said and made == [])
code, said, made = run(lambda architecture: dict(release, **{'pFlowDev.exe': b'MZ'}))
check('a release payload with a dev build left beside it is refused', code != 0 and 'is pFlow Dev, a test build' in said and made == [])
code, said, made = run(lambda architecture: dev if architecture == 'arm64' else release)
check('one dev payload among release ones stops the whole package', code != 0 and 'payloads/win-arm64 is pFlow Dev' in said and made == [])
code, said, made = run(lambda architecture: release)
check('release payloads pass the identity check (these fictional ones then stop at the executable check)',
      'test build' not in said and 'marked release build' not in said and code != 0)
print(f'{6 - failures} package identity checks passed.' if not failures else f'{failures} package identity checks FAILED.')
sys.exit(1 if failures else 0)
