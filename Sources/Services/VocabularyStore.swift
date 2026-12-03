import Foundation
import Observation

struct DictionaryReplacement: Codable, Equatable, Identifiable {
    var id = UUID()
    var heard: String
    var replacement: String
}

/// The user's custom dictionary: names and words the transcriber should lean
/// toward. Fed to the recognizer as contextual strings at the start of each
/// dictation, never used to blindly replace text. Persisted as a small JSON
/// array so it survives launches without pulling in a database.
@MainActor
@Observable
final class VocabularyStore {
    private static let key = "dictionaryTerms"
    private static let replacementsKey = "dictionaryReplacements"

    private(set) var terms: [String]
    private(set) var replacements: [DictionaryReplacement]
    private let defaults: UserDefaults

    private static func load<Value: Decodable>(_ type: Value.Type, key: String, defaults: UserDefaults) -> Value? {
        defaults.data(forKey: key).flatMap { try? JSONDecoder().decode(type, from: $0) }
    }

    init(defaults: UserDefaults = .standard) {
        self.defaults = defaults
        terms = Self.load([String].self, key: Self.key, defaults: defaults) ?? []
        replacements = Self.load([DictionaryReplacement].self, key: Self.replacementsKey, defaults: defaults) ?? []
    }

    // Whisper hints the requested Write spellings as well as learned words. The finished
    // transcript's meaning check can still restore an ordinary homophone.
    var recognitionTerms: [String] {
        var seen = Set<String>()
        return (terms + replacements.map(\.replacement)).filter {
            !$0.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty && seen.insert($0.lowercased()).inserted
        }
    }

    nonisolated static func whisperPrompt(_ terms: [String]) -> String {
        String(terms.filter { !$0.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty }.joined(separator: ", ").prefix(2_000))
    }

    /// Cleanup may preserve these spellings, but may never introduce an absent
    /// name. This list is separate from recognition bias.
    var preservationTerms: [String] { Array(Set(terms + replacements.map(\.replacement))).sorted() }

    func addReplacement(heard: String, replacement: String, id: UUID? = nil) {
        let source = heard.trimmingCharacters(in: .whitespacesAndNewlines)
        let target = replacement.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !source.isEmpty, !target.isEmpty else { return }
        let existing = replacements.first { $0.heard.caseInsensitiveCompare(source) == .orderedSame }
        let rule = DictionaryReplacement(id: existing?.id ?? id ?? UUID(), heard: source, replacement: target)
        replacements.removeAll { $0.id == id || $0.heard.caseInsensitiveCompare(source) == .orderedSame }
        replacements.insert(rule, at: 0)
        persistReplacements()
    }

    func removeReplacement(_ id: UUID) {
        replacements.removeAll { $0.id == id }
        persistReplacements()
    }

    private func store<Value: Encodable>(_ value: Value, key: String) {
        if let bytes = try? JSONEncoder().encode(value) { defaults.set(bytes, forKey: key) }
    }
    private func persistReplacements() { store(replacements, key: Self.replacementsKey) }

    func add(_ raw: String) {
        let value = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        if value.isEmpty || terms.contains(where: { $0.compare(value, options: .caseInsensitive) == .orderedSame }) { return }
        terms = [value] + terms
        store(terms, key: Self.key)
    }

    func remove(_ term: String) {
        terms = terms.filter { $0 != term }
        store(terms, key: Self.key)
    }
}
