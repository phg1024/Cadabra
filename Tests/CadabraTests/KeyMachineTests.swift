import Foundation
import Testing
@testable import Cadabra

/// Every case in Tests/key-sequences.json (the Windows tests run the same file).
struct KeyMachineTests {
    struct Step: Decodable { let t: Double; let event: String; let action: String; let phase: String }
    struct Case: Decodable, CustomTestStringConvertible {
        let name: String; let trigger: String; let steps: [Step]
        var testDescription: String { name }
    }
    struct File: Decodable { let cases: [Case] }

    static let cases: [Case] = {
        let url = URL(fileURLWithPath: #filePath).deletingLastPathComponent().deletingLastPathComponent()
            .appendingPathComponent("key-sequences.json")
        return (try? JSONDecoder().decode(File.self, from: Data(contentsOf: url)))?.cases ?? []
    }()

    @Test func theTableIsThere() {
        #expect(Self.cases.count >= 20)
    }

    @Test(arguments: cases) func sequence(_ c: Case) throws {
        let trigger = try #require(TriggerMode(rawValue: c.trigger))
        let start = Date(timeIntervalSinceReferenceDate: 0)
        var keys = KeyMachine()
        for step in c.steps {
            let event = try #require(Self.event(step.event), "unknown event \(step.event)")
            let action = keys.handle(event, trigger: trigger, at: start.addingTimeInterval(step.t))
            #expect(Self.describe(action) == step.action, "t=\(step.t) \(step.event)")
            #expect(Self.describe(keys.phase) == step.phase, "t=\(step.t) \(step.event)")
        }
    }

    static func event(_ text: String) -> KeyMachine.Event? {
        let words = text.split(separator: " ").map(String.init)
        let mode = words.count > 1 ? DictationMode(rawValue: words[1]) : .dictate
        switch (words.first, mode) {
        case ("down", let mode?): return .down(mode)
        case ("up", let mode?): return .up(mode)
        default: break
        }
        switch text {
        case "chord": return .chord
        case "armed": return .armed
        case "toggle": return .toggle
        case "finish": return .finish
        case "cancel": return .cancel(silently: false)
        case "cancel silently": return .cancel(silently: true)
        case "start failed": return .startFailed
        case "mic live": return .micLive
        default: return nil
        }
    }

    static func describe(_ action: KeyMachine.Action) -> String {
        switch action {
        case .none: "none"
        case .arm: "arm"
        case .disarm: "disarm"
        case .start(let mode, let latched): "start \(mode.rawValue)" + (latched ? " latched" : "")
        case .stop(let missed): missed ? "stop missed release" : "stop"
        case .cancel(let silently): silently ? "cancel silently" : "cancel"
        case .latch: "latch"
        case .live: "live"
        }
    }

    static func describe(_ phase: KeyMachine.Phase) -> String {
        switch phase {
        case .idle: "idle"
        case .arming(let mode, _, _): "arming \(mode.rawValue)"
        case .recording(let r): "recording \(r.mode.rawValue)" + (r.held ? " held" : "") + (r.latched ? " latched" : "") + (r.live ? " live" : "")
        }
    }
}
