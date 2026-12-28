import Foundation

/// An OpenAI-compatible model server on this Mac (llama.cpp's llama-server and the like) that does the correction
/// model's work instead of the built-in one while it's running, so the same model isn't in memory twice.
/// Everything here is plain HTTP to the address the user gave; nothing else is contacted.
struct LocalModelServer: Equatable, Sendable {
    let base: URL
    /// The model to ask for; nil: the first the server lists (llama-server and the like serve only one).
    let model: String?

    static let defaultAddress = "http://127.0.0.1:8080"

    /// What the server says about its model: the name to ask for, and whether it's in memory now (a server that
    /// loads its model on the first request answers that one only after loading, which can take many seconds).
    struct Status: Equatable, Sendable {
        var model: String
        var loaded: Bool
    }

    enum Failure: Error { case unreachable, badAnswer }

    /// "127.0.0.1:8080", "http://localhost:8080/" or "http://127.0.0.1:8080/v1" all name the same server.
    init?(address: String, model: String = "") {
        var text = address.trimmingCharacters(in: .whitespacesAndNewlines)
        if !text.contains("://") { text = "http://" + text }
        while text.hasSuffix("/") { text.removeLast() }
        if text.hasSuffix("/v1") { text.removeLast(3) }
        guard let url = URL(string: text), let scheme = url.scheme, ["http", "https"].contains(scheme),
              url.host?.isEmpty == false else { return nil }
        base = url
        let name = model.trimmingCharacters(in: .whitespacesAndNewlines)
        self.model = name.isEmpty ? nil : name
    }

    // MARK: Requests and answers

    func modelsRequest(timeout: TimeInterval) -> URLRequest {
        var request = URLRequest(url: base.appendingPathComponent("v1/models"), timeoutInterval: timeout)
        request.httpMethod = "GET"
        return request
    }

    /// `wanted` (or the first model listed) as the server describes it. `status.value` "unloaded" (or
    /// `loaded: false`) says it isn't in memory; servers that don't say (Ollama) are taken as ready. A wanted
    /// model the list doesn't have is asked for anyway: servers don't always list every name they answer to.
    static func status(from data: Data, wanted: String? = nil) -> Status? {
        guard let json = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
              let list = json["data"] as? [[String: Any]] else { return nil }
        let entry = wanted.map { name in list.first { ($0["id"] as? String) == name } } ?? list.first
        guard let entry, let model = entry["id"] as? String, !model.isEmpty else {
            return wanted.map { Status(model: $0, loaded: true) }
        }
        let state = (entry["status"] as? [String: Any])?["value"] as? String ?? (entry["status"] as? String)
        let loaded = (entry["loaded"] as? Bool) ?? (state.map { $0.lowercased() != "unloaded" } ?? true)
        return Status(model: model, loaded: loaded)
    }

    /// Greedy, no thinking (Qwen's templates think by default, which would take seconds), at most `maxTokens`.
    /// Thinking is turned off both ways servers know (llama.cpp and vLLM read `chat_template_kwargs`, Ollama
    /// `reasoning_effort`); `plain` leaves those out, for a server that refuses a field it doesn't know.
    func chatRequest(model: String, system: String, user: String, maxTokens: Int, timeout: TimeInterval,
                     plain: Bool = false) -> URLRequest {
        var request = URLRequest(url: base.appendingPathComponent("v1/chat/completions"), timeoutInterval: timeout)
        request.httpMethod = "POST"
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        var body: [String: Any] = [
            "model": model,
            "messages": [["role": "system", "content": system], ["role": "user", "content": user]],
            "temperature": 0,
            "max_tokens": maxTokens,
            "stream": false,
        ]
        if !plain {
            body["chat_template_kwargs"] = ["enable_thinking": false]
            body["reasoning_effort"] = "none"
        }
        request.httpBody = try? JSONSerialization.data(withJSONObject: body)
        return request
    }

    /// The answer's text, without any thinking the server left in it; nil when there's none.
    static func answer(from data: Data) -> String? {
        guard let json = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
              let message = (json["choices"] as? [[String: Any]])?.first?["message"] as? [String: Any],
              var text = message["content"] as? String else { return nil }
        if let end = text.range(of: "</think>") { text = String(text[end.upperBound...]) }
        text = text.trimmingCharacters(in: .whitespacesAndNewlines)
        return text.isEmpty ? nil : text
    }

    // MARK: Calls (blocking: for the correction model's queue)

    /// The server's model, or nil when nothing answers there.
    func check(timeout: TimeInterval = 1) -> Status? {
        guard let (data, status) = Self.send(modelsRequest(timeout: timeout)), (200..<300).contains(status) else { return nil }
        return Self.status(from: data, wanted: model)
    }

    func complete(model: String, system: String, user: String, maxTokens: Int, timeout: TimeInterval) throws -> String {
        let began = Date()
        guard var (data, status) = Self.send(chatRequest(model: model, system: system, user: user, maxTokens: maxTokens, timeout: timeout))
        else { throw Failure.unreachable }
        if status == 400 || status == 422 {   // a field it doesn't know: once more without them
            let left = timeout - Date().timeIntervalSince(began)
            guard left > 0.2, let again = Self.send(chatRequest(model: model, system: system, user: user, maxTokens: maxTokens,
                                                                timeout: left, plain: true)) else { throw Failure.unreachable }
            (data, status) = again
        }
        guard (200..<300).contains(status) else { throw Failure.unreachable }
        guard let text = Self.answer(from: data) else { throw Failure.badAnswer }
        return text
    }

    private static let session: URLSession = {
        let configuration = URLSessionConfiguration.ephemeral
        configuration.connectionProxyDictionary = [:]   // straight to this Mac, never through a proxy
        configuration.waitsForConnectivity = false
        return URLSession(configuration: configuration)
    }()

    /// The body and the HTTP status; nil when the request failed or timed out.
    private static func send(_ request: URLRequest) -> (Data, Int)? {
        let done = DispatchSemaphore(value: 0)
        nonisolated(unsafe) var result: (Data, Int)?
        session.dataTask(with: request) { data, response, _ in
            if let data, let http = response as? HTTPURLResponse { result = (data, http.statusCode) }
            done.signal()
        }.resume()
        done.wait()
        return result
    }
}
