using System.Windows.Interop;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace PFlow.Windows;

internal sealed partial class Program : Application
{
    StateStore store = null!;
    Whisper whisper = null!;
    LocalTextModel textModel = null!;
    Capsule capsule = null!;
    LivePreview preview = null!;
    // The "couldn't type this" card and the start notice share one card.
    PromptCard prompt = null!;
    // Live text for the current take only; the setting is read once when a take starts.
    LiveRecognizer? live;
    IDisposable? takeInput;
    readonly LiveTranscriptReconciler transcript = new();
    // "Type in the current app": at most one take types at a time, and only while it records.
    readonly LiveInlineSlot typing = new();
    string? typingSession;
    // W10: where this take's live words show (LiveWordsPlace, the one rule LiveTextModes.ShowsCard).
    readonly LiveWordsPlace place = new();
    long takeStarted;
    // W11c: a take's start, from the key press until it records (TakeStart); when its key went down (KeyboardHook.ActionTime),
    // which the 0.3 s minimum counts; key press to microphone open and to the field lookup's answer.
    readonly TakeStart starting = new();
    // W11f: when this take's start was over; only a stop from before then can cut the take (TakeStart.KeptBytes).
    long takePressed, startOver;
    double microphoneOpenMs, captureMs;
    bool previewUp, lookPending;
    long firstLiveAt, firstTypedAt;
    string typingStopCode = "none";
    // Fix round 1: while a held key keeps the words out of the app, it is asked again every 200 ms (in silence no
    // transcript update comes to notice the key went up). Runs only then.
    DispatcherTimer? keyCheck;
    KeyboardHook keyboard = null!;
    Forms.NotifyIcon tray = null!;
    System.Drawing.Icon? trayIcon;
    SettingsWindow? settings;
    WaveRecorder? recorder;
    InsertionTarget? target;
    CancellationTokenSource? session, stopDelay;
    string? sessionDirectory;
    Phase phase = Phase.Idle;
    bool quitting;
    readonly OperationGate operations = new();
    long sessionId;
    // How the next take was started: the activation key, unless the recording control was clicked.
    string triggerSource = "key";
    // The Live text mode the current take read when it began.
    string takeMode = LiveTextModes.Off;
    // W6: the release and pFlow Dev each hold their own lock (AppIdentity), so a dev build runs beside the installed pFlow.
    readonly Mutex single = new(true, ThisCopy.Identity.InstanceLock, out _);
    [STAThread] public static int Main(string[] args)
    {
        // Children inherit this mode: a missing optional GPU DLL must never open a Windows error box.
        NativeErrorDialogs.Suppress();
        if (InstalledCopies.RunsFromPackage(Environment.ProcessPath ?? "")) { MessageBox.Show("Install pFlow first: double-click pFlow Setup.", "pFlow by Pesh"); return 0; }
        if (args.Contains(UninstallEntry.UninstallSwitch)) return Uninstaller.Run(args.Contains("--quiet"));
        var app = new Program();
        // An older copy left by an install elsewhere gives way; a copy of this version or newer stays,
        // and opening pFlow again (desktop or Start shortcut) opens that copy's Settings.
        if (!app.single.WaitOne(0) && !StaleCopies.TakeOverFromOlderCopy(app.single)) { StaleCopies.AskRunningCopyToOpenSettings(); return 0; }
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        app.DispatcherUnhandledException += (_, e) => { e.Handled = true; app.Failure(e.Exception); };
        app.Startup += (_, _) => app.Start(args);
        return app.Run();
    }
    void Start(string[] args)
    {
        try {
            string directory = ThisCopy.DataDirectory;
            StaleCopies.RepointRunKey(); StaleCopies.ListenForNewerCopy(() => Dispatcher.InvokeAsync(Quit));
            StaleCopies.ListenForOpenSettings(() => Dispatcher.InvokeAsync(OpenSettings)); StaleCopies.ListenForUninstall(() => Dispatcher.InvokeAsync(QuitForUninstall));
            _ = Task.Run(Uninstaller.Register);
            store = new StateStore(directory);
            // W5: Settings > Troubleshooting log, off unless the person turned it on: the old always-on files go, and
            // while it is off nothing is written anywhere (no file, no take kept in memory).
            InsertionLog.Log = TroubleshootingLog.Start(directory, store.Preferences.TroubleshootingLog, Diagnostics.Recorder);
            // The diagnostic recorder's compact lines (what typing did, why it stopped) go to the log too.
            Diagnostics.Recorder.Compact = InsertionLog.Append;
            whisper = new Whisper(directory) { SelectedEngine = () => SpeechListeners.Resolve(store.Preferences.SpeechListener) };
            textModel = new LocalTextModel(directory);
            if (whisper.OwnCopyNote is { } ownCopy) InsertionLog.Record(ownCopy);
            try { whisper.SweepPartials(); textModel.SweepPartials(); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            // The speech models 0.1.25 could download are gone since 0.1.26: their files, checked by size and checksum, are
            // deleted in the background (the worker never reads them).
            _ = Task.Run(() => { try { whisper.RemoveRetiredModels(); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { } });
            _ = Task.Run(async () => { try { await whisper.Prewarm(); } catch { /* Recording retries and reports a load error when needed. */ } });
            _ = Task.Run(async () => { try { await textModel.Prewarm(); } catch { /* The next take verifies the file and reports it. */ } });
            // Only our abandoned private recording folders are removed. History/settings remain.
            foreach (var stale in Directory.EnumerateDirectories(directory, "recording-*")) Directory.Delete(stale, true);
            capsule = new Capsule(store); capsule.OpenSettings += OpenSettings; capsule.Cancel += Cancel; capsule.ToggleRecording += ToggleRecording; capsule.OpenHistory += OpenHistory;
            capsule.AudioLevel = () => recorder?.Level ?? 0;
            preview = new LivePreview(store) { KeepOpen = true };
            prompt = new PromptCard(store); prompt.SecondaryPressed += OpenSettings;
            foreach (var floating in new Window[] { capsule, preview, prompt }) floating.SourceInitialized += (sender, _) => InsertionTarget.RefusedWindows.Add(new System.Windows.Interop.WindowInteropHelper((Window)sender!).Handle);
            _ = new DispatcherTimer(TimeSpan.FromMilliseconds(200), DispatcherPriority.Background, (_, _) => ClipboardLease.RestorePending(), Dispatcher);
            // A saved Right Alt where a keyboard layout on this PC has AltGr becomes Right Windows; Settings says so once.
            if (store.Preferences.FitActivationKey(KeyboardLayouts.HasAltGr()))
                try { store.SavePreferences(); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            keyboard = new KeyboardHook(OnTrigger, store.Preferences.ActivationKey) { Enabled = store.Preferences.Enabled };
            // The activation key never counts as the person acting after pFlow selected its live words (InputWatch).
            InputWatch.ActivationKey = keyboard.IsActivationKey;
            var menu = new Forms.ContextMenuStrip();
            menu.Items.Add(TrayMenu.ShowControl, null, (_, _) => Dispatcher.Invoke(capsule.Reveal));
            menu.Items.Add(TrayMenu.Settings, null, (_, _) => Dispatcher.Invoke(OpenSettings));
            menu.Items.Add(TrayMenu.Updates, null, (_, _) => Dispatcher.Invoke(OpenUpdates));
            menu.Items.Add(TrayMenu.History, null, (_, _) => Dispatcher.Invoke(OpenHistory));
            var enabled = new Forms.ToolStripMenuItem(TrayMenu.Enabled) { Checked = store.Preferences.Enabled, CheckOnClick = true };
            enabled.CheckedChanged += (_, _) => { store.Preferences.Enabled = keyboard.Enabled = enabled.Checked; store.SavePreferences(); if (!enabled.Checked) Cancel(); };
            menu.Items.Add(enabled); menu.Items.Add(TrayMenu.Cancel, null, (_, _) => Dispatcher.Invoke(Cancel));
            menu.Items.Add(TrayMenu.Quit, null, (_, _) => Dispatcher.Invoke(Quit));
            trayIcon = TrayIcon.Current();
            tray = new Forms.NotifyIcon { Icon = trayIcon, Text = ThisCopy.Identity.DisplayName, Visible = true, ContextMenuStrip = menu };
            // The frame follows the taskbar: a DPI or theme change picks the icon again.
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged += (_, _) => Dispatcher.BeginInvoke(RefreshTrayIcon);
            Microsoft.Win32.SystemEvents.UserPreferenceChanged += (_, _) => Dispatcher.BeginInvoke(RefreshTrayIcon);
            tray.DoubleClick += (_, _) => Dispatcher.Invoke(OpenSettings);
            if (args.Contains("--settings")) OpenSettings();
            if (TakeNotice(store.TakeListenerNotice)) {
                OpenSettings();
                var notice = new Window { Title = "A new listener is here", Width = 440, SizeToContent = SizeToContent.Height,
                    Owner = settings, WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize };
                notice.Resources.MergedDictionaries.Add((ResourceDictionary)Application.LoadComponent(ThisCopy.Component("SettingsStyles.xaml")));
                PeshTheme.Apply(notice, store.Preferences);
                notice.SetResourceReference(Window.BackgroundProperty, "PeshBackground"); notice.SetResourceReference(Window.ForegroundProperty, "PeshText");
                var panel = new System.Windows.Controls.StackPanel { Margin = new Thickness(20) };
                panel.Children.Add(new System.Windows.Controls.TextBlock { Text = "It can pick words by their meaning. Switch to it, or keep your current listener. You can change this in Settings any time.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 16) });
                foreach (var label in new[] { "Switch to the new listener", "Keep my current listener" }) {
                    var button = new System.Windows.Controls.Button { Content = label, IsDefault = label == "Switch to the new listener", IsCancel = label == "Keep my current listener", Margin = new Thickness(0, 4, 0, 4), Padding = new Thickness(12, 8, 12, 8) };
                    button.Click += async (_, _) => {
                        if (label == "Switch to the new listener") {
                            if (!whisper.ParakeetFilesPresent) {
                                MessageBox.Show("In Settings, under Speech listener, download Parakeet. Whisper keeps working while it downloads. Then choose Parakeet to switch.", "Download Parakeet before switching");
                                notice.Close(); return;
                            }
                            button.IsEnabled = false;
                            try { await whisper.ParakeetModelDownload.Verify(CancellationToken.None); }
                            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { button.IsEnabled = true; MessageBox.Show("The Parakeet model could not be checked. Your current listener is still selected.", "pFlow"); return; }
                            try { store.SwitchToParakeet(); }
                            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { button.IsEnabled = true; MessageBox.Show("Your listener choice could not be saved. Your current listener is still selected.", "pFlow"); return; }
                            notice.Close(); settings?.Close(); OpenSettings(); return;
                        }
                        notice.Close();
                    };
                    panel.Children.Add(button);
                }
                notice.Content = panel; notice.ShowDialog();
            }
            // Once per start: where pFlow is and how to dictate. Goes away on its own.
            prompt.ShowNotice(StartNotice.Body(KeyLabels.Name(ActivationKeys.Resolve(store.Preferences.ActivationKey))), StartNotice.Settings, TimeSpan.FromSeconds(12));
        } catch (Exception error) { MessageBox.Show(error.Message, "pFlow could not start"); Quit(); }
    }
    bool TakeNotice(Func<bool> take)
    {
        try { return take(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { InsertionLog.Record("notice not saved: " + error.GetType().Name); return false; }
    }
    void RefreshTrayIcon()
    {
        if (tray == null || quitting) return;
        var fresh = TrayIcon.Current(); var old = trayIcon;
        tray.Icon = trayIcon = fresh; old?.Dispose();
    }
    void ToggleRecording()
    {
        if (!store.Preferences.Enabled) { Notify("Turn on Dictation enabled in the tray menu first."); return; }
        if (recorder != null) OnTrigger(TriggerAction.Stop);
        else if (!operations.Busy) { triggerSource = "recording control"; try { OnTrigger(TriggerAction.Continuous); } finally { triggerSource = "key"; } }
    }
    void Set(Phase value, string? detail = null)
    {
        phase = value; capsule?.Set(value, detail);
        PlaceLiveWords();
    }
    /// W10: shows or hides the take's preview card as the one rule says (LiveTextModes.ShowsCard): live words
    /// show in the app while pFlow writes there, and in the card whenever it does not (typing never started,
    /// waited longer than a second, or stopped) or live recognition itself stopped. A step line (no words)
    /// says each time the words move between the app and the card.
    void PlaceLiveWords()
    {
        if (preview == null) return;
        if (live == null || phase is not (Phase.Recording or Phase.Continuous or Phase.Processing or Phase.Inserting)) { preview.Clear(); previewUp = false; return; }
        bool recording = phase is Phase.Recording or Phase.Continuous, typingNow = typingSession != null;
        long now = Environment.TickCount64;
        bool show = place.Shows(takeMode, recording, typingNow, now);
        if (show) {
            if (!previewUp) InsertionLog.Record("live: words show in pFlow's preview: " + place.Why(recording, typingNow));
            // The note while the person speaks; "Finishing…" once the take stops (as before).
            if (recording) preview.SetNote(place.Note(recording, typingNow) ?? target?.TypingNote ?? "");
            else if (phase == Phase.Processing) preview.Finishing();
            preview.Reveal(capsule!.Handle);
        } else if (previewUp) { preview.Conceal(); InsertionLog.Record("live: words go into the app again"); }
        previewUp = show;
        // A wait still under the limit is looked at again when it runs out.
        if (!show && place.State(recording, typingNow) == LiveTypingState.Waiting && !lookPending) _ = LookAgain(sessionId, LiveTextModes.WaitMs - place.Waited(now));
    }
    async Task LookAgain(long owner, long ms)
    {
        lookPending = true;
        try { await Task.Delay((int)Math.Clamp(ms + 20, 20, LiveTextModes.WaitMs + 20)); }
        finally { lookPending = false; }
        if (sessionId == owner) PlaceLiveWords();
    }
    void ShowLive(LiveRecognizer owner, TranscriptUpdate update)
    {
        // Updates from an earlier take, or after this one ended, are ignored.
        if (!ReferenceEquals(live, owner)) return;
        long? accepted = transcript.LastSequence;
        bool changed = transcript.Apply(update);
        if (transcript.LastSequence == accepted) return;
        if (firstLiveAt == 0 && update.Text.Length > 0) firstLiveAt = Environment.TickCount64;
        if (changed) preview.ShowText(transcript.Text);
        Diagnostics.Recorder.Detail("live.update", new DiagField("seq", update.Sequence), new DiagField("changed", changed), new DiagField("words", DiagnosticRecorder.Words(transcript.Text)),
            new DiagField("typing", typingSession == owner.SessionName && recorder != null));
        // A repeat of the same words still goes to typing: it is how the last words settle.
        if (typingSession != owner.SessionName || recorder == null) return;
        if (typing.ReconcileCommitted(typingSession, transcript.Text, update.Committed) is LiveStop stop) { TypingStopped(stop); return; }
        if (firstTypedAt == 0 && typing.Typed(typingSession)) firstTypedAt = Environment.TickCount64;
        // A held key keeps the words out of the app (nothing is written): past a second they show in the card.
        bool keyUp = place.KeyUp;
        if (place.Held(typing.HeldBack(typingSession), Environment.TickCount64) || keyUp) PlaceLiveWords();
        CheckKeyWhileHeld();
    }
    /// Fix round 1: asks the field every 200 ms whether the held key is still down, only while one is; once it is
    /// up the card's note stops saying so, and the next update types the words (the card shows them till then).
    void CheckKeyWhileHeld()
    {
        bool needed = place.HeldDown && typingSession != null && recorder != null;
        if (!needed) { keyCheck?.Stop(); return; }
        keyCheck ??= new DispatcherTimer(TimeSpan.FromMilliseconds(200), DispatcherPriority.Background, (_, _) => {
            if (!place.HeldDown || typingSession == null || recorder == null) { keyCheck!.Stop(); return; }
            if (typing.RecheckHeld(typingSession)) return;
            place.Released(); keyCheck!.Stop();
            InsertionLog.Record("live: the held key is up; the next words go into the app");
            PlaceLiveWords();
        }, Dispatcher);
        keyCheck.Start();
    }
    /// Typing in the app ended for this take: the words show in the card from now on, with the note;
    /// the finished words go in at the end the normal way.
    void TypingStopped(LiveStop stop) { typingStopCode = stop.ToString(); place.TypingStopped(stop); InsertionLog.Record("live: " + LiveInlineText.StoppedNote(stop)); PlaceLiveWords(); }
    /// Live recognition itself stopped: the card shows the plain line that says so.
    void RecognitionStopped(string note) { place.RecognitionStopped(note); InsertionLog.Record("live: " + note); PlaceLiveWords(); }
    /// The words typed live for this take, as the pipeline finishes it.
    LiveTyping? TypingFor(string? session) => session == null ? null
        : new LiveTyping(text => typing.Finalize(session, text), () => typing.Typed(session), () => typing.Cancel(session), () => typing.Collapse(session), () => typing.Selection(session));
    void LiveStopped(LiveRecognizer owner) { if (ReferenceEquals(live, owner)) RecognitionStopped("Live words stopped"); }
    void LiveTooSlow(LiveRecognizer owner) { if (ReferenceEquals(live, owner)) RecognitionStopped(LiveTake.TooSlowNote); }
    void EndLive()
    {
        var ending = live; live = null; transcript.Cancel(); preview.Clear(); previewUp = false; keyCheck?.Stop();
        if (ending != null) _ = ending.Stop();
    }
    void Cue(bool start)
    {
        if (!store.Preferences.Sounds) return;
        // Quiet generated PCM cues (CueSound); no system notification sound or network dependency.
        var memory = new MemoryStream(); using (var writer = new BinaryWriter(memory, System.Text.Encoding.ASCII, true)) {
            const int rate = CueSound.Rate, count = CueSound.Count;
            writer.Write(System.Text.Encoding.ASCII.GetBytes("RIFF")); writer.Write(36 + count * 2); writer.Write(System.Text.Encoding.ASCII.GetBytes("WAVEfmt "));
            writer.Write(16); writer.Write((short)1); writer.Write((short)1); writer.Write(rate); writer.Write(rate * 2); writer.Write((short)2); writer.Write((short)16);
            writer.Write(System.Text.Encoding.ASCII.GetBytes("data")); writer.Write(count * 2);
            foreach (short sample in CueSound.Pcm(start)) writer.Write(sample);
        }
        void Play() { using (memory) { memory.Position = 0; using var player = new System.Media.SoundPlayer(memory); player.PlaySync(); } }
        // W11c: the start sound plays at the key press, while pFlow already listens, on a thread of its own so the field
        // lookup never waits for it; a sound that cannot play never stops the take. The words stay the same with it
        // (checked with fictional recordings: the sound mixed into their first 0.5 s).
        if (start) _ = Task.Run(() => { try { Play(); } catch (Exception) { } });
        else Play();
    }
    void OnTrigger(TriggerAction action)
    {
        if (quitting || updateApplying || keyboard.Capturing) return;
        long at = keyboard.ActionTime > 0 ? keyboard.ActionTime : Environment.TickCount64;
        // W11f: when the key hook saw it; the double-tap window counts from there (Trigger.DoubleTapMs).
        long seen = keyboard.ActionSeen > 0 ? keyboard.ActionSeen : Environment.TickCount64;
        // W11c: a take is still starting (COM calls in its field lookup can pump messages): nothing starts or shows now;
        // the start does what the action asks once it is over (TakeStart).
        if (starting.Starting) { starting.Arrived(action, at, seen); return; }
        if (action == TriggerAction.Cancel) { Cancel(); return; }
        if (action is TriggerAction.Start or TriggerAction.Continuous) {
            stopDelay?.Cancel();
            if (recorder != null) { Set(action == TriggerAction.Continuous ? Phase.Continuous : Phase.Recording); return; }
            if (operations.Busy) { keyboard.Reset(); return; }
            // W11c: listening starts at the key press, before the field lookup, so the first word is never cut off. Until
            // the lookup lets the take go ahead, what the microphone hears stays in memory (WaveRecorder.Keep): a refused
            // or failed start stops the microphone and drops it, and nothing reaches disk, History or the log.
            whisper.TakeStarted();
            starting.Begin(); WaveRecorder? listening = null;
            try {
                Diagnostics.Recorder.BeginTake(new DiagField("trigger", action == TriggerAction.Continuous ? triggerSource == "key" ? "double tap (hands-free)" : triggerSource : "hold"),
                    new DiagField("key", store.Preferences.ActivationKey), new DiagField("liveText", LiveTextModes.Resolve(store.Preferences.LiveTextMode)));
                if (!whisper.FilesPresent) throw new InvalidOperationException("Install the Whisper model in Settings first. The complete Windows package must include its engine.");
                takeInput?.Dispose(); takeInput = LiveKeyField.BeginTakeTracking();
                sessionId = operations.Start(); takePressed = at;
                listening = new WaveRecorder(); microphoneOpenMs = Environment.TickCount64 - at;
                Cue(true);
                // Captured first: hiding the card could activate another window, which must never become the target.
                target = InsertionTarget.Capture(); captureMs = Environment.TickCount64 - at;
                prompt.Dismiss();
                InsertionLog.Record("take: app=" + target.LogName + " field=" + target.Kind + (target.CanInsert ? " insertable" : " not insertable: " + target.Refusal) + " live=" + LiveTextModes.Resolve(store.Preferences.LiveTextMode) + " copy=" + store.Preferences.CopyDictationToClipboard);
                session = new CancellationTokenSource(TimeSpan.FromHours(2));
                sessionDirectory = Path.Combine(store.DirectoryPath, "recording-" + Guid.NewGuid()); Directory.CreateDirectory(sessionDirectory);
                string mode = takeMode = LiveTextModes.Resolve(store.Preferences.LiveTextMode);
                typing.Abandon(); typingSession = null;
                firstLiveAt = firstTypedAt = 0; typingStopCode = "none";
                takeStarted = Environment.TickCount64; place.Begin(takeStarted); previewUp = false; keyCheck?.Stop();
                {
                    LiveRecognizer recognizer = null!;
                    recognizer = new LiveRecognizer(unchecked((uint)sessionId), whisper, store.Preferences.Language,
                        update => Dispatcher.InvokeAsync(() => ShowLive(recognizer, update)), () => Dispatcher.InvokeAsync(() => LiveStopped(recognizer)),
                        onTooSlow: () => Dispatcher.InvokeAsync(() => LiveTooSlow(recognizer)),
                        vocabulary: store.Preferences.RecognitionTerms, liveEnabled: LiveTextModes.ShowsPreview(mode), takeCancel: session.Token);
                    live = recognizer; transcript.Begin(recognizer.SessionName); preview.Begin();
                    if (mode == LiveTextModes.TypeInApp) {
                        // Checked against the field just captured, before any pFlow window shows.
                        var field = target.LiveField(out string why);
                        if (field == null) Diagnostics.Recorder.Event("typing.field", new DiagField("result", "none"), new DiagField("why", why));
                        var refused = typing.Begin(recognizer.SessionName, field, out string detail);
                        if (refused == null) typingSession = recognizer.SessionName;
                        else {
                            // W4b: a reason that can pass gets two more looks before the preview takes over;
                            // Chromium's placeholder pane has its own looks (CaptureAgainSoon).
                            // Fix round 1: held to the very element focused now (no element id, no looks), and never after
                            // the person clicks or types (InputWatch, from now: the activation key does not count).
                            bool retry = !target.Placeholder && LiveStartRetry.Looks(field == null ? why : detail, target.RuntimeId);
                            InsertionLog.Record("live typing not started: " + refused + (retry ? "; looking again at " + string.Join(" and ", LiveStartRetry.LooksMs) + " ms" : ""));
                            place.Refused(refused.Value, looking: retry || target.Placeholder);
                            if (retry) _ = RetryTyping(sessionId, target, InputWatch.Start());
                        }
                        preview.SetNote(refused is LiveStop stop ? LiveInlineText.PreviewNote(stop) : target.TypingNote);
                    }
                }
                // The take goes ahead: the audio heard since the key press goes to its file and live words first, once each.
                listening.Keep(Path.Combine(sessionDirectory, "audio.wav"), live == null ? null : live.Append);
                recorder = listening; listening = null;
                live?.Start();
                if (target.Placeholder) _ = CaptureAgainSoon(sessionId);
                Set(action == TriggerAction.Continuous ? Phase.Continuous : Phase.Recording);
                // After the microphone runs: what the field and the app look like, for the troubleshooting log (only while it
                // is on: the facts take cross-process reads). Never worth a take: a field that cannot describe itself is only noted.
                if (Diagnostics.Recorder.Keeping)
                    try { Diagnostics.Recorder.Event("capture.detail", DiagnosticEnvironment.Take(target)); }
                    catch (Exception error) { Diagnostics.Recorder.Event("capture.detail", new DiagField("unreadable", error.GetType().Name)); }
            } catch (Exception error) {
                takeInput?.Dispose(); takeInput = null;
                // Refused (a password field, pFlow's own window, no cursor) or failed: the microphone stops and what it
                // heard is gone; nothing was written. The key's actions during the start have nothing left to do.
                starting.End();
                try { listening?.Dispose(); } catch (IOException) { /* Still stopping; its audio was dropped first (WaveRecorder.Dispose). */ }
                Cancel();
                if (operations.Complete(sessionId)) {
                    session?.Dispose(); session = null; sessionId = 0;
                    if (sessionDirectory != null && Directory.Exists(sessionDirectory)) Directory.Delete(sessionDirectory, true);
                    sessionDirectory = null;
                }
                whisper.TakeEnded();
                Diagnostics.Recorder.EndTake(new DiagField("result", "could not start"), new DiagField("reason", PrivateLog.Reason(error)));
                Failure(error);
                return;
            }
            AfterStart();
        } else if (action == TriggerAction.Stop && recorder != null) DelayedFinish(at, TakeStart.StopWaitMs);
    }
    /// W11c: the take records; the key's actions that arrived while it started are done now (TakeStart).
    void AfterStart()
    {
        startOver = Environment.TickCount64;
        var (after, stopped, seen) = starting.End();
        if (after == TriggerAction.None) return;
        InsertionLog.Record("take: the key's " + after.ToString().ToLowerInvariant() + " during the start, done now");
        if (after == TriggerAction.Cancel) Cancel();
        // W11d: StopWaitMs after the stop, or now when that is past; W11f: counted from when the key hook saw it
        // (TakeStart.FinishWaitMs), and the cut keeps the stop's own time.
        else if (after == TriggerAction.Stop) DelayedFinish(stopped, TakeStart.FinishWaitMs(seen, Environment.TickCount64));
        else Set(after == TriggerAction.Continuous ? Phase.Continuous : Phase.Recording);
    }
    /// The take ends `wait` ms from now, unless the key goes down again first (a double tap, or held again: every press
    /// cancels stopDelay); a stop from before the start was over keeps no audio from later than its own time `stopped`
    /// plus StopWaitMs (TakeStart.KeptBytes). W11d: only a stop whose wait ran out with no press after it reaches Finish,
    /// and it brings its own time, so a take is never cut at a stop that a later press took back.
    async void DelayedFinish(long stopped, int wait)
    {
        stopDelay?.Cancel(); var delay = stopDelay = new CancellationTokenSource();
        var elapsed = Stopwatch.StartNew();
        try {
            // No wait left: key actions already on their way (a second press) still go first.
            if (wait > 0) await Task.Delay(wait, delay.Token);
            else await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Input);
            // A press that came after the wait ran out but before this ran took the stop back too.
            delay.Token.ThrowIfCancellationRequested();
            await Finish(elapsed, stopped);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { Failure(error); }
    }
    async Task Finish(Stopwatch elapsed, long stopped)
    {
        if (recorder == null || target == null || session == null) return;
        var active = recorder; recorder = null; var originalTarget = target; var cancellation = session; string folder = sessionDirectory!; long owner = sessionId;
        var takeLive = live; string? liveWords = null; string? takeTyping = typingSession;
        double seconds = 0; bool processing = false, tooShort = false; long pressed = takePressed;
        var timing = new Dictionary<string, double> { ["releaseDelayMs"] = elapsed.Elapsed.TotalMilliseconds,
            ["microphoneOpenMs"] = microphoneOpenMs, ["captureMs"] = captureMs, ["holdMs"] = stopped - pressed };
        string outcome = "unfinished";
        long landedAt = 0, dispatchedAt = 0;
        InsertionTarget.Landing = confirmed => {
            if (confirmed && landedAt == 0) landedAt = Environment.TickCount64;
            if (!confirmed && dispatchedAt == 0) dispatchedAt = Environment.TickCount64;
        };
        try {
            // W11d: nothing heard later than the stop plus StopWaitMs is kept, however long the field lookup ran; W11f: only
            // when the stop came before the start was over (TakeStart.KeptBytes), so a long take keeps its whole recording.
            var stop = Stopwatch.StartNew(); string path = active.Path!; seconds = active.Stop(TakeStart.KeptBytes(active.OpenedAt, stopped, startOver));
            timing["microphoneStopMs"] = stop.Elapsed.TotalMilliseconds; timing["audioCutMs"] = active.Cut / (double)RecordingFormat.BytesPerMs;
            if (takeLive != null) {
                // Live windows end before the final pass, so it never waits behind them.
                stop.Restart(); liveWords = await takeLive.Stop(); timing["liveStopMs"] = stop.Elapsed.TotalMilliseconds;
                timing["liveWindows"] = takeLive.Session.Inferences;
                // Type mode: whether live words reached the app (the note says why when they stopped).
                InsertionLog.Record("live: windows=" + takeLive.Session.Inferences + " typed=" + (takeTyping != null && typing.Typed(takeTyping)));
            }
            // W11c: the hold counts, from the key press to the stop, never the field lookup (TakeStart.TooShort).
            if (tooShort = TakeStart.TooShort(pressed, stopped, seconds)) { CancelTyping(takeTyping); Set(Phase.Canceled); return; }
            _ = Task.Run(() => Cue(false));
            // W11: LibreOffice's look at the start could not finish: one more look now, before delivery, at the same spot.
            var atEnd = originalTarget.AtTakeEnd();
            if (!ReferenceEquals(atEnd, originalTarget)) { originalTarget = atEnd; target = atEnd; }
            processing = true; var pipeline = new DictationPipeline(store, whisper, textModel) { Timing = (name, ms) => timing[name] = ms };
            var result = await pipeline.Run(path, seconds, originalTarget, folder, capsule.Handle, Set, cancellation.Token, liveWords, TypingFor(takeTyping),
                takeLive == null ? null : token => takeLive.FinishedText((long)Math.Round(seconds * 16000), token));
            InsertionLog.Record("take done: " + seconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " s, status=" + result.Status);
            outcome = result.Status;
            // Words that did not go in are shown in the card to copy; the card says why, so no balloon then.
            if (result.Prompt is { } offer) prompt.ShowWords(offer.Text, offer.Reason, capsule.Handle);
            else { prompt.Dismiss(); if (result.Notice != null) Notify(result.Notice); }
            if (result.TemplateNeedsDownload && TakeNotice(store.TakeTemplateDownloadNotice)) _ = Dispatcher.BeginInvoke(() => {
                OpenSettings();
                MessageBox.Show(textModel.Supported
                    ? "Report templates need the text model to sort your words into sections. In Settings, under Report templates, choose Download (2.5 GB). Your words stay on this PC. Plain dictation still works while it downloads."
                    : LocalTextModel.UnsupportedReason, "Report templates need a download", MessageBoxButton.OK, MessageBoxImage.Information);
            });
        } catch (OperationCanceledException) { InsertionLog.Record("take canceled"); outcome = "canceled"; Set(Phase.Canceled); }
        catch (Exception error) { InsertionLog.Record("take failed: " + InsertionLog.Reason(error)); outcome = "failed"; Failure(error); }
        finally {
            // Whatever happened, this take never writes again; typed words stay where they are.
            if (takeTyping != null && typingSession == takeTyping) { typing.Abandon(); typingSession = null; }
            if (ReferenceEquals(live, takeLive)) EndLive();
            active.Dispose(); cancellation.Dispose(); if (ReferenceEquals(session, cancellation)) session = null;
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
            if (operations.Complete(owner)) { takeInput?.Dispose(); takeInput = null; sessionDirectory = null; sessionId = 0; keyboard.Reset(); }
            whisper.TakeEnded();
            InsertionTarget.Landing = null;
            timing["firstLiveUpdateMs"] = firstLiveAt == 0 ? -1 : firstLiveAt - pressed;
            timing["firstTypedMs"] = firstTypedAt == 0 ? -1 : firstTypedAt - pressed;
            timing["releaseToTextMs"] = landedAt != 0 ? landedAt - stopped : dispatchedAt != 0 ? dispatchedAt - stopped : -1;
            timing["liveSlowWindows"] = takeLive?.Session.SlowWindows ?? 0;
            timing["finalThreads"] = SpeechThreads.Final(SpeechWorker.LogicalProcessors);
            timing["liveThreads"] = SpeechThreads.Live(SpeechWorker.LogicalProcessors);
            timing["totalAfterReleaseMs"] = elapsed.Elapsed.TotalMilliseconds; timing["recordingSeconds"] = seconds;
            if (processing) {
                var speech = whisper.LastMetrics;
                timing["warmModelReused"] = speech.Reused ? 1 : 0; timing["modelInitializationMs"] = speech.InitializationMs;
                timing["workerCpuMs"] = takeLive?.UsedPieces == true ? takeLive.PieceCpuMs : speech.WorkerCpuMs;
                timing["nativeRecognitionMs"] = speech.RecognitionMs; timing["audioContextFrames"] = speech.AudioContext;
                // The worker sends 0 for stages whisper.cpp does not report for its finished-text state.
                if (speech.EncodeMs > 0) timing["encoderMs"] = speech.EncodeMs;
                if (speech.DecodeMs > 0) timing["decoderMs"] = speech.DecodeMs;
            }
            // One private, overwritten timing record. No words, audio, paths, or application names.
            var evidence = timing.ToDictionary(x => x.Key, x => (object)x.Value);
            evidence["engine"] = Path.GetFileName(whisper.Executable);
            evidence["liveStopCode"] = takeLive?.Session.TooSlow == true ? "tooSlow" : takeLive?.Session.Failed == true ? "failed" : "none";
            evidence["typingStopCode"] = typingStopCode;
            try { store.Write("last-processing-times.json", evidence); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            Diagnostics.Recorder.EndTake([new DiagField("result", tooShort ? "too short" : outcome), .. timing.Select(t => new DiagField(t.Key, t.Value))]);
        }
    }
    /// Chromium answered the take's first capture with its placeholder pane and was
    /// knocked for its tree. A moment later, during the take and still in the same
    /// window, the field may be readable: then it is this take's target and the
    /// finished text goes in the normal checked way. Otherwise the pane stays and the
    /// insert looks once more, then types without a check. Never a different window.
    async Task CaptureAgainSoon(long owner)
    {
        try {
            foreach (int wait in new[] { 300, 700, 1500, 3000 }) {
                await Task.Delay(wait);
                if (sessionId != owner || recorder == null || target is not { Placeholder: true } first) return;
                InsertionTarget again;
                try { again = InsertionTarget.Capture(); }
                catch (InvalidOperationException error) { InsertionLog.Record("take: capture again refused: " + InsertionLog.Reason(error)); return; }
                if (!first.SameWindow(again)) { InsertionLog.Record("take: focus left the window; placeholder kept"); return; }
                if (again.CanInsert && !again.Placeholder) { target = again; InsertionLog.Record("take: field readable after " + wait + " ms: " + again.Kind); BeginTypingLate(again, "field readable during the take"); return; }
                InsertionLog.Record("take: still the placeholder after " + wait + " ms");
            }
        } finally { LooksOver(owner); }
    }
    /// W4b: the field could not take live words at the start for a reason that can pass. Two more looks,
    /// about 0.3 s and 0.8 s into the take, at the same spot (InsertionTarget.SameSpot: the same window,
    /// process and focused element, never another window or field), and typing starts if one works, unless the
    /// person clicked or typed since key down (`watch`); otherwise the preview takes over, the last resort. A look
    /// that can read the very same field stands in for the first capture.
    async Task RetryTyping(long owner, InsertionTarget first, InputWatch watch)
    {
        try {
            foreach (int at in LiveStartRetry.LooksMs) {
                long wait = at - (Environment.TickCount64 - takeStarted);
                if (wait > 0) await Task.Delay((int)wait);
                if (sessionId != owner || recorder == null || typingSession != null || live == null) return;
                InsertionTarget again;
                try { again = InsertionTarget.Capture(); }
                catch (Exception error) when (error is System.Windows.Automation.ElementNotAvailableException or COMException) { InsertionLog.Record("live typing look at " + at + " ms: capture failed (" + error.GetType().Name + ")"); continue; }
                catch (InvalidOperationException error) { InsertionLog.Record("live typing look at " + at + " ms: capture refused: " + InsertionLog.Reason(error)); return; }
                bool acted = watch.ActedSoFar(), same = first.SameSpot(again);
                if (!LiveStartRetry.Adopts(same, acted)) {
                    InsertionLog.Record("live typing look at " + at + " ms: " + (acted ? "the person clicked or typed since the key went down" : "not the same field, text and caret") + "; no typing");
                    return;
                }
                if (again.CanInsert) target = again;
                string? why = BeginTypingLate(again, "look at " + at + " ms");
                InsertionLog.Record("live typing look at " + at + " ms: " + (why == null ? "typing started" : "not started (" + why + ")"));
                if (why == null || !LiveStartRetry.CanPass(why)) return;
            }
        } finally { watch.Stop(); LooksOver(owner); }
    }
    /// The looks for the field are over: the preview takes over now unless typing started.
    void LooksOver(long owner)
    {
        if (sessionId != owner || !place.Looking) return;
        place.LooksOver(); PlaceLiveWords();
    }
    /// Type mode, when the field became ready during the take (Chromium built its tree after the knock, or
    /// a W4b look found it ready): live typing begins now in that field, under the same rules, and the words
    /// heard so far go in at once. Null when typing started; otherwise why not.
    string? BeginTypingLate(InsertionTarget field, string stage)
    {
        if (live is not { } recognizer || typingSession != null || recorder == null || takeMode != LiveTextModes.TypeInApp) return "the take moved on";
        var liveField = field.LiveField(out string why);
        if (liveField == null) { Diagnostics.Recorder.Event("typing.field", new DiagField("result", "none"), new DiagField("stage", stage), new DiagField("why", why)); return why; }
        var refused = typing.Begin(recognizer.SessionName, liveField, out string detail);
        if (refused != null) { InsertionLog.Record("live typing not started: " + refused); return detail; }
        typingSession = recognizer.SessionName; place.LooksOver();
        preview.SetNote(field.TypingNote);
        if (transcript.Text.Length > 0 && typing.ReconcileCommitted(typingSession, transcript.Text, recognizer.Session.Committed) is LiveStop stop) TypingStopped(stop);
        else PlaceLiveWords();
        return null;
    }
    /// Takes this take's typed words back out, only while the field is exactly
    /// as pFlow left it; otherwise they stay and the person is told.
    void CancelTyping(string? session)
    {
        if (session == null || typingSession != session) return;
        typingSession = null;
        if (typing.Cancel(session).Result == LiveCancel.Left) Notify(LiveInlineText.Left);
    }
    void Cancel()
    {
        // W11c: while a take starts, the start cancels itself once it is over (TakeStart).
        if (starting.Starting) { long now = Environment.TickCount64; starting.Arrived(TriggerAction.Cancel, now, now); return; }
        stopDelay?.Cancel(); session?.Cancel(); CancelTyping(typingSession);
        if (recorder != null) Diagnostics.Recorder.EndTake(new DiagField("result", "canceled while recording"));
        if (recorder != null) {
            recorder.Dispose(); recorder = null;
            if (sessionDirectory != null && Directory.Exists(sessionDirectory)) Directory.Delete(sessionDirectory, true);
            sessionDirectory = null; session?.Dispose(); session = null;
            operations.Complete(sessionId); sessionId = 0;
        }
        takeInput?.Dispose(); takeInput = null; EndLive(); if (!operations.Busy) whisper.TakeEnded(); keyboard?.Reset(); if (phase != Phase.Inserting) Set(Phase.Canceled);
    }
    void Failure(Exception error) { Set(Phase.Failed, error.Message); Notify(error.Message); }
    void Notify(string text) { if (tray != null) { tray.BalloonTipTitle = "pFlow by Pesh"; tray.BalloonTipText = text; tray.ShowBalloonTip(6000); } }
    void OpenSettings()
    {
        if (settings != null) { settings.Activate(); return; }
        settings = new SettingsWindow(store, whisper, textModel, keyboard, () => { capsule.ApplyTheme(); preview.ApplyTheme(); prompt.ApplyTheme(); }, () => operations.Busy || updateApplying, OpenUpdates);
        settings.Closed += (_, _) => settings = null; settings.Show();
    }
    void OpenHistory() { OpenSettings(); settings?.OpenHistoryPage(); }
    /// The uninstaller asked: quit as soon as no take (recording, recognizing, inserting) and no clipboard
    /// restore is under way, so a take in progress still reaches the app and History (the uninstaller waits
    /// up to 90 s and never ends pFlow by force).
    async void QuitForUninstall()
    {
        for (int i = 0; i < 170 && (recorder != null || operations.Busy || phase == Phase.Inserting || ClipboardLease.Waiting); i++) await Task.Delay(500);
        Quit();
    }
    async void Quit()
    {
        if (phase == Phase.Inserting || ClipboardLease.Waiting) { Notify("pFlow is restoring your clipboard. Quit when insertion ends."); return; }
        quitting = true; Cancel();
        while (operations.Busy) await Task.Delay(25);
        await whisper.DisposeAsync(); keyboard?.Dispose(); tray?.Dispose(); prompt?.Close(); capsule?.Close(); Shutdown();
    }
    protected override void OnExit(ExitEventArgs e) { whisper?.Abort(); keyboard?.Dispose(); tray?.Dispose(); trayIcon?.Dispose(); single.Dispose(); base.OnExit(e); }
}
