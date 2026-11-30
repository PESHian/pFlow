"""Run after building Heartbeat/Heartbeat.csproj; pass dotnet and helper DLL paths."""
import json, subprocess, sys, threading, queue
p = subprocess.Popen([sys.argv[1], sys.argv[2], 'fictional-model', '2'], stdin=subprocess.PIPE, stdout=subprocess.PIPE)
lines = queue.Queue()
def read():
    for line in p.stdout: lines.put(json.loads(line))
threading.Thread(target=read, daemon=True).start()
try:
    while lines.get(timeout=10)['status'] != 'ready': pass
    try:
        late = lines.get(timeout=2)
        raise AssertionError('helper wrote after ready while idle: ' + late['status'])
    except queue.Empty: pass
    print('PASS production helper stops all progress writes before ready')
finally:
    p.stdin.close()
    p.wait(timeout=5)
