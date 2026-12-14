import Cocoa
import InputMethodKit

// Lean keyboard-type input method for pFlow live words at the cursor (L1-L8).
// Shows replaceable marked text only; never commits live words, never reads the field back,
// and clears marked text before any key or click acts untouched.
let info = Bundle.main.infoDictionary ?? [:]
let server = IMKServer(name: info["InputMethodConnectionName"] as? String, bundleIdentifier: Bundle.main.bundleIdentifier)
_ = server
Link.shared.start()
NSApplication.shared.run()
