import Observation
import SwiftUI

@MainActor
@Observable
final class HUDModel {
    private struct Meter {
        var latest: Float = 0
        var trail = Array<Float>(repeating: 0, count: HUDModel.waveformSampleCount)

        mutating func push(_ sample: Float) {
            latest = sample
            trail = Array((trail + [sample]).suffix(HUDModel.waveformSampleCount))
        }
        mutating func reset() {
            self = Meter()
        }
    }
    private var meter = Meter()
    nonisolated static let waveformSampleCount = 32
    var level: Float {
        get { meter.latest }
        set { meter.latest = newValue }
    }
    var levels: [Float] {
        get { meter.trail }
        set { meter.trail = newValue }
    }
    var phase: HUDPhase = .listening

    /// Display text only: the end of a long transcript. History keeps it all.
    var partial: String = ""
    /// Live words stopped early, for example; shown in the preview header.
    var liveNote: String?
    /// Set for a whole take when Live text is on. Off keeps the waveform capsule.
    var livePreview = false
    /// Widest the preview may be on the current screen.
    var previewMaxWidth: CGFloat = HUDModel.previewWidth
    static let previewWidth: CGFloat = 380
    /// The app's Appearance choice for the preview; nil follows the system.
    var colorScheme: ColorScheme?
    /// The app's waveform choice and colour palette, read when the take starts.
    var waveformStyle: WaveformStyle = .wave
    var palette: ThemePalette = .pesh
    var device: String?

    var onConfirm: (() -> Void)?
    var onCancel: (() -> Void)?
    /// Finished words pFlow could not put in: shown with a Copy button until
    /// closed or the next take. The clipboard is written only when Copy is pressed.
    var copyOffer: String?
    var copied = false
    var onCopy: (() -> Void)?
    var onClose: (() -> Void)?
    /// Why the words did not go in, in one plain line on the card; nil when they did.
    var reason: String?
    /// This build is not trusted for Accessibility: the card says so and
    /// offers the one-press Grant.
    var needsAccessibility = false
    /// History is saved to disk. False when the History file could not be opened this launch: the
    /// words are kept only until pFlow quits, and the card says that, not "Saved in History".
    var historySaved = true
    /// The template formatting this take (or just turned on by voice): the capsule shows its name.
    var templateName: String?
    var onGrantAccessibility: (() -> Void)?

    /// A new take starts with no words or status from the previous one.
    func begin(device: String?, preview: Bool) {
        self.device = device
        livePreview = preview
        clearTakeText()
        phase = .listening
        meter.reset()
        let appearance = AppearanceSettings.shared
        colorScheme = appearance.mode.colorScheme
        waveformStyle = appearance.waveformStyle
        palette = appearance.palette
    }

    func clearTakeText() {
        (partial, copyOffer, liveNote, reason, templateName) = ("", nil, nil, nil, nil)
        copied = false
        needsAccessibility = false
    }

    func appendLevel(_ sample: Float) {
        meter.push(sample)
    }
}
