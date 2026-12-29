import Foundation
import Network
import Testing
@testable import Cadabra

/// The correction model's work can go to an OpenAI-compatible server already running on this Mac
/// (llama-server, Ollama…) instead of the built-in model.
@Suite struct LocalModelServerTests {
    @Test func addressesAreReadTheWayPeopleWriteThem() {
        for address in ["127.0.0.1:8080", "http://127.0.0.1:8080", "http://127.0.0.1:8080/", "http://127.0.0.1:8080/v1", " http://127.0.0.1:8080/v1/ "] {
            #expect(LocalModelServer(address: address)?.base.absoluteString == "http://127.0.0.1:8080", "\(address)")
        }
        #expect(LocalModelServer(address: "localhost:11434", model: " qwen3:30b ")?.model == "qwen3:30b")
        #expect(LocalModelServer(address: "localhost:11434")?.model == nil)
        #expect(LocalModelServer(address: "") == nil)
        #expect(LocalModelServer(address: "ftp://127.0.0.1") == nil)
    }

    @Test func aServerThatSaysWhetherItsModelIsLoaded() throws {
        let listing = #"{"object":"list","data":[{"id":"big-model","status":{"value":"unloaded"}},{"id":"big-model-alias","status":{"value":"unloaded"}}]}"#
        #expect(LocalModelServer.status(from: Data(listing.utf8)) == .init(model: "big-model", loaded: false))
        let loaded = listing.replacingOccurrences(of: "unloaded", with: "loaded")
        #expect(LocalModelServer.status(from: Data(loaded.utf8)) == .init(model: "big-model", loaded: true))
    }

    @Test func aServerThatDoesntSayIsTakenAsReady() {
        // Ollama lists every model it has, saying nothing about memory.
        let listing = #"{"object":"list","data":[{"id":"llama3.2:3b","object":"model"},{"id":"qwen3:30b","object":"model"}]}"#
        #expect(LocalModelServer.status(from: Data(listing.utf8)) == .init(model: "llama3.2:3b", loaded: true))
        #expect(LocalModelServer.status(from: Data(listing.utf8), wanted: "qwen3:30b") == .init(model: "qwen3:30b", loaded: true))
        // A name it doesn't list is asked for anyway.
        #expect(LocalModelServer.status(from: Data(listing.utf8), wanted: "other") == .init(model: "other", loaded: true))
        #expect(LocalModelServer.status(from: Data("not json".utf8)) == nil)
        #expect(LocalModelServer.status(from: Data(#"{"data":[]}"#.utf8)) == nil)
    }

    @Test func requestsAreGreedyWithThinkingOff() throws {
        let server = try #require(LocalModelServer(address: "127.0.0.1:8080"))
        let request = server.chatRequest(model: "m", system: "fix it", user: "text", maxTokens: 70, timeout: 3)
        #expect(request.url?.absoluteString == "http://127.0.0.1:8080/v1/chat/completions")
        #expect(request.timeoutInterval == 3)
        let body = try #require(try JSONSerialization.jsonObject(with: request.httpBody ?? Data()) as? [String: Any])
        #expect(body["model"] as? String == "m")
        #expect(body["temperature"] as? Int == 0)
        #expect(body["max_tokens"] as? Int == 70)
        #expect((body["chat_template_kwargs"] as? [String: Bool])?["enable_thinking"] == false)
        #expect(body["reasoning_effort"] as? String == "none")
        let messages = try #require(body["messages"] as? [[String: String]])
        #expect(messages == [["role": "system", "content": "fix it"], ["role": "user", "content": "text"]])
        let plain = try #require(try JSONSerialization.jsonObject(with: server.chatRequest(model: "m", system: "", user: "", maxTokens: 1, timeout: 1, plain: true).httpBody ?? Data()) as? [String: Any])
        #expect(plain["chat_template_kwargs"] == nil && plain["reasoning_effort"] == nil)
    }

    @Test func answersLoseAnyThinking() {
        func answer(_ content: String) -> String? {
            let json = try! JSONSerialization.data(withJSONObject: ["choices": [["message": ["role": "assistant", "content": content]]]])
            return LocalModelServer.answer(from: json)
        }
        #expect(answer("记得把代码 push 到 GitHub 上") == "记得把代码 push 到 GitHub 上")
        #expect(answer("<think>\nhmm\n</think>\n\n 改好了 ") == "改好了")
        #expect(answer("  ") == nil)
        #expect(LocalModelServer.answer(from: Data("{}".utf8)) == nil)
    }

    @Test func roughTokenCountsWithoutTheBuiltInModel() {
        #expect(Corrector.estimatedTokens("记得把代码推到上面") >= 9)
        #expect(Corrector.estimatedTokens("push it to main") >= 4)
        #expect(Corrector.estimatedTokens("") == 1)
    }

    // MARK: Over HTTP

    @Test func talksToARunningServer() async throws {
        let stub = try await StubServer { method, path, body in
            if method == "GET", path == "/v1/models" { return (200, #"{"data":[{"id":"stub-model"}]}"#) }
            if method == "POST", path == "/v1/chat/completions" {
                let request = try? JSONSerialization.jsonObject(with: body) as? [String: Any]
                let user = ((request?["messages"] as? [[String: String]])?.last?["content"]) ?? ""
                return (200, #"{"choices":[{"message":{"content":"fixed: "# + user + #""}}]}"#)
            }
            return (404, "{}")
        }
        defer { stub.stop() }
        let server = try #require(LocalModelServer(address: "127.0.0.1:\(stub.port)"))
        #expect(server.check(timeout: 5) == .init(model: "stub-model", loaded: true))
        #expect(try server.complete(model: "stub-model", system: "s", user: "hello", maxTokens: 10, timeout: 5) == "fixed: hello")
    }

    @Test func aServerThatRefusesUnknownFieldsIsAskedPlainly() async throws {
        let stub = try await StubServer { _, _, body in
            let request = (try? JSONSerialization.jsonObject(with: body) as? [String: Any]) ?? [:]
            if request["reasoning_effort"] != nil { return (400, #"{"error":"unknown field reasoning_effort"}"#) }
            return (200, #"{"choices":[{"message":{"content":"plain answer"}}]}"#)
        }
        defer { stub.stop() }
        let server = try #require(LocalModelServer(address: "127.0.0.1:\(stub.port)"))
        #expect(try server.complete(model: "m", system: "s", user: "u", maxTokens: 10, timeout: 5) == "plain answer")
        #expect(stub.requests == 2)
    }

    @Test func nothingListeningIsNoServer() async throws {
        // A port that was just freed: the connection is refused at once.
        let stub = try await StubServer { _, _, _ in (200, "{}") }
        let port = stub.port
        stub.stop()
        try await Task.sleep(for: .milliseconds(100))
        let server = try #require(LocalModelServer(address: "127.0.0.1:\(port)"))
        let began = Date()
        #expect(server.check() == nil)
        #expect(throws: LocalModelServer.Failure.self) { try server.complete(model: "m", system: "", user: "", maxTokens: 1, timeout: 1) }
        #expect(Date().timeIntervalSince(began) < 1.5)
    }
}

/// A one-request-per-connection HTTP server on a free local port, answering with `handle(method, path, body)`.
final class StubServer: @unchecked Sendable {
    private let listener: NWListener
    private let handle: @Sendable (String, String, Data) -> (Int, String)
    private let lock = NSLock()
    /// Its own queue: a serial one gets a thread even while the whole suite keeps the shared ones busy
    /// (on `queue` the stub could go unanswered until the client gave up).
    private let queue = DispatchQueue(label: "StubServer")
    private var count = 0
    var requests: Int { lock.withLock { count } }
    var port: UInt16 { listener.port?.rawValue ?? 0 }

    init(handle: @escaping @Sendable (String, String, Data) -> (Int, String)) async throws {
        let parameters = NWParameters.tcp
        parameters.requiredLocalEndpoint = .hostPort(host: "127.0.0.1", port: .any)
        listener = try NWListener(using: parameters)
        self.handle = handle
        listener.newConnectionHandler = { [weak self] connection in self?.serve(connection) }
        await withCheckedContinuation { (ready: CheckedContinuation<Void, Never>) in
            let once = NSLock()
            nonisolated(unsafe) var resumed = false
            listener.stateUpdateHandler = { state in
                guard case .ready = state else { return }
                once.withLock { if !resumed { resumed = true; ready.resume() } }
            }
            listener.start(queue: queue)
        }
    }

    func stop() { listener.cancel() }

    private func serve(_ connection: NWConnection) {
        connection.start(queue: queue)
        receive(connection, Data())
    }

    private func receive(_ connection: NWConnection, _ buffer: Data) {
        connection.receive(minimumIncompleteLength: 1, maximumLength: 65536) { [weak self] data, _, done, _ in
            guard let self else { return }
            var buffer = buffer
            if let data { buffer.append(data) }
            guard let end = buffer.range(of: Data("\r\n\r\n".utf8)) else {
                return done ? connection.cancel() : self.receive(connection, buffer)
            }
            let head = String(decoding: buffer[..<end.lowerBound], as: UTF8.self)
            let length = head.split(separator: "\r\n").first { $0.lowercased().hasPrefix("content-length:") }
                .flatMap { Int($0.split(separator: ":")[1].trimmingCharacters(in: .whitespaces)) } ?? 0
            let body = buffer[end.upperBound...]
            guard body.count >= length else { return self.receive(connection, buffer) }
            let words = head.split(separator: " ")
            self.lock.withLock { self.count += 1 }
            let (status, text) = self.handle(String(words[0]), String(words[1]), Data(body.prefix(length)))
            let payload = Data(text.utf8)
            let response = "HTTP/1.1 \(status) X\r\nContent-Type: application/json\r\nContent-Length: \(payload.count)\r\nConnection: close\r\n\r\n"
            connection.send(content: Data(response.utf8) + payload, completion: .contentProcessed { _ in connection.cancel() })
        }
    }
}
