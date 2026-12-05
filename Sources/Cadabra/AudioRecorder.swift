import AVFoundation

enum RecorderError: LocalizedError {
    case noInput

    var errorDescription: String? { t("没有可用的麦克风", "No microphone available") }
}

/// Captures an input device (the default one unless told otherwise) and converts it to 16 kHz mono float
/// samples for SenseVoice. Talks to the device through its own AUHAL unit rather than AVAudioEngine: the
/// engine's input node first opens the system default input, and when that is a Bluetooth headset it
/// switches the headset to call mode (seconds) even if another device is picked right after.
///
/// Opening a Bluetooth headset's microphone (AirPods) switches it to call mode first, and the device only
/// opens once that is done: measured up to 8 seconds. So the app opens it on a queue of its own
/// (`start(device:opened:)`) and the main thread, with the hotkey's event tap, never waits for it.
final class AudioRecorder: @unchecked Sendable {
    /// Called on the main queue every 0.1 s of audio with a 0...1 loudness value (the waveform's pace).
    /// The first call is the sign that the microphone is live.
    var onLevel: ((Float) -> Void)?

    /// Opens and closes devices, one after another.
    private let control = DispatchQueue(label: "com.peihongguo.Cadabra.recorder.control")
    private let lock = NSLock()
    private var session: Session?

    /// Opens the device now, waiting for it (the command line).
    func start(device: AudioDeviceID? = nil) throws {
        let session = Session(owner: self)
        lock.withLock { self.session = session }
        try session.open(device)
    }

    /// Opens the device in the background; recording counts from now. `opened` comes on the main queue with
    /// nil or what went wrong, unless `stop()` came first.
    func start(device: AudioDeviceID?, opened: @escaping @MainActor (Error?) -> Void) {
        let session = Session(owner: self)
        lock.withLock { self.session = session }
        control.async {
            let failure: Error?
            do { try session.open(device); failure = nil } catch { failure = error }
            DispatchQueue.main.async {
                MainActor.assumeIsolated {
                    if !session.isStopped { opened(failure) }
                }
            }
        }
    }

    /// The last `seconds` of what has been recorded so far (16 kHz), while recording goes on.
    func recent(seconds: Double) -> [Float] {
        lock.withLock { session }?.recent(seconds: seconds) ?? []
    }

    /// Stops capturing and returns everything recorded since start(). Never waits for a device still opening:
    /// it is closed once it is open.
    func stop() -> [Float] {
        guard let session = lock.withLock({ () -> Session? in defer { self.session = nil }; return self.session }) else { return [] }
        let samples = session.finish()
        control.async { session.close() }
        return samples
    }

    fileprivate func level(_ value: Float) {
        DispatchQueue.main.async { [weak self] in self?.onLevel?(value) }
    }
}

/// One recording: its audio unit and what came out of it.
private final class Session: @unchecked Sendable {
    private weak var owner: AudioRecorder?
    private var unit: AudioUnit?
    private var buffer: AVAudioPCMBuffer?
    /// Both used on the queue only.
    private var resampler: Resampler?
    private var meter = LevelMeter(sampleRate: 16000)
    /// Converts off the audio thread, in order.
    private let queue = DispatchQueue(label: "com.peihongguo.Cadabra.recorder")
    private let lock = NSLock()
    private var samples: [Float] = []
    private var stopped = false

    init(owner: AudioRecorder) { self.owner = owner }

    var isStopped: Bool { lock.withLock { stopped } }

    /// On the control queue (or the command line's thread).
    func open(_ device: AudioDeviceID?) throws {
        guard let device = device ?? Microphones.defaultInput()?.device else { throw RecorderError.noInput }
        var description = AudioComponentDescription(componentType: kAudioUnitType_Output, componentSubType: kAudioUnitSubType_HALOutput,
                                                    componentManufacturer: kAudioUnitManufacturer_Apple, componentFlags: 0, componentFlagsMask: 0)
        var unit: AudioUnit?
        guard let component = AudioComponentFindNext(nil, &description),
              AudioComponentInstanceNew(component, &unit) == noErr, let unit else { throw RecorderError.noInput }
        func set<T>(_ property: AudioUnitPropertyID, _ scope: AudioUnitScope, _ element: AudioUnitElement, _ value: T) -> Bool {
            withUnsafePointer(to: value) {
                AudioUnitSetProperty(unit, property, scope, element, $0, UInt32(MemoryLayout<T>.size)) == noErr
            }
        }
        // Input only (element 1), from this device.
        var hardware = AudioStreamBasicDescription()
        var size = UInt32(MemoryLayout<AudioStreamBasicDescription>.size)
        guard set(kAudioOutputUnitProperty_EnableIO, kAudioUnitScope_Input, 1, UInt32(1)),
              set(kAudioOutputUnitProperty_EnableIO, kAudioUnitScope_Output, 0, UInt32(0)),
              set(kAudioOutputUnitProperty_CurrentDevice, kAudioUnitScope_Global, 0, device),
              AudioUnitGetProperty(unit, kAudioUnitProperty_StreamFormat, kAudioUnitScope_Input, 1, &hardware, &size) == noErr,
              hardware.mSampleRate > 0,
              let format = AVAudioFormat(commonFormat: .pcmFormatFloat32, sampleRate: hardware.mSampleRate, channels: 1, interleaved: false),
              set(kAudioUnitProperty_StreamFormat, kAudioUnitScope_Output, 1, format.streamDescription.pointee),
              let buffer = AVAudioPCMBuffer(pcmFormat: format, frameCapacity: 16384),
              let resampler = Resampler(from: format)
        else {
            AudioComponentInstanceDispose(unit)
            throw RecorderError.noInput
        }
        let callback = AURenderCallbackStruct(inputProc: { refCon, flags, time, bus, frames, _ in
            Unmanaged<Session>.fromOpaque(refCon).takeUnretainedValue().render(flags, time, bus, frames)
        }, inputProcRefCon: Unmanaged.passUnretained(self).toOpaque())
        queue.sync {
            self.resampler = resampler
            meter = LevelMeter(sampleRate: format.sampleRate)
        }
        self.buffer = buffer
        self.unit = unit
        guard set(kAudioOutputUnitProperty_SetInputCallback, kAudioUnitScope_Global, 0, callback),
              AudioUnitInitialize(unit) == noErr, AudioOutputUnitStart(unit) == noErr else {
            AudioComponentInstanceDispose(unit)
            self.unit = nil
            self.buffer = nil
            queue.sync { self.resampler = nil }
            throw RecorderError.noInput
        }
    }

    func recent(seconds: Double) -> [Float] {
        let count = Int(seconds * Double(ASREngine.sampleRate))
        return lock.withLock { Array(samples.suffix(count)) }
    }

    /// Everything recorded, including chunks still being converted; nothing is added after this.
    func finish() -> [Float] {
        queue.sync {}
        return lock.withLock {
            stopped = true
            return samples
        }
    }

    /// On the control queue, after `open`.
    func close() {
        if let unit {
            AudioOutputUnitStop(unit)
            AudioUnitUninitialize(unit)
            AudioComponentInstanceDispose(unit)
        }
        unit = nil
        queue.sync { resampler = nil }
        buffer = nil
    }

    /// On the audio thread: pulls the new frames and hands a copy to the queue.
    private func render(_ flags: UnsafeMutablePointer<AudioUnitRenderActionFlags>, _ time: UnsafePointer<AudioTimeStamp>,
                        _ bus: UInt32, _ frames: UInt32) -> OSStatus {
        guard let unit, let buffer, frames <= buffer.frameCapacity else { return noErr }
        buffer.frameLength = frames
        let list = buffer.mutableAudioBufferList
        list.pointee.mBuffers.mDataByteSize = frames * 4
        let status = AudioUnitRender(unit, flags, time, bus, frames, list)
        guard status == noErr, let data = buffer.floatChannelData?[0] else { return status }
        let chunk = Array(UnsafeBufferPointer(start: data, count: Int(frames)))
        queue.async { [self] in process(chunk) }
        return noErr
    }

    private func process(_ chunk: [Float]) {
        guard !isStopped else { return }
        for level in meter.add(chunk) { owner?.level(level) }
        guard let converted = resampler?.convert(chunk), !converted.isEmpty else { return }
        lock.withLock { if !stopped { samples.append(contentsOf: converted) } }
    }
}

/// Loudness for the waveform: one 0...1 value per 0.1 s of audio, however the device chunks it
/// (AUHAL hands over ~10 ms at a time, AVAudioEngine ~100 ms).
struct LevelMeter {
    let window: Int
    private var energy: Float = 0
    private var counted = 0

    init(sampleRate: Double) {
        window = max(1, Int(sampleRate / 10))
    }

    /// The levels of the 0.1 s windows this chunk completes.
    mutating func add(_ chunk: [Float]) -> [Float] {
        var levels: [Float] = []
        for x in chunk {
            energy += x * x
            counted += 1
            if counted == window {
                let rms = sqrt(energy / Float(counted))
                levels.append(max(0, min(1, (20 * log10(max(rms, 1e-6)) + 55) / 45)))
                energy = 0
                counted = 0
            }
        }
        return levels
    }
}

/// Converts a stream of mono chunks at the device's rate to 16 kHz for SenseVoice. The converter keeps
/// its filter state from one chunk to the next, so there are no clicks at the seams.
final class Resampler {
    private static let target = AVAudioFormat(commonFormat: .pcmFormatFloat32, sampleRate: Double(ASREngine.sampleRate),
                                              channels: 1, interleaved: false)!
    private let input: AVAudioFormat
    private let converter: AVAudioConverter

    init?(from input: AVAudioFormat) {
        guard let converter = AVAudioConverter(from: input, to: Self.target) else { return nil }
        self.input = input
        self.converter = converter
    }

    func convert(_ chunk: [Float]) -> [Float] {
        guard !chunk.isEmpty, let buffer = AVAudioPCMBuffer(pcmFormat: input, frameCapacity: AVAudioFrameCount(chunk.count)) else { return [] }
        buffer.frameLength = AVAudioFrameCount(chunk.count)
        chunk.withUnsafeBufferPointer { buffer.floatChannelData![0].update(from: $0.baseAddress!, count: chunk.count) }
        let capacity = AVAudioFrameCount(Double(chunk.count) * Self.target.sampleRate / input.sampleRate) + 64
        guard let out = AVAudioPCMBuffer(pcmFormat: Self.target, frameCapacity: capacity) else { return [] }
        var supplied = false
        var error: NSError?
        converter.convert(to: out, error: &error) { _, status in
            if supplied {
                status.pointee = .noDataNow   // keep the resampler's state for the next chunk
                return nil
            }
            supplied = true
            status.pointee = .haveData
            return buffer
        }
        guard error == nil, let data = out.floatChannelData?[0] else { return [] }
        return Array(UnsafeBufferPointer(start: data, count: Int(out.frameLength)))
    }
}

enum AudioFile {
    /// Reads any audio file AVFoundation understands as 16 kHz mono floats (for --transcribe).
    static func load16kMono(_ url: URL) throws -> [Float] {
        let file = try AVAudioFile(forReading: url)
        let target = AVAudioFormat(commonFormat: .pcmFormatFloat32, sampleRate: Double(ASREngine.sampleRate),
                                   channels: 1, interleaved: false)!
        guard let input = AVAudioPCMBuffer(pcmFormat: file.processingFormat, frameCapacity: AVAudioFrameCount(file.length)),
              let converter = AVAudioConverter(from: file.processingFormat, to: target) else { return [] }
        try file.read(into: input)
        let capacity = AVAudioFrameCount(Double(input.frameLength) * target.sampleRate / file.processingFormat.sampleRate) + 1024
        guard let out = AVAudioPCMBuffer(pcmFormat: target, frameCapacity: capacity) else { return [] }
        var supplied = false
        var error: NSError?
        converter.convert(to: out, error: &error) { _, status in
            if supplied { status.pointee = .endOfStream; return nil }
            supplied = true
            status.pointee = .haveData
            return input
        }
        if let error { throw error }
        return Array(UnsafeBufferPointer(start: out.floatChannelData![0], count: Int(out.frameLength)))
    }

    /// 16-bit PCM WAV at 16 kHz mono.
    static func wav(_ samples: [Float]) -> Data {
        let rate = UInt32(ASREngine.sampleRate)
        var data = Data()
        func put<T: FixedWidthInteger>(_ value: T) { withUnsafeBytes(of: value.littleEndian) { data.append(contentsOf: $0) } }
        data.append(contentsOf: Array("RIFF".utf8)); put(UInt32(36 + samples.count * 2))
        data.append(contentsOf: Array("WAVEfmt ".utf8)); put(UInt32(16)); put(UInt16(1)); put(UInt16(1))
        put(rate); put(rate * 2); put(UInt16(2)); put(UInt16(16))
        data.append(contentsOf: Array("data".utf8)); put(UInt32(samples.count * 2))
        for sample in samples { put(Int16(max(-1, min(1, sample)) * Float(Int16.max))) }
        return data
    }
}

/// Optional copies of dictations, for comparing recognizers on real speech: each one is a WAV plus a
/// JSON file with what SenseVoice heard, in ~/Library/Application Support/Cadabra/Recordings
/// (owner-only). Off by default; nothing here ever leaves the Mac.
enum RecordingArchive {
    static let directory = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
        .appendingPathComponent("Cadabra/Recordings")

    static func save(_ samples: [Float], recognized: String, corrected: String?, typed: String,
                     language: Language) {
        DispatchQueue.global(qos: .utility).async {
            let formatter = DateFormatter()
            formatter.locale = Locale(identifier: "en_US_POSIX")
            formatter.dateFormat = "yyyy-MM-dd_HHmmss"
            let base = directory.appendingPathComponent(formatter.string(from: Date()))
            var info: [String: Any] = ["recognized": recognized, "typed": typed,
                                       "language": language.rawValue,
                                       "duration": Double(samples.count) / Double(ASREngine.sampleRate)]
            if let corrected { info["corrected"] = corrected }
            do {
                try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true,
                                                        attributes: [.posixPermissions: 0o700])
                for (data, ext) in [(AudioFile.wav(samples), "wav"),
                                    (try JSONSerialization.data(withJSONObject: info, options: [.prettyPrinted, .sortedKeys]), "json")] {
                    let url = base.appendingPathExtension(ext)
                    try data.write(to: url)
                    try FileManager.default.setAttributes([.posixPermissions: 0o600], ofItemAtPath: url.path)
                }
            } catch {
                NSLog("Cadabra: could not save recording: \(error)")
            }
        }
    }
}
