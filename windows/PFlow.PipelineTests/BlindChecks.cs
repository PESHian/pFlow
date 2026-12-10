using PFlow.Core;
using PFlow.Windows;

internal static class BlindChecks
{
    internal static async Task Run(string root)
    {
        int count = 0;
        foreach (string scenario in new[] { "plain", "identical", "append", "key", "click", "autocorrect", "readonly", "short", "focus", "cap", "unsupported" })
        foreach (bool keep in new[] { false, true }) {
            var field = new Field();
            var session = LiveInlineSession.Begin(scenario, field, out _) ?? throw new Exception("Blind begin failed");
            string typed = "Mellow otters wait";
            session.UpdateCommitted(typed + " here", typed);
            if (field.TypedText.Length == 0) throw new Exception("No live keys");
            if (scenario == "key") { field.Acted = true; field.Doc += "x"; session.UpdateCommitted(typed + " here now", typed + " here"); }
            if (scenario == "short") field.Uncertain = true;
            if (scenario == "focus") field.Focus = false;
            if (scenario == "autocorrect") field.Doc = field.Doc[1..];
            if (scenario == "readonly") field.Doc = "Existing fictional paragraph";
            if (scenario == "cap") session.UpdateCommitted(typed + " " + new string('a', BlindLive.Cap), typed + " " + new string('a', BlindLive.Cap));
            if (scenario == "unsupported") session.UpdateCommitted(typed + " 😀 tail", typed + " 😀");
            string before = field.Doc, clipboard = "marker", final = scenario == "identical" ? field.TypedText : scenario == "append" ? field.TypedText + " here." : "Violet foxes dance.";
            int selects = 0, pastes = 0, rights = 0;
            var target = new InsertionTarget("") { StandIn = true };
            target.BlindFinish = async (text, _, keepCopy, _) => {
                int selection = 0;
                {
                    bool success = await BlindLanding.Run(field.TypedText, text, () => BlindLive.CanLand(field.Uncertain, field.Acted, field.Focus),
                        n => {
                            selects++; bool shift = false;
                            for (int at = 0; at < n; at += 32) foreach (var key in BlindLive.SelectKeys(Math.Min(32, n - at))) {
                                if (key.Key == 0x10) shift = !key.Up;
                                else if (!key.Up && key.Key == 0x25 && shift) selection++;
                                else if (!key.Up && key.Key == 8 && field.Doc.Length > 0) field.Doc = field.Doc[..^1];
                            }
                            if (scenario == "click") field.Acted = true; return true;
                        },
                        () => { clipboard = field.Doc.Length >= selection ? field.Doc[^selection..] : field.Doc; return Task.FromResult<string?>(clipboard); },
                        value => { pastes++; clipboard = value; field.Doc = field.Doc[..(field.Doc.Length - selection)] + value; return Task.CompletedTask; }, () => rights++, () => { clipboard = "marker"; return Task.CompletedTask; });
                    if (success && keepCopy) clipboard = text;
                    return success ? InsertionTarget.Pasted : LiveInlineText.LiveLeft;
                }
            };
            var store = new StateStore(Path.Combine(root, "blind-" + scenario));
            store.Preferences.CopyDictationToClipboard = keep;
            ClipboardLease.NextReady = new ClipboardLease();
            var pipeline = new DictationPipeline(store, new Whisper(), new LocalTextModel());
            var payload = new DictationPipeline.Prepared(final, null, TextProcessing.WordCount(final), false, false);
            var result = await pipeline.Deliver(payload, 3, target, IntPtr.Zero, (_, _) => {}, default,
                new LiveTyping(session.Finalize, () => session.Touched, session.Cancel, session.Collapse, () => session.Selection));
            if (scenario == "cap" && field.AttemptedLength <= BlindLive.Cap) throw new Exception("Cap scenario never reached the write cap");
            if (ClipboardLease.LastKeep) throw new Exception("Blind internal copy did not preserve the clipboard");
            if (ClipboardLease.LastTypeable) throw new Exception("Blind clipboard wait shortened");
            bool refused = new[] { "key", "click", "autocorrect", "readonly", "short", "focus" }.Contains(scenario);
            if (field.Doc != (refused ? before : final) || clipboard != (keep && !refused ? final : "marker") || (result.Prompt != null) != refused)
                throw new Exception("Blind pipeline failed: " + scenario);
            if (scenario is "key" or "short" or "focus" && selects != 0 || scenario == "click" && (pastes != 0 || rights != 0) || scenario == "identical" && (selects != 1 || pastes != 1) || scenario == "append" && selects != 1
                || scenario is "autocorrect" or "readonly" && rights != 1) throw new Exception("Blind guard failed: " + scenario);
            count++;
        }
        Console.WriteLine($"blind pipeline: {count} cases PASS");
    }
    sealed class Field : IBlindLiveTextField
    {
        public string Doc = "";
        public string TypedText { get; private set; } = "";
        public bool Uncertain { get; set; }
        public bool Acted, Focus = true;
        public int AttemptedLength;
        public string LineBreak => " ";
        public bool AppendOnly => true;
        public bool LastReplaceSentKeys { get; private set; }
        public LiveFieldState State() => new(1, LiveFieldState.Target, false, true, Acted || !Focus || Uncertain ? null : TypedText, new TextSpan(TypedText.Length, 0));
        public bool CanWriteRanges() => true;
        public bool PersonActedDuringTake() => Acted;
        public bool Replace(TextSpan range, string text) {
            LastReplaceSentKeys = false;
            AttemptedLength = TypedText.Length + text.Length;
            if (Acted || !Focus || Uncertain || range != new TextSpan(TypedText.Length, 0) || !BlindLive.Allowed(TypedText + text)) return false;
            LastReplaceSentKeys = true; TypedText += text; Doc += text; return true;
        }
        public bool Select(TextSpan range) => throw new Exception("Blind session selected outside landing");
    }
}
