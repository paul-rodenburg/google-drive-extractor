import Foundation

let languages = ["en", "nl", "de", "fr", "es", "ar", "bn", "zh-Hans", "hi", "id", "pt", "ur"]

private let translations: [String: [String]] = {
    let table = ["Languages", "Mac"].compactMap { resource in
        Bundle.main.url(forResource: resource, withExtension: "tsv").flatMap { try? String(contentsOf: $0, encoding: .utf8) }
    }.joined(separator: "\n")
    var result = [String: [String]]()
    for row in table.components(separatedBy: .newlines) {
        let values = row.components(separatedBy: "\t")
        if values.count == languages.count { result[values[0].lowercased()] = values }
    }
    return result
}()

func tr(_ text: String) -> String {
    let code = UserDefaults.standard.string(forKey: "language") ?? "en"
    guard let i = languages.firstIndex(of: code), i > 0 else { return text }
    let key = (aliases[text] ?? text).lowercased()
    if let row = translations[key] { return row[i] }
    if key.hasSuffix("…"), let row = translations[String(key.dropLast())] { return row[i] + "…" }
    if let row = translations[key + "…"] { return row[i] }
    return text
}

// Translates a finished message, such as an error from the extractor, by matching it to a row with placeholders.
func trm(_ message: String) -> String {
    let code = UserDefaults.standard.string(forKey: "language") ?? "en"
    guard let i = languages.firstIndex(of: code), i > 0, !message.isEmpty else { return message }
    let exact = tr(message)
    if exact != message { return exact }
    if message.contains("\n") { return message.components(separatedBy: "\n").map(trm).joined(separator: "\n") }
    let text = message as NSString
    for (pattern, order, row) in templates {
        guard let match = pattern.firstMatch(in: message, range: NSRange(location: 0, length: text.length)) else { continue }
        var args = Array(repeating: "", count: (order.max() ?? 0) + 1)
        for (group, position) in order.enumerated() { args[position] = text.substring(with: match.range(at: group + 1)) }
        return fill(row[i], args)
    }
    return message
}

private let templates: [(NSRegularExpression, [Int], [String])] = translations.values.filter { $0[0].contains("{0}") }
    .sorted { $0[0].count > $1[0].count }.compactMap { row in
        var pattern = "^"
        var order = [Int]()
        var rest = row[0][...]
        while let match = rest.firstMatch(of: /\{(\d)\}/) {
            pattern += NSRegularExpression.escapedPattern(for: String(rest[..<match.range.lowerBound])) + "(.+?)"
            order.append(Int(match.1)!)
            rest = rest[match.range.upperBound...]
        }
        // Rows made of placeholders alone would match any text.
        guard row[0].contains(where: \.isLetter),
              let regex = try? NSRegularExpression(pattern: pattern + NSRegularExpression.escapedPattern(for: String(rest)) + "$") else { return nil }
        return (regex, order, row)
    }

func trf(_ key: String, _ args: String...) -> String {
    fill(tr(key), args)
}

private func fill(_ template: String, _ args: [String]) -> String {
    var result = ""
    var index = template.startIndex
    for match in template.matches(of: /\{(\d+)\}/) {
        result += template[index..<match.range.lowerBound]
        if let position = Int(match.1), args.indices.contains(position) { result += args[position] }
        index = match.range.upperBound
    }
    return result + template[index...]
}

private let aliases = [
    "Choose Location":"Select location", "Preparing files…":"Preparing…", "Restart to Update?":"Restart now",
    "Restart and Update":"Restart now", "Prepare Update":"Update ready", "Checking GitHub Releases…":"Checking for updates…",
    "There are no release notes for this version.":"No release notes were provided.",
    "Language":"App language", "System default":"System", "Prereleases":"Include prereleases",
    "Restore version":"Earlier versions", "Back up settings":"Back up…", "Restore settings":"Restore…",
    "Portable profile":"Store preferences beside the portable app", "Pattern":"Filename pattern",
    "Pause large jobs on battery power":"Pause large jobs on battery (1 GB or more)",
    "Remove completed jobs":"Remove completed jobs from sidebar", "Keep all":"Keep all copies",
    "Keep first in each group":"Keep first of each", "Minimum bytes":"Minimum size (bytes)",
    "Maximum bytes":"Maximum size (bytes)", "No matches":"No matches · Reset filters",
    "Check two files to compare them.":"Check two files to compare their contents and properties.",
    "Find abandoned temporary folders":"Clean temporary files…", "Combined preview":"Extraction preview",
    "Add matching parts?":"Matching parts nearby", "Download selected":"Download",
    "Drive link or file ID":"Or paste a Drive link or ID", "Connect Google Drive":"Choose JSON…",
    "No previous macOS releases available.":"No earlier versions were found on GitHub.",
    "Choose a destination.":"Choose a folder", "Cannot replace a source ZIP.":"An output file would replace an imported ZIP. Choose a different destination.",
    "Choose your Google Desktop OAuth client JSON. Enable the Drive API for read-only access. Credentials are kept in memory until you close this window.":
        "Select a Google OAuth Desktop client JSON file for a project with the Drive API enabled. Your browser will ask for read-only access. The app keeps the access token in memory for this session only."
]

// The table already uses "File" for the noun.
func menuTitle(_ title: String) -> String { tr(title) == "File menu" ? "File" : tr(title) }

func isRightToLeft(_ language: String) -> Bool { ["ar", "ur"].contains(language) }
