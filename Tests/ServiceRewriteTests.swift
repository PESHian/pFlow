import AppKit
import AVFoundation
import Foundation
import Testing
@testable import PFlow

struct ServiceRewriteTests {
    @Test func relayRetainsOpeningBuffersReportsOverflowAndResetsForANewTake() throws {
        let format = try #require(AVAudioFormat(standardFormatWithSampleRate: 16000, channels: 1))
        let opening = try #require(AVAudioPCMBuffer(pcmFormat: format, frameCapacity: 4))
        let second = try #require(AVAudioPCMBuffer(pcmFormat: format, frameCapacity: 4))
        let extra = try #require(AVAudioPCMBuffer(pcmFormat: format, frameCapacity: 4))
        let relay = AudioBufferRelay(maximumPending: 2)
        relay.receive(opening)
        relay.receive(second)
        relay.receive(extra)
        #expect(relay.dropped == 1)
        var received: [AVAudioPCMBuffer] = []
        relay.attach { received.append($0) }
        relay.receive(extra)
        #expect(received.count == 3)
        #expect(received[0] === opening && received[1] === second && received[2] === extra)
        relay.reset()
        #expect(relay.dropped == 0)
        relay.receive(second)
        #expect(received.count == 3)
        relay.attach { received.append($0) }
        #expect(received.count == 4 && received[3] === second)
    }

    @Test func deviceChangeWatchdogOnlyFlagsAnActiveUnpausedTakeWithoutNewAudio() {
        #expect(AudioCaptureService.shouldReportLoss(running: true, paused: false, rebuilding: false, before: 7, after: 7))
        #expect(!AudioCaptureService.shouldReportLoss(running: false, paused: false, rebuilding: false, before: 7, after: 7))
        #expect(!AudioCaptureService.shouldReportLoss(running: true, paused: true, rebuilding: false, before: 7, after: 7))
        #expect(!AudioCaptureService.shouldReportLoss(running: true, paused: false, rebuilding: true, before: 7, after: 7))
        #expect(!AudioCaptureService.shouldReportLoss(running: true, paused: false, rebuilding: false, before: 7, after: 8))
    }

    @Test func secureInputSessionLookupIgnoresMissingZeroAndUnrepresentablePIDs() {
        #expect(SecureInput.holder(in: [[:], ["kCGSSessionSecureInputPID": 0]]) == nil)
        let sessions: [[String: Any]] = [["kCGSSessionSecureInputPID": Int.max], ["kCGSSessionSecureInputPID": 4321]]
        #expect(SecureInput.holder(in: sessions) == 4321)
    }

    @Test func accessibilityCoordinatesKeepSecondaryDisplayOriginsAndCaretHeight() {
        #expect(FocusedWindow.appKitRect(CGRect(x: -1200, y: 100, width: 800, height: 500), primaryHeight: 1080)
                == CGRect(x: -1200, y: 480, width: 800, height: 500))
        #expect(FocusedWindow.appKitRect(CGRect(x: 30, y: 90, width: 1, height: 20), primaryHeight: 1080)
                == CGRect(x: 30, y: 970, width: 1, height: 20))
    }

    @Test func firstLetterCorrectionsPreserveSurroundingUnicodeAndExcludedWords() {
        let text = "🟣 nora met sora and Nora."
        #expect(DictionaryCorrection.correctFirstLetterMisses(in: text, terms: ["Mora"], excluding: ["sora"])
                == "🟣 Mora met sora and Mora.")
    }
}
