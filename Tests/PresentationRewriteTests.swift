import AppKit
import Testing
@testable import PFlow

@MainActor
struct PresentationRewriteTests {
    @Test func beginningATakeDropsPrivateTextButKeepsHistoryAvailability() {
        let model = HUDModel()
        model.partial = "Fictional private words"
        model.copyOffer = "Fictional full take"
        model.liveNote = "Stopped"
        model.reason = "Could not insert"
        model.templateName = "Fictional template"
        model.needsAccessibility = true
        model.copied = true
        model.phase = .failed
        model.historySaved = false
        model.appendLevel(1)
        model.begin(device: "Fictional microphone", preview: true)
        #expect(model.partial.isEmpty && model.copyOffer == nil)
        #expect(model.liveNote == nil && model.reason == nil && model.templateName == nil)
        #expect(!model.copied && !model.needsAccessibility)
        #expect(!model.historySaved)
        #expect(model.phase == .listening && model.livePreview)
        #expect(model.device == "Fictional microphone")
        #expect(model.level == 0 && model.levels.count == HUDModel.waveformSampleCount && model.levels.allSatisfy { $0 == 0 })
    }

    @Test func meterKeepsOnlyTheLatestSamplesInTimeOrder() {
        let model = HUDModel()
        for sample in 0..<65 { model.appendLevel(Float(sample)) }
        #expect(model.levels == Array((65 - HUDModel.waveformSampleCount)..<65).map(Float.init))
        #expect(model.level == 64)
        // A restored or test model with no samples must not trap on a meter update.
        model.levels = []
        model.appendLevel(0.5)
        #expect(model.levels == [0.5])
    }

    @Test func startingTheNextTakeCancelsThePriorHide() async throws {
        let scratch = ScratchDefaults("pflow.ui-rewrite")
        let board = NSPasteboard(name: .init("pflow.ui-rewrite.\(UUID().uuidString)"))
        let controller = HUDController(pasteboard: board, defaults: scratch.defaults)
        controller.show(device: nil, livePreview: true)
        controller.offerCopy("Fictional earlier take")
        controller.hide(after: 0.01)
        controller.show(device: nil, livePreview: true)
        controller.setPartial("Fictional next take")
        try await Task.sleep(for: .milliseconds(100))
        #expect(controller.panelForTesting?.isVisible == true)
        #expect(controller.model.partial == "Fictional next take")
        controller.hide(after: 0)
        #expect(controller.model.partial.isEmpty && controller.model.copyOffer == nil)
    }

    @Test func onlyWorkingPhasesProduceMeterOrProgress() {
        for phase in [HUDPhase.listening, .confirmCancel] {
            #expect(phase.recordsSpeech && !phase.processesSpeech)
        }
        for phase in [HUDPhase.transcribing, .cleaning, .confirmStop] {
            #expect(phase.processesSpeech && !phase.recordsSpeech)
        }
        for phase in [HUDPhase.failed, .copied, .savedToHistory, .restarting, .templateOn, .passwordField] {
            #expect(!phase.recordsSpeech && !phase.processesSpeech)
        }
    }
}
