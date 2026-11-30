"""Publish the isolated Parakeet worker and verify its pinned CPU runtime and model assets."""
import argparse, hashlib, re, shutil, subprocess, tarfile, urllib.request
from pathlib import Path

p = argparse.ArgumentParser()
p.add_argument('--dotnet', default='dotnet')
p.add_argument('--architecture', choices=['x64', 'arm64'], required=True)
p.add_argument('--payload', type=Path, required=True)
p.add_argument('--shared-models', type=Path, required=True)
p.add_argument('--cache', type=Path, required=True)
a = p.parse_args(); root = Path(__file__).resolve().parents[1]
a.cache.mkdir(parents=True, exist_ok=True)
def sha(path):
    with path.open('rb') as f: return hashlib.file_digest(f, 'sha256').hexdigest()
def entries(path):
    return [(name, digest, int(size)) for name, digest, size in re.findall(r'new\("[^"]+", "([^"]+)", "([a-f0-9]{64})", (\d+)\)', path.read_text())]
model = a.shared_models / 'parakeet-v3-int8'; model.mkdir(parents=True, exist_ok=True)
files = entries(root / 'PFlow.Core/ParakeetModel.cs')
def valid(name, digest, size):
    file = model / name
    return file.is_file() and file.stat().st_size == size and sha(file) == digest
if not all(valid(*file) for file in files):
    archive = a.cache / 'parakeet-v3-int8.tar.bz2'
    if not archive.exists():
        urllib.request.urlretrieve('https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/sherpa-onnx-nemo-parakeet-tdt-0.6b-v3-int8.tar.bz2', archive)
    assert sha(archive) == '1495e91b59d7fc53ddca91f3431758ec99f8fa253fdb0e1e851be0f72b14b0f9', 'Parakeet archive checksum mismatch'
    with tarfile.open(archive) as tar:
        for name, digest, size in files:
            if not valid(name, digest, size):
                member = tar.getmember('sherpa-onnx-nemo-parakeet-tdt-0.6b-v3-int8/' + name)
                with tar.extractfile(member) as source, (model / name).open('wb') as target: shutil.copyfileobj(source, target)
assert all(valid(*file) for file in files), 'Parakeet model checksum mismatch'
engine = a.payload / 'parakeet-engine'
subprocess.run([a.dotnet, 'publish', str(root / 'PFlow.Parakeet'), '-c', 'Release', '-r', 'win-' + a.architecture, '--self-contained', 'true', '-p:RestoreLockedMode=true', '-p:DebugType=None', '-p:DebugSymbols=false', '-p:PathMap=' + str(root.parent) + '=/_/', '-o', str(engine)], check=True)
all_runtime = entries(root / 'PFlow.Core/ParakeetRuntime.cs')
for name, digest, size in all_runtime[:2] if a.architecture == 'x64' else all_runtime[2:4]:
    file = engine / name
    assert file.stat().st_size == size and sha(file) == digest, name
print('Parakeet model and CPU runtime hashes verified')
