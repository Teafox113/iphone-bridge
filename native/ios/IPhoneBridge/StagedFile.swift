import Foundation
import CoreTransferable
import UniformTypeIdentifiers

// Only app-owned files are passed to the background daemon. Never keep a
// security-scoped URL from the document picker beyond the copy.
struct StagedFile: Codable {
    let id: String
    let name: String
    let size: Int64
    var boundary: String { "Bridge-" + id }
    var body: URL { Self.directory.appendingPathComponent(id + ".body") }
    private var metadata: URL { Self.directory.appendingPathComponent(id + ".json") }
    private static var directory: URL {
        FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
            .appendingPathComponent("PendingUpload", isDirectory: true)
    }

    static func load(_ id: String) -> StagedFile? {
        guard id.utf8.count == 32, id.allSatisfy(\.isHexDigit) else { return nil }
        let metadata = directory.appendingPathComponent(id + ".json")
        guard let data = try? Data(contentsOf: metadata), let file = try? JSONDecoder().decode(Self.self, from: data),
              file.id == id else { return nil }
        return file
    }

    static func prune(except ids: Set<String>) {
        let fm = FileManager.default
        guard let files = try? fm.contentsOfDirectory(at: directory, includingPropertiesForKeys: nil) else { return }
        for url in files where ["json", "body"].contains(url.pathExtension) {
            let id = url.deletingPathExtension().lastPathComponent
            if id.utf8.count == 32 && id.allSatisfy(\.isHexDigit) && !ids.contains(id) {
                try? fm.removeItem(at: url)
            }
        }
    }

    func remove() {
        try? FileManager.default.removeItem(at: body)
        try? FileManager.default.removeItem(at: metadata)
    }

    static func stage(_ source: URL) throws -> Self {
        let access = source.startAccessingSecurityScopedResource()
        defer { if access { source.stopAccessingSecurityScopedResource() } }
        let properties = try source.resourceValues(forKeys: [.fileSizeKey, .isRegularFileKey, .isSymbolicLinkKey])
        guard properties.isRegularFile == true, properties.isSymbolicLink != true, let count = properties.fileSize else {
            throw BridgeError("請選擇已下載至裝置的單一檔案。")
        }
        let size = Int64(count)
        guard size <= 64 * 1024 * 1024 * 1024 else { throw BridgeError("單一檔案不可超過 64 GiB。") }
        let id = UUID().uuidString.lowercased().replacingOccurrences(of: "-", with: "")
        let unsafe = CharacterSet.controlCharacters.union(CharacterSet(charactersIn: "\"/\\"))
        let name = source.lastPathComponent.components(separatedBy: unsafe).joined(separator: "_")
        let staged = Self(id: id, name: name, size: size)
        let fm = FileManager.default
        var folder = directory
        try fm.createDirectory(at: folder, withIntermediateDirectories: true,
                               attributes: [.protectionKey: FileProtectionType.completeUntilFirstUserAuthentication])
        var flags = URLResourceValues()
        flags.isExcludedFromBackup = true
        try folder.setResourceValues(flags)
        let input = try FileHandle(forReadingFrom: source)
        defer { try? input.close() }
        let header = "--\(staged.boundary)\r\nContent-Disposition: form-data; name=\"file\"; filename=\"\(name)\"\r\nContent-Type: application/octet-stream\r\n\r\n"
        do {
            try Data(header.utf8).write(to: staged.body, options: [.withoutOverwriting, .completeFileProtectionUntilFirstUserAuthentication])
            let output = try FileHandle(forWritingTo: staged.body)
            defer { try? output.close() }
            try output.seekToEnd()
            var copied: Int64 = 0
            while true {
                try Task.checkCancellation()
                let chunk = try autoreleasepool { try input.read(upToCount: 1024 * 1024) }
                guard let chunk, !chunk.isEmpty else { break }
                copied += Int64(chunk.count)
                guard copied <= size else { throw BridgeError("來源檔案已變更，請重新選擇。") }
                try output.write(contentsOf: chunk)
            }
            guard copied == size else { throw BridgeError("未能讀取完整檔案，請重新選擇。") }
            try output.write(contentsOf: Data("\r\n--\(staged.boundary)--\r\n".utf8))
            try output.close()
            try JSONEncoder().encode(staged).write(to: staged.metadata,
                options: [.atomic, .completeFileProtectionUntilFirstUserAuthentication])
            return staged
        } catch {
            staged.remove()
            throw error
        }
    }
}

// PhotosPicker hands out a temporary file, valid only during this callback.
struct PickedMedia: Transferable {
    let file: StagedFile

    static var transferRepresentation: some TransferRepresentation {
        FileRepresentation(importedContentType: .image) { received in
            PickedMedia(file: try StagedFile.stage(received.file))
        }
        FileRepresentation(importedContentType: .movie) { received in
            PickedMedia(file: try StagedFile.stage(received.file))
        }
    }
}
