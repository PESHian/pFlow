using PFlow.Core;
using PFlow.Windows;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;

internal static partial class Program
{
    static void NativeTemplates()
    {
        _ = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        foreach (string theme in new[] { "light", "dark" }) foreach (bool updated in new[] { false, true }) {
            string root = Path.Combine(Path.GetTempPath(), "pflow-templates-fictional-" + Guid.NewGuid().ToString("N"));
            try {
                var store = new StateStore(root); store.Preferences.Theme = theme;
                if (updated) { store.SavePreferences(); store = new StateStore(root); }
                using var hook = new KeyboardHook(_ => {}) { Enabled = false };
                var window = new SettingsWindow(store, new Whisper(root), new LocalTextModel(root), hook, () => {}, () => false);
                try {
                    window.Show(); window.UpdateLayout(); Drain();
                    var navigation = Descendants<Button>(window).Single(x => System.Windows.Automation.AutomationProperties.GetName(x) == "Templates");
                    ((IInvokeProvider)UIElementAutomationPeer.CreatePeerForElement(navigation).GetPattern(PatternInterface.Invoke)).Invoke(); Drain();
                    var choices = Descendants<RadioButton>(window).Where(x => x.GroupName == "ActiveTemplate").ToList();
                    Check($"{theme}/{updated} General notes and plain dictation visible immediately", choices.Count == 2 && choices.All(x => x.IsVisible) && choices.Select(x => x.Content as string).SequenceEqual(new[] { "Plain dictation", "General notes" }));
                    Check("plain dictation visibly checked", choices[0].IsChecked == true && choices[1].IsChecked == false);
                    ((ISelectionItemProvider)UIElementAutomationPeer.CreatePeerForElement(choices[1]).GetPattern(PatternInterface.SelectionItem)).Select(); Drain();
                    Check("one click chooses and saves General notes", choices[1].IsChecked == true && new StateStore(root).Preferences.ActiveTemplateId == store.Preferences.Templates.Single().Id);
                    var editor = Descendants<TextBox>(window).Single(x => x.AcceptsReturn);
                    var save = Descendants<Button>(window).Single(x => x.Content as string == "Save template JSON");
                    void SaveDraft(Guid? expected) {
                        var draft = new DictationTemplate { Name = "Fictional roof notes", Sections = [new() { Title = "Roof" }] };
                        editor.Text = System.Text.Json.JsonSerializer.Serialize(draft, StateStore.Json);
                        ((IInvokeProvider)UIElementAutomationPeer.CreatePeerForElement(save).GetPattern(PatternInterface.Invoke)).Invoke(); Drain();
                        Check("saving JSON never selects its template or changes saved choice", store.Preferences.ActiveTemplateId == expected && new StateStore(root).Preferences.ActiveTemplateId == expected);
                    }
                    SaveDraft(store.Preferences.ActiveTemplateId);
                    choices = Descendants<RadioButton>(window).Where(x => x.GroupName == "ActiveTemplate").ToList();
                    var text = Descendants<TextBlock>(window).Select(x => x.Text).ToList();
                    foreach (string expected in new[] { "In use: General notes", "Title: Notes", "Summary · Summary.", "Key points · Selected details, bullet points.", "Details · Full dictation.", "Next steps · Selected details, bullet points.", "When nothing was mentioned: None mentioned." })
                        Check("preview explains " + expected, text.Any(x => x.StartsWith(expected, StringComparison.Ordinal)));
                    Console.WriteLine("Templates UIA text " + theme + "/" + updated + ": " + string.Join(" | ", text));
                    ((ISelectionItemProvider)UIElementAutomationPeer.CreatePeerForElement(choices[0]).GetPattern(PatternInterface.SelectionItem)).Select(); Drain();
                    Check("one click restores and saves plain dictation", choices[0].IsChecked == true && new StateStore(root).Preferences.ActiveTemplateId == null && Descendants<TextBlock>(window).Any(x => x.Text == "In use: Plain dictation"));
                    SaveDraft(null);
                } finally { window.Close(); Drain(); }
            } finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
        }
    }
}
