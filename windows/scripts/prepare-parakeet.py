"""Publish the isolated Parakeet worker and verify its pinned CPU runtime."""
import argparse, hashlib, re, subprocess
from pathlib import Path

p = argparse.ArgumentParser()
p.add_argument('--dotnet', default='dotnet')
p.add_argument('--architecture', choices=['x64', 'arm64'], required=True)
p.add_argument('--payload', type=Path, required=True)
p.add_argument('--shared-models', type=Path, help=argparse.SUPPRESS)
p.add_argument('--cache', type=Path, help=argparse.SUPPRESS)
a = p.parse_args(); root = Path(__file__).resolve().parents[1]
def sha(path):
    with path.open('rb') as f: return hashlib.file_digest(f, 'sha256').hexdigest()
def entries(path):
    return [(name, digest, int(size)) for name, digest, size in re.findall(r'new\("[^"]+", "([^"]+)", "([a-f0-9]{64})", (\d+)\)', path.read_text())]
engine = a.payload / 'parakeet-engine'
subprocess.run([a.dotnet, 'publish', str(root / 'PFlow.Parakeet'), '-c', 'Release', '-r', 'win-' + a.architecture, '--self-contained', 'true', '-p:RestoreLockedMode=true', '-p:DebugType=None', '-p:DebugSymbols=false', '-p:PathMap=' + str(root.parent) + '=/_/', '-o', str(engine)], check=True)
all_runtime = entries(root / 'PFlow.Core/ParakeetRuntime.cs')
for name, digest, size in all_runtime[:2] if a.architecture == 'x64' else all_runtime[2:4]:
    file = engine / name
    assert file.stat().st_size == size and sha(file) == digest, name
print('Parakeet CPU runtime hashes verified')
