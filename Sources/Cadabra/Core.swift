import CCadabraCore
import Foundation
import os

private let log = Logger(subsystem: "com.peihongguo.Cadabra", category: "core")

/// Calls into the shared core (Rust, core/): a JSON request in, a JSON answer out. The Windows version makes
/// the same calls, so both decide the same way. See docs/rust-core.md.
enum Core {
    static var version: String { String(cString: cadabra_core_version()) }

    /// Nil when the core didn't understand the request (logged): a bug, never the user's doing.
    static func call(_ request: [String: Any], _ function: (UnsafePointer<CChar>) -> UnsafeMutablePointer<CChar>?) -> [String: Any]? {
        guard let data = try? JSONSerialization.data(withJSONObject: request),
              let text = String(data: data, encoding: .utf8) else { return nil }
        guard let answer = text.withCString(function) else { return nil }
        defer { cadabra_free_string(answer) }
        guard let object = try? JSONSerialization.jsonObject(with: Data(String(cString: answer).utf8)) as? [String: Any] else { return nil }
        if let error = object["error"] as? String {
            log.error("core: \(error, privacy: .public)")
            return nil
        }
        return object
    }

    /// An answer the core gave (freed here): its JSON, nil if there was none or it said {"error"} (logged).
    static func answer(_ answer: UnsafeMutablePointer<CChar>?) -> Any? {
        guard let answer else { return nil }
        defer { cadabra_free_string(answer) }
        let object = try? JSONSerialization.jsonObject(with: Data(String(cString: answer).utf8), options: .fragmentsAllowed)
        if let error = (object as? [String: Any])?["error"] as? String {
            log.error("core: \(error, privacy: .public)")
            return nil
        }
        return object
    }

    /// A JSON request to a handle's `function`, whatever JSON comes back.
    static func request(_ request: [String: Any], _ function: (UnsafePointer<CChar>) -> UnsafeMutablePointer<CChar>?) -> Any? {
        guard let data = try? JSONSerialization.data(withJSONObject: request),
              let text = String(data: data, encoding: .utf8) else { return nil }
        return answer(text.withCString(function))
    }

    /// One piece of text logic (`cadabra_text`, ops in core/src/ffi.rs): `["op": "fixes", ...]` → its result.
    static func text(_ request: [String: Any]) -> Any? {
        call(request) { cadabra_text($0) }?["result"]
    }
}
