import Foundation
import Testing
@testable import Cadabra

/// Every case in Tests/dictation-scenarios.json, through the app's bridge to the shared core (the core's own
/// tests and the Windows tests run the same file).
@MainActor
struct DictationTests {
    struct Case: CustomTestStringConvertible, Sendable {
        let name: String
        let steps: Data   // JSON: [Any] isn't Sendable
        var testDescription: String { name }
    }

    static let cases: [Case] = {
        let url = URL(fileURLWithPath: #filePath).deletingLastPathComponent().deletingLastPathComponent()
            .appendingPathComponent("dictation-scenarios.json")
        guard let data = try? Data(contentsOf: url),
              let file = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
              let cases = file["cases"] as? [[String: Any]] else { return [] }
        return cases.compactMap { c in
            guard let name = c["name"] as? String, let steps = c["steps"],
                  let data = try? JSONSerialization.data(withJSONObject: steps) else { return nil }
            return Case(name: name, steps: data)
        }
    }()

    @Test func theTableIsThere() {
        #expect(Self.cases.count >= 10)
    }

    @Test(arguments: cases) func scenario(_ c: Case) throws {
        let steps = try #require(try JSONSerialization.jsonObject(with: c.steps) as? [[String: Any]])
        let dictations = Dictations()
        for step in steps {
            let event = try #require(step["event"] as? [String: Any])
            let expected = try #require(step["expect"] as? [String: Any])
            let t = try #require(step["t"] as? Double)
            let answer = try #require(dictations.raw(event, now: t), "t=\(t) \(event)")
            #expect(NSDictionary(dictionary: answer).isEqual(to: expected), "t=\(t) \(event["type"] ?? ""): got \(answer)")
            #expect(Dictations.Action(json: answer) != nil, "the app doesn't know \(answer)")
        }
    }
}
