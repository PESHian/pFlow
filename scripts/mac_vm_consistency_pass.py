#!/usr/bin/env python3
"""Repeatable macOS VM pass-line driver for real pFlow.app (Debug replay build).

Runs inside the macOS test VM only (never on the owner's desktop). Launches the real
pFlow.app binary with PFLOW_REPLAY_NEXT_AUDIO so only speech recognition is replayed
from fictional audio; every key event, coordinator state, History save, Delivery check,
ClipboardHold put-back, and HUD preview runs through pFlow.app's real path.

No clipboard resets and no added put-back waits occur between takes inside a pass line.
"""

import argparse
import json
import os
import shutil
import subprocess
import sys
import tempfile
import time
import uuid

VMTOOLS_SWIFT = r"""
import AppKit
import ApplicationServices
import Carbon
import Foundation

let args = CommandLine.arguments
guard args.count >= 2 else { exit(2) }
let cmd = args[1]
let sharedSource = CGEventSource(stateID: .hidSystemState)!

func postRightCmd(_ down: Bool) {
    let ev = CGEvent(keyboardEventSource: sharedSource, virtualKey: 54, keyDown: down)!
    ev.type = .flagsChanged
    ev.flags = down ? CGEventFlags(rawValue: CGEventFlags.maskCommand.rawValue | 0x10) : []
    ev.post(tap: .cghidEventTap)
}

func postKey(_ code: CGKeyCode, down: Bool, flags: CGEventFlags = []) {
    let ev = CGEvent(keyboardEventSource: sharedSource, virtualKey: code, keyDown: down)!
    ev.flags = flags
    ev.post(tap: .cghidEventTap)
}

func attr(_ el: AXUIElement, _ name: String) -> CFTypeRef? {
    var v: CFTypeRef?
    return AXUIElementCopyAttributeValue(el, name as CFString, &v) == .success ? v : nil
}

switch cmd {
case "hold-rcmd":
    let ms = UInt32(args[2])!
    postRightCmd(true); usleep(ms * 1000); postRightCmd(false); usleep(30_000)
case "double-tap-rcmd":
    let ms = UInt32(args[2])!
    postRightCmd(true); usleep(60_000); postRightCmd(false)
    usleep(90_000)
    postRightCmd(true); usleep(60_000); postRightCmd(false)
    usleep(ms * 1000)
    postRightCmd(true); usleep(60_000); postRightCmd(false); usleep(30_000)
case "double-tap-start":
    postRightCmd(true); usleep(60_000); postRightCmd(false)
    usleep(90_000)
    postRightCmd(true); usleep(60_000); postRightCmd(false); usleep(30_000)
case "tap-rcmd":
    postRightCmd(true); usleep(60_000); postRightCmd(false); usleep(30_000)
case "key":
    let code = CGKeyCode(UInt16(args[2])!)
    postKey(code, down: true); usleep(40_000); postKey(code, down: false)
case "cmd-key":
    let code = CGKeyCode(UInt16(args[2])!)
    postKey(code, down: true, flags: .maskCommand); usleep(40_000); postKey(code, down: false, flags: .maskCommand)
case "set-clip":
    let pb = NSPasteboard.general; pb.clearContents(); pb.setString(args[2], forType: .string)
case "get-clip":
    print(NSPasteboard.general.string(forType: .string) ?? "")
case "read-ax":
    let bid = args[2]
    if let app = NSRunningApplication.runningApplications(withBundleIdentifier: bid).first {
        let ax = AXUIElementCreateApplication(app.processIdentifier)
        AXUIElementSetMessagingTimeout(ax, 1.0)
        if let f = attr(ax, kAXFocusedUIElementAttribute), CFGetTypeID(f) == AXUIElementGetTypeID(),
           let s = attr(f as! AXUIElement, kAXValueAttribute) as? String, !s.isEmpty {
            print(s, terminator: ""); exit(0)
        }
        if let w = attr(ax, kAXFocusedWindowAttribute), CFGetTypeID(w) == AXUIElementGetTypeID() {
            var q = [w as! AXUIElement], seen = 0
            while !q.isEmpty, seen < 400 {
                let cur = q.removeFirst(); seen += 1
                if attr(cur, kAXRoleAttribute) as? String == kAXTextAreaRole,
                   let s = attr(cur, kAXValueAttribute) as? String, !s.isEmpty {
                    print(s, terminator: ""); exit(0)
                }
                q += (attr(cur, kAXChildrenAttribute) as? [AXUIElement]) ?? []
            }
        }
    }
case "focus-textarea":
    let bid = args[2]
    if let app = NSRunningApplication.runningApplications(withBundleIdentifier: bid).first {
        let ax = AXUIElementCreateApplication(app.processIdentifier)
        AXUIElementSetMessagingTimeout(ax, 1.0)
        AXUIElementSetAttributeValue(ax, "AXEnhancedUserInterface" as CFString, kCFBooleanTrue)
        AXUIElementSetAttributeValue(ax, "AXManualAccessibility" as CFString, kCFBooleanTrue)
        if let w = attr(ax, kAXFocusedWindowAttribute), CFGetTypeID(w) == AXUIElementGetTypeID() {
            var q = [w as! AXUIElement], seen = 0
            while !q.isEmpty, seen < 400 {
                let cur = q.removeFirst(); seen += 1
                if attr(cur, kAXRoleAttribute) as? String == kAXTextAreaRole {
                    AXUIElementSetAttributeValue(cur, kAXFocusedAttribute as CFString, kCFBooleanTrue)
                    var posVal: CFTypeRef?, sizeVal: CFTypeRef?
                    if AXUIElementCopyAttributeValue(cur, kAXPositionAttribute as CFString, &posVal) == .success,
                       AXUIElementCopyAttributeValue(cur, kAXSizeAttribute as CFString, &sizeVal) == .success {
                        var pt = CGPoint.zero, sz = CGSize.zero
                        AXValueGetValue(posVal as! AXValue, .cgPoint, &pt)
                        AXValueGetValue(sizeVal as! AXValue, .cgSize, &sz)
                        let c = CGPoint(x: pt.x + min(40, sz.width / 2), y: pt.y + min(30, sz.height / 2))
                        CGEvent(mouseEventSource: sharedSource, mouseType: .leftMouseDown, mouseCursorPosition: c, mouseButton: .left)!.post(tap: .cghidEventTap)
                        usleep(40_000)
                        CGEvent(mouseEventSource: sharedSource, mouseType: .leftMouseUp, mouseCursorPosition: c, mouseButton: .left)!.post(tap: .cghidEventTap)
                    }
                    print("FOCUSED_TEXTAREA"); exit(0)
                }
                q += (attr(cur, kAXChildrenAttribute) as? [AXUIElement]) ?? []
            }
        }
    }
default:
    exit(2)
}
"""

WEB_HTML = """<!doctype html>
<html><body style="margin:20px">
<textarea id="ta" rows="20" cols="80" autofocus style="font-size:14px"></textarea>
<input id="pw" type="password" value="" style="display:block;margin-top:12px" />
<script>window.addEventListener('load', () => document.getElementById('ta').focus());</script>
</body></html>
"""


def sh(*args, check=True):
    return subprocess.run(list(args), capture_output=True, text=True, check=check)


def build_fixtures(work_dir):
    audio_dir = os.path.join(work_dir, "audio")
    os.makedirs(audio_dir, exist_ok=True)
    long_text = ('Measured values stayed within "5%" and "$12" across every station. ' * 20).strip()
    takes = [
        ("t01.aiff", "Harbor lights glow at dusk.", ["Harbor", "Harbor lights", "Harbor lights glow at dusk."], 40),
        ("t02.aiff", "Boats rest near the pier.", ["Boats", "Boats rest", "Boats rest near the pier."], 40),
        ("t03.aiff", "Morning fog clears slowly.", ["Morning", "Morning fog", "Morning fog clears slowly."], 40),
        ("t04.aiff", "Two gulls circle the dock.", ["Two", "Two gulls", "Two gulls circle the dock."], 40),
        ("t05.aiff", "Tide water rises steadily.", ["Tide", "Tide water", "Tide water rises steadily."], 40),
        ("t06.aiff", "Lanterns blink along the wall.", ["Lanterns", "Lanterns blink"], 40),
        ("t07.aiff", "Wind shifts toward the bay.", ["Wind", "Wind shifts"], 40),
        ("t08.aiff", "Bells ring across the channel.", ["Bells", "Bells ring"], 40),
        ("t09.aiff", long_text, ["Measured values", "Measured values stayed"], 40),
        ("t10.aiff", "Paragraph one finishes here.\n\nParagraph two starts cleanly.", ["Paragraph one", "Paragraph two"], 40),
        ("t11.aiff", "Quick overlap first.", ["Quick overlap"], 40),
        ("t12.aiff", "Quick overlap second.", ["Quick overlap second."], 40),
        ("t13.aiff", "Refused inside wait.", ["Refused"], 40),
        ("c1.aiff", "Cancel wait first.", ["Cancel wait first."], 40),
        ("c2.aiff", "Cancel wait second.", ["Cancel wait second."], 700),
        ("c3.aiff", "Cancel wait third.", ["Cancel wait third."], 40),
    ]
    base_aiff = os.path.join(audio_dir, "base.aiff")
    sh("say", "-o", base_aiff, "Harbor lights glow at dusk.")
    streams, streams_fast = {}, {}
    for fname, final_text, partials, finish_ms in takes:
        dst = os.path.join(audio_dir, fname)
        if not os.path.exists(dst):
            os.link(base_aiff, dst)
        posts = [{"ms": 150 + i * 180, "text": p} for i, p in enumerate(partials)]
        streams[fname] = {"posts": posts, "final": final_text, "finishMs": finish_ms}
        streams_fast[fname] = {"posts": posts, "final": final_text, "finishMs": min(finish_ms, 20)}
    with open(os.path.join(audio_dir, "streams.json"), "w") as f:
        json.dump(streams, f)
    with open(os.path.join(audio_dir, "streams-fast.json"), "w") as f:
        json.dump(streams_fast, f)
    return audio_dir, streams


class Driver:
    def __init__(self, work_dir, vmtools, audio_dir, streams):
        self.work_dir = work_dir
        self.vmtools = vmtools
        self.audio_dir = audio_dir
        self.streams = streams
        self.status_file = os.path.join(work_dir, "status.json")
        self.next_file = os.path.join(work_dir, "next.txt")
        self.live_file = os.path.join(work_dir, "live.txt")
        self.copy_file = os.path.join(work_dir, "copy.txt")
        self.cancel_file = os.path.join(work_dir, "cancel.flag")

    def read_status(self):
        for _ in range(15):
            try:
                with open(self.status_file) as f:
                    return json.load(f)
            except Exception:
                time.sleep(0.03)
        raise RuntimeError("status.json unreadable")

    def wait_state(self, target, timeout=10.0):
        t0 = time.time()
        while time.time() - t0 < timeout:
            st = self.read_status()
            if st.get("state") == target:
                return st
            time.sleep(0.04)
        raise RuntimeError(f"timeout waiting for state={target}: {self.read_status()}")

    def wait_putback(self, timeout=4.5):
        t0 = time.time()
        while time.time() - t0 < timeout:
            if not self.read_status().get("clipboardHoldPending", False):
                break
            time.sleep(0.1)
        time.sleep(0.25)

    def prep(self, fname, live=False, copy=False):
        with open(self.live_file, "w") as f:
            f.write("type" if live else "off")
        with open(self.copy_file, "w") as f:
            f.write("1" if copy else "0")
        with open(self.next_file, "w") as f:
            f.write(os.path.join(self.audio_dir, fname))
        time.sleep(0.06)

    def do_take(self, fname, way, live, hold_ms=560):
        self.prep(fname, live=live, copy=False)
        sh(self.vmtools, "double-tap-rcmd" if way == "double_tap" else "hold-rcmd", str(hold_ms))
        time.sleep(0.42)
        return self.wait_state("idle")

    def run_pass_line(self, app_name, setup_fn, read_text_fn, cleanup_fn):
        sh("osascript", "-e", 'tell application "Terminal" to launch', check=False)
        setup_fn()
        marker = f"PriorCopy-{app_name}-{uuid.uuid4().hex[:8]}"
        sh(self.vmtools, "set-clip", marker)
        time.sleep(0.1)

        plan = [
            ("t01.aiff", "hold", True), ("t02.aiff", "double_tap", True), ("t03.aiff", "hold", True),
            ("t04.aiff", "double_tap", True), ("t05.aiff", "hold", True), ("t06.aiff", "double_tap", False),
            ("t07.aiff", "hold", False), ("t08.aiff", "double_tap", False), ("t09.aiff", "hold", False),
            ("t10.aiff", "double_tap", False),
        ]
        h0 = self.read_status()["historyCount"]
        outcomes, spacing_logs = [], []
        preview_moved, preview_seen, cards = False, 0, 0
        for fname, way, live in plan:
            st = self.do_take(fname, way, live, hold_ms=560)
            outcomes.append(st["outcome"])
            if st.get("previewMoved"):
                preview_moved = True
            if live and st.get("previewSamples", 0) > 0:
                preview_seen += 1
            if st.get("cardVisible"):
                cards += 1
            spacing_logs.append(st.get("spacingLog", ""))

        # Two takes inside 2 s (chained hold), followed inside 2 s by a refused take (Terminal).
        st11 = self.do_take("t11.aiff", "hold", False, hold_ms=480)
        pending_before_12 = st11.get("clipboardHoldPending", False)
        st12 = self.do_take("t12.aiff", "hold", False, hold_ms=480)
        pending_before_refusal = st12.get("clipboardHoldPending", False)

        sh("osascript", "-e", 'tell application "Terminal" to activate')
        time.sleep(0.12)
        st13 = self.do_take("t13.aiff", "hold", False, hold_ms=450)

        self.wait_putback()
        clip_after = sh(self.vmtools, "get-clip").stdout.strip()
        h1 = self.read_status()["historyCount"]

        actual = read_text_fn()
        expected_parts = [self.streams[f]["final"] for f, _, _ in plan] + [
            self.streams["t11.aiff"]["final"],
            self.streams["t12.aiff"]["final"],
        ]
        counts = [actual.count(p) for p in expected_parts]
        summary = {
            "app": app_name,
            "all_10_pasted": all(o == "pasted" for o in outcomes),
            "overlap_pasted": [st11["outcome"], st12["outcome"]],
            "pending_before_12": pending_before_12,
            "pending_before_refusal": pending_before_refusal,
            "refused_within_2s": st13["outcome"],
            "refused_card": st13["cardVisible"],
            "original_clip_restored": (clip_after == marker),
            "history_delta": h1 - h0,
            "actual_len": len(actual.strip()),
            "counts_all_one": all(c == 1 for c in counts),
            "no_double_space": "  " not in actual,
            "preview_seen_on_live": preview_seen,
            "preview_moved": preview_moved,
            "cards_on_pass_line": cards,
            "word_free_logs": all(l.startswith("spacing:") and "Harbor" not in l and "Measured" not in l for l in spacing_logs),
        }
        print(f"APP_RESULT[{app_name}]:", json.dumps(summary))
        cleanup_fn()
        return summary

    def run_cancel_inside_wait_chrome(self, port):
        chr_dir = os.path.join(self.work_dir, "chr-cancel-data")
        shutil.rmtree(chr_dir, ignore_errors=True)
        subprocess.Popen([
            "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome",
            f"--user-data-dir={chr_dir}", "--no-first-run", "--no-default-browser-check",
            f"http://127.0.0.1:{port}/ce.html",
        ], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        time.sleep(3.5)
        sh("osascript", "-e", 'tell application "Google Chrome" to activate')
        time.sleep(0.6)
        sh(self.vmtools, "focus-textarea", "com.google.Chrome", check=False)
        time.sleep(0.3)

        marker = f"PriorCopy-CancelInWait-{uuid.uuid4().hex[:8]}"
        sh(self.vmtools, "set-clip", marker)
        time.sleep(0.1)

        # 1. Take 1 pastes into Chrome contenteditable (unreadable AXValue -> full 2.0 s Step A hold stays pending).
        st1 = self.do_take("c1.aiff", "hold", False, hold_ms=480)
        pending_after_1 = st1.get("clipboardHoldPending", False)

        # 2. Immediately inside the 2.0 s put-back wait, start Take 2 and cancel while recognizing/delivering.
        self.prep("c2.aiff", live=False, copy=False)
        sh(self.vmtools, "double-tap-start")
        time.sleep(0.25)
        sh(self.vmtools, "tap-rcmd")
        time.sleep(0.38)
        pending_at_cancel = self.read_status().get("clipboardHoldPending", False)
        with open(self.cancel_file, "w") as f:
            f.write("1")
        time.sleep(0.25)
        st2 = self.wait_state("idle")

        # 3. Wait for take 1's put-back -> original copy MUST return.
        self.wait_putback()
        clip_after_cancel = sh(self.vmtools, "get-clip").stdout.strip()

        # 4. Next take pastes normally and restores the original copy.
        st3 = self.do_take("c3.aiff", "hold", False, hold_ms=480)
        self.wait_putback()
        clip_after_next = sh(self.vmtools, "get-clip").stdout.strip()

        # Read landed contenteditable text via Cmd+A Cmd+C AFTER clipboard restore checks.
        sh("osascript", "-e", 'tell application "Google Chrome" to activate')
        time.sleep(0.25)
        sh(self.vmtools, "cmd-key", "0")
        time.sleep(0.2)
        sh(self.vmtools, "cmd-key", "8")
        time.sleep(0.25)
        text = sh(self.vmtools, "get-clip").stdout
        sh("pkill", "-9", "-f", "Google Chrome", check=False)

        summary = {
            "take1_outcome": st1["outcome"],
            "pending_after_1": pending_after_1,
            "pending_at_cancel": pending_at_cancel,
            "cancel_card_visible": st2["cardVisible"],
            "clip_back_after_cancel": (clip_after_cancel == marker),
            "next_take_outcome": st3["outcome"],
            "clip_back_after_next": (clip_after_next == marker),
            "take1_count": text.count("Cancel wait first."),
            "cancelled_take_count": text.count("Cancel wait second."),
            "next_take_count": text.count("Cancel wait third."),
        }
        print("CANCEL_IN_WAIT_RESULT:", json.dumps(summary))
        return summary


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--app-bin", required=True, help="Path to Debug pFlow.app/Contents/MacOS/pFlow")
    parser.add_argument("--apps", default="TextEdit,Safari", help="Comma-separated apps: TextEdit,Safari,Chrome,LibreOffice,VSCode,Notes")
    parser.add_argument("--port", type=int, default=18791)
    args = parser.parse_args()

    work_dir = tempfile.mkdtemp(prefix="pf13-mac-pass-")
    pflow_proc = None
    http_proc = None
    try:
        swift_src = os.path.join(work_dir, "vmtools.swift")
        vmtools = os.path.join(work_dir, "vmtools")
        with open(swift_src, "w") as f:
            f.write(VMTOOLS_SWIFT)
        sh("swiftc", "-O", swift_src, "-o", vmtools)
        with open(os.path.join(work_dir, "web.html"), "w") as f:
            f.write(WEB_HTML)
        with open(os.path.join(work_dir, "ce.html"), "w") as f:
            f.write('<!doctype html><html><body style="margin:20px"><div id="ce" role="textbox" aria-multiline="true" contenteditable="true" style="min-height:200px;border:1px solid #888;padding:8px"></div><script>window.addEventListener("load",()=>document.getElementById("ce").focus());</script></body></html>')
        audio_dir, streams = build_fixtures(work_dir)

        sh("defaults", "write", "com.pesh.Yap.debug", "transcriptionEngine", "-string", "apple")
        sh("defaults", "write", "com.pesh.Yap.debug", "cleanupEnabled", "-bool", "false")
        sh("defaults", "write", "com.pesh.Yap.debug", "soundsEnabled", "-bool", "false")
        sh("defaults", "write", "com.pesh.Yap.debug", "copyDictationToClipboard", "-bool", "false")
        sh("defaults", "write", "com.pesh.Yap.debug", "liveTextMode", "-string", "type")
        sh("defaults", "write", "com.pesh.Yap.debug", "pflow.loginAttempted", "-bool", "true")

        driver = Driver(work_dir, vmtools, audio_dir, streams)
        env = os.environ.copy()
        env["PFLOW_REPLAY_NEXT_AUDIO"] = driver.next_file
        env["PFLOW_VM_STATUS_FILE"] = driver.status_file
        env["PFLOW_VM_LIVE_MODE_FILE"] = driver.live_file
        env["PFLOW_VM_COPY_MODE_FILE"] = driver.copy_file
        env["PFLOW_VM_CANCEL_FILE"] = driver.cancel_file

        sh("pkill", "-9", "-x", "pFlow", check=False)
        time.sleep(0.5)
        pflow_proc = subprocess.Popen([args.app_bin], env=env, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        for _ in range(40):
            if os.path.exists(driver.status_file) and os.path.getsize(driver.status_file) > 0:
                break
            time.sleep(0.2)

        http_proc = subprocess.Popen(
            [sys.executable, "-m", "http.server", str(args.port), "--bind", "127.0.0.1", "--directory", work_dir],
            stdout=subprocess.DEVNULL,
            stderr=subprocess.DEVNULL,
        )
        time.sleep(0.4)

        te_doc = os.path.join(work_dir, "te-pass.txt")
        def te_setup():
            with open(te_doc, "w") as f:
                f.write("")
            sh("open", "-a", "TextEdit", te_doc); time.sleep(1.5)
            sh("osascript", "-e", 'tell application "TextEdit" to activate'); time.sleep(0.4)
        def te_read():
            sh("osascript", "-e", 'tell application "TextEdit" to activate'); time.sleep(0.25)
            sh(vmtools, "cmd-key", "1"); time.sleep(0.6)
            return open(te_doc).read()
        def te_clean():
            sh("pkill", "-9", "-x", "TextEdit", check=False); time.sleep(0.4)

        def saf_setup():
            sh("open", "-a", "Safari", f"http://127.0.0.1:{args.port}/web.html"); time.sleep(2.5)
            sh("osascript", "-e", 'tell application "Safari" to activate'); time.sleep(0.7)
            sh(vmtools, "focus-textarea", "com.apple.Safari", check=False); time.sleep(0.4)
        def saf_read():
            sh("osascript", "-e", 'tell application "Safari" to activate'); time.sleep(0.3)
            return sh(vmtools, "read-ax", "com.apple.Safari").stdout
        def saf_clean():
            sh("pkill", "-9", "-x", "Safari", check=False); time.sleep(0.4)

        chr_dir = os.path.join(work_dir, "chr-data")
        def chr_setup():
            shutil.rmtree(chr_dir, ignore_errors=True)
            subprocess.Popen(["/Applications/Google Chrome.app/Contents/MacOS/Google Chrome",
                              f"--user-data-dir={chr_dir}", "--no-first-run", "--no-default-browser-check",
                              f"http://127.0.0.1:{args.port}/web.html"], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
            time.sleep(3.5)
            sh("osascript", "-e", 'tell application "Google Chrome" to activate'); time.sleep(0.7)
            sh(vmtools, "focus-textarea", "com.google.Chrome", check=False); time.sleep(0.4)
        def chr_read():
            sh("osascript", "-e", 'tell application "Google Chrome" to activate'); time.sleep(0.3)
            return sh(vmtools, "read-ax", "com.google.Chrome").stdout
        def chr_clean():
            sh("pkill", "-9", "-f", "Google Chrome", check=False); time.sleep(0.4)

        registry = {
            "TextEdit": (te_setup, te_read, te_clean),
            "Safari": (saf_setup, saf_read, saf_clean),
            "Chrome": (chr_setup, chr_read, chr_clean),
        }

        all_ok = True
        for name in [a.strip() for a in args.apps.split(",") if a.strip()]:
            s, r, c = registry[name]
            res = driver.run_pass_line(name, s, r, c)
            if not (res["all_10_pasted"] and res["counts_all_one"] and res["no_double_space"]
                    and res["original_clip_restored"] and res["cards_on_pass_line"] == 0
                    and not res["preview_moved"] and res["word_free_logs"]):
                all_ok = False

        c_res = driver.run_cancel_inside_wait_chrome(args.port)
        if not (c_res["take1_outcome"] == "pasted" and c_res["pending_after_1"]
                and c_res["pending_at_cancel"] and c_res["clip_back_after_cancel"]
                and c_res["next_take_outcome"] == "pasted" and c_res["clip_back_after_next"]
                and c_res["take1_count"] == 1 and c_res["cancelled_take_count"] == 0
                and c_res["next_take_count"] == 1 and not c_res["cancel_card_visible"]):
            all_ok = False

        sys.exit(0 if all_ok else 1)
    finally:
        if http_proc:
            http_proc.terminate()
        if pflow_proc:
            pflow_proc.terminate()
        sh("pkill", "-9", "-x", "Terminal", check=False)
        shutil.rmtree(work_dir, ignore_errors=True)


if __name__ == "__main__":
    main()
