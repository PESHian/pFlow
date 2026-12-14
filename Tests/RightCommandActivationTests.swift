import XCTest
@testable import PFlow

final class RightCommandActivationTests: XCTestCase {
    func testReleaseRecoveryKeepsRecordingWhileCommandIsHeld() {
        var a = RightCommandActivation()
        XCTAssertEqual(a.press(at: 0), [.start])
        for time in [0.08, 0.3, 1.0, 3.0] {
            XCTAssertEqual(a.recoverRelease(keyIsDown: true, at: time), [])
            XCTAssertEqual(a.state, .recording)
            XCTAssertTrue(a.isDown)
        }
        XCTAssertEqual(a.release(at: 3.1), [.waitToStop])
        XCTAssertEqual(a.expireStopWait(at: 3.42), [.finish])
    }

    func testReleaseRecoveryStartsStopWaitThenFinishes() {
        var a = RightCommandActivation()
        _ = a.press(at: 0)
        XCTAssertEqual(a.recoverRelease(keyIsDown: false, at: 2), [.waitToStop])
        XCTAssertFalse(a.isDown)
        XCTAssertEqual(a.recoverRelease(keyIsDown: false, at: 2.1), [])
        XCTAssertEqual(a.release(at: 2.2), [])
        XCTAssertEqual(a.expireStopWait(at: 2.32), [.finish])
    }

    func testRightReleaseStartsStopWaitWhenLeftCommandRemainsDown() {
        var a = RightCommandActivation()
        _ = a.press(at: 0)
        XCTAssertEqual(a.recoverRelease(keyIsDown: true, at: 2), [])
        XCTAssertEqual(a.release(at: 2.1), [.waitToStop])
        XCTAssertEqual(a.expireStopWait(at: 2.42), [.finish])
    }

    func testExternalContinuousStopAllowsNextHold() {
        var a = RightCommandActivation()
        _ = a.press(at: 0)
        _ = a.release(at: 0.1)
        _ = a.press(at: 0.2)
        _ = a.release(at: 0.3)
        a.reconcileIdle(isBusy: false)
        XCTAssertEqual(a.press(at: 1), [.start])
    }

    func testReconciliationKeepsPhysicalKeyLatch() {
        var a = RightCommandActivation()
        _ = a.press(at: 0)
        _ = a.interrupt()
        a.reconcileIdle(isBusy: false)
        XCTAssertEqual(a.press(at: 0.1), [])
        _ = a.release(at: 0.2)
        XCTAssertEqual(a.press(at: 1), [.start])
    }

    func testRightCommandPress() {
        XCTAssertEqual(ActivationKey.rightCommand.transition(keyCode: 54, flags: 0x100010), true)
    }

    func testRightReleaseWhileLeftRemainsHeld() {
        XCTAssertEqual(ActivationKey.rightCommand.transition(keyCode: 54, flags: 0x100008), false)
    }

    func testLeftCommandNeverActivates() {
        XCTAssertNil(ActivationKey.rightCommand.transition(keyCode: 55, flags: 0x100008))
        XCTAssertNil(ActivationKey.rightCommand.transition(keyCode: 55, flags: 0x100018))
    }

    func testRightWithBothCommandsHeld() {
        XCTAssertEqual(ActivationKey.rightCommand.transition(keyCode: 54, flags: 0x100018), true)
    }

    func testHoldReleaseWaitsThenFinishes() {
        var a = RightCommandActivation()
        XCTAssertEqual(a.press(at: 0), [.start])
        XCTAssertEqual(a.state, .recording)
        XCTAssertEqual(a.release(at: 2), [.waitToStop])
        XCTAssertEqual(a.state, .waitingToStop)
        XCTAssertEqual(a.expireStopWait(at: 2.2), [])
        XCTAssertEqual(a.expireStopWait(at: 2.31), [.finish])
        XCTAssertEqual(a.state, .processing)
        a.beginInsertion()
        XCTAssertEqual(a.state, .inserting)
        a.complete()
        XCTAssertEqual(a.state, .idle)
    }

    func testDoubleTapEntersContinuousAndStopTapFinishes() {
        var a = RightCommandActivation()
        XCTAssertEqual(a.press(at: 0), [.start])
        XCTAssertEqual(a.release(at: 0.1), [.waitToStop])
        XCTAssertEqual(a.press(at: 0.25), [.continueTake])
        XCTAssertEqual(a.state, .continuous)
        XCTAssertEqual(a.release(at: 0.3), [])
        XCTAssertEqual(a.expireStopWait(at: 1), [])
        XCTAssertEqual(a.press(at: 2), [])
        XCTAssertEqual(a.release(at: 2.1), [.waitToStop])
        XCTAssertEqual(a.expireStopWait(at: 2.42), [.finish])
    }

    func testRePressAfterHoldInsideStopWaitContinuesSameTake() {
        var a = RightCommandActivation()
        XCTAssertEqual(a.press(at: 0), [.start])
        XCTAssertEqual(a.release(at: 0.8), [.waitToStop])
        XCTAssertEqual(a.press(at: 0.95), [.continueTake])
        XCTAssertEqual(a.state, .recording)
        XCTAssertEqual(a.release(at: 1.5), [.waitToStop])
        XCTAssertEqual(a.expireStopWait(at: 1.82), [.finish])
    }

    func testShortSoloTapUnderMinimumDiscardsAndDoesNothing() {
        var a = RightCommandActivation()
        _ = a.press(at: 0)
        XCTAssertEqual(a.release(at: 0.12), [.waitToStop])
        XCTAssertEqual(a.expireStopWait(at: 0.25), [])
        XCTAssertEqual(a.expireStopWait(at: 0.44), [.discardTooShort])
        XCTAssertEqual(a.state, .idle)
        XCTAssertEqual(a.expireStopWait(at: 0.9), [])
    }

    func testPressWhileProcessingOrInsertingIsIgnored() {
        var a = RightCommandActivation()
        _ = a.press(at: 0)
        _ = a.release(at: 1)
        _ = a.expireStopWait(at: 1.32)
        XCTAssertEqual(a.state, .processing)
        XCTAssertEqual(a.press(at: 1.5), [])
        XCTAssertFalse(a.isDown)
        a.beginInsertion()
        XCTAssertEqual(a.press(at: 1.7), [])
        XCTAssertFalse(a.isDown)
    }

    func testShortcutCancelsAndCannotRestartBeforeRelease() {
        var a = RightCommandActivation()
        _ = a.press(at: 0)
        XCTAssertEqual(a.interrupt(), [.cancel])
        XCTAssertEqual(a.press(at: 0.1), [])
        XCTAssertEqual(a.release(at: 0.2), [])
        XCTAssertEqual(a.press(at: 1), [.start])
    }

    func testLostReleaseReset() {
        var a = RightCommandActivation()
        _ = a.press(at: 0)
        a.reset()
        XCTAssertFalse(a.isDown)
        XCTAssertEqual(a.state, .idle)
        XCTAssertEqual(a.press(at: 2), [.start])
    }

    func testStalePressAfterShortTapStartsFresh() {
        var a = RightCommandActivation()
        _ = a.press(at: 0)
        _ = a.release(at: 0.1)
        XCTAssertEqual(a.press(at: 0.5), [.discardTooShort, .start])
        XCTAssertEqual(a.state, .recording)
    }
}
