/// Shared by Settings, the menu bar and the template editor.
enum SwitchText: CaseIterable {
    case sounds, login, dock, menuBar, clipboard, cleanup, log, bold, bullets, summary, live

    var title: String { copy.title }
    var line: String { copy.line }
    func state(_ on: Bool) -> String { on ? "On" : "Off" }

    private var copy: (title: String, line: String) {
        switch self {
        case .sounds:
            ("Play a sound when recording starts and ends",
             "On: you hear a short sound each time. Off: no sound.")
        case .login:
            ("Open pFlow when I log in",
             "On: pFlow opens automatically. Off: you open it yourself.")
        case .dock:
            ("Keep the pFlow icon in the Dock",
             "On: pFlow appears in the Dock. Off: the Dock icon is hidden.")
        case .menuBar:
            ("Keep the pFlow icon in the menu bar",
             "On: pFlow appears in the menu bar. Off: the menu bar icon is hidden.")
        case .clipboard:
            ("Keep my words on the clipboard after pasting",
             "On: you can paste your words again. Off: you keep what you copied before.")
        case .cleanup:
            ("Tidy up my words after I stop talking",
             "On: Apple Intelligence helps with punctuation and lists. Off: pFlow skips this step.")
        case .log:
            ("Keep a log to help solve problems",
             "On: pFlow logs what it does, never your words. Off: pFlow deletes the log and stops saving it.")
        case .bold:
            ("Make report headings bold",
             "On: headings appear in bold where supported. Off: pFlow adds no bold formatting.")
        case .bullets:
            ("Put a bullet before each item in this section",
             "On: each item gets a bullet. Off: pFlow adds no bullets.")
        case .summary:
            ("Shorten this section to the main points",
             "On: pFlow asks for a short summary. Off: it asks for all relevant details.")
        case .live:
            ("Show words while I talk",
             "On: words appear at the cursor or in a backup preview. Off: words appear after you stop talking.")
        }
    }
}
