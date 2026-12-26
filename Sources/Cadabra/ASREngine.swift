import AppKit
import CCadabraCore
import CSherpaOnnx
import Foundation

struct Transcript {
    let text: String
    let duration: Double   // seconds of audio
    let latency: Double    // seconds spent decoding
    /// Words the word memory found less surely: for the correction model, as leads.
    var hints: [MemoryHint] = []
    /// How sure the model was of the words, on average (1 where it doesn't say). Over silence or breath it still
    /// writes "Yeah." or "嗯。", but unsurely: the recording bar waits for a surer reading before showing anything.
    var confidence: Float = 1
}

enum ASRError: LocalizedError {
    case modelMissing(String)
    case loadFailed

    var errorDescription: String? {
        switch self {
        case .modelMissing(let path): t("找不到模型文件：\(path)", "Model file not found: \(path)")
        case .loadFailed: t("SenseVoice 模型加载失败", "Could not load the SenseVoice model")
        }
    }
}

/// SenseVoice-Small, run through onnxruntime and decoded here (with a bias toward the user's words, see
/// `HotwordDecoder`); sherpa-onnx's recognizer is the fallback, and what CADABRA_ASR=sherpa uses.
/// Loading and decoding run on one serial queue, so a transcription requested while the model (re)loads
/// simply waits for it.
final class ASREngine: @unchecked Sendable {
    static let sampleRate = 16000

    private let queue = DispatchQueue(label: "Cadabra.asr", qos: .userInitiated)
    private var net: SenseVoiceNet?
    private var recognizer: OpaquePointer?
    private var language = Language.auto
    private var loadError: Error?
    private var decoder: (words: [String], decoder: HotwordDecoder)?
    /// The word memory in use (core/src/memory.rs), and the hints the recording being read has collected.
    private var memory: WordMemoryHandle?
    private var hints: [MemoryHint] = []
    /// One piece's read: how sure, the tokens, when they're said, what the word memory found.
    private struct PieceRead { let sure: [Float]; let tokens: [Int]; let times: [Double]?; let hints: [MemoryHint] }
    private var pieceReads = ReadCache<PieceRead>()
    /// Bumped when the word memory changes, so reads made with the old one aren't reused.
    private var memoryVersion = 0

    /// The bundled model, or CADABRA_MODEL_DIR, or models/ in the current directory (for `swift run`).
    static func defaultModelDirectory() -> URL? {
        var candidates: [URL] = []
        if let env = ProcessInfo.processInfo.environment["CADABRA_MODEL_DIR"] {
            candidates.append(URL(fileURLWithPath: env))
        }
        if let resources = Bundle.main.resourceURL {
            candidates.append(resources.appendingPathComponent("model"))
        }
        candidates.append(URL(fileURLWithPath: FileManager.default.currentDirectoryPath)
            .appendingPathComponent("models/sherpa-onnx-sense-voice-zh-en-ja-ko-yue-2024-07-17"))
        return candidates.first { FileManager.default.fileExists(atPath: $0.appendingPathComponent("model.int8.onnx").path) }
    }

    func load(modelDirectory: URL?, language: Language, completion: @escaping (Error?) -> Void) {
        queue.async {
            if let old = self.recognizer { SherpaOnnxDestroyOfflineRecognizer(old) }
            self.recognizer = nil
            self.net = nil
            self.pieceReads = ReadCache()
            self.language = language
            self.loadError = nil
            if ProcessInfo.processInfo.environment["CADABRA_ASR"] != "sherpa", let dir = modelDirectory {
                do {
                    self.net = try SenseVoiceNet(modelDirectory: dir)
                } catch {
                    NSLog("Cadabra: onnxruntime path unavailable, using sherpa-onnx: \(error.localizedDescription)")
                }
            }
            if self.net == nil {
                do {
                    self.recognizer = try Self.makeRecognizer(modelDirectory: modelDirectory, language: language)
                } catch {
                    self.loadError = error
                }
            }
            completion(self.loadError)
        }
    }

    /// Reads with this word memory from now on (a saved memory's bytes); nil or empty: without one. Answers the
    /// words it holds, on the engine's queue (after the model, if that is loading).
    func useMemory(_ data: Data?, completion: (([RememberedWord]) -> Void)? = nil) {
        queue.async {
            self.memory = nil
            self.memoryVersion += 1
            guard let data, !data.isEmpty, let net = self.net, net.givesEncoder,
                  let handle = WordMemoryHandle(pieces: net.pieces), let words = handle.load(data) else {
                completion?([])
                return
            }
            self.memory = handle
            completion?(words)
        }
    }

    /// How many piece reads the last recognition took from the one before (see `ReadCache`).
    var reusedReads: Int { queue.sync { pieceReads.hits } }

    /// Reads everything afresh next time (for tests: the same words either way).
    func forgetReads() { queue.sync { pieceReads = ReadCache() } }

    /// `hotwords`: the user's own words, favoured where the model was unsure (see `HotwordDecoder`).
    func transcribe(_ samples: [Float], hotwords: [String] = []) async throws -> Transcript {
        try await withCheckedThrowingContinuation { continuation in
            queue.async {
                continuation.resume(with: Result { try self.decode(samples, hotwords: hotwords) })
            }
        }
    }

    /// SenseVoice reads a sentence or two at a time, so a long recording is read in pieces, and each cut once more
    /// on its own, so the words across it are heard whole (core/src/pieces.rs).
    private func decode(_ samples: [Float], hotwords: [String]) throws -> Transcript {
        hints = []
        var transcript = try read(samples, hotwords: hotwords)
        transcript.hints = hints
        return transcript
    }

    private func read(_ samples: [Float], hotwords: [String]) throws -> Transcript {
        let pieces = Self.pieces(samples)
        guard pieces.count > 1 else { return try decodePiece(samples, hotwords: hotwords) }
        let start = Date()
        var text = ""
        var sure: [Float] = []
        if let net {
            var reads: [[String: Any]] = []
            let context = [language.rawValue, String(memoryVersion)] + hotwords
            pieceReads.begin()
            defer { pieceReads.end() }
            for piece in pieces {
                let done = try pieceReads.value(samples[piece.read], context: context) { audio in
                    let before = hints.count
                    let (scores, tokens) = try self.tokens(audio, with: net, hotwords: hotwords)
                    let found = Array(hints[before...])
                    hints.removeLast(found.count)   // added below, as for a kept read
                    return PieceRead(sure: SenseVoiceNet.sureness(scores), tokens: tokens, times: Self.times(tokens, of: scores),
                                     hints: found)
                }
                hints += done.hints
                sure += done.sure
                var read: [String: Any] = ["start": piece.read.lowerBound, "keepFrom": piece.keepFrom, "tokens": done.tokens]
                if piece.keepTo.isFinite { read["keepTo"] = piece.keepTo }
                if let times = done.times { read["times"] = times }
                reads.append(read)
            }
            let tokens = Core.text(["op": "stitch", "reads": reads]) as? [Int]
                ?? Self.wholePieces(pieces).flatMap { reads[$0]["tokens"] as? [Int] ?? [] }
            text = Self.clean(net.text(tokens))
        } else {
            // sherpa-onnx gives no scores to place the words by: each piece on its own, as text, without the cuts.
            for i in Self.wholePieces(pieces) { text = Self.join(text, try decodePiece(Array(samples[pieces[i].read]), hotwords: hotwords).text) }
        }
        return Transcript(text: text, duration: Double(samples.count) / Double(Self.sampleRate),
                          latency: Date().timeIntervalSince(start), confidence: sure.isEmpty ? 1 : SenseVoiceNet.mean(sure))
    }

    /// One piece of a long recording: the samples to read, and from when to when (seconds into them) its own words are.
    struct Piece: Equatable {
        let read: Range<Int>
        let keepFrom: Double
        let keepTo: Double   // .infinity: to the end
    }

    /// Which of `pieces` are the recording's pieces, not the windows around the cuts (which come between them).
    static func wholePieces(_ pieces: [Piece]) -> StrideTo<Int> { stride(from: 0, to: pieces.count, by: 2) }

    /// What the core reads of `samples`: the pieces it cuts them into (at quiet moments, at most 12 s each) and,
    /// between each two, the window around their cut.
    static func pieces(_ samples: [Float]) -> [Piece] {
        let answer = samples.withUnsafeBufferPointer { cadabra_pieces($0.baseAddress, $0.count) }
        defer { cadabra_free_string(answer) }
        guard let answer,
              let list = try? JSONSerialization.jsonObject(with: Data(String(cString: answer).utf8)) as? [[String: Any]],
              !list.isEmpty else { return [Piece(read: 0..<samples.count, keepFrom: 0, keepTo: .infinity)] }
        return list.map {
            Piece(read: ($0["start"] as? Int ?? 0)..<($0["end"] as? Int ?? samples.count),
                  keepFrom: $0["keepFrom"] as? Double ?? 0, keepTo: $0["keepTo"] as? Double ?? .infinity)
        }
    }

    /// When each of `tokens` decoded from `scores` is said, in seconds into the piece (nil if they can't be placed).
    static func times(_ tokens: [Int], of scores: SenseVoiceNet.Scores) -> [Double]? {
        guard scores.logp.count >= scores.frames * scores.vocabulary else { return nil }
        let ids = tokens.map { UInt($0) }
        let answer = scores.logp.withUnsafeBufferPointer { logp in
            ids.withUnsafeBufferPointer {
                cadabra_ctc_times(logp.baseAddress, scores.frames, scores.vocabulary, SenseVoiceNet.blank, $0.baseAddress, $0.count)
            }
        }
        defer { cadabra_free_string(answer) }
        guard let answer else { return nil }
        return try? JSONSerialization.jsonObject(with: Data(String(cString: answer).utf8)) as? [Double]
    }

    /// Two pieces' text (sherpa-onnx only): a space between them only where English goes on; a piece's closing 。
    /// (the audio ended there, the sentence most often didn't) becomes a comma.
    static func join(_ a: String, _ b: String) -> String {
        Core.text(["op": "join", "a": a, "b": b]) as? String ?? a + b
    }

    private func decodePiece(_ samples: [Float], hotwords: [String]) throws -> Transcript {
        if let net { return try decode(samples, with: net, hotwords: hotwords) }
        guard let recognizer else { throw loadError ?? ASRError.loadFailed }
        let start = Date()
        let stream = SherpaOnnxCreateOfflineStream(recognizer)
        defer { SherpaOnnxDestroyOfflineStream(stream) }
        samples.withUnsafeBufferPointer {
            SherpaOnnxAcceptWaveformOffline(stream, Int32(Self.sampleRate), $0.baseAddress, Int32($0.count))
        }
        SherpaOnnxDecodeOfflineStream(recognizer, stream)
        var text = ""
        if let result = SherpaOnnxGetOfflineStreamResult(stream) {
            if let raw = result.pointee.text { text = String(cString: raw) }
            SherpaOnnxDestroyOfflineRecognizerResult(result)
        }
        return Transcript(text: Self.clean(text),
                          duration: Double(samples.count) / Double(Self.sampleRate),
                          latency: Date().timeIntervalSince(start))
    }

    /// The model's scores for `samples` and the tokens they spell: with the hotwords where they win, else greedily.
    private func tokens(_ samples: [Float], with net: SenseVoiceNet, hotwords: [String]) throws -> (SenseVoiceNet.Scores, [Int]) {
        let scores = try net.scores(samples, language: language.rawValue)
        let words = hotwords.filter(HotwordDecoder.usable)
        if decoder?.words != words { decoder = (words, HotwordDecoder(words: words, pieces: net.pieces)) }
        let tokens = decoder?.decoder.decode(scores) ?? SenseVoiceNet.greedy(scores)
        guard let memory else { return (scores, tokens) }
        let (remembered, found) = memory.apply(scores, tokens: tokens)
        hints += found
        return (scores, remembered)
    }

    private func decode(_ samples: [Float], with net: SenseVoiceNet, hotwords: [String]) throws -> Transcript {
        let start = Date()
        let (scores, tokens) = try self.tokens(samples, with: net, hotwords: hotwords)
        return Transcript(text: Self.clean(net.text(tokens)),
                          duration: Double(samples.count) / Double(Self.sampleRate),
                          latency: Date().timeIntervalSince(start), confidence: SenseVoiceNet.confidence(scores))
    }

    /// SenseVoice can leave tags such as <|zh|><|NEUTRAL|><|Speech|> in the text.
    private static func clean(_ text: String) -> String {
        text.replacingOccurrences(of: "<\\|[^|]*\\|>", with: "", options: .regularExpression)
            .trimmingCharacters(in: .whitespacesAndNewlines)
    }

    private static func makeRecognizer(modelDirectory: URL?, language: Language) throws -> OpaquePointer {
        guard let dir = modelDirectory else { throw ASRError.modelMissing("model.int8.onnx") }
        let model = dir.appendingPathComponent("model.int8.onnx").path
        let tokens = dir.appendingPathComponent("tokens.txt").path
        for path in [model, tokens] where !FileManager.default.fileExists(atPath: path) {
            throw ASRError.modelMissing(path)
        }
        // The C structs hold borrowed pointers; keep the copies alive until the recognizer exists.
        var owned: [UnsafeMutablePointer<CChar>] = []
        func c(_ s: String) -> UnsafePointer<CChar> {
            let p = strdup(s)!
            owned.append(p)
            return UnsafePointer(p)
        }
        defer { owned.forEach { free($0) } }

        var config = SherpaOnnxOfflineRecognizerConfig()
        config.feat_config.sample_rate = Int32(sampleRate)
        config.feat_config.feature_dim = 80
        config.model_config.sense_voice.model = c(model)
        config.model_config.sense_voice.language = c(language.rawValue)
        config.model_config.sense_voice.use_itn = 1
        config.model_config.tokens = c(tokens)
        config.model_config.num_threads = 4
        config.model_config.provider = c("cpu")
        config.decoding_method = c("greedy_search")
        guard let recognizer = SherpaOnnxCreateOfflineRecognizer(&config) else { throw ASRError.loadFailed }
        return recognizer
    }
}

/// SenseVoice sometimes writes the end of an English word twice ("pendingending"); the shared core
/// (core/src/text.rs) drops the repeat where that turns a misspelled word into a real one.
enum RepeatedEnding {
    static func fix(_ text: String) -> String {
        Core.text(["op": "repeatedEnding", "text": text]) as? String ?? text
    }
}
