import SwiftUI
import CryptoKit
import Network
import UniformTypeIdentifiers

private struct DesktopClient: Decodable {
    struct Client: Decodable { let client_id: String; let client_secret: String? }
    let installed: Client
}

private func encodedQuery(_ values: [String: String]) -> String {
    var parts = URLComponents()
    parts.queryItems = values.map { URLQueryItem(name: $0.key, value: $0.value) }
    return (parts.percentEncodedQuery ?? "").replacingOccurrences(of: "+", with: "%2B")
}

private enum OAuth {
    static func authorize(client: String, verifier: String) async throws -> (String, String) {
        let parameters = NWParameters.tcp
        parameters.requiredLocalEndpoint = .hostPort(host: "127.0.0.1", port: .any)
        let listener = try NWListener(using: parameters)
        let state = UUID().uuidString
        let challenge = Data(SHA256.hash(data: Data(verifier.utf8))).base64EncodedString()
            .replacingOccurrences(of: "+", with: "-").replacingOccurrences(of: "/", with: "_").replacingOccurrences(of: "=", with: "")
        let queue = DispatchQueue(label: "Drive sign-in")
        let stream = AsyncThrowingStream<(String, String), Error> { continuation in
            listener.stateUpdateHandler = { [weak listener] status in
                if case .failed(let error) = status { continuation.finish(throwing: error) }
                guard case .ready = status, let port = listener?.port else { return }
                let redirect = "http://127.0.0.1:\(port)/"
                let query = encodedQuery(["client_id": client, "redirect_uri": redirect, "response_type": "code",
                                          "scope": "https://www.googleapis.com/auth/drive.readonly", "state": state,
                                          "code_challenge": challenge, "code_challenge_method": "S256", "access_type": "offline"])
                Task { @MainActor in
                    guard let url = URL(string: "https://accounts.google.com/o/oauth2/v2/auth?" + query),
                          NSWorkspace.shared.open(url) else { continuation.finish(throwing: DriveError("Could not open browser.")); return }
                }
            }
            listener.newConnectionHandler = { [weak listener] connection in
                guard let port = listener?.port else { connection.cancel(); return }
                connection.start(queue: queue)
                queue.asyncAfter(deadline: .now() + 10) { connection.cancel() }
                @Sendable func receive(_ buffer: Data) {
                    connection.receive(minimumIncompleteLength: 1, maximumLength: 8192) { data, _, end, error in
                        var request = buffer
                        if let data { request.append(data) }
                        guard error == nil, request.count <= 16384 else { connection.cancel(); return }
                        guard let line = String(decoding: request, as: UTF8.self).components(separatedBy: "\r\n").first,
                              request.contains(10) else {
                            if !end { receive(request) } else { connection.cancel() }
                            return
                        }
                        let words = line.split(separator: " ")
                        guard words.count == 3, words[0] == "GET", words[1].hasPrefix("/?"),
                              let items = URLComponents(string: String(words[1]))?.queryItems,
                              items.first(where: { $0.name == "state" })?.value == state else { connection.cancel(); return }
                        let code = items.first(where: { $0.name == "code" })?.value
                        let response = "HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\nConnection: close\r\n\r\nReturn to Google Drive Extractor. You can close this tab."
                        connection.send(content: Data(response.utf8), completion: .contentProcessed { _ in connection.cancel() })
                        if let code { continuation.yield((code, "http://127.0.0.1:\(port)/")); continuation.finish() }
                        else { continuation.finish(throwing: DriveError("Google sign-in canceled.")) }
                    }
                }
                receive(Data())
            }
            listener.start(queue: queue)
            queue.asyncAfter(deadline: .now() + 180) { continuation.finish(throwing: DriveError("Sign-in timed out.")) }
        }
        defer { listener.cancel() }
        for try await result in stream { return result }
        throw CancellationError()
    }
}

private struct DriveItem: Decodable, Identifiable {
    struct Shortcut: Decodable { let targetId: String; let targetMimeType: String }
    let id: String
    let name: String
    let mimeType: String
    let modifiedTime: String?
    let shortcutDetails: Shortcut?
    var target: String { shortcutDetails?.targetId ?? id }
    var folder: Bool { (shortcutDetails?.targetMimeType ?? mimeType) == "application/vnd.google-apps.folder" }
}

private struct DriveFailure: LocalizedError {
    let code: Int
    var errorDescription: String? { "Drive returned \(code). Check permission, export size and quota." }
}

private actor DriveClient {
    private struct Access: Decodable { let access_token: String; let refresh_token: String?; let expires_in: Int }
    private let client: DesktopClient.Client
    private let session = URLSession(configuration: .ephemeral)
    private let fields = "id,name,mimeType,modifiedTime,shortcutDetails(targetId,targetMimeType)"
    private var access = ""
    private var refresh: String?
    private var expiry = Date.distantPast
    private var skipped = [String]()
    private var count = 0

    init(url: URL) throws { client = try JSONDecoder().decode(DesktopClient.self, from: Data(contentsOf: url)).installed }

    func signIn() async throws {
        let verifier = UUID().uuidString + UUID().uuidString
        let (code, redirect) = try await OAuth.authorize(client: client.client_id, verifier: verifier)
        try await exchange(["code": code, "grant_type": "authorization_code", "code_verifier": verifier, "redirect_uri": redirect])
    }

    private func exchange(_ fields: [String: String]) async throws {
        var parameters = fields
        parameters["client_id"] = client.client_id
        parameters["client_secret"] = client.client_secret
        var request = URLRequest(url: URL(string: "https://oauth2.googleapis.com/token")!)
        request.httpMethod = "POST"
        request.setValue("application/x-www-form-urlencoded", forHTTPHeaderField: "Content-Type")
        request.httpBody = Data(encodedQuery(parameters).utf8)
        let (data, response) = try await session.data(for: request)
        guard (response as? HTTPURLResponse)?.statusCode == 200 else { throw DriveError("Google sign-in failed. Check your Desktop OAuth client.") }
        let result = try JSONDecoder().decode(Access.self, from: data)
        access = result.access_token
        refresh = result.refresh_token ?? refresh
        expiry = Date().addingTimeInterval(Double(result.expires_in) - 60)
    }

    private func request(_ id: String?, _ params: [String: String], export: Bool = false) async throws -> URL {
        if let id, id.wholeMatch(of: /[a-zA-Z0-9_-]+/) == nil { throw DriveError("Enter a Drive link or file ID.") }
        let path = id.map { "/" + $0 } ?? ""
        let base = "https://www.googleapis.com/drive/v3/files" + path + (export ? "/export" : "")
        guard let url = URL(string: base + "?" + encodedQuery(params)) else { throw DriveError("Invalid Drive URL.") }
        for attempt in 0...3 {
            try Task.checkCancellation()
            if expiry < Date(), let refresh { try await exchange(["grant_type": "refresh_token", "refresh_token": refresh]) }
            var request = URLRequest(url: url)
            request.setValue("Bearer " + access, forHTTPHeaderField: "Authorization")
            let (file, response) = try await session.download(for: request)
            let status = (response as? HTTPURLResponse)?.statusCode ?? 0
            if status == 200 { return file }
            try? FileManager.default.removeItem(at: file)
            if status == 401, attempt == 0, refresh != nil { expiry = .distantPast; continue }
            guard attempt < 3, status == 429 || status >= 500 else { throw DriveFailure(code: status) }
            try await Task.sleep(for: .seconds(1 << attempt))
        }
        throw DriveError("Download failed.")
    }

    func get(_ value: String) async throws -> DriveItem {
        let value = value.trimmingCharacters(in: .whitespacesAndNewlines)
        var id = value
        if let match = value.wholeMatch(of: /https:\/\/(?:drive|docs)\.google\.com\/(?:[^?#]*?\/)?(?:folders\/|d\/|open\?id=)([a-zA-Z0-9_-]+)(?:[\/?#].*)?/) {
            id = String(match.1)
        }
        let file = try await request(id, ["fields": fields, "supportsAllDrives":"true"])
        defer { try? FileManager.default.removeItem(at: file) }
        return try JSONDecoder().decode(DriveItem.self, from: Data(contentsOf: file))
    }

    func list(_ parent: String) async throws -> [DriveItem] {
        struct Page: Decodable { let nextPageToken: String?; let files: [DriveItem] }
        guard parent.wholeMatch(of: /[a-zA-Z0-9_-]+/) != nil else { throw DriveError("Enter a Drive link or file ID.") }
        var result = [DriveItem]()
        var params = ["q": "'\(parent)' in parents and trashed=false", "fields":"nextPageToken,files(\(fields))",
                      "supportsAllDrives":"true","includeItemsFromAllDrives":"true","pageSize":"1000"]
        repeat {
            let file = try await request(nil, params)
            defer { try? FileManager.default.removeItem(at: file) }
            let page = try JSONDecoder().decode(Page.self, from: Data(contentsOf: file))
            params["pageToken"] = page.nextPageToken
            result += page.files
        } while params["pageToken"] != nil
        return result.sorted { $0.name.localizedStandardCompare($1.name) == .orderedAscending }
    }

    func download(_ items: [DriveItem], to parent: URL, report: @escaping @MainActor @Sendable (String) -> Void) async throws -> (URL,[String]) {
        skipped = []
        count = 0
        let stage = parent.appendingPathComponent(".drive-" + UUID().uuidString)
        let target = Extraction.destination(in: parent, named: "Google Drive")
        try FileManager.default.createDirectory(at: stage, withIntermediateDirectories: false, attributes: [.posixPermissions: 0o700])
        do {
            try await visit(items, in: stage, parents: [], report: report)
            try Task.checkCancellation()
            if count == 0 && !skipped.isEmpty { throw DriveError(skipped.joined(separator: "\n")) }
            guard renamex_np(stage.path, target.path, UInt32(RENAME_EXCL)) == 0 else { throw DriveError("Choose another destination.") }
            return (target, skipped)
        } catch { try? FileManager.default.removeItem(at: stage); throw error }
    }

    private func visit(_ items: [DriveItem], in folder: URL, parents: Set<String>,
                       report: @escaping @MainActor @Sendable (String) -> Void) async throws {
        let formats = ["document":(".docx","application/vnd.openxmlformats-officedocument.wordprocessingml.document"),
                       "spreadsheet":(".xlsx","application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"),
                       "presentation":(".pptx","application/vnd.openxmlformats-officedocument.presentationml.presentation"),
                       "drawing":(".pdf","application/pdf")]
        for item in items {
            try Task.checkCancellation()
            do {
                let info = item.shortcutDetails == nil ? item : try await get(item.target)
                guard parents.count < 100, !parents.contains(info.id) else { skipped.append(item.name); continue }
                let prefix = "application/vnd.google-apps."
                let format = formats[String(info.mimeType.dropFirst(prefix.count))]
                if !info.folder && info.mimeType.hasPrefix(prefix) && format == nil { skipped.append(item.name); continue }
                let name = safeName(item.name + (format?.0 ?? ""))
                let url = Extraction.destination(in: folder, named: name)
                await report(name)
                if info.folder {
                    let children = try await list(info.id)
                    try FileManager.default.createDirectory(at: url, withIntermediateDirectories: false)
                    try await visit(children, in: url, parents: parents.union([info.id]), report: report)
                } else {
                    let query = format.map { ["mimeType": $0.1] } ?? ["alt":"media", "supportsAllDrives":"true"]
                    let file = try await request(info.id, query, export: format != nil)
                    defer { try? FileManager.default.removeItem(at: file) }
                    try FileManager.default.moveItem(at: file, to: url)
                    count += 1
                }
                if let time = info.modifiedTime {
                    let parser = ISO8601DateFormatter()
                    parser.formatOptions.insert(.withFractionalSeconds)
                    if let date = parser.date(from: time) { try FileManager.default.setAttributes([.modificationDate:date], ofItemAtPath: url.path) }
                }
            } catch let error as DriveFailure where [403,404].contains(error.code) { skipped.append(item.name) }
        }
    }
}

struct DriveBrowser: View {
    @State private var client: DriveClient?
    @State private var files = [DriveItem]()
    @State private var selected = Set<String>()
    @State private var stack = [[DriveItem]]()
    @State private var link = ""
    @State private var message = ""
    @State private var task: Task<Void, Never>?

    var body: some View {
        Text("Google Drive").font(.title2)
        if let client {
            HStack {
                Button(tr("Back"), systemImage: "chevron.backward") {
                    if let previous = stack.popLast() { files = previous; selected = [] }
                }.disabled(stack.isEmpty)
                Button(tr("My Drive")) { run { try await show(client, folder: nil) } }
                TextField(tr("Drive link or file ID"), text: $link)
                Button(tr("Open")) { run { try await show(client, folder: client.get(link)) } }.disabled(link.isEmpty)
            }.disabled(task != nil)
            List(files, selection: $selected) { item in
                HStack {
                    Label(item.name, systemImage: item.folder ? "folder" : "doc")
                    Spacer()
                    if item.folder {
                        Button(tr("Open")) { run { try await show(client, folder: item) } }.buttonStyle(.borderless)
                    }
                }
            }.disabled(task != nil)
            Button(tr("Download selected")) {
                let panel = NSOpenPanel()
                panel.canChooseDirectories = true
                panel.canChooseFiles = false
                panel.canCreateDirectories = true
                guard panel.runModal() == .OK, let url = panel.url else { return }
                let items = files.filter { selected.contains($0.id) }
                run {
                    let (folder, skipped) = try await client.download(items, to: url) { message = $0 }
                    message = skipped.isEmpty ? tr("Done") : tr("Skipped") + "\n" + skipped.joined(separator: "\n")
                    NSWorkspace.shared.open(folder)
                }
            }.disabled(selected.isEmpty || task != nil).primaryAction()
        } else {
            Text(tr("Choose your Google Desktop OAuth client JSON. Enable the Drive API for read-only access. Credentials are kept in memory until you close this window."))
            Button(tr("Connect Google Drive")) {
                let panel = NSOpenPanel()
                panel.allowedContentTypes = [.json]
                guard panel.runModal() == .OK, let url = panel.url else { return }
                run {
                    let drive = try DriveClient(url: url)
                    try await drive.signIn()
                    try await show(drive, folder: nil)
                    client = drive
                }
            }.disabled(task != nil).primaryAction()
            Spacer()
        }
        HStack {
            if task != nil {
                ProgressView().controlSize(.small)
                Button(tr("Cancel")) { task?.cancel() }
            }
            if !message.isEmpty { ScrollView { Text(message).textSelection(.enabled) }.frame(maxHeight: 65) }
        }.onDisappear { task?.cancel() }
    }

    private func show(_ client: DriveClient, folder: DriveItem?) async throws {
        let next: [DriveItem]
        if let folder, !folder.folder { next = [folder] }
        else { next = try await client.list(folder?.target ?? "root") }
        if folder == nil { stack = [] }
        else { stack.append(files) }
        files = next
        selected = []
    }

    private func run(_ body: @escaping @MainActor () async throws -> Void) {
        message = ""
        task = Task {
            defer { task = nil }
            do { try await body() }
            catch { message = Task.isCancelled ? "" : tr(error.localizedDescription) }
        }
    }
}
