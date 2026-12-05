import Foundation

@main
struct JournalSmoke {
    static func main() throws {
        let args = CommandLine.arguments
        guard args.count == 3 else { throw CocoaError(.fileReadInvalidFileName) }
        let directory = URL(fileURLWithPath: args[2])
        let journal = try LocalJournal(origin: URL(string: "https://journal.test/")!, root: directory)
        let attempt = UUID(uuidString: "B4D4A004-2B44-420A-BF8B-90A7061B9397")!
        let question = "6e593728-10d5-4fcd-8bd3-255ba6465430"
        if args[1] == "write" {
            let answers = [question: ["text": "A locally saved response", "version": 123] as [String: Any]]
            try journal.write(["format": 1, "answers": answers, "pending": [question]], for: attempt)
        } else {
            let value = try journal.read(attempt) as? [String: Any]
            let answers = value?["answers"] as? [String: [String: Any]]
            guard answers?[question]?["text"] as? String == "A locally saved response",
                  value?["pending"] as? [String] == [question] else {
                throw CocoaError(.fileReadCorruptFile)
            }
            try journal.clear(attempt)
            let removed = try journal.read(attempt)
            guard removed == nil else { throw CocoaError(.fileWriteUnknown) }
            print("PASS: a new process read the atomic JSON draft and removed it after receipt")
        }
    }
}
