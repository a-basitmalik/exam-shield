import Foundation

/// Usage: JournalSmoke write|read <directory>. Two processes prove the copy survives a restart,
/// stays encrypted on disk and refuses tampered or swapped files.
@main
struct JournalSmoke {
    static func main() throws {
        let args = CommandLine.arguments
        guard args.count == 3 else { throw CocoaError(.fileReadInvalidFileName) }
        let directory = URL(fileURLWithPath: args[2])
        let origin = URL(string: "https://journal.test/")!
        let attempt = UUID(uuidString: "B4D4A004-2B44-420A-BF8B-90A7061B9397")!
        let question = "6e593728-10d5-4fcd-8bd3-255ba6465430"
        let site = directory.appendingPathComponent("ExamShield Student/journal.test-443")
        if args[1] == "write" {
            // A plain JSON file from an earlier version is sealed and removed on first start.
            try FileManager.default.createDirectory(at: site, withIntermediateDirectories: true)
            let legacy = ["format": 1, "answers": [question: ["text": "legacy", "version": 1]], "pending": [question]] as [String: Any]
            try JSONSerialization.data(withJSONObject: legacy).write(to: site.appendingPathComponent("attempt-11111111-2222-3333-4444-555555555555.json"))
            let journal = try LocalJournal(origin: origin, root: directory)
            let answers = [question: ["text": "A locally saved response", "version": 123] as [String: Any]]
            try journal.write(["format": 1, "answers": answers, "pending": [question]], for: attempt)
            try journal.put("pkg-student", ["secret": "exam questions"])
            return
        }
        let journal = try LocalJournal(origin: origin, root: directory)
        let value = try journal.read(attempt) as? [String: Any]
        let answers = value?["answers"] as? [String: [String: Any]]
        guard answers?[question]?["text"] as? String == "A locally saved response", value?["pending"] as? [String] == [question] else {
            throw CocoaError(.fileReadCorruptFile)
        }
        let migrated = try journal.read(UUID(uuidString: "11111111-2222-3333-4444-555555555555")!) as? [String: Any]
        guard (migrated?["answers"] as? [String: [String: Any]])?[question]?["text"] as? String == "legacy",
              !FileManager.default.fileExists(atPath: site.appendingPathComponent("attempt-11111111-2222-3333-4444-555555555555.json").path) else {
            throw CocoaError(.fileReadCorruptFile)
        }
        let vault = site.appendingPathComponent("vault")
        for file in try FileManager.default.contentsOfDirectory(atPath: vault.path) {
            let bytes = try Data(contentsOf: vault.appendingPathComponent(file))
            guard bytes.range(of: Data("exam questions".utf8)) == nil, bytes.range(of: Data("locally saved".utf8)) == nil else {
                throw CocoaError(.fileReadCorruptFile)    // plaintext on disk
            }
        }
        // A file copied under another name does not open.
        try FileManager.default.copyItem(at: vault.appendingPathComponent("pkg-student.bin"), to: vault.appendingPathComponent("pkg-other.bin"))
        guard (try? journal.get("pkg-other")) == nil else { throw CocoaError(.fileReadCorruptFile) }
        guard (try journal.get("pkg-student") as? [String: Any])?["secret"] as? String == "exam questions",
              journal.list("pkg-").contains("pkg-student") else { throw CocoaError(.fileReadCorruptFile) }
        // A changed byte is detected.
        var tampered = try Data(contentsOf: vault.appendingPathComponent("pkg-student.bin"))
        tampered[tampered.count - 1] ^= 0xff
        try tampered.write(to: vault.appendingPathComponent("pkg-student.bin"))
        guard (try? journal.get("pkg-student")) == nil else { throw CocoaError(.fileReadCorruptFile) }
        try journal.clear(attempt)
        guard try journal.read(attempt) == nil else { throw CocoaError(.fileWriteUnknown) }
        print("PASS: encrypted copy survives a restart, migrates plain JSON, and refuses swapped or altered files")
    }
}
