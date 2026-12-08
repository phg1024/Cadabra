import Foundation
import Testing
@testable import Cadabra
import CCadabraCore

/// Every case in Tests/text-cases.json through the app's bridge to the shared core (the core's own tests and
/// the Windows tests run the same file), and the parts the app itself still does around those calls.
struct TextCasesTests {
    struct Case: CustomTestStringConvertible, Sendable {
        let label: String
        let json: Data   // [String: Any] isn't Sendable
        var testDescription: String { label }
    }

    static let cases: [Case] = {
        let url = URL(fileURLWithPath: #filePath).deletingLastPathComponent().deletingLastPathComponent()
            .appendingPathComponent("text-cases.json")
        guard let data = try? Data(contentsOf: url), let cases = try? JSONSerialization.jsonObject(with: data) as? [[String: Any]] else { return [] }
        return cases.enumerated().compactMap { index, c in
            guard let op = c["op"] as? String, let json = try? JSONSerialization.data(withJSONObject: c) else { return nil }
            return Case(label: "\(index) \(op)", json: json)
        }
    }()

    @Test func theTableIsThere() {
        #expect(Self.cases.count >= 200)
    }

    @Test(arguments: cases) func textCase(_ c: Case) throws {
        var request = try #require(try JSONSerialization.jsonObject(with: c.json) as? [String: Any])
        let expected = request.removeValue(forKey: "expect") ?? NSNull()
        request["note"] = nil
        let answer = try #require(Core.call(request) { cadabra_text($0) }, "\(request)")
        let got = answer["result"] ?? NSNull()
        #expect(NSArray(array: [got]).isEqual(to: [expected]), "\(request): got \(got), expected \(expected)")
    }

    @Test func mergeAsksVetAboutEveryChange() {
        var seen: [String] = []
        let merged = TextDiff.merge("我用派打印", "我用pi打印了") { original, edited in
            seen.append("\(original)|\(edited)")
            return edited
        }
        #expect(merged == "我用pi打印了")
        #expect(seen == ["派|pi", "|了"])
    }

    @Test func mergeCanUndoAChange() {
        #expect(TextDiff.merge("Eruption来了", "喷发来了") { original, _ in original } == "Eruption来了")
    }

    @Test func theWrappersAnswer() {
        #expect(TextDiff.fixes(from: "改完记得不许到远端。", to: "改完记得push到远端。").map { "\($0.heard)→\($0.meant)" } == ["不许→push"])
        #expect(Phonetic.similar("派森", "Python"))
        #expect(FocusContext.around("👍ok", caret: 2) == FocusContext(before: "👍", after: "ok"))
        #expect(FocusContext(before: "abc", after: "").without("abc") == nil)
        #expect(RepeatedEnding.fix("an objectject here") == "an object here")
        #expect(ASREngine.join("hello", "world") == "hello world")
    }
}
