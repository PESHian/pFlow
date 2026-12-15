namespace PFlow.Windows;

internal sealed partial class SettingsWindow
{
    void ListenerList(StackPanel panel, ComboBox language, Dictionary<string,string> languages)
    {
        var rows = new StackPanel();
        panel.Children.Add(Text("Speech listeners"));
        panel.Children.Add(Muted("Listeners turn speech into words on this device. Your recording stays here."));
        panel.Children.Add(rows);
        var progress = new ProgressBar { Minimum = 0, Height = 8 };
        var status = Text("");
        void Progress(long bytes)
        {
            if (listeners.Downloading is not { } pack) return;
            progress.Value = bytes;
            status.Text = $"Downloading… {bytes / 1000000} MB of {Math.Round(pack.Bytes / 1e6)} MB";
        }
        void Render()
        {
            rows.Children.Clear();
            string label = languages[listeners.Language];
            var recommended = listeners.Recommended;
            language.IsEnabled = !listeners.Checking && (listeners.Pending == null || listeners.Downloading != null);
            if (listeners.Offer) {
                rows.Children.Add(Text("You can start dictating now."));
                string offer = $"Whisper Base is included. For {label}, try {recommended.Name}.";
                if (!listeners.Checking && !listeners.Ready(recommended)) offer += " You can keep dictating while it downloads.";
                rows.Children.Add(Muted(offer));
            }
            if (listeners.Message.Length > 0) rows.Children.Add(Text(listeners.Message));
            if (listeners.Deferred && listeners.Active != null) {
                rows.Children.Add(Text("Your listeners still work. Free up space so pFlow can keep them for the next update."));
                if (!listeners.Checking && listeners.Pending == null) rows.Children.Add(Button("Try again", async () => await listeners.Scan()));
            }
            foreach (var pack in new[] { recommended, ListenerPack.Base, recommended == ListenerPack.Small ? ListenerPack.Parakeet : ListenerPack.Small }) {
                bool ready = listeners.Ready(pack), active = pack == listeners.Active;
                rows.Children.Add(Text($"{pack.Name} · {Math.Round(pack.Bytes / 1e6)} MB"));
                rows.Children.Add(Muted(pack == ListenerPack.Base ? "Shows words while you talk and can finish your dictation offline."
                    : pack == ListenerPack.Small ? "Works in many languages, including Chinese, Japanese and Arabic."
                    : "A good choice for English and 24 other languages."));
                if (listeners.Downloading == pack) {
                    progress.Maximum = pack.Bytes; Progress(listeners.Received);
                    rows.Children.Add(status); rows.Children.Add(progress);
                    rows.Children.Add(Button("Stop download", listeners.Stop)); continue;
                }
                bool paused = pack != ListenerPack.Base && listeners.Partial(pack) > 0;
                if (paused) {
                    rows.Children.Add(Muted("Download paused."));
                    if (listeners.Pending == null && !listeners.Checking) rows.Children.Add(Button("Delete download", () => listeners.Delete(pack)));
                }
                if (pack == ListenerPack.Parakeet && recommended != pack) {
                    rows.Children.Add(Muted(Environment.Is64BitProcess ? $"Parakeet doesn’t support {label}." : "Parakeet isn’t available on this PC."));
                    continue;
                }
                if (listeners.Checking && !active) { rows.Children.Add(Muted($"Checking {pack.Name}…")); continue; }
                if (pack == ListenerPack.Base) {
                    if (!ready) { rows.Children.Add(Muted("Run pFlow Setup to add Whisper Base.")); continue; }
                    rows.Children.Add(Muted("Included"));
                    if (active) {
                        rows.Children.Add(Muted($"Whisper Base can miss words. If that happens in {label}, try {recommended.Name}."));
                        rows.Children.Add(Muted("Long recordings can take longer to finish with Whisper Base."));
                    }
                }
                if (listeners.Damaged.Contains(pack) && listeners.Message.Length == 0) rows.Children.Add(Muted($"{pack.Name} is damaged. Download it again."));
                if (active || ready) rows.Children.Add(Muted(active ? "In use" : "Ready"));
                if (active && pack.Id != SpeechListeners.Resolve(store.Preferences.SpeechListener))
                    rows.Children.Add(Muted($"Using {pack.Name} for {label}."));
                if (listeners.Pending != null || listeners.Checking || active) continue;
                string action = listeners.Retry == pack ? "Try again" : ready ? $"Use {pack.Name}" : paused ? "Resume download" : listeners.Damaged.Contains(pack) ? "Download again" : $"Download and use {pack.Name} ({Math.Round(pack.Bytes / 1e6)} MB)";
                rows.Children.Add(Button(action, async () => await listeners.Use(pack)));
                if (listeners.Offer && pack == recommended) rows.Children.Add(Button("Not now", () => { listeners.Offer = false; Render(); }));
            }
        }
        listeners.Changed += Render; listeners.Progress += Progress;
        Closed += (_, _) => { listeners.Offer = false; listeners.Changed -= Render; listeners.Progress -= Progress; };
        language.SelectionChanged += async (_, _) => {
            if (language.SelectedValue is not string value || value == store.Preferences.Language) return;
            if (busy()) { language.SelectedValue = store.Preferences.Language; return; }
            store.Preferences.Language = value; Save(); await listeners.LanguageChanged();
        };
        Render();
        if (listeners.Offer) Loaded += (_, _) => panel.BringIntoView(new Rect(0, 0, 1, 1));
    }
}
