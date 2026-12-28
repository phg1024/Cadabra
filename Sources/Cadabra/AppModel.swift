import AppKit
import AVFoundation
import Combine
import os
import ServiceManagement

private let log = Logger(subsystem: "com.peihongguo.Cadabra", category: "dictation")

/// The one place that knows whether we are recording. The hotkey, the menu button and the HUD
/// all go through it, so they can never disagree about the state.
@MainActor
final class AppModel: ObservableObject {
    static let shared = AppModel(prefs: .shared, history: .shared)

    enum ModelState: Equatable {
        case loading, ready, failed(String)
    }

    let prefs: Preferences
    let history: HistoryStore
    let hud: HUDController

    @Published private(set) var modelState: ModelState = .loading
    @Published private(set) var isRecording = false
    @Published private(set) var recordingStart = Date()
    /// Recording keeps going after the key is released; the next press ends it.
    @Published private(set) var latched = false
    typealias Mode = DictationMode
    @Published private(set) var mode = Mode.dictate
    var editing: Bool { mode == .rewrite }
    /// What has been recognized so far, while recording (`preview()`).
    @Published private(set) var liveText = ""
    @Published private(set) var pending = 0
    @Published private(set) var levels = [Float](repeating: 0, count: AppModel.levelCount)
    @Published private(set) var micStatus = AVCaptureDevice.authorizationStatus(for: .audio)
    @Published private(set) var accessibilityGranted = AXIsProcessTrusted()
    @Published private(set) var hotkeyActive = false
    /// Settings is waiting for the user to press the key they want.
    @Published private(set) var capturingHotkey = false
    @Published private(set) var captureNote: String?

    static let levelCount = 28
    static let maxRecording: TimeInterval = 300
    /// While recording, the words so far are recognized this often, from at most the last `previewWindow`
    /// seconds: the bar shows only the end of them, and a long recording shouldn't cost more each time.
    nonisolated static let previewEvery: TimeInterval = 0.8
    static let previewWindow: TimeInterval = 15
    /// How sure the model must be of its words before the first of them are shown or typed, by how much has been
    /// recorded. Over the moment of silence or breath after the key it wrote "Yeah." (on 30% of 2,223 saved
    /// recordings), "Okay.", "嗯。", at about 0.55 sure; real first words came at 0.87 mostly. Less is asked as the
    /// recording goes on, so speech the model is never very sure of still shows: lone made-up words in the first
    /// preview went from 1,082 to 57 that way, and by 2.4 s the bar still showed nothing for 6.6% (0.2% before).
    nonisolated static func firstPreviewSureness(after seconds: Double) -> Float {
        seconds < 1.2 ? 0.8 : seconds < 2 ? 0.7 : 0.6
    }
    /// Typed into the field, the words are kept up to date for this long; the rest comes at the end.
    static let fieldLimit: TimeInterval = 90

    private let engine = ASREngine()
    private let recorder = AudioRecorder()
    private let hotkeys: HotkeyMonitor
    private var subscriptions = Set<AnyCancellable>()
    private var pollTimer: Timer?
    private var feedback: DispatchWorkItem?
    /// The recorder is running: from the press (`.arm`) or from the start of a recording.
    private var micOpen = false
    /// The start sound and the bar are waiting only for the microphone.
    private var feedbackDue = false
    /// Which press starts, finishes, latches or drops a recording. `isRecording`, `latched` and `mode` mirror it.
    private var keys = KeyMachine()
    /// Sends `.armed` to `keys` (`KeyMachine.armDelay` after the press).
    private var armTimer: DispatchWorkItem?
    private var captureTimeout: DispatchWorkItem?
    /// Dictations being recognized and corrected; esc cancels them.
    private var jobs: [UUID: Task<Void, Never>] = [:]
    /// While rewriting: the selection, read when the recording started.
    private var selection: Task<String, Never>?
    private var previewTimer: Timer?
    private var previewBusy = false
    /// Whether this recording's preview has shown or typed anything yet.
    private var previewStarted = false
    /// Every dictation's own record, from its start to its text in the field (the shared core decides what
    /// happens to the field; see Dictations). A later recording can't change anything about an earlier one.
    private let dictations = Dictations()
    /// A dictation: its id in `dictations`, whether its words go into the field as they come
    /// (`LivePreview.field`), and the field's app at the start.
    private struct Dictation {
        let id: UInt64
        /// Its words go into the field as they come (until that stops).
        var live: Bool
        /// It started typing live: even after that stopped, the core may still finish or take back its draft.
        let drafted: Bool
        let target: TextInjector.Target?
    }
    /// The one being recorded.
    private var current: Dictation?
    /// Every dictation not yet delivered or taken back (esc takes back the ones still being recognized).
    private var open: [UInt64: Dictation] = [:]

    init(prefs: Preferences, history: HistoryStore) {
        self.prefs = prefs
        self.history = history
        self.hotkeys = HotkeyMonitor(hotkey: prefs.hotkey)
        self.hud = HUDController()
        hud.model = self
    }

    // MARK: Launch

    func launch() {
        // Accessibility calls into a hung app would otherwise wait seconds on the main thread, and the
        // hotkey's event tap (and so the keyboard) with it.
        AXUIElementSetMessagingTimeout(AXUIElementCreateSystemWide(), 0.3)
        history.persist = prefs.saveHistory
        _ = LearnedFixes.shared   // loads (and cleans up) now rather than in the middle of the first dictation
        loadModel()
        WordMemory.shared.start(engine: engine)
        recorder.onLevel = { [weak self] level in self?.push(level: level) }

        hotkeys.onDown = { [weak self] in MainActor.assumeIsolated { self?.hotkeyDown() } }
        hotkeys.onUp = { [weak self] in MainActor.assumeIsolated { self?.hotkeyUp() } }
        hotkeys.editHotkey = prefs.editHotkey
        hotkeys.onEditDown = { [weak self] in MainActor.assumeIsolated { self?.hotkeyDown(.rewrite) } }
        hotkeys.onEditUp = { [weak self] in MainActor.assumeIsolated { self?.hotkeyUp(.rewrite) } }
        hotkeys.agentHotkey = prefs.agentHotkey
        hotkeys.onAgentDown = { [weak self] in MainActor.assumeIsolated { self?.hotkeyDown(.agent) } }
        hotkeys.onAgentUp = { [weak self] in MainActor.assumeIsolated { self?.hotkeyUp(.agent) } }
        hotkeys.onChord = { [weak self] in MainActor.assumeIsolated { self?.hotkeyChord() } }
        hotkeys.onEscape = { [weak self] in MainActor.assumeIsolated { self?.cancel() ?? false } }
        if accessibilityGranted { hotkeyActive = hotkeys.start() }

        prefs.$hotkey.dropFirst().sink { [weak self] key in self?.hotkeys.hotkey = key }.store(in: &subscriptions)
        prefs.$editHotkey.dropFirst().sink { [weak self] key in self?.hotkeys.editHotkey = key }.store(in: &subscriptions)
        prefs.$agentHotkey.dropFirst().sink { [weak self] key in self?.hotkeys.agentHotkey = key }.store(in: &subscriptions)
        prefs.$checkUpdatesWeekly.sink { UpdateChecker.shared.scheduleWeekly($0) }.store(in: &subscriptions)
        prefs.$language.dropFirst().removeDuplicates().sink { [weak self] _ in
            DispatchQueue.main.async { self?.loadModel() }   // after the new value is stored
        }.store(in: &subscriptions)
        // The address and model name are typed: settled for a moment before they're used.
        let server = prefs.$correctionServer.combineLatest(prefs.$correctionServerAddress, prefs.$correctionServerModel)
            .debounce(for: .seconds(0.8), scheduler: RunLoop.main)
            .map { on, address, model in on ? LocalModelServer(address: address, model: model) : nil }
            .removeDuplicates()
        prefs.$correction.combineLatest(prefs.$correctionModel, server)
            .sink { on, choice, server in Corrector.shared.configure(enabled: on, model: choice, server: server) }
            .store(in: &subscriptions)
        prefs.$saveHistory.sink { [weak self] on in self?.history.persist = on }.store(in: &subscriptions)

        pollTimer = Timer.scheduledTimer(withTimeInterval: 1.0, repeats: true) { [weak self] _ in
            MainActor.assumeIsolated { self?.refreshPermissions() }
        }
    }

    /// The user fixed a dictation in History.
    func edit(_ entry: HistoryEntry, to text: String) {
        LearnedFixes.shared.learn(typed: entry.text, edited: text, weight: LearnedFixes.confirmAt)
        history.update(entry.id, text: text)
        TrainingData.shared.update(entry.id, text: text)
    }

    /// Deleting a dictation also deletes its recording, if one was kept for training.
    func delete(_ entry: HistoryEntry) {
        history.delete(entry)
        TrainingData.shared.remove(entry.id)
    }

    func shutDown() {
        Ducking.end()
        MediaPause.shutDown()
        EditWatcher.shared.finish()
        Storage.flush()
        Corrector.shared.shutDown()   // ggml's Metal device crashes in its exit-time cleanup otherwise
    }

    private func loadModel() {
        modelState = .loading
        engine.load(modelDirectory: ASREngine.defaultModelDirectory(), language: prefs.language) { [weak self] error in
            DispatchQueue.main.async {
                self?.modelState = error.map { .failed($0.localizedDescription) } ?? .ready
            }
        }
    }

    // MARK: Permissions

    var needsPermissions: Bool { micStatus != .authorized || !accessibilityGranted }

    func refreshPermissions() {
        let mic = AVCaptureDevice.authorizationStatus(for: .audio)
        if mic != micStatus { micStatus = mic }   // every second: publish only changes
        let trusted = AXIsProcessTrusted()
        guard trusted != accessibilityGranted || trusted != hotkeys.isRunning else { return }
        accessibilityGranted = trusted
        // A tap made without Accessibility only ever sees our own app's keys, so build a fresh one
        // whenever the grant changes rather than keeping the old one.
        hotkeys.stop()
        hotkeyActive = trusted && hotkeys.start()
    }

    func requestMicrophone() {
        switch AVCaptureDevice.authorizationStatus(for: .audio) {
        case .notDetermined:
            AVCaptureDevice.requestAccess(for: .audio) { [weak self] _ in
                DispatchQueue.main.async { self?.refreshPermissions() }
            }
        default:
            openSettings("Privacy_Microphone")
        }
    }

    func requestAccessibility() {
        let options = [kAXTrustedCheckOptionPrompt.takeUnretainedValue(): true] as CFDictionary
        if !AXIsProcessTrustedWithOptions(options) { openSettings("Privacy_Accessibility") }
    }

    private func openSettings(_ pane: String) {
        if let url = URL(string: "x-apple.systempreferences:com.apple.preference.security?\(pane)") {
            NSWorkspace.shared.open(url)
        }
    }

    // MARK: Hotkey

    private func hotkeyDown(_ pressed: Mode = .dictate) {
        if pressed == .agent, keys.phase == .idle, AgentPlugin.selected == nil {
            hud.flash(.message(t("先装一个 agent 插件，在 设置 › Agent 里选它", "Install an agent plugin and pick it in Settings › Agent first"), symbol: "sparkles"))
            return
        }
        send(.down(pressed))
    }

    private func hotkeyUp(_ pressed: Mode = .dictate) { send(.up(pressed)) }

    /// ⌥E, ⌘C, ⌥-click...: the key may have been a modifier for something else, not a dictation.
    private func hotkeyChord() { send(.chord) }

    /// Everything that starts, finishes or drops a recording goes through here: `keys` decides, this does it.
    @discardableResult
    private func send(_ event: KeyMachine.Event) -> KeyMachine.Action {
        let wasLive = keys.recording?.live == true
        let action = keys.handle(event, trigger: prefs.trigger, at: Date())
        if case .arming = keys.phase {} else { armTimer?.cancel(); armTimer = nil }
        // Music is down exactly while a recording is live. Back up before the microphone closes: AirPods in call
        // mode have a volume of their own, and that's the one that was turned down.
        if wasLive, keys.recording?.live != true { Ducking.end() }
        // Music and Spotify are paused exactly while recording.
        if keys.isRecording, prefs.lowerVolume { MediaPause.begin() }
        switch action {
        case .none, .latch:
            break
        case .live:
            if prefs.lowerVolume { Ducking.begin() }
            if feedbackDue { listening() }
        case .arm:
            openMicrophone()
            let work = DispatchWorkItem { [weak self] in self?.send(.armed) }
            armTimer = work
            DispatchQueue.main.asyncAfter(deadline: .now() + KeyMachine.armDelay, execute: work)
        case .disarm:
            closeMicrophone()
        case .start(let mode, _):
            if !start(mode: mode) { _ = keys.handle(.startFailed, trigger: prefs.trigger, at: Date()) }
        case .stop(let missedRelease):
            if missedRelease { log.notice("pressed again while held: the release was missed") }
            finish()
        case .cancel(let silently):
            abort(silently: silently)
        }
        if !keys.isRecording { MediaPause.end() }   // after the actions: a microphone that didn't open ends it too
        mirror()
        return action
    }

    /// The published copies of `keys`' state, for the menu and the bar.
    private func mirror() {
        let recording = keys.recording
        if isRecording != (recording != nil) { isRecording = recording != nil }
        if latched != (recording?.latched ?? false) { latched = recording?.latched ?? false }
        if mode != (recording?.mode ?? .dictate) { mode = recording?.mode ?? .dictate }
    }

    // MARK: Choosing the key

    /// Settings' "press the key" button. Goes through the same event tap, so it also proves the tap works.
    func beginHotkeyCapture() {
        captureNote = nil
        guard hotkeys.isRunning else {
            captureNote = t("快捷键监听还没启动：先在「权限」里授权辅助功能", "The shortcut listener isn’t running yet: grant Accessibility under Permissions first")
            return
        }
        cancel(silently: true)
        capturingHotkey = true
        hotkeys.onCapture = { [weak self] type, code, flags in
            MainActor.assumeIsolated { self?.captured(type, code, flags) ?? false }
        }
        let timeout = DispatchWorkItem { [weak self] in self?.endHotkeyCapture(note: t("没等到按键，再试一次", "No key pressed. Try again")) }
        captureTimeout = timeout
        DispatchQueue.main.asyncAfter(deadline: .now() + 10, execute: timeout)
    }

    func endHotkeyCapture(note: String? = nil) {
        captureTimeout?.cancel()
        hotkeys.onCapture = nil
        capturingHotkey = false
        captureNote = note
    }

    private func captured(_ type: CGEventType, _ code: Int64, _ flags: CGEventFlags) -> Bool {
        if type == .keyDown {
            if code == 53 { endHotkeyCapture() } else { captureNote = t("要用单独的修饰键：Option、Control、右 Command 或 Fn", "Use a modifier key on its own: Option, Control, right Command or Fn") }
            return true
        }
        guard let key = Hotkey(keyCode: code) else {
            if flags.rawValue & Hotkey.deviceSideMasks != 0 || flags.contains(.maskShift) || flags.contains(.maskCommand) {
                captureNote = t("这个键不行：Shift 和左 Command 太常用，请换一个", "Not that one: Shift and left Command are used too often. Pick another key")
            }
            return true
        }
        guard key.isHeld(in: flags) else { return true }   // the release
        prefs.hotkey = key
        endHotkeyCapture(note: t("已设为 \(key.title)", "Set to \(key.title)"))
        return true
    }

    // MARK: Recording

    /// From the menu or HUD: start (ends with the next hotkey press) or finish.
    func toggleFromUI() {
        if !isRecording { NSApp.hide(nil) }   // give focus back to the app the text should go into
        send(.toggle)
    }

    /// Finishes the recording, if there is one.
    func stop() { send(.finish) }

    /// Begins the recording (`keys` is already recording). The microphone is usually open since the press; false without permission.
    /// Whether a recording's words should go into the field as they come: live text in the field, pasting on, a
    /// dictation (not a rewrite or a question), a field to type into, Accessibility allowed, and not another
    /// computer's screen (typed keys may not arrive as typed there, and its field can't be read) or a terminal
    /// (the shell or tmux redraws it, wrapping lines and drawing borders, so the draft can't be found again).
    /// Whether a preview reading is shown (or typed): once something is, every later one; before that, only one
    /// with words the model is sure enough of, so a word it made out of silence doesn't flash up and vanish.
    nonisolated static func showsPreview(_ transcript: Transcript, started: Bool) -> Bool {
        started || (!transcript.text.trimmingCharacters(in: .whitespacesAndNewlines.union(.punctuationCharacters)).isEmpty
                    && transcript.confidence >= firstPreviewSureness(after: transcript.duration))
    }

    nonisolated static func wantsLiveTyping(livePreview: LivePreview, autoPaste: Bool, mode: Mode,
                                            target: TextInjector.Target?, trusted: Bool) -> Bool {
        livePreview == .field && autoPaste && mode == .dictate && target != nil && target?.remote != true
            && target?.terminal != true && trusted
    }

    /// The bar goes just above the text being written into, found once as the recording starts. Where that
    /// isn't found, in the background: an app that answers no focused element is woken and waited for (up to
    /// `wakeWait`); then, if the focused element still isn't an input box, the window's only input box is
    /// looked for. The bar moves to what's found if the same recording is still on.
    private func placeBar() {
        hud.anchor = nil
        barFollow?.cancel()
        guard prefs.barNearText else { return }
        let app = NSWorkspace.shared.frontmostApplication?.bundleIdentifier ?? "?"
        let found = TextInjector.barAnchor()
        hud.anchor = found.rect
        if let anchor = found.anchor, let pid = TextInjector.frontmostPID() { followBar(from: anchor, pid: pid) }
        guard found.rect == nil, let pid = TextInjector.frontmostPID() else {
            return log.notice("bar \(found.note, privacy: .public) in \(app, privacy: .public)")
        }
        let started = recordingStart
        Task { [weak self] in
            let woke = await Task.detached(priority: .userInitiated) {
                BarAnchor.wake(within: Self.wakeWait, answers: { TextInjector.answersFocus(pid: pid) },
                               wake: { TextInjector.wakeAccessibility(pid: pid) })
            }.value
            guard let self, self.recordingStart == started, self.hud.anchor == nil else { return }
            var note = found.note
            if let woke {
                note += woke < 0 ? "; still none after waking the app for \(Self.wakeWait) s" : "; woke the app in \(Int(woke * 1000)) ms"
                if woke >= 0 {
                    let again = TextInjector.barAnchor()
                    if let rect = again.rect, let anchor = again.anchor {
                        log.notice("bar \(again.note, privacy: .public) in \(app, privacy: .public) (\(note, privacy: .public))")
                        self.hud.move(to: rect)
                        return self.followBar(from: anchor, pid: pid)
                    }
                    note += "; then \(again.note)"
                }
            }
            let input = await Task.detached(priority: .userInitiated) { TextInjector.onlyInput(pid: pid) }.value
            guard self.recordingStart == started, self.hud.anchor == nil else { return }
            if let input, let rect = TextInjector.appKitRect(input) {
                log.notice("bar above the window's only input box at \(TextInjector.describe(input), privacy: .public) in \(app, privacy: .public) (\(note, privacy: .public))")
                self.hud.move(to: rect)
                self.followBar(from: BarAnchor(rect: input, source: .onlyInput), pid: pid)
            } else {
                log.notice("bar at the bottom of the screen: \(note, privacy: .public), and no single input box in \(app, privacy: .public)'s window")
            }
        }
    }

    /// Keeps the bar next to `anchor` while it moves, for this recording and its result: a chat box grows (upwards)
    /// with what's typed into it, and a bar left above where its top was would cover the text.
    private func followBar(from anchor: BarAnchor, pid: pid_t) {
        barFollow?.cancel()
        let started = recordingStart
        barFollow = Task { [weak self] in
            var last = anchor
            let began = Date()
            while !Task.isCancelled, Date().timeIntervalSince(began) < Self.followFor {
                try? await Task.sleep(nanoseconds: UInt64(Self.followEvery * 1_000_000_000))
                guard let self, !Task.isCancelled, self.recordingStart == started else { return }
                guard self.isRecording || self.hud.state.kind != .hidden else { return log.info("bar follow: stopped, the bar is gone") }
                guard TextInjector.frontmostPID() == pid else { return log.info("bar follow: stopped, another app is in front") }
                let previous = last
                let now = await Task.detached(priority: .utility) { TextInjector.followAnchor(pid: pid, previous: previous) }.value
                guard !Task.isCancelled, self.recordingStart == started, let now, now != last,
                      let rect = TextInjector.appKitRect(now.rect) else { continue }
                last = now
                let moved = self.hud.follow(to: rect)
                log.info("bar follow: \(now.source.rawValue, privacy: .public) now at \(TextInjector.describe(now.rect), privacy: .public)\(moved ? ", moved" : "", privacy: .public)")
            }
        }
    }

    private var barFollow: Task<Void, Never>?
    /// How often the bar looks where its input box is now, and for how long after a recording starts.
    nonisolated static let followEvery: TimeInterval = 0.3
    nonisolated static let followFor: TimeInterval = 600

    /// How long an app woken by `TextInjector.wakeAccessibility` is waited for.
    nonisolated static let wakeWait: TimeInterval = 1.5

    private func start(mode: Mode) -> Bool {
        guard micStatus == .authorized else {
            requestMicrophone()
            hud.flash(.message(t("需要麦克风权限", "Microphone access needed"), symbol: "mic.slash"))
            return false
        }
        if !micOpen { openMicrophone() }
        EditWatcher.shared.finish()
        if prefs.correction { Corrector.shared.wake() }
        selection = mode == .rewrite ? Task { await TextInjector.selection() } : nil
        recordingStart = Date()
        placeBar()
        previewStarted = false
        // Into the field once nothing earlier is still on its way there (the core waits for that), and not on
        // another computer's screen, where typed keys may not arrive as typed and the field can't be read.
        let target = TextInjector.Target.current()
        let liveWanted = Self.wantsLiveTyping(livePreview: prefs.livePreview, autoPaste: prefs.autoPaste, mode: mode,
                                              target: target, trusted: AXIsProcessTrusted())
        let started = dictations.start(liveWanted: liveWanted)
        let dictation = Dictation(id: started.id, live: started.live, drafted: started.live, target: target)
        current = dictation
        open[dictation.id] = dictation
        if dictation.live, let target { TextInjector.exposeAccessibility(of: target.pid) }
        if mode == .agent { PluginHost.shared.listen(near: hud.anchor) }
        if prefs.livePreview != .off || mode == .agent {
            previewTimer = Timer.scheduledTimer(withTimeInterval: Self.previewEvery, repeats: true) { [weak self] _ in
                MainActor.assumeIsolated { self?.preview() }
            }
        }
        levels = Array(repeating: 0, count: Self.levelCount)
        // Sound and HUD wait a moment, so a ⌥E typed with the dictation key shows nothing at all, and for
        // the microphone: AirPods take a while to switch to call mode, and words said before that are lost.
        feedbackDue = false
        let work = DispatchWorkItem { [weak self] in
            guard let self, self.isRecording else { return }
            self.feedbackDue = true
            if self.keys.recording?.live == true {
                self.listening()
            } else if mode != .agent {
                self.hud.show(.thinking(t("正在打开麦克风…", "Opening the microphone…")))
            }
        }
        feedback = work
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.15, execute: work)
        return true
    }

    /// Opens the microphone, in the background (AirPods can take seconds); what it hears from now on is kept
    /// if the press turns out to be for dictation. A press that was a shortcut closes it again (`.disarm`).
    private func openMicrophone() {
        guard micStatus == .authorized, !micOpen else { return }
        micOpen = true
        recorder.start(device: Microphones.choose(uid: prefs.microphone)?.device) { [weak self] error in
            guard let self, let error else { return }
            // The microphone didn't open: drop the press or the recording quietly and say why.
            self.send(.cancel(silently: true))
            self.hud.flash(.message(error.localizedDescription, symbol: "mic.slash"))
        }
    }

    private func closeMicrophone() {
        guard micOpen else { return }
        micOpen = false
        _ = recorder.stop()
    }

    /// The microphone is live and the press wasn't a shortcut: the start sound and the bar.
    private func listening() {
        feedbackDue = false
        if prefs.sounds { Sounds.start(louder: Ducking.isActive) }
        if mode != .agent { hud.show(.recording) }   // the agent's panel shows it instead
    }

    /// `keys` has just stopped: recognize the recording and deliver it. `mode` and the like still say what it was.
    private func finish() {
        let target = TextInjector.Target.current()
        var context = prefs.useContext && (prefs.hotwords || prefs.correction) ? FocusContext.read() : nil
        // From here on everything about this dictation goes by its id: the next recording may start any time.
        let dictation = current ?? Dictation(id: 0, live: false, drafted: false, target: nil)
        current = nil
        let typed = dictations.stop(dictation.id)
        // What live typing put in the field is this dictation, not the text around it: given it as context,
        // the corrector copied the draft's mishearings back ("muse" back to the draft's "mususe").
        if !typed.isEmpty { context = context?.without(typed) }
        let mode = self.mode
        let samples = finishRecording()
        let duration = Double(samples.count) / Double(ASREngine.sampleRate)
        let rms = samples.isEmpty ? 0 : sqrt(samples.reduce(0) { $0 + $1 * $1 } / Float(samples.count))
        guard duration >= 0.3, rms >= 0.001 else {
            release(dictation)
            if mode == .agent { PluginHost.shared.cancel() }
            if prefs.sounds { Sounds.error() }
            hud.flash(.message(duration < 0.3 ? t("录音太短", "Too short") : t("没有听到声音", "Didn’t hear anything"), symbol: "waveform.slash"))
            return
        }
        if prefs.sounds { Sounds.stop() }
        if mode == .rewrite, let selection {
            return rewrite(samples, selection: selection, target: target, context: context, dictation: dictation)
        }
        if mode == .agent {
            release(dictation)
            return ask(samples)
        }
        pending += 1
        hud.show(.transcribing)
        let job = UUID()
        jobs[job] = Task {
            defer { pending -= 1; jobs[job] = nil; release(dictation) }
            do {
                let hotwords = prefs.hotwords ? prefs.vocabularyTerms + LearnedFixes.shared.hotwords + (context?.words() ?? []) : []
                let transcript = try await engine.transcribe(samples, hotwords: hotwords)
                guard !Task.isCancelled else { return }
                let learned = LearnedFixes.shared
                let recognized = learned.apply(RepeatedEnding.fix(transcript.text))
                var corrected: String?
                var translated: String?
                var untranslated = false
                if prefs.correction, prefs.translateToEnglish, !recognized.isEmpty {
                    // Waits for the model even while it loads: the user asked for English. Corrects first, exactly as
                    // without translation, then translates the corrected sentence (or types it, if that fails).
                    hud.show(.thinking(t("正在翻译：\(recognized)", "Translating: \(recognized)")))
                    let vocabulary = ([prefs.vocabulary] + learned.terms.prefix(30)).filter { !$0.isEmpty }.joined(separator: ", ")
                    let began = Date()
                    let english = await EnglishDictation.make(recognized, ready: {
                        try await Corrector.shared.ready()
                        Corrector.shared.scheduleRest()
                    }, correct: {
                        try? await Corrector.shared.correct($0, vocabulary: vocabulary, learned: learned.hints(for: recognized).adding(transcript.hints),
                                                            keep: learned.keep(vocabulary: prefs.vocabulary), context: context)
                    }, translate: {
                        try await Corrector.shared.translate($0, vocabulary: vocabulary, learned: learned.hints(for: recognized).adding(transcript.hints), context: context)
                    }, translating: { source in
                        hud.show(.thinking(t("正在翻译：\(source)", "Translating: \(source)")))
                    })
                    (corrected, translated, untranslated) = (english.corrected, english.translated, english.failed)
                    log.notice("recognized in \(Int(transcript.latency * 1000)) ms, corrected (changed: \(corrected.map { $0 != recognized } ?? false)) and translated in \(Int(Date().timeIntervalSince(began) * 1000)) ms\(untranslated ? " (failed, kept in Chinese)" : "")")
                } else if prefs.correction, !recognized.isEmpty {
                    if Corrector.shared.isReady {
                        let vocabulary = ([prefs.vocabulary] + learned.terms.prefix(30)).filter { !$0.isEmpty }.joined(separator: ", ")
                        let began = Date()
                        Corrector.shared.scheduleRest()
                        corrected = try? await Corrector.shared.correct(recognized, vocabulary: vocabulary, learned: learned.hints(for: recognized).adding(transcript.hints),
                                                                        keep: learned.keep(vocabulary: prefs.vocabulary), context: context)
                        log.notice("recognized in \(Int(transcript.latency * 1000)) ms, corrected in \(Int(Date().timeIntervalSince(began) * 1000)) ms, changed: \(corrected.map { $0 != recognized } ?? false), context: \(context.map { $0.before.count + $0.after.count } ?? 0) chars")
                    } else {
                        // Never wait for a model that is still loading (it can take many seconds).
                        log.notice("recognized in \(Int(transcript.latency * 1000)) ms, correction skipped: model not loaded")
                    }
                } else {
                    log.notice("recognized in \(Int(transcript.latency * 1000)) ms")
                }
                guard !Task.isCancelled else { return }
                let (text, id) = await deliver(transcript, text: translated ?? corrected ?? recognized, to: target,
                                               dictation: dictation, learn: EnglishDictation.learnable(translated: translated))
                if untranslated, !isRecording {
                    hud.flash(.message(t("没能翻译成英文，输入的是中文", "Couldn’t translate it; typed in Chinese"), symbol: "exclamationmark.triangle"))
                }
                // A translation isn't what was said: no training sample from it.
                if prefs.collectTraining, translated == nil, let id {
                    TrainingData.shared.add(id: id, audio: samples, recognized: transcript.text, text: text,
                                            label: corrected.map { $0 != recognized } == true ? .modelChanged : .unchanged)
                }
                if prefs.saveRecordings {
                    RecordingArchive.save(samples, recognized: transcript.text, corrected: translated ?? corrected, typed: text,
                                          language: prefs.language)
                }
            } catch {
                if !isRecording { hud.flash(.message(error.localizedDescription, symbol: "exclamationmark.triangle")) }
            }
        }
    }

    /// Cancels the recording or, with esc after it, the dictations still being recognized. Returns
    /// whether anything was cancelled (esc then goes no further).
    @discardableResult
    func cancel(silently: Bool = false) -> Bool {
        selection = nil
        if case .cancel = send(.cancel(silently: silently)) { return true }
        guard !silently, !jobs.isEmpty else { return false }
        jobs.values.forEach { $0.cancel() }
        jobs.removeAll()
        // A draft still in the field belongs to one of these.
        open.values.forEach(release)
        hud.flash(.message(t("已取消", "Cancelled"), symbol: "xmark.circle"))
        return true
    }

    /// `keys` has just dropped the recording.
    private func abort(silently: Bool) {
        selection = nil
        if mode == .agent { PluginHost.shared.cancel() }
        _ = finishRecording()
        if let current { release(current) }
        current = nil
        if silently { hud.hide() } else { hud.flash(.message(t("已取消", "Cancelled"), symbol: "xmark.circle")) }
    }

    /// Recognizes what has been said so far, for the recording bar. Skipped while the last one is still
    /// running, so it never queues up in front of the final recognition.
    private func preview() {
        guard isRecording, !previewBusy else { return }
        // In the field the whole text is needed (it's edited in place); past `fieldLimit` it waits for the end.
        let inField = current?.live == true
        let whole = inField || mode == .agent   // the panel shows all of it, like the field
        if whole, Date().timeIntervalSince(recordingStart) > Self.fieldLimit { return }
        let audio = recorder.recent(seconds: whole ? Self.fieldLimit : Self.previewWindow)
        guard audio.count >= ASREngine.sampleRate / 2 else { return }
        let session = current?.id
        let hotwords = prefs.hotwords ? prefs.vocabularyTerms + LearnedFixes.shared.hotwords : []
        previewBusy = true
        Task {
            defer { previewBusy = false }
            guard let transcript = try? await engine.transcribe(audio, hotwords: hotwords),
                  isRecording, let dictation = current, dictation.id == session,
                  Self.showsPreview(transcript, started: previewStarted) else { return }
            previewStarted = true
            let text = LearnedFixes.shared.apply(RepeatedEnding.fix(transcript.text))   // as the final text gets
            if mode == .agent { return PluginHost.shared.partial(text) }
            // Typed into the field; where that stopped working, shown in the bar instead.
            guard inField, dictation.live else { liveText = text; return }
            let field = LiveField.read(dictation.target)
            switch dictations.preview(dictation.id, text: text, field: field) {
            case .edit(let backspaces, let insert, _):
                LiveField.perform(backspaces: backspaces, insert: insert, restoreAfter: 5)
                liveText = ""
            case .bar:
                log.notice("live typing stopped (\(field.whyLiveStops, privacy: .public)); the bar shows the words")
                current?.live = false
                open[dictation.id]?.live = false
                liveText = text
            case .queued:
                liveText = text
            default:
                liveText = ""
            }
        }
    }

    private func finishRecording() -> [Float] {
        previewTimer?.invalidate()
        previewTimer = nil
        liveText = ""
        feedback?.cancel()
        feedback = nil
        feedbackDue = false
        micOpen = false
        return recorder.stop()
    }

    private func push(level: Float) {
        guard isRecording else { return }
        if keys.recording?.live == false { send(.micLive) }
        if mode == .agent { PluginHost.shared.level(level) }
        levels.removeFirst()
        levels.append(level)
        if Date().timeIntervalSince(recordingStart) > Self.maxRecording { stop() }
    }

    /// The agent key: the final words go to the agent plugin's page; what happens to them is up to it.
    private func ask(_ samples: [Float]) {
        pending += 1
        let job = UUID()
        jobs[job] = Task {
            defer { pending -= 1; jobs[job] = nil }
            do {
                let hotwords = prefs.hotwords ? prefs.vocabularyTerms + LearnedFixes.shared.hotwords : []
                let transcript = try await engine.transcribe(samples, hotwords: hotwords)
                guard !Task.isCancelled else { return }
                let words = LearnedFixes.shared.apply(RepeatedEnding.fix(transcript.text))
                guard !words.isEmpty else {
                    PluginHost.shared.cancel()
                    hud.flash(.message(t("没有识别出文字", "No speech recognized"), symbol: "questionmark.circle"))
                    return
                }
                PluginHost.shared.final(words)
            } catch {
                PluginHost.shared.cancel()
                hud.flash(.message(error.localizedDescription, symbol: "exclamationmark.triangle"))
            }
        }
    }

    /// The rewrite key: the recording is an instruction for the selection (or, with none, for new text at
    /// the cursor), carried out by the correction model; the answer replaces the selection.
    private func rewrite(_ samples: [Float], selection: Task<String, Never>, target: TextInjector.Target?, context: FocusContext?,
                         dictation: Dictation) {
        self.selection = nil
        guard prefs.correction, CorrectionModel.allCases.contains(where: \.isDownloaded) || Corrector.shared.isReady
                || prefs.localModelServer != nil else {
            release(dictation)
            hud.flash(.message(t("改写要用本机大模型：先在 设置 › 通用 › 纠错 里打开并下载", "Rewriting needs the local model: turn on Correction in Settings › General and download it"),
                               symbol: "sparkles"))
            return
        }
        pending += 1
        hud.show(.transcribing)
        let job = UUID()
        jobs[job] = Task {
            defer { pending -= 1; jobs[job] = nil; release(dictation) }
            do {
                let hotwords = prefs.hotwords ? prefs.vocabularyTerms + LearnedFixes.shared.hotwords + (context?.words() ?? []) : []
                let instruction = try await engine.transcribe(samples, hotwords: hotwords)
                let selected = await selection.value
                guard !Task.isCancelled, !instruction.text.isEmpty else { return }
                hud.show(.thinking(selected.isEmpty ? t("正在写：\(instruction.text)", "Writing: \(instruction.text)")
                                                    : t("正在改：\(instruction.text)", "Rewriting: \(instruction.text)")))
                try await Corrector.shared.ready()
                let began = Date()
                Corrector.shared.scheduleRest()
                let result = try await Corrector.shared.rewrite(selected.isEmpty ? nil : selected, instruction: instruction.text,
                                                                context: selected.isEmpty ? context : nil)
                log.notice("rewrote \(selected.count) characters into \(result.count) in \(Int(Date().timeIntervalSince(began) * 1000)) ms")
                guard !Task.isCancelled else { return }
                await deliver(instruction, text: result, to: target, dictation: dictation, dictated: false)
            } catch {
                if !isRecording { hud.flash(.message(error.localizedDescription, symbol: "exclamationmark.triangle")) }
            }
        }
    }

    /// Types or copies the text; returns it and its history entry.
    /// `dictation`: its words may already be in the field (live typing); the core says how to turn them into the text.
    /// `dictated`: the user's own words (learned from, trailing period setting applied), not a rewrite.
    /// `learn`: the user's fixes to it are mishearings to learn from (not for a translation).
    @discardableResult
    private func deliver(_ transcript: Transcript, text recognized: String, to target: TextInjector.Target?, dictation: Dictation,
                         dictated: Bool = true, learn: Bool = true) async -> (String, UUID?) {
        var text = recognized
        if dictated, prefs.dropTrailingPeriod, let last = text.last, "。.".contains(last) { text.removeLast() }
        guard !text.isEmpty else {
            release(dictation)
            if !isRecording { hud.flash(.message(t("没有识别出文字", "No speech recognized"), symbol: "questionmark.circle")) }
            return (text, nil)
        }
        var refusal: TextInjector.Refusal? = .noAccess
        var leftBehind = false
        answer: while true {
            switch dictations.deliver(dictation.id, text: text, field: field(of: dictation)) {
            case .edit(let backspaces, let insert, _):
                LiveField.perform(backspaces: backspaces, insert: insert, restoreAfter: prefs.restoreClipboard ? 3 : nil)
                refusal = nil
                break answer
            case .retry(let after):
                // The last live paste may still be on its way.
                try? await Task.sleep(for: .seconds(after))
                guard !Task.isCancelled else { return (text, nil) }
            case .copy:
                // Part of it is already in a field that can't be reached now, or that no longer shows it before
                // the caret: pasting all of it on top would write the start twice, and deleting blind could
                // take the user's own text, so it only goes on the clipboard.
                leftBehind = true
                refusal = .focusMoved
                break answer
            default:
                if prefs.autoPaste { refusal = await TextInjector.paste(text, restoreClipboard: prefs.restoreClipboard, into: target) }
                break answer
            }
        }
        open[dictation.id] = nil
        let id = history.add(transcript, text: text)
        let pasted = refusal == nil
        if !pasted { TextInjector.copy(text) }
        if pasted {
            // The user's clipboard goes back once the text shows up in the field; if the field can be read
            // and the text isn't there, the paste didn't take and the dictation stays on the clipboard.
            // A terminal's screen is no field: tmux and the like break a long line wherever the pane ends.
            let readable = target?.terminal != true
            DispatchQueue.main.asyncAfter(deadline: .now() + 0.4) { [weak self] in
                let landed = readable ? TextInjector.landed(text) : nil
                ClipboardSwap.general.settle(restore: landed != false)
                if landed == false, self?.isRecording == false { self?.hud.flash(.done(text, pasted: false)) }
            }
        }
        if pasted && dictated && learn && prefs.learnFromEdits {
            EditWatcher.shared.begin(typed: text) { [weak self] edited in
                let fixes = LearnedFixes.shared.learn(typed: text, edited: edited)
                guard !fixes.isEmpty else { return }
                self?.history.update(id, text: edited)
                // Only the fixed words: anything the user went on to type isn't what they said.
                TrainingData.shared.update(id, text: TextDiff.substitutions(from: text, to: edited))
            }
        }
        if !isRecording {
            switch refusal {
            case .focusMoved where leftBehind:
                hud.flash(.message(t("没有改动输入框：完整结果已复制，⌘V 粘贴", "Left the field as it was: the whole text is copied, press ⌘V"), symbol: "doc.on.clipboard"))
            case .focusMoved: hud.flash(.message(t("窗口换了，没有粘贴：已复制，⌘V 粘贴", "Focus moved, so nothing was pasted. Copied: press ⌘V"), symbol: "doc.on.clipboard"))
            case .secureField: hud.flash(.message(t("密码框里不粘贴：已复制", "Not pasted into a password field. Copied"), symbol: "lock"))
            default: hud.flash(.done(text, pasted: pasted))
            }
        }
        return (text, id)
    }

    /// The field as the core needs it for this dictation; not read at all for one that never typed live.
    private func field(of dictation: Dictation) -> Dictations.Field {
        dictation.drafted ? LiveField.read(dictation.target) : Dictations.Field(focus: .moved, before: nil, selected: false)
    }

    /// Takes back what a dictation typed into the field (if the field still shows it right before the caret)
    /// and forgets the dictation. Does nothing the second time.
    private func release(_ dictation: Dictation) {
        guard let dictation = open.removeValue(forKey: dictation.id) else { return }
        Task {
            while true {
                switch dictations.cancel(dictation.id, field: field(of: dictation)) {
                case .edit(let backspaces, let insert, _):
                    return LiveField.perform(backspaces: backspaces, insert: insert, restoreAfter: 5)
                case .retry(let after):
                    try? await Task.sleep(for: .seconds(after))
                default:
                    return
                }
            }
        }
    }

    // MARK: Menu text

    var statusLine: String {
        if isRecording { return latched ? t("正在听… 再按 \(prefs.hotkey.keycap) 结束", "Listening… press \(prefs.hotkey.keycap) again to finish") : t("正在听…", "Listening…") }
        if pending > 0 { return t("识别中…", "Transcribing…") }
        switch modelState {
        case .loading: return t("正在加载模型…", "Loading model…")
        case .failed(let message): return message
        case .ready:
            if !hotkeyActive { return t("快捷键还不能用：需要辅助功能权限", "Shortcut not working yet: needs Accessibility access") }
            return prefs.trigger == .toggle ? t("按 \(prefs.hotkey.keycap) 开始说话", "Press \(prefs.hotkey.keycap) to start talking") : t("按住 \(prefs.hotkey.keycap) 说话", "Hold \(prefs.hotkey.keycap) and talk")
        }
    }

    // MARK: Login item

    /// Asked of macOS once and then remembered: Settings redraws with every level update while recording,
    /// and each question is a round trip to another process on the main thread (30 a second held up the
    /// hotkey's event tap). Settings asks again when it opens.
    private lazy var loginItemEnabled = SMAppService.mainApp.status == .enabled

    var launchAtLogin: Bool {
        get { loginItemEnabled }
        set {
            objectWillChange.send()
            do {
                if newValue { try SMAppService.mainApp.register() } else { try SMAppService.mainApp.unregister() }
            } catch {
                NSLog("Cadabra login item: \(error)")
            }
            loginItemEnabled = SMAppService.mainApp.status == .enabled
        }
    }

    func refreshLoginItem() {
        let enabled = SMAppService.mainApp.status == .enabled
        if enabled != loginItemEnabled {
            objectWillChange.send()
            loginItemEnabled = enabled
        }
    }

    // MARK: Previews

    /// A model in a fixed state, for --snapshot.
    static func preview(recording: Bool = false, latched: Bool = false, permissions: Bool = true, live: String = "",
                        history: HistoryStore) -> AppModel {
        let model = AppModel(prefs: Preferences(), history: history)
        model.modelState = .ready
        model.isRecording = recording
        model.latched = latched
        model.liveText = live
        model.recordingStart = Date().addingTimeInterval(-4.2)
        model.levels = (0..<levelCount).map { i in Float(0.25 + 0.6 * abs(sin(Double(i) * 0.7))) }
        model.micStatus = permissions ? .authorized : .notDetermined
        model.accessibilityGranted = permissions
        model.hotkeyActive = permissions
        return model
    }
}

enum Sounds {
    /// `louder`: the output is turned down (`Ducking`), so it would hardly be heard at the usual level.
    static func start(louder: Bool = false) { play("Tink", volume: louder ? 1 : 0.35) }
    static func stop() { play("Pop") }
    static func error() { play("Funk") }

    private static func play(_ name: String, volume: Float = 0.35) {
        guard let sound = NSSound(named: NSSound.Name(name))?.copy() as? NSSound else { return }
        sound.volume = volume
        sound.play()
    }
}
