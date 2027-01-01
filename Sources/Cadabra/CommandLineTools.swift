import AppKit
import SwiftUI

/// Headless modes, used by build.sh and for testing without the menu bar:
///   Cadabra --transcribe a.wav [b.wav ...] [--language zh] [--hotwords "push, commit"] [--app-hotwords] [--correct]
///                                      (CADABRA_ASR=sherpa: sherpa-onnx's decoding, to compare;
///                                       CADABRA_WORD_MEMORY=<memory.bin>: with a saved word memory)
///   Cadabra --snapshot <dir> [en|zh]  renders the main views to PNG
///   Cadabra --rewrite "<instruction>" ["<selected text>"]   what the rewrite key would do
///   Cadabra --translate "<recognized text>" [...]   what Translate into English would type
///   Cadabra --make-icon <dir.iconset>
///   Cadabra --microphones             lists the inputs and the one a recording would use
///   Cadabra --record <seconds> <out.wav> [microphone UID]   records like the hotkey does
///   Cadabra --eval-correction <samples.json> [count]   scores the correction model on saved training samples
///   (the commands that correct use a local model server instead with CADABRA_LLM_SERVER=<address>
///   [CADABRA_LLM_SERVER_MODEL=<name>])
///   Cadabra --word-memory-study [training folder] [out.json]   the word memory's study on saved training samples,
///                                      as the app runs it now and then (prints the report; the JSON to out.json)
///   Cadabra --speech-check <a.wav> [...]   the model's tags, reading and sureness per file (CADABRA_HEAD=<s>: the start only)
///   Cadabra --live-check <a.wav>      replays a recording as the live preview reads it (every 0.8 s from the start):
///                                      the time each read takes, and whether the end reads as afresh
enum CommandLineTools {
    static func run(_ args: [String]) -> Bool {
        guard args.count > 1 else { return false }
        switch args[1] {
        case "--transcribe":
            transcribe(Array(args.dropFirst(2)))
        case "--snapshot" where args.count > 2:
            if args.count > 3 { Preferences.languageOverride = UILanguage(rawValue: args[3]) }
            MainActor.assumeIsolated { snapshot(into: URL(fileURLWithPath: args[2])) }
        case "--rewrite" where args.count > 2:
            rewrite(instruction: args[2], selection: args.count > 3 ? args[3] : nil)
        case "--translate" where args.count > 2:
            translate(Array(args.dropFirst(2)))
        case "--make-icon" where args.count > 2:
            MainActor.assumeIsolated { makeIcon(URL(fileURLWithPath: args[2])) }
        case "--live-check" where args.count > 2:
            liveCheck(args[2])
        case "--speech-check" where args.count > 2:
            speechCheck(Array(args.dropFirst(2)))
        case "--microphones":
            let chosen = Microphones.choose(uid: Preferences.shared.microphone)
            for mic in Microphones.all() {
                print("\(mic.uid == chosen?.uid ? "*" : " ") \(mic.name)\(mic.isBluetooth ? " (Bluetooth)" : "")\(mic.isVirtual ? " (virtual)" : "")")
            }
        case "--eval-correction" where args.count > 2:
            evalCorrection(URL(fileURLWithPath: args[2]), count: args.count > 3 ? Int(args[3]) : nil)
        case "--word-memory-study":
            wordMemoryStudy(folder: args.count > 2 ? URL(fileURLWithPath: args[2]) : TrainingData.defaultDirectory,
                            out: args.count > 3 ? URL(fileURLWithPath: args[3]) : nil)
        case "--record" where args.count > 3:
            record(seconds: Double(args[2]) ?? 3, to: URL(fileURLWithPath: args[3]), uid: args.count > 4 ? args[4] : Preferences.shared.microphone)
        default:
            return false   // e.g. -NSDocumentRevisionsDebugMode from Xcode
        }
        return true
    }

    private static func rewrite(instruction: String, selection: String?) {
        do { try Corrector.shared.loadForCommandLine(.recommended) } catch { print("correction model: \(error.localizedDescription)"); exit(1) }
        let done = DispatchSemaphore(value: 0)
        Task.detached {
            let start = Date()
            do {
                let result = try await Corrector.shared.rewrite(selection, instruction: instruction, context: nil)
                print(String(format: "%.1f s\n%@", Date().timeIntervalSince(start), result))
            } catch {
                print(error.localizedDescription)
            }
            done.signal()
        }
        done.wait()
        Corrector.shared.shutDown()
    }

    private static func translate(_ texts: [String]) {
        do { try Corrector.shared.loadForCommandLine(.recommended) } catch { print("correction model: \(error.localizedDescription)"); exit(1) }
        let vocabulary = ProcessInfo.processInfo.environment["CADABRA_VOCABULARY"] ?? ""
        for text in texts {
            let done = DispatchSemaphore(value: 0)
            Task.detached {
                let start = Date()
                do {
                    // As the app does: corrected first, then the corrected sentence translated.
                    let corrected = (try? await Corrector.shared.correct(text, vocabulary: vocabulary)) ?? text
                    let result = try await Corrector.shared.translate(corrected, vocabulary: vocabulary)
                    print(String(format: "%.1f s | %@ | %@", Date().timeIntervalSince(start), corrected, result))
                } catch {
                    print(error.localizedDescription)
                }
                done.signal()
            }
            done.wait()
        }
        Corrector.shared.shutDown()
    }

    private static func wordMemoryStudy(folder: URL, out: URL?) {
        guard let all = Storage.load([TrainingSample].self, from: folder.appendingPathComponent("samples.json")),
              let model = ASREngine.defaultModelDirectory() else { print("no training samples or no model"); exit(1) }
        let samples = WordMemory.usable(all)
        let words = LearnedFixes.shared.memoryWords
        print("\(samples.count) recordings, \(words.count) words")
        let start = Date()
        do {
            // As the app would: its saved vocabulary and learned words as hotwords, its learned fixes.
            let saved = UserDefaults(suiteName: "com.peihongguo.Cadabra")?.string(forKey: "vocabulary") ?? ""
            let hotwords = ProcessInfo.processInfo.environment["CADABRA_NO_HOTWORDS"] != nil ? []
                : Preferences.terms(in: saved) + LearnedFixes.shared.hotwords
            print("\(hotwords.count) hotwords")
            let (report, memory) = try WordMemory.run(samples: samples, in: folder, model: model, words: words, rejected: [],
                                                      hotwords: hotwords, fixes: LearnedFixes.shared.fixes.map(\.json))
            print(String(format: "%.0f s", Date().timeIntervalSince(start)))
            // What reading with it costs per recording, on the latest 100.
            let net = try SenseVoiceNet(modelDirectory: model)
            if let handle = WordMemoryHandle(pieces: net.pieces), let held = handle.load(memory) {
                var spent = 0.0, longest = 0.0, count = 0
                for sample in samples.suffix(100) {
                    guard let audio = try? AudioFile.load16kMono(folder.appendingPathComponent(sample.audio)) else { continue }
                    let scores = try net.scores(audio, language: "auto")
                    let tokens = HotwordDecoder(words: hotwords.filter(HotwordDecoder.usable), pieces: net.pieces).decode(scores)
                        ?? SenseVoiceNet.greedy(scores)
                    let began = Date()
                    _ = handle.apply(scores, tokens: tokens)
                    let took = Date().timeIntervalSince(began)
                    spent += took; longest = max(longest, took); count += 1
                }
                print(String(format: "memory of %d words (%d exemplars): %.1f ms per recording on average, %.1f ms at most",
                             held.count, held.reduce(0) { $0 + $1.times }, spent / Double(max(count, 1)) * 1000, longest * 1000))
            }
            print(String(format: "characters wrong %.3f%% → %.3f%%, words right %d → %d of %d, %d better, %d worse",
                         report.before, report.after, report.rightBefore, report.rightAfter, report.said, report.better, report.worse))
            print("kept: " + report.words.map { "\($0.word) (+\($0.better)/-\($0.worse))" }.joined(separator: ", "))
            print("left out: " + report.leftOut.map { $0.joined(separator: " ") }.joined(separator: ", "))
            for change in report.changes where change.verdict != "better" {
                print("[\(change.verdict)] \(change.words.joined(separator: ","))\n  model : \(change.before)\n  memory: \(change.after)\n  ref   : \(change.reference)")
            }
            if let out {
                let encoder = JSONEncoder()
                encoder.outputFormatting = [.prettyPrinted, .sortedKeys]
                encoder.dateEncodingStrategy = .iso8601
                try encoder.encode(report).write(to: out)
            }
        } catch {
            print("study failed: \(error.localizedDescription)")
            exit(1)
        }
    }

    /// For each file: the model's tags, its best reading, and how sure it was of what it wrote, least and on average
    /// (tab-separated). CADABRA_HEAD=0.8 reads only the first 0.8 s, as the recording bar's first preview does.
    private static func liveCheck(_ file: String) {
        guard let model = ASREngine.defaultModelDirectory(), let all = try? AudioFile.load16kMono(URL(fileURLWithPath: file)) else { exit(1) }
        func loaded() -> ASREngine {
            let engine = ASREngine()
            let done = DispatchSemaphore(value: 0)
            engine.load(modelDirectory: model, language: .auto) { _ in done.signal() }
            done.wait()
            return engine
        }
        let engine = loaded()
        func read(_ samples: [Float], with engine: ASREngine) -> (String, Double) {
            let done = DispatchSemaphore(value: 0)
            nonisolated(unsafe) var result = ("", 0.0)
            Task.detached {
                let start = Date()
                let text = (try? await engine.transcribe(samples).text) ?? "error"
                result = (text, Date().timeIntervalSince(start))
                done.signal()
            }
            done.wait()
            return result
        }
        let rate = Double(ASREngine.sampleRate), seconds = Double(all.count) / rate
        var worst = 0.0, mark = 10.0
        for at in stride(from: 1.0, through: seconds, by: AppModel.previewEvery) {
            let (_, took) = read(Array(all.prefix(Int(at * rate))), with: engine)
            worst = max(worst, took)
            if at >= mark { print(String(format: "%5.1f s: read in %4.0f ms (slowest so far %4.0f ms), %d pieces reused", at, took * 1000, worst * 1000, engine.reusedReads)); mark += 10 }
        }
        let (final, took) = read(all, with: engine)
        let (fresh, freshTook) = read(all, with: loaded())
        print(String(format: "end (%.1f s): %4.0f ms, afresh %4.0f ms, %@", seconds, took * 1000, freshTook * 1000, final == fresh ? "same words" : "DIFFERENT words"))
    }

    private static func speechCheck(_ files: [String]) {
        guard let model = ASREngine.defaultModelDirectory(), let net = try? SenseVoiceNet(modelDirectory: model) else { exit(1) }
        for file in files {
            let head = ProcessInfo.processInfo.environment["CADABRA_HEAD"].flatMap(Double.init)
            guard let whole = try? AudioFile.load16kMono(URL(fileURLWithPath: file)),
                  case let audio = head.map { Array(whole.prefix(Int($0 * Double(ASREngine.sampleRate)))) } ?? whole,
                  let scores = try? net.scores(audio, language: "auto") else { print("\(file)\terror"); continue }
            let tags = scores.tags.map { net.pieces[$0] }.joined()
            print([file, tags, net.text(SenseVoiceNet.greedy(scores)),
                   String(format: "%.3f", SenseVoiceNet.sureness(scores).min() ?? 0), String(format: "%.3f", SenseVoiceNet.confidence(scores))].joined(separator: "\t"))
        }
    }

    private static func record(seconds: Double, to url: URL, uid: String) {
        let recorder = AudioRecorder()
        let started = Date()
        var first: TimeInterval?
        recorder.onLevel = { _ in if first == nil { first = Date().timeIntervalSince(started) } }
        do {
            try recorder.start(device: Microphones.choose(uid: uid)?.device)
        } catch {
            print("error: \(error.localizedDescription)")
            return
        }
        let opened = Date().timeIntervalSince(started)
        RunLoop.main.run(until: Date().addingTimeInterval(seconds))
        let samples = recorder.stop()
        try? AudioFile.wav(samples).write(to: url)
        print(String(format: "opened in %.2f s, first sound after %.2f s, %.2f s recorded", opened, first ?? -1,
                     Double(samples.count) / Double(ASREngine.sampleRate)))
    }

    /// Corrects the recognized text of saved training samples (Training/samples.json) the way a dictation is
    /// corrected, and counts how often the result is the text the user kept, by kind of sample: `edited` (the
    /// user fixed it by hand), `modelChanged` (the model's change was kept), `unchanged` (it was right as heard).
    /// For comparing models: CADABRA_LLM_MODEL=/path/to/other.gguf.
    private static func evalCorrection(_ url: URL, count: Int?) {
        guard var samples = Storage.load([TrainingSample].self, from: url) else {
            print("can't read \(url.path)"); exit(1)
        }
        if let count { samples = Array(samples.suffix(count)) }
        do { try Corrector.shared.loadForCommandLine(.recommended) } catch { print("correction model: \(error.localizedDescription)"); exit(1) }
        // CADABRA_VOCABULARY in place of the user's vocabulary, CADABRA_LEARNED_FILE in place of their learned
        // fixes (say, only those learned before the samples were recorded), to compare ways of choosing words.
        let environment = ProcessInfo.processInfo.environment
        let user = environment["CADABRA_VOCABULARY"] ?? Preferences.shared.vocabulary
        let learned = environment["CADABRA_LEARNED_FILE"].map { LearnedFixes(url: URL(fileURLWithPath: $0)) } ?? LearnedFixes.shared
        let exact = environment["CADABRA_VOCABULARY_EXACT"]   // the whole list as given, no learned words added
        let throughServer = environment["CADABRA_LLM_SERVER"] != nil
        var right: [String: Int] = [:], total: [String: Int] = [:], seconds = 0.0, serverFailures = 0
        for sample in samples {
            var result = sample.recognized
            for attempt in 0..<2 {
                let done = DispatchSemaphore(value: 0)
                Task.detached {
                    let began = Date()
                    if let fixed = try? await Corrector.shared.correct(sample.recognized, vocabulary: exact ?? learned.vocabulary(user, for: sample.recognized),
                                                                       learned: learned.hints(for: sample.recognized),
                                                                       keep: learned.keep(vocabulary: user)) {
                        result = fixed
                    }
                    seconds += Date().timeIntervalSince(began)
                    done.signal()
                }
                done.wait()
                // A server that failed once is taken as gone; ask it again, and this sample again, rather than
                // scoring the rest uncorrected.
                guard throughServer, !Corrector.shared.serverReady else { break }
                serverFailures += 1
                do { try Corrector.shared.loadForCommandLine(.recommended) } catch { print("server gone: \(error.localizedDescription)"); exit(1) }
                if attempt == 1 { print("server failed twice on one sample, scored uncorrected") }
            }
            let kind = sample.label.rawValue
            total[kind, default: 0] += 1
            if result == sample.text {
                right[kind, default: 0] += 1
            } else {
                print("✗ \(kind)\n  heard  \(sample.recognized)\n  got    \(result)\n  wanted \(sample.text)")
            }
        }
        for kind in total.keys.sorted() { print("\(kind): \(right[kind, default: 0]) of \(total[kind]!) right") }
        print(String(format: "%d samples, %.0f ms each on average", samples.count, seconds / Double(max(samples.count, 1)) * 1000))
        if serverFailures > 0 { print("the server failed \(serverFailures) times (asked again each time)") }
        Corrector.shared.shutDown()
    }

    private static func transcribe(_ args: [String]) {
        var files = args
        var language = Language.auto
        let correct = files.contains("--correct")
        files.removeAll { $0 == "--correct" }
        let vocabulary = ProcessInfo.processInfo.environment["CADABRA_VOCABULARY"] ?? ""
        if correct {
            // CADABRA_LLM_MODEL=/path/to/model.gguf, or the downloaded recommended model.
            do { try Corrector.shared.loadForCommandLine(.recommended) } catch { print("correction model: \(error.localizedDescription)"); exit(1) }
        }
        var hotwords: [String] = []
        if let i = files.firstIndex(of: "--hotwords"), i + 1 < files.count {
            hotwords = Preferences.terms(in: files[i + 1])
            files.removeSubrange(i...(i + 1))
        }
        // --app-hotwords: the ones the app would use (the saved vocabulary and the learned English words).
        if files.contains("--app-hotwords") {
            files.removeAll { $0 == "--app-hotwords" }
            let saved = UserDefaults(suiteName: "com.peihongguo.Cadabra")?.string(forKey: "vocabulary") ?? ""
            hotwords += Preferences.terms(in: saved) + LearnedFixes.shared.hotwords
        }
        if let i = files.firstIndex(of: "--language"), i + 1 < files.count {
            language = Language(rawValue: files[i + 1]) ?? .auto
            files.removeSubrange(i...(i + 1))
        }
        let engine = ASREngine()
        let loaded = DispatchSemaphore(value: 0)
        var failure: Error?
        let start = Date()
        engine.load(modelDirectory: ASREngine.defaultModelDirectory(), language: language) { failure = $0; loaded.signal() }
        loaded.wait()
        if let failure { print("load failed: \(failure.localizedDescription)"); exit(1) }
        print(String(format: "model loaded in %.2f s (language %@)", Date().timeIntervalSince(start), language.rawValue))
        // CADABRA_WORD_MEMORY=<memory.bin>: read with a saved word memory, as the app does.
        if let path = ProcessInfo.processInfo.environment["CADABRA_WORD_MEMORY"] {
            let used = DispatchSemaphore(value: 0)
            engine.useMemory(try? Data(contentsOf: URL(fileURLWithPath: path))) { words in
                print("word memory: \(words.count) words")
                used.signal()
            }
            used.wait()
        }
        for file in files {
            let done = DispatchSemaphore(value: 0)
            Task.detached {
                do {
                    let samples = try AudioFile.load16kMono(URL(fileURLWithPath: file))
                    let t = try await engine.transcribe(samples, hotwords: hotwords)
                    let text = LearnedFixes.shared.apply(RepeatedEnding.fix(t.text))
                    print(String(format: "%.1fs audio, %.0f ms | %@", t.duration, t.latency * 1000, text))
                    if !t.hints.isEmpty { print("  memory hints: " + t.hints.map { "\($0.heard) → \($0.word)" }.joined(separator: "; ")) }
                    if correct {
                        let start = Date()
                        let fixed = try await Corrector.shared.correct(text, vocabulary: vocabulary,
                                                                       learned: LearnedFixes.shared.hints(for: text).adding(t.hints),
                                                                       keep: LearnedFixes.shared.keep(vocabulary: vocabulary))
                        print(String(format: "  corrected in %.0f ms | %@", Date().timeIntervalSince(start) * 1000, fixed))
                    }
                } catch {
                    print("\(file): \(error.localizedDescription)")
                }
                done.signal()
            }
            done.wait()
        }
        Corrector.shared.shutDown()
    }

    // MARK: Snapshots

    @MainActor
    private static func snapshot(into dir: URL) {
        _ = NSApplication.shared
        NSApp.setActivationPolicy(.prohibited)
        try? FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)

        let now = Date()
        let samples = [
            ("帮我把明天下午三点的会改到四点，顺便提醒一下 Peter 带上投影仪。", 120.0, 4.1),
            ("Let's ship the beta on Friday and collect feedback over the weekend.", 900.0, 3.2),
            ("晚饭吃什么？", 4000.0, 1.1),
        ]
        let entries = samples.map { HistoryEntry(date: now.addingTimeInterval(-$0.1), text: $0.0, duration: $0.2, latency: 0.05) }
        let history = HistoryStore(url: nil, entries: entries)
        let empty = HistoryStore(url: nil, entries: [])

        func menu(_ model: AppModel, _ store: HistoryStore) -> some View {
            MenuView()
                .environmentObject(model)
                .environmentObject(model.prefs)
                .environmentObject(store)
                .background(Color(nsColor: .windowBackgroundColor))
        }
        for scheme in [ColorScheme.light, .dark] {
            let suffix = scheme == .dark ? "dark" : "light"
            render(menu(.preview(history: history), history).environment(\.colorScheme, scheme), to: dir.appendingPathComponent("menu-\(suffix).png"), scheme: scheme)
            render(menu(.preview(recording: true, latched: true, history: history), history).environment(\.colorScheme, scheme),
                   to: dir.appendingPathComponent("menu-recording-\(suffix).png"), scheme: scheme)
        }
        render(menu(.preview(permissions: false, history: empty), empty), to: dir.appendingPathComponent("menu-setup.png"), scheme: .light)

        let report = WordMemoryReport(
            recordings: 1204, edited: 190, before: 3.66, after: 3.29, said: 129, rightBefore: 9, rightAfter: 46, better: 35, worse: 1,
            words: [("GitHub", 6), ("Kotlin", 4), ("Grafana", 3), ("八戒", 2)].map { .init(word: $0.0, said: 9, modelRight: 1, better: $0.1, worse: 0) }
                + (0..<60).map { .init(word: "w\($0)", said: 1, modelRight: 0, better: 0, worse: 0) },
            leftOut: [["token", "right"], ["repo", "right"], ["Jetson", "worse"]],
            changes: [.init(id: "1", verdict: "worse", before: t("我想把 A 接进来试试", "Let me plug in the A"),
                            after: t("我想把 agent 接进来试试", "Let me plug in the agent"),
                            reference: t("我想把 A 接进来试试", "Let me plug in the A"), words: ["agent"])]
                + (0..<3).map { .init(id: "b\($0)", verdict: "better", before: "八界", after: "八戒", reference: "八戒", words: ["八戒"]) },
            date: now)
        render(WordMemoryReportView(memory: .preview(report)).frame(width: 560).background(Color(nsColor: .windowBackgroundColor)),
               to: dir.appendingPathComponent("word-memory.png"), scheme: .light)

        let model = AppModel.preview(recording: true, history: history)
        let hudKinds: [(String, HUDState.Kind)] = [
            ("recording", .recording),
            ("transcribing", .transcribing),
            ("done", .done("帮我把明天下午三点的会改到四点，顺便提醒一下 Peter 带上投影仪。", pasted: true)),
            ("copied", .done("晚饭吃什么？", pasted: false)),
            ("message", .message("没有听到声音", symbol: "waveform.slash")),
        ]
        let live = AppModel.preview(recording: true, live: t("帮我把明天下午三点的会改到四点，顺便提醒一下 Peter 带上", "Move tomorrow's three o'clock meeting to four, and remind Peter to bring the"), history: history)
        let liveState = HUDState()
        liveState.kind = .recording
        render(HUDView().environmentObject(liveState).environmentObject(live).environmentObject(live.prefs),
               to: dir.appendingPathComponent("hud-live.png"), scheme: .dark, transparent: true)
        for (name, kind) in hudKinds {
            let state = HUDState()
            state.kind = kind
            let view = HUDView().environmentObject(state).environmentObject(model).environmentObject(model.prefs)
            render(view, to: dir.appendingPathComponent("hud-\(name).png"), scheme: .dark, transparent: true)
            // The Cadabra theme's bar is light in light mode.
            render(view, to: dir.appendingPathComponent("hud-\(name)-light.png"), scheme: .light, transparent: true)
        }

        let settingsModel = AppModel.preview(history: history)
        render(SettingsView().environmentObject(settingsModel).environmentObject(settingsModel.prefs).environmentObject(history)
               .background(Color(nsColor: .windowBackgroundColor)),
               to: dir.appendingPathComponent("settings.png"), scheme: .light)
        render(VocabularySettings().environmentObject(settingsModel.prefs).frame(width: 520)
               .background(Color(nsColor: .windowBackgroundColor)),
               to: dir.appendingPathComponent("vocabulary.png"), scheme: .light)
        render(AboutSettings().environmentObject(settingsModel).environmentObject(settingsModel.prefs).environmentObject(history).frame(width: 520)
               .background(Color(nsColor: .windowBackgroundColor)),
               to: dir.appendingPathComponent("about.png"), scheme: .light)
        render(WelcomeView().environmentObject(AppModel.preview(permissions: false, history: empty)).environmentObject(Preferences())
               .background(Color(nsColor: .windowBackgroundColor)),
               to: dir.appendingPathComponent("welcome.png"), scheme: .light)
        render(themeGallery(history: history), to: dir.appendingPathComponent("themes.png"), scheme: .light)
        // One theme at a time, for the site's theme picker.
        for theme in Theme.all {
            render(themeCard(theme, history: history), to: dir.appendingPathComponent("theme-\(theme.id).png"), scheme: .light, transparent: true)
        }
        print("snapshots in \(dir.path)")
    }

    /// Every theme: its menu and its recording bar.
    @MainActor
    private static func themeGallery(history: HistoryStore) -> some View {
        LazyVGrid(columns: Array(repeating: GridItem(.fixed(360), spacing: 24, alignment: .top), count: 4), spacing: 28) {
            ForEach(Theme.all) { theme in
                VStack(spacing: 6) {
                    Text(theme.title).font(.system(size: 15, weight: .semibold)).foregroundStyle(.black)
                    themeCard(theme, history: history)
                }
            }
        }
        .padding(28)
        .background(Color(white: 0.86))
        .environment(\.colorScheme, .light)
    }

    /// One theme's menu above its recording bar.
    @MainActor
    private static func themeCard(_ theme: Theme, history: HistoryStore) -> some View {
        let model = AppModel.preview(history: history)
        let recording = AppModel.preview(recording: true, history: history)
        let state = HUDState()
        state.kind = .recording
        return VStack(spacing: 6) {
            MenuView()
                .environmentObject(model).environmentObject(model.prefs).environmentObject(history)
                .themed(theme)
                .background(theme.background == nil ? Color(nsColor: .windowBackgroundColor) : .clear)
                .clipShape(RoundedRectangle(cornerRadius: 12, style: .continuous))
                .overlay(RoundedRectangle(cornerRadius: 12, style: .continuous).strokeBorder(.black.opacity(0.12)))
            HUDView(themeOverride: theme).scaleEffect(0.62)
                .environmentObject(state).environmentObject(recording).environmentObject(recording.prefs)
                .frame(width: 360, height: 90).clipped()
        }
        .environment(\.colorScheme, .light)
    }

    /// Draws through a real (offscreen) window, so AppKit-backed controls such as pickers render too.
    @MainActor
    private static func render<V: View>(_ view: V, to url: URL, scheme: ColorScheme, transparent: Bool = false) {
        let host = NSHostingView(rootView: view)
        let size = host.fittingSize
        let window = NSWindow(contentRect: NSRect(origin: NSPoint(x: -10000, y: -10000), size: size),
                              styleMask: .borderless, backing: .buffered, defer: false)
        if transparent {
            window.isOpaque = false
            window.backgroundColor = .clear
        }
        window.appearance = NSAppearance(named: scheme == .dark ? .darkAqua : .aqua)
        window.contentView = host
        host.frame = NSRect(origin: .zero, size: size)
        window.orderFrontRegardless()
        RunLoop.current.run(until: Date().addingTimeInterval(0.4))
        host.layoutSubtreeIfNeeded()
        guard let rep = host.bitmapImageRepForCachingDisplay(in: host.bounds) else { return }
        host.cacheDisplay(in: host.bounds, to: rep)
        try? rep.representation(using: .png, properties: [:])?.write(to: url)
        window.orderOut(nil)
    }

    // MARK: Icon

    @MainActor
    private static func makeIcon(_ iconset: URL) {
        _ = NSApplication.shared
        try? FileManager.default.createDirectory(at: iconset, withIntermediateDirectories: true)
        let renderer = ImageRenderer(content: AppIconArt())
        renderer.scale = 1
        guard let full = renderer.cgImage else { print("icon render failed"); exit(1) }
        for points in [16, 32, 128, 256, 512] {
            for scale in [1, 2] {
                let pixels = points * scale
                let rep = NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: pixels, pixelsHigh: pixels, bitsPerSample: 8,
                                           samplesPerPixel: 4, hasAlpha: true, isPlanar: false, colorSpaceName: .deviceRGB,
                                           bytesPerRow: 0, bitsPerPixel: 0)!
                NSGraphicsContext.saveGraphicsState()
                NSGraphicsContext.current = NSGraphicsContext(bitmapImageRep: rep)
                NSGraphicsContext.current?.imageInterpolation = .high
                NSImage(cgImage: full, size: NSSize(width: 1024, height: 1024))
                    .draw(in: NSRect(x: 0, y: 0, width: pixels, height: pixels))
                NSGraphicsContext.restoreGraphicsState()
                let name = scale == 1 ? "icon_\(points)x\(points).png" : "icon_\(points)x\(points)@2x.png"
                try? rep.representation(using: .png, properties: [:])?.write(to: iconset.appendingPathComponent(name))
            }
        }
    }
}
