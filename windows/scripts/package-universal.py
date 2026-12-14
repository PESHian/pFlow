"""Assemble architecture-tested payloads; never compile or copy user data here."""
import argparse
import hashlib
import json
from pathlib import Path
import re
import shutil
import struct
import subprocess
import zipfile
import xml.etree.ElementTree as ET

parser = argparse.ArgumentParser()
parser.add_argument('artifacts', type=Path)
parser.add_argument('output', type=Path)
parser.add_argument('--setup-stub', type=Path, help='published PFlow.Setup (win-x86, single file); makes pFlow-Setup-<version>-testing.exe')
parser.add_argument('--add-inventory', action='store_true', help='append a new rollback layout, then rebuild all payloads')
args = parser.parse_args()
scripts = Path(__file__).resolve().parent
version = ET.parse(scripts.parent / 'PFlow.App/PFlow.App.csproj').findtext('.//Version')
assert version and re.fullmatch(r'\d+\.\d+\.\d+', version)
stage = args.output / f'pFlow-Windows-Universal-{version}-testing'
machines = {'x64': 0x8664, 'x86': 0x14c, 'arm64': 0xaa64}
system_dlls = set('kernel32.dll advapi32.dll user32.dll ws2_32.dll bcrypt.dll ntdll.dll msvcrt.dll ucrtbase.dll shell32.dll ole32.dll oleaut32.dll shlwapi.dll version.dll crypt32.dll psapi.dll dbghelp.dll setupapi.dll dxgi.dll'.split())


def build_identity(payload):
    """'release' or 'dev': the PFlowIdentity the build wrote into the payload's app assembly (PFlow.App.csproj
    AssemblyMetadata; PFlow.Core AppIdentity). None when there is no app assembly or it carries no mark. The mark is
    the attribute's stored arguments: 01 00, then each string as its length and its UTF-8 bytes, then 00 00."""
    key = b'PFlowIdentity'
    for name in ('pFlow.dll', 'pFlowDev.dll'):
        assembly = payload / name
        if assembly.is_file():
            data = assembly.read_bytes()
            for kind in ('release', 'dev'):
                if b'\x01\x00' + bytes([len(key)]) + key + bytes([len(kind)]) + kind.encode() + b'\x00\x00' in data:
                    return kind
    return None


def sha(path):
    with path.open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest()


def pe(path):
    data = path.read_bytes()
    assert data[:2] == b'MZ', path
    start = struct.unpack_from('<I', data, 60)[0]
    assert data[start:start + 4] == b'PE\0\0', path
    optional = start + 24
    directories = optional + (112 if struct.unpack_from('<H', data, optional)[0] == 0x20b else 96)
    table = optional + struct.unpack_from('<H', data, start + 20)[0]
    sections = struct.unpack_from('<H', data, start + 6)[0]

    def offset(rva):
        for i in range(sections):
            _, address, size, pointer = struct.unpack_from('<IIII', data, table + 40 * i + 8)
            if address <= rva < address + size:
                return pointer + rva - address
        raise ValueError('Unmapped PE address')

    imports = []
    rva, size = struct.unpack_from('<II', data, directories + 8)
    if rva and size:
        cursor = offset(rva)
        while any(data[cursor:cursor + 20]):
            pointer = offset(struct.unpack_from('<I', data, cursor + 12)[0])
            imports.append(data[pointer:data.index(0, pointer)].decode('ascii').lower())
            cursor += 20
    rva, size = struct.unpack_from('<II', data, directories + 13 * 8)
    if rva and size:
        cursor = offset(rva)
        image_base = struct.unpack_from('<Q' if directories == optional + 112 else '<I', data, optional + (24 if directories == optional + 112 else 28))[0]
        while any(data[cursor:cursor + 32]):
            attributes, name = struct.unpack_from('<II', data, cursor)
            pointer = offset(name if attributes & 1 else name - image_base)
            imports.append(data[pointer:data.index(0, pointer)].decode('ascii').lower())
            cursor += 32
    return struct.unpack_from('<H', data, start + 4)[0], imports


def dependent_load_flags(path):
    data = path.read_bytes()
    start = struct.unpack_from('<I', data, 60)[0]
    optional = start + 24
    is64 = struct.unpack_from('<H', data, optional)[0] == 0x20b
    directories = optional + (112 if is64 else 96)
    rva, _ = struct.unpack_from('<II', data, directories + 10 * 8)
    if not rva:
        return 0
    table = optional + struct.unpack_from('<H', data, start + 20)[0]
    for i in range(struct.unpack_from('<H', data, start + 6)[0]):
        _, address, size, pointer = struct.unpack_from('<IIII', data, table + 40 * i + 8)
        if address <= rva < address + size:
            return struct.unpack_from('<H', data, pointer + (rva - address) + (0x4e if is64 else 0x36))[0]
    return 0


# W6: only the release is ever packaged, checked before anything is written. pFlow Dev (any build without
# build-windows.ps1 -Release) runs beside the installed pFlow under its own names and would install a copy that
# never registers or updates itself.
for architecture in ('x64', 'x86', 'arm64'):
    payload = args.artifacts / 'payloads' / ('win-' + architecture)
    kind, dev_files = build_identity(payload), any(payload.glob('pFlowDev*'))
    if kind != 'release' or dev_files:
        what = 'pFlow Dev, a test build' if kind == 'dev' or dev_files else 'not a marked release build'
        raise SystemExit(f'payloads/win-{architecture} is {what}; build it with scripts/build-windows.ps1 -Release. Nothing was packaged.')
stage.mkdir(parents=True, exist_ok=False)

for architecture, machine in machines.items():
    source = args.artifacts / 'payloads' / ('win-' + architecture)
    dest = stage / 'payloads' / source.name
    shutil.copytree(source, dest)
    required = ['pFlow.exe', 'engine/whisper-cli.exe', 'engine/pflow-whisper.exe']
    if architecture == 'x64':
        required.extend(['engine/pflow-whisper-avx.exe', 'engine/pflow-whisper-avx2.exe', 'engine/pflow-whisper-vulkan.exe'])  # chosen at run time on processors with AVX2 (SpeechEngine.Choose)
    for name in required:
        assert pe(dest / name)[0] == machine, name
    for name in ('install-windows.ps1', 'WindowsArchitecture.ps1'):
        shutil.copyfile(scripts / name, dest / name)
    assert len(list((dest / 'Licenses').glob('*'))) >= 9
    # Keep the completion entry point, its import closure and dynamically loaded CPU backends.
    text_engine = dest / 'text-engine'
    if text_engine.exists():
        files = {p.name.lower(): p for p in text_engine.iterdir() if p.suffix.lower() in ('.dll', '.exe')}
        needed = {'llama-completion.exe'} | {n for n in files if n == 'ggml-cpu.dll' or n.startswith('ggml-cpu-')}
        pending = list(needed)
        while pending:
            name = pending.pop()
            for dependency in pe(files[name])[1]:
                if dependency in files and dependency not in needed:
                    needed.add(dependency)
                    pending.append(dependency)
        for name, path in files.items():
            if name not in needed:
                path.unlink()
        assert 'ggml-rpc.dll' not in needed and 'llama-server-impl.dll' not in needed
    # Microsoft's ARM64 CRT folder also carries an unused ARM64EC/x64 companion.
    # Never relax native architecture validation to include that companion.
    companion = dest / 'text-engine/vcruntime140_1.dll'
    if architecture == 'arm64' and companion.exists() and pe(companion)[0] == 0x8664:
        for other in companion.parent.iterdir():
            if other == companion or other.suffix.lower() not in ('.exe', '.dll'):
                continue
            assert 'vcruntime140_1.dll' not in pe(other)[1], other.name
            raw = other.read_bytes()
            assert b'vcruntime140_1.dll' not in raw.lower() and 'vcruntime140_1.dll'.encode('utf-16le') not in raw.lower(), other.name
        companion.unlink()
    if architecture == 'x86':
        assert not (dest / 'text-engine').exists()
    for directory in ('engine', 'text-engine', 'parakeet-engine'):
        folder = dest / directory
        if not folder.exists():
            continue
        available = {p.name.lower() for p in folder.iterdir()}
        for path in folder.iterdir():
            if path.suffix.lower() not in ('.dll', '.exe'):
                continue
            if directory == 'parakeet-engine' and path.name.lower() not in ('pflow-parakeet.exe', 'sherpa-onnx-c-api.dll', 'onnxruntime.dll'):
                continue
            actual, imports = pe(path)
            assert actual == machine, path.name
            for dependency in imports:
                # Only the optional GPU process imports the driver loader. A missing loader falls back to CPU.
                optional_vulkan = path.name == 'pflow-whisper-vulkan.exe' and dependency == 'vulkan-1.dll'
                assert optional_vulkan or dependency in system_dlls or dependency.startswith(('api-ms-win-', 'ext-ms-win-')) or dependency in available, (path.name, dependency)
    if architecture in ('x64', 'arm64'):
        assert (dest / 'parakeet-engine/pflow-parakeet.exe').is_file()
        assert (dest / 'parakeet-engine/sherpa-onnx-c-api.dll').is_file()
    for name in ('pFlow.dll', 'PFlow.Core.dll'):
        assert sha(dest / name) == sha(source / name), 'Do not change tested application assemblies'
    assert not (dest / 'text-service').exists(), 'text-service helper belongs in shared/, not in per-user payloads'

shutil.copytree(args.artifacts / 'shared', stage / 'shared')
for architecture, machine in machines.items():
    ts_src = args.artifacts / 'shared' / 'text-service' / ('win-' + architecture)
    if not ts_src.exists():
        ts_src = scripts.parent / 'text-service' / ('win-' + architecture)
    ts_dst = stage / 'shared' / 'text-service' / ('win-' + architecture)
    if not ts_dst.exists():
        shutil.copytree(ts_src, ts_dst)
    stub_exe = ts_dst / 'pFlowTextServiceSetup.exe'
    sha_txt = ts_dst / 'sha256.txt'
    assert stub_exe.is_file() and sha_txt.is_file(), f'missing text-service setup stub ({architecture})'
    assert not (ts_dst / 'pFlowTextServiceHelper.exe').exists(), 'uninstall helper belongs inside setup stub resources'
    assert re.fullmatch(r'[a-f0-9]{64}', sha_txt.read_text().strip()), f'invalid text-service sha256.txt ({architecture})'
    actual, imports = pe(stub_exe)
    assert actual == machine, stub_exe.name
    assert dependent_load_flags(stub_exe) == 0x800, f'missing LOAD_LIBRARY_SEARCH_SYSTEM32 on {stub_exe.name}'
    for dependency in imports:
        assert dependency in system_dlls or dependency.startswith(('api-ms-win-', 'ext-ms-win-')), (stub_exe.name, dependency)
model = stage / 'shared/models/ggml-small.bin'
assert model.stat().st_size == 487601967
assert sha(model) == '1be3a9b2063867b937e64e2ec7483364a79917e157fa98c5d94b5c1fffea987b'
# The small live-words model (PFlow.Core LiveSpeechModel): base, 5-bit, used only for live windows.
live_model = stage / 'shared/models/ggml-base-q5_1.bin'
assert live_model.stat().st_size == 59707625
assert sha(live_model) == '422f1ae452ade6f30a004d7e5c6a43195e4433bc370bf23fac9cc591f01a8898'
# The runtime and all four model files are pinned in the same catalog the app verifies.
model_catalog = (scripts.parent / 'PFlow.Core/ParakeetModel.cs').read_text()
for name, digest, size in re.findall(r'new\("[^"]+", "([^"]+)", "([a-f0-9]{64})", (\d+)\)', model_catalog):
    asset = stage / 'shared/models/parakeet-v3-int8' / name
    assert asset.stat().st_size == int(size) and sha(asset) == digest, name
for arch, key in [('x64', 'X64'), ('arm64', 'Arm64')]:
    catalog = (scripts.parent / 'PFlow.Core/ParakeetRuntime.cs').read_text().split('"' + key + '" => [')[1].split('],')[0]
    for name, digest, size in re.findall(r'new\("[^"]+", "([^"]+)", "([a-f0-9]{64})", (\d+)\)', catalog):
        asset = stage / ('payloads/win-' + arch) / 'parakeet-engine' / name
        assert asset.stat().st_size == int(size) and sha(asset) == digest, name
for name in ('Install.cmd', 'install-universal.ps1', 'WindowsArchitecture.ps1'):
    shutil.copyfile(scripts / name, stage / name)
shutil.copyfile(scripts.parent / 'INSTALLATION.txt', stage / 'INSTALLATION.txt')

# Only the catalogued cues may be shipped. Recordings and test audio remain forbidden.
sounds = scripts.parents[1] / 'shared/sounds'
catalog = sounds / 'sounds.json'
cues = {entry[side] for entry in json.loads(catalog.read_text()) for side in ('start', 'end')}
assert len(cues) == 10 and all(re.fullmatch(r'[a-z-]+\.wav', cue) for cue in cues)
allowed_audio = set()
for arch in machines:
    folder = stage / 'payloads' / ('win-' + arch) / 'sounds'
    assert (folder / catalog.name).read_bytes() == catalog.read_bytes()
    for cue in cues:
        assert (folder / cue).read_bytes() == (sounds / cue).read_bytes(), cue
        allowed_audio.add(folder / cue)

inventory = scripts.parent / 'PFlow.App/PreviousFiles.txt'
command = ['dotnet', 'run', '--project', str(scripts.parent / 'PFlow.PipelineTests'), '-c', 'Release',
           '--', '--inventory', str(stage.resolve()), version]
if args.add_inventory:
    subprocess.run(command + [str(inventory)], check=True)
    raise SystemExit('Inventory added. Rebuild all payloads and package in a fresh output folder.')
subprocess.run(command, check=True)
for arch in machines:
    if inventory.read_bytes() not in (stage / 'payloads' / ('win-' + arch) / 'pFlow.dll').read_bytes():
        raise SystemExit(f'{arch} was built with a stale rollback inventory')

entries = []
for path in sorted(stage.rglob('*')):
    if not path.is_file():
        continue
    name = path.relative_to(stage).as_posix()
    assert path.suffix.lower() != '.wav' or path in allowed_audio, name
    assert not path.suffix.lower() in ('.pdb', '.gguf', '.cs', '.cpp', '.sqlite', '.jsonl'), name
    assert path.name.lower() not in ('settings.json', 'history.json', 'last-processing-times.json'), name
    if path not in (model, live_model):
        data = path.read_bytes()
        for raw in (data, data[::2], data[1::2]):
            assert not re.search(rb'(?:/home/(?!runner/)[^/\x00\r\n ]+|/Users/[^/\x00\r\n ]+|[a-z]:[\\/]Users[\\/](?!runneradmin[\\/])[^\\/\x00\r\n ]+)', raw, re.I), name
    entries.append({'path': name, 'sha256': sha(path)})
(stage / 'package-hashes.json').write_text(json.dumps(entries, indent=2) + '\n')
archive = args.output / (stage.name + '.zip')
with zipfile.ZipFile(archive, 'x', compression=zipfile.ZIP_DEFLATED, compresslevel=1) as z:
    for path in sorted(stage.rglob('*')):
        if path.is_file():
            z.write(path, path.relative_to(stage).as_posix())
assert archive.stat().st_size < 2 * 1024 ** 3
with zipfile.ZipFile(archive) as z:
    assert z.testzip() is None
    assert len(z.namelist()) == len(set(z.namelist()))
    for entry in entries:
        assert hashlib.sha256(z.read(entry['path'])).hexdigest() == entry['sha256'], entry['path']
digest = sha(archive)
archive.with_suffix('.zip.sha256').write_text(digest + '  ' + archive.name + '\n')
result = {'file': archive.name, 'bytes': archive.stat().st_size, 'sha256': digest,
          'architectures': list(machines), 'entries': len(entries) + 1,
          'unchanged_tested_assemblies': True, 'native_dependency_check': True,
          'full_crc_and_manifest': True, 'owner_paths_absent': True}
# The 0.1.15 updater accepts at most 512 MiB ZIP / 256 MiB entry. Models remain
# in the existing installation; Parakeet downloads separately after the update.
for architecture in machines:
    payload = stage / 'payloads' / ('win-' + architecture)
    update_files = {p.relative_to(payload).as_posix(): p for p in payload.rglob('*') if p.is_file() and 'models' not in p.relative_to(payload).parts}
    for name in ('install-windows.ps1', 'update-install.ps1', 'WindowsArchitecture.ps1'):
        update_files[name] = scripts / name
    manifest = [{'path': name, 'sha256': sha(path)} for name, path in sorted(update_files.items())]
    update = args.output / f'pFlow-Windows-{architecture}-{version}-update.zip'
    with zipfile.ZipFile(update, 'x', compression=zipfile.ZIP_DEFLATED, compresslevel=6) as z:
        for name, path in sorted(update_files.items()):
            assert path.stat().st_size <= 268435456, name
            z.write(path, name)
        z.writestr('package-hashes.json', json.dumps(manifest, indent=2) + '\n')
    assert update.stat().st_size <= 536870912
    assert sum(i.file_size for i in zipfile.ZipFile(update).infolist()) <= 1073741824
    update.with_suffix('.zip.sha256').write_text(sha(update) + '  ' + update.name + '\n')

if args.setup_stub:
    # pFlow Setup.exe = the x86 setup program, the ZIP above unchanged, then the 16-byte trailer
    # (PFlow.Core SetupPackage.Trailer: "PFLOWSET" + little-endian offset of the ZIP).
    stub = args.setup_stub.read_bytes()
    machine, _ = pe(args.setup_stub)
    assert machine == 0x14c, 'the setup program must be x86 so it runs on every Windows'
    assert dependent_load_flags(args.setup_stub) == 0x800, 'setup stub must enforce LOAD_LIBRARY_SEARCH_SYSTEM32'
    assert stub[:2] == b'MZ' and len(stub) < 200 * 1024 * 1024
    setup = args.output / f'pFlow-Setup-{version}-testing.exe'
    with open(setup, 'xb') as out:
        out.write(stub)
        out.write(archive.read_bytes())
        out.write(b'PFLOWSET' + struct.pack('<q', len(stub)))
    assert setup.stat().st_size == len(stub) + archive.stat().st_size + 16
    setup_digest = sha(setup)
    setup.with_suffix('.exe.sha256').write_text(setup_digest + '  ' + setup.name + '\n')
    result.update({'setup': setup.name, 'setup_bytes': setup.stat().st_size, 'setup_sha256': setup_digest, 'setup_stub_bytes': len(stub)})
print(json.dumps(result))
