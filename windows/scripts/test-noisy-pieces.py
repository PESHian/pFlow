"""Fictional speech + room noise regression. Prints counts, never recognized words."""
import argparse, array, json, random, struct, subprocess, wave
from pathlib import Path

p = argparse.ArgumentParser()
p.add_argument('--worker', required=True); p.add_argument('--model', required=True)
p.add_argument('--fixture', required=True); p.add_argument('--dotnet', required=True)
p.add_argument('--tests', required=True); p.add_argument('--out', required=True)
a = p.parse_args(); out = Path(a.out); out.mkdir(parents=True, exist_ok=True)
worker = subprocess.Popen([a.worker], stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL)
def text(s):
    b = s.encode(); return struct.pack('<I', len(b)) + b
def send(b): worker.stdin.write(b); worker.stdin.flush()
def read(n):
    b = worker.stdout.read(n); assert len(b) == n; return b
def number(): return struct.unpack('<I', read(4))[0]
def kind():
    k = number()
    while k == 6: k = number()
    return k
def piece(pcm):
    f = array.array('f', (s / 32768 for s in array.array('h', pcm)))
    send(struct.pack('<II', 0x32514650, 5) + text('en') + text('') + struct.pack('<I', len(f)) + f.tobytes())
    assert kind() == 2
    words = read(number()).decode().strip(); read(28); return words
try:
    send(struct.pack('<III', 0x32574650, 8, 4) + text(a.model) + text(''))
    assert kind() == 1; read(8); assert number() == 5
    rng = random.Random(7)
    noise = array.array('h', (round(rng.gauss(0, 0.0015 * 32768)) for _ in range(11200))).tobytes()
    invented = 0
    for floor in (0.0005, 0.0015):
        for seed in (7, 17, 27):
            randomizer = random.Random(seed)
            room = array.array('h', (round(randomizer.gauss(0, floor * 32768)) for _ in range(8 * 16000))).tobytes()
            for seconds in (0.2, 0.3, 0.5, 0.7, 1, 2, 4, 6, 8):
                invented += bool(piece(room[:int(seconds * 32000)]))
    with wave.open(a.fixture) as w: speech = w.readframes(160000)
    assert len(speech) == 320000, 'fixture must hold at least 10 seconds'
    raw = out / 'ten-seconds-then-room-noise.pcm'; raw.write_bytes(speech + noise)
    cuts = json.loads(subprocess.check_output([a.dotnet, a.tests, '--cut-pcm', str(raw)]))
    tail = (speech + noise)[(cuts[-1] if cuts else 0) * 2:]
    result = piece(tail)
    marker = any(s in result.lower() for s in ('[blank_audio]', '[silence]', '[no audio]'))
    print(json.dumps(dict(noiseOnlyTested=54, noiseOnlyInvented=invented, cuts=cuts, tailSamples=len(tail)//2, tailHasMarker=marker)))
    assert invented == 0, 'noise-only piece reached recognition'
    assert cuts == [], 'cut in final pause'
    assert not marker, 'room noise tail invented marker'
finally:
    worker.kill(); worker.wait()
