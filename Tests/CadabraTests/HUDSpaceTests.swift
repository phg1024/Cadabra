import AppKit
import Testing
@testable import Cadabra

@MainActor
@Suite struct HUDSpaceTests {
    @Test func aBarOffTheActiveSpaceIsReplacedByANewWindow() {
        // The bar's window was made before an app went full screen: it isn't on that app's space, and
        // ordering it in there shows nothing.
        let old = HUDController.makeWindow()
        let fresh = HUDController.makeWindow()
        let got = HUDController.onActiveSpace(old, isOnActiveSpace: { _ in false }, make: { fresh })
        #expect(got === fresh)
        #expect(!old.isVisible)
    }

    @Test func aBarOnTheActiveSpaceStays() {
        let panel = HUDController.makeWindow()
        var made = false
        let got = HUDController.onActiveSpace(panel, isOnActiveSpace: { _ in true }, make: { made = true; return nil })
        #expect(got == nil)
        #expect(!made)
    }

    @Test func theBarsWindowGoesOnEverySpaceAndOverFullScreenApps() {
        let behavior = HUDController.makeWindow().collectionBehavior
        #expect(behavior.contains(.canJoinAllSpaces))
        #expect(behavior.contains(.fullScreenAuxiliary))
    }
}
