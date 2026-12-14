import AppKit
import Testing
@testable import PFlow

@MainActor
struct ClipboardSettingsTests {
    @Test func defaultsOffAndBothChoicesSurviveReload() {
        let scratch = ScratchDefaults("pflow.clipboard.tests")
        defer { withExtendedLifetime(scratch) {} }
        let defaults = scratch.defaults
        let settings = ClipboardSettings(defaults: defaults)
        #expect(!settings.copyDictation)
        settings.copyDictation = true
        #expect(ClipboardSettings(defaults: defaults).copyDictation)
        settings.copyDictation = false
        #expect(!ClipboardSettings(defaults: defaults).copyDictation)
    }

    @Test(arguments: [false, true]) func savedChoiceControlsWhatRemainsAfterPaste(_ on: Bool) async {
        let scratch = ScratchDefaults("clipboard.switch")
        ClipboardSettings(defaults: scratch.defaults).copyDictation = on
        let saved = ClipboardSettings(defaults: scratch.defaults)
        let board = NSPasteboard(name: .init("pflow.clipboard.tests.\(UUID())"))
        defer { board.releaseGlobally() }
        _ = PasteboardSnapshot.writeText("Earlier copy", to: board)
        let hold = ClipboardHold(pasteboard: board)
        let injector = TextInjector(pasteboard: board, spacing: CaretSpacing(), clipboardHold: hold)
        injector.copyToClipboard = { saved.copyDictation }
        injector.keysHeld = { false }
        injector.sendPaste = { true }
        injector.pasteFactsProvider = { _, _ in DeliveryFacts(keyDownApp: 100, frontApp: 100) }
        injector.caretReadProvider = { (nil, nil) }
        injector.currentFieldValueProvider = { nil }
        let outcome = await injector.deliver("Harbor lights.")
        #expect(outcome == .pasted)
        hold.flushNow()
        #expect(board.string(forType: .string) == (on ? "Harbor lights." : "Earlier copy"))
    }

    @Test func copyOffLeavesImageAndOtherRepresentationsUntouchedOnPasswordAndTerminalRefusals() async {
        let board = NSPasteboard(name: .init("pflow.clipboard.tests.\(UUID())"))
        defer { board.releaseGlobally() }
        let item = NSPasteboardItem()
        let image = NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: 2, pixelsHigh: 2,
                                     bitsPerSample: 8, samplesPerPixel: 4, hasAlpha: true,
                                     isPlanar: false, colorSpaceName: .deviceRGB, bytesPerRow: 0, bitsPerPixel: 0)!
        image.setColor(.red, atX: 0, y: 0)
        let png = image.representation(using: .png, properties: [:])!
        item.setData(png, forType: .png)
        item.setString("copied screenshot", forType: .string)
        _ = PasteboardSnapshot.write([item], to: board)
        let change = board.changeCount

        let injector = TextInjector(pasteboard: board)
        injector.copyToClipboard = { false }
        injector.keysHeld = { false }
        injector.pasteFactsProvider = { _, _ in
            DeliveryFacts(keyDownApp: 100, frontApp: 100, password: true)
        }
        let r1 = await injector.deliver("dictated fix")
        #expect(r1.isRefused(.password))
        #expect(board.changeCount == change)
        #expect(board.data(forType: .png) == png)
        #expect(board.string(forType: .string) == "copied screenshot")

        injector.pasteFactsProvider = { _, _ in
            DeliveryFacts(keyDownApp: 100, frontApp: 100, terminalOrRemote: .terminal)
        }
        let r2 = await injector.deliver("another fix")
        #expect(r2.isRefused(.terminalOrRemote))
        #expect(board.changeCount == change)
        #expect(board.string(forType: .string) == "copied screenshot")
    }

    @Test func copyOnPutsWordsOnClipboardEvenOnPasswordAndTerminalRefusals() async {
        let board = NSPasteboard(name: .init("pflow.clipboard.tests.\(UUID())"))
        defer { board.releaseGlobally() }
        _ = PasteboardSnapshot.writeText("previous", to: board)
        let injector = TextInjector(pasteboard: board)
        injector.copyToClipboard = { true }
        injector.keysHeld = { false }

        injector.pasteFactsProvider = { _, _ in
            DeliveryFacts(keyDownApp: 100, frontApp: 100, password: true)
        }
        let r1 = await injector.deliver("dictated password note")
        #expect(r1.isRefused(.password))
        #expect(board.string(forType: .string) == "dictated password note")

        injector.pasteFactsProvider = { _, _ in
            DeliveryFacts(keyDownApp: 100, frontApp: 100, terminalOrRemote: .terminal)
        }
        let r2 = await injector.deliver("dictated terminal note")
        #expect(r2.isRefused(.terminalOrRemote))
        #expect(board.string(forType: .string) == "dictated terminal note")
    }

    @Test func clipboardRouteCarriesFullLongUnicodeReport() async {
        let board = NSPasteboard(name: .init("pflow.clipboard.tests.\(UUID())"))
        defer { board.releaseGlobally() }
        let injector = TextInjector(pasteboard: board)
        injector.copyToClipboard = { true }
        injector.keysHeld = { false }
        injector.pasteFactsProvider = { _, _ in
            DeliveryFacts(keyDownApp: 100, frontApp: 200)
        }
        let text = String(repeating: "Officer Lee: café, VPN, 👩🏽‍💻.\nEvidence: 1404.\n", count: 2000)
        let result = await injector.deliver(text)
        #expect(result.isRefused(.focusChanged))
        #expect(board.string(forType: .string) == text)
    }
}

extension InjectionOutcome {
    func isRefused(_ refusal: DeliveryRefusal) -> Bool {
        if case .refused(let decision) = self { return decision.refusal == refusal }
        return false
    }
}
