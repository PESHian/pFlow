#!/usr/bin/env python3
"""Repeatable macOS VM pass-line driver for real pFlow.app (Debug replay build).

Refuses to run unless executing inside a macOS virtual machine (kern.hv_vmm_present == 1
and hw.model starts with VirtualMac). Drives pFlow.app's real take path using real CGEvent
key presses, with zero clipboard resets and zero added put-back waits between takes.
No dictated words are ever written to logs or JSON output.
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
DEBUG_IM_ID = "com.pesh.inputmethod.pFlow.debug"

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
func elementRect(_ el: AXUIElement) -> CGRect? {
    var pv: CFTypeRef?, sv: CFTypeRef?
    guard AXUIElementCopyAttributeValue(el, kAXPositionAttribute as CFString, &pv) == .success,
          AXUIElementCopyAttributeValue(el, kAXSizeAttribute as CFString, &sv) == .success else { return nil }
    var pt = CGPoint.zero, sz = CGSize.zero
    AXValueGetValue(pv as! AXValue, .cgPoint, &pt)
    AXValueGetValue(sv as! AXValue, .cgSize, &sz)
    guard sz.width > 10, sz.height > 10 else { return nil }
    return CGRect(origin: pt, size: sz)
}
func findTextArea(bundleID: String) -> AXUIElement? {
    guard let app = NSRunningApplication.runningApplications(withBundleIdentifier: bundleID).first else { return nil }
    let ax = AXUIElementCreateApplication(app.processIdentifier); AXUIElementSetMessagingTimeout(ax, 1.0)
    AXUIElementSetAttributeValue(ax, "AXEnhancedUserInterface" as CFString, kCFBooleanTrue)
    AXUIElementSetAttributeValue(ax, "AXManualAccessibility" as CFString, kCFBooleanTrue)
    if let f = attr(ax, kAXFocusedUIElementAttribute), CFGetTypeID(f) == AXUIElementGetTypeID() {
        let fe = f as! AXUIElement
        let role = attr(fe, kAXRoleAttribute) as? String ?? ""
        if role == kAXTextAreaRole || role == kAXTextFieldRole || role == "AXWebArea" { return fe }
    }
    if let w = attr(ax, kAXFocusedWindowAttribute), CFGetTypeID(w) == AXUIElementGetTypeID() {
        var q = [w as! AXUIElement], seen = 0
        while !q.isEmpty, seen < 400 {
            let cur = q.removeFirst(); seen += 1
            if attr(cur, kAXRoleAttribute) as? String == kAXTextAreaRole { return cur }
            q += (attr(cur, kAXChildrenAttribute) as? [AXUIElement]) ?? []
        }
    }
    return nil
}

switch cmd {
case "hold-rcmd":
    postRightCmd(true); usleep(UInt32(args[2])! * 1000); postRightCmd(false); usleep(30_000)
case "hold-rcmd-start":
    postRightCmd(true)
    print("DOWN"); fflush(stdout)
    usleep(UInt32(args[2])! * 1000)
    postRightCmd(false); usleep(30_000)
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
    let c = CGKeyCode(UInt16(args[2])!); postKey(c, down: true, flags: .maskCommand); usleep(40_000); postKey(c, down: false, flags: [])
case "capsule":
    let app = NSRunningApplication.runningApplications(withBundleIdentifier: "com.pesh.pflow.debug").first
    let windows = CGWindowListCopyWindowInfo(.optionOnScreenOnly, kCGNullWindowID) as? [[String:Any]] ?? []
    for window in windows where (window[kCGWindowOwnerPID as String] as? Int32) == app?.processIdentifier {
        guard let bounds = window[kCGWindowBounds as String] as? [String:Double],
              let w = bounds["Width"], let h = bounds["Height"], let x = bounds["X"], let y = bounds["Y"],
              w >= 65, w < 300, h >= 20, h <= 44 else { continue }
        if args.count > 2 { print(x) } else { print("\(x+w/2),\(y+h/2)") }
        exit(0)
    }
case "click-point", "right-click":
    let c = CGPoint(x: Double(args[2])!, y: Double(args[3])!)
    let right = cmd == "right-click"
    let button: CGMouseButton = right ? .right : .left
    CGEvent(mouseEventSource: sharedSource, mouseType: right ? .rightMouseDown : .leftMouseDown,
            mouseCursorPosition: c, mouseButton: button)!.post(tap: .cghidEventTap)
    usleep(40_000)
    CGEvent(mouseEventSource: sharedSource, mouseType: right ? .rightMouseUp : .leftMouseUp,
            mouseCursorPosition: c, mouseButton: button)!.post(tap: .cghidEventTap)
case "focused-center":
    if let app = NSRunningApplication.runningApplications(withBundleIdentifier: args[2]).first {
        let ax = AXUIElementCreateApplication(app.processIdentifier); AXUIElementSetMessagingTimeout(ax, 1.0)
        AXUIElementSetAttributeValue(ax, "AXEnhancedUserInterface" as CFString, kCFBooleanTrue)
        if let f = attr(ax, kAXFocusedUIElementAttribute), CFGetTypeID(f) == AXUIElementGetTypeID(),
           let r = elementRect(f as! AXUIElement) {
            print("\(Int(r.midX)),\(Int(r.midY))")
            exit(0)
        }
    }
    print("0,0")
case "fast-click":
    let c = CGPoint(x: Double(args[2])!, y: Double(args[3])!)
    let holdUs = UInt32((args.count > 4 ? Int(args[4]) : nil) ?? 15) * 1000
    CGEvent(mouseEventSource: sharedSource, mouseType: .leftMouseDown, mouseCursorPosition: c, mouseButton: .left)!.post(tap: .cghidEventTap)
    usleep(holdUs)
    CGEvent(mouseEventSource: sharedSource, mouseType: .leftMouseUp, mouseCursorPosition: c, mouseButton: .left)!.post(tap: .cghidEventTap)
case "fast-drag":
    let p1 = CGPoint(x: Double(args[2])!, y: Double(args[3])!)
    let p2 = CGPoint(x: Double(args[4])!, y: Double(args[5])!)
    CGEvent(mouseEventSource: sharedSource, mouseType: .leftMouseDown, mouseCursorPosition: p1, mouseButton: .left)!.post(tap: .cghidEventTap)
    usleep(12_000)
    for step in 1...4 {
        let f = Double(step) / 4.0
        let pt = CGPoint(x: p1.x + (p2.x - p1.x) * f, y: p1.y + (p2.y - p1.y) * f)
        CGEvent(mouseEventSource: sharedSource, mouseType: .leftMouseDragged, mouseCursorPosition: pt, mouseButton: .left)!.post(tap: .cghidEventTap)
        usleep(8_000)
    }
    CGEvent(mouseEventSource: sharedSource, mouseType: .leftMouseUp, mouseCursorPosition: p2, mouseButton: .left)!.post(tap: .cghidEventTap)
case "set-clip":
    let pb = NSPasteboard.general; pb.clearContents(); pb.setString(args[2], forType: .string)
case "get-clip":
    print(NSPasteboard.general.string(forType: .string) ?? "", terminator: "")
case "current-im":
    if let cur = TISCopyCurrentKeyboardInputSource()?.takeRetainedValue(),
       let raw = TISGetInputSourceProperty(cur, kTISPropertyInputSourceID) {
        print(Unmanaged<CFString>.fromOpaque(raw).takeUnretainedValue() as String)
    }
case "capture-rect":
    // Prints x,y,w,h for the target app's text field or focused window (screen coordinates, top-left origin).
    if args.count <= 3 || args[3] != "window" {
        if let el = findTextArea(bundleID: args[2]), let r = elementRect(el) {
            let w = min(r.width, 700), h = min(r.height, 420)
            print("\(Int(r.origin.x)),\(Int(r.origin.y)),\(Int(w)),\(Int(h))")
            exit(0)
        }
    }
    if let app = NSRunningApplication.runningApplications(withBundleIdentifier: args[2]).first {
        let ax = AXUIElementCreateApplication(app.processIdentifier); AXUIElementSetMessagingTimeout(ax, 1.0)
        if let w = attr(ax, kAXFocusedWindowAttribute), CFGetTypeID(w) == AXUIElementGetTypeID(),
           let r = elementRect(w as! AXUIElement) {
            let x = r.origin.x + 20, y = r.origin.y + 50
            let rw = max(120, min(r.width - 40, 1400)), rh = max(120, min(r.height - 80, 860))
            print("\(Int(x)),\(Int(y)),\(Int(rw)),\(Int(rh))")
            exit(0)
        }
    }
    print("80,100,640,380")
case "click-field":
    if let el = findTextArea(bundleID: args[2]), let r = elementRect(el) {
        let c = CGPoint(x: r.origin.x + min(35, r.width * 0.25), y: r.origin.y + min(24, r.height * 0.25))
        CGEvent(mouseEventSource: sharedSource, mouseType: .leftMouseDown, mouseCursorPosition: c, mouseButton: .left)!.post(tap: .cghidEventTap)
        usleep(40_000)
        CGEvent(mouseEventSource: sharedSource, mouseType: .leftMouseUp, mouseCursorPosition: c, mouseButton: .left)!.post(tap: .cghidEventTap)
        exit(0)
    }
    if let app = NSRunningApplication.runningApplications(withBundleIdentifier: args[2]).first {
        let ax = AXUIElementCreateApplication(app.processIdentifier); AXUIElementSetMessagingTimeout(ax, 1.0)
        if let w = attr(ax, kAXFocusedWindowAttribute), CFGetTypeID(w) == AXUIElementGetTypeID(),
           let r = elementRect(w as! AXUIElement) {
            let c = CGPoint(x: r.origin.x + r.width * 0.55, y: r.origin.y + min(300, r.height * 0.5))
            CGEvent(mouseEventSource: sharedSource, mouseType: .leftMouseDown, mouseCursorPosition: c, mouseButton: .left)!.post(tap: .cghidEventTap)
            usleep(40_000)
            CGEvent(mouseEventSource: sharedSource, mouseType: .leftMouseUp, mouseCursorPosition: c, mouseButton: .left)!.post(tap: .cghidEventTap)
        }
    }
case "caret-paint":
    // The replay's last partial matches its final. Use the insertion's actual glyph
    // footprint as the caret anchor, excluding pixels that moved with Live off.
    let images = args.dropFirst(2).compactMap {
        NSImage(contentsOfFile: $0)?.cgImage(forProposedRect: nil, context: nil, hints: nil)
    }
    guard images.count == 5 else { exit(2) }
    let w = images[0].width, h = images[0].height
    let pixels = images.map { image -> [UInt8] in
        guard image.width == w && image.height == h else { exit(2) }
        var bytes = [UInt8](repeating: 0, count: w*h)
        bytes.withUnsafeMutableBytes { buffer in
            let ctx = CGContext(data: buffer.baseAddress, width: w, height: h, bitsPerComponent: 8,
                                bytesPerRow: w, space: CGColorSpaceCreateDeviceGray(), bitmapInfo: 0)!
            ctx.draw(image, in: CGRect(x: 0, y: 0, width: w, height: h))
        }
        return bytes
    }
    let (offBefore, off, before, mid, final) = (pixels[0], pixels[1], pixels[2], pixels[3], pixels[4])
    var columns = Set<Int>(), rows = Set<Int>()
    for i in before.indices where abs(Int(before[i]) - Int(final[i])) > 40
        && abs(Int(before[i]) - Int(mid[i])) > 40
        && abs(Int(offBefore[i]) - Int(off[i])) < 15 {
        columns.insert(i % w)
        rows.insert(i / w)
    }
    print(rows.count >= 4 ? columns.count : 0)
case "find-gdoc-findbox":
    if let app = NSRunningApplication.runningApplications(withBundleIdentifier: args[2]).first {
        let ax = AXUIElementCreateApplication(app.processIdentifier); AXUIElementSetMessagingTimeout(ax, 1.0)
        AXUIElementSetAttributeValue(ax, "AXEnhancedUserInterface" as CFString, kCFBooleanTrue)
        AXUIElementSetAttributeValue(ax, "AXManualAccessibility" as CFString, kCFBooleanTrue)
        usleep(250_000)
        func findBox(_ el: AXUIElement, depth: Int) -> AXUIElement? {
            if depth > 35 { return nil }
            let r = attr(el, kAXRoleAttribute) as? String ?? ""
            let d = (attr(el, kAXDescriptionAttribute) as? String ?? "").lowercased()
            let ph = (attr(el, "AXPlaceholderValue") as? String ?? "").lowercased()
            let t = (attr(el, kAXTitleAttribute) as? String ?? "").lowercased()
            if (r == "AXTextField" || r == "AXSearchField") && (d.contains("find in document") || ph.contains("find in document") || t.contains("find in document")) {
                return el
            }
            for k in (attr(el, kAXChildrenAttribute) as? [AXUIElement]) ?? [] {
                if let hit = findBox(k, depth: depth + 1) { return hit }
            }
            return nil
        }
        if let w = attr(ax, kAXFocusedWindowAttribute), CFGetTypeID(w) == AXUIElementGetTypeID(),
           let box = findBox(w as! AXUIElement, depth: 0), let r = elementRect(box), r.width > 20, r.height > 8 {
            print("\(Int(r.midX)),\(Int(r.midY))")
            exit(0)
        }
    }
    print("-1,-1")
case "read-gdoc-findbox":
    if let app = NSRunningApplication.runningApplications(withBundleIdentifier: args[2]).first {
        let ax = AXUIElementCreateApplication(app.processIdentifier); AXUIElementSetMessagingTimeout(ax, 1.0)
        AXUIElementSetAttributeValue(ax, "AXEnhancedUserInterface" as CFString, kCFBooleanTrue)
        AXUIElementSetAttributeValue(ax, "AXManualAccessibility" as CFString, kCFBooleanTrue)
        func findBox(_ el: AXUIElement, depth: Int) -> AXUIElement? {
            if depth > 35 { return nil }
            let r = attr(el, kAXRoleAttribute) as? String ?? ""
            let d = (attr(el, kAXDescriptionAttribute) as? String ?? "").lowercased()
            let ph = (attr(el, "AXPlaceholderValue") as? String ?? "").lowercased()
            let t = (attr(el, kAXTitleAttribute) as? String ?? "").lowercased()
            if (r == "AXTextField" || r == "AXSearchField") && (d.contains("find in document") || ph.contains("find in document") || t.contains("find in document")) {
                return el
            }
            for k in (attr(el, kAXChildrenAttribute) as? [AXUIElement]) ?? [] {
                if let hit = findBox(k, depth: depth + 1) { return hit }
            }
            return nil
        }
        if let w = attr(ax, kAXFocusedWindowAttribute), CFGetTypeID(w) == AXUIElementGetTypeID(),
           let box = findBox(w as! AXUIElement, depth: 0),
           let s = attr(box, kAXValueAttribute) as? String {
            print(s, terminator: "")
            exit(0)
        }
    }
case "read-focused-ax":
    if let app = NSRunningApplication.runningApplications(withBundleIdentifier: args[2]).first {
        let ax = AXUIElementCreateApplication(app.processIdentifier); AXUIElementSetMessagingTimeout(ax, 1.0)
        AXUIElementSetAttributeValue(ax, "AXEnhancedUserInterface" as CFString, kCFBooleanTrue)
        AXUIElementSetAttributeValue(ax, "AXManualAccessibility" as CFString, kCFBooleanTrue)
        if let f = attr(ax, kAXFocusedUIElementAttribute), CFGetTypeID(f) == AXUIElementGetTypeID(),
           let s = attr(f as! AXUIElement, kAXValueAttribute) as? String {
            print(s, terminator: "")
        }
    }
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
                let role = attr(cur, kAXRoleAttribute) as? String ?? ""
                if role == kAXTextAreaRole || (args.count > 3 && args[3] == "ce" && role == "AXGroup" && (attr(cur, "AXEditable") as? Bool == true || (attr(cur, "AXDOMIdentifier") as? String) == "ce")) {
                    AXUIElementSetAttributeValue(cur, kAXFocusedAttribute as CFString, kCFBooleanTrue)
                    if let r = elementRect(cur) {
                        let c = CGPoint(x: r.origin.x + min(60, r.width / 2), y: r.origin.y + min(40, r.height / 2))
                        CGEvent(mouseEventSource: sharedSource, mouseType: .leftMouseDown, mouseCursorPosition: c, mouseButton: .left)!.post(tap: .cghidEventTap)
                        usleep(40_000)
                        CGEvent(mouseEventSource: sharedSource, mouseType: .leftMouseUp, mouseCursorPosition: c, mouseButton: .left)!.post(tap: .cghidEventTap)
                    }
                    exit(0)
                }
                q += (attr(cur, kAXChildrenAttribute) as? [AXUIElement]) ?? []
            }
            // Fallback: click upper-left of window content area (where our test page's textarea/contenteditable sits).
            if let r = elementRect(w as! AXUIElement) {
                let c = CGPoint(x: r.origin.x + 120, y: r.origin.y + 180)
                CGEvent(mouseEventSource: sharedSource, mouseType: .leftMouseDown, mouseCursorPosition: c, mouseButton: .left)!.post(tap: .cghidEventTap)
                usleep(40_000)
                CGEvent(mouseEventSource: sharedSource, mouseType: .leftMouseUp, mouseCursorPosition: c, mouseButton: .left)!.post(tap: .cghidEventTap)
            }
        }
    }
case "click-other-field":
    if let app = NSRunningApplication.runningApplications(withBundleIdentifier: args[2]).first {
        let ax = AXUIElementCreateApplication(app.processIdentifier); AXUIElementSetMessagingTimeout(ax, 1.0)
        AXUIElementSetAttributeValue(ax, "AXEnhancedUserInterface" as CFString, kCFBooleanTrue)
        AXUIElementSetAttributeValue(ax, "AXManualAccessibility" as CFString, kCFBooleanTrue)
        var areas: [CGRect] = []
        if let w = attr(ax, kAXFocusedWindowAttribute), CFGetTypeID(w) == AXUIElementGetTypeID() {
            var q = [w as! AXUIElement], seen = 0
            while !q.isEmpty, seen < 500 {
                let cur = q.removeFirst(); seen += 1
                if attr(cur, kAXRoleAttribute) as? String == kAXTextAreaRole, let r = elementRect(cur) {
                    areas.append(r)
                }
                q += (attr(cur, kAXChildrenAttribute) as? [AXUIElement]) ?? []
            }
        }
        let sorted = areas.sorted { $0.origin.y < $1.origin.y }
        if let target = sorted.count >= 2 ? sorted.last : nil {
            let c = CGPoint(x: target.origin.x + min(60, target.width / 2), y: target.origin.y + min(24, target.height / 2))
            CGEvent(mouseEventSource: sharedSource, mouseType: .leftMouseDown, mouseCursorPosition: c, mouseButton: .left)!.post(tap: .cghidEventTap)
            usleep(40_000)
            CGEvent(mouseEventSource: sharedSource, mouseType: .leftMouseUp, mouseCursorPosition: c, mouseButton: .left)!.post(tap: .cghidEventTap)
        } else if let r = sorted.first {
            // Fallback below first field (e.g. contenteditable + #ta2 below it)
            let c = CGPoint(x: r.origin.x + 60, y: r.maxY + 45)
            CGEvent(mouseEventSource: sharedSource, mouseType: .leftMouseDown, mouseCursorPosition: c, mouseButton: .left)!.post(tap: .cghidEventTap)
            usleep(40_000)
            CGEvent(mouseEventSource: sharedSource, mouseType: .leftMouseUp, mouseCursorPosition: c, mouseButton: .left)!.post(tap: .cghidEventTap)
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
case "secure-input":
    EnableSecureEventInput()
    print("READY"); fflush(stdout)
    RunLoop.main.run(until: Date().addingTimeInterval(15))
    DisableSecureEventInput()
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
case "disable-im", "enable-im":
    let filter = [kTISPropertyInputSourceID: args[2]] as CFDictionary
    if let list = TISCreateInputSourceList(filter, true)?.takeRetainedValue() as? [TISInputSource] {
        for s in list { if cmd == "enable-im" { TISEnableInputSource(s) } else { TISDisableInputSource(s) } }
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

WEB_HTML = '<!doctype html><html><body style="margin:20px"><textarea id="ta" rows="12" cols="72" style="font-size:18px" autofocus></textarea><input id="pw" type="password" style="display:block;margin-top:8px"/><textarea id="ta2" rows="4" cols="72" style="display:block;margin-top:12px;font-size:16px"></textarea><script>window.addEventListener("load",()=>document.getElementById("ta").focus());</script></body></html>'
CE_HTML = '<!doctype html><html><body style="margin:20px"><div id="ce" tabindex="0" style="min-height:200px;border:1px solid #888;padding:8px;white-space:pre-wrap"></div><script>const ce=document.getElementById("ce");window.addEventListener("load",()=>ce.focus());ce.addEventListener("paste",e=>{e.preventDefault();ce.textContent+=(e.clipboardData||window.clipboardData).getData("text");});</script></body></html>'
REAL_CE_HTML = '<!doctype html><html><body style="margin:20px"><div id="ce" contenteditable="true" style="min-height:200px;width:620px;border:1px solid #888;padding:10px;white-space:pre-wrap;font-size:18px;font-family:sans-serif"></div><textarea id="ta2" rows="4" cols="72" style="display:block;margin-top:14px;font-size:16px"></textarea><script>window.addEventListener("load",()=>document.getElementById("ce").focus());</script></body></html>'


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


FIRST_WORD_MS = (0, 800, 2500, 6000)
DELAY_SURFACES = ("TextEdit", "LibreOffice")


def build_fixtures(work_dir):
    audio_dir = os.path.join(work_dir, "audio")
    os.makedirs(audio_dir, exist_ok=True)
    long_text = ('Measured values stayed within "5%" and "$12" across every station. ' * 20).strip()
    # Fictional takes: 20 distinct takes for M1 + extra for cancel/click/key/focus/undo/backup/2a.
    m1_sentences = [
        ("m01.aiff", "Harbor lights glow at dusk.", ["Harbor", "Harbor lights", "Harbor lights glow at dusk."]),
        ("m02.aiff", "Boats rest near the pier.", ["Boats", "Boats rest", "Boats rest near the pier."]),
        ("m03.aiff", "Morning fog clears slowly.", ["Morning", "Morning fog", "Morning fog clears slowly."]),
        ("m04.aiff", "Two gulls circle the dock.", ["Two", "Two gulls", "Two gulls circle the dock."]),
        ("m05.aiff", "Tide water rises steadily.", ["Tide", "Tide water", "Tide water rises steadily."]),
        ("m06.aiff", "Lanterns blink along the wall.", ["Lanterns", "Lanterns blink", "Lanterns blink along the wall."]),
        ("m07.aiff", "Wind shifts toward the bay.", ["Wind", "Wind shifts", "Wind shifts toward the bay."]),
        ("m08.aiff", "Bells ring across the channel.", ["Bells", "Bells ring", "Bells ring across the channel."]),
        ("m09.aiff", "Cedar planks dry in sun.", ["Cedar", "Cedar planks", "Cedar planks dry in sun."]),
        ("m10.aiff", "Ferries cross before noon.", ["Ferries", "Ferries cross", "Ferries cross before noon."]),
        ("m11.aiff", "Blue ropes coil on deck.", ["Blue", "Blue ropes", "Blue ropes coil on deck."]),
        ("m12.aiff", "Small clouds drift east.", ["Small", "Small clouds", "Small clouds drift east."]),
        ("m13.aiff", "Warm tea cools on stone.", ["Warm", "Warm tea", "Warm tea cools on stone."]),
        ("m14.aiff", "Quiet oars dip together.", ["Quiet", "Quiet oars", "Quiet oars dip together."]),
        ("m15.aiff", "Bright buoys bob gently.", ["Bright", "Bright buoys", "Bright buoys bob gently."]),
        ("m16.aiff", "North gusts bend tall reeds.", ["North", "North gusts", "North gusts bend tall reeds."]),
        ("m17.aiff", "Fresh paint marks the hull.", ["Fresh", "Fresh paint", "Fresh paint marks the hull."]),
        ("m18.aiff", "Silver ripples reach shore.", ["Silver", "Silver ripples", "Silver ripples reach shore."]),
        ("m19.aiff", "Wooden posts cast shadows.", ["Wooden", "Wooden posts", "Wooden posts cast shadows."]),
        ("m20.aiff", "Distant horns fade calmly.", ["Distant", "Distant horns", "Distant horns fade calmly."]),
        ("mcancel.aiff", "Cancelled draft never lands.", ["Cancelled", "Cancelled draft", "Cancelled draft never lands."]),
        ("mclick.aiff", "Click recovery sentence lands.", ["Click draft", "Click recovery", "Click recovery sentence lands."]),
        ("mkey.aiff", "Key recovery sentence lands.", ["Key draft", "Key recovery", "Key recovery sentence lands."]),
        ("mfocus.aiff", "Focus steal never lands here.", ["Focus draft", "Focus steal", "Focus steal never lands here."]),
        ("mundo.aiff", "Single undo target phrase.", ["Single undo", "Single undo target phrase."]),
        ("mbackup.aiff", "Backup preview sentence.", ["Backup", "Backup preview", "Backup preview sentence."]),
    ]
    takes_2a = [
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
    sh("say", "-o", base_aiff, "Harbor lights glow at dusk and boats rest calmly near the wooden pier.")
    streams = {}
    for fname, final_text, partials in m1_sentences:
        dst = os.path.join(audio_dir, fname)
        if not os.path.exists(dst):
            os.link(base_aiff, dst)
        posts = [{"ms": 180 + i * 200, "text": p} for i, p in enumerate(partials)]
        streams[fname] = {"posts": posts, "final": final_text, "finishMs": 40}
    for delay in FIRST_WORD_MS:
        fname = f"pause-{delay}.aiff"
        os.link(base_aiff, os.path.join(audio_dir, fname))
        _, final, partials = m1_sentences[0]
        streams[fname] = {"posts": [{"ms": delay + 200*i, "text": p} for i, p in enumerate(partials)],
                          "final": final, "finishMs": 40}
    for fname, final_text, partials, finish_ms in takes_2a:
        dst = os.path.join(audio_dir, fname)
        if not os.path.exists(dst):
            os.link(base_aiff, dst)
        posts = [{"ms": 150 + i * 180, "text": p} for i, p in enumerate(partials)]
        streams[fname] = {"posts": posts, "final": final_text, "finishMs": finish_ms}
    with open(os.path.join(audio_dir, "streams.json"), "w") as f:
        json.dump(streams, f)
    return audio_dir, streams


def expected_document(text, status):
    # An empty or unreadable editor gets one trailing separator after a sentence.
    return text + (" " if text.endswith(".") and "read=usable " not in status.get("spacingLog", "") else "")


def key_document_matches(surface, actual, final, status):
    # These two apps can auto-capitalize the first typed letter of an empty document.
    letters = "xX" if surface in ("Notes", "TextEdit") else "x"
    return any(actual == expected_document(letter + " " + final, status) for letter in letters)


def live_at_caret(status, columns):
    # A blinking insertion bar alone spans only a few columns.
    return status.get("imPhase") == "showing" and status.get("imAckCount", 0) > 0 and columns >= 8 and status.get("state") == "recording"


def mismatch(actual, expected):
    # The first differing span and counts only. Never log text or clipboard values.
    if actual == expected:
        return None
    start = next((i for i, (a, b) in enumerate(zip(actual, expected)) if a != b),
                 min(len(actual), len(expected)))
    end = 0
    while end < min(len(actual), len(expected)) - start and actual[-1-end] == expected[-1-end]:
        end += 1
    def shape(s):
        span = s[start:len(s)-end]
        return dict(length=len(span), spaces=span.count(" "), letters=sum(c.isalpha() for c in span),
                    stops=span.count("."), lines=span.count("\n"))
    return dict(offset=start, actual=shape(actual), expected=shape(expected))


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
        self.last_report = None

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
        raise RuntimeError(f"timeout waiting for state={target}")

    def wait_putback(self, timeout=4.5):
        t0 = time.time()
        while time.time() - t0 < timeout:
            status = self.read_status()
            if not status["clipboardHoldPending"]:
                report = status["putBackReport"]
                if report != self.last_report:
                    print("PUTBACK", self.take, report, flush=True)
                    self.last_report = report
                return
            time.sleep(0.05)
        raise RuntimeError("clipboard still pending before next operation")

    def prep(self, fname, live=True, copy=False):
        self.take = fname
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

    def capture_rect(self, bundle_id, mode="field"):
        args = [self.vmtools, "capture-rect", bundle_id]
        if mode == "window":
            args.append("window")
        return sh(*args, check=False).stdout.strip() or "80,100,640,380"

    def measure_take(self, fname, way, rect, capsule_action=None, pause_ms=0):
        def capture(name):
            path = os.path.join(self.work_dir, name + ".png")
            sh("screencapture", "-x", "-R", rect, path)
            return path

        def sample(prefix):
            start = time.monotonic() + pause_ms / 1000
            frames = []
            for i, delay in enumerate((0.32, 0.72, 1.15)):
                time.sleep(max(0, start + delay - time.monotonic()))
                frames.append((self.read_status(), capture(prefix + str(i))))
            return frames

        # Previous delivery has finished its put-back before the paired Cancel.
        self.prep(fname, live=False)
        off_before = capture("off-before")
        sh(self.vmtools, "double-tap-start")
        controls = sample("off")
        with open(self.cancel_file, "w") as f:
            f.write("1")
        self.wait_state("idle")
        self.prep(fname, live=True)
        before = capture("before")
        if way == "double_tap":
            sh(self.vmtools, "double-tap-start")
        else:
            proc = subprocess.Popen([self.vmtools, "hold-rcmd-start", str(1500 + pause_ms)], stdout=subprocess.PIPE, text=True)
            proc.stdout.readline()

        acted = False
        if capsule_action:
            showing = self.wait_live_showing(min_wait=0.4)
            # The panel can be resizing on the first acknowledgement. Locate it
            # before acting, without ever repeating the action or the take.
            deadline = time.monotonic() + 1.2
            while time.monotonic() < deadline:
                point = sh(self.vmtools, "capsule").stdout.strip()
                if point:
                    args = point.split(",")
                    if capsule_action == "fast-drag":
                        x, y = map(float, args)
                        dest = x + (48 if x < 480 else -48)
                        args.extend([str(dest), str(y)])
                    sh(self.vmtools, capsule_action, *args)
                    acted = True
                    break
                time.sleep(0.06)
        frames = sample("mid")
        if capsule_action:
            after = sh(self.vmtools, "capsule").stdout.strip()
            for status, _ in frames:
                status.update(acted=acted, visible=bool(after), live_before=showing)
            if capsule_action == "fast-drag":
                origin = sh(self.vmtools, "capsule", "origin").stdout.strip()
                saved = sh("defaults", "read", DEBUG_DOMAIN, "pflow.hud.drag.x", check=False).stdout.strip()
                for status, _ in frames:
                    status["moved"] = bool(acted and after and abs(float(after.split(",")[0]) - dest) <= 2)
                    status["saved"] = bool(origin and saved and abs(float(origin) - float(saved)) <= 1)
        if way == "double_tap":
            if self.read_status().get("state") == "recording":
                sh(self.vmtools, "tap-rcmd")
        else:
            proc.wait()

        end = self.wait_state("idle")
        self.wait_putback()
        time.sleep(0.25)
        final = capture("final")
        def score(pair):
            (ctrl, off), (status, mid) = pair
            if ctrl.get("state") != "recording" or ctrl.get("liveTextMode") != "off":
                return -1, status
            columns = int(sh(self.vmtools, "caret-paint", off_before, off, before, mid, final).stdout)
            return columns, status

        # Acknowledgement and paint must be present in the same sample.
        columns, mid = max(map(score, zip(controls, frames)),
                           key=lambda p: (live_at_caret(p[1], p[0]), p[1].get("imAckCount", 0) > 0, p[0]))
        return mid, end, columns

    def capsule_actions(self, read, reset, rect):
        results = {}
        for side, command in (("left", "click-point"), ("right", "right-click"), ("drag", "fast-drag")):
            reset()
            mid, end, columns = self.measure_take("mclick.aiff", "double_tap", rect, capsule_action=command)
            difference = mismatch(read(), expected_document(self.streams["mclick.aiff"]["final"], end))
            exact = difference is None
            live = live_at_caret(mid, columns)
            recording = mid.get("state") == "recording"
            results[side] = dict(tested=mid["acted"], visible=mid["visible"], live=live, live_before=mid["live_before"],
                                 recording=recording, exact=exact, outcome=end.get("outcome"),
                                 moved=mid.get("moved"), saved=mid.get("saved"), difference=difference,
                                 ok=mid["acted"] and mid.get("moved", True) and mid.get("saved", True)
                                 and mid["visible"] and mid["live_before"] and live and recording and exact
                                 and end.get("outcome") == "pasted" and end.get("imLeftoverCount") == 0)
        return results

    def delayed_starts(self, surface, rect, read, reset):
        passed = 0
        for delay in FIRST_WORD_MS:
            for way in ("hold", "double_tap"):
                reset()
                fname = f"pause-{delay}.aiff"
                mid, end, paint = self.measure_take(fname, way, rect, pause_ms=delay)
                exact = read() == expected_document(self.streams[fname]["final"], end)
                live = live_at_caret(mid, paint) and end["recordingPreviewSamples"] == 0
                ok = (live and exact and end["imClearConfirmed"] and end["imLeftoverCount"] == 0
                      and end["outcome"] == "pasted")
                print("DELAY", surface, delay, way, mid["imAckCount"], paint, live,
                      end["outcome"], exact, ok, flush=True)
                passed += int(ok)
        return passed == 2 * len(FIRST_WORD_MS)

    def run_m1_surface(self, surface_name, bundle_id, activate_name, setup_fn, read_text_fn, reset_doc_fn, cleanup_fn, rect_mode="field", delayed_only=False):
        """Runs the complete M1 pass line for one surface:
        20 takes (10 hold Right Cmd, 10 double-tap), 3 Cancels, 2 mid-take clicks,
        2 mid-take keys, 2 focus steals, capsule left click, right click and drag, and 1 one-Undo check.
        """
        sh("osascript", "-e", 'tell application "Finder" to launch', check=False)
        ok_setup = setup_fn()
        if ok_setup is False:
            cleanup_fn()
            res = {"surface": surface_name, "status": "NOT RUN", "reason": "document did not open for editing"}
            print(f"M1_SURFACE[{surface_name}]:", json.dumps(res))
            return res
        rect = self.capture_rect(bundle_id, mode=rect_mode)
        if delayed_only:
            ok = self.delayed_starts(surface_name, rect, read_text_fn, reset_doc_fn)
            cleanup_fn()
            return {"surface": surface_name, "delayed_starts_ok": ok}
        marker = f"PriorM1-{surface_name}-{uuid.uuid4().hex[:8]}"
        sh(self.vmtools, "set-clip", marker)
        time.sleep(0.1)

        # 1. 20 live-ON takes (10 hold, 10 double-tap)
        original_source = self.read_status().get("currentInputSource")
        h0 = self.read_status()["historyCount"]
        pasted_20 = 0
        attached_20 = 0
        acked_20 = 0
        screen_changed_20 = 0
        preview_shown_20 = 0
        kbd_ok_20 = 0
        leftover_total = 0
        bounces_total = 0
        max_restore_ms = 0.0
        min_paint_columns = 999999
        expected_20 = []
        misses = []

        for idx in range(20):
            fname = f"m{idx+1:02d}.aiff"
            way = "hold" if idx < 10 else "double_tap"
            expected_20.append(self.streams[fname]["final"])
            mid_st, end_st, paint_columns = self.measure_take(fname, way, rect)
            print("TAKE", surface_name, idx + 1, end_st.get("outcome"),
                  sh(self.vmtools, "get-clip").stdout == marker, end_st.get("spacingLog"), flush=True)
            ok_att = bool(end_st.get("imAttached"))
            ok_ack = mid_st.get("imAckCount", 0) >= 1
            ok_prev = end_st.get("recordingPreviewSamples", 0) == 0
            leftover_total += int(end_st.get("imLeftoverCount", 0) or 0)
            bounces_total += int(end_st.get("imAttachBounces", 0) or 0)
            live = ok_att and ok_prev and live_at_caret(mid_st, paint_columns)
            if not live:
                misses.append({
                    "idx": idx + 1, "way": way, "att": ok_att,
                    "ack": end_st.get("imAckCount", 0), "prev": end_st.get("recordingPreviewSamples", 0),
                    "bounces": end_st.get("imAttachBounces", 0),
                    "intr": end_st.get("imInterruptedReason", ""), "diff": paint_columns, "out": end_st.get("outcome"),
                })
            if end_st.get("outcome") == "pasted":
                pasted_20 += 1
            if ok_att:
                attached_20 += 1
            if ok_ack:
                acked_20 += 1
            if live:
                screen_changed_20 += 1
            if paint_columns >= 0:
                min_paint_columns = min(min_paint_columns, paint_columns)
            if end_st.get("recordingPreviewSamples", 0) > 0:
                preview_shown_20 += 1
            rm = end_st.get("imKeyboardRestoredMs")
            if isinstance(rm, (int, float)):
                max_restore_ms = max(max_restore_ms, float(rm))
            cur_im = end_st.get("currentInputSource", "")
            if cur_im and cur_im == original_source and cur_im != DEBUG_IM_ID and (not isinstance(rm, (int, float)) or rm < 500.0):
                kbd_ok_20 += 1

        self.wait_putback()
        clip_after_20 = sh(self.vmtools, "get-clip").stdout.strip()
        h1 = self.read_status()["historyCount"]
        actual_20 = read_text_fn()
        counts_20 = [actual_20.count(p) for p in expected_20]
        expected = expected_document(" ".join(expected_20), end_st)
        whole_document = actual_20 == expected
        no_double_space = "  " not in actual_20
        expected_joined_len = len(expected)

        # Helper to seed a known marker before cancel/focus checks so an empty read-back cannot falsely pass.
        def seed_marker_in_doc(seed_text):
            reset_doc_fn()
            prev_c = sh(self.vmtools, "get-clip").stdout
            sh(self.vmtools, "set-clip", seed_text); time.sleep(0.1)
            sh("osascript", "-e", f'tell application "{activate_name}" to activate', check=False); time.sleep(0.25)
            sh(self.vmtools, "cmd-key", "9"); time.sleep(0.35)  # Cmd+V
            sh(self.vmtools, "set-clip", prev_c); time.sleep(0.1)

        # 2. 3 Cancels while marked words are confirmed showing (cap 3x tries; unattached = not_tested)
        cancel_seed = "SEED_CANCEL_MARK"
        seed_marker_in_doc(cancel_seed)
        sh(self.vmtools, "set-clip", marker); time.sleep(0.15)
        cancel_req = 3
        cancel_tested = 0
        cancel_passed = 0
        cancel_not_tested = 0
        cancel_attempts = 0
        while cancel_tested < cancel_req and cancel_attempts < cancel_req * 3:
            cancel_attempts += 1
            self.prep("mcancel.aiff", live=True)
            sh(self.vmtools, "double-tap-start")
            showing = self.wait_live_showing(min_wait=0.45, max_wait=1.85)
            with open(self.cancel_file, "w") as f:
                f.write("1")
            time.sleep(0.30)
            st_c = self.wait_state("idle")
            leftover_total += int(st_c.get("imLeftoverCount", 0) or 0)
            cur_im_c = sh(self.vmtools, "current-im").stdout.strip()
            if not showing:
                cancel_not_tested += 1
                time.sleep(0.15)
                continue
            cancel_tested += 1
            if cur_im_c != DEBUG_IM_ID and int(st_c.get("imLeftoverCount", 0) or 0) == 0:
                cancel_passed += 1
            time.sleep(0.15)
        actual_after_cancels = read_text_fn()
        cancel_nothing_left = (actual_after_cancels == cancel_seed)
        cancel_clip_ok = (sh(self.vmtools, "get-clip").stdout.strip() == marker)
        cancel_stats = {
            "required": cancel_req, "tested": cancel_tested, "passed": cancel_passed,
            "not_tested": cancel_not_tested, "attempts": cancel_attempts,
            "cap_hit": cancel_tested < cancel_req,
        }

        # 3. 2 mid-take clicks while marked words are confirmed showing (cap 3x tries; unattached = not_tested)
        click_req = 2
        click_tested = 0
        click_passed = 0
        click_not_tested = 0
        click_attempts = 0
        click_leftover_count = 0
        while click_tested < click_req and click_attempts < click_req * 3:
            click_attempts += 1
            reset_doc_fn()
            sh(self.vmtools, "set-clip", marker); time.sleep(0.1)
            self.prep("mclick.aiff", live=True)
            sh(self.vmtools, "double-tap-start")
            showing = self.wait_live_showing(min_wait=0.55, max_wait=1.85)
            if not showing:
                click_not_tested += 1
                with open(self.cancel_file, "w") as f:
                    f.write("1")
                time.sleep(0.25)
                self.wait_state("idle")
                self.wait_putback()
                continue
            click_tested += 1
            if surface_name.startswith("GoogleDocs"):
                rx, ry, rw, rh = [int(v) for v in rect.split(",")]
                sh(self.vmtools, "click-point", str(rx + rw // 2), str(ry + min(360, int(rh * 0.55))))
            elif surface_name == "VSCode":
                rx, ry, rw, rh = [int(v) for v in rect.split(",")]
                sh(self.vmtools, "click-point", str(rx + int(rw * 0.65)), str(ry + min(220, rh // 2)))
            else:
                sh(self.vmtools, "click-field", bundle_id)
            time.sleep(0.30)
            mid_clk = self.read_status()
            sh(self.vmtools, "tap-rcmd")
            time.sleep(0.45)
            st_clk = self.wait_state("idle")
            self.wait_putback()
            leftover_total += int(st_clk.get("imLeftoverCount", 0) or 0)
            actual_click = read_text_fn()
            has_draft = ("Click draft" in actual_click) or ("Click recovery" in actual_click and actual_click.count(self.streams["mclick.aiff"]["final"]) == 0)
            lo_clk = int(st_clk.get("imLeftoverCount", 0) or 0)
            if has_draft or lo_clk > 0:
                click_leftover_count += 1
            if (mid_clk.get("imPhase") == "stopped" and st_clk.get("outcome") == "pasted"
                    and st_clk.get("currentInputSource") != DEBUG_IM_ID
                    and actual_click == expected_document(self.streams["mclick.aiff"]["final"], st_clk)
                    and not has_draft and lo_clk == 0):
                click_passed += 1
        click_stats = {
            "required": click_req, "tested": click_tested, "passed": click_passed,
            "not_tested": click_not_tested, "attempts": click_attempts,
            "cap_hit": click_tested < click_req,
        }

        # 4. 2 mid-take keys ('x' = keyCode 7) while marked words are confirmed showing (cap 3x tries)
        key_req = 2
        key_tested = 0
        key_passed = 0
        key_not_tested = 0
        key_attempts = 0
        key_leftover_count = 0
        while key_tested < key_req and key_attempts < key_req * 3:
            key_attempts += 1
            reset_doc_fn()
            sh(self.vmtools, "set-clip", marker); time.sleep(0.1)
            self.prep("mkey.aiff", live=True)
            sh(self.vmtools, "double-tap-start")
            showing = self.wait_live_showing(min_wait=0.55, max_wait=1.85)
            if not showing:
                key_not_tested += 1
                with open(self.cancel_file, "w") as f:
                    f.write("1")
                time.sleep(0.25)
                self.wait_state("idle")
                self.wait_putback()
                continue
            key_tested += 1
            sh(self.vmtools, "key", "7")  # 'x'
            time.sleep(0.30)
            mid_k = self.read_status()
            sh(self.vmtools, "tap-rcmd")
            time.sleep(0.45)
            st_k = self.wait_state("idle")
            self.wait_putback()
            leftover_total += int(st_k.get("imLeftoverCount", 0) or 0)
            actual_key = read_text_fn()
            has_draft = ("Key draft" in actual_key)
            lo_k = int(st_k.get("imLeftoverCount", 0) or 0)
            if has_draft or lo_k > 0:
                key_leftover_count += 1
            if (mid_k.get("imPhase") == "stopped" and st_k.get("outcome") == "pasted"
                    and st_k.get("currentInputSource") != DEBUG_IM_ID
                    and key_document_matches(surface_name, actual_key, self.streams["mkey.aiff"]["final"], st_k)
                    and not has_draft and lo_k == 0):
                key_passed += 1
        key_stats = {
            "required": key_req, "tested": key_tested, "passed": key_passed,
            "not_tested": key_not_tested, "attempts": key_attempts,
            "cap_hit": key_tested < key_req,
        }

        # 5. 2 focus steals while marked words are confirmed showing (cap 3x tries; seeded marker)
        focus_seed = "SEED_FOCUS_MARK"
        known_focus_limit = surface_name in ("Chrome-textarea", "Chrome-contenteditable")
        focus_changed = 0
        focus_evidence = []
        if not known_focus_limit:
            seed_marker_in_doc(focus_seed)
        focus_req = 2
        focus_tested = 0
        focus_passed = 0
        focus_not_tested = 0
        focus_attempts = 0
        while focus_tested < focus_req and focus_attempts < focus_req * 3:
            focus_attempts += 1
            if known_focus_limit:
                # Measure each automatic switch against a fresh field, even after a committed draft.
                seed_marker_in_doc(focus_seed)
            sh("osascript", "-e", f'tell application "{activate_name}" to activate', check=False); time.sleep(0.35)
            self.prep("mfocus.aiff", live=True)
            sh(self.vmtools, "double-tap-start")
            showing = self.wait_live_showing(min_wait=0.55, max_wait=1.85)
            sample = self.read_status()
            focus_evidence.append(dict(attached=sample.get("imAttached"), ack=sample.get("imAckCount"),
                                       bounces=sample.get("imAttachBounces"), tested=showing))
            if not showing:
                focus_not_tested += 1
                with open(self.cancel_file, "w") as f:
                    f.write("1")
                time.sleep(0.25)
                self.wait_state("idle")
                continue
            focus_tested += 1
            sh("osascript", "-e", 'tell application "Finder" to activate', check=False)
            time.sleep(0.35)
            mid_f = self.read_status()
            sh(self.vmtools, "tap-rcmd")
            time.sleep(0.45)
            st_f = self.wait_state("idle")
            if known_focus_limit:
                sh("osascript", "-e", f'tell application "{activate_name}" to activate', check=False)
                time.sleep(0.35)
                changed = read_text_fn() != focus_seed
                focus_changed += int(changed)
                focus_evidence[-1].update(changed=changed, outcome=st_f.get("outcome"),
                                          leftovers=st_f.get("imLeftoverCount"))
            else:
                leftover_total += int(st_f.get("imLeftoverCount", 0) or 0)
            if (mid_f.get("imPhase") == "stopped" and st_f.get("outcome") == "refused.focusChanged"
                    and st_f.get("currentInputSource") != DEBUG_IM_ID
                    and int(st_f.get("imLeftoverCount", 0) or 0) == 0):
                focus_passed += 1
        if known_focus_limit:
            focus_nothing_left = focus_changed == 0 and focus_tested == focus_req
        else:
            sh("osascript", "-e", f'tell application "{activate_name}" to activate', check=False)
            time.sleep(0.35)
            focus_nothing_left = read_text_fn() == focus_seed
        focus_stats = {
            "required": focus_req, "tested": focus_tested, "passed": focus_passed,
            "not_tested": focus_not_tested, "attempts": focus_attempts,
            "cap_hit": focus_tested < focus_req, "evidence": focus_evidence,
            "known_limit": known_focus_limit, "changed_rounds": focus_changed if known_focus_limit else None,
        }

        capsule = self.capsule_actions(read_text_fn, reset_doc_fn, rect)

        # 6. One-Undo (Cmd+Z once after a clean live take)
        reset_doc_fn()
        undo_status = self.do_take("mundo.aiff", "hold", True, hold_ms=1020)
        self.wait_putback()
        before_undo = read_text_fn()
        sh("osascript", "-e", f'tell application "{activate_name}" to activate', check=False); time.sleep(0.25)
        sh(self.vmtools, "cmd-key", "6")  # Cmd+Z
        time.sleep(0.45)
        after_undo = read_text_fn()
        undo_landed = (before_undo == expected_document(self.streams["mundo.aiff"]["final"], undo_status))
        one_undo_removed = undo_landed and not after_undo.strip()

        summary = {
            "surface": surface_name,
            "takes_pasted": f"{pasted_20}/20",
            "im_attached": f"{attached_20}/20",
            "im_attached_n": attached_20,
            "im_acked": f"{acked_20}/20",
            "im_acked_n": acked_20,
            "live_at_caret": f"{screen_changed_20}/20",
            "live_at_caret_n": screen_changed_20,
            "min_paint_columns": min_paint_columns if min_paint_columns != 999999 else -1,
            "preview_shown_during_takes": preview_shown_20,
            "attach_bounces_total": bounces_total,
            "leftover_count": leftover_total,
            "counts_20": counts_20,
            "whole_document": whole_document,
            "difference": mismatch(actual_20, expected),
            "actual_len": len(actual_20),
            "expected_len": expected_joined_len,
            "no_double_space": no_double_space,
            "clipboard_restored": (clip_after_20 == marker),
            "keyboard_restored_under_500ms": f"{kbd_ok_20}/20",
            "max_restore_ms": round(max_restore_ms, 2),
            "history_delta_20": h1 - h0,
            "cancels": cancel_stats,
            "cancels_ok": f"{cancel_passed}/{cancel_req}",
            "cancel_nothing_left": cancel_nothing_left,
            "cancel_clip_ok": cancel_clip_ok,
            "clicks": click_stats,
            "clicks_ok": f"{click_passed}/{click_req}",
            "click_leftover_count": click_leftover_count,
            "keys": key_stats,
            "keys_ok": f"{key_passed}/{key_req}",
            "key_leftover_count": key_leftover_count,
            "focus_steals": focus_stats,
            "focus_steals_ok": f"{focus_passed}/{focus_req}",
            "focus_nothing_left": focus_nothing_left,
            "capsule": capsule,
            "one_undo_removed": one_undo_removed,
            "delayed_starts_ok": (surface_name not in DELAY_SURFACES or
                                  self.delayed_starts(surface_name, rect, read_text_fn, reset_doc_fn)),
            "misses": misses,
        }
        print(f"M1_SURFACE[{surface_name}]:", json.dumps(summary), flush=True)
        cleanup_fn()
        return summary

    def wait_live_showing(self, min_wait=0.65, max_wait=1.7):
        """Wait until live words are acknowledged on screen (imAckCount >= 1) and at least min_wait elapsed."""
        t0 = time.time()
        while time.time() - t0 < max_wait:
            st = self.read_status()
            if (time.time() - t0) >= min_wait and int(st.get("imAckCount", 0) or 0) >= 1 and st.get("imPhase") == "showing":
                return True
            time.sleep(0.05)
        return False

    def run_l5_proof(self, surface_name, bundle_id, activate_name, setup_fn, read_primary_fn, reset_fn,
                     click_same_fn, click_other_fn, read_other_fn, cleanup_fn, rounds=10,
                     reset_other_fn=None, close_other_fn=None):
        """L5 proof: 10 same-field clicks, 10 other-field clicks, 10 mid-take keys.
        Counts a round ONLY if live words were confirmed showing at the cursor before the event;
        unattached attempts are reported as not_tested, never passed (cap 3x required tries).
        """
        ok_setup = setup_fn()
        if ok_setup is False:
            cleanup_fn()
            res = {"surface": surface_name, "status": "NOT RUN", "reason": "document did not open for editing"}
            print(f"L5_PROOF[{surface_name}]:", json.dumps(res), flush=True)
            return res

        marker = f"PriorL5-{surface_name}-{uuid.uuid4().hex[:6]}"
        max_tries = rounds * 3
        click_final = self.streams["mclick.aiff"]["final"]
        key_final = self.streams["mkey.aiff"]["final"]

        # 1. Mid-take clicks in the SAME field
        same_tested, same_passed, same_not_tested, same_attempts, same_leftover = 0, 0, 0, 0, 0
        while same_tested < rounds and same_attempts < max_tries:
            same_attempts += 1
            reset_fn()
            sh(self.vmtools, "set-clip", marker); time.sleep(0.08)
            self.prep("mclick.aiff", live=True)
            sh(self.vmtools, "double-tap-start")
            showing = self.wait_live_showing(min_wait=0.55, max_wait=1.85)
            if not showing:
                same_not_tested += 1
                with open(self.cancel_file, "w") as f:
                    f.write("1")
                time.sleep(0.25)
                self.wait_state("idle")
                self.wait_putback()
                continue
            same_tested += 1
            click_same_fn()
            time.sleep(0.28)
            mid = self.read_status()
            sh(self.vmtools, "tap-rcmd")
            time.sleep(0.45)
            end = self.wait_state("idle")
            self.wait_putback()
            txt = read_primary_fn()
            lo = int(end.get("imLeftoverCount", 0) or 0)
            has_draft = ("Click draft" in txt) or ("Click recovery" in txt and txt.count(click_final) == 0)
            if lo > 0 or has_draft:
                same_leftover += 1
            if mid.get("imPhase") == "stopped" and end.get("outcome") == "pasted" and txt == expected_document(click_final, end) and not has_draft and lo == 0:
                same_passed += 1

        # 2. Mid-take clicks in ANOTHER field (same app; Find box in Google Docs / VS Code)
        other_tested, other_passed, other_not_tested, other_attempts, other_leftover = 0, 0, 0, 0, 0
        other_pasted, other_refused = 0, 0
        while other_tested < rounds and other_attempts < max_tries:
            other_attempts += 1
            if reset_other_fn:
                reset_other_fn()
            else:
                reset_fn()
            sh(self.vmtools, "set-clip", marker); time.sleep(0.08)
            self.prep("mclick.aiff", live=True)
            sh(self.vmtools, "double-tap-start")
            showing = self.wait_live_showing(min_wait=0.55, max_wait=1.85)
            if not showing:
                other_not_tested += 1
                with open(self.cancel_file, "w") as f:
                    f.write("1")
                time.sleep(0.25)
                self.wait_state("idle")
                self.wait_putback()
                continue
            other_tested += 1
            click_other_fn()
            time.sleep(0.30)
            mid = self.read_status()
            sh(self.vmtools, "tap-rcmd")
            time.sleep(0.45)
            end = self.wait_state("idle")
            self.wait_putback()
            other_txt = read_other_fn()
            primary_txt = read_primary_fn()
            lo = int(end.get("imLeftoverCount", 0) or 0)
            has_draft = ("Click draft" in primary_txt) or ("Click recovery" in primary_txt) or ("Click draft" in other_txt)
            doc_clean = (primary_txt.strip() == "" and not has_draft and lo == 0)
            if not doc_clean:
                other_leftover += 1
            outcome = end.get("outcome", "")
            pasted_once_other = (outcome == "pasted" and other_txt == expected_document(click_final, end))
            refused_clean = (outcome == "refused.focusChanged" and other_txt.strip() == "")
            if pasted_once_other:
                other_pasted += 1
            elif refused_clean:
                other_refused += 1
            if mid.get("imPhase") == "stopped" and doc_clean and (pasted_once_other or refused_clean):
                other_passed += 1

        if close_other_fn:
            close_other_fn()

        # 3. Mid-take keys ('x' = keyCode 7)
        key_tested, key_passed, key_not_tested, key_attempts, key_leftover = 0, 0, 0, 0, 0
        while key_tested < rounds and key_attempts < max_tries:
            key_attempts += 1
            reset_fn()
            sh(self.vmtools, "set-clip", marker); time.sleep(0.08)
            self.prep("mkey.aiff", live=True)
            sh(self.vmtools, "double-tap-start")
            showing = self.wait_live_showing(min_wait=0.55, max_wait=1.85)
            if not showing:
                key_not_tested += 1
                with open(self.cancel_file, "w") as f:
                    f.write("1")
                time.sleep(0.25)
                self.wait_state("idle")
                self.wait_putback()
                continue
            key_tested += 1
            sh(self.vmtools, "key", "7")  # 'x'
            time.sleep(0.28)
            mid = self.read_status()
            sh(self.vmtools, "tap-rcmd")
            time.sleep(0.45)
            end = self.wait_state("idle")
            self.wait_putback()
            txt = read_primary_fn()
            lo = int(end.get("imLeftoverCount", 0) or 0)
            has_draft = ("Key draft" in txt) or ("Key recovery" in txt and txt.count(key_final) == 0)
            if lo > 0 or has_draft:
                key_leftover += 1
            if mid.get("imPhase") == "stopped" and end.get("outcome") == "pasted" and key_document_matches(surface_name, txt, key_final, end) and not has_draft and lo == 0:
                key_passed += 1

        same_stats = {"required": rounds, "tested": same_tested, "passed": same_passed, "not_tested": same_not_tested, "attempts": same_attempts, "cap_hit": same_tested < rounds}
        other_stats = {"required": rounds, "tested": other_tested, "passed": other_passed, "not_tested": other_not_tested, "attempts": other_attempts, "cap_hit": other_tested < rounds, "pasted_once": other_pasted, "refused_card": other_refused}
        key_stats = {"required": rounds, "tested": key_tested, "passed": key_passed, "not_tested": key_not_tested, "attempts": key_attempts, "cap_hit": key_tested < rounds}

        res = {
            "surface": surface_name,
            "same_field_clicks": same_stats,
            "same_field_leftover": same_leftover,
            "other_field_clicks": other_stats,
            "other_field_leftover": other_leftover,
            "mid_take_keys": key_stats,
            "key_leftover": key_leftover,
            "total_leftover": same_leftover + other_leftover + key_leftover,
            "pass": (same_tested == rounds and same_passed == rounds
                     and other_tested == rounds and other_passed == rounds
                     and key_tested == rounds and key_passed == rounds
                     and (same_leftover + other_leftover + key_leftover) == 0),
        }
        print(f"L5_PROOF[{surface_name}]:", json.dumps(res), flush=True)
        cleanup_fn()
        return res

    def run_m1_backup_cases(self, port):
        """Drives all 6 L2 backup-preview cases with live words ON."""
        results = {}
        te_doc = os.path.join(self.work_dir, "te-backup.txt")

        # 1. Secure Input
        open(te_doc, "w").write(""); sh("open", "-a", "TextEdit", te_doc); time.sleep(1.2)
        sh("osascript", "-e", 'tell application "TextEdit" to activate'); time.sleep(0.4)
        m = f"Prior-Sec-{uuid.uuid4().hex[:6]}"; sh(self.vmtools, "set-clip", m); time.sleep(0.1)
        sp = subprocess.Popen([self.vmtools, "secure-input"], stdout=subprocess.PIPE, text=True)
        sp.stdout.readline(); time.sleep(0.15)
        st = self.do_take("mbackup.aiff", "hold", True, hold_ms=850)
        sp.terminate(); sp.wait()
        results["secure_input"] = {
            "im_attached": st.get("imAttached"),
            "preview_shown": st.get("recordingPreviewSamples", 0) > 0,
            "outcome": st.get("outcome"),
            "kbd_ok": st.get("currentInputSource") != DEBUG_IM_ID,
            "clip_ok": sh(self.vmtools, "get-clip").stdout.strip() == m,
            "pass": (not st.get("imAttached") and st.get("recordingPreviewSamples", 0) > 0
                     and st.get("outcome") == "refused.password" and st.get("currentInputSource") != DEBUG_IM_ID),
        }

        # 2. Password field at key-down (Chrome web.html, Tab into password field BEFORE take)
        chr_dir = os.path.join(self.work_dir, "chr-pw-m1")
        shutil.rmtree(chr_dir, ignore_errors=True)
        subprocess.Popen([
            "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome",
            f"--user-data-dir={chr_dir}", "--no-first-run", "--no-default-browser-check",
            f"http://127.0.0.1:{port}/web.html",
        ], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        time.sleep(3.2)
        sh("osascript", "-e", 'tell application "Google Chrome" to activate'); time.sleep(0.5)
        sh(self.vmtools, "focus-textarea", "com.google.Chrome", check=False); time.sleep(0.3)
        sh(self.vmtools, "key", "48"); time.sleep(0.3)  # Tab to <input type="password">
        m = f"Prior-PW-{uuid.uuid4().hex[:6]}"; sh(self.vmtools, "set-clip", m); time.sleep(0.1)
        st = self.do_take("mbackup.aiff", "hold", True, hold_ms=650)
        results["password_field"] = {
            "im_attached": st.get("imAttached"),
            "outcome": st.get("outcome"),
            "kbd_ok": st.get("currentInputSource") != DEBUG_IM_ID,
            "clip_ok": sh(self.vmtools, "get-clip").stdout.strip() == m,
            "pass": (not st.get("imAttached") and st.get("outcome") in ("startRefused.password", "refused.password")
                     and st.get("currentInputSource") != DEBUG_IM_ID and sh(self.vmtools, "get-clip").stdout.strip() == m),
        }
        sh("pkill", "-9", "-f", "Google Chrome", check=False); time.sleep(0.4)

        # 3. Terminal
        sh("osascript", "-e", 'tell application "Terminal" to activate'); time.sleep(0.5)
        m = f"Prior-Term-{uuid.uuid4().hex[:6]}"; sh(self.vmtools, "set-clip", m); time.sleep(0.1)
        st = self.do_take("mbackup.aiff", "hold", True, hold_ms=850)
        results["terminal"] = {
            "im_attached": st.get("imAttached"),
            "preview_shown": st.get("recordingPreviewSamples", 0) > 0,
            "outcome": st.get("outcome"),
            "kbd_ok": st.get("currentInputSource") != DEBUG_IM_ID,
            "clip_ok": sh(self.vmtools, "get-clip").stdout.strip() == m,
            "pass": (not st.get("imAttached") and st.get("recordingPreviewSamples", 0) > 0
                     and st.get("outcome") == "refused.terminalOrRemote" and st.get("currentInputSource") != DEBUG_IM_ID),
        }

        # 4. Text selected at key-down (Cancel keeps selection; Finish pastes)
        open(te_doc, "w").write("Selected keep me.")
        sh("pkill", "-9", "-x", "TextEdit", check=False); time.sleep(0.3)
        sh("open", "-a", "TextEdit", te_doc); time.sleep(1.3)
        sh("osascript", "-e", 'tell application "TextEdit" to activate'); time.sleep(0.4)
        sh(self.vmtools, "cmd-key", "0"); time.sleep(0.2)  # Select All
        self.prep("mbackup.aiff", live=True)
        sh(self.vmtools, "double-tap-start"); time.sleep(0.65)
        mid_sel = self.read_status()
        with open(self.cancel_file, "w") as f:
            f.write("1")
        time.sleep(0.3)
        _ = self.wait_state("idle")
        sh(self.vmtools, "cmd-key", "1"); time.sleep(0.4)  # Save
        after_cancel_sel = open(te_doc).read()
        # Finish with selection replaces cleanly
        sh(self.vmtools, "cmd-key", "0"); time.sleep(0.2)
        st_sel = self.do_take("mbackup.aiff", "hold", True, hold_ms=850)
        self.wait_putback()
        sh(self.vmtools, "cmd-key", "1"); time.sleep(0.4)
        after_finish_sel = open(te_doc).read()
        results["text_selected"] = {
            "im_attached_cancel": mid_sel.get("imAttached"),
            "preview_shown_cancel": mid_sel.get("recordingPreviewSamples", 0) > 0,
            "selection_kept_on_cancel": (after_cancel_sel.strip() == "Selected keep me."),
            "im_attached_finish": st_sel.get("imAttached"),
            "preview_shown_finish": st_sel.get("recordingPreviewSamples", 0) > 0,
            "finish_pasted": (st_sel.get("outcome") == "pasted" and after_finish_sel == expected_document(self.streams["mbackup.aiff"]["final"], st_sel)),
            "pass": (not mid_sel.get("imAttached") and mid_sel.get("recordingPreviewSamples", 0) > 0
                     and after_cancel_sel.strip() == "Selected keep me."
                     and not st_sel.get("imAttached") and st_sel.get("outcome") == "pasted"
                     and after_finish_sel == expected_document(self.streams["mbackup.aiff"]["final"], st_sel)),
        }

        # 5. Japanese composition open at key-down (never switched, backup preview, Refusal 6)
        open(te_doc, "w").write("")
        sh("pkill", "-9", "-x", "TextEdit", check=False); time.sleep(0.3)
        sh("open", "-a", "TextEdit", te_doc); time.sleep(1.3)
        sh("osascript", "-e", 'tell application "TextEdit" to activate'); time.sleep(0.5)
        sh(self.vmtools, "select-im", "com.apple.inputmethod.Kotoeri.RomajiTyping")
        sh(self.vmtools, "select-im", "com.apple.inputmethod.Kotoeri.RomajiTyping.Japanese"); time.sleep(0.8)
        sh(self.vmtools, "key", "40"); time.sleep(0.2); sh(self.vmtools, "key", "0"); time.sleep(0.35)
        st_jp = self.do_take("mbackup.aiff", "hold", True, hold_ms=850)
        im_after_jp = sh(self.vmtools, "current-im").stdout.strip()
        sh(self.vmtools, "key", "36"); time.sleep(0.2)  # Commit Japanese composition
        sh(self.vmtools, "select-im", "com.apple.keylayout.ABC")
        sh(self.vmtools, "disable-im", "com.apple.inputmethod.Kotoeri.RomajiTyping.Japanese")
        sh(self.vmtools, "cmd-key", "1"); time.sleep(0.4)
        jp_text = open(te_doc).read()
        results["japanese_composing"] = {
            "im_attached": st_jp.get("imAttached"),
            "preview_shown": st_jp.get("recordingPreviewSamples", 0) > 0,
            "stayed_japanese": ("Kotoeri" in im_after_jp),
            "outcome": st_jp.get("outcome"),
            "jp_preserved": ("か" in jp_text),
            "pass": (not st_jp.get("imAttached") and st_jp.get("recordingPreviewSamples", 0) > 0
                     and "Kotoeri" in im_after_jp and st_jp.get("outcome") == "refused.composing" and "か" in jp_text),
        }

        # 6. Input method not enabled (disable Debug IM last, verify backup preview + normal paste, no pop-up)
        open(te_doc, "w").write("")
        sh("pkill", "-9", "-x", "TextEdit", check=False); time.sleep(0.3)
        sh("open", "-a", "TextEdit", te_doc); time.sleep(1.3)
        sh("osascript", "-e", 'tell application "TextEdit" to activate'); time.sleep(0.4)
        sh(self.vmtools, "disable-im", DEBUG_IM_ID); time.sleep(0.5)
        m = f"Prior-NoIM-{uuid.uuid4().hex[:6]}"; sh(self.vmtools, "set-clip", m); time.sleep(0.1)
        st_noim = self.do_take("mbackup.aiff", "hold", True, hold_ms=850)
        self.wait_putback()
        sh(self.vmtools, "cmd-key", "1"); time.sleep(0.4)
        noim_text = open(te_doc).read()
        results["im_not_enabled"] = {
            "im_enabled": st_noim.get("imEnabled"),
            "im_attached": st_noim.get("imAttached"),
            "preview_shown": st_noim.get("recordingPreviewSamples", 0) > 0,
            "outcome": st_noim.get("outcome"),
            "pasted_once": (noim_text == expected_document(self.streams["mbackup.aiff"]["final"], st_noim)),
            "clip_ok": (sh(self.vmtools, "get-clip").stdout.strip() == m),
            "pass": (not st_noim.get("imEnabled") and not st_noim.get("imAttached")
                     and st_noim.get("recordingPreviewSamples", 0) > 0
                     and st_noim.get("outcome") == "pasted"
                     and noim_text == expected_document(self.streams["mbackup.aiff"]["final"], st_noim)
                     and sh(self.vmtools, "get-clip").stdout.strip() == m),
        }

        sh("pkill", "-9", "-x", "TextEdit", check=False)
        print("M1_BACKUPS:", json.dumps(results))
        return results


def main():
    require_macos_vm()
    all_surfaces = [
        "TextEdit", "Notes", "Safari-textarea", "Safari-contenteditable",
        "Chrome-textarea", "Chrome-contenteditable", "VSCode", "LibreOffice",
        "GoogleDocs-Safari", "GoogleDocs-Chrome",
    ]
    parser = argparse.ArgumentParser()
    parser.add_argument("--app-bin", required=True, help="Path to Debug pFlow.app/Contents/MacOS/pFlow")
    parser.add_argument("--surfaces", default=",".join(all_surfaces),
                        help=f"Comma-separated surfaces from: {','.join(all_surfaces)}")
    parser.add_argument("--delayed-only", action="store_true",
                        help="Only first words after a pause, in TextEdit and Writer")
    parser.add_argument("--skip-backups", action="store_true")
    parser.add_argument("--backups-only", action="store_true")
    parser.add_argument("--l5-proof", action="store_true",
                        help="Run 10 same-field clicks, 10 other-field clicks, and 10 mid-take keys on the selected surfaces")
    parser.add_argument("--port", type=int, default=18791)
    args = parser.parse_args()

    selected = [] if args.backups_only else [s.strip() for s in args.surfaces.split(",") if s.strip()]
    if args.delayed_only:
        selected = DELAY_SURFACES
    unknown = [s for s in selected if s not in all_surfaces]
    if unknown:
        parser.error(f"Unknown surface(s): {', '.join(unknown)}. Allowed: {', '.join(all_surfaces)}")

    work_dir = tempfile.mkdtemp(prefix="pf13-mac-m1-")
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
            f.write(CE_HTML)
        with open(os.path.join(work_dir, "ce-real.html"), "w") as f:
            f.write(REAL_CE_HTML)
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

        sh("pkill", "-9", "-x", "pFlow", check=False)
        sh("pkill", "-9", "-x", "pFlow Dictation Debug", check=False)
        time.sleep(0.5)
        app_bundle = None
        marker_suffix = "/Contents/MacOS/"
        if marker_suffix in args.app_bin:
            cand = args.app_bin.split(marker_suffix, 1)[0]
            if cand.endswith(".app") and os.path.isdir(cand):
                app_bundle = cand
        if app_bundle:
            # Launch via LaunchServices so pFlow runs inside the logged-in Aqua GUI session
            # (processes spawned directly from SSH run in Background, where macOS 27 TISSelectInputSource
            # does not reliably switch frontmost Aqua apps' IMK servers).
            open_cmd = ["open", "-n", "-g", "-a", app_bundle]
            for k in (
                "PFLOW_REPLAY_NEXT_AUDIO",
                "PFLOW_VM_STATUS_FILE",
                "PFLOW_VM_LIVE_MODE_FILE",
                "PFLOW_VM_COPY_MODE_FILE",
                "PFLOW_VM_CANCEL_FILE",
            ):
                open_cmd += ["--env", f"{k}={env[k]}"]
            sh(*open_cmd)
        else:
            sys.exit("A Debug .app is required for Aqua launch")
        for _ in range(50):
            if os.path.exists(driver.status_file) and os.path.getsize(driver.status_file) > 0:
                st0 = driver.read_status()
                if st0.get("imConnected"):
                    break
            time.sleep(0.2)
        print("M1_INIT_STATUS:", json.dumps({
            "imEnabled": driver.read_status().get("imEnabled"),
            "imConnected": driver.read_status().get("imConnected"),
            "currentInputSource": driver.read_status().get("currentInputSource"),
        }))

        http_proc = subprocess.Popen(
            [sys.executable, "-m", "http.server", str(args.port), "--bind", "127.0.0.1", "--directory", work_dir],
            stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
        )
        time.sleep(0.4)

        te_doc = os.path.join(work_dir, "te-m1.txt")
        lo_doc = os.path.join(work_dir, "lo-m1.txt")
        vsc_doc = os.path.join(work_dir, "vsc-m1.txt")
        vsc_dir = os.path.join(work_dir, "vsc-data")
        chr_dir = os.path.join(work_dir, "chr-data")

        docs_copy_newline = set()

        def read_via_copy(app_name, slow=False):
            saved = sh(vmtools, "get-clip").stdout
            sh(vmtools, "set-clip", "")
            sh("osascript", "-e", f'tell application "{app_name}" to activate', check=False); time.sleep(0.45 if slow else 0.35)
            sh(vmtools, "cmd-key", "0"); time.sleep(0.35 if slow else 0.2)
            sh(vmtools, "cmd-key", "8"); time.sleep(0.45 if slow else 0.25)
            out = sh(vmtools, "get-clip").stdout
            sh(vmtools, "set-clip", saved)
            # Docs includes the final paragraph terminator even for a one-character
            # document. Remove exactly that transport newline only after calibration.
            if slow and app_name in docs_copy_newline and out.endswith("\n"):
                return out[:-1]
            return out

        def clear_via_select_delete(app_name, slow=False):
            sh("osascript", "-e", f'tell application "{app_name}" to activate', check=False); time.sleep(0.4 if slow else 0.3)
            sh(vmtools, "cmd-key", "0"); time.sleep(0.25 if slow else 0.15)
            sh(vmtools, "key", "51"); time.sleep(0.35 if slow else 0.2)  # Backspace
            sh(vmtools, "key", "124"); time.sleep(0.15 if slow else 0.1)  # Right Arrow collapses Google Docs' empty-doc \u00a0 selection

        def te_setup():
            open(te_doc, "w").write(""); sh("open", "-a", "TextEdit", te_doc); time.sleep(1.5)
            sh("osascript", "-e", 'tell application "TextEdit" to activate'); time.sleep(0.4)
        def te_read():
            sh("osascript", "-e", 'tell application "TextEdit" to activate'); time.sleep(0.25)
            sh(vmtools, "cmd-key", "1"); time.sleep(0.5); return open(te_doc).read()
        def te_reset():
            clear_via_select_delete("TextEdit")
            sh(vmtools, "cmd-key", "1"); time.sleep(0.3)

        def notes_setup():
            sh("pkill", "-9", "-x", "Notes", check=False); time.sleep(0.5)
            sh("osascript", "-e", 'tell application "Notes" to activate'); time.sleep(2.5)
            sh(vmtools, "cmd-key", "45"); time.sleep(1.2)  # Cmd+N new note
            rx, ry, rw, rh = [int(v) for v in driver.capture_rect("com.apple.Notes", mode="window").split(",")]
            sh(vmtools, "click-point", str(rx + int(rw * 0.68)), str(ry + min(220, rh // 2))); time.sleep(0.4)
            # Verify the note body actually accepts typing, then clear cleanly.
            sh(vmtools, "key", "7"); time.sleep(0.25)
            probe = read_via_copy("Notes")
            if "x" not in probe.lower():
                sh(vmtools, "cmd-key", "45"); time.sleep(1.0)
                sh(vmtools, "click-point", str(rx + int(rw * 0.68)), str(ry + min(220, rh // 2))); time.sleep(0.4)
            clear_via_select_delete("Notes")
        def notes_read():
            return read_via_copy("Notes")
        def notes_reset():
            sh("osascript", "-e", 'tell application "Notes" to activate'); time.sleep(0.3)
            sh(vmtools, "cmd-key", "45"); time.sleep(1.0)  # Fresh note
            rx, ry, rw, rh = [int(v) for v in driver.capture_rect("com.apple.Notes", mode="window").split(",")]
            sh(vmtools, "click-point", str(rx + int(rw * 0.68)), str(ry + min(220, rh // 2))); time.sleep(0.3)

        def saf_setup(page, kind):
            sh("pkill", "-9", "-x", "Safari", check=False); time.sleep(0.4)
            sh("open", "-a", "Safari", f"http://127.0.0.1:{args.port}/{page}"); time.sleep(2.5)
            sh("osascript", "-e", 'tell application "Safari" to activate'); time.sleep(0.6)
            sh(vmtools, "focus-textarea", "com.apple.Safari", kind, check=False); time.sleep(0.4)
            clear_via_select_delete("Safari")
        def saf_reset(kind):
            sh("osascript", "-e", 'tell application "Safari" to activate'); time.sleep(0.3)
            sh(vmtools, "cmd-key", "15"); time.sleep(1.0)  # Cmd+R
            sh(vmtools, "focus-textarea", "com.apple.Safari", kind, check=False); time.sleep(0.35)

        def chr_setup(page, kind):
            sh("pkill", "-9", "-f", "Google Chrome", check=False); time.sleep(0.4)
            shutil.rmtree(chr_dir, ignore_errors=True)
            subprocess.Popen([
                "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome",
                f"--user-data-dir={chr_dir}", "--no-first-run", "--no-default-browser-check",
                f"http://127.0.0.1:{args.port}/{page}",
            ], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
            time.sleep(3.5)
            sh("osascript", "-e", 'tell application "Google Chrome" to activate'); time.sleep(0.6)
            sh(vmtools, "focus-textarea", "com.google.Chrome", kind, check=False); time.sleep(0.4)
        def chr_reset(kind):
            sh("osascript", "-e", 'tell application "Google Chrome" to activate'); time.sleep(0.3)
            sh(vmtools, "cmd-key", "15"); time.sleep(1.0)
            sh(vmtools, "focus-textarea", "com.google.Chrome", kind, check=False); time.sleep(0.35)

        def gdoc_url():
            p = os.path.expanduser("~/gdoc-url.txt")
            if not os.path.exists(p):
                return None
            u = open(p).read().strip()
            return u if u else None

        def gdoc_verify_editable(app_name, bundle_id):
            rx, ry, rw, rh = [int(v) for v in driver.capture_rect(bundle_id, mode="window").split(",")]
            # Dismiss any first-run bubble (e.g., Chrome "Sign In to Chrome?") before clicking the page.
            sh(vmtools, "key", "53"); time.sleep(0.3)  # Escape
            for y_frac in (0.55, 0.45):
                sh(vmtools, "click-point", str(rx + rw // 2), str(ry + min(360, int(rh * y_frac))))
                time.sleep(0.5)
                clear_via_select_delete(app_name, slow=True)
                sh(vmtools, "key", "7")  # type 'x' probe
                time.sleep(0.35)
                probe = read_via_copy(app_name, slow=True)
                clear_via_select_delete(app_name, slow=True)
                if probe == "x\n":
                    docs_copy_newline.add(app_name)
                if probe in ("x", "x\n"):
                    return True
            return False

        def gdoc_saf_setup():
            u = gdoc_url()
            if not u:
                return False
            sh("pkill", "-9", "-x", "Safari", check=False); time.sleep(0.4)
            subprocess.run(["open", "-a", "Safari", u], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
            time.sleep(14.0)
            sh("osascript", "-e", 'tell application "Safari" to activate'); time.sleep(0.8)
            return gdoc_verify_editable("Safari", "com.apple.Safari")

        def gdoc_saf_cleanup():
            clear_via_select_delete("Safari", slow=True)
            time.sleep(1.5)
            sh("pkill", "-9", "-x", "Safari", check=False)

        def gdoc_chr_setup():
            u = gdoc_url()
            if not u:
                return False
            sh("pkill", "-9", "-f", "Google Chrome", check=False); time.sleep(0.4)
            shutil.rmtree(chr_dir, ignore_errors=True)
            # Use macOS system SOCKS proxy (no --host-resolver-rules infobar pushing the page down).
            subprocess.Popen([
                "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome",
                f"--user-data-dir={chr_dir}", "--no-first-run", "--no-default-browser-check", u,
            ], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
            time.sleep(10.0)
            sh("osascript", "-e", 'tell application "Google Chrome" to activate'); time.sleep(0.8)
            return gdoc_verify_editable("Google Chrome", "com.google.Chrome")

        def gdoc_chr_cleanup():
            clear_via_select_delete("Google Chrome", slow=True)
            time.sleep(1.5)
            sh("pkill", "-9", "-f", "Google Chrome", check=False)

        def vsc_setup():
            open(vsc_doc, "w").write(""); shutil.rmtree(vsc_dir, ignore_errors=True)
            subprocess.Popen([
                "/Applications/Visual Studio Code.app/Contents/MacOS/Code",
                f"--user-data-dir={vsc_dir}", "--disable-workspace-trust", "--skip-welcome", vsc_doc,
            ], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
            time.sleep(6.0)
            sh("osascript", "-e", 'tell application "Visual Studio Code" to activate', check=False); time.sleep(0.8)
            rx, ry, rw, rh = [int(v) for v in driver.capture_rect("com.microsoft.VSCode", mode="window").split(",")]
            sh(vmtools, "click-point", str(rx + int(rw * 0.65)), str(ry + min(220, rh // 2)))
            time.sleep(0.4)
        def vsc_read():
            sh("osascript", "-e", 'tell application "Visual Studio Code" to activate', check=False); time.sleep(0.3)
            sh(vmtools, "cmd-key", "1"); time.sleep(0.6); return open(vsc_doc).read()
        def vsc_reset():
            clear_via_select_delete("Visual Studio Code")
            sh(vmtools, "cmd-key", "1"); time.sleep(0.35)

        def lo_setup():
            open(lo_doc, "w").write("")
            subprocess.Popen([
                "/Applications/LibreOffice.app/Contents/MacOS/soffice",
                "--norestore", "--nologo", "--writer", lo_doc,
            ], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
            time.sleep(6.0)
            sh("osascript", "-e", 'tell application "LibreOffice" to activate', check=False); time.sleep(0.8)
        def lo_reset():
            clear_via_select_delete("LibreOffice")

        surface_specs = {
            "TextEdit": ("com.apple.TextEdit", "TextEdit", te_setup, te_read, te_reset,
                         lambda: sh("pkill", "-9", "-x", "TextEdit", check=False), "field"),
            "Notes": ("com.apple.Notes", "Notes", notes_setup, notes_read, notes_reset,
                      lambda: sh("pkill", "-9", "-x", "Notes", check=False), "window"),
            "Safari-textarea": ("com.apple.Safari", "Safari",
                                lambda: saf_setup("web.html", "ta"),
                                lambda: read_via_copy("Safari"),
                                lambda: saf_reset("ta"),
                                lambda: sh("pkill", "-9", "-x", "Safari", check=False), "field"),
            "Safari-contenteditable": ("com.apple.Safari", "Safari",
                                       lambda: saf_setup("ce-real.html", "ce"),
                                       lambda: (sh(vmtools, "focus-textarea", "com.apple.Safari", "ce", check=False), time.sleep(0.2), read_via_copy("Safari"))[2],
                                       lambda: saf_reset("ce"),
                                       lambda: sh("pkill", "-9", "-x", "Safari", check=False), "field"),
            "Chrome-textarea": ("com.google.Chrome", "Google Chrome",
                                lambda: chr_setup("web.html", "ta"),
                                lambda: read_via_copy("Google Chrome"),
                                lambda: chr_reset("ta"),
                                lambda: sh("pkill", "-9", "-f", "Google Chrome", check=False), "field"),
            "Chrome-contenteditable": ("com.google.Chrome", "Google Chrome",
                                       lambda: chr_setup("ce-real.html", "ce"),
                                       lambda: (sh(vmtools, "focus-textarea", "com.google.Chrome", "ce", check=False), time.sleep(0.2), read_via_copy("Google Chrome"))[2],
                                       lambda: chr_reset("ce"),
                                       lambda: sh("pkill", "-9", "-f", "Google Chrome", check=False), "field"),
            "VSCode": ("com.microsoft.VSCode", "Visual Studio Code", vsc_setup, vsc_read, vsc_reset,
                       lambda: sh("pkill", "-9", "-f", "Visual Studio Code", check=False), "window"),
            "LibreOffice": ("org.libreoffice.script", "LibreOffice", lo_setup,
                            lambda: read_via_copy("LibreOffice"), lo_reset,
                            lambda: sh("pkill", "-9", "-f", "soffice", check=False), "window"),
            "GoogleDocs-Safari": ("com.apple.Safari", "Safari", gdoc_saf_setup,
                                  lambda: read_via_copy("Safari", slow=True),
                                  lambda: clear_via_select_delete("Safari", slow=True),
                                  gdoc_saf_cleanup, "window"),
            "GoogleDocs-Chrome": ("com.google.Chrome", "Google Chrome", gdoc_chr_setup,
                                  lambda: (lambda r: (sh(vmtools, "click-point", str(r[0] + r[2] // 2), str(r[1] + min(360, int(r[3] * 0.55)))), time.sleep(0.25), read_via_copy("Google Chrome", slow=True))[2])([int(v) for v in driver.capture_rect("com.google.Chrome", mode="window").split(",")]),
                                  lambda: clear_via_select_delete("Google Chrome", slow=True),
                                  gdoc_chr_cleanup, "window"),
        }

        results = []
        if args.l5_proof:
            vsc_other_doc = os.path.join(work_dir, "vsc-m1-other.txt")
            for sname in selected:
                bid, act_name, setup_fn, read_fn, reset_fn, clean_fn, rmode = surface_specs[sname]
                if sname in ("Chrome-textarea", "Chrome-contenteditable", "Safari-textarea", "Safari-contenteditable"):
                    kind = "ta" if "textarea" in sname else "ce"
                    def _same(b=bid):
                        sh(vmtools, "click-field", b)
                    def _other(b=bid):
                        sh(vmtools, "click-other-field", b)
                    def _read_other(a=act_name):
                        return read_via_copy(a)
                    def _read_primary(a=act_name, b=bid, k=kind):
                        sh("osascript", "-e", f'tell application "{a}" to activate', check=False); time.sleep(0.25)
                        sh(vmtools, "focus-textarea", b, k, check=False); time.sleep(0.25)
                        return read_via_copy(a)
                    results.append(driver.run_l5_proof(sname, bid, act_name, setup_fn, _read_primary, reset_fn, _same, _other, _read_other, clean_fn))
                elif sname == "VSCode":
                    # One VS Code window: primary=editor (0.65*rw, 220), other field=Cmd+F Find input (rw-220, 82).
                    vsc_rect_box = [None]
                    def _vsc_l5_setup():
                        open(vsc_doc, "w").write("")
                        shutil.rmtree(vsc_dir, ignore_errors=True)
                        os.makedirs(os.path.join(vsc_dir, "User"), exist_ok=True)
                        with open(os.path.join(vsc_dir, "User", "settings.json"), "w") as sf:
                            json.dump({"workbench.startupEditor": "none"}, sf)
                        subprocess.Popen([
                            "/Applications/Visual Studio Code.app/Contents/MacOS/Code",
                            f"--user-data-dir={vsc_dir}", "--disable-workspace-trust", "--skip-welcome", vsc_doc,
                        ], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
                        time.sleep(6.0)
                        sh("osascript", "-e", 'tell application "Visual Studio Code" to activate', check=False); time.sleep(0.8)
                        rect = driver.capture_rect("com.microsoft.VSCode", mode="window")
                        vsc_rect_box[0] = [int(v) for v in rect.split(",")]
                        rx, ry, rw, rh = vsc_rect_box[0]
                        sh(vmtools, "click-point", str(rx + int(rw * 0.65)), str(ry + 220)); time.sleep(0.35)
                        sh(vmtools, "cmd-key", "3"); time.sleep(0.45)  # Open Find box (other field)
                        sh(vmtools, "click-point", str(rx + int(rw * 0.65)), str(ry + 220)); time.sleep(0.35)
                    def _vsc_click_same():
                        rx, ry, rw, rh = vsc_rect_box[0]
                        sh(vmtools, "click-point", str(rx + int(rw * 0.65)), str(ry + 220))
                    def _vsc_click_other():
                        rx, ry, rw, rh = vsc_rect_box[0]
                        sh(vmtools, "click-point", str(rx + rw - 220), str(ry + 82))
                    def _vsc_read_primary():
                        _vsc_click_same(); time.sleep(0.25); sh(vmtools, "cmd-key", "1"); time.sleep(0.45); return open(vsc_doc).read()
                    def _vsc_read_other():
                        return read_via_copy("Visual Studio Code")
                    def _vsc_l5_reset():
                        _vsc_click_other(); time.sleep(0.2); sh(vmtools, "cmd-key", "0"); time.sleep(0.15); sh(vmtools, "key", "51"); time.sleep(0.2)
                        _vsc_click_same(); time.sleep(0.2); clear_via_select_delete("Visual Studio Code"); sh(vmtools, "cmd-key", "1"); time.sleep(0.25)
                    results.append(driver.run_l5_proof(sname, bid, act_name, _vsc_l5_setup, _vsc_read_primary, _vsc_l5_reset, _vsc_click_same, _vsc_click_other, _vsc_read_other, clean_fn))
                elif sname in ("GoogleDocs-Chrome", "GoogleDocs-Safari"):
                    # Same-window other field: Google Docs' built-in Cmd+F Find input.
                    gdoc_rect_box = [None]
                    gdoc_find_pt = [None]
                    def _gdoc_same():
                        rx, ry, rw, rh = gdoc_rect_box[0]
                        sh(vmtools, "click-point", str(rx + rw // 2), str(ry + min(360, int(rh * 0.55))))
                    def _gdoc_locate_find(b=bid):
                        rx, ry, rw, rh = gdoc_rect_box[0]
                        _gdoc_same(); time.sleep(0.35)
                        sh(vmtools, "cmd-key", "3"); time.sleep(0.9)  # Open/focus Google Docs Find bar
                        raw = sh(vmtools, "find-gdoc-findbox", b, check=False).stdout.strip()
                        if "," in raw:
                            fx, fy = [int(v) for v in raw.split(",")]
                            if fx > 0 and fy > 0:
                                gdoc_find_pt[0] = (fx, fy)
                                sh(vmtools, "cmd-key", "0"); time.sleep(0.15)
                                sh(vmtools, "key", "51"); time.sleep(0.15)
                                return
                        # Safari does not expose Google Docs' inner DOM input via AX; probe the Find bar pixel directly.
                        sh(vmtools, "cmd-key", "0"); time.sleep(0.15)
                        sh(vmtools, "key", "51"); time.sleep(0.15)
                        sh(vmtools, "key", "6"); time.sleep(0.2)  # type 'z' into Find box
                        _gdoc_same(); time.sleep(0.3)
                        saved = sh(vmtools, "get-clip").stdout
                        found_pt = None
                        for x_frac in (0.65, 0.72):
                            for dy in (140, 165, 190, 215, 240):
                                cx, cy = rx + int(rw * x_frac), ry + dy
                                sh(vmtools, "click-point", str(cx), str(cy)); time.sleep(0.2)
                                sh(vmtools, "set-clip", "")
                                sh(vmtools, "cmd-key", "0"); time.sleep(0.15)
                                sh(vmtools, "cmd-key", "8"); time.sleep(0.2)
                                got = sh(vmtools, "get-clip").stdout.strip()
                                if got.lower() == "z":
                                    found_pt = (cx, cy)
                                    sh(vmtools, "key", "51"); time.sleep(0.15)
                                    break
                            if found_pt:
                                break
                        sh(vmtools, "set-clip", saved)
                        gdoc_find_pt[0] = found_pt or (rx + int(rw * 0.66), ry + 186)
                    def _gdoc_l5_setup(base_setup=setup_fn, b=bid):
                        ok = base_setup()
                        if not ok:
                            return False
                        gdoc_rect_box[0] = [int(v) for v in driver.capture_rect(b, mode="window").split(",")]
                        _gdoc_same(); time.sleep(0.35)
                        return True
                    def _gdoc_other():
                        fx, fy = gdoc_find_pt[0]
                        sh(vmtools, "click-point", str(fx), str(fy))
                    def _gdoc_read_primary(a=act_name):
                        _gdoc_same(); time.sleep(0.35)
                        return read_via_copy(a, slow=True)
                    def _gdoc_read_other(b=bid):
                        # Read Google Docs' Find box directly via AX first (no osascript activate that could blur Find);
                        # fall back to Cmd+A/Cmd+C without re-activating the app if AX returns empty.
                        for cmd in ("read-gdoc-findbox", "read-focused-ax"):
                            ax_val = sh(vmtools, cmd, b, check=False).stdout
                            if ax_val.strip():
                                return ax_val
                        saved = sh(vmtools, "get-clip").stdout
                        sh(vmtools, "set-clip", "")
                        sh(vmtools, "cmd-key", "0"); time.sleep(0.2)
                        sh(vmtools, "cmd-key", "8"); time.sleep(0.25)
                        out = sh(vmtools, "get-clip").stdout
                        sh(vmtools, "set-clip", saved)
                        return out
                    def _gdoc_l5_reset(a=act_name):
                        _gdoc_same(); time.sleep(0.35); clear_via_select_delete(a, slow=True)
                    def _gdoc_l5_reset_other(a=act_name, b=bid):
                        if gdoc_find_pt[0] is None:
                            _gdoc_locate_find(b)
                        else:
                            _gdoc_same(); time.sleep(0.25)
                            sh(vmtools, "cmd-key", "3"); time.sleep(0.55)
                            sh(vmtools, "cmd-key", "0"); time.sleep(0.15)
                            sh(vmtools, "key", "51"); time.sleep(0.15)
                        _gdoc_same(); time.sleep(0.35); clear_via_select_delete(a, slow=True)
                    def _gdoc_l5_close_other():
                        sh(vmtools, "key", "53"); time.sleep(0.25)
                        _gdoc_same(); time.sleep(0.3)
                    def _gdoc_l5_clean(base_clean=clean_fn):
                        sh(vmtools, "key", "53"); time.sleep(0.2)  # Close Find bar before leaving doc empty
                        base_clean()
                    results.append(driver.run_l5_proof(
                        sname, bid, act_name, _gdoc_l5_setup, _gdoc_read_primary, _gdoc_l5_reset,
                        _gdoc_same, _gdoc_other, _gdoc_read_other, _gdoc_l5_clean,
                        reset_other_fn=_gdoc_l5_reset_other, close_other_fn=_gdoc_l5_close_other,
                    ))
                else:
                    def _same(b=bid):
                        sh(vmtools, "click-field", b)
                    results.append(driver.run_l5_proof(sname, bid, act_name, setup_fn, read_fn, reset_fn, _same, _same, read_fn, clean_fn))
            l5_ok = (len(results) == len(selected)) and all(r.get("pass") for r in results)
            print("L5_OVERALL:", json.dumps({"l5_ok": l5_ok}), flush=True)
            if not l5_ok:
                sys.exit(1)
            return

        for sname in selected:
            bid, act_name, setup_fn, read_fn, reset_fn, clean_fn, rmode = surface_specs[sname]
            results.append(driver.run_m1_surface(sname, bid, act_name, setup_fn, read_fn, reset_fn, clean_fn, rect_mode=rmode,
                                                 delayed_only=args.delayed_only))
        if args.delayed_only:
            passed = all(r.get("delayed_starts_ok") for r in results)
            print("DELAY_OVERALL", passed, flush=True)
            sys.exit(0 if passed else 1)

        backups = None
        if not args.skip_backups:
            enabled_before = driver.read_status().get("imEnabled")
            try:
                backups = driver.run_m1_backup_cases(args.port)
            finally:
                if enabled_before:
                    sh(vmtools, "enable-im", DEBUG_IM_ID)

        gdoc_path = os.path.expanduser("~/gdoc-url.txt")
        gdoc_status = "PRESENT" if os.path.exists(gdoc_path) else "NOT RUN (~/gdoc-url.txt absent)"
        print("M1_GDOC:", gdoc_status)

        all_surfaces_ok = (len(results) == len(selected)) and all(
            r.get("status") != "NOT RUN"
            and r["takes_pasted"] == "20/20"
            and r["im_attached_n"] >= 19
            and r["im_acked_n"] >= 19
            and r["live_at_caret_n"] >= 19
            and r["preview_shown_during_takes"] <= 1
            and r["leftover_count"] == r["click_leftover_count"] == r["key_leftover_count"] == 0
            and r["whole_document"]
            and r["no_double_space"]
            and r["clipboard_restored"]
            and r["keyboard_restored_under_500ms"] == "20/20"
            and r["cancels"]["tested"] == r["cancels"]["required"]
            and r["cancels"]["passed"] == r["cancels"]["required"]
            and r["cancel_nothing_left"]
            and r["cancel_clip_ok"]
            and r["clicks"]["tested"] == r["clicks"]["required"]
            and r["clicks"]["passed"] == r["clicks"]["required"]
            and r["keys"]["tested"] == r["keys"]["required"]
            and r["keys"]["passed"] == r["keys"]["required"]
            and (r["focus_steals"]["known_limit"] or (
                r["focus_steals"]["tested"] == r["focus_steals"]["required"]
                and r["focus_steals"]["passed"] == r["focus_steals"]["required"]
                and r["focus_nothing_left"]
            ))
            and r["one_undo_removed"] and r["delayed_starts_ok"]
            and all(v["ok"] for v in r["capsule"].values())
            for r in results
        )
        backups_ok = True if backups is None else all(v["pass"] for v in backups.values())
        print("M1_OVERALL:", json.dumps({"all_surfaces_ok": all_surfaces_ok, "backups_ok": backups_ok, "tapLatency": driver.read_status().get("tapLatency")}), flush=True)
        if not (all_surfaces_ok and backups_ok):
            sys.exit(1)
    finally:
        if http_proc:
            http_proc.terminate()
        sh("pkill", "-9", "-x", "pFlow", check=False)
        sh("pkill", "-9", "-x", "pFlow Dictation Debug", check=False)
        shutil.rmtree(work_dir, ignore_errors=True)


if __name__ == "__main__":
    main()
