import Foundation
import Security
import Darwin

final class LocalJournal {
    let directory: URL
    let workstationToken: String
    private let files = FileManager.default

    init(origin: URL, root: URL? = nil) throws {
        let support = root ?? FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
        let site = (origin.host ?? "local") + "-" + String(origin.port ?? (origin.scheme == "https" ? 443 : 80))
        directory = support.appendingPathComponent("ExamShield Student", isDirectory: true)
            .appendingPathComponent(site, isDirectory: true)
        try files.createDirectory(at: directory, withIntermediateDirectories: true, attributes: [.posixPermissions: 0o700])
        try files.setAttributes([.posixPermissions: 0o700], ofItemAtPath: directory.path)
        let keyFile = directory.appendingPathComponent("workstation.key")
        if let saved = try? String(contentsOf: keyFile, encoding: .utf8), saved.count == 64, saved.allSatisfy({ $0.isHexDigit }) {
            workstationToken = saved
        } else {
            var rng = [UInt8](repeating: 0, count: 32)
            guard SecRandomCopyBytes(kSecRandomDefault, rng.count, &rng) == errSecSuccess else {
                throw CocoaError(.fileWriteUnknown)
            }
            workstationToken = rng.map { String(format: "%02x", $0) }.joined()
            try Data(workstationToken.utf8).write(to: keyFile, options: .atomic)
            try files.setAttributes([.posixPermissions: 0o600], ofItemAtPath: keyFile.path)
        }
    }

    private func file(_ attempt: UUID) -> URL {
        directory.appendingPathComponent("attempt-\(attempt.uuidString.lowercased()).json")
    }

    func write(_ payload: [String: Any], for attempt: UUID) throws {
        let data = try JSONSerialization.data(withJSONObject: payload, options: [.sortedKeys])
        guard data.count <= 12_000_000 else { throw CocoaError(.fileWriteOutOfSpace) }
        let temporary = directory.appendingPathComponent(".draft-\(UUID().uuidString).tmp")
        let descriptor = Darwin.open(temporary.path, O_WRONLY | O_CREAT | O_EXCL, 0o600)
        guard descriptor >= 0 else { throw CocoaError(.fileWriteUnknown) }
        defer { try? files.removeItem(at: temporary) }
        let handle = FileHandle(fileDescriptor: descriptor, closeOnDealloc: true)
        try handle.write(contentsOf: data)
        try handle.synchronize()
        try handle.close()
        guard Darwin.rename(temporary.path, file(attempt).path) == 0 else { throw CocoaError(.fileWriteUnknown) }
    }

    func read(_ attempt: UUID) throws -> Any? {
        let source = file(attempt)
        guard files.fileExists(atPath: source.path) else { return nil }
        let attributes = try files.attributesOfItem(atPath: source.path)
        guard let size = attributes[.size] as? NSNumber, size.intValue <= 12_000_000 else { throw CocoaError(.fileReadCorruptFile) }
        return try JSONSerialization.jsonObject(with: Data(contentsOf: source))
    }

    func clear(_ attempt: UUID) throws {
        let source = file(attempt)
        if files.fileExists(atPath: source.path) { try files.removeItem(at: source) }
    }
}
