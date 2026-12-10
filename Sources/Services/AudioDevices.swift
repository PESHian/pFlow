import CoreAudio
import Foundation

enum AudioDevices {
    static let system = AudioObjectID(kAudioObjectSystemObject)
    static func address(_ selector: AudioObjectPropertySelector) -> AudioObjectPropertyAddress {
        AudioObjectPropertyAddress(mSelector: selector, mScope: kAudioObjectPropertyScopeGlobal,
                                   mElement: kAudioObjectPropertyElementMain)
    }

    private static func read<Value>(_ initial: Value, from object: AudioObjectID,
                                    selector: AudioObjectPropertySelector) -> Value? {
        var property = address(selector)
        var count = UInt32(MemoryLayout<Value>.size)
        var result = initial
        let status = withUnsafeMutablePointer(to: &result) {
            AudioObjectGetPropertyData(object, &property, 0, nil, &count, $0)
        }
        return status == noErr ? result : nil
    }

    static func defaultInputDeviceID() -> AudioDeviceID? {
        read(AudioDeviceID(0), from: system, selector: kAudioHardwarePropertyDefaultInputDevice)
    }
    static func name(for deviceID: AudioDeviceID) -> String? {
        // CoreAudio transfers ownership of a CF-valued property to the caller.
        let owned: Unmanaged<CFString>?? = read(nil as Unmanaged<CFString>?, from: deviceID,
                                              selector: kAudioObjectPropertyName)
        return owned.flatMap { $0 }.map { $0.takeRetainedValue() as String }
    }
    static func defaultInputName() -> String? { defaultInputDeviceID().flatMap(name(for:)) }
}

final class DefaultInputObserver {
    private var registration: AudioObjectPropertyListenerBlock?
    private var previous: String?
    private var property = AudioDevices.address(kAudioHardwarePropertyDefaultInputDevice)

    func start(onChange: @escaping (String?) -> Void) {
        stop()
        previous = AudioDevices.defaultInputName()
        let callback: AudioObjectPropertyListenerBlock = { [weak self] _, _ in
            guard let owner = self else { return }
            let current = AudioDevices.defaultInputName()
            if current != owner.previous {
                owner.previous = current
                onChange(current)
            }
        }
        if AudioObjectAddPropertyListenerBlock(AudioDevices.system, &property, DispatchQueue.main, callback) == noErr {
            registration = callback
        }
    }
    func stop() {
        if let callback = registration {
            AudioObjectRemovePropertyListenerBlock(AudioDevices.system, &property, DispatchQueue.main, callback)
            registration = nil
        }
    }
    deinit { stop() }
}
