import CoreAudio
import os

private let log = Logger(subsystem: "com.peihongguo.Cadabra", category: "audio")

/// Turns the speakers or headphones down while recording, so music in AirPods doesn't drown out what you
/// say, and back up afterwards. Works on the default output device's own volume (the one in the menu bar):
/// macOS has no per-app volume. Put back only if nobody changed it meanwhile.
///
/// Never for a headset in call mode (AirPods recording with their own microphone): there the volume can't be
/// read back, so it couldn't be put back, yet setting it carried over to music mode, and the AirPods' volume
/// went down a bit more with every dictation. Music and Spotify are paused then anyway (`MediaPause`).
@MainActor
enum Ducking {
    /// What's left of the volume while recording.
    static let level: Float32 = 0.15

    private struct Saved { let device: AudioDeviceID; let volumes: [UInt32: Float32]; let lowered: [UInt32: Float32] }
    private static var saved: Saved?
    static var isActive: Bool { saved != nil }

    static func begin() {
        guard saved == nil, let device = defaultOutput(), !MediaPause.inCallMode(device) else { return }
        // The main element on most devices; left and right (1, 2) on AirPods and some others.
        var volumes: [UInt32: Float32] = [:]
        for element: UInt32 in [kAudioObjectPropertyElementMain, 1, 2] where settable(device, element) {
            if let value = volume(device, element) { volumes[element] = value }
            if element == kAudioObjectPropertyElementMain, !volumes.isEmpty { break }
        }
        guard !volumes.isEmpty, volumes.values.contains(where: { $0 > 0.01 }) else { return }
        var lowered: [UInt32: Float32] = [:]
        for (element, value) in volumes {
            let low = value * level
            if setVolume(device, element, low) { lowered[element] = volume(device, element) ?? low }
        }
        saved = Saved(device: device, volumes: volumes, lowered: lowered)
        log.notice("output \(device, privacy: .public) (\(rate(device), privacy: .public) Hz) turned down while recording: \(describe(volumes), privacy: .public) → \(describe(lowered), privacy: .public)")
    }

    static func end() {
        guard let saved else { return }
        self.saved = nil
        var now: [UInt32: Float32] = [:]
        for (element, value) in saved.volumes {
            now[element] = volume(saved.device, element)
            // The user turned it up or down meanwhile: theirs stays.
            if let current = now[element], let lowered = saved.lowered[element], abs(current - lowered) > 0.02 { continue }
            _ = setVolume(saved.device, element, value)
        }
        log.notice("output \(saved.device, privacy: .public) back up: was \(describe(now), privacy: .public), now \(describe(saved.volumes.keys.reduce(into: [:]) { $0[$1] = volume(saved.device, $1) }), privacy: .public); default output \(defaultOutput().map { "\($0) (\(rate($0)) Hz)" } ?? "none", privacy: .public)")
    }

    private static func describe(_ volumes: [UInt32: Float32?]) -> String {
        volumes.keys.sorted().map { "\($0):\(volumes[$0]??.formatted(.number.precision(.fractionLength(3))) ?? "?")" }.joined(separator: " ")
    }

    private static func describe(_ volumes: [UInt32: Float32]) -> String { describe(volumes.mapValues { Optional($0) }) }

    private static func rate(_ device: AudioDeviceID) -> Int {
        var address = AudioObjectPropertyAddress(mSelector: kAudioDevicePropertyNominalSampleRate, mScope: kAudioObjectPropertyScopeGlobal,
                                                 mElement: kAudioObjectPropertyElementMain)
        var rate = Float64(0)
        var size = UInt32(MemoryLayout<Float64>.size)
        AudioObjectGetPropertyData(device, &address, 0, nil, &size, &rate)
        return Int(rate)
    }

    private static func address(_ element: UInt32) -> AudioObjectPropertyAddress {
        AudioObjectPropertyAddress(mSelector: kAudioDevicePropertyVolumeScalar, mScope: kAudioDevicePropertyScopeOutput, mElement: element)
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

    private static func settable(_ device: AudioDeviceID, _ element: UInt32) -> Bool {
        var address = address(element)
        var settable: DarwinBoolean = false
        return AudioObjectHasProperty(device, &address) && AudioObjectIsPropertySettable(device, &address, &settable) == noErr && settable.boolValue
    }

    private static func volume(_ device: AudioDeviceID, _ element: UInt32) -> Float32? {
        var address = address(element)
        var value = Float32(0)
        var size = UInt32(MemoryLayout<Float32>.size)
        return AudioObjectGetPropertyData(device, &address, 0, nil, &size, &value) == noErr ? value : nil
    }

    private static func setVolume(_ device: AudioDeviceID, _ element: UInt32, _ value: Float32) -> Bool {
        var address = address(element)
        var value = max(0, min(1, value))
        return AudioObjectSetPropertyData(device, &address, 0, nil, UInt32(MemoryLayout<Float32>.size), &value) == noErr
    }
}
