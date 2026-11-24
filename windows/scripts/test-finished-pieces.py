"""Measure fictional takes with the shipping worker and the actual Core cut planner.
Reports numbers only. Does not read user recordings or print recognized words.
"""
import argparse, array, difflib, json, re, struct, subprocess, wave
from pathlib import Path

p = argparse.ArgumentParser()
for key in ("worker", "model", "fixtures", "dotnet", "tests", "out"):
    p.add_argument("--" + key, required=True)
p.add_argument("--long-only", action="store_true")
a = p.parse_args()
out = Path(a.out); out.mkdir(parents=True, exist_ok=True)

def words(text): return re.findall(r"[a-z0-9]+(?:'[a-z]+)?", text.lower())
def wer(text, reference):
    x, y = words(text), words(reference); row = list(range(len(y) + 1))
    for i, v in enumerate(x):
        prev, row[0] = row[0], i + 1
        for j, w in enumerate(y):
            prev, row[j + 1] = row[j + 1], min(row[j + 1] + 1, row[j] + 1, prev + (v != w))
    return 100 * row[-1] / len(y)

class Worker:
    def __init__(self):
        self.proc = subprocess.Popen([a.worker], stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL)
        self.send(struct.pack("<III", 0x32574650, 8, 4) + self.text(a.model) + self.text(""))
        assert self.kind() == 1
        self.read(8); self.version = self.num()
    def read(self, n):
        value = self.proc.stdout.read(n)
        assert len(value) == n, (n, len(value), self.proc.poll())
        return value
    def num(self): return struct.unpack("<I", self.read(4))[0]
    def kind(self):
        kind = self.num()
        while kind == 6: kind = self.num()
        return kind
    def text(self, text):
        data = str(text).encode(); return struct.pack("<I", len(data)) + data
    def send(self, data): self.proc.stdin.write(data); self.proc.stdin.flush()
    def result(self):
        kind = self.kind(); text = self.read(self.num()).decode()
        assert kind == 2, "worker failed"
        metrics = struct.unpack("<dddI", self.read(28))
        return text.strip(), metrics[0]
    def whole(self, wav):
        self.send(struct.pack("<I", 0x31514650) + self.text(wav) + self.text("en") + self.text(""))
        return self.result()
    def piece(self, pcm):
        floats = array.array("f", (v / 32768 for v in array.array("h", pcm)))
        self.send(struct.pack("<II", 0x32514650, self.version) + self.text("en") + self.text("") + struct.pack("<I", len(floats)) + floats.tobytes())
        return self.result()
    def close(self): self.proc.kill(); self.proc.wait()

worker = Worker(); rows = []
try:
    # Two actual runs of each of the ten short/medium takes, matching the existing 20-take set.
    takes = sorted(w for w in Path(a.fixtures).glob("*.wav") if w.stem.startswith(("short-", "medium-")))
    takes = takes * 2 + [Path(a.fixtures) / "minute-1.wav", Path(a.fixtures) / "long.wav"]
    if a.long_only: takes = takes[-2:]
    for run, wav in enumerate(takes):
        with wave.open(str(wav)) as f:
            assert f.getframerate() == 16000 and f.getnchannels() == 1 and f.getsampwidth() == 2
            pcm = f.readframes(f.getnframes())
        raw = out / "fictional.pcm"; raw.write_bytes(pcm)
        plan = json.loads(subprocess.check_output([a.dotnet, a.tests, "--plan-pcm", str(raw)], text=True))
        cuts = [item["end"] for item in plan]
        discovered = {item["end"]: item["ready"] for item in plan}
        baseline, whole_ms = worker.whole(wav)
        reference = wav.with_suffix(".txt").read_text()
        parts, durations, at, ready = [], [], 0, 0
        # Measured engine work; the queue estimate uses each cut's actual discovery block.
        # Live-window interference is measured separately by PFlow.PieceTests --replay.
        for end in cuts + [len(pcm) // 2] if cuts else []:
            if end == at: continue
            text, ms = worker.piece(pcm[at * 2:end * 2]); parts.append(text); durations.append(ms)
            ready = max(ready, discovered.get(end, end) / 16) + ms
            at = end
        after = " ".join(t for t in parts if t) if cuts else worker.whole(wav)[0]
        # Align recognized words without punctuation, then compare the actual tokens at both sides of each cut.
        whole_tokens = baseline.split(); piece_tokens = after.split()
        normalize = lambda t: "".join(words(t))
        mapping = {}
        for block in difflib.SequenceMatcher(None, list(map(normalize, piece_tokens)), list(map(normalize, whole_tokens)), autojunk=False).get_matching_blocks():
            for offset in range(block.size): mapping[block.a + offset] = block.b + offset
        seams, index, mismatches = 0, 0, 0
        for part in parts[:-1]:
            index += len(part.split()); seams += 1
            for at in (index - 1, index):
                if at not in mapping or at >= len(piece_tokens) or piece_tokens[at] != whole_tokens[mapping[at]]: mismatches += 1
        row = dict(name=wav.stem, run=run, seconds=len(pcm) / 32000, cuts=cuts,
                   wholeMs=whole_ms, tailMs=durations[-1] if cuts else whole_ms,
                   estimatedAfterReleaseMs=max(0, ready - len(pcm) / 32) if cuts else whole_ms,
                   wholeWer=wer(baseline, reference), pieceWer=wer(after, reference),
                   byteIdentical=baseline == after, wordIdentical=words(baseline) == words(after),
                   seamCount=seams, seamTokenMismatches=mismatches, punctuationAndCapsAtCutsPass=mismatches == 0)
        rows.append(row); (out / "results.json").write_text(json.dumps(rows, indent=2))
        print(json.dumps(row), flush=True)
    if not a.long_only:
        delta = sum(r["pieceWer"] - r["wholeWer"] for r in rows[:20]) / 20
        print(json.dumps(dict(meanWerDeltaPoints=delta, accuracyPass=delta <= .2)), flush=True)
finally: worker.close()
