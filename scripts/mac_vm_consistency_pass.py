#!/usr/bin/env python3
"""Repeatable macOS VM pass-line driver for real pFlow.app (Debug replay build).

Refuses to run unless executing inside a macOS virtual machine (kern.hv_vmm_present == 1
and hw.model starts with VirtualMac). Drives pFlow.app's real take path using real CGEvent
key presses, with zero clipboard resets and zero added put-back waits between takes.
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

DEBUG_DOMAIN = "com.pesh.pflow.debug"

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
func postShift(_ down: Bool) {
    let ev = CGEvent(keyboardEventSource: sharedSource, virtualKey: 56, keyDown: down)!
    ev.type = .flagsChanged
    ev.flags = down ? CGEventFlags(rawValue: CGEventFlags.maskShift.rawValue | 0x02) : []
    ev.post(tap: .cghidEventTap)
}
func postKey(_ code: CGKeyCode, down: Bool, flags: CGEventFlags = []) {
    let ev = CGEvent(keyboardEventSource: sharedSource, virtualKey: code, keyDown: down)!
    ev.flags = flags; ev.post(tap: .cghidEventTap)
}
func attr(_ el: AXUIElement, _ name: String) -> CFTypeRef? {
    var v: CFTypeRef?; return AXUIElementCopyAttributeValue(el, name as CFString, &v) == .success ? v : nil
}

switch cmd {
case "hold-rcmd":
    postRightCmd(true); usleep(UInt32(args[2])! * 1000); postRightCmd(false); usleep(30_000)
case "hold-rcmd-with-esc":
    let half = UInt32(args[2])! * 500
    postRightCmd(true); usleep(half)
    postKey(53, down: true); usleep(35_000); postKey(53, down: false)
    usleep(half); postRightCmd(false); usleep(30_000)
case "double-tap-rcmd":
    postRightCmd(true); usleep(60_000); postRightCmd(false); usleep(90_000)
    postRightCmd(true); usleep(60_000); postRightCmd(false); usleep(UInt32(args[2])! * 1000)
    postRightCmd(true); usleep(60_000); postRightCmd(false); usleep(30_000)
case "double-tap-start":
    postRightCmd(true); usleep(60_000); postRightCmd(false); usleep(90_000)
    postRightCmd(true); usleep(60_000); postRightCmd(false); usleep(30_000)
case "tap-rcmd":
    postRightCmd(true); usleep(60_000); postRightCmd(false); usleep(30_000)
case "hold-rcmd-then-shift":
    postRightCmd(true); usleep(UInt32(args[2])! * 1000)
    let up = CGEvent(keyboardEventSource: sharedSource, virtualKey: 54, keyDown: false)!
    up.type = .flagsChanged; up.flags = .maskShift; up.post(tap: .cghidEventTap)
    postShift(true); usleep(UInt32(args[3])! * 1000); postShift(false); usleep(30_000)
case "hold-rcmd-then-mouse":
    let loc = CGPoint(x: 400, y: 400)
    postRightCmd(true); usleep(UInt32(args[2])! * 1000)
    CGEvent(mouseEventSource: sharedSource, mouseType: .leftMouseDown, mouseCursorPosition: loc, mouseButton: .left)!.post(tap: .cghidEventTap)
    usleep(30_000); postRightCmd(false); usleep(UInt32(args[3])! * 1000)
    CGEvent(mouseEventSource: sharedSource, mouseType: .leftMouseUp, mouseCursorPosition: loc, mouseButton: .left)!.post(tap: .cghidEventTap)
    usleep(30_000)
case "key":
    let c = CGKeyCode(UInt16(args[2])!); postKey(c, down: true); usleep(40_000); postKey(c, down: false)
case "cmd-key":
    let c = CGKeyCode(UInt16(args[2])!); postKey(c, down: true, flags: .maskCommand); usleep(40_000); postKey(c, down: false, flags: .maskCommand)
case "set-clip":
    let pb = NSPasteboard.general; pb.clearContents(); pb.setString(args[2], forType: .string)
case "get-clip":
    print(NSPasteboard.general.string(forType: .string) ?? "")
case "read-ax":
    if let app = NSRunningApplication.runningApplications(withBundleIdentifier: args[2]).first {
        let ax = AXUIElementCreateApplication(app.processIdentifier); AXUIElementSetMessagingTimeout(ax, 1.0)
        if let f = attr(ax, kAXFocusedUIElementAttribute), CFGetTypeID(f) == AXUIElementGetTypeID(),
           let s = attr(f as! AXUIElement, kAXValueAttribute) as? String, !s.isEmpty { print(s, terminator: ""); exit(0) }
        if let w = attr(ax, kAXFocusedWindowAttribute), CFGetTypeID(w) == AXUIElementGetTypeID() {
            var q = [w as! AXUIElement], seen = 0
            while !q.isEmpty, seen < 400 {
                let cur = q.removeFirst(); seen += 1
                if attr(cur, kAXRoleAttribute) as? String == kAXTextAreaRole,
                   let s = attr(cur, kAXValueAttribute) as? String, !s.isEmpty { print(s, terminator: ""); exit(0) }
                q += (attr(cur, kAXChildrenAttribute) as? [AXUIElement]) ?? []
            }
        }
    }
case "focus-textarea":
    if let app = NSRunningApplication.runningApplications(withBundleIdentifier: args[2]).first {
        let ax = AXUIElementCreateApplication(app.processIdentifier); AXUIElementSetMessagingTimeout(ax, 1.0)
        AXUIElementSetAttributeValue(ax, "AXEnhancedUserInterface" as CFString, kCFBooleanTrue)
        AXUIElementSetAttributeValue(ax, "AXManualAccessibility" as CFString, kCFBooleanTrue)
        if let w = attr(ax, kAXFocusedWindowAttribute), CFGetTypeID(w) == AXUIElementGetTypeID() {
            var q = [w as! AXUIElement], seen = 0
            while !q.isEmpty, seen < 400 {
                let cur = q.removeFirst(); seen += 1
                if attr(cur, kAXRoleAttribute) as? String == kAXTextAreaRole {
                    AXUIElementSetAttributeValue(cur, kAXFocusedAttribute as CFString, kCFBooleanTrue)
                    var pv: CFTypeRef?, sv: CFTypeRef?
                    if AXUIElementCopyAttributeValue(cur, kAXPositionAttribute as CFString, &pv) == .success,
                       AXUIElementCopyAttributeValue(cur, kAXSizeAttribute as CFString, &sv) == .success {
                        var pt = CGPoint.zero, sz = CGSize.zero
                        AXValueGetValue(pv as! AXValue, .cgPoint, &pt); AXValueGetValue(sv as! AXValue, .cgSize, &sz)
                        let c = CGPoint(x: pt.x + min(40, sz.width / 2), y: pt.y + min(30, sz.height / 2))
                        CGEvent(mouseEventSource: sharedSource, mouseType: .leftMouseDown, mouseCursorPosition: c, mouseButton: .left)!.post(tap: .cghidEventTap)
                        usleep(40_000)
                        CGEvent(mouseEventSource: sharedSource, mouseType: .leftMouseUp, mouseCursorPosition: c, mouseButton: .left)!.post(tap: .cghidEventTap)
                    }
                    exit(0)
                }
                q += (attr(cur, kAXChildrenAttribute) as? [AXUIElement]) ?? []
            }
        }
    }
case "broken-clip":
    class EmptyProvider: NSObject, NSPasteboardItemDataProvider {
        func pasteboard(_ p: NSPasteboard?, item: NSPasteboardItem, provideDataForType t: NSPasteboard.PasteboardType) {}
    }
    let app = NSApplication.shared; app.setActivationPolicy(.prohibited)
    let pb = NSPasteboard.general; pb.clearContents()
    let item = NSPasteboardItem(); let prov = EmptyProvider()
    item.setDataProvider(prov, forTypes: [.string]); pb.writeObjects([item])
    print("READY"); fflush(stdout); RunLoop.main.run(until: Date().addingTimeInterval(15))
case "open-menu":
    let ax = AXUIElementCreateApplication(pid_t(Int32(args[2])!))
    if let bar = attr(ax, kAXMenuBarAttribute), CFGetTypeID(bar) == AXUIElementGetTypeID(),
       let items = attr(bar as! AXUIElement, kAXChildrenAttribute) as? [AXUIElement], items.count > 2 {
        AXUIElementPerformAction(items[2], kAXPressAction as CFString)
    }
case "select-im":
    let target = args[2]
    let filter = [kTISPropertyInputSourceID: target] as CFDictionary
    if let list = TISCreateInputSourceList(filter, true)?.takeRetainedValue() as? [TISInputSource], let s = list.first {
        TISEnableInputSource(s); TISSelectInputSource(s)
        for _ in 0..<20 {
            if let cur = TISCopyCurrentKeyboardInputSource()?.takeRetainedValue(),
               let raw = TISGetInputSourceProperty(cur, kTISPropertyInputSourceID),
               (Unmanaged<CFString>.fromOpaque(raw).takeUnretainedValue() as String) == target { break }
            TISSelectInputSource(s); usleep(100_000)
        }
    }
case "disable-im":
    let filter = [kTISPropertyInputSourceID: args[2]] as CFDictionary
    if let list = TISCreateInputSourceList(filter, true)?.takeRetainedValue() as? [TISInputSource] {
        for s in list { TISDisableInputSource(s) }
    }
default: exit(2)
}
"""

RO_PROBE_SWIFT = r"""
import AppKit
class D: NSObject, NSApplicationDelegate {
    var w: NSWindow!
    func applicationDidFinishLaunching(_ n: Notification) {
        w = NSWindow(contentRect: NSRect(x: 200, y: 200, width: 420, height: 140),
                     styleMask: [.titled, .closable], backing: .buffered, defer: false)
        let tv = NSTextView(frame: NSRect(x: 10, y: 10, width: 400, height: 120))
        tv.string = "Read-only native box."; tv.isEditable = false; tv.isSelectable = true
        w.contentView?.addSubview(tv); w.makeKeyAndOrderFront(nil); w.makeFirstResponder(tv)
        NSApp.activate(ignoringOtherApps: true)
    }
}
let app = NSApplication.shared; app.setActivationPolicy(.regular); let d = D(); app.delegate = d; app.run()
"""

WEB_HTML = '<!doctype html><html><body style="margin:20px"><textarea id="ta" rows="20" cols="80" autofocus></textarea><input id="pw" type="password" style="display:block;margin-top:12px"/><script>window.addEventListener("load",()=>document.getElementById("ta").focus());</script></body></html>'
CE_HTML = '<!doctype html><html><body style="margin:20px"><div id="ce" tabindex="0" style="min-height:200px;border:1px solid #888;padding:8px;white-space:pre-wrap"></div><script>const ce=document.getElementById("ce");window.addEventListener("load",()=>ce.focus());ce.addEventListener("paste",e=>{e.preventDefault();ce.textContent+=(e.clipboardData||window.clipboardData).getData("text");});</script></body></html>'


def sh(*args, check=True):
    return subprocess.run(list(args), capture_output=True, text=True, check=check)


def require_macos_vm():
    """Refuse to run outside a macOS virtual machine (never touch a physical Mac)."""
    if sys.platform != "darwin":
        sys.exit("Refusing to run: macOS virtual machine required.")
    vmm = sh("sysctl", "-n", "kern.hv_vmm_present", check=False).stdout.strip()
    model = sh("sysctl", "-n", "hw.model", check=False).stdout.strip()
    if vmm != "1" or not model.startswith("VirtualMac"):
        sys.exit(f"Refusing to run outside a macOS VM (kern.hv_vmm_present={vmm!r}, hw.model={model!r}).")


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
        ("c1.aiff", "Cancel wait first.\nSecond line.", ["Cancel wait first."], 40),
        ("c2.aiff", "Cancel wait second.", ["Cancel wait second."], 700),
        ("c3.aiff", "Cancel wait third.", ["Cancel wait third."], 40),
    ]
    base_aiff = os.path.join(audio_dir, "base.aiff")
    sh("say", "-o", base_aiff, "Harbor lights glow at dusk.")
    streams = {}
    for fname, final_text, partials, finish_ms in takes:
        dst = os.path.join(audio_dir, fname)
        if not os.path.exists(dst):
            os.link(base_aiff, dst)
        posts = [{"ms": 150 + i * 180, "text": p} for i, p in enumerate(partials)]
        streams[fname] = {"posts": posts, "final": final_text, "finishMs": finish_ms}
    with open(os.path.join(audio_dir, "streams.json"), "w") as f:
        json.dump(streams, f)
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
        self.prep(fname, live=live)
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
            preview_moved = preview_moved or bool(st.get("previewMoved"))
            if live and st.get("previewSamples", 0) > 0:
                preview_seen += 1
            if st.get("cardVisible"):
                cards += 1
            spacing_logs.append(st.get("spacingLog", ""))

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
            self.streams["t11.aiff"]["final"], self.streams["t12.aiff"]["final"],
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

    def run_inside_wait_checks(self, port):
        """Chrome contenteditable (unreadable AXValue -> full 2 s hold): verifies chained hold,
        refusal inside the wait, and Cancel inside the wait all truly execute while hold is pending."""
        chr_dir = os.path.join(self.work_dir, "chr-wait-data")
        shutil.rmtree(chr_dir, ignore_errors=True)
        sh("osascript", "-e", 'tell application "Terminal" to launch', check=False)
        subprocess.Popen([
            "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome",
            f"--user-data-dir={chr_dir}", "--no-first-run", "--no-default-browser-check",
            f"http://127.0.0.1:{port}/ce.html",
        ], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        time.sleep(3.5)
        sh("osascript", "-e", 'tell application "Google Chrome" to activate'); time.sleep(0.6)
        sh(self.vmtools, "focus-textarea", "com.google.Chrome", check=False); time.sleep(0.3)

        # Part A: chained hold + refusal inside the active 2 s wait.
        m1 = f"PriorCopy-WaitRefusal-{uuid.uuid4().hex[:8]}"
        sh(self.vmtools, "set-clip", m1); time.sleep(0.1)
        st1 = self.do_take("t11.aiff", "hold", False, hold_ms=480)
        pending_before_12 = st1.get("clipboardHoldPending", False)
        st2 = self.do_take("t12.aiff", "hold", False, hold_ms=480)
        pending_before_refusal = st2.get("clipboardHoldPending", False)
        sh("osascript", "-e", 'tell application "Terminal" to activate'); time.sleep(0.12)
        st3 = self.do_take("t13.aiff", "hold", False, hold_ms=450)
        self.wait_putback()
        clip_after_refusal = sh(self.vmtools, "get-clip").stdout.strip()

        # Part B: Cancel inside the active hold (unreadable canvas-style editor -> full 3 s hold).
        sh("osascript", "-e", 'tell application "Google Chrome" to activate'); time.sleep(0.3)
        sh(self.vmtools, "cmd-key", "15"); time.sleep(0.8)  # Cmd+R reload clean box
        m2 = f"PriorCopy-CancelInWait-{uuid.uuid4().hex[:8]}"
        sh(self.vmtools, "set-clip", m2); time.sleep(0.1)
        c1 = self.do_take("c1.aiff", "hold", False, hold_ms=420)
        pending_after_1 = c1.get("clipboardHoldPending", False)
        self.prep("c2.aiff", live=False)
        sh(self.vmtools, "double-tap-start"); time.sleep(0.15); sh(self.vmtools, "tap-rcmd")
        time.sleep(0.35)
        pending_at_cancel = self.read_status().get("clipboardHoldPending", False)
        with open(self.cancel_file, "w") as f:
            f.write("1")
        time.sleep(0.25)
        c2 = self.wait_state("idle")
        self.wait_putback()
        clip_after_cancel = sh(self.vmtools, "get-clip").stdout.strip()
        c3 = self.do_take("c3.aiff", "hold", False, hold_ms=480)
        self.wait_putback()
        clip_after_next = sh(self.vmtools, "get-clip").stdout.strip()

        sh("osascript", "-e", 'tell application "Google Chrome" to activate'); time.sleep(0.25)
        sh(self.vmtools, "cmd-key", "0"); time.sleep(0.2); sh(self.vmtools, "cmd-key", "8"); time.sleep(0.25)
        text = sh(self.vmtools, "get-clip").stdout
        sh("pkill", "-9", "-f", "Google Chrome", check=False); time.sleep(0.4)

        res = {
            "overlap_pasted": [st1["outcome"], st2["outcome"]],
            "pending_before_12": pending_before_12,
            "pending_before_refusal": pending_before_refusal,
            "refused_within_2s": st3["outcome"],
            "refused_card": st3["cardVisible"],
            "clip_back_after_refusal": (clip_after_refusal == m1),
            "take1_outcome": c1["outcome"],
            "pending_after_1": pending_after_1,
            "pending_at_cancel": pending_at_cancel,
            "cancel_card_visible": c2["cardVisible"],
            "clip_back_after_cancel": (clip_after_cancel == m2),
            "next_take_outcome": c3["outcome"],
            "clip_back_after_next": (clip_after_next == m2),
            "take1_count": text.count("Cancel wait first."),
            "cancelled_take_count": text.count("Cancel wait second."),
            "next_take_count": text.count("Cancel wait third."),
        }
        print("INSIDE_WAIT_RESULT:", json.dumps(res))
        return res

    def run_all_refusals(self, port):
        """Drives all 7 paste-time refusals plus Esc-while-held and mouse-held checks."""
        te_doc = os.path.join(self.work_dir, "te-ref.txt")
        with open(te_doc, "w") as f:
            f.write("")
        sh("open", "-a", "TextEdit", te_doc); time.sleep(1.5)
        te_pid = sh("pgrep", "-x", "TextEdit").stdout.strip().splitlines()[0]
        checks = {}

        # Esc while held & mouse held after release both paste cleanly.
        for key, tool_args in [("esc_while_held", ["hold-rcmd-with-esc", "650"]), ("mouse_held", ["hold-rcmd-then-mouse", "550", "900"])]:
            sh("osascript", "-e", 'tell application "TextEdit" to activate'); time.sleep(0.4)
            m = f"Prior-{key}-{uuid.uuid4().hex[:6]}"; sh(self.vmtools, "set-clip", m); time.sleep(0.1)
            self.prep("t01.aiff"); sh(self.vmtools, *tool_args); time.sleep(0.45)
            st = self.wait_state("idle"); self.wait_putback()
            checks[key] = (st["outcome"] == "pasted" and sh(self.vmtools, "get-clip").stdout.strip() == m)

        # 1. Password at paste time (Chrome same window: textarea -> Tab -> password)
        chr_dir = os.path.join(self.work_dir, "chr-r1")
        subprocess.Popen(["/Applications/Google Chrome.app/Contents/MacOS/Google Chrome",
                          f"--user-data-dir={chr_dir}", "--no-first-run", "--no-default-browser-check",
                          f"http://127.0.0.1:{port}/web.html"], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        time.sleep(3.5); sh("osascript", "-e", 'tell application "Google Chrome" to activate'); time.sleep(0.6)
        sh(self.vmtools, "focus-textarea", "com.google.Chrome", check=False); time.sleep(0.3)
        m = f"Prior-R1-{uuid.uuid4().hex[:6]}"; sh(self.vmtools, "set-clip", m); time.sleep(0.1)
        self.prep("t03.aiff"); sh(self.vmtools, "double-tap-start"); time.sleep(0.4)
        sh(self.vmtools, "key", "48"); time.sleep(0.3); sh(self.vmtools, "tap-rcmd"); time.sleep(0.5)
        st = self.wait_state("idle"); self.wait_putback()
        checks["r1_password"] = (st["outcome"] == "refused.password" and st["cardVisible"] and sh(self.vmtools, "get-clip").stdout.strip() == m)
        sh("pkill", "-9", "-f", "Google Chrome", check=False); time.sleep(0.4)

        # 2. Terminal
        sh("osascript", "-e", 'tell application "Terminal" to activate'); time.sleep(0.5)
        m = f"Prior-R2-{uuid.uuid4().hex[:6]}"; sh(self.vmtools, "set-clip", m); time.sleep(0.1)
        st = self.do_take("t04.aiff", "hold", False, 550); self.wait_putback()
        checks["r2_terminal"] = (st["outcome"] == "refused.terminalOrRemote" and st["cardVisible"] and sh(self.vmtools, "get-clip").stdout.strip() == m)

        # 3. Focus changed
        sh("osascript", "-e", 'tell application "TextEdit" to activate'); time.sleep(0.4)
        self.prep("t05.aiff"); sh(self.vmtools, "double-tap-start"); time.sleep(0.4)
        sh("osascript", "-e", 'tell application "Finder" to activate'); time.sleep(0.3)
        sh(self.vmtools, "tap-rcmd"); time.sleep(0.5); st = self.wait_state("idle")
        checks["r3_focus"] = (st["outcome"] == "refused.focusChanged" and st["cardVisible"] and sh(self.vmtools, "get-clip").stdout.strip() == self.streams["t05.aiff"]["final"])

        # 4. Left Shift held >2 s
        sh("osascript", "-e", 'tell application "TextEdit" to activate'); time.sleep(0.4)
        self.prep("t06.aiff"); sh(self.vmtools, "hold-rcmd-then-shift", "550", "2600"); time.sleep(0.5)
        st = self.wait_state("idle")
        checks["r4_keys"] = (st["outcome"] == "refused.keysBlocked" and st["cardVisible"] and sh(self.vmtools, "get-clip").stdout.strip() == self.streams["t06.aiff"]["final"])

        # 5. Broken promised pasteboard
        sh("osascript", "-e", 'tell application "TextEdit" to activate'); time.sleep(0.4)
        bp = subprocess.Popen([self.vmtools, "broken-clip"], stdout=subprocess.PIPE, text=True)
        bp.stdout.readline(); time.sleep(0.2)
        st = self.do_take("t07.aiff", "hold", False, 550)
        bp.terminate(); bp.wait()
        checks["r5_clipboard"] = (st["outcome"] == "refused.clipboardUnavailable" and st["cardVisible"])

        # 6. Japanese IM composing
        sh(self.vmtools, "set-clip", "Prior-R6"); time.sleep(0.1)
        sh("osascript", "-e", 'tell application "TextEdit" to activate'); time.sleep(0.6)
        sh(self.vmtools, "select-im", "com.apple.inputmethod.Kotoeri.RomajiTyping")
        sh(self.vmtools, "select-im", "com.apple.inputmethod.Kotoeri.RomajiTyping.Japanese"); time.sleep(0.8)
        sh(self.vmtools, "key", "40"); time.sleep(0.2); sh(self.vmtools, "key", "0"); time.sleep(0.35)
        st = self.do_take("t08.aiff", "hold", False, 550)
        sh(self.vmtools, "key", "36")
        sh(self.vmtools, "select-im", "com.apple.keylayout.ABC")
        sh(self.vmtools, "disable-im", "com.apple.inputmethod.Kotoeri.RomajiTyping.Japanese")
        checks["r6_composing"] = (st["outcome"] == "refused.composing" and st["cardVisible"] and sh(self.vmtools, "get-clip").stdout.strip() == self.streams["t08.aiff"]["final"])

        # 7a. Open menu in TextEdit
        sh("osascript", "-e", 'tell application "TextEdit" to activate'); time.sleep(0.4)
        self.prep("t01.aiff"); sh(self.vmtools, "double-tap-start"); time.sleep(0.4)
        sh(self.vmtools, "open-menu", te_pid); time.sleep(0.35); sh(self.vmtools, "tap-rcmd"); time.sleep(0.6)
        st = self.wait_state("idle"); sh(self.vmtools, "key", "53")
        checks["r7a_menu"] = (st["outcome"] == "refused.notEditable" and st["cardVisible"] and sh(self.vmtools, "get-clip").stdout.strip() == self.streams["t01.aiff"]["final"])

        # 7b. Native read-only NSTextView
        ro_app = os.path.join(self.work_dir, "ReadOnlyProbe.app")
        os.makedirs(os.path.join(ro_app, "Contents", "MacOS"), exist_ok=True)
        with open(os.path.join(ro_app, "Contents", "Info.plist"), "w") as f:
            f.write('<?xml version="1.0" encoding="UTF-8"?><plist version="1.0"><dict><key>CFBundleIdentifier</key><string>com.pesh.readonlyprobe</string><key>CFBundleName</key><string>ReadOnlyProbe</string><key>CFBundleExecutable</key><string>ReadOnlyProbe</string><key>CFBundlePackageType</key><string>APPL</string></dict></plist>')
        ro_src = os.path.join(self.work_dir, "roprobe.swift")
        with open(ro_src, "w") as f:
            f.write(RO_PROBE_SWIFT)
        sh("swiftc", "-O", ro_src, "-o", os.path.join(ro_app, "Contents", "MacOS", "ReadOnlyProbe"))
        sh(self.vmtools, "set-clip", "Prior-R7B"); sh("open", ro_app); time.sleep(1.5)
        sh("osascript", "-e", 'tell application "ReadOnlyProbe" to activate', check=False); time.sleep(0.4)
        st = self.do_take("t02.aiff", "hold", False, 550)
        checks["r7b_readonly"] = (st["outcome"] == "refused.notEditable" and st["cardVisible"] and sh(self.vmtools, "get-clip").stdout.strip() == self.streams["t02.aiff"]["final"])
        sh("pkill", "-9", "-x", "ReadOnlyProbe", check=False)
        sh("pkill", "-9", "-x", "TextEdit", check=False)

        print("REFUSALS_RESULT:", json.dumps(checks))
        return all(checks.values())


def main():
    require_macos_vm()
    all_apps = ["TextEdit", "LibreOffice", "Safari", "Chrome", "VSCode", "Notes"]
    parser = argparse.ArgumentParser()
    parser.add_argument("--app-bin", required=True, help="Path to Debug pFlow.app/Contents/MacOS/pFlow")
    parser.add_argument("--apps", default=",".join(all_apps), help=f"Comma-separated apps from: {','.join(all_apps)}")
    parser.add_argument("--skip-refusals", action="store_true")
    parser.add_argument("--port", type=int, default=18791)
    args = parser.parse_args()

    selected = [a.strip() for a in args.apps.split(",") if a.strip()]
    unknown = [a for a in selected if a not in all_apps]
    if unknown:
        parser.error(f"Unknown app(s): {', '.join(unknown)}. Allowed: {', '.join(all_apps)}")

    work_dir = tempfile.mkdtemp(prefix="pf13-mac-pass-")
    pflow_proc, http_proc = None, None
    try:
        swift_src = os.path.join(work_dir, "vmtools.swift")
        vmtools = os.path.join(work_dir, "vmtools")
        with open(swift_src, "w") as f:
            f.write(VMTOOLS_SWIFT)
        sh("swiftc", "-O", swift_src, "-o", vmtools)
        with open(os.path.join(work_dir, "web.html"), "w") as f:
            f.write(WEB_HTML)
        with open(os.path.join(work_dir, "ce.html"), "w") as f:
            f.write(CE_HTML)
        audio_dir, streams = build_fixtures(work_dir)

        for key, typ, val in [
            ("transcriptionEngine", "-string", "apple"),
            ("cleanupEnabled", "-bool", "false"),
            ("soundsEnabled", "-bool", "false"),
            ("pflow.copyDictationToClipboard", "-bool", "false"),
            ("liveTextMode", "-string", "type"),
            ("pflow.loginAttempted", "-bool", "true"),
        ]:
            sh("defaults", "write", DEBUG_DOMAIN, key, typ, val)

        driver = Driver(work_dir, vmtools, audio_dir, streams)
        env = os.environ.copy()
        env.update({
            "PFLOW_REPLAY_NEXT_AUDIO": driver.next_file,
            "PFLOW_VM_STATUS_FILE": driver.status_file,
            "PFLOW_VM_LIVE_MODE_FILE": driver.live_file,
            "PFLOW_VM_COPY_MODE_FILE": driver.copy_file,
            "PFLOW_VM_CANCEL_FILE": driver.cancel_file,
        })

        sh("pkill", "-9", "-x", "pFlow", check=False); time.sleep(0.5)
        pflow_proc = subprocess.Popen([args.app_bin], env=env, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        for _ in range(40):
            if os.path.exists(driver.status_file) and os.path.getsize(driver.status_file) > 0:
                break
            time.sleep(0.2)

        http_proc = subprocess.Popen(
            [sys.executable, "-m", "http.server", str(args.port), "--bind", "127.0.0.1", "--directory", work_dir],
            stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
        )
        time.sleep(0.4)

        te_doc = os.path.join(work_dir, "te-pass.txt")
        lo_doc = os.path.join(work_dir, "lo-pass.txt")
        vsc_doc = os.path.join(work_dir, "vsc-pass.txt")
        vsc_dir = os.path.join(work_dir, "vsc-data")
        chr_dir = os.path.join(work_dir, "chr-data")

        def read_via_copy(app_name):
            sh("osascript", "-e", f'tell application "{app_name}" to activate', check=False); time.sleep(0.4)
            sh(vmtools, "cmd-key", "0"); time.sleep(0.2); sh(vmtools, "cmd-key", "8"); time.sleep(0.3)
            return sh(vmtools, "get-clip").stdout

        def te_setup():
            open(te_doc, "w").write(""); sh("open", "-a", "TextEdit", te_doc); time.sleep(1.5)
            sh("osascript", "-e", 'tell application "TextEdit" to activate'); time.sleep(0.4)
        def te_read():
            sh("osascript", "-e", 'tell application "TextEdit" to activate'); time.sleep(0.25)
            sh(vmtools, "cmd-key", "1"); time.sleep(0.6); return open(te_doc).read()

        def lo_setup():
            open(lo_doc, "w").write("")
            subprocess.Popen(["/Applications/LibreOffice.app/Contents/MacOS/soffice", "--norestore", "--nologo", "--writer", lo_doc],
                             stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
            time.sleep(6.0); sh("osascript", "-e", 'tell application "LibreOffice" to activate', check=False); time.sleep(0.8)

        def saf_setup():
            sh("open", "-a", "Safari", f"http://127.0.0.1:{args.port}/web.html"); time.sleep(2.5)
            sh("osascript", "-e", 'tell application "Safari" to activate'); time.sleep(0.7)
            sh(vmtools, "focus-textarea", "com.apple.Safari", check=False); time.sleep(0.4)

        def chr_setup():
            shutil.rmtree(chr_dir, ignore_errors=True)
            subprocess.Popen(["/Applications/Google Chrome.app/Contents/MacOS/Google Chrome",
                              f"--user-data-dir={chr_dir}", "--no-first-run", "--no-default-browser-check",
                              f"http://127.0.0.1:{args.port}/web.html"], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
            time.sleep(3.5); sh("osascript", "-e", 'tell application "Google Chrome" to activate'); time.sleep(0.7)
            sh(vmtools, "focus-textarea", "com.google.Chrome", check=False); time.sleep(0.4)

        def vsc_setup():
            shutil.rmtree(vsc_dir, ignore_errors=True); open(vsc_doc, "w").write("")
            os.makedirs(os.path.join(vsc_dir, "User"), exist_ok=True)
            with open(os.path.join(vsc_dir, "User", "settings.json"), "w") as f:
                json.dump({"workbench.startupEditor": "none", "security.workspace.trust.enabled": False,
                           "window.restoreWindows": "none", "telemetry.telemetryLevel": "off", "update.mode": "none"}, f)
            subprocess.run(["/Applications/Visual Studio Code.app/Contents/Resources/app/bin/code",
                            "--user-data-dir", vsc_dir, vsc_doc], stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
            time.sleep(5.5); sh("osascript", "-e", 'tell application "Visual Studio Code" to activate'); time.sleep(0.8)
            sh(vmtools, "cmd-key", "18"); time.sleep(0.6)
        def vsc_read():
            sh("osascript", "-e", 'tell application "Visual Studio Code" to activate'); time.sleep(0.25)
            sh(vmtools, "cmd-key", "1"); time.sleep(0.8); return open(vsc_doc).read()

        def notes_setup():
            sh("open", "-a", "Notes"); time.sleep(2.0)
            sh("osascript", "-e", 'tell application "Notes" to activate'); time.sleep(0.5)
            sh(vmtools, "focus-textarea", "com.apple.Notes", check=False); time.sleep(0.4)
            sh(vmtools, "cmd-key", "0"); time.sleep(0.15); sh(vmtools, "key", "51"); time.sleep(0.3)

        registry = {
            "TextEdit": (te_setup, te_read, lambda: sh("pkill", "-9", "-x", "TextEdit", check=False)),
            "LibreOffice": (lo_setup, lambda: read_via_copy("LibreOffice"), lambda: sh("pkill", "-9", "-f", "soffice", check=False)),
            "Safari": (saf_setup, lambda: (sh("osascript", "-e", 'tell application "Safari" to activate'), time.sleep(0.3), sh(vmtools, "read-ax", "com.apple.Safari").stdout)[2], lambda: sh("pkill", "-9", "-x", "Safari", check=False)),
            "Chrome": (chr_setup, lambda: (sh("osascript", "-e", 'tell application "Google Chrome" to activate'), time.sleep(0.3), sh(vmtools, "read-ax", "com.google.Chrome").stdout)[2], lambda: sh("pkill", "-9", "-f", "Google Chrome", check=False)),
            "VSCode": (vsc_setup, vsc_read, lambda: sh("pkill", "-9", "-f", "Visual Studio Code", check=False)),
            "Notes": (notes_setup, lambda: read_via_copy("Notes"), lambda: sh("pkill", "-9", "-x", "Notes", check=False)),
        }

        all_ok = True
        for name in selected:
            s, r, c = registry[name]
            res = driver.run_pass_line(name, s, r, c)
            time.sleep(0.4)
            if not (res["all_10_pasted"] and res["overlap_pasted"] == ["pasted", "pasted"]
                    and res["refused_within_2s"] == "refused.terminalOrRemote" and res["refused_card"]
                    and res["original_clip_restored"] and res["counts_all_one"] and res["no_double_space"]
                    and res["preview_seen_on_live"] == 5 and not res["preview_moved"]
                    and res["cards_on_pass_line"] == 0 and res["word_free_logs"]):
                all_ok = False

        w = driver.run_inside_wait_checks(args.port)
        if not (w["overlap_pasted"] == ["pasted", "pasted"] and w["pending_before_12"]
                and w["pending_before_refusal"] and w["refused_within_2s"] == "refused.terminalOrRemote"
                and w["refused_card"] and w["clip_back_after_refusal"]
                and w["take1_outcome"] == "pasted" and w["pending_after_1"] and w["pending_at_cancel"]
                and not w["cancel_card_visible"] and w["clip_back_after_cancel"]
                and w["next_take_outcome"] == "pasted" and w["clip_back_after_next"]
                and w["take1_count"] == 1 and w["cancelled_take_count"] == 0 and w["next_take_count"] == 1):
            all_ok = False

        if not args.skip_refusals and not driver.run_all_refusals(args.port):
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
