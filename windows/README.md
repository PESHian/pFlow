# pFlow by Pesh for Windows

Native WPF application for x64 (Intel/AMD), ARM64, and x86 Windows. Download [pFlow Setup 2026.1.63](https://github.com/PESHian/pFlow/releases/download/pflow-desktop-2026.12.15/pFlow-Setup-2026.1.63.exe) and double-click it. Windows starts with Whisper Base on a new PC. It works offline. Choose another listener in Settings to download it. Updates keep your listener when it is available. Run the full installer to add live words at the cursor. Windows will ask for permission. This download is unsigned. The installer chooses the native OS architecture even from an emulated or 32-bit shell. It requires Windows 10 1607+ or Windows 11; Microsoft supports .NET 10 on the listed Windows 10 LTSC/Enterprise editions. Older Windows/ARM32 is unsupported. The Mac source and notices remain intact above this directory.

Choose Right Ctrl, F8–F12, or Right Windows in Settings → Shortcut → Activation key. The choice is saved and takes effect immediately. Hold the chosen key to record; release to process and insert. Double-tap within 300 ms for continuous recording. Tap again to stop. Shortcuts with the chosen key cancel recording and pass through. An already-held modifier keeps the shortcut available without starting dictation. Left Windows remains available for ordinary shortcuts.

The app runs in the tray. Right-click its icon near the clock to open Settings. Drag the capsule to move it. Use Center capsule at bottom to put it back. Settings and History stay in `%LOCALAPPDATA%\pFlow`. If all listeners fail and there are no live words to save, pFlow can keep up to three recordings until you retry successfully, delete them or quit. A crash can leave audio until the next launch. History contains sensitive dictation; delete entries when no longer needed.

The current source packages Whisper Base for live words and offline dictation. You can choose Whisper Small or, on x64 and ARM64, Parakeet v3 in Settings. Optional speech files stay in `%LOCALAPPDATA%\pFlow\Listeners` across upgrades. The first update from an older version may still carry its bundled models. The tray icon is the Pesh talking-pig mark, head and sound waves, cropped to fill its frame (`Assets/TrayOnDark.ico` / `TrayOnLight.ico`, 16-48 px, picked by the taskbar DPI and theme; at 16-24 px the waves are two clean arcs; `scripts/tray-icons.py` builds them from `Assets/Pesh.ico`, the original app icon). Settings pages scroll by pixel in proportion to the wheel delta (`SmoothScroll.cs`). Settings → Troubleshooting → Troubleshooting log is off until the person turns it on (an update keeps it off); while off, pFlow writes no log anywhere. While on, it keeps step lines (never dictated words, field text, titles, paths or the clipboard) in `%LOCALAPPDATA%\pFlow\Logs`, 1 MB plus one older file, and Save log… writes them after the PC facts the old diagnostic report had (version, Windows build, processor, memory, displays, keyboard layouts, speech model files, settings) and before what the last takes did (live windows, typing writes, why typing stopped) to one text file; the save dialog opens in Downloads. Turning it off deletes the log. Model downloads validate both size and SHA-256. On launch, a private child process verifies and loads the speech model in the background. Its checked file stays locked against writes or replacement while loaded. Subsequent dictations reuse it; cancellation stops the owned worker and the next recording can restart it. Short clips use a smaller audio context that still covers every sample plus at least two seconds; longer clips keep the full context. Live words show directly at the cursor via pFlow's speech-category Text Services Framework text service (`windows/PFlow.TextService/`) while talking, falling back to pFlow's preview window when an app cannot accept live composition, and clearing cleanly before the finished text is pasted once when you stop. No account, telemetry, browser interface, external API key, or cloud inference is used.

Report templates with their own sections need 64-bit Windows. On 32-bit Windows, that control and the text-model download are unavailable; dictation, cleanup, dictionary, and full-narrative templates remain usable. The section sorting uses a separate local text model: Qwen3-4B Q4_K_M (2.5 GB, Apache 2.0) through llama.cpp b11716 on the CPU. It selects complete source sentences for the saved sections and does not invent missing details; full narrative keeps the entire source. This differs from the Mac's free-form model-written summaries. Dictation cleanup is rule-based and English only: it removes filler words and adjacent repeated words and fixes capitals and spacing right away; other language presets keep their recognized words. The AI cleanup switch of 0.1.19-0.1.24 was removed in 0.1.25 (the owner found the model's punctuation poor and slow in real use); a saved settings file that still has it is read without it. Model failures leave dictation available. Windows AI APIs were not usable on the detected virtual ARM64 hardware, so Apple AI and Windows AI are not used.

Dictionary and template JSON use the Mac camel-case fields. Mac UserDefaults and SwiftData files are not portable Windows files; export JSON arrays before importing them into the Windows settings document. Windows does not read or migrate the Mac installation automatically.

Insertion checks the original app, focused field, selection, and text. Password fields are excluded whenever pFlow can see the field (a Chromium box still hidden behind its placeholder pane at insert time is typed into without a check, as 0.1.19 did). Unsupported accessibility providers, changed focus, changed text, or blocked elevated apps leave the transcript in History. pFlow pastes once and restores the clipboard unless you asked to keep the words or copied something else. It does not retry an uncertain paste. Physical focus can still change after the last Windows check. Remote Desktop, virtual machine viewers and elevated apps get a Copy card. Every clipboard write pFlow makes (the paste, the card's Copy, Copy dictation to clipboard) is marked so Windows clipboard history and the cloud clipboard leave it out; the person's own clipboard comes back unmarked.

## Build

Install .NET 10 SDK, CMake, and Visual Studio C++ build tools for the target architecture on Windows. Run `scripts/build-windows.ps1`. The script detects the OS architecture, builds a CPU-only engine from the checksum-pinned source, and publishes the matching self-contained WPF app. Without `-Release` that app is pFlow Dev (`pFlowDev.exe`), a test build that runs beside an installed pFlow and never touches it: its settings and History live in `%LOCALAPPDATA%\pFlow Dev`, its sign-in entry is "pFlow by Pesh (Dev)", and it never registers itself in Installed apps, takes over another pFlow or installs an update. `-Release` builds pFlow itself; only release builds can be packaged (`scripts/package-universal.py` refuses any other). `scripts/install-windows.ps1` installs a published directory for the current user. New installs open pFlow at login by default. Turn this off in Settings. Updates keep the existing choice.

Core checks: `dotnet run --project windows/PFlow.Tests -c Release`.

Windows integration, physical microphone, hotkeys, keyboard mapping, clipboard, target apps, and login behavior must be recorded as tested or unverified in the build ledger. A Linux cross-build is not a Windows runtime test.

Unsupported fields keep recording usable and save the result to History. They receive no inserted text or clipboard change, even if focus moves later. Password fields pFlow can see still block recording. Click the waveform to record or stop without the hotkey; drag it to move the capsule. Speech language is a fixed preset, starting with English. Older automatic settings become English; choose another preset in Settings when needed.

Settings follows the Mac layout: the original Pesh artwork, Dark/Light/System segments, four gradient color cards, Wave/Lines previews and icon navigation rows. Custom Accent and Wave blend colors persist separately from the selected preset. The native Windows color chooser is used. The window keeps Windows title-bar controls.

The Windows app and Start shortcut use the speaking-pig icon. The recording capsule matches the Mac at 70 by 22 logical pixels, with its 46 by 14 waveform drawn exactly as the Appearance picker draws Wave and Lines, defaults to the focused display's bottom center, and saves a dragged position. Right-click it for Center at bottom. Its filled waveform uses elapsed-time interpolation between display frames. Smooth animation has not passed on the test VM: Windows compositor waits limit it to about 5 frames per second. Successive dictations add only needed spaces at the caret; selected replacements and paragraphs are preserved. Whisper segment line wraps are joined before conservative paragraph grouping.

Latency checks on the Windows ARM64 VM: fictional short and medium recognition took 0.68–0.72 seconds, a longer phrase 1.55 seconds, and an extended narration 4.73 seconds. Matching CLI baselines were 2.99–4.91 seconds and 6.80 seconds for the extended clip. The complete warm pipeline inserted a fictional sentence into Notepad in 0.76 seconds, excluding real microphone/key release; one earlier run exceeded six seconds before stage-level output was added, so this is not a universal deadline. Local last-processing-times.json stores only the last run’s numeric stage timings, without words, audio, paths or app names.

Templates start empty. Create and name your own templates, then edit and save their JSON sections. A one-time update removes only unchanged legacy examples; edited examples and custom templates stay. The original settings file is kept as settings-before-custom-templates.json before migration.

Public Windows downloads include Whisper and omit the optional Qwen weights to fit GitHub release assets. Download Qwen from Settings if needed. Release symbols and personal build paths are excluded. Usage statistics show four totals, seven calendar days, recent active days, and all-time apps; legacy words without timing do not inflate speaking pace.

This version passed tests on Windows ARM64. Two other Windows PCs worked for the tester. Their architectures are unknown. Native x64 and x86 runs remain unverified for this version.

Choose Check for updates from the tray or Settings, then Install and restart. Updates use a signed release feed, checked downloads, your native Windows architecture, and the existing model files. Installation is blocked while dictation or clipboard restoration is active. Use full Setup for the first install. See [release update publishing](../updates/README.md).

### Learn an activation key

In Settings > Shortcut choose **Press a key**, then press and release one key.
This supports standard Windows keyboard events, including Right Alt, either
Ctrl, Menu/App, app-launch buttons, F1–F24, and keys reported by a vehicle keypad.
The chosen key's standalone action becomes dictation. Shortcut combinations
remain available. Escape is reserved for cancellation. Key selection pauses
activation, rejects a multi-key chord, and keeps the old key if canceled or if
saving fails. It saves physical scan/extended identity for custom keys, rather
than recording a stream of typed keys.

Fn has no standard virtual-key code. This learner receives keyboard-hook events;
it does not subscribe to the separate, OEM-dependent system-button interface.
Some Fn buttons therefore cannot be learned. No manufacturer driver is installed.
See [Microsoft's Fn hardware guidance](https://learn.microsoft.com/en-us/windows/apps/design/accessibility/system-button-narration).

Physical Fn, vehicle App buttons, and AltGr behavior on each international
keyboard need hardware testing. Synthetic/native sequence checks do not prove
that a particular keyboard or OEM driver sends the same events.

Known issues, being fixed:

- General notes works after the text model is downloaded and turned on in Settings (64-bit Windows).
- Windows Terminal uses Ctrl+Shift+V, Git Bash (mintty) uses Shift+Insert and an identified xterm input in VS Code, Cursor, VSCodium or Windsurf uses Ctrl+V. Other recognized consoles use the Copy card. Terminal pastes are one line without Enter. History keeps paragraphs. Programs can intercept shortcuts and pFlow cannot detect changed bindings or confirm receipt. Windows Terminal may ask before a large paste. Ordinary sudo and ssh prompts can look like normal input and receive the words. Reported password fields suppress the draft and automatic paste.
- Live words at the cursor require one-time administrator setup during installation; without it, or in strict AppContainer Store apps, recognized terminals, or when text is selected, pFlow shows live words in its backup preview window instead.
