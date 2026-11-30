import AppKit
import SwiftUI
import Testing
@testable import PFlow

/// Renders the live typing notes and Settings text to PNG files for a person
/// to look at. Runs only when PFLOW_SHOTS names a folder.
@MainActor
struct LiveInlineLooksTests {
    private static let folder = ProcessInfo.processInfo.environment["PFLOW_SHOTS"]

    /// `hosted` draws through AppKit (a window and cacheDisplay), which is
    /// what shows an AppKit text view inside the card; ImageRenderer skips those.
    private func save<V: View>(_ view: V, _ name: String, scheme: ColorScheme, hosted: Bool = false) throws {
        let framed = view.padding(16)
            .background(Color(nsColor: scheme == .dark ? NSColor(white: 0.12, alpha: 1) : NSColor(white: 0.94, alpha: 1)))
            .environment(\.colorScheme, scheme)
        let rep: NSBitmapImageRep
        if hosted {
            let host = NSHostingView(rootView: framed)
            host.appearance = NSAppearance(named: scheme == .dark ? .darkAqua : .aqua)
            host.frame = NSRect(origin: .zero, size: host.fittingSize)
            let window = NSWindow(contentRect: host.frame, styleMask: [.borderless], backing: .buffered, defer: false)
            window.appearance = host.appearance
            window.contentView = host
            defer { window.contentView = nil }
            host.layoutSubtreeIfNeeded()
            rep = try #require(host.bitmapImageRepForCachingDisplay(in: host.bounds))
            host.cacheDisplay(in: host.bounds, to: rep)
        } else {
            let renderer = ImageRenderer(content: framed)
            renderer.scale = 2
            let image = try #require(renderer.nsImage)
            rep = try #require(image.tiffRepresentation.flatMap(NSBitmapImageRep.init(data:)))
        }
        let data = try #require(rep.representation(using: .png, properties: [:]))
        try data.write(to: URL(fileURLWithPath: Self.folder!).appendingPathComponent("\(name)-\(scheme == .dark ? "dark" : "light").png"))
    }

    @Test(.enabled(if: folder != nil))
    func renderTypingNotesAndSettings() throws {
        for scheme in [ColorScheme.light, .dark] {
            for (index, (width, note)) in [(CGFloat(380), "Typing in TextEdit"), (288, "Stopped: cursor moved"),
                                           (288, "Can't type in this app"), (288, "Stopped: couldn't check"),
                                           (288, "Stopped: password field"), (288, "Typing in Microsoft PowerPoint")].enumerated() {
                let model = HUDModel()
                model.livePreview = true
                model.previewMaxWidth = width
                model.colorScheme = scheme
                model.partial = "The harbor opens at dawn and the boats go out"
                model.liveNote = note
                try save(RecordingHUDView(model: model), "note\(index)-\(Int(width))", scheme: scheme)
            }
            for phase in [HUDPhase.passwordField, .typingStopped, .typedTextLeft, .liveTextKept, .liveTextKeptTyped] {
                let model = HUDModel()
                model.phase = phase
                try save(RecordingHUDView(model: model), "compact-\(phase)", scheme: scheme)
                let card = HUDModel()
                card.livePreview = true
                card.colorScheme = scheme
                card.phase = phase
                card.partial = "The harbor opens at dawn"
                try save(RecordingHUDView(model: card), "card-\(phase)", scheme: scheme)
            }
            for engine in [TranscriptionEngine.apple, .whisper] {
                try save(LiveTextPicker(mode: .constant(.typeInApp), engine: engine).frame(width: 440),
                         "settings-type-\(engine)", scheme: scheme)
            }
            // The Copy card with the reason line, the Grant row and all of a long text.
            let long = HUDModel()
            long.livePreview = true
            long.colorScheme = scheme
            long.phase = .savedToHistory
            long.reason = InsertionBlock.accessibilityOff.reason
            long.needsAccessibility = true
            long.partial = (1...120).map { "fictional\($0)" }.joined(separator: " ")
            long.copyOffer = long.partial
            try save(RecordingHUDView(model: long), "card-copy-accessibility-long", scheme: scheme, hosted: true)
            let typing = HUDModel()
            typing.livePreview = true
            typing.colorScheme = scheme
            typing.liveNote = RecordingCoordinator.needsAccessibilityNote
            typing.needsAccessibility = true
            typing.partial = "The harbor opens at dawn and the boats go out"
            try save(RecordingHUDView(model: typing), "card-typing-needs-accessibility", scheme: scheme)
            let stopped = HUDModel()
            stopped.livePreview = true
            stopped.colorScheme = scheme
            stopped.phase = .typingStopped
            stopped.reason = LiveInlineOwnership.Stop.app.cardReason
            stopped.partial = "The harbor opens at dawn and the boats go out."
            stopped.copyOffer = stopped.partial
            try save(RecordingHUDView(model: stopped), "card-copy-app-changed", scheme: scheme, hosted: true)
        }
    }

    /// Every card and capsule state with the owner's settings (Custom AAAAAA
    /// on AAAAAA, Lines, System appearance), light and dark: the after-take
    /// header in words with its icon, the reason line, the Grant row and Copy.
    @Test(.enabled(if: folder != nil))
    func renderEveryStateWithTheOwnersSettings() throws {
        let gray = ThemePalette(primary: ThemeColor(hex: "AAAAAA")!, secondary: ThemeColor(hex: "AAAAAA")!)
        let levels = (0..<HUDModel.waveformSampleCount).map { Float(0.2 + 0.6 * abs(sin(Double($0) * 0.7))) }
        let words = "The harbor opens at dawn and the boats go out past the lighthouse before the fog lifts."
        func owners(_ phase: HUDPhase, card: Bool) -> HUDModel {
            let model = HUDModel()
            model.phase = phase
            model.palette = gray
            model.waveformStyle = .lines
            model.levels = levels
            model.colorScheme = nil
            model.livePreview = card
            return model
        }
        let after: [(String, HUDPhase, String?, Bool, Bool)] = [
            ("other-window", .typingStopped, LiveInlineOwnership.Stop.otherWindow.cardReason, true, false),
            ("permission", .typingStopped, LiveInlineOwnership.Stop.permission.cardReason, true, true),
            ("saved-app-changed", .savedToHistory, InsertionBlock.appChanged.reason, true, false),
            ("saved-accessibility-off", .savedToHistory, InsertionBlock.accessibilityOff.reason, true, true),
            ("on-clipboard", .copied, RecordingCoordinator.onClipboardNote, true, false),
            ("kept", .liveTextKept, RecordingCoordinator.keptNote, true, false),
            ("kept-typed", .liveTextKeptTyped, RecordingCoordinator.keptTypedNote, true, false),
            ("paste-unconfirmed", .pasteUnconfirmed, nil, false, false),
            ("password", .passwordField, RecordingCoordinator.passwordNote, false, false),
            ("start-failed", .failed, RecordingCoordinator.startFailedNote, false, false),
            ("typed-left", .typedTextLeft, RecordingCoordinator.typedLeftNote, false, false),
        ]
        for scheme in [ColorScheme.light, .dark] {
            for (name, phase, reason, copy, grant) in after {
                let model = owners(phase, card: true)
                model.reason = reason
                model.needsAccessibility = grant
                model.partial = words
                if copy { model.copyOffer = words }
                try save(RecordingHUDView(model: model), "owner-card-\(name)", scheme: scheme, hosted: true)
            }
            let listening = owners(.listening, card: true)
            listening.partial = words
            try save(RecordingHUDView(model: listening), "owner-card-listening", scheme: scheme, hosted: true)
            let noted = owners(.listening, card: true)
            noted.partial = words
            noted.liveNote = LiveInlineOwnership.Stop.otherWindow.stoppedNote
            try save(RecordingHUDView(model: noted), "owner-card-listening-stopped", scheme: scheme, hosted: true)
            for phase in [HUDPhase.transcribing, .cleaning, .restarting] {
                let working = owners(phase, card: true)
                working.partial = words
                try save(RecordingHUDView(model: working), "owner-card-\(phase)", scheme: scheme, hosted: true)
            }
            for phase: HUDPhase in [.listening, .confirmCancel, .transcribing, .cleaning, .restarting, .copied, .pasteUnconfirmed,
                                    .savedToHistory, .failed, .liveTextKept, .liveTextKeptTyped, .passwordField, .typingStopped, .typedTextLeft] {
                try save(RecordingHUDView(model: owners(phase, card: false)), "owner-capsule-\(phase)", scheme: scheme, hosted: true)
            }
        }
    }

    /// 0.3.22 (owner 2026-11-03): the capsule naming the template while it formats and when a take
    /// turned it on by voice, the card's header while a template formats, the Templates screen with what
    /// to say beside each round button, and the editor's labels, filled (General notes) and empty.
    @Test(.enabled(if: folder != nil))
    func renderTemplateStatesWithTheOwnersSettings() throws {
        let gray = ThemePalette(primary: ThemeColor(hex: "AAAAAA")!, secondary: ThemeColor(hex: "AAAAAA")!)
        let words = "The harbor opens at dawn and the boats go out past the lighthouse before the fog lifts."
        func owners(_ phase: HUDPhase, _ name: String?, card: Bool) -> HUDModel {
            let model = HUDModel()
            model.phase = phase
            model.palette = gray
            model.waveformStyle = .lines
            model.colorScheme = nil
            model.livePreview = card
            model.templateName = name
            if card { model.partial = words }
            return model
        }
        let field = DictationTemplate(name: "Field notes", sections: [ReportSection(title: "Notes")])
        for scheme in [ColorScheme.light, .dark] {
            for (shot, phase, name) in [("formatting", HUDPhase.cleaning, "General notes"), ("on", .templateOn, "General notes"),
                                        ("formatting-long-name", .cleaning, "Quarterly maintenance visit summary for the north building")] {
                try save(RecordingHUDView(model: owners(phase, name, card: false)), "template-capsule-\(shot)", scheme: scheme, hosted: true)
            }
            try save(RecordingHUDView(model: owners(.cleaning, "General notes", card: true)), "template-card-formatting", scheme: scheme, hosted: true)
            let store = TemplateStore(defaults: UserDefaults(suiteName: "pflow.shots.templates.\(UUID().uuidString)")!)
            // The owner's example (2026-11-07): General notes, Detailed notes and Fine tuning note.
            store.save(DictationTemplate(name: "Detailed notes", sections: [ReportSection(title: "Notes")]))
            store.save(DictationTemplate(name: "Fine tuning note", sections: [ReportSection(title: "Changes")]))
            store.activeID = store.templates.first?.id
            let about = AboutYouStore(defaults: UserDefaults(suiteName: "pflow.shots.aboutyou.\(UUID().uuidString)")!)
            try save(TemplatesPage(store: store, aboutYou: about, onBack: {}).frame(width: 460, height: 700), "templates-screen", scheme: scheme, hosted: true)
            let twins = TemplateStore(defaults: UserDefaults(suiteName: "pflow.shots.templates.\(UUID().uuidString)")!)
            twins.save(DictationTemplate(name: "General notes", sections: [ReportSection(title: "Notes")]))
            try save(TemplatesPage(store: twins, aboutYou: about, onBack: {}).frame(width: 460, height: 620), "templates-screen-shared-name", scheme: scheme, hosted: true)
            // Fictional details.
            let you = AboutYou(name: "Officer Sam Rivera", jobTitle: "Patrol officer", idNumber: "Badge 4471", organization: "Maple Hollow Police Department",
                               team: "Night shift", people: "Sgt. Lee Park, Dr. Amy Chen", places: "Elm Street, Pine Valley", workWords: "Narcan, Code 3",
                               howReportsRead: "Past tense. Short sentences.")
            try save(AboutYouEditor(draft: you, onSave: { _ in }, onCancel: {}).frame(width: 460, height: 1180), "about-you", scheme: scheme, hosted: true)
            about.save(you)
            try save(TemplatesPage(store: store, aboutYou: about, onBack: {}).frame(width: 460, height: 700), "templates-screen-about-you", scheme: scheme, hosted: true)
            let event = DictationTemplate(name: "Event report", sections: [
                ReportSection(title: "Reporting officer", fill: SectionFill.aboutYou.rawValue),
                ReportSection(title: "Written", fill: SectionFill.today.rawValue),
                ReportSection(title: "Narrative", includeFullDictation: true)])
            try save(TemplateEditor(draft: event, aboutYouIsEmpty: true, onSave: { _ in }, onCancel: {}).frame(width: 460, height: 1100),
                     "template-editor-about-you", scheme: scheme, hosted: true)
            try save(TemplateEditor(draft: .general, others: [field], onSave: { _ in }, onCancel: {}).frame(width: 460, height: 1620),
                     "template-editor-filled", scheme: scheme, hosted: true)
            try save(TemplateEditor(draft: DictationTemplate(name: "", sections: [ReportSection(title: "")]), onSave: { _ in }, onCancel: {})
                        .frame(width: 460, height: 920), "template-editor-empty", scheme: scheme, hosted: true)
            try save(TemplateEditor(draft: DictationTemplate(name: "General notes", sections: [ReportSection(title: "Notes")]), others: [.general],
                                    onSave: { _ in }, onCancel: {}).frame(width: 460, height: 330),
                     "template-editor-shared-name", scheme: scheme, hosted: true)
        }
    }

    /// The recording capsule in every phase, both waveform styles, every
    /// built-in palette and a custom one, light and dark: one solid black
    /// control with a hairline outline in the palette, one size. Reduce
    /// Transparency is not a branch any more, so it renders the same.
    @Test(.enabled(if: folder != nil))
    func renderCapsuleInEveryPhase() throws {
        let phases: [HUDPhase] = [.listening, .confirmCancel, .transcribing, .cleaning, .copied, .pasteUnconfirmed,
                                  .savedToHistory, .failed, .restarting, .liveTextKept, .liveTextKeptTyped,
                                  .passwordField, .typingStopped, .typedTextLeft]
        let palettes: [(String, ThemePalette)] = [
            ("pesh", .pesh), ("aurora", .aurora), ("solar", .solar),
            ("custom", ThemePalette(primary: ThemeColor(hex: "3366FF")!, secondary: ThemeColor(hex: "FF3366")!)),
        ]
        let levels = (0..<HUDModel.waveformSampleCount).map { Float(0.2 + 0.6 * abs(sin(Double($0) * 0.7))) }
        for scheme in [ColorScheme.light, .dark] {
            for (name, palette) in palettes {
                for style in WaveformStyle.allCases {
                    for phase in name == "pesh" ? phases : [.listening, .transcribing, .copied] {
                        let model = HUDModel()
                        model.phase = phase
                        model.waveformStyle = style
                        model.palette = palette
                        model.levels = levels
                        try save(RecordingHUDView(model: model), "capsule-\(name)-\(style.rawValue)-\(phase)", scheme: scheme, hosted: true)
                    }
                }
            }
        }
    }
}
