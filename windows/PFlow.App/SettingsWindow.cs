using System.Text.Json;
using Microsoft.Win32;

namespace PFlow.Windows;

internal sealed partial class SettingsWindow : Window
{
    readonly StateStore store;
    readonly Whisper whisper;
    readonly LocalTextModel textModel;
    readonly KeyboardHook keyboard;
    readonly Action appearance;
    readonly Func<bool> busy;
    readonly SoundPreview soundPreview;
    readonly ComboBox soundChoice = new() { DisplayMemberPath = "Name", Margin = new Thickness(0, 0, 0, 10) };
    internal void StopPreview() { soundPreview.Cancel(); soundChoice.IsEnabled = false; }
    readonly Action? checkUpdates;
    Action? cancelKeySelection;
    DownloadControl textDownload = null!;
    DownloadControl? speechDownload;
    readonly TextBlock modelStatus = Text("");
    readonly TextBlock processingTime = Text("Processing time appears here after your next dictation.");
    readonly ContentControl page = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
    UIElement home = null!;
    readonly Dictionary<string, UIElement> navigationPages = [];
    public SettingsWindow(StateStore store, Whisper whisper, LocalTextModel textModel, KeyboardHook keyboard, Action appearance, Func<bool> busy, Action? checkUpdates = null)
    {
        this.store = store; this.whisper = whisper; this.keyboard = keyboard; this.appearance = appearance; this.busy = busy;
        this.textModel = textModel; this.checkUpdates = checkUpdates;
        soundPreview = new SoundPreview(store.Preferences, busy, start => Program.PlaySound(store.Preferences.RecordingSound, start, preview: true));
        OnSettingsLoad(store, textModel);
        Title = "pFlow by Pesh"; WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var area = SystemParameters.WorkArea; double availableWidth = Math.Max(240, area.Width - 32), availableHeight = Math.Max(240, area.Height - 32);
        Width = Math.Min(460, availableWidth); Height = Math.Min(740, availableHeight); MinWidth = Math.Min(420, availableWidth); MinHeight = Math.Min(420, availableHeight);
        Icon = System.Windows.Media.Imaging.BitmapFrame.Create(ThisCopy.Resource("Assets/Pesh.ico"));
        FontFamily = new FontFamily("Segoe UI"); FontSize = 13; UseLayoutRounding = true;
        Resources.MergedDictionaries.Add((ResourceDictionary)Application.LoadComponent(ThisCopy.Component("SettingsStyles.xaml")));
        var canvas = new Grid(); canvas.SetResourceReference(Grid.BackgroundProperty, "PeshBackground"); var glow = new Border { IsHitTestVisible = false }; glow.SetResourceReference(Border.BackgroundProperty, "PeshGlow");
        var blend = new Border { IsHitTestVisible = false }; blend.SetResourceReference(Border.BackgroundProperty, "PeshGlowSecondary");
        canvas.Children.Add(glow); canvas.Children.Add(blend); canvas.Children.Add(page); Content = canvas;
        home = Scroll(General()); ShowHome(); ApplyTheme(); SourceInitialized += (_, _) => ApplyTheme();
        processingTime.Text = ProcessingTimes.Read(store.DirectoryPath);
        var timingRefresh = new System.Windows.Threading.DispatcherTimer(TimeSpan.FromSeconds(1), System.Windows.Threading.DispatcherPriority.Background, (_, _) => { if (IsVisible && !busy()) { soundChoice.IsEnabled = true; processingTime.Text = ProcessingTimes.Read(store.DirectoryPath); } }, Dispatcher);
        Closed += (_, _) => { soundPreview.Cancel(); textDownload?.Cancel(); speechDownload?.Cancel(); timingRefresh.Stop(); };
    }
    static StackPanel Panel() => new() { Margin = new Thickness(20) };
    static TextBlock Text(string value) => new() { Text = value, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 5, 0, 5), LineHeight = 19 };
    static Button Button(string label, Action click) { var b = new Button { Content = label, Margin = new Thickness(0, 4, 0, 4), HorizontalAlignment = HorizontalAlignment.Left }; b.Click += (_, _) => click(); return b; }
    /// Pages, lists and long text boxes scroll by touch (drag or pan) as well as by wheel and keyboard.
    /// A list or text box inside a page pans only while it has something to scroll (WPF would otherwise
    /// swallow the finger: it cancels the manipulation and turns it into mouse input, so the page never
    /// moves); with nothing to scroll the page around it takes the drag. At its end, what the finger
    /// cannot use there moves the page too, instead of nudging the window.
    internal static T Pannable<T>(T element) where T : UIElement
    {
        ScrollViewer.SetPanningMode(element, PanningMode.VerticalOnly);
        if (element is ScrollViewer) return element;
        element.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((sender, e) => {
            if (e.OriginalSource is ScrollViewer inner) ScrollViewer.SetPanningMode(element, inner.ScrollableHeight > 0 ? PanningMode.VerticalOnly : PanningMode.None);
        }));
        element.AddHandler(ManipulationBoundaryFeedbackEvent, new EventHandler<System.Windows.Input.ManipulationBoundaryFeedbackEventArgs>((sender, e) => {
            if (PageAround(element) is { } page) { page.ScrollToVerticalOffset(page.VerticalOffset - e.BoundaryFeedback.Translation.Y); e.Handled = true; }
        }));
        return element;
    }
    /// The nearest scrolling page above an element, or null.
    static ScrollViewer? PageAround(DependencyObject element)
    {
        for (var parent = VisualTreeHelper.GetParent(element); parent != null; parent = VisualTreeHelper.GetParent(parent))
            if (parent is ScrollViewer page && ScrollViewer.GetPanningMode(page) != PanningMode.None) return page;
        return null;
    }
    /// A page: scrolls by pixel (SmoothScroll) with the wheel, by touch with Pannable.
    internal static ScrollViewer Scroll(UIElement content)
    {
        var page = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = content };
        SmoothScroll.Attach(page); return Pannable(page);
    }
    /// History is built fresh each time it opens, so it always shows the latest takes.
    internal void OpenHistoryPage() => ShowPage("View history", History, false);
    void ShowHome() { cancelKeySelection?.Invoke(); page.Content = home; }
    void ShowPage(string title, Func<UIElement> create, bool cache)
    {
        cancelKeySelection?.Invoke();
        if (cache && navigationPages.TryGetValue(title, out var saved)) { page.Content = saved; return; }
        var container = new DockPanel();
        var bar = new Grid { Margin = new Thickness(20, 12, 20, 0) };
        var heading = Text(title); heading.FontWeight = FontWeights.SemiBold; heading.HorizontalAlignment = HorizontalAlignment.Center; heading.VerticalAlignment = VerticalAlignment.Center;
        var back = Button("Back", ShowHome); back.Padding = new Thickness(12, 8, 12, 8); back.HorizontalAlignment = HorizontalAlignment.Left;
        bar.Children.Add(heading); bar.Children.Add(back); DockPanel.SetDock(bar, Dock.Top); container.Children.Add(bar); container.Children.Add(Scroll(create()));
        if (cache) navigationPages[title] = container;
        page.Content = container;
    }
    static StackPanel Section(StackPanel root, string title)
    {
        var label = Text(title.ToUpperInvariant()); label.FontFamily = new FontFamily("Consolas"); label.FontSize = 10; label.Margin = new Thickness(0, 5, 0, 7); label.SetResourceReference(TextBlock.ForegroundProperty, "PeshMuted"); root.Children.Add(label);
        var body = new StackPanel { Margin = new Thickness(16) };
        var card = new Border { Child = body, CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(.75), Margin = new Thickness(0, 0, 0, 16) };
        card.SetResourceReference(Border.BackgroundProperty, "PeshCard"); card.SetResourceReference(Border.BorderBrushProperty, "PeshBorder"); root.Children.Add(card); return body;
    }
    void Navigate(StackPanel root, string title, string detail, Func<UIElement> create, bool cache = true)
    {
        var copy = new StackPanel(); var label = Text(title); label.FontWeight = FontWeights.SemiBold; label.Margin = new Thickness(0, 0, 0, 3); copy.Children.Add(label);
        var hint = Text(detail); hint.FontSize = 12; hint.Margin = new Thickness(0); hint.SetResourceReference(TextBlock.ForegroundProperty, "PeshMuted"); copy.Children.Add(hint);
        var row = new DockPanel(); var glyph = new NavigationGlyph(title) { Width = 20, Height = 24, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center }; DockPanel.SetDock(glyph, Dock.Left); row.Children.Add(glyph); var arrow = Text("›"); arrow.FontSize = 22; arrow.Margin = new Thickness(14, 0, 0, 0); arrow.VerticalAlignment = VerticalAlignment.Center; arrow.SetResourceReference(TextBlock.ForegroundProperty, "PeshMuted"); DockPanel.SetDock(arrow, Dock.Right); row.Children.Add(arrow); row.Children.Add(copy);
        var button = Button(title, () => ShowPage(title, create, cache)); button.Content = row; button.Padding = new Thickness(16); button.Margin = new Thickness(0, 0, 0, 10); button.HorizontalAlignment = HorizontalAlignment.Stretch; button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        System.Windows.Automation.AutomationProperties.SetName(button, title); root.Children.Add(button);
    }
    static UIElement Header()
    {
        var header = new StackPanel { Margin = new Thickness(0, 4, 0, 24) }; var row = new DockPanel();
        var mark = new HeaderMark { Width = 24, Height = 24, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center }; DockPanel.SetDock(mark, Dock.Right); row.Children.Add(mark);
        var pig = new Image { Width = 62, Height = 62, Margin = new Thickness(0, 0, 12, 0), Source = new System.Windows.Media.Imaging.BitmapImage(ThisCopy.Resource("Assets/PeshMark.png")) }; DockPanel.SetDock(pig, Dock.Left); row.Children.Add(pig);
        var identity = new StackPanel { VerticalAlignment = VerticalAlignment.Center }; identity.Children.Add(new TextBlock { Text = "pFlow", FontSize = 32, FontWeight = FontWeights.Bold });
        var by = new TextBlock { Text = "B Y  P E S H", FontSize = 10, FontFamily = new FontFamily("Consolas"), Margin = new Thickness(2, 1, 0, 0) }; by.SetResourceReference(TextBlock.ForegroundProperty, "PeshMuted"); identity.Children.Add(by); row.Children.Add(identity); header.Children.Add(row);
        var line = new Border { Height = 2, CornerRadius = new CornerRadius(1), Margin = new Thickness(0, 18, 0, 0) }; line.SetResourceReference(Border.BackgroundProperty, "PeshGradient"); header.Children.Add(line); return header;
    }
    void Save() { try { store.SavePreferences(); appearance(); ApplyTheme(); } catch (Exception error) { MessageBox.Show(error.Message, "Settings were not saved"); } }
    void ApplyTheme() => PeshTheme.Apply(this, store.Preferences);
    CheckBox Check(StackPanel panel, string label, string explanation, bool value, Action<bool>? change = null)
    {
        var check = new CheckBox { Content = label, IsChecked = value, Margin = new Thickness(0, 1, 0, 1) };
        System.Windows.Automation.AutomationProperties.SetName(check, label);
        if (change != null) {
            void Changed(object sender, RoutedEventArgs e) { change(check.IsChecked == true); Save(); }
            check.Checked += Changed; check.Unchecked += Changed;
        }
        panel.Children.Add(check);
        var line = Muted(explanation); line.Margin = new Thickness(1, 0, 1, 10); panel.Children.Add(line);
        System.Windows.Automation.AutomationProperties.SetHelpText(check, explanation);
        return check;
    }
    UIElement General()
    {
        var root = Panel(); root.Children.Add(Header());
        AppearanceCard(root);
        StackPanel p;
        Navigate(root, "Templates", "Choose a report format or use plain dictation.", Templates, cache: false);
        Navigate(root, "Usage statistics", "Daily words, speaking pace, and activity by app.", Statistics, false);
        Navigate(root, "View history", "Find a past dictation and copy it.", History, cache: false);
        Navigate(root, "Dictionary", "Help pFlow learn words and names it misses.", Dictionary);
        p = Section(root, "Shortcut"); p.Children.Add(Text("Activation key"));
        var activation = new ComboBox { ItemsSource = KeyLabels.Options(store.Preferences.ActivationKey, keyboard.LayoutHasAltGr), DisplayMemberPath = "Name", SelectedValuePath = "Id", SelectedValue = store.Preferences.ActivationKey, Margin = new Thickness(0, 0, 0, 8) };
        var optionStyle = new Style(typeof(ComboBoxItem), (Style)FindResource(typeof(ComboBoxItem)));
        optionStyle.Setters.Add(new Setter(System.Windows.Automation.AutomationProperties.NameProperty, new System.Windows.Data.Binding("Name")));
        activation.ItemContainerStyle = optionStyle;
        System.Windows.Automation.AutomationProperties.SetName(activation, "Activation key"); p.Children.Add(activation);
        KeyCapture? learning = null; bool updatingPicker = false;
        var shortcutHelp = Text(ShortcutHelp()); p.Children.Add(shortcutHelp);
        // A saved key pFlow had to change on this PC (Preferences.FitActivationKey) is said once, here.
        var shortcutNotice = Text(ActivationKeys.MovedNote(store.Preferences.MovedActivationKey) ?? "Choose a common key above, or press a key to set your own. Used alone, your chosen key records instead of its usual action. Shortcuts still work."); p.Children.Add(shortcutNotice);
        if (store.Preferences.MovedActivationKey != null) {
            store.Preferences.MovedActivationKey = null;
            try { store.SavePreferences(); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        Button learn = null!, cancelKey = null!;
        System.Windows.Threading.DispatcherTimer timeout = null!;
        learn = Button("Press a key", BeginSelection); cancelKey = Button("Cancel key selection", () => CancelSelection()); cancelKey.Visibility = Visibility.Collapsed;
        var keyButtons = new WrapPanel(); keyButtons.Children.Add(learn); keyButtons.Children.Add(cancelKey); p.Children.Add(keyButtons);
        p.Children.Add(Text("Fn works only if your keyboard sends it as a keyboard key to Windows. Menu / App and App buttons may have different names; press yours to detect it. Escape cancels key selection."));
        timeout = new System.Windows.Threading.DispatcherTimer(TimeSpan.FromSeconds(15),System.Windows.Threading.DispatcherPriority.Background,(_,_) => CancelSelection("No usable key was detected. Try another key. Some Fn buttons send no keyboard key to Windows."),Dispatcher); timeout.Stop();
        string ShortcutHelp() => $"Hold {KeyLabels.Name(ActivationKeys.Resolve(store.Preferences.ActivationKey))} to dictate. Release to insert. Double-tap within 300 ms for continuous recording; tap again to finish. You can also click the waveform to start and stop; drag it to move.";
        void RefreshPicker() {
            updatingPicker = true;
            try { activation.ItemsSource = KeyLabels.Options(store.Preferences.ActivationKey, keyboard.LayoutHasAltGr); activation.SelectedValue = store.Preferences.ActivationKey; }
            finally { updatingPicker = false; }
            shortcutHelp.Text = ShortcutHelp();
        }
        void SaveKey(ActivationKey key) {
            string previous = store.Preferences.ActivationKey;
            if (busy() || !keyboard.CanRebind) { RefreshPicker(); shortcutNotice.Text = "Finish or cancel dictation and release its key before changing the shortcut."; return; }
            try {
                keyboard.SelectActivationKey(key.Id); store.Preferences.ActivationKey = key.Id;
                try { store.SavePreferences(); }
                catch { store.Preferences.ActivationKey = previous; keyboard.SelectActivationKey(previous); throw; }
                RefreshPicker(); shortcutNotice.Text = $"Activation key saved: {KeyLabels.Name(key)}.";
            } catch (Exception error) { RefreshPicker(); shortcutNotice.Text = error.Message; }
        }
        void CancelSelection(string message = "Key selection canceled.") {
            if (learning == null) return;
            learning = null; timeout.Stop(); keyboard.CancelKeyCapture(); activation.IsEnabled = true; learn.IsEnabled = true; cancelKey.Visibility = Visibility.Collapsed;
            shortcutNotice.Text = message;
        }
        cancelKeySelection = () => CancelSelection();
        void BeginSelection() {
            if (busy() || !keyboard.CanRebind) { shortcutNotice.Text = "Finish or cancel dictation and release its key first."; return; }
            try {
                Activate(); learning = keyboard.BeginKeyCapture(); activation.IsEnabled = false; learn.IsEnabled = false; cancelKey.Visibility = Visibility.Visible;
                shortcutNotice.Text = "Press one key on its own, then release it. Escape cancels."; timeout.Start();
            } catch (Exception error) { shortcutNotice.Text = error.Message; }
        }
        // Start after the button's opening Enter/Space has been released.
        learn.PreviewKeyDown += (_, e) => { if (e.Key is System.Windows.Input.Key.Enter or System.Windows.Input.Key.Space) e.Handled = true; };
        learn.PreviewKeyUp += (_, e) => { if (e.Key is System.Windows.Input.Key.Enter or System.Windows.Input.Key.Space) { e.Handled = true; BeginSelection(); } };
        void Captured(KeyCapture owner, ActivationKey? key, string? issue) {
            if (!ReferenceEquals(owner,learning)) return;
            CancelSelection(issue ?? "Key detected.");
            if (key != null) SaveKey(key);
        }
        activation.SelectionChanged += (_, _) => {
            if (!updatingPicker && activation.SelectedValue is string id && id != store.Preferences.ActivationKey) SaveKey(ActivationKeys.Resolve(id));
        };
        var mapping = Text("Press an activation key to check what this keyboard sends."); mapping.FontSize = 12; mapping.SetResourceReference(TextBlock.ForegroundProperty,"PeshMuted"); p.Children.Add(mapping);
        void Mapping(uint vk, uint scan) {
            var selected = ActivationKeys.Resolve(keyboard.ActivationKey);
            mapping.Text = $"Last detected: {KeyLabels.Name(selected.Matches(vk,scan) ? selected : ActivationKeys.FromEvent(vk,scan))}.";
        }
        keyboard.PhysicalKey += Mapping; keyboard.KeyCaptured += Captured;
        Deactivated += (_,_) => CancelSelection(); StateChanged += (_,_) => { if (WindowState == WindowState.Minimized) CancelSelection(); };
        Closed += (_,_) => { CancelSelection(); timeout.Stop(); keyboard.PhysicalKey -= Mapping; keyboard.KeyCaptured -= Captured; };
        p = Section(root, "Live text");
        string saved = LiveTextModes.Resolve(store.Preferences.LiveTextMode);
        var liveSetupNote = Muted("Live words at the cursor need the pFlow installer's permission step. Run pFlow Setup again to turn them on; until then, pFlow uses its preview.");
        liveSetupNote.Margin = new Thickness(0, 6, 0, 4);
        void RefreshLiveSetup(string mode) => liveSetupNote.Visibility = LiveTextModes.ShowsPreview(mode) && !TextServiceRegistration.IsRegistered()
            ? Visibility.Visible : Visibility.Collapsed;
        Check(p, "Show my words in the app while I talk",
            "On: your words show at the cursor as you speak. If an app cannot show them, a small preview does. Off: your words go in after you stop talking.",
            saved == LiveTextModes.Show, on => {
                store.Preferences.LiveTextMode = on ? LiveTextModes.Show : LiveTextModes.Off;
                RefreshLiveSetup(store.Preferences.LiveTextMode);
            });
        RefreshLiveSetup(saved);
        p.Children.Add(liveSetupNote);
        p = Section(root, "Dictation");
        Check(p, "Keep my words on the clipboard after pasting",
            "On: you can paste your words again. Off: you keep what you copied before.",
            store.Preferences.CopyDictationToClipboard, x => store.Preferences.CopyDictationToClipboard = x);
        var soundRow = new StackPanel { Visibility = store.Preferences.Sounds ? Visibility.Visible : Visibility.Collapsed };
        Check(p, SoundPreference.Label, "On: you hear a short sound each time. Off: no sound.",
            store.Preferences.Sounds, on => {
                SoundPreference.Apply(store.Preferences, on);
                if (!on) soundPreview.Cancel();
                soundRow.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            });
        soundRow.Children.Add(Text("Choose the sound"));
        System.Windows.Automation.AutomationProperties.SetName(soundChoice, "Choose the sound");
        soundChoice.ItemsSource = RecordingSound.All;
        soundChoice.SelectedItem = RecordingSound.Resolve(store.Preferences.RecordingSound);
        soundChoice.IsEnabled = !busy();
        soundChoice.SelectionChanged += (_, _) => {
            if (soundChoice.SelectedItem is not RecordingSound choice) return;
            store.Preferences.RecordingSound = choice.Id;
            Save();
            _ = soundPreview.Play();
        };
        soundRow.Children.Add(soundChoice); p.Children.Add(soundRow);
        Check(p, "Split long dictations into paragraphs",
            "On: pFlow starts new paragraphs between sentences. Off: pFlow adds no paragraph breaks.",
            store.Preferences.Paragraphs, x => store.Preferences.Paragraphs = x);
        Check(p, "Tidy up my words after I stop talking",
            "On: pFlow removes filler words and fixes capitals and spacing in English. Off: your words go in just as you said them.",
            store.Preferences.Cleanup, x => store.Preferences.Cleanup = x);
        p = Section(root, "Report templates (optional)");
        if (textModel.Supported) {
            var ai = new StackPanel();
            Check(ai, "Use AI on this PC to sort reports and fix spellings",
                "On: a downloaded AI model sorts report sections and helps pick dictionary spellings. Off: pFlow does not use it, and templates that need it are switched off.",
                store.Preferences.UseLocalAI, x => OnUseLocalAIChanged(store, textModel, x));
            void RefreshModel() {
                ai.Visibility = textModel.CurrentInstalled ? Visibility.Visible : Visibility.Collapsed;
                modelStatus.Visibility = textModel.CurrentInstalled ? Visibility.Collapsed : Visibility.Visible;
                modelStatus.Text = textModel.Status;
            }
            RefreshModel();
            p.Children.Add(ai); p.Children.Add(modelStatus);
            textDownload = new DownloadControl("Text model", LocalTextModel.Current.Size, () => textModel.CurrentInstalled, textModel.Download, Blocked, RefreshModel);
            p.Children.Add(textDownload);
        } else p.Children.Add(Text(LocalTextModel.UnsupportedReason));
        p = Section(root, "Speech recognition");
        p.Children.Add(Text("Language"));
        var languages = new Dictionary<string, string> { ["en"] = "English", ["es"] = "Spanish", ["fr"] = "French", ["de"] = "German", ["it"] = "Italian", ["pt"] = "Portuguese", ["zh"] = "Chinese", ["ja"] = "Japanese", ["ko"] = "Korean", ["hi"] = "Hindi", ["ar"] = "Arabic" };
        if (!languages.ContainsKey(store.Preferences.Language)) languages[store.Preferences.Language] = store.Preferences.Language;
        var language = new ComboBox { ItemsSource = languages, DisplayMemberPath = "Value", SelectedValuePath = "Key", SelectedValue = store.Preferences.Language, Margin = new Thickness(0, 0, 0, 10) };
        System.Windows.Automation.AutomationProperties.SetName(language, "Speech language");
        language.SelectionChanged += (_, _) => { if (language.SelectedValue is string value) { store.Preferences.Language = value; store.SavePreferences(); } };
        p.Children.Add(language);
        // A model-free update keeps Whisper while the new listener downloads.
        var listeners = new[] { new { Id = SpeechListeners.Whisper, Name = "Whisper small" }, new { Id = SpeechListeners.Parakeet, Name = "Parakeet v3 (default)" } };
        p.Children.Add(Text("Speech listener"));
        var listener = new ComboBox { ItemsSource = listeners, DisplayMemberPath = "Name", SelectedValuePath = "Id", SelectedValue = SpeechListeners.Resolve(store.Preferences.SpeechListener), Margin = new Thickness(0, 0, 0, 10) };
        var speechModel = Text("");
        listener.IsEnabled = !busy();
        listener.SelectionChanged += async (_, _) => {
            if (listener.SelectedValue is not string value || value == SpeechListeners.Resolve(store.Preferences.SpeechListener)) return;
            if (value == SpeechListeners.Parakeet) {
                listener.IsEnabled = false;
                try { await whisper.ParakeetModelDownload.Verify(CancellationToken.None); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) {
                    listener.SelectedValue = SpeechListeners.Resolve(store.Preferences.SpeechListener);
                    MessageBox.Show("Download Parakeet below before switching. Whisper is still available.", "pFlow"); return;
                } finally { listener.IsEnabled = !busy(); }
            }
            string previous = store.Preferences.SpeechListener;
            try { store.Preferences.SpeechListener = value; store.SavePreferences(); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) {
                store.Preferences.SpeechListener = previous; listener.SelectedValue = previous;
                MessageBox.Show("Your listener choice could not be saved. Your current listener is still selected.", "pFlow");
            }
            ShowSpeechStatus();
        };
        p.Children.Add(listener);
        p.Children.Add(Muted("Whisper shows live words and is the backup if Parakeet cannot finish. Parakeet supports 25 languages on x64 and ARM64; other languages and x86 use Whisper."));
        void ShowSpeechStatus() {
            bool parakeet = SpeechListeners.Resolve(store.Preferences.SpeechListener) == SpeechListeners.Parakeet;
            long size = parakeet ? ParakeetModel.Files.Sum(f => f.Bytes) : SpeechModels.Small.Bytes;
            bool present = parakeet ? whisper.ParakeetFilesPresent : whisper.FilesPresent;
            bool supported = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture != System.Runtime.InteropServices.Architecture.X86;
            // The download control already shows the installed Parakeet status.
            speechModel.Visibility = parakeet && supported && present ? Visibility.Collapsed : Visibility.Visible;
            speechModel.Text = parakeet && !supported ? "Not available on this processor · Whisper works offline" : present ? $"Downloaded · {FileSize.Describe(size)} · works offline"
                : "Not downloaded · choose Download below";
            System.Windows.Automation.AutomationProperties.SetName(speechModel, speechModel.Text);
        }
        ShowSpeechStatus(); p.Children.Add(speechModel);
        if (RuntimeInformation.ProcessArchitecture != Architecture.X86) {
            speechDownload = new DownloadControl("Parakeet", ParakeetModel.Files.Sum(f => f.Bytes), () => whisper.ParakeetFilesPresent, whisper.ParakeetModelDownload.Download, Blocked, ShowSpeechStatus);
            p.Children.Add(speechDownload);
        }
        if (whisper.OwnCopyNote is { } ownCopy) { var note = Text(ownCopy); note.FontSize = 12; note.SetResourceReference(TextBlock.ForegroundProperty, "PeshMuted"); p.Children.Add(note); }
        p.Children.Add(processingTime);
        p.Children.Add(Text($"Microphone devices: {WaveRecorder.waveInGetNumDevs()}. Windows microphone access must allow desktop apps."));
        p = Section(root, "General");
        LoginSwitch(p);
        p = Section(root, "Updates"); p.Children.Add(Text("pFlow " + UpdateWindow.CurrentVersion + " · " + whisper.EngineDescription));
        p.Children.Add(Button("Check for updates", () => this.checkUpdates?.Invoke()));
        p.Children.Add(Text("Checks GitHub only when you ask. Settings and History are kept during updates."));
        Troubleshooting(Section(root, "Troubleshooting"));
        p = Section(root, "Privacy"); p.Children.Add(Text("Recordings are deleted after processing. Settings and History stay in your Windows user folder. Model downloads need the internet; recording and transcription do not. No cloud model or account is used."));
        return root;
    }
    /// W5, the Mac's Settings > Troubleshooting: one switch, off by default; "Save log…" only while it is on.
    /// Turning it off deletes the log at once (TroubleshootingLog.Switch).
    void Troubleshooting(StackPanel p)
    {
        bool on = store.Preferences.TroubleshootingLog;
        var save = new StackPanel { Visibility = on ? Visibility.Visible : Visibility.Collapsed };
        var saved = Muted(""); saved.Visibility = Visibility.Collapsed;
        Check(p, TroubleshootingSave.Title, TroubleshootingSave.Note, on, x => {
            store.Preferences.TroubleshootingLog = x; InsertionLog.Log?.Switch(x);
            save.Visibility = x ? Visibility.Visible : Visibility.Collapsed; saved.Visibility = Visibility.Collapsed;
        });
        var rule = new Border { Height = 1, Margin = new Thickness(0, 10, 0, 6) }; rule.SetResourceReference(Border.BackgroundProperty, "PeshBorder"); save.Children.Add(rule);
        var title = Text(TroubleshootingSave.SaveTitle); title.FontWeight = FontWeights.SemiBold; title.Margin = new Thickness(0, 2, 0, 0); save.Children.Add(title);
        save.Children.Add(Muted(TroubleshootingSave.SaveDetail));
        save.Children.Add(Button(TroubleshootingSave.ButtonLabel, () => {
            if (InsertionLog.Log is not { } log || TroubleshootingSave.Ask(this, log, whisper, store, keyboard.ActivationKey) is not string line) return;
            saved.Text = line; saved.Visibility = Visibility.Visible;
        }));
        save.Children.Add(saved); p.Children.Add(save);
    }
    /// A secondary line: smaller, in the muted ink.
    static TextBlock Muted(string value) { var line = Text(value); line.FontSize = 12; line.SetResourceReference(TextBlock.ForegroundProperty, "PeshMuted"); return line; }
    void LoginSwitch(StackPanel panel)
    {
        var box = Check(panel, "Open pFlow when I log in", "On: pFlow opens automatically. Off: you open it yourself.", false);
        var note = Muted(""); note.Visibility = Visibility.Collapsed;
        panel.Children.Add(note);
        BindLogin(box, Registry.CurrentUser, text => {
            note.Text = text;
            note.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        });
    }
    internal static void BindLogin(CheckBox box, RegistryKey user, Action<string> report)
    {
        const string runKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string failure = "pFlow couldn't change this. Try again.";
        var name = ThisCopy.Identity.RunValue;
        bool reading = false;
        void Read()
        {
            reading = true;
            try {
                using var run = user.OpenSubKey(runKey);
                bool on = run?.GetValue(name) != null;
                bool disabled = on && new[] { "Run", "Run32" }.Any(folder => {
                    using var approval = user.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\" + folder);
                    return LoginChoice.Disabled(approval?.GetValue(name));
                });
                box.IsChecked = on && !disabled;
                if (disabled) {
                    box.IsEnabled = false;
                    report("Windows has turned this off. You can turn it on in Startup apps.");
                }
            } catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException) {
                box.IsEnabled = false;
                report(failure);
            } finally { reading = false; }
        }
        Read();
        box.Checked += Changed;
        box.Unchecked += Changed;
        void Changed(object sender, RoutedEventArgs args)
        {
            if (reading || !box.IsEnabled) return;
            report("");
            try {
                using var key = user.CreateSubKey(runKey);
                if (box.IsChecked == true) key.SetValue(name, "\"" + Environment.ProcessPath + "\"");
                else key.DeleteValue(name, false);
            } catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException) {
                report(failure);
            }
            Read();
        }
    }
    string? Blocked() => busy() ? "Finish or cancel dictation first." : null;
    UIElement Dictionary()
    {
        var p = Panel(); p.Children.Add(Text("Learned terms help speech recognition pick the right spelling. Exact replacements change only whole words or phrases and never cascade."));
        var terms = Pannable(new TextBox { Text = string.Join("\n", store.Preferences.DictionaryTerms), AcceptsReturn = true, Height = 100, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }); p.Children.Add(terms);
        p.Children.Add(Button("Save learned terms", () => { store.Preferences.DictionaryTerms = terms.Text.Split('\n').Select(x => x.Trim()).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList(); Save(); }));
        var list = Pannable(new ListBox { Height = 150 }); void Refresh() => list.ItemsSource = store.Preferences.DictionaryReplacements.Select(x => $"{x.Heard} → {x.Replacement}").ToList(); Refresh(); p.Children.Add(list);
        p.Children.Add(Text("Heard")); var heard = new TextBox(); p.Children.Add(heard); p.Children.Add(Text("Replace with")); var replacement = new TextBox(); p.Children.Add(replacement);
        p.Children.Add(Button("Save replacement", () => { if (string.IsNullOrWhiteSpace(heard.Text) || string.IsNullOrWhiteSpace(replacement.Text)) return; var entry = store.Preferences.DictionaryReplacements.FirstOrDefault(x => x.Heard.Equals(heard.Text.Trim(), StringComparison.OrdinalIgnoreCase)); if (entry == null) store.Preferences.DictionaryReplacements.Insert(0, new() { Heard = heard.Text.Trim(), Replacement = replacement.Text.Trim() }); else entry.Replacement = replacement.Text.Trim(); Save(); Refresh(); }));
        p.Children.Add(Button("Delete selected replacement", () => { if (list.SelectedIndex >= 0) { store.Preferences.DictionaryReplacements.RemoveAt(list.SelectedIndex); Save(); Refresh(); } }));
        return p;
    }
    UIElement Templates()
    {
        var p = Panel();
        if (textModel.Supported && !textModel.FilesPresent)
            p.Children.Add(Button("Get the text model in Settings", ShowHome));
        p.Children.Add(Text("General notes is an example you can use or change. Choose a template below, or use plain dictation without a format."));
        p.Children.Add(Text("For one take, start with 'Template' and the name, its spoken name or most of it. Say 'Template General notes. Call Sam about the roof.' for General notes. Choose plain dictation below to turn off the saved format."));
        var choices = new StackPanel(); p.Children.Add(choices);
        var current = Text(""); p.Children.Add(current);
        var preview = new StackPanel(); p.Children.Add(preview);
        var empty = Text("No templates yet. Create one below whenever you need it."); empty.Visibility = store.Preferences.Templates.Count == 0 ? Visibility.Visible : Visibility.Collapsed; p.Children.Add(empty);
        var editor = Pannable(new TextBox { AcceptsReturn = true, AcceptsTab = true, FontFamily = new FontFamily("Consolas"), Height = 280, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto });
        p.Children.Add(Text("Template name")); var name = new TextBox(); System.Windows.Automation.AutomationProperties.SetName(name, "Template name"); p.Children.Add(name);
        var create = Button("New template", () => { var t = new DictationTemplate { Name = name.Text.Trim(), Sections = [new() { Title = "Narrative", IncludeFullDictation = true }] }; editor.Text = JsonSerializer.Serialize(t, StateStore.Json); });
        create.IsEnabled = false; name.TextChanged += (_, _) => create.IsEnabled = !string.IsNullOrWhiteSpace(name.Text); p.Children.Add(create);
        void ShowTemplate(DictationTemplate? selected) {
            current.Text = selected == null ? "In use: Plain dictation" : "In use: " + selected.Name;
            preview.Children.Clear();
            if (selected == null) { editor.Text = ""; preview.Children.Add(Text("Your words without template headings or sections.")); return; }
            editor.Text = JsonSerializer.Serialize(selected, StateStore.Json);
            preview.Children.Add(Text("Title: " + (string.IsNullOrWhiteSpace(selected.Title) ? "No title" : selected.Title)));
            if (!string.IsNullOrWhiteSpace(selected.Instructions)) preview.Children.Add(Text(selected.Instructions));
            preview.Children.Add(Text("Headings: " + selected.HeadingStyle + (selected.BoldHeadings == true ? ", bold" : "")));
            foreach (var section in selected.Sections) {
                string format = section.IncludeFullDictation == true ? "Full dictation" : section.Summarize ? "Summary" : "Selected details";
                if (section.Bullets) format += ", bullet points";
                preview.Children.Add(Text(section.Title + " · " + format + ". " + section.Instructions));
            }
            preview.Children.Add(Text("When nothing was mentioned: " + selected.MissingText));
        }
        bool refreshingChoices = false;
        void RefreshChoices() {
            refreshingChoices = true;
            OnSettingsLoad(store, textModel);
            var availability = textModel.Availability(store.Preferences);
            choices.Children.Clear();
            void AddChoice(string label, DictationTemplate? template) {
                bool choosable = TemplateAvailability.CanChoose(template, availability);
                string? reason = TemplateAvailability.UnavailableReason(template, availability);
                var choice = new RadioButton {
                    Content = label,
                    GroupName = "ActiveTemplate",
                    Margin = new Thickness(0, 4, 0, reason == null ? 4 : 1),
                    IsEnabled = choosable,
                    Opacity = choosable ? 1.0 : 0.55,
                    IsChecked = template == null ? store.Preferences.ActiveTemplateId == null : store.Preferences.ActiveTemplateId == template.Id
                };
                choice.SetResourceReference(Control.ForegroundProperty, choosable ? "PeshText" : "PeshMuted");
                System.Windows.Automation.AutomationProperties.SetName(choice, label);
                choice.Checked += (_, _) => {
                    if (refreshingChoices || !OnTemplateChoiceSelected(store, textModel, template)) return;
                    ShowTemplate(template); Save();
                };
                choices.Children.Add(choice);
                if (reason != null) {
                    var why = Muted(reason);
                    why.Margin = new Thickness(24, 0, 0, 6);
                    choices.Children.Add(why);
                }
            }
            AddChoice("Plain dictation", null);
            foreach (var template in store.Preferences.Templates) AddChoice(template.Name, template);
            ShowTemplate(store.Preferences.Templates.FirstOrDefault(t => t.Id == store.Preferences.ActiveTemplateId));
            refreshingChoices = false;
        }
        RefreshChoices(); p.Children.Add(editor);
        p.Children.Add(Button("Save template JSON", () => {
            try {
                var t = JsonSerializer.Deserialize<DictationTemplate>(editor.Text, StateStore.Json) ?? throw new InvalidDataException("Enter a template first.");
                if (string.IsNullOrWhiteSpace(t.Name) || t.Sections == null || t.Sections.Count == 0 || t.Sections.Any(x => x == null || x.Title == null)) throw new InvalidDataException("A template needs a name and sections.");
                int index = store.Preferences.Templates.FindIndex(x => x.Id == t.Id); if (index < 0) store.Preferences.Templates.Add(t); else store.Preferences.Templates[index] = t;
                empty.Visibility = Visibility.Collapsed; RefreshChoices(); Save();
            } catch (Exception e) { MessageBox.Show(e.Message, "Template was not saved"); }
        }));

        return p;
    }
    UIElement History()
    {
        // No sideways scrolling: a row's first words trim with an ellipsis at the list's edge instead.
        var list = Pannable(new ListBox { MinHeight = 120, Margin = new Thickness(0, 0, 0, 12) }); ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled); System.Windows.Automation.AutomationProperties.SetName(list, "Past dictations");
        // The rows are all one height: the list is never shorter than two of them, and the remainder
        // below a whole number of them becomes bottom padding, so no row is ever sliced mid-glyph.
        void WholeRows() {
            if (list.Items.Count == 0 || list.Items[0] is not ListBoxItem first || first.ActualHeight <= 0) return;
            double frame = list.BorderThickness.Top + list.BorderThickness.Bottom + 12;
            list.MinHeight = Math.Max(120, 2 * first.ActualHeight + frame);
            double inner = Math.Max(list.ActualHeight, list.MinHeight) - frame, rest = inner - Math.Floor(inner / first.ActualHeight) * first.ActualHeight;
            list.Padding = new Thickness(6, 6, 6, 6 + rest);
        }
        list.SizeChanged += (_, _) => WholeRows(); list.Loaded += (_, _) => WholeRows();
        var empty = Text("No dictations yet. Your takes appear here."); empty.SetResourceReference(TextBlock.ForegroundProperty, "PeshMuted"); empty.Margin = new Thickness(10, 8, 10, 8); empty.VerticalAlignment = VerticalAlignment.Top;
        var text = Pannable(new TextBox { AcceptsReturn = true, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, MinHeight = 120, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }); System.Windows.Automation.AutomationProperties.SetName(text, "Dictation text");
        var result = Text(""); result.FontSize = 12; result.SetResourceReference(TextBlock.ForegroundProperty, "PeshMuted"); result.Margin = new Thickness(0, 8, 0, 8);
        // Through the one clipboard write (ClipboardLease): private to clipboard history and the cloud clipboard.
        var copy = Button("Copy", () => {
            if (list.SelectedItem is not ListBoxItem { Tag: Transcript t }) return;
            try { ClipboardLease.KeepCopy(new System.Windows.Interop.WindowInteropHelper(this).Handle, t.Text); }
            catch (Exception error) when (error is InvalidOperationException or OutOfMemoryException) { InsertionLog.Record("history copy failed: " + error.Message); }
        }); copy.Margin = new Thickness(0, 0, 10, 0); copy.IsEnabled = false;
        var delete = Button("Delete", () => { }); delete.Margin = new Thickness(0); delete.IsEnabled = false;
        void Refresh() {
            list.Items.Clear();
            foreach (var t in store.History) {
                var row = new StackPanel();
                var when = Text(HistoryRow.When(t.CreatedAt, DateTimeOffset.Now) + "  ·  " + HistoryRow.Status(t.InsertionStatus)); when.FontSize = 12; when.Margin = new Thickness(0, 0, 0, 2); when.SetResourceReference(TextBlock.ForegroundProperty, "PeshMuted"); row.Children.Add(when);
                var words = Text(HistoryRow.Words(t.Text)); words.TextWrapping = TextWrapping.NoWrap; words.TextTrimming = TextTrimming.CharacterEllipsis; words.Margin = new Thickness(0); row.Children.Add(words);
                var item = new ListBoxItem { Content = row, Tag = t }; System.Windows.Automation.AutomationProperties.SetName(item, when.Text + " — " + words.Text); list.Items.Add(item);
            }
            empty.Visibility = list.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed; list.UpdateLayout(); WholeRows();
            text.Clear(); result.Text = ""; copy.IsEnabled = delete.IsEnabled = false;
        }
        list.SelectionChanged += (_, _) => {
            if (list.SelectedItem is ListBoxItem { Tag: Transcript t }) { text.Text = t.Text; result.Text = t.InsertionStatus; copy.IsEnabled = delete.IsEnabled = true; }
        };
        delete.Click += (_, _) => { if (list.SelectedItem is ListBoxItem { Tag: Transcript t }) { store.Delete(t.Id); Refresh(); } };
        Refresh();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal }; buttons.Children.Add(copy); buttons.Children.Add(delete);
        // The list and the text share the window's height; the page scrolls only below MinHeight.
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(2, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(3, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var top = new Grid(); top.Children.Add(list); top.Children.Add(empty);
        Grid.SetRow(top, 0); Grid.SetRow(text, 1); Grid.SetRow(result, 2); Grid.SetRow(buttons, 3);
        grid.Children.Add(top); grid.Children.Add(text); grid.Children.Add(result); grid.Children.Add(buttons);
        var frame = new Border { Child = grid, Padding = new Thickness(20), MinHeight = 440 };
        frame.SetBinding(FrameworkElement.HeightProperty, new System.Windows.Data.Binding("ViewportHeight") { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(ScrollViewer), 1) });
        return frame;
    }
}
