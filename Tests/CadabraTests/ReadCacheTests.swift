import Testing
@testable import Cadabra

/// Pieces of a growing recording are read once (see `ReadCache`): only while they are the very same samples.
struct ReadCacheTests {
    let audio: [Float] = (0..<100).map { Float($0) / 100 }

    @Test func theSameSamplesAreReadOnce() {
        var cache = ReadCache<Int>()
        var reads = 0
        for _ in 0..<3 {
            cache.begin()
            #expect(cache.value(audio[0..<40], context: ["auto"]) { _ in reads += 1; return 7 } == 7)
            cache.end()
        }
        #expect(reads == 1)
        #expect(cache.hits == 1)
    }

    @Test func otherSamplesInTheSamePlaceAreReadAgain() {
        var cache = ReadCache<Int>()
        cache.begin(); _ = cache.value(audio[0..<40], context: []) { _ in 1 }; cache.end()
        var other = audio
        other[10] = 0.5   // a new recording
        cache.begin()
        #expect(cache.value(other[0..<40], context: []) { _ in 2 } == 2)
        #expect(cache.hits == 0)
        cache.end()
    }

    @Test func aReadInAnotherPlaceOrWithOtherHotwordsIsNotReused() {
        var cache = ReadCache<Int>()
        cache.begin(); _ = cache.value(audio[0..<40], context: ["auto"]) { _ in 1 }; cache.end()
        cache.begin()
        #expect(cache.value(audio[0..<41], context: ["auto"]) { _ in 2 } == 2)   // the piece grew
        #expect(cache.value(audio[0..<40], context: ["auto", "Cadabra"]) { _ in 3 } == 3)
        #expect(cache.hits == 0)
        cache.end()
    }

    @Test func readsTheLastRecognitionDidntUseAreDropped() {
        var cache = ReadCache<Int>()
        cache.begin()
        _ = cache.value(audio[0..<40], context: []) { _ in 1 }
        _ = cache.value(audio[40..<80], context: []) { _ in 2 }
        cache.end()
        #expect(cache.count == 2)
        cache.begin(); _ = cache.value(audio[0..<40], context: []) { _ in 9 }; cache.end()
        #expect(cache.count == 1)
        var reads = 0
        cache.begin(); _ = cache.value(audio[40..<80], context: []) { _ in reads += 1; return 2 }; cache.end()
        #expect(reads == 1)
    }

    @Test func aFailedReadIsntKept() {
        struct Failed: Error {}
        var cache = ReadCache<Int>()
        cache.begin()
        #expect(throws: Failed.self) { try cache.value(audio[0..<40], context: []) { _ in throw Failed() } }
        cache.end()
        #expect(cache.count == 0)
    }
}
