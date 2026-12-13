import Foundation
import Testing
@testable import PFlow

struct MenuBarMenuTests {
    @Test func menuBarWiresCenterCapsuleButton() throws {
        let source = try String(contentsOf: TestSources.root.appending(path: "Sources/PFlowApp.swift"), encoding: .utf8)
        let menu = try #require(source.components(separatedBy: "MenuBarExtra(").dropFirst().first)
        #expect(menu.split(separator: "\n").contains {
            $0.trimmingCharacters(in: .whitespaces) == "Button(MenuBarMenu.centerCapsule) { app.centerCapsule() }"
        })
    }

    @Test func menuBarHasSettingsAndNoStartItem() {
        #expect(MenuBarMenu.titles.contains("Settings…"))
        #expect(MenuBarMenu.titles.contains("Allow pFlow to open when I log in…"))
        #expect(MenuBarMenu.titles.contains("Center capsule at bottom"))
        #expect(!MenuBarMenu.titles.contains("Open pFlow…"))
        #expect(!MenuBarMenu.titles.contains { $0.contains("Dictation") })
        #expect(MenuBarMenu.titles.first == MenuBarMenu.launchAtLogin && MenuBarMenu.titles.last == MenuBarMenu.quit)
    }
}
