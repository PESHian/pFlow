import SwiftUI

/// Shared colors and dimensions for pFlow windows.
enum Theme {
    // Space within controls, then between groups.
    static let tightGap: CGFloat = 4
    static let rowGap: CGFloat = 8
    static let rowInset: CGFloat = 12
    static let cardInset: CGFloat = 16
    static let pageInset: CGFloat = 20
    static let sectionGap: CGFloat = 28

    static let controlCorner: CGFloat = 8
    static let cardCorner: CGFloat = 12
    static let windowCorner: CGFloat = 16

    // Card materials follow the current macOS appearance.
    static let cardFill = Color(nsColor: NSColor(name: nil) { appearance in
        appearance.bestMatch(from: [.darkAqua, .aqua]) == .darkAqua
            ? NSColor(srgbRed: 0.102, green: 0.082, blue: 0.149, alpha: 0.85)
            : NSColor.white.withAlphaComponent(0.78)
    })
    static let cardOutline = Color.primary.opacity(0.10)
    static let controlOutline = Color.primary.opacity(0.14)
    static let hoverFill = Color.primary.opacity(0.06)
    static let switchTrackContrast = Color.primary.opacity(0.38)
    static let switchTrack = Color.primary.opacity(0.22)

    // A person's palette supplies the brand colors; take outcomes stay fixed.
    @MainActor static var gradient: LinearGradient { AppearanceSettings.shared.palette.gradient }
    @MainActor static var accent: Color { AppearanceSettings.shared.palette.primary.color }
    static let completionTint = Color(red: 0.20, green: 0.68, blue: 0.45)
    static let captureTint = Color(red: 0.90, green: 0.29, blue: 0.35)
}

/// The fill and border travel together on cards, text fields and row controls.
struct PeshSurface: ViewModifier {
    var radius: CGFloat = Theme.cardCorner
    var fill: Color = Theme.cardFill
    var border: Color = Theme.cardOutline
    var borderWidth: CGFloat = 1

    func body(content: Content) -> some View {
        let outline = RoundedRectangle(cornerRadius: radius, style: .continuous)
        content.background { outline.fill(fill) }
            .overlay { outline.strokeBorder(border, lineWidth: borderWidth) }
    }
}

struct Card<Content: View>: View {
    private let inset: CGFloat
    private let contents: Content

    init(padding: CGFloat = Theme.cardInset, @ViewBuilder content: () -> Content) {
        inset = padding
        contents = content()
    }

    var body: some View {
        contents.padding(inset).frame(maxWidth: .infinity, alignment: .leading)
            .modifier(PeshSurface(borderWidth: 0.75))
    }
}

struct SectionLabel: View {
    private let caption: String
    init(_ text: String) { caption = text.uppercased() }

    var body: some View {
        Text(caption).foregroundStyle(.tertiary)
            .peshText(10, .medium, design: .monospaced).tracking(2)
    }
}

extension Theme {
    /// How much larger the person asked text to be (System Settings >
    /// Accessibility > Display > Text size, per app). The page's point sizes
    /// are multiplied by this, so every row must still fit at the largest.
    static func textScale(_ size: DynamicTypeSize) -> CGFloat {
        switch size {
        case .xSmall: 0.85
        case .small: 0.9
        case .medium: 0.95
        case .large: 1
        case .xLarge: 1.1
        case .xxLarge: 1.2
        case .xxxLarge: 1.3
        case .accessibility1: 1.45
        case .accessibility2: 1.6
        case .accessibility3: 1.8
        case .accessibility4: 2
        case .accessibility5: 2.2
        @unknown default: 1
        }
    }
}

/// A point size that follows the person's text size setting.
private struct ScaledText: ViewModifier {
    let size: CGFloat
    let weight: Font.Weight
    let design: Font.Design
    @Environment(\.dynamicTypeSize) private var typeSize

    func body(content: Content) -> some View {
        content.font(.system(size: size * Theme.textScale(typeSize), weight: weight, design: design))
    }
}

extension View {
    /// Text at `size` points at the normal text size, larger when the person asked for larger text.
    func peshText(_ size: CGFloat, _ weight: Font.Weight = .regular, design: Font.Design = .default) -> some View {
        modifier(ScaledText(size: size, weight: weight, design: design))
    }
}

/// One choice among a few shown side by side, the look of the palette and
/// waveform tiles. It shrinks with the window: the label wraps instead of
/// holding a width, so a row of tiles never grows wider than its column.
struct ChoiceTile: View {
    let title: String
    let selected: Bool
    let action: () -> Void

    var body: some View {
        Button(action: action) {
            Text(title)
                .peshText(11, .medium)
                .multilineTextAlignment(.center)
                .fixedSize(horizontal: false, vertical: true)
                .padding(10)
                .frame(maxWidth: .infinity, maxHeight: .infinity)
                .background(Theme.cardFill, in: RoundedRectangle(cornerRadius: 9))
                .overlay(RoundedRectangle(cornerRadius: 9)
                    .strokeBorder(selected ? Theme.accent : Theme.cardOutline, lineWidth: 1))
                .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .accessibilityAddTraits(selected ? .isSelected : [])
    }
}

struct PrimaryButtonStyle: ButtonStyle {
    func makeBody(configuration: Configuration) -> some View {
        configuration.label.modifier(PeshButtonFace(solid: true, pressed: configuration.isPressed))
            .animation(.easeOut(duration: 0.12), value: configuration.isPressed)
    }
}

struct GhostButtonStyle: ButtonStyle {
    func makeBody(configuration: Configuration) -> some View {
        configuration.label.modifier(PeshButtonFace(solid: false, pressed: configuration.isPressed))
    }
}

private struct PeshButtonFace: ViewModifier {
    var solid: Bool
    var pressed: Bool

    func body(content: Content) -> some View {
        let color: Color = solid ? .primary.opacity(pressed ? 0.75 : 0.9)
            : (pressed ? Theme.hoverFill : Theme.cardFill)
        content.peshText(13, solid ? .semibold : .medium)
            .frame(maxWidth: .infinity).padding(.vertical, 9)
            .foregroundStyle(solid ? Color(nsColor: .windowBackgroundColor) : .primary)
            .modifier(PeshSurface(radius: Theme.controlCorner, fill: color,
                                  border: solid ? .clear : Theme.cardOutline))
            .contentShape(Rectangle())
    }
}

/// The app's on/off switch: green track with a white knob when on, grey when off.
/// macOS draws an "on" switch grey whenever its window is not in front, which
/// in dark mode looks exactly like "off". This one looks the same either way.
struct PeshSwitchStyle: ToggleStyle {
    let title: String
    func makeBody(configuration: Configuration) -> some View {
        PeshSwitch(configuration: configuration, title: title)
    }
}

private struct PeshSwitch: View {
    let configuration: ToggleStyleConfiguration
    let title: String
    @Environment(\.isEnabled) private var isEnabled
    @Environment(\.colorSchemeContrast) private var contrast
    @Environment(\.labelsVisibility) private var labels

    var body: some View {
        HStack(spacing: Theme.rowGap) {
            if labels != .hidden { configuration.label }
            Button {
                withAnimation(.easeOut(duration: 0.15)) { configuration.isOn.toggle() }
            } label: { track }
                .buttonStyle(.plain)
        }
        .accessibilityRepresentation {
            Toggle(title, isOn: configuration.$isOn)
                .toggleStyle(.switch)
                .accessibilityLabel(title)
        }
    }

    private var track: some View {
        let on = configuration.isOn
        let strong = contrast == .increased
        return Capsule()
            .fill(on ? Theme.completionTint : (strong ? Theme.switchTrackContrast : Theme.switchTrack))
            .overlay(Capsule().strokeBorder(strong ? Color.primary.opacity(0.7) : Theme.cardOutline,
                                            lineWidth: strong ? 1 : 0.5))
            .overlay(alignment: on ? .trailing : .leading) {
                Circle().fill(.white)
                    .overlay(Circle().strokeBorder(Color.black.opacity(strong ? 0.5 : 0.12), lineWidth: 0.5))
                    .shadow(color: .black.opacity(0.25), radius: 1, y: 0.5)
                    .frame(width: 18, height: 18)
                    .padding(2)
            }
            .frame(width: 40, height: 22)
            .opacity(isEnabled ? 1 : 0.45)
            .contentShape(Capsule())
    }
}
