import AppKit
import CoreAudio
import os

private let log = Logger(subsystem: "com.peihongguo.Cadabra", category: "audio")

/// Pauses Music and Spotify while recording and plays them again afterwards. Turning the volume down isn't
/// enough with AirPods: their microphone puts them in call mode, whose volume apps can't change, and macOS
/// no longer tells other apps what is playing. So it asks the two players themselves, through AppleScript
/// (macOS asks the user once per player), and only those already running: telling one that isn't would
/// start it. Only a player Cadabra paused is played again.
///
/// It plays again at once, quietly, and comes back to the player's own volume once the headphones play music
/// steadily again. Measured with AirPods and Music playing (outputs/cadabra-airpods-dropout in the home lab):
/// call mode lasts about 2.3 s after the microphone closes; then the output stops for 0.5–0.65 s, plays for
/// about 0.13 s, and stops again for 0.33–0.83 s, and only then plays on: steady 3.2–3.9 s after the close.
/// So it waits for the output to be in music mode and running for `steady` without a break, which skips the
/// short burst between the two dropouts, and everything before that happens while it is barely audible.
/// The players' own volume is used, not the device's, which call mode doesn't let apps change.
@MainActor
enum MediaPause {
    static let players = ["com.apple.Music", "com.spotify.client"]
    /// The volume while the headphones are still switching back, as a share of the player's own: from the
    /// first to the second over `maxWait`.
    static let quiet = (from: 0.06, to: 0.1)
    /// Back up to full over this long, once the output has played music without a break for `steady`.
    static let rise: TimeInterval = 1.5
    static let steady: TimeInterval = 0.4
    /// Up anyway after this long.
    static let maxWait: TimeInterval = 6

    /// The players this recording paused and their volume (0...100), filled in from the queue.
    private static var paused: [String: Int] = [:]
    private(set) static var isActive = false
    /// AppleScript waits for the player; this keeps it off the main thread, and in order.
    private static let queue = DispatchQueue(label: "com.peihongguo.Cadabra.media")
    private static var fade: Timer?
    /// The volumes the current fade goes back to.
    private static var fading: [String: Int] = [:]

    static func begin() {
        guard !isActive else { return }
        isActive = true
        stopFade()   // back to full volume first, then pause again
        let running = players.filter { !NSRunningApplication.runningApplications(withBundleIdentifier: $0).isEmpty }
        guard !running.isEmpty else { return }
        queue.async {
            var done: [String: Int] = [:]
            for id in running {
                let script = "tell application id \"\(id)\"\nif player state is playing then\nset v to sound volume\npause\nreturn v as text\nend if\nend tell"
                if let volume = run(script).flatMap({ Int($0) }) { done[id] = volume }
            }
            guard !done.isEmpty else { return }
            DispatchQueue.main.async {
                MainActor.assumeIsolated {
                    paused.merge(done) { old, _ in old }
                    log.notice("paused \(done.keys.sorted().joined(separator: ", "), privacy: .public) while recording")
                    if !isActive { resume() }   // the recording was over before the answer came
                }
            }
        }
    }

    static func end() {
        guard isActive else { return }
        isActive = false
        resume()
    }

    /// Quitting: no fade left halfway.
    static func shutDown() {
        isActive = false
        stopFade()
        resume(fading: false)
        queue.sync {}
    }

    /// Plays the paused players again, quietly, and brings them up to their volume once the output plays music.
    private static func resume(fading: Bool = true) {
        guard !paused.isEmpty else { return }
        let players = paused
        paused = [:]
        let start = fading ? quiet.from : 1
        queue.async {
            for (id, volume) in players {
                _ = run("tell application id \"\(id)\"\nset sound volume to \(Int((Double(volume) * start).rounded()))\nplay\nend tell")
            }
        }
        guard fading else { return }
        stopFade()
        self.fading = players
        let began = Date()
        // Not in call mode when the recording ended (the Mac's microphone): nothing to wait for.
        let wasInCall = defaultOutput().map(inCallMode) == true
        var steadySince: Date?
        var rising: (at: Date, from: Double)?
        var share = start
        var sent = Int((Double(players.values.max() ?? 0) * start).rounded())
        fade = Timer.scheduledTimer(withTimeInterval: 0.05, repeats: true) { _ in
            MainActor.assumeIsolated {
                let now = Date()
                let previous = share
                if let rising {
                    let t = min(1, now.timeIntervalSince(rising.at) / rise)
                    share = rising.from + (1 - rising.from) * t
                } else {
                    let waited = now.timeIntervalSince(began)
                    share = quiet.from + (quiet.to - quiet.from) * min(1, waited / maxWait)
                    let output = defaultOutput()
                    let playing = output.map { !inCallMode($0) && isRunning($0) } ?? false
                    if !playing {
                        steadySince = nil
                    } else if steadySince == nil {
                        steadySince = now
                    }
                    let back = !wasInCall || steadySince.map { now.timeIntervalSince($0) >= steady } == true
                    if back || waited >= maxWait {
                        rising = (now, share)
                        log.notice("playing steadily after \(Int(waited * 1000), privacy: .public) ms, bringing \(players.keys.sorted().joined(separator: ", "), privacy: .public) back up")
                    }
                }
                // Only when a player's volume (whole numbers) actually changes.
                let loudest = Int((Double(players.values.max() ?? 0) * share).rounded())
                if share != previous, loudest != sent { sent = loudest; setVolumes(share) }
                if share >= 1 { fade?.invalidate(); fade = nil; self.fading = [:] }
            }
        }
    }

    /// Ends a fade at full volume.
    private static func stopFade() {
        fade?.invalidate()
        fade = nil
        if !fading.isEmpty { setVolumes(1) }
        fading = [:]
    }

    private static func setVolumes(_ share: Double) {
        let targets = fading
        queue.async {
            for (id, volume) in targets {
                _ = run("tell application id \"\(id)\" to set sound volume to \(Int((Double(volume) * share).rounded()))")
            }
        }
    }

    private static func defaultOutput() -> AudioDeviceID? {
        var address = AudioObjectPropertyAddress(mSelector: kAudioHardwarePropertyDefaultOutputDevice,
                                                 mScope: kAudioObjectPropertyScopeGlobal, mElement: kAudioObjectPropertyElementMain)
        var device = AudioDeviceID(0)
        var size = UInt32(MemoryLayout<AudioDeviceID>.size)
        guard AudioObjectGetPropertyData(AudioObjectID(kAudioObjectSystemObject), &address, 0, nil, &size, &device) == noErr,
              device != 0 else { return nil }
        return device
    }

    /// Some app is playing through it right now.
    private static func isRunning(_ device: AudioDeviceID) -> Bool {
        var address = AudioObjectPropertyAddress(mSelector: kAudioDevicePropertyDeviceIsRunningSomewhere,
                                                 mScope: kAudioObjectPropertyScopeGlobal, mElement: kAudioObjectPropertyElementMain)
        var running: UInt32 = 0
        var size = UInt32(MemoryLayout<UInt32>.size)
        return AudioObjectGetPropertyData(device, &address, 0, nil, &size, &running) == noErr && running != 0
    }

    /// A Bluetooth headset in call mode: its rate drops to 16 or 24 kHz there, and is 44.1 or 48 kHz for music.
    private static func inCallMode(_ device: AudioDeviceID) -> Bool {
        var address = AudioObjectPropertyAddress(mSelector: kAudioDevicePropertyTransportType,
                                                 mScope: kAudioObjectPropertyScopeGlobal, mElement: kAudioObjectPropertyElementMain)
        var transport: UInt32 = 0
        var size = UInt32(MemoryLayout<UInt32>.size)
        AudioObjectGetPropertyData(device, &address, 0, nil, &size, &transport)
        guard transport == kAudioDeviceTransportTypeBluetooth || transport == kAudioDeviceTransportTypeBluetoothLE else { return false }
        var rate = Float64(0)
        size = UInt32(MemoryLayout<Float64>.size)
        address.mSelector = kAudioDevicePropertyNominalSampleRate
        guard AudioObjectGetPropertyData(device, &address, 0, nil, &size, &rate) == noErr else { return false }
        return rate < 32000
    }

    private nonisolated static func run(_ source: String) -> String? {
        var error: NSDictionary?
        let result = NSAppleScript(source: source)?.executeAndReturnError(&error)
        if let error { log.notice("player script failed: \(error[NSAppleScript.errorNumber] as? Int ?? 0, privacy: .public)") }
        return result?.stringValue
    }
}
