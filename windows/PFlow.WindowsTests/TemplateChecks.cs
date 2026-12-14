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
                // 0. Startup path clears saved AI template when model is missing before any Settings window opens.
                string startupRoot = Path.Combine(root, "startup");
                var preStart = new StateStore(startupRoot);
                preStart.Preferences.ActiveTemplateId = preStart.Preferences.Templates[0].Id;
                preStart.SavePreferences();
                var started = PFlow.Windows.Program.LoadStartupStore(startupRoot, new LocalTextModel(startupRoot));
                Check($"{theme}/{updated} startup path clears unavailable saved AI template",
                    started.Preferences.ActiveTemplateId == null && new StateStore(startupRoot).Preferences.ActiveTemplateId == null);

                // 1. Model missing: saved AI choice clears to Plain dictation, General notes is greyed with one reason line, non-AI template stays choosable.
                var store = new StateStore(root); store.Preferences.Theme = theme;
                var noModelTemplate = new DictationTemplate { Name = "Plain notes", Sections = [new() { Title = "Narrative", IncludeFullDictation = true }] };
                store.Preferences.Templates.Add(noModelTemplate);
                store.Preferences.ActiveTemplateId = store.Preferences.Templates[0].Id; // General notes (NeedsAI)
                store.SavePreferences();
                if (updated) store = new StateStore(root);
                using var hook = new KeyboardHook(_ => {}) { Enabled = false };
                var missingWindow = new SettingsWindow(store, new Whisper(root), new LocalTextModel(root), hook, () => {}, () => false);
                try {
                    missingWindow.Show(); missingWindow.UpdateLayout(); Drain();
                    var nav = Descendants<Button>(missingWindow).Single(x => System.Windows.Automation.AutomationProperties.GetName(x) == "Templates");
                    ((IInvokeProvider)UIElementAutomationPeer.CreatePeerForElement(nav).GetPattern(PatternInterface.Invoke)).Invoke(); Drain();
                    var choices = Descendants<RadioButton>(missingWindow).Where(x => x.GroupName == "ActiveTemplate").ToList();
                    var text = Descendants<TextBlock>(missingWindow).Select(x => x.Text).ToList();
                    Check($"{theme}/{updated} saved AI template clears to Plain dictation when model missing",
                        store.Preferences.ActiveTemplateId == null && new StateStore(root).Preferences.ActiveTemplateId == null
                        && choices[0].IsChecked == true && text.Any(x => x == "In use: Plain dictation"));
                    Check($"{theme}/{updated} General notes greyed with one non-duplicated download reason",
                        !choices[1].IsEnabled && text.Count(x => x.Contains("Download the local text model", StringComparison.OrdinalIgnoreCase)) == 1
                        && !text.Any(x => x.Contains("one-time text model download", StringComparison.OrdinalIgnoreCase)));
                    Check($"{theme}/{updated} template needing no model stays choosable when model missing", choices[2].IsEnabled);
                    ((ISelectionItemProvider)UIElementAutomationPeer.CreatePeerForElement(choices[2]).GetPattern(PatternInterface.SelectionItem)).Select(); Drain();
                    Check("no-model template selects and saves while model missing", choices[2].IsChecked == true && new StateStore(root).Preferences.ActiveTemplateId == noModelTemplate.Id);
                    ((ISelectionItemProvider)UIElementAutomationPeer.CreatePeerForElement(choices[0]).GetPattern(PatternInterface.SelectionItem)).Select(); Drain();
                    Check("one click restores and saves plain dictation (model missing)",
                        choices[0].IsChecked == true && store.Preferences.ActiveTemplateId == null && new StateStore(root).Preferences.ActiveTemplateId == null
                        && Descendants<TextBlock>(missingWindow).Any(x => x.Text == "In use: Plain dictation"));
                } finally { missingWindow.Close(); Drain(); }

                // 2. Model present & enabled: General notes is choosable, Plain dictation turns it off, saving JSON never picks a template, and turning switch off clears it.
                string assets = Path.Combine(root, "assets");
                Directory.CreateDirectory(Path.Combine(assets, "models"));
                Directory.CreateDirectory(Path.Combine(assets, "text-engine"));
                File.WriteAllText(Path.Combine(assets, "models", LocalTextModel.Current.FileName), "fictional");
                File.WriteAllText(Path.Combine(assets, "text-engine", "llama-completion.exe"), "fictional");
                var readyModel = new LocalTextModel(root, assets) { Supported = true };
                store.Preferences.UseLocalAI = true; store.Preferences.Templates.RemoveAll(t => t.Id == noModelTemplate.Id); store.SavePreferences();
                var window = new SettingsWindow(store, new Whisper(root), readyModel, hook, () => {}, () => false);
                try {
                    window.Show(); window.UpdateLayout(); Drain();
                    var navigation = Descendants<Button>(window).Single(x => System.Windows.Automation.AutomationProperties.GetName(x) == "Templates");
                    ((IInvokeProvider)UIElementAutomationPeer.CreatePeerForElement(navigation).GetPattern(PatternInterface.Invoke)).Invoke(); Drain();
                    var choices = Descendants<RadioButton>(window).Where(x => x.GroupName == "ActiveTemplate").ToList();
                    Check($"{theme}/{updated} General notes enabled when model ready", choices.Count == 2 && choices.All(x => x.IsVisible && x.IsEnabled) && choices.Select(x => x.Content as string).SequenceEqual(new[] { "Plain dictation", "General notes" }));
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
                    ((ISelectionItemProvider)UIElementAutomationPeer.CreatePeerForElement(choices[0]).GetPattern(PatternInterface.SelectionItem)).Select(); Drain();
                    Check("one click restores and saves plain dictation",
                        choices[0].IsChecked == true && store.Preferences.ActiveTemplateId == null && new StateStore(root).Preferences.ActiveTemplateId == null
                        && Descendants<TextBlock>(window).Any(x => x.Text == "In use: Plain dictation"));
                    SaveDraft(null);
                    choices = Descendants<RadioButton>(window).Where(x => x.GroupName == "ActiveTemplate").ToList();
                    ((ISelectionItemProvider)UIElementAutomationPeer.CreatePeerForElement(choices[1]).GetPattern(PatternInterface.SelectionItem)).Select(); Drain();
                    // Go Back and turn off "Use AI on this PC to sort reports and fix spellings" -> clears saved General notes back to Plain dictation.
                    var back = Descendants<Button>(window).Single(x => x.Content as string == "Back");
                    ((IInvokeProvider)UIElementAutomationPeer.CreatePeerForElement(back).GetPattern(PatternInterface.Invoke)).Invoke(); Drain();
                    var modelSwitch = Descendants<CheckBox>(window).Single(x => (x.Content as string) == "Use AI on this PC to sort reports and fix spellings");
                    ((IToggleProvider)UIElementAutomationPeer.CreatePeerForElement(modelSwitch).GetPattern(PatternInterface.Toggle)).Toggle(); Drain();
                    Check("turning off local text model switch clears saved AI template", store.Preferences.ActiveTemplateId == null && new StateStore(root).Preferences.ActiveTemplateId == null);
                    var navAgain = Descendants<Button>(window).Single(x => System.Windows.Automation.AutomationProperties.GetName(x) == "Templates");
                    ((IInvokeProvider)UIElementAutomationPeer.CreatePeerForElement(navAgain).GetPattern(PatternInterface.Invoke)).Invoke(); Drain();
                    var offChoices = Descendants<RadioButton>(window).Where(x => x.GroupName == "ActiveTemplate").ToList();
                    var offText = Descendants<TextBlock>(window).Select(x => x.Text).ToList();
                    Check("Templates page after switch off shows Plain dictation and greyed General notes with real switch label",
                        offChoices[0].IsChecked == true && !offChoices[1].IsEnabled && offText.Any(x => x == "In use: Plain dictation")
                        && offText.Any(x => x.Contains("Use AI on this PC to sort reports and fix spellings", StringComparison.Ordinal)));
                } finally { window.Close(); Drain(); }
            } finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
        }
    }
}
