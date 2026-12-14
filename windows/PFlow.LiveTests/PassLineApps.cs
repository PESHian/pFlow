using System.Diagnostics;
using System.IO;
using System.Windows.Automation;
using System.Windows.Interop;
using PFlow.Core;
using PFlow.LiveTests;
using PFlow.Windows;

// Plan pass line (10 takes: 5 held Show, 5 double-tap Off, >1,200 chars with ", %, $, two paragraphs),
// extra cases, and refusals across real Notepad, Edge plain textarea, and LibreOffice Writer.
internal static partial class Program
{
    static async Task PassLineApps()
    {
        string directory = Path.Combine(root, "passline-fictional");
        Directory.CreateDirectory(directory);
        var store = new StateStore(directory);
        store.Preferences.Language = "en";
        store.Preferences.CopyDictationToClipboard = false;
        store.Preferences.LiveTextMode = LiveTextModes.Show;
        store.Preferences.Cleanup = false;
        store.Preferences.Paragraphs = false;
        store.Preferences.Templates.Clear();
        store.Preferences.ActiveTemplateId = null;

        await using var whisper = new Whisper(directory, PackageAssets);
        var capsule = new Capsule(store);
        var preview = new LivePreview(store);
        using var owner = new HwndSource(new HwndSourceParameters("pFlow fictional passline owner") { Width = 10, Height = 10 });
        RequirePrivateClipboard();
        var original = System.Windows.Forms.Clipboard.GetDataObject();
        var pipeline = new DictationPipeline(store, whisper, new LocalTextModel(directory, PackageAssets));
        const string marker = "pflow fictional passline clipboard marker";
        string longSpecial = string.Join(" ", Enumerable.Repeat("Fictional \"harbor\" quote saved 15% and $42 on lantern oil.", 14))
            + "\n\n"
            + string.Join(" ", Enumerable.Repeat("Second fictional paragraph notes \"pier\" fees at 8% for $19.", 12));

        async Task RunTenTakes(string appName, IntPtr window, Func<Task<string>> readApp, bool stripTrailingBreak = false)
        {
            var spacing = new CaretSpacing();
            spacing.OnWindowChanged(window.ToInt64());
            string expected = "";
            string[] wavs = ["short-1.wav", "short-2.wav", "short-3.wav", "short-4.wav", "short-fictional.wav",
                             "short-1.wav", "short-2.wav", "short-3.wav", "short-4.wav", ""];
            for (int i = 0; i < 10; i++) {
                int take = i + 1;
                string mode = take <= 5 ? LiveTextModes.Show : LiveTextModes.Off;
                bool continuous = take > 5;
                store.Preferences.LiveTextMode = mode;
                store.Preferences.CopyDictationToClipboard = false;
                await Front(window, appName);
                await Task.Delay(200);
                await DocsClipboard(marker);
                var target = InsertionTarget.Capture();
                DictationPipeline.Result result;
                string final;
                if (wavs[i].Length > 0) {
                    var report = await FeedTake($"{appName}-{take}", wavs[i], mode, continuous, whisper, store, preview, capsule, showCard: LiveTextModes.ShowsPreview(mode));
                    RequirePrivateClipboard();
                    result = await pipeline.Run(Path.Combine(root, wavs[i]), report.AudioMs / 1000, target, directory, owner.Handle, (_, _) => { }, CancellationToken.None, report.LiveWords, spacing);
                    preview.Clear();
                    final = store.History[0].Text;
                } else {
                    RequirePrivateClipboard();
                    result = await pipeline.Deliver(new DictationPipeline.Prepared(longSpecial, null, TextProcessing.WordCount(longSpecial)), 4.0, target, owner.Handle, (_, _) => { }, CancellationToken.None, spacing: spacing);
                    final = longSpecial;
                }
                bool clipboard = DocsRead() == marker;
                expected = take == 1 ? final : expected + " " + final;
                string actual = await readApp();
                if (stripTrailingBreak) actual = DocsMatch.TrimSingleTerminator(actual);
                if (appName == "Edge-Google-Docs" && take == 10) actual = DocsMatch.TrimSingleTerminator(actual);
                bool exact = DocsMatch.Exact(actual, expected, allowSingleSentenceSpace: true);
                bool pass = result.Status == "Inserted" && result.Prompt == null && exact && clipboard;
                Console.WriteLine($"PASSLINE {appName} {take}/10 mode={mode} continuous={continuous} len={final.Length} exact={exact} clipboard={clipboard} card={result.Prompt != null} passed={pass}");
                if (!pass) {
                    Console.WriteLine($"PASSLINE DIFF {appName} {take}/10 actLen={actual.Length} expLen={expected.Length} status={result.Status}");
                    throw new Exception($"{appName} pass line failed at take {take}");
                }
            }
            Check($"{appName}: 10/10 pass line passed", true);
        }

        bool onlyWriter = harnessArgs.Contains("--only-writer");
        bool onlyVsCode = harnessArgs.Contains("--only-vscode");
        bool onlyEdgeDocs = harnessArgs.Contains("--only-edge-docs");
        bool runBase = !onlyWriter && !onlyVsCode && !onlyEdgeDocs;

        try {
            await whisper.Prewarm();

            // 1. Real Notepad: 10-take pass line + extra cases + two-window, open-menu, and key-held refusals.
            if (runBase) {
            string npFile1 = Path.Combine(directory, "fictional-np1.txt");
            string npFile2 = Path.Combine(directory, "fictional-np2.txt");
            File.WriteAllText(npFile1, "");
            File.WriteAllText(npFile2, "");
            Process? np1 = null, np2 = null;
            IntPtr npWin1 = IntPtr.Zero, npWin2 = IntPtr.Zero;
            try {
                foreach (var p in Process.GetProcessesByName("Notepad")) { try { p.Kill(true); p.WaitForExit(2000); } catch { } }
                np1 = Process.Start(new ProcessStartInfo("notepad.exe", $"\"{npFile1}\"") { UseShellExecute = false })!;
                for (int i = 0; i < 60 && npWin1 == IntPtr.Zero; i++) {
                    await Task.Delay(200);
                    foreach (var p in Process.GetProcessesByName("Notepad")) { try { if (p.MainWindowTitle.Contains("fictional-np1")) npWin1 = p.MainWindowHandle; } catch { } }
                }
                Check("Notepad window appeared", npWin1 != IntPtr.Zero);
                await Front(npWin1, "Notepad");
                await Task.Delay(500);
                var npDoc = AutomationElement.FromHandle(npWin1).FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document));
                npDoc?.SetFocus();
                await Task.Delay(300);
                async Task<string> ReadNotepad()
                {
                    await Front(npWin1, "Notepad");
                    var el = npDoc ?? AutomationElement.FocusedElement;
                    if (el != null && el.TryGetCurrentPattern(TextPattern.Pattern, out var tp))
                        return ((TextPattern)tp).DocumentRange.GetText(-1);
                    return await DocsSnapshot(stripDocTrailingBreak: false);
                }
                async Task ClearNotepad()
                {
                    await Front(npWin1, "Notepad");
                    npDoc?.SetFocus(); await Task.Delay(100);
                    Keys(0x11, 0x41); await Task.Delay(100); Native.Send(Native.Key(8), Native.Key(8, true)); await Task.Delay(200);
                }

                await ClearNotepad();
                await RunTenTakes("Notepad", npWin1, ReadNotepad, stripTrailingBreak: true);

                void CheckExtra(string label, DictationPipeline.Result res, string actual, string expected, bool allowTrail = false)
                {
                    bool clip = DocsRead() == marker;
                    string a = DocsMatch.TrimSingleTerminator(actual);
                    bool exact = DocsMatch.Exact(a, expected, allowSingleSentenceSpace: allowTrail);
                    if (!(res.Status == "Inserted" && res.Prompt == null && clip && exact))
                        Console.WriteLine($"EXTRA_FAIL [{label}] status={res.Status} card={res.Prompt?.Card} clip={clip} actualLength={a.Length} expectedLength={expected.Length}");
                    Check(label, res.Status == "Inserted" && res.Prompt == null && clip && exact);
                }

                async Task TypeSlow(string s) { foreach (char ch in s) { Native.Send(Native.UnicodeText(ch.ToString())); await Task.Delay(25); } }

                // Extra cases in Notepad: typed "Call Sam (", typed "Hi Sam,", take then comma, click back to end.
                await ClearNotepad();
                var sp = new CaretSpacing(); sp.OnWindowChanged(npWin1.ToInt64());
                await TypeSlow("Call Sam ("); await Task.Delay(250); sp.OnKeyDown(0x39, false, false, false, '(');
                await DocsClipboard(marker); await Task.Delay(350);
                RequirePrivateClipboard();
                var rOpen = await pipeline.Deliver(new DictationPipeline.Prepared("noon", null, 1), 1.0, InsertionTarget.Capture(), owner.Handle, (_, _) => { }, CancellationToken.None, spacing: sp);
                CheckExtra("Notepad typed 'Call Sam (' then take has no space after (", rOpen, await ReadNotepad(), "Call Sam (noon");

                await ClearNotepad();
                sp = new CaretSpacing(); sp.OnWindowChanged(npWin1.ToInt64());
                await TypeSlow("Hi Sam,"); await Task.Delay(250); sp.OnKeyDown(0xBC, false, false, false, ',');
                await DocsClipboard(marker); await Task.Delay(350);
                RequirePrivateClipboard();
                var rComma = await pipeline.Deliver(new DictationPipeline.Prepared("Harbor lights.", null, 2), 1.0, InsertionTarget.Capture(), owner.Handle, (_, _) => { }, CancellationToken.None, spacing: sp);
                CheckExtra("Notepad typed 'Hi Sam,' then take has one space", rComma, await ReadNotepad(), "Hi Sam, Harbor lights.", allowTrail: true);

                await ClearNotepad();
                sp = new CaretSpacing(); sp.OnWindowChanged(npWin1.ToInt64());
                await DocsClipboard(marker); await Task.Delay(350);
                RequirePrivateClipboard();
                var rBeforeComma = await pipeline.Deliver(new DictationPipeline.Prepared("Harbor lights", null, 2), 1.0, InsertionTarget.Capture(), owner.Handle, (_, _) => { }, CancellationToken.None, spacing: sp);
                await TypeSlow(","); await Task.Delay(200);
                CheckExtra("Notepad take then typed comma has no stray space", rBeforeComma, await ReadNotepad(), "Harbor lights,");

                await ClearNotepad();
                sp = new CaretSpacing(); sp.OnWindowChanged(npWin1.ToInt64());
                await DocsClipboard(marker); await Task.Delay(350);
                RequirePrivateClipboard();
                var rEnd1 = await pipeline.Deliver(new DictationPipeline.Prepared("Harbor lights.", null, 2), 1.0, InsertionTarget.Capture(), owner.Handle, (_, _) => { }, CancellationToken.None, spacing: sp);
                sp.OnClick(); Keys(0x11, 0x23); await Task.Delay(150);
                await DocsClipboard(marker); await Task.Delay(350);
                RequirePrivateClipboard();
                var rEnd2 = await pipeline.Deliver(new DictationPipeline.Prepared("Boats are in.", null, 3), 1.0, InsertionTarget.Capture(), owner.Handle, (_, _) => { }, CancellationToken.None, spacing: sp);
                CheckExtra("Notepad click back to end then take is spaced cleanly", rEnd2, await ReadNotepad(), "Harbor lights. Boats are in.", allowTrail: true);

                // Refusal: two windows of Notepad (Ctrl+Shift+N opens a second top-level window in Win11 Notepad).
                await ClearNotepad();
                Keys(0x11, 0x10, 0x4E);
                for (int i = 0; i < 30 && npWin2 == IntPtr.Zero; i++) {
                    await Task.Delay(200);
                    IntPtr fg = Native.GetForegroundWindow();
                    if (fg != IntPtr.Zero && fg != npWin1) {
                        Native.GetWindowThreadProcessId(fg, out uint pid);
                        try { if (Process.GetProcessById((int)pid).ProcessName.Equals("Notepad", StringComparison.OrdinalIgnoreCase)) npWin2 = fg; } catch { }
                    }
                }
                Check("second Notepad window appeared", npWin2 != IntPtr.Zero);
                await Front(npWin1, "Notepad 1"); npDoc?.SetFocus(); await Task.Delay(200);
                var tWin1 = InsertionTarget.Capture();
                await Front(npWin2, "Notepad 2"); await Task.Delay(200);
                RequirePrivateClipboard();
                var rSwitch = await pipeline.Deliver(new DictationPipeline.Prepared("Switched notepad take.", null, 3), 1.0, tWin1, owner.Handle, (_, _) => { }, CancellationToken.None, spacing: new CaretSpacing());
                Check("Notepad two-window switch refused with ClipboardPaste card and keeps focus in Notepad 2",
                    rSwitch.Prompt is { Card: DeliveryCard.ClipboardPaste } && Native.GetForegroundWindow() == npWin2 && DocsRead() == "Switched notepad take.");
                await Front(npWin1, "Notepad 1 recovery"); npDoc?.SetFocus(); await Task.Delay(200);
                await DocsClipboard(marker);
                RequirePrivateClipboard();
                var rRecover = await pipeline.Deliver(new DictationPipeline.Prepared("Recovered take.", null, 2), 1.0, InsertionTarget.Capture(), owner.Handle, (_, _) => { }, CancellationToken.None, spacing: new CaretSpacing());
                Check("Notepad next take after two-window refusal lands cleanly",
                    rRecover.Status == "Inserted" && DocsRead() == marker && DocsMatch.Exact(DocsMatch.TrimSingleTerminator(await ReadNotepad()), "Recovered take.", allowSingleSentenceSpace: true));
                PostMessage(npWin2, 0x0010, IntPtr.Zero, IntPtr.Zero); npWin2 = IntPtr.Zero; await Task.Delay(300);

                // Refusal: open menu in Notepad (Alt+Space opens Win32 system menu; guaranteed GUI_INMENUMODE).
                await ClearNotepad();
                await Front(npWin1, "Notepad menu test"); await Task.Delay(200);
                var tMenu = InsertionTarget.Capture();
                Keys(0x12, 0x20); await Task.Delay(350); // Alt+Space opens Win32 system menu
                RequirePrivateClipboard();
                var rMenu = await pipeline.Deliver(new DictationPipeline.Prepared("Menu open take.", null, 3), 1.0, tMenu, owner.Handle, (_, _) => { }, CancellationToken.None, spacing: new CaretSpacing());
                Keys(0x1B); await Task.Delay(150); Keys(0x1B); await Task.Delay(200);
                if (rMenu.Prompt is not { Card: DeliveryCard.ClickAndPaste })
                    Console.WriteLine($"MENU_FAIL status={rMenu.Status} card={rMenu.Prompt?.Card}");
                Check("Notepad open menu refused at once with ClickAndPaste card",
                    rMenu.Prompt is { Card: DeliveryCard.ClickAndPaste } && DocsRead() == "Menu open take.");
                await Front(npWin1, "Notepad post-menu"); npDoc?.SetFocus(); await Task.Delay(200);
                await DocsClipboard(marker);
                RequirePrivateClipboard();
                var rAfterMenu = await pipeline.Deliver(new DictationPipeline.Prepared("After menu take.", null, 3), 1.0, InsertionTarget.Capture(), owner.Handle, (_, _) => { }, CancellationToken.None, spacing: new CaretSpacing());
                Check("Notepad next take after open-menu refusal lands cleanly",
                    rAfterMenu.Status == "Inserted" && DocsRead() == marker && DocsMatch.Exact(DocsMatch.TrimSingleTerminator(await ReadNotepad()), "After menu take.", allowSingleSentenceSpace: true));

                // Refusal: key held past 2 s.
                await ClearNotepad();
                await Front(npWin1, "Notepad held-key"); await Task.Delay(200);
                var tHeld = InsertionTarget.Capture();
                var heldClock = Stopwatch.StartNew();
                RequirePrivateClipboard();
                var rHeld = await pipeline.Deliver(new DictationPipeline.Prepared("Held key take.", null, 3), 1.0, tHeld, owner.Handle, (_, _) => { }, CancellationToken.None, spacing: new CaretSpacing(), triggerKeyDown: () => true);
                heldClock.Stop();
                Check("Notepad key held past 2 s refused with ClipboardPaste card and no focus taken",
                    rHeld.Prompt is { Card: DeliveryCard.ClipboardPaste } && heldClock.ElapsedMilliseconds >= 1900 && Native.GetForegroundWindow() == npWin1 && DocsRead() == "Held key take.");
                await DocsClipboard(marker);
                RequirePrivateClipboard();
                var rAfterHeld = await pipeline.Deliver(new DictationPipeline.Prepared("After held take.", null, 3), 1.0, InsertionTarget.Capture(), owner.Handle, (_, _) => { }, CancellationToken.None, spacing: new CaretSpacing());
                Check("Notepad next take after held-key refusal lands cleanly",
                    rAfterHeld.Status == "Inserted" && DocsRead() == marker && DocsMatch.Exact(DocsMatch.TrimSingleTerminator(await ReadNotepad()), "After held take.", allowSingleSentenceSpace: true));
            } finally {
                if (npWin2 != IntPtr.Zero) PostMessage(npWin2, 0x0010, IntPtr.Zero, IntPtr.Zero);
                if (npWin1 != IntPtr.Zero) PostMessage(npWin1, 0x0010, IntPtr.Zero, IntPtr.Zero);
                await Task.Delay(400);
                Kill(np2); Kill(np1);
                foreach (var p in Process.GetProcessesByName("Notepad")) { try { if (p.MainWindowTitle.Contains("fictional-np")) p.Kill(true); } catch { } }
            }

            // 2. Edge plain web <textarea> (10-take pass line) + <textarea readonly> refusal.
            Environment.SetEnvironmentVariable("PFLOW_FIXTURE_LAUNCH_SPACING_SECONDS", "0");
            var edgeEdit = await OpenPage("edge", "textarea", "");
            try {
                async Task<string> ReadEdge()
                {
                    await Front(edgeEdit.Window, "Edge textarea");
                    return await DocsSnapshot(stripDocTrailingBreak: false);
                }
                await RunTenTakes("Edge-textarea", edgeEdit.Window, ReadEdge);

                // Read-only textarea refusal in Edge.
                var edgeRo = await OpenPage("edge", "readonly", "Locked fictional text.");
                try {
                    await Front(edgeRo.Window, "Edge readonly"); await Task.Delay(250);
                    var tRo = InsertionTarget.Capture();
                    RequirePrivateClipboard();
                    var rRo = await pipeline.Deliver(new DictationPipeline.Prepared("Readonly refusal words.", null, 3), 1.0, tRo, owner.Handle, (_, _) => { }, CancellationToken.None, spacing: new CaretSpacing());
                    Check("Edge read-only box refused at once with ClickAndPaste card and focus unchanged",
                        rRo.Prompt is { Card: DeliveryCard.ClickAndPaste } && Native.GetForegroundWindow() == edgeRo.Window && DocsRead() == "Readonly refusal words.");
                } finally {
                    PostMessage(edgeRo.Window, 0x0010, IntPtr.Zero, IntPtr.Zero); await Task.Delay(400);
                    Kill(edgeRo.Process);
                    try { File.Delete(edgeRo.Html); } catch (IOException) { }
                }

                // Next take in editable Edge textarea lands cleanly after read-only refusal.
                await Front(edgeEdit.Window, "Edge textarea recovery"); await Task.Delay(250);
                Keys(0x11, 0x41); await Task.Delay(100); Native.Send(Native.Key(8), Native.Key(8, true)); await Task.Delay(200);
                await DocsClipboard(marker);
                RequirePrivateClipboard();
                var rEdgeRec = await pipeline.Deliver(new DictationPipeline.Prepared("Editable again.", null, 2), 1.0, InsertionTarget.Capture(), owner.Handle, (_, _) => { }, CancellationToken.None, spacing: new CaretSpacing());
                Check("Edge editable textarea recovers cleanly after read-only refusal",
                    rEdgeRec.Status == "Inserted" && DocsRead() == marker && DocsMatch.Exact(await ReadEdge(), "Editable again.", allowSingleSentenceSpace: true));
            } finally {
                PostMessage(edgeEdit.Window, 0x0010, IntPtr.Zero, IntPtr.Zero); await Task.Delay(400);
                Kill(edgeEdit.Process);
                try { File.Delete(edgeEdit.Html); } catch (IOException) { }
            }
            } // end runBase

            // 3. LibreOffice Writer: 10-take pass line (read back from disk via Ctrl+S).
            if (onlyWriter && File.Exists(Soffice)) {
                string profile = WriterProfile();
                string docFile = Path.Combine(directory, "fictional-passline.txt");
                File.WriteAllText(docFile, "");
                Fixture? writer = null;
                try {
                    writer = await OpenWriter(profile, docFile, "fictional-passline.txt");
                    await Front(writer.Window, "LibreOffice Writer");
                    await Task.Delay(400);
                    await RunTenTakes("LibreOffice-Writer", writer.Window, () => SavedText(writer.Window, docFile, "LibreOffice Writer"), stripTrailingBreak: true);
                } finally {
                    if (writer != null) {
                        PostMessage(writer.Window, 0x0010, IntPtr.Zero, IntPtr.Zero); await Task.Delay(1200);
                        Kill(writer.Process);
                    }
                    foreach (var p in Process.GetProcessesByName("soffice.bin")) { try { p.Kill(true); } catch { } }
                    try { Directory.Delete(profile, true); } catch (IOException) { }
                }
            } else if (onlyWriter) {
                Console.WriteLine("PASSLINE LibreOffice-Writer: NOT RUN (not installed)");
            }

            // 4. VS Code (Electron): 10-take pass line (read back from disk via Ctrl+S).
            if (onlyVsCode) {
                string codeExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Microsoft VS Code", "Code.exe");
                if (!File.Exists(codeExe)) {
                    Console.WriteLine("PASSLINE VSCode: NOT RUN (not installed)");
                } else {
                    string userDir = Path.Combine(directory, "vscode-data-" + Guid.NewGuid().ToString("N")[..6]);
                    string extDir = Path.Combine(directory, "vscode-ext-" + Guid.NewGuid().ToString("N")[..6]);
                    string docFile = Path.Combine(directory, "fictional-vscode.txt");
                    Directory.CreateDirectory(userDir); Directory.CreateDirectory(extDir);
                    File.WriteAllText(docFile, "");
                    var start = new ProcessStartInfo(codeExe) { UseShellExecute = false };
                    foreach (var a in new[] { "--user-data-dir", userDir, "--extensions-dir", extDir, "--disable-workspace-trust", "--skip-welcome", "--skip-release-notes", "--new-window", docFile })
                        start.ArgumentList.Add(a);
                    var proc = Process.Start(start)!;
                    IntPtr win = IntPtr.Zero;
                    for (int i = 0; i < 100 && win == IntPtr.Zero; i++) {
                        await Task.Delay(250);
                        foreach (var p in Process.GetProcessesByName("Code")) {
                            try { if (p.MainWindowHandle != IntPtr.Zero && p.MainWindowTitle.Contains("fictional-vscode.txt")) win = p.MainWindowHandle; } catch { }
                        }
                    }
                    Check("VS Code window appeared", win != IntPtr.Zero);
                    try {
                        await Task.Delay(3000);
                        await Front(win, "VS Code");
                        await Task.Delay(400);
                        // Focus editor group 1 (Ctrl+1) and clear any auto-inserted content
                        Keys(0x11, 0x31); await Task.Delay(300);
                        Keys(0x11, 0x41); await Task.Delay(100); Native.Send(Native.Key(8), Native.Key(8, true)); await Task.Delay(200);
                        await RunTenTakes("VSCode", win, () => SavedText(win, docFile, "VS Code"), stripTrailingBreak: true);
                    } finally {
                        PostMessage(win, 0x0010, IntPtr.Zero, IntPtr.Zero); await Task.Delay(1000);
                        foreach (var p in Process.GetProcessesByName("Code")) { try { p.Kill(true); } catch { } }
                        try { Directory.Delete(userDir, true); Directory.Delete(extDir, true); } catch (IOException) { }
                    }
                }
            }

            // 5. Google Docs in Edge (opened from throwaway anyone-with-link URL without signing in).
            if (onlyEdgeDocs) {
                IntPtr edgeWin = IntPtr.Zero;
                foreach (AutomationElement window in AutomationElement.RootElement.FindAll(TreeScope.Children, new PropertyCondition(AutomationElement.ClassNameProperty, "Chrome_WidgetWin_1"))) {
                    try {
                        if (!Process.GetProcessById(window.Current.ProcessId).ProcessName.Equals("msedge", StringComparison.OrdinalIgnoreCase)) continue;
                        if (window.Current.Name.Contains("Google Docs", StringComparison.OrdinalIgnoreCase)) { edgeWin = new IntPtr(window.Current.NativeWindowHandle); break; }
                    } catch { }
                }
                Check("Edge Google Docs window appeared", edgeWin != IntPtr.Zero);
                await ClearDoc(edgeWin);
                await RunTenTakes("Edge-Google-Docs", edgeWin, () => DocsSnapshot(stripDocTrailingBreak: true));
            }

            Console.WriteLine("PASSLINE APPS SUITE PASS");
        } finally {
            preview.Close();
            capsule.Close();
            if (original != null) await DocsClipboard(original);
        }
    }
}
