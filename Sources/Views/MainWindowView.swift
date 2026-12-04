import SwiftUI

enum MainPage: Equatable {
    case settings, history, dictionary, statistics, templates
}

struct MainWindowView: View {
    static let defaultSize = NSSize(width: 460, height: 740)
    static let minimumSize = NSSize(width: 460, height: 520)
    @Environment(AppState.self) private var app

    private func navigate(_ destination: MainPage) { app.mainPage = destination }
    private func returnToSettings() { navigate(.settings) }

    var body: some View {
        page.frame(minWidth: Self.minimumSize.width, maxWidth: .infinity,
                   minHeight: Self.minimumSize.height, maxHeight: .infinity)
    }

    @ViewBuilder private var page: some View {
        switch app.mainPage {
        case .dictionary: DictionaryView(onBack: returnToSettings)
        case .templates: TemplatesView(onBack: returnToSettings)
        case .statistics: StatisticsView(onBack: returnToSettings)
        case .history:
            HistoryView(onBack: returnToSettings,
                        unavailableNote: app.historyUnavailable ? HistoryContainer.unavailableNote : nil)
        case .settings:
            SettingsView(onOpenHistory: { navigate(.history) },
                         onOpenDictionary: { navigate(.dictionary) },
                         onOpenStatistics: { navigate(.statistics) },
                         onOpenTemplates: { navigate(.templates) })
        }
    }
}

struct PageHeader: View {
    let title: String
    let onBack: () -> Void

    var body: some View {
        Text(title).font(.system(size: 13, weight: .semibold))
            .frame(maxWidth: .infinity)
            .overlay(alignment: .leading) { backButton }
            .padding(.vertical, Theme.rowInset)
            .padding(.horizontal, Theme.cardInset)
    }

    private var backButton: some View {
        Button(action: onBack, label: {
            Label {
                Text("Back").font(.system(size: 13))
            } icon: {
                Image(systemName: "chevron.left").font(.system(size: 12, weight: .semibold))
            }
            .foregroundStyle(.secondary)
        }).buttonStyle(.plain)
    }
}
