/// Reads of a long recording's pieces, kept from one recognition to the next. While talking, the recording is
/// recognized again every 0.8 s from its start (the words typed into the field are edited in place), and a long
/// one is read in pieces at most 12 s long, cut at quiet moments (core/src/pieces.rs). Each cut depends only on
/// the audio before it, so once the recording has grown past a piece, that piece (the same samples) reads the
/// same every time: it is read once. Each recognition then reads only the last piece and the window around the
/// last cut, however long the talk has gone on; the result is the same as reading everything again.
struct ReadCache<Value> {
    struct Key: Hashable {
        let range: Range<Int>
        /// What else the read depends on (language, hotwords, word memory).
        let context: [String]
    }

    private var kept: [Key: (samples: [Float], value: Value)] = [:]
    private var used: [Key: (samples: [Float], value: Value)] = [:]
    /// Reads answered from what was kept, in the last recognition.
    private(set) var hits = 0

    /// Starts a recognition: what the last one read stays available to it.
    mutating func begin() {
        used = [:]
        hits = 0
    }

    /// The read of `samples` (a piece, by its place in the recording), kept from the last recognition when those
    /// were the very same samples, else read now.
    mutating func value(_ samples: ArraySlice<Float>, context: [String], read: ([Float]) throws -> Value) rethrows -> Value {
        let key = Key(range: samples.indices, context: context)
        if let old = kept[key], old.samples.elementsEqual(samples) {
            used[key] = old
            hits += 1
            return old.value
        }
        let copy = Array(samples)
        let value = try read(copy)
        used[key] = (copy, value)
        return value
    }

    /// Ends a recognition: only its reads are kept, so the cache holds one recording at most.
    mutating func end() { kept = used }

    var count: Int { kept.count }
}
