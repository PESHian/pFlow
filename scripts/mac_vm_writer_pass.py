#!/usr/bin/env python3
"""m27 only, with Writer and TextEdit closed and the Debug VM build granted.

First run setup, dismiss any Writer startup tip, then run launch pair matrix cards.
Additional groups are hands, corners, edges and new-document. Use compile after
changing the embedded event tool. Only synthetic content, no text in results.
"""
import json
from pathlib import Path
import shutil
import subprocess
import sys
import time

from mac_vm_consistency_pass import (DEBUG_DOMAIN, Driver, VMTOOLS_SWIFT,
                                     expected_document, require_macos_vm, sh)

EXTRA = r"""
case "behind":
    let p = CGPoint(x: Int(args[2])!, y: Int(args[3])!)
    for w in CGWindowListCopyWindowInfo(.optionOnScreenOnly, kCGNullWindowID) as? [[String:Any]] ?? [] {
        guard w[kCGWindowLayer as String] as? Int == 0, let b = w[kCGWindowBounds as String] as? [String:Double],
              CGRect(x:b["X"]!,y:b["Y"]!,width:b["Width"]!,height:b["Height"]!).contains(p),
              let pid = w[kCGWindowOwnerPID as String] as? Int32,
              let bid = NSRunningApplication(processIdentifier:pid)?.bundleIdentifier,
              bid != "com.pesh.pflow.debug" else { continue }
        switch bid {
        case "com.apple.TextEdit": print("other")
        case "org.libreoffice.script": print("writer")
        case "com.apple.finder", "com.apple.wallpaper.agent", "com.apple.dock": print("desktop")
        default: print("unknown")
        }
        exit(0)
    }
    print("desktop")
case "bounds":
    let size = CGDisplayBounds(CGMainDisplayID())
    print(Int(size.width), Int(size.height))
case "front":
    print(NSWorkspace.shared.frontmostApplication?.bundleIdentifier == args[2] ? 1 : 0)
case "place":
    guard let app = NSRunningApplication.runningApplications(withBundleIdentifier: args[2]).first else { exit(3) }
    app.activate(options: [.activateIgnoringOtherApps])
    usleep(250_000)
    let ax = AXUIElementCreateApplication(app.processIdentifier)
    guard let item = attr(ax, kAXFocusedWindowAttribute) else { exit(4) }
    let win = item as! AXUIElement
    var pos = CGPoint(x: Int(args[3])!, y: Int(args[4])!)
    var size = CGSize(width: Int(args[5])!, height: Int(args[6])!)
    AXUIElementSetAttributeValue(win, kAXSizeAttribute as CFString, AXValueCreate(.cgSize, &size)!)
    AXUIElementSetAttributeValue(win, kAXPositionAttribute as CFString, AXValueCreate(.cgPoint, &pos)!)
    usleep(150_000)
    if let r = elementRect(win) { print(Int(r.minX), Int(r.minY), Int(r.width), Int(r.height)) }
case "panels":
    let windows = CGWindowListCopyWindowInfo(.optionOnScreenOnly, kCGNullWindowID) as? [[String:Any]] ?? []
    for win in windows {
        guard let pid = win[kCGWindowOwnerPID as String] as? Int32,
              let bid = NSRunningApplication(processIdentifier: pid)?.bundleIdentifier,
              bid == "com.pesh.pflow.debug",
              let bounds = win[kCGWindowBounds as String] as? [String:Double],
              let width = bounds["Width"], width > 60, let height = bounds["Height"], height > 18 else { continue }
        print(win[kCGWindowNumber as String] as! Int, Int(bounds["X"]!), Int(bounds["Y"]!), Int(width), Int(height))
    }
case "stroke":
    let x = Double(args[2])!, y = Double(args[3])!, dx = Double(args[4])!
    func mouse(_ type: CGEventType, _ offset: Double) {
        let ev = CGEvent(mouseEventSource: sharedSource, mouseType: type,
                         mouseCursorPosition: CGPoint(x: x + offset, y: y), mouseButton: .left)!
        if args[5] == "hold" && abs(offset) <= abs(dx) { ev.flags = .maskCommand }
        ev.post(tap: .cghidEventTap)
    }
    mouse(.mouseMoved, 0); usleep(60_000)
    mouse(.leftMouseDown, 0); usleep(240_000)
    if dx != 0 {
        for i in 1...16 {
            mouse(.leftMouseDragged, dx * Double(i) / 16)
            usleep(55_000)
        }
    }
    if args[6] != "0" {
        for i in 1...12 {
            usleep(95_000)
            if dx != 0 { mouse(.leftMouseDragged, dx + (dx > 0 ? 1 : -1) * Double(i)) }
        }
    }
    mouse(.leftMouseUp, dx)
case "synthetic-match":
    let clip = NSPasteboard.general.string(forType: .string)
    print(clip == args[2] ? 1 : 0)
"""
require_macos_vm()
root = Path("/tmp/pf13-writer")
root.mkdir(mode=0o700, exist_ok=True)
tool = str(root / "tools")
writer, other = "org.libreoffice.script", "com.apple.TextEdit"
d = Driver(str(root), tool, str(root), {})
final = "Harbor lights glow at dusk."
audio = "harbor.aiff"
checks = []


def call(*args):
    return sh(tool, *map(str, args)).stdout.strip()


def compile_tool():
    source = root / "tools.swift"
    source.write_text(VMTOOLS_SWIFT.replace("switch cmd {", "switch cmd {\n" + EXTRA))
    sh("swiftc", "-O", str(source), "-o", tool)


def setup():
    compile_tool()
    sh("say", "-o", str(root / audio), (final + " ") * 28)
    stream = {audio: {"posts": [{"ms": 310*i, "text": final[:(12 + i % 15)] if i < 140 else final}
                                for i in range(1, 146)], "final": final, "finishMs": 40}}
    (root / "streams.json").write_text(json.dumps(stream))
    for name, app in [("other.txt", "TextEdit"), ("writer.txt", "LibreOffice")]:
        path = root / name
        path.write_text("")
        sh("open", "-a", app, str(path))
        time.sleep(5 if app == "LibreOffice" else 1)
    print("display", call("bounds"), "writer", call("place", writer, 10, 40, 760, 490))


def launch():
    for name in ["pFlow", "pFlow Dictation Debug"]:
        sh("pkill", "-x", name, check=False)
    time.sleep(1)
    for key, value in [("cleanupEnabled", False), ("soundsEnabled", False),
                       ("troubleshootingLog", True), ("pflow.loginAttempted", True)]:
        sh("defaults", "write", DEBUG_DOMAIN, key, "-bool", str(value))
    for key in ["pflow.hud.drag.x", "pflow.hud.drag.y"]:
        sh("defaults", "delete", DEBUG_DOMAIN, key, check=False)
    sh("defaults", "write", DEBUG_DOMAIN, "transcriptionEngine", "-string", "apple")
    d.prep(audio)
    Path(d.status_file).unlink(missing_ok=True)
    args = ["open", "-n", "-g", "-a", str(Path.home() / "pflow-r3-dd/Build/Products/Debug/pFlow.app")]
    for k, v in [("REPLAY_NEXT_AUDIO", d.next_file), ("VM_STATUS_FILE", d.status_file),
                 ("VM_LIVE_MODE_FILE", d.live_file), ("VM_COPY_MODE_FILE", d.copy_file),
                 ("VM_CANCEL_FILE", d.cancel_file)]:
        args += ["--env", "PFLOW_" + k + "=" + v]
    sh(*args)
    for _ in range(60):
        time.sleep(.2)
        if Path(d.status_file).exists() and d.read_status()["imConnected"]:
            break
    print("ready", d.read_status()["imEnabled"], d.read_status()["imConnected"], call("bounds"))


def place(behind):
    if behind in ("desktop", "hands"):
        for app in ["Terminal", "TextEdit"]:
            sh("open", "-a", app)
            time.sleep(.45)
            call("cmd-key", 4)
            time.sleep(.35)
    elif behind == "other":
        sh("open", "-a", "TextEdit", str(root / "other.txt"))
        time.sleep(.6)
        call("place", other, 110, 305, 770, 400)
    sh("open", "-a", "LibreOffice")
    time.sleep(.55)
    print("place", behind, call("place", writer, 10, 40, 760, 665 if behind == "writer" else 470))
    time.sleep(.4)
    assert call("front", writer) == "1"


def reset():
    assert call("front", writer) == "1"
    call("cmd-key", 0)
    time.sleep(.16)
    call("key", 51)
    time.sleep(.25)


def snap(label, rect="75,205,420,95"):
    path = root / (label + ".png")
    sh("screencapture", "-x", "-R", rect, str(path))
    return str(path)


def panels():
    return [list(map(int, row.split())) for row in call("panels").splitlines()]


def capsule():
    return next((r[1:] for r in panels() if 65 <= r[3] < 300 and 20 <= r[4] <= 44), None)


def control():
    snap("control-start")
    d.prep(audio, live=False)
    call("double-tap-start")
    d.wait_state("recording")
    time.sleep(1)
    snap("control-mid")
    Path(d.cancel_file).write_text("1")
    d.wait_state("idle")
    time.sleep(.35)


def begin(way, length):
    d.prep(audio)
    snap("before")
    start = time.monotonic()
    if way == "hold":
        proc = subprocess.Popen([tool, "hold-rcmd-start", str(int(length * 1000))], stdout=subprocess.PIPE)
        proc.stdout.readline()
    else:
        proc = None
        call("double-tap-start")
    d.wait_state("recording")
    return start, proc


def until(when):
    time.sleep(max(0, when - time.monotonic()))


def end(proc):
    if proc:
        proc.wait()
    else:
        call("tap-rcmd")
    time.sleep(.45)
    return d.wait_state("idle")


def check_final(st):
    snap("after")
    d.wait_putback()
    assert call("front", writer) == "1"
    call("set-clip", "PF13 synthetic control")
    call("cmd-key", 0)
    time.sleep(.2)
    call("cmd-key", 8)
    time.sleep(.32)
    match = call("synthetic-match", expected_document(final, st)) == "1"
    reset()
    return match


def take(index, way, behind, seconds=45, final_action=None):
    reset()
    keyboard = call("current-im")
    start, proc = begin(way, seconds)
    until(start + 2.5)
    mid = d.read_status()
    print("start", index, way, behind, mid["imPhase"], mid["imMaxMarkedLength"], capsule())
    snap("mid")
    attempts = passed = 0
    samples = []
    if behind not in ("hands", "cold", "warm"):
        points = [(0,0),(2,0),(2,2),(0,2),(1,0),(2,1),(1,2),(0,1)]
        # In the baseline, a corner can end the entire live session. Also exercise
        # the edges first, with the chosen corner as the final slow drag.
        order = list(range(16)) if final_action is None else [4, 5, 6, 7, 12, 13, 14, 15, final_action]
        for n in order:
            last = n == order[-1]
            until(start + (3 + order.index(n)*2.4 if not last else seconds-1.86))
            r = capsule()
            if not r:
                last = False
                break
            x, y, w, h = r
            i, j = points[n % 8]
            px, py = x+[1,w//2,w-2][i], y+[1,h//2,h-2][j]
            under = call("behind", px, py)
            dx = 0 if n < 8 else (32 if n%2 == 0 else -32)
            attempts += 1
            drag = subprocess.Popen([tool,"stroke",str(px),str(py),str(dx),way,"1250" if last else "0"])
            time.sleep(1.31 if dx else .55)
            samples.append(snap("action-"+str(n)))
            now = d.read_status()
            after = capsule()
            ok = bool(under == behind and after and abs(after[0]-x-dx) <= (6 if last else 2) and call("front",writer)=="1"
                      and now["imPhase"]=="showing" and now["recordingPreviewSamples"]==0)
            passed += int(ok)
            print("press", n, under, int(ok), after, now["imPhase"], now["imInterruptedReason"])
            if not last:
                drag.wait()
            if not ok and not after:
                break
    until(start + seconds - .8)
    late = d.read_status()
    until(start + seconds)
    st = end(proc)
    if attempts and last:
        drag.wait()
    front = call("front", writer) == "1"
    if not front:
        sh("open","-a","LibreOffice")
        time.sleep(.6)
    exact = check_final(st)
    if behind in ("cold", "warm"):
        for stage in ("before", "mid", "after"):
            shutil.copyfile(root / (stage+".png"), root / (behind+"-"+stage+".png"))
        if behind == "cold":
            # Keep the very first take cold. Measure its control after release.
            control()
    painted = call("caret-paint", *(root / (k+".png") for k in ["control-start","control-mid","before","mid","after"]))
    counts = []
    if exact and samples:
        counts = [int(call("caret-paint",root/"control-start.png",root/"control-mid.png",
                           root/"before.png",path,root/"after.png")) for path in samples]
        print("action-paint", len(counts), sum(c >= 8 for c in counts), min(counts))
    restored = keyboard == call("current-im")
    print("result", index, way, behind, passed, attempts, front, late["imPhase"], late["imAckCount"],
          late["imMaxMarkedLength"], late["recordingPreviewSamples"], st["imClearConfirmed"],
          st["outcome"], exact, painted, restored)
    expected = 0 if behind in ("hands", "cold", "warm") else (16 if final_action is None else 9)
    checks.append(passed == expected == len(counts) and all(c >= 8 for c in counts)
                  and front and late["imPhase"] == "showing" and late["imAckCount"] > 0
                  and late["imMaxMarkedLength"] > 0 and late["recordingPreviewSamples"] == 0
                  and st["imClearConfirmed"] and st["outcome"] == "pasted" and exact
                  and int(painted) >= 8 and restored)
    if st["cardVisible"]:
        time.sleep(.5)


def panel_shot(label, windows):
    if len(windows) == 1:
        snap(label, ",".join(map(str, windows[0][1:])))


def cards():
    place("other")
    for button, dx in [("copy", 0), ("close", 0), ("copy", 9), ("close", 5)]:
        reset()
        start, proc = begin("tap", 6)
        until(start + 2.6)
        before = d.read_status()
        assert call("behind", 220, 590) == "other"
        call("click-point", 220, 590)
        until(start + 4.6)
        preview = panels()
        panel_shot("click-preview", preview)
        st = end(proc)
        after = panels()
        panel_shot("click-card", after)
        assert st["outcome"] == "refused.focusChanged" and st["cardVisible"] and len(after) == 1
        ident, x, y, w, h = after[0]
        # Replace the refusal copy, so a missed button cannot be mistaken for a successful Copy.
        seed = "PF13 card control"
        call("set-clip", seed)
        call("stroke", x+w-(75 if button == "copy" else 27), y+h-24, dx, "tap", 0)
        time.sleep(.6)
        hidden = not d.read_status()["cardVisible"] and not panels()
        matches = call("synthetic-match", final if button == "copy" else seed) == "1"
        print("card", button, dx, before["imMaxMarkedLength"], preview, after, hidden, matches,
              "focus", call("front", other), "single", len(preview)==1 and preview[0][0]==ident)
        checks.append(hidden and matches and call("front", other) == "1"
                      and len(preview) == 1 and preview[0][0] == ident)
        if not hidden:
            panel_shot("miss-"+button+str(dx), panels())
        sh("open", "-a", "LibreOffice")
        time.sleep(.5)


if "compile" in sys.argv:
    compile_tool()
if "setup" in sys.argv:
    setup()
if "launch" in sys.argv:
    launch()


if "pair" in sys.argv:
    place("writer")
    take(0, "hold", "cold", seconds=6)
    take(1, "tap", "warm", seconds=6)


if "new-document" in sys.argv:
    # Independent geometry check in a fresh editing context. The normal
    # matrix keeps the original document and reports any preview-only row.
    new_doc = root / "fresh.txt"
    new_doc.write_text("")
    sh("open", "-a", "LibreOffice", str(new_doc))
    time.sleep(1.5)
    place("writer")
    control()
    take(0, "tap", "writer")

if "corners" in sys.argv:
    for i, bg in enumerate(["other", "writer", "desktop"], 1):
        place(bg)
        reset()
        control()
        take(i, "tap" if i % 2 else "hold", bg, final_action=i)

if "edges" in sys.argv:
    for corner, bg in enumerate(["desktop","other","writer","writer"]):
        place(bg)
        reset()
        control()
        take(corner, "tap" if corner in (0,2) else "hold", bg, final_action=8+corner)

if "matrix" in sys.argv or "hands" in sys.argv:
    hands = "hands" in sys.argv
    for bg in (["hands"] if hands else ["desktop","other","writer"]):
        place(bg)
        reset()
        if not hands:
            control()
        for k in range(20 if hands else 2):
            take(k, "hold" if k%2 == 0 else "tap", "cold" if hands and k == 0 else bg)


if "cards" in sys.argv:
    cards()

if checks:
    print("passed", sum(checks), "of", len(checks))
    sys.exit(0 if all(checks) else 1)
