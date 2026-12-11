using PFlow.Core;
using PFlow.Windows;
using System.IO;
using System.Windows;

internal static partial class Program
{
    sealed class RecordingTarget : IInsertionTarget
    {
        public readonly List<string> Inserted = [];
        public bool CanInsert => true;
        public string ApplicationName => "FictionalEditor";
        public string ApplicationId => "FictionalEditor";
        public DeliveryResult Outcome = new(true, "Inserted");
        public Task<DeliveryResult> DeliverTake(string text, IntPtr owner, bool keepClipboard, CaretSpacing spacing, Func<bool> triggerKeyDown, CancellationToken cancel, string? rtf = null, Func<CancellationToken, Task<LiveReleaseClear>>? liveClear = null)
        {
            Inserted.Add(text);
            return Task.FromResult(Outcome);
        }
    }

    static void NativeLiveTyping()
    {
        string root = Path.Combine(Path.GetTempPath(), "pflow-live-typing-fictional-" + Guid.NewGuid().ToString("N"));
        try {
            var explorer = System.Diagnostics.Process.GetProcessesByName("explorer").FirstOrDefault();
            if (explorer != null) {
                string program = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                string expected = "Listening for " + System.Diagnostics.FileVersionInfo.GetVersionInfo(program).FileDescription!.Trim();
                Check("preview note uses the app's own name", InsertionTarget.TypingNoteFor((uint)explorer.Id, explorer.ProcessName) == expected);
            }
            Check("preview note falls back to program name", InsertionTarget.TypingNoteFor(0, "fictionalpad") == "Listening for fictionalpad");
            var store = new StateStore(root);
            var template = new DictationTemplate { Name = "Harbor log", Title = "Harbor log", BoldHeadings = true, Sections = [new ReportSection { Title = "Narrative", IncludeFullDictation = true }] };
            store.Preferences.UseLocalAI = false; store.Preferences.Cleanup = true; store.Preferences.Paragraphs = true;
            store.Preferences.DictionaryReplacements = [new DictionaryEntry { Heard = "Senten", Replacement = "Sinton" }];
            store.Preferences.Templates = [template];
            var pipeline = new DictationPipeline(store, new Whisper(root), new LocalTextModel(root));
            string raw = "um Senten met us at the dock.\nThen we left.";
            T Wait<T>(Task<T> task) { while (!task.IsCompleted) { Drain(); Thread.Sleep(1); } return task.GetAwaiter().GetResult(); }
            var plain = Wait(pipeline.Shape(raw, root, (_, _) => { }, CancellationToken.None));
            Check("dictionary and cleanup shape the finished words once", plain.Text.StartsWith("Sinton met us at the dock.") && !plain.Text.Contains("um ") && plain.Text.Contains('\n') && plain.Rtf == null);
            store.Preferences.ActiveTemplateId = template.Id;
            var formatted = Wait(pipeline.Shape(raw, root, (_, _) => { }, CancellationToken.None));
            Check("the template formats the finished words", formatted.Text.Contains("Narrative") && formatted.Text.Contains("Sinton met us") && formatted.Rtf != null);

            foreach (var prepared in new[] { plain, formatted }) {
                Clipboard.SetText("Older fictional copy");
                var target = new RecordingTarget();
                int before = store.History.Count;
                var result = Wait(pipeline.Deliver(prepared, 3, target, IntPtr.Zero, (_, _) => { }, CancellationToken.None));
                Check("saves one History entry with unpadded finished text", store.History.Count == before + 1 && store.History[0].Text == prepared.Text);
                Check("delivers the finished text once", target.Inserted.SequenceEqual(new[] { prepared.Text }) && result.Status == "Inserted" && result.Prompt == null);
                Check("leaves the clipboard alone", Clipboard.GetText() == "Older fictional copy");
            }
        } finally {
            try { Clipboard.Clear(); } catch { }
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }
}
