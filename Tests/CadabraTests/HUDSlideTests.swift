import AppKit
import Testing
@testable import Cadabra

@MainActor
@Suite struct HUDSlideTests {
    @Test func theBarReallyMoves() async throws {
        // A window's animator ignores setFrameOrigin: the bar stayed where it was while its box grew.
        let panel = NSPanel(contentRect: NSRect(x: 100, y: 100, width: 200, height: 50),
                            styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: false)
        HUDController.slide(panel, to: NSPoint(x: 100, y: 300))
        for _ in 0..<40 where panel.frame.origin.y != 300 { try await Task.sleep(nanoseconds: 25_000_000) }
        #expect(panel.frame.origin == NSPoint(x: 100, y: 300))
        #expect(panel.frame.size == NSSize(width: 200, height: 50))
    }
}
