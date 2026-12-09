import CLlama
import CryptoKit
import Foundation

/// A Qwen model that Cadabra can download for correction. Pinned to one Hugging Face revision and
/// checked against its SHA-256 after downloading.
enum CorrectionModel: String, CaseIterable, Identifiable {
    case qwen4A3B, qwen36bA3B, qwen4B

    var id: String { rawValue }

    /// One file of a model: llama.cpp splits big ones (…-00001-of-00002.gguf), loaded from the first with
    /// the others next to it.
    struct Part {
        let name: String
        let sha256: String
        let bytes: Int64
    }

    var parts: [Part] {
        switch self {
        case .qwen4A3B: [
            Part(name: "Qwen4-35B-A3B-UD-Q4_K_XL-00001-of-00002.gguf",
                 sha256: "c70ce391c1a6bb464837e52c5c5648292cb48b7ab38fb01b2238ed0676b97cb8", bytes: 24_719_106_144),
            Part(name: "Qwen4-35B-A3B-UD-Q4_K_XL-00002-of-00002.gguf",
                 sha256: "419b93856e79a6f2338160d98d3b6b75042c57786af92c3010405b7b808dc4b4", bytes: 11_520_258_240),
        ]
        case .qwen36bA3B: [Part(name: "Qwen3.6-35B-A3B-UD-Q4_K_M.gguf",
                                sha256: "ac0e2c1189e055faa36eff361580e79c5bd6f8e76bffb4ce547f167d53e31a61", bytes: 22_134_528_992)]
        case .qwen4B: [Part(name: "Qwen3.5-4B-Q4_K_M.gguf",
                            sha256: "00fe7986ff5f6b463e62455821146049db6f9313603938a70800d1fb69ef11a4", bytes: 2_740_937_888)]
        }
    }

    /// Where a part is downloaded from: pinned to one Hugging Face revision.
    func url(of part: Part) -> URL {
        switch self {
        case .qwen4A3B: URL(string: "https://huggingface.co/unsloth/Qwen4-35B-A3B-GGUF/resolve/85a51187d937d87d799be9a10fa30732ee31432c/UD-Q4_K_XL/\(part.name)")!
        case .qwen36bA3B: URL(string: "https://huggingface.co/unsloth/Qwen3.6-35B-A3B-GGUF/resolve/a483e9e6cbd595906af30beda3187c2663a1118c/\(part.name)")!
        case .qwen4B: URL(string: "https://huggingface.co/unsloth/Qwen3.5-4B-GGUF/resolve/e87f176479d0855a907a41277aca2f8ee7a09523/\(part.name)")!
        }
    }

    /// The file llama.cpp is pointed at.
    var fileName: String { parts[0].name }

    var bytes: Int64 { parts.reduce(0) { $0 + $1.bytes } }

    var title: String {
        let size = ByteCountFormatter.string(fromByteCount: bytes, countStyle: .file)
        switch self {
        case .qwen4A3B: return t("Qwen4 35B-A3B（\(size)，最准，需要 64GB 以上内存）", "Qwen4 35B-A3B (\(size), the most accurate, needs 64 GB of memory or more)")
        case .qwen36bA3B: return t("Qwen3.6 35B-A3B（\(size)，需要 48GB 以上内存）", "Qwen3.6 35B-A3B (\(size), needs 48 GB of memory or more)")
        case .qwen4B: return t("Qwen3.5 4B（\(size)，适合内存较小的 Mac）", "Qwen3.5 4B (\(size), for Macs with less memory)")
        }
    }

    /// The biggest model this Mac has room for. Qwen4 (36 GB) needs 64 GB: Metal can use only about three
    /// quarters of the memory. (Qwen3.6's 2-bit file corrected as well on 691 saved dictations in half the
    /// memory, but stopped applying a learned word that is also a common one: 对应 → dwin.)
    static var recommended: CorrectionModel { recommended(memory: ProcessInfo.processInfo.physicalMemory) }

    static func recommended(memory: UInt64) -> CorrectionModel {
        memory >= 64 << 30 ? .qwen4A3B : memory >= 48 << 30 ? .qwen36bA3B : .qwen4B
    }

    /// The saved choice; "qwen35bA3B" was the bigger model until 1.4.3.
    init?(saved: String) {
        self.init(rawValue: saved == "qwen35bA3B" ? "qwen36bA3B" : saved)
    }

    static let directory = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
        .appendingPathComponent("Cadabra/Models")

    /// CADABRA_LLM_MODEL (a .gguf path) overrides the downloaded file, for the command line.
    var localURL: URL {
        if let path = ProcessInfo.processInfo.environment["CADABRA_LLM_MODEL"] { return URL(fileURLWithPath: path) }
        return Self.directory.appendingPathComponent(fileName)
    }

    func localURL(of part: Part) -> URL { Self.directory.appendingPathComponent(part.name) }

    /// The parts still to download.
    var missing: [Part] { parts.filter { !FileManager.default.fileExists(atPath: localURL(of: $0).path) } }

    var isDownloaded: Bool {
        ProcessInfo.processInfo.environment["CADABRA_LLM_MODEL"] != nil ? FileManager.default.fileExists(atPath: localURL.path) : missing.isEmpty
    }
}

/// Optional second pass that fixes misheard words from the sentence's context: a Qwen model run in
/// this process by llama.cpp (Metal). Nothing is sent anywhere; the only network use is downloading
/// the model, once, when the user clicks Download. Any failure, timeout or implausible answer leaves
/// the text as recognized.
final class Corrector: NSObject, ObservableObject, @unchecked Sendable {
    static let shared = Corrector()
    static let timeout: TimeInterval = 8

    enum State: Equatable {
        /// `resting`: unloaded after a while unused to give the memory back; loads again when a recording starts.
        case off, needsDownload, downloading(Double), loading, ready, resting, failed(String)
    }

    /// Changed on the main thread only.
    @Published private(set) var state = State.off

    enum Failure: LocalizedError {
        case notReady, loadFailed, decodeFailed, tooLong, timedOut, badAnswer, checksum

        var errorDescription: String? {
            switch self {
            case .loadFailed: t("纠错模型加载失败", "Could not load the correction model")
            case .checksum: t("下载的文件校验不对，已丢弃，请重新下载", "The download didn’t match its checksum and was discarded; please download again")
            default: t("纠错失败", "Correction failed")
            }
        }
    }

    /// Unused this long, the model is unloaded (it holds many GB) until the next recording.
    static let restAfter: TimeInterval = 15 * 60

    /// Only a model that takes more than a third of the memory is put to rest: loading many GB again
    /// stalls the whole Mac for seconds, just when the user starts talking, which is worth avoiding
    /// wherever the memory can be spared.
    static func rests(modelBytes: UInt64, memory: UInt64 = ProcessInfo.processInfo.physicalMemory) -> Bool {
        modelBytes > memory / 3
    }

    private let queue = DispatchQueue(label: "Cadabra.llm", qos: .userInitiated)
    private var rest: DispatchWorkItem?
    private var model: OpaquePointer?
    private var context: OpaquePointer?
    private var sampler: UnsafeMutablePointer<llama_sampler>?
    private var loaded: CorrectionModel?
    private var wanted: CorrectionModel?
    private var download: URLSessionDownloadTask?
    private lazy var session = URLSession(configuration: .ephemeral, delegate: self, delegateQueue: .main)

    // MARK: Lifecycle (main thread)

    /// Loads the model when correction is on and the file is here; frees it when off.
    func configure(enabled: Bool, model choice: CorrectionModel) {
        wanted = enabled ? choice : nil
        guard enabled else {
            cancelDownload()
            state = .off
            queue.async { self.unload() }
            return
        }
        if case .downloading = state {
            if Self.part(of: download?.taskDescription)?.model == choice { return }
            cancelDownload()   // the user picked another model meanwhile
        }
        guard choice.isDownloaded else {
            state = .needsDownload
            queue.async { self.unload() }
            return
        }
        state = .loading
        queue.async {
            if self.loaded == choice { return DispatchQueue.main.async { self.finishLoad(choice, nil) } }
            self.unload()
            let error = self.load(choice.localURL)
            if error == nil { self.loaded = choice }
            DispatchQueue.main.async { self.finishLoad(choice, error) }
        }
    }

    private func finishLoad(_ choice: CorrectionModel, _ error: Error?) {
        guard wanted == choice else { return }
        state = error.map { .failed($0.localizedDescription) } ?? .ready
        if error == nil { scheduleRest() }
    }

    /// A recording started: load the model again if it was put to rest, so it is likely ready when the
    /// text is. A dictation never waits for it (see `isReady`).
    func wake() {
        guard state == .resting, let wanted else { return }
        configure(enabled: true, model: wanted)
    }

    /// Loaded and not busy loading: correcting now won't wait behind a multi-GB load.
    var isReady: Bool { state == .ready }

    /// Just used (or loaded): unload after `restAfter` more without use, if the model is big for this Mac.
    /// Main thread.
    func scheduleRest() {
        rest?.cancel()
        guard let wanted, Self.rests(modelBytes: UInt64(wanted.bytes)) else { return }
        let work = DispatchWorkItem { [weak self] in
            guard let self, self.state == .ready else { return }
            self.state = .resting
            self.queue.async { self.unload() }
        }
        rest = work
        DispatchQueue.main.asyncAfter(deadline: .now() + Self.restAfter, execute: work)
    }

    /// Only after the user clicked Download.
    func startDownload(_ choice: CorrectionModel) {
        cancelDownload()
        state = .downloading(0)
        downloadNext(choice)
    }

    /// The next part of `choice` still missing; with none left, the model is loaded. Main thread.
    private func downloadNext(_ choice: CorrectionModel) {
        guard let part = choice.missing.first, let index = choice.parts.firstIndex(where: { $0.name == part.name }) else {
            if let wanted { configure(enabled: true, model: wanted) } else { state = .off }
            return
        }
        download = session.downloadTask(with: choice.url(of: part))
        download?.taskDescription = "\(choice.rawValue)#\(index)"
        download?.resume()
    }

    /// Which model and part a download task is for.
    private static func part(of description: String?) -> (model: CorrectionModel, index: Int)? {
        guard let pieces = description?.split(separator: "#"), pieces.count == 2,
              let model = CorrectionModel(rawValue: String(pieces[0])), let index = Int(pieces[1]), index < model.parts.count else { return nil }
        return (model, index)
    }

    func cancelDownload() {
        download?.cancel()
        download = nil
        if case .downloading = state { state = wanted == nil ? .off : .needsDownload }
    }

    func shutDown() {
        queue.sync { unload() }
    }

    // MARK: Correction

    /// `learned`: the user's earlier fixes. `keep`: words the answer may not take out.
    /// `context`: the text around the cursor where this goes, for names and how they are written.
    func correct(_ text: String, vocabulary: String, learned: Hints = Hints(), keep: [String] = [],
                 context: FocusContext? = nil) async throws -> String {
        try await withCheckedThrowingContinuation { continuation in
            queue.async {
                continuation.resume(with: Result {
                    try self.run(text, vocabulary: vocabulary, learned: learned, keep: keep, context: context)
                })
            }
        }
    }

    /// For the command line: loads a model synchronously.
    func loadForCommandLine(_ choice: CorrectionModel) throws {
        try queue.sync {
            if let error = load(choice.localURL) { throw error }
            loaded = choice
        }
    }

    private func run(_ text: String, vocabulary: String, learned: Hints, keep: [String], context around: FocusContext?) throws -> String {
        guard let model, let context, let sampler else { throw Failure.notReady }
        let vocab = llama_model_get_vocab(model)
        let (system, user) = Self.prompt("correctPrompt", ["text": text, "vocabulary": vocabulary, "sure": learned.sure, "once": learned.once], around)
        let inputTokens = tokenize(text, vocab: vocab).count
        let output = try generate(system: system, user: user, maxTokens: inputTokens * 2 + 64, timeout: Self.timeout)
        guard let answer = Self.answer(output, for: text, keep: keep) else { throw Failure.badAnswer }
        return answer
    }

    /// Greedy generation from the model's chat template, up to `maxTokens` or the end of the answer. On the queue.
    private func generate(system: String, user: String, maxTokens: Int, timeout: TimeInterval) throws -> String {
        guard let model, let context, let sampler else { throw Failure.notReady }
        let vocab = llama_model_get_vocab(model)
        var tokens = tokenize(prompt(system: system, user: user), vocab: vocab)
        guard tokens.count + maxTokens < llama_n_ctx(context) else { throw Failure.tooLong }

        let deadline = Date().addingTimeInterval(timeout)
        llama_memory_clear(llama_get_memory(context), true)
        llama_sampler_reset(sampler)
        let status = tokens.withUnsafeMutableBufferPointer { llama_decode(context, llama_batch_get_one($0.baseAddress, Int32($0.count))) }
        guard status == 0 else { throw Failure.decodeFailed }

        var output = Data()
        var piece = [CChar](repeating: 0, count: 256)
        for _ in 0..<maxTokens {
            guard Date() < deadline else { throw Failure.timedOut }
            var token = llama_sampler_sample(sampler, context, -1)
            if llama_vocab_is_eog(vocab, token) { break }
            let n = llama_token_to_piece(vocab, token, &piece, Int32(piece.count), 0, false)
            if n > 0 { output.append(contentsOf: piece[0..<Int(n)].map { UInt8(bitPattern: $0) }) }
            guard llama_decode(context, llama_batch_get_one(&token, 1)) == 0 else { throw Failure.decodeFailed }
        }
        return String(decoding: output, as: UTF8.self)
    }

    // MARK: Translating into English

    /// `text` in English, whatever language it was said in. Same hints as `correct`, so misheard names
    /// come out right; the text around the cursor shows how names are written there.
    func translate(_ text: String, vocabulary: String, learned: Hints = Hints(), context around: FocusContext? = nil) async throws -> String {
        try await withCheckedThrowingContinuation { continuation in
            queue.async {
                continuation.resume(with: Result {
                    guard let model = self.model else { throw Failure.notReady }
                    let (system, user) = Self.prompt("translatePrompt", ["text": text, "vocabulary": vocabulary, "sure": learned.sure], around)
                    let tokens = self.tokenize(text, vocab: llama_model_get_vocab(model)).count
                    let output = try self.generate(system: system, user: user,
                                                   maxTokens: min(2500, tokens * 4 + 100), timeout: 45)
                    guard let english = Self.translation(output) else { throw Failure.badAnswer }
                    return english
                })
            }
        }
    }

    // MARK: Rewriting by voice

    /// Waits for the model, loading it again if it was put to rest. Throws when correction is off or the
    /// model isn't downloaded.
    @MainActor
    func ready() async throws {
        if state == .resting { wake() }
        let deadline = Date().addingTimeInterval(120)
        while Date() < deadline {
            switch state {
            case .ready: return
            case .loading, .resting: try await Task.sleep(for: .milliseconds(100))
            default: throw Failure.notReady
            }
        }
        throw Failure.timedOut
    }

    /// `selection` rewritten as `instruction` says, or with no selection, new text for the cursor.
    func rewrite(_ selection: String?, instruction: String, context: FocusContext?) async throws -> String {
        try await withCheckedThrowingContinuation { continuation in
            queue.async {
                continuation.resume(with: Result {
                    guard let model = self.model else { throw Failure.notReady }
                    let vocab = llama_model_get_vocab(model)
                    let (system, user) = Self.prompt("rewritePrompt", ["selection": selection ?? "", "instruction": instruction], context)
                    let maxTokens = selection.map { $0.isEmpty ? 800 : min(2500, self.tokenize($0, vocab: vocab).count * 3 + 200) } ?? 800
                    let output = try self.generate(system: system, user: user, maxTokens: maxTokens, timeout: 90)
                    let text = Self.cleanRewrite(output)
                    guard !text.isEmpty else { throw Failure.badAnswer }
                    return text
                })
            }
        }
    }

    /// The answer without thinking, tags, a code fence or quotes around the whole of it.
    static func cleanRewrite(_ output: String) -> String {
        Core.text(["op": "cleanRewrite", "output": output]) as? String ?? output
    }

    /// The model's output as a correction of `text`, or nil when it is something else. Changes that don't
    /// look like fixing a mishearing are undone, and so is one that takes out one of the `keep` words.
    static func answer(_ output: String, for text: String, keep: [String] = []) -> String? {
        Core.text(["op": "answer", "output": output, "text": text, "keep": keep]) as? String
    }

    /// The model's output as an English translation, or nil when it left most of it in Chinese.
    static func translation(_ output: String) -> String? {
        Core.text(["op": "translation", "output": output]) as? String
    }

    /// (system, user) for the model, from the core's `op` (core/src/corrector.rs).
    private static func prompt(_ op: String, _ request: [String: String], _ around: FocusContext?) -> (String, String) {
        var request: [String: Any] = request
        request["op"] = op
        request["before"] = around?.before ?? ""
        request["after"] = around?.after ?? ""
        let parts = Core.text(request) as? [String: String]
        return (parts?["system"] ?? "", parts?["user"] ?? "")
    }

    /// The model's own chat template, with thinking switched off for templates that have it.
    private func prompt(system: String, user: String) -> String {
        let template = llama_model_chat_template(model, nil)
        // Qwen4's template opens with a system turn of its own that sets the reasoning effort, and with it
        // off closes the thinking at once (no newlines); llama.cpp's built-in templates don't know it.
        if let template, String(cString: template).contains("Reasoning effort is set to ") {
            return Core.text(["op": "qwenFourPrompt", "system": system, "user": user]) as? String ?? ""
        }
        let roles = [strdup("system"), strdup("user")]
        let contents = [strdup(system), strdup(user)]
        defer { (roles + contents).forEach { free($0) } }
        var messages = [llama_chat_message(role: roles[0], content: contents[0]),
                        llama_chat_message(role: roles[1], content: contents[1])]
        var buffer = [CChar](repeating: 0, count: 8192)
        var n = llama_chat_apply_template(template, &messages, 2, true, &buffer, Int32(buffer.count))
        if n > buffer.count {
            buffer = [CChar](repeating: 0, count: Int(n) + 1)
            n = llama_chat_apply_template(template, &messages, 2, true, &buffer, Int32(buffer.count))
        }
        guard n > 0 else {
            return Core.text(["op": "chatmlPrompt", "system": system, "user": user]) as? String ?? ""
        }
        var text = String(decoding: buffer[0..<Int(n)].map { UInt8(bitPattern: $0) }, as: UTF8.self)
        if let template, String(cString: template).contains("<think>") { text += "<think>\n\n</think>\n\n" }
        return text
    }

    private func tokenize(_ text: String, vocab: OpaquePointer?) -> [llama_token] {
        let utf8 = Array(text.utf8CString)
        var tokens = [llama_token](repeating: 0, count: utf8.count + 16)
        var n = llama_tokenize(vocab, utf8, Int32(utf8.count - 1), &tokens, Int32(tokens.count), false, true)
        if n < 0 {
            tokens = [llama_token](repeating: 0, count: Int(-n))
            n = llama_tokenize(vocab, utf8, Int32(utf8.count - 1), &tokens, Int32(tokens.count), false, true)
        }
        return Array(tokens.prefix(Int(max(n, 0))))
    }

    // MARK: Loading (on the queue)

    private func load(_ url: URL) -> Error? {
        Self.initBackend
        var modelParams = llama_model_default_params()
        modelParams.n_gpu_layers = -1
        guard let model = llama_model_load_from_file(url.path, modelParams) else { return Failure.loadFailed }
        var contextParams = llama_context_default_params()
        contextParams.n_ctx = 4096
        contextParams.n_batch = 4096
        guard let context = llama_init_from_model(model, contextParams) else {
            llama_model_free(model)
            return Failure.loadFailed
        }
        let sampler = llama_sampler_chain_init(llama_sampler_chain_default_params())
        llama_sampler_chain_add(sampler, llama_sampler_init_greedy())
        self.model = model
        self.context = context
        self.sampler = sampler
        return nil
    }

    private func unload() {
        if let sampler { llama_sampler_free(sampler) }
        if let context { llama_free(context) }
        if let model { llama_model_free(model) }
        sampler = nil
        context = nil
        model = nil
        loaded = nil
    }

    private static let initBackend: Void = {
        llama_log_set({ _, _, _ in }, nil)
        llama_backend_init()
    }()
}

extension Corrector: URLSessionDownloadDelegate {
    func urlSession(_ session: URLSession, downloadTask: URLSessionDownloadTask, didWriteData _: Int64,
                    totalBytesWritten: Int64, totalBytesExpectedToWrite: Int64) {
        guard downloadTask == download, let (model, index) = Self.part(of: downloadTask.taskDescription) else { return }
        // The parts already here count as done.
        let missing = Set(model.missing.map(\.name))
        let done = model.parts.enumerated().filter { $0.offset != index && !missing.contains($0.element.name) }.reduce(Int64(0)) { $0 + $1.element.bytes }
        state = .downloading(Double(done + totalBytesWritten) / Double(max(model.bytes, 1)))
    }

    func urlSession(_ session: URLSession, downloadTask: URLSessionDownloadTask, didFinishDownloadingTo location: URL) {
        guard downloadTask == download, let (choice, index) = Self.part(of: downloadTask.taskDescription) else { return }
        download = nil
        let part = choice.parts[index]
        // The temporary file is gone once this returns, so move it now and verify off the main thread.
        let partial = CorrectionModel.directory.appendingPathComponent(part.name + ".part")
        do {
            try FileManager.default.createDirectory(at: CorrectionModel.directory, withIntermediateDirectories: true)
            try? FileManager.default.removeItem(at: partial)
            try FileManager.default.moveItem(at: location, to: partial)
        } catch {
            state = .failed(error.localizedDescription)
            return
        }
        state = .loading
        DispatchQueue.global(qos: .utility).async {
            let ok = Self.sha256(of: partial) == part.sha256
            if ok { try? FileManager.default.moveItem(at: partial, to: choice.localURL(of: part)) } else { try? FileManager.default.removeItem(at: partial) }
            DispatchQueue.main.async {
                guard ok else { self.state = .failed(Failure.checksum.localizedDescription); return }
                guard self.wanted == choice else { self.state = self.wanted == nil ? .off : self.state; return }
                self.state = .downloading(Double(choice.bytes - choice.missing.reduce(0) { $0 + $1.bytes }) / Double(choice.bytes))
                self.downloadNext(choice)
            }
        }
    }

    func urlSession(_ session: URLSession, task: URLSessionTask, didCompleteWithError error: Error?) {
        guard let error, task == download else { return }
        download = nil
        if (error as NSError).code == NSURLErrorCancelled { return }
        state = .failed(error.localizedDescription)
    }

    private static func sha256(of url: URL) -> String? {
        guard let handle = try? FileHandle(forReadingFrom: url) else { return nil }
        defer { try? handle.close() }
        var hasher = SHA256()
        while let chunk = try? handle.read(upToCount: 8 << 20), !chunk.isEmpty { hasher.update(data: chunk) }
        return hasher.finalize().map { String(format: "%02x", $0) }.joined()
    }
}

/// Translate into English, as a dictation goes through it: corrected first, exactly as without translation, then
/// the corrected sentence translated; if that fails, the text goes in untranslated. The model steps are passed in.
struct EnglishDictation: Equatable {
    var corrected: String?
    var translated: String?
    /// The translation failed (or the model never got ready): the text goes in untranslated.
    var failed = false

    /// What gets typed.
    func text(recognized: String) -> String { translated ?? corrected ?? recognized }

    /// The user's edits to what was typed are mishearings to learn from, unless it's a translation (not what was said).
    static func learnable(translated: String?) -> Bool { translated == nil }

    /// `translating` is told the sentence being translated when correction changed it.
    @MainActor
    static func make(_ recognized: String, ready: () async throws -> Void, correct: (String) async -> String?,
                     translate: (String) async throws -> String, translating: (String) -> Void = { _ in }) async -> EnglishDictation {
        var result = EnglishDictation()
        do {
            try await ready()
            result.corrected = await correct(recognized)
            let source = result.corrected ?? recognized
            if source != recognized { translating(source) }
            result.translated = try await translate(source)
        } catch {
            result.failed = true
        }
        return result
    }
}
