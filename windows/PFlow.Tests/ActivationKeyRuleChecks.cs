using PFlow.Core;

// W2 (0.1.29): which keys can be the activation key. One rule (ActivationKeys.Refusal) for the Settings list, for
// "Press a key" and for a saved key; Right Alt only where no keyboard layout has AltGr; a saved Right Alt on such a
// PC moves to Right Windows with a note Settings shows once. Fictional settings only, in a temporary folder.
internal static class ActivationKeyRuleChecks
{
    public static void Run()
    {
        int passed = 0;
        void Check(string label, bool value) { if (!value) throw new Exception("FAIL: " + label); passed++; Console.WriteLine("PASS: " + label); }
        static IEnumerable<uint> Span(uint first, uint last) { for (uint key = first; key <= last; key++) yield return key; }
        const string types = "That key types. Press one that doesn't, like Right Ctrl or an F key.";
        const string moves = "That key moves the cursor or edits text. Press another key.";
        const string language = "That key switches the typing language or input method. Press another key.";
        const string altGr = "A keyboard layout on this PC uses Right Alt as AltGr to type symbols like @ and €. Press another key.";
        var refused = new (string Name, uint[] Keys, string Why)[] {
            ("letters", [.. Span(0x41, 0x5A)], types), ("digits", [.. Span(0x30, 0x39)], types),
            ("punctuation and OEM keys", [.. Span(0xBA, 0xC2), .. Span(0xDB, 0xDF), 0xE1, 0xE2, 0xE4, .. Span(0x92, 0x96)], types),
            ("Space, Enter, Tab and Backspace", [0x20, 0x0D, 0x09, 0x08], types),
            ("numpad keys", [.. Span(0x60, 0x6F), 0x0C], types), ("typed Unicode", [0xE7], types),
            ("Delete and Insert", [0x2E, 0x2D], moves), ("arrows", [.. Span(0x25, 0x28)], moves),
            ("Home, End, Page Up and Page Down", [0x24, 0x23, 0x21, 0x22], moves),
            ("Caps Lock", [0x14], "Caps Lock turns capitals on and off. Press another key."),
            ("Num Lock", [0x90], "Num Lock switches the number keys. Press another key."),
            ("both Shifts", [0xA0, 0xA1], "Shift types capitals and is part of many shortcuts. Press another key."),
            ("Left Windows", [0x5B], "Windows uses Left Windows for Start and its shortcuts. Press another key."),
            ("IME keys: Kana/Hangul, Junja, Final, Kanji/Hanja, IME on and off, Convert, Nonconvert, Accept, Mode change, the input method's own key, Japanese OEM keys",
                [.. Span(0x15, 0x1A), .. Span(0x1C, 0x1F), 0xE5, .. Span(0xF0, 0xF5)], language),
            ("browser keys", [.. Span(0xA6, 0xAC)], "That key controls the web browser. Press another key."),
            ("volume keys", [.. Span(0xAD, 0xAF)], "That key controls the sound. Press another key."),
            ("media keys", [.. Span(0xB0, 0xB3)], "That key controls music and video. Press another key."),
            ("Print Screen", [0x2C], "Windows uses Print Screen for screenshots. Press another key."),
            ("Sleep", [0x5F], "That key puts the PC to sleep. Press another key."),
            ("Escape", [0x1B], "Escape cancels dialogs and key selection, so it can't start dictation. Press another key."),
            ("mouse buttons and the generic Shift, Ctrl and Alt codes", [.. Span(0x00, 0x07), 0x10, 0x11, 0x12, 0x100], "Windows did not report a usable keyboard key. Try another key."),
        };
        // Right Windows, Right Ctrl, Left Ctrl, Menu, F1-F24, Pause, Scroll Lock; Left Alt, app-launch buttons and the
        // codes a vehicle keypad reports stay learnable as before.
        uint[] allowed = [0x5C, 0xA3, 0xA2, 0x5D, .. Span(0x70, 0x87), 0x13, 0x91, 0xA4, .. Span(0xB4, 0xB7), 0xE8, 0xFF];
        foreach (bool layoutHasAltGr in new[] { false, true }) {
            string pc = layoutHasAltGr ? " (a layout has AltGr)" : " (no layout has AltGr)";
            foreach (var (name, keys, why) in refused) {
                Check(name + " refused with one plain sentence" + pc, keys.All(key => ActivationKeys.Refusal(key, layoutHasAltGr) == why));
                bool learnRefuses = true, savedRefused = true;
                foreach (uint key in keys.Where(key => key is >= 8 and <= 255 && key is not (0x10 or 0x11 or 0x12 or 0x1B))) {
                    var capture = new KeyCapture(altGr: layoutHasAltGr);
                    var down = capture.Process(key, 0x30, false, true, false, 1000);
                    learnRefuses &= down == new CaptureRoute(true, Issue: why) && !capture.Listening && capture.Process(key, 0x30, false, false, false, 1100) == new CaptureRoute(true) && capture.Drained;
                    savedRefused &= ActivationKeys.Resolve($"key:{key:X2}:30:0", layoutHasAltGr).Id == ActivationKeys.DefaultId;
                }
                Check(name + ": Press a key refuses at the press, says why, and keeps both events from the app" + pc, learnRefuses);
                Check(name + ": a saved key the rule refuses is read as Right Windows, like an unknown one" + pc, savedRefused);
            }
            Check("Escape still cancels key selection rather than being learned" + pc, new KeyCapture(altGr: layoutHasAltGr).Process(0x1B, 1, false, true, false, 1000).Issue == "Key selection canceled.");
            bool allLearned = true;
            foreach (uint key in allowed) {
                var capture = new KeyCapture(altGr: layoutHasAltGr);
                allLearned &= ActivationKeys.Refusal(key, layoutHasAltGr) == null && capture.Process(key, 0x64, false, true, false, 1000) == new CaptureRoute(true)
                    && capture.Process(key, 0x64, false, false, false, 1200).Key is { } learned && learned.VirtualKey == key && ActivationKeys.Resolve(learned.Id, layoutHasAltGr) == learned;
            }
            Check("Right Windows, both Ctrls, Menu, F1-F24, Pause, Scroll Lock, Left Alt, app-launch buttons and vehicle keypad codes are learned and kept" + pc, allLearned);
            var chord = new KeyCapture(altGr: layoutHasAltGr); chord.Process(0x70, 0x3B, false, true, false, 1000);
            Check("two keys at once are still refused" + pc, chord.Process(0x71, 0x3C, false, true, false, 1050).Issue == "Press one key on its own, then release it.");
        }
        Check("Right Alt is allowed where no keyboard layout has AltGr", ActivationKeys.Refusal(0xA5, false) == null && ActivationKeys.Resolve("rightAlt").Id == "rightAlt");
        Check("Right Alt is refused where a keyboard layout has AltGr", ActivationKeys.Refusal(0xA5, true) == altGr && ActivationKeys.Resolve("rightAlt", true).Id == ActivationKeys.DefaultId);
        var lone = new KeyCapture(altGr: true);
        Check("Press a key refuses Right Alt on a PC with an AltGr layout", lone.Process(0xA5, 0x38, true, true, false, 1000).Issue == altGr);
        var plain = new KeyCapture(); plain.Process(0xA5, 0x38, true, true, false, 1000);
        Check("Press a key learns Right Alt on a PC without one", plain.Process(0xA5, 0x38, true, false, false, 1100).Key?.Id == "rightAlt");
        Check("the list offers Right Alt only without an AltGr layout, and every other preset either way",
            ActivationKeys.Offered(false).SequenceEqual(ActivationKeys.Choices) && ActivationKeys.Offered(true).SequenceEqual(ActivationKeys.Choices.Where(key => key.Id != "rightAlt")));
        Check("every preset the list offers passes the rule", ActivationKeys.Offered(true).All(key => ActivationKeys.Refusal(key.VirtualKey, true) == null));

        const string note = "A keyboard layout on this PC uses Right Alt as AltGr to type symbols like @ and €, so your activation key is now Right Windows.";
        var moved = new Preferences { ActivationKey = "rightAlt" };
        Check("a saved Right Alt on a PC with an AltGr layout moves to Right Windows", moved.FitActivationKey(true) && moved.ActivationKey == ActivationKeys.DefaultId && moved.MovedActivationKey == "rightAlt");
        Check("Settings' one line says why, in plain words", ActivationKeys.MovedNote(moved.MovedActivationKey) == note);
        Check("fitting again changes nothing", !moved.FitActivationKey(true) && moved.MovedActivationKey == "rightAlt");
        var kept = new Preferences { ActivationKey = "rightAlt" };
        Check("a saved Right Alt stays where no layout has AltGr", !kept.FitActivationKey(false) && kept.ActivationKey == "rightAlt" && kept.MovedActivationKey == null);
        foreach (string id in new[] { "f8", "rightControl", "leftControl", "menu", ActivationKeys.DefaultId, "key:7C:64:0" }) {
            var other = new Preferences { ActivationKey = id };
            Check(id + " is never moved", !other.FitActivationKey(true) && other.ActivationKey == id && other.MovedActivationKey == null);
        }
        Check("no note for anything pFlow did not move", ActivationKeys.MovedNote(null) == null && ActivationKeys.MovedNote("f8") == null && ActivationKeys.MovedNote("fictional") == null);
        string root = Path.Combine(Path.GetTempPath(), "pflow-key-rule-fictional-" + Guid.NewGuid().ToString("N"));
        try {
            Directory.CreateDirectory(root);
            File.WriteAllText(Path.Combine(root, "settings.json"), "{\"templateCatalogVersion\":1,\"activationKey\":\"key:41:1E:0\"}");
            var letter = new StateStore(root).Preferences;
            Check("a letter learned by 0.1.28 is read as Right Windows", letter.ActivationKey == ActivationKeys.DefaultId);
            // Fix round 1, finding 3: any saved key the rule now refuses is moved with the one-time note, naming it.
            Check("fix 3: the letter gets the one-time note, naming it", letter.MovedActivationKey == "key:41:1E:0" && ActivationKeys.MovedNote(letter.MovedActivationKey) == "A can no longer be your activation key, so it is now Right Windows.");
            File.WriteAllText(Path.Combine(root, "settings.json"), "{\"templateCatalogVersion\":1,\"activationKey\":\"key:14:3A:0\"}");
            var caps = new StateStore(root);
            Check("fix 3: a Caps Lock learned by 0.1.28 is Right Windows, and Settings says so once, naming Caps Lock",
                caps.Preferences.ActivationKey == ActivationKeys.DefaultId && ActivationKeys.MovedNote(caps.Preferences.MovedActivationKey) == "Caps Lock can no longer be your activation key, so it is now Right Windows.");
            caps.SavePreferences();
            Check("fix 3: the move and its pending note are saved until Settings shows it", new StateStore(root).Preferences is { ActivationKey: ActivationKeys.DefaultId, MovedActivationKey: "key:14:3A:0" });
            foreach (string allowedKey in new[] { "key:7C:64:0", "f8", "rightControl" }) {
                File.WriteAllText(Path.Combine(root, "settings.json"), "{\"templateCatalogVersion\":1,\"activationKey\":\"" + allowedKey + "\"}");
                Check("fix 3: an allowed saved key (" + allowedKey + ") stays, with no note", new StateStore(root).Preferences is var kept2 && kept2.ActivationKey == allowedKey && kept2.MovedActivationKey == null);
            }
            File.WriteAllText(Path.Combine(root, "settings.json"), "{\"templateCatalogVersion\":1,\"activationKey\":\"fictional\"}");
            Check("fix 3: a value that names no key becomes Right Windows without a note", new StateStore(root).Preferences is { ActivationKey: ActivationKeys.DefaultId, MovedActivationKey: null });
            File.WriteAllText(Path.Combine(root, "settings.json"), "{\"templateCatalogVersion\":1,\"activationKey\":\"rightAlt\"}");
            var store = new StateStore(root);
            Check("a saved Right Alt is read as Right Alt until the app fits it to the PC", store.Preferences.ActivationKey == "rightAlt");
            store.Preferences.FitActivationKey(true); store.SavePreferences();
            var again = new StateStore(root);
            Check("the move and its pending note are saved", again.Preferences.ActivationKey == ActivationKeys.DefaultId && again.Preferences.MovedActivationKey == "rightAlt");
            again.Preferences.MovedActivationKey = null; again.SavePreferences();
            Check("once shown and cleared, the note is gone for good", new StateStore(root).Preferences.MovedActivationKey == null);
        } finally { Directory.Delete(root, true); }
        Console.WriteLine($"{passed} activation key rule checks passed.");
    }
}
