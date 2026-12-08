import Foundation
import Security
import CryptoKit
import IOKit
import Darwin

/// Encrypted on-disk store for the Student app: the offline copy of the exam site, each student's
/// downloaded tests and every answer saved on this Mac. Entries are AES-256-GCM sealed with a key
/// derived from a random per-install secret and this Mac's hardware UUID, so the files cannot be read
/// outside the app or on another computer. The entry name is bound into each seal, so files cannot be swapped.
final class LocalJournal {
    let directory: URL
    let workstationToken: String
    private let vault: URL
    private let key: SymmetricKey
    private let files = FileManager.default
    private static let maxBytes = 24_000_000
    private static let magic = Data("ESV1".utf8)

    init(origin: URL, root: URL? = nil) throws {
        let support = root ?? FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
        let site = (origin.host ?? "local") + "-" + String(origin.port ?? (origin.scheme == "https" ? 443 : 80))
        directory = support.appendingPathComponent("ExamShield Student", isDirectory: true)
            .appendingPathComponent(site, isDirectory: true)
        vault = directory.appendingPathComponent("vault", isDirectory: true)
        for folder in [directory, vault] {
            try files.createDirectory(at: folder, withIntermediateDirectories: true, attributes: [.posixPermissions: 0o700])
            try files.setAttributes([.posixPermissions: 0o700], ofItemAtPath: folder.path)
        }
        workstationToken = try LocalJournal.secret(directory.appendingPathComponent("workstation.key"), bytes: 32)
        let installSecret = try LocalJournal.secret(directory.appendingPathComponent("vault.key"), bytes: 32)
        let material = Data((installSecret + ":" + LocalJournal.hardwareUUID()).utf8)
        key = HKDF<SHA256>.deriveKey(inputKeyMaterial: SymmetricKey(data: material), salt: Data("ExamShield Student vault v1".utf8),
                                     info: Data(site.utf8), outputByteCount: 32)
        migrateLegacyJournal()
    }

    /// A random hex secret kept in a file only this user can read.
    private static func secret(_ file: URL, bytes: Int) throws -> String {
        if let saved = try? String(contentsOf: file, encoding: .utf8), saved.count == bytes * 2, saved.allSatisfy({ $0.isHexDigit }) {
            return saved
        }
        var rng = [UInt8](repeating: 0, count: bytes)
        guard SecRandomCopyBytes(kSecRandomDefault, rng.count, &rng) == errSecSuccess else { throw CocoaError(.fileWriteUnknown) }
        let value = rng.map { String(format: "%02x", $0) }.joined()
        try Data(value.utf8).write(to: file, options: .atomic)
        try FileManager.default.setAttributes([.posixPermissions: 0o600], ofItemAtPath: file.path)
        return value
    }

    private static func hardwareUUID() -> String {
        let service = IOServiceGetMatchingService(kIOMainPortDefault, IOServiceMatching("IOPlatformExpertDevice"))
        defer { IOObjectRelease(service) }
        let value = IORegistryEntryCreateCFProperty(service, "IOPlatformUUID" as CFString, kCFAllocatorDefault, 0)?.takeRetainedValue()
        return value as? String ?? "unknown-mac"
    }

    // ------------------------------------------------------------------ vault
    static func validName(_ name: String) -> Bool {
        name.count <= 120 && name.range(of: "^[a-z0-9][a-z0-9._-]*$", options: .regularExpression) != nil
    }

    private func path(_ name: String) -> URL { vault.appendingPathComponent(name + ".bin") }

    func put(_ name: String, _ value: Any) throws {
        guard LocalJournal.validName(name) else { throw CocoaError(.fileWriteInvalidFileName) }
        let plain = try JSONSerialization.data(withJSONObject: ["v": value], options: [])
        guard plain.count <= LocalJournal.maxBytes else { throw CocoaError(.fileWriteOutOfSpace) }
        let sealed = try AES.GCM.seal(plain, using: key, authenticating: Data(name.utf8))
        guard let combined = sealed.combined else { throw CocoaError(.fileWriteUnknown) }
        try writeAtomically(LocalJournal.magic + combined, to: path(name))
    }

    func get(_ name: String) throws -> Any? {
        guard LocalJournal.validName(name) else { throw CocoaError(.fileReadInvalidFileName) }
        let file = path(name)
        guard files.fileExists(atPath: file.path) else { return nil }
        let size = (try files.attributesOfItem(atPath: file.path)[.size] as? NSNumber)?.intValue ?? 0
        guard size <= LocalJournal.maxBytes + 64 else { throw CocoaError(.fileReadCorruptFile) }
        let data = try Data(contentsOf: file)
        guard data.prefix(4) == LocalJournal.magic else { throw CocoaError(.fileReadCorruptFile) }
        let plain = try AES.GCM.open(try AES.GCM.SealedBox(combined: data.dropFirst(4)), using: key, authenticating: Data(name.utf8))
        return (try JSONSerialization.jsonObject(with: plain) as? [String: Any])?["v"]
    }

    func delete(_ name: String) throws {
        guard LocalJournal.validName(name) else { throw CocoaError(.fileWriteInvalidFileName) }
        if files.fileExists(atPath: path(name).path) { try files.removeItem(at: path(name)) }
    }

    func list(_ prefix: String) -> [String] {
        let names = (try? files.contentsOfDirectory(atPath: vault.path)) ?? []
        return names.filter { $0.hasSuffix(".bin") }.map { String($0.dropLast(4)) }.filter { $0.hasPrefix(prefix) }.sorted()
    }

    private func writeAtomically(_ data: Data, to target: URL) throws {
        let temporary = vault.appendingPathComponent(".tmp-\(UUID().uuidString)")
        let descriptor = Darwin.open(temporary.path, O_WRONLY | O_CREAT | O_EXCL, 0o600)
        guard descriptor >= 0 else { throw CocoaError(.fileWriteUnknown) }
        defer { try? files.removeItem(at: temporary) }
        let handle = FileHandle(fileDescriptor: descriptor, closeOnDealloc: true)
        try handle.write(contentsOf: data)
        try handle.synchronize()
        try handle.close()
        guard Darwin.rename(temporary.path, target.path) == 0 else { throw CocoaError(.fileWriteUnknown) }
    }

    // ------------------------------------------------------------------ per-attempt answer copy (encrypted)
    private func name(_ attempt: UUID) -> String { "attempt-" + attempt.uuidString.lowercased() }
    func write(_ payload: [String: Any], for attempt: UUID) throws { try put(name(attempt), payload) }
    func read(_ attempt: UUID) throws -> Any? { try get(name(attempt)) }
    func clear(_ attempt: UUID) throws { try delete(name(attempt)) }

    /// Earlier versions kept answers as plain JSON next to the key; seal them and remove the plain copy.
    private func migrateLegacyJournal() {
        let names = (try? files.contentsOfDirectory(atPath: directory.path)) ?? []
        for file in names where file.hasPrefix("attempt-") && file.hasSuffix(".json") {
            let source = directory.appendingPathComponent(file)
            let id = String(file.dropFirst(8).dropLast(5))
            if let data = try? Data(contentsOf: source), data.count <= LocalJournal.maxBytes,
               let json = try? JSONSerialization.jsonObject(with: data), let uuid = UUID(uuidString: id) {
                try? put(name(uuid), json)
            }
            try? files.removeItem(at: source)
        }
    }
}
