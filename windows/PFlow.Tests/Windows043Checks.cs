using System.Text.Json;
using PFlow.Core;

static class Windows043Checks
{
    public static void Run()
    {
        using var stream = typeof(USSpelling).Assembly.GetManifestResourceStream("PFlow.USSpelling")!;
        using var json = JsonDocument.Parse(stream);
        int count = 0;
        foreach (var test in json.RootElement.GetProperty("fixtures").EnumerateArray()) {
            string actual = USSpelling.Finish(test.GetProperty("input").GetString()!, test.GetProperty("language").GetString()!, test.GetProperty("protected").EnumerateArray().Select(x => x.GetString()!));
            if (actual != test.GetProperty("expected").GetString()) throw new Exception("US spelling fixture failed: " + actual);
            count++;
        }
        var env = new Dictionary<string, string?> { ["LLAMA_ARG_MODEL_URL"] = "fictional", ["llama_arg_log_file"] = "fictional", ["HF_TOKEN"] = "fictional", ["HUGGINGFACE_HUB_TOKEN"] = "fictional", ["OTHER_API_KEY"] = "fictional", ["PATH"] = "keep", ["SystemRoot"] = "keep" };
        EngineEnvironment.Offline(env);
        if (env.Count != 4 || env["PATH"] != "keep" || env["HF_HUB_OFFLINE"] != "1" || env["HF_HUB_DISABLE_TELEMETRY"] != "1") throw new Exception("Engine environment was not scrubbed");
        foreach (bool keys in new[] { true, false }) foreach (string prefix in new[] { "\n", "\u200B", "X", "\n\n\n\n\n" }) {
            var initial = new LiveFieldState(1, LiveFieldState.Target, false, true, "", new TextSpan(0, 0));
            var own = LiveInlineOwnership.Begin(initial, true, out _)!;
            var write = (LiveStep.Write)own.Update("harbor lights glow", initial, committed: true);
            var typed = initial with { Value = write.Text, Selection = new TextSpan(write.Text.Length, 0) };
            own.Confirm(true, typed, keys, keys);
            var reflow = typed with { Value = prefix + write.Text, Selection = new TextSpan(prefix.Length + write.Text.Length, 0) };
            bool allowed = keys && (prefix == "\n" || prefix == "\u200B");
            if ((own.Check(reflow) == null) != allowed) throw new Exception("Late web layout ownership guard failed");
            if (allowed) {
                var next = (LiveStep.Write)own.Update("harbor lights glow brighter", reflow, committed: true);
                if (next.Range.Start != prefix.Length + write.Text.Length) throw new Exception("Late web layout appended at the wrong caret");
            }
        }
        {
            var initial = new LiveFieldState(1, LiveFieldState.Target, false, true, "\uFFFCFictional signature.", new TextSpan(0, 0));
            var own = LiveInlineOwnership.Begin(initial, true, out _)!;
            var write = (LiveStep.Write)own.Update("harbor lights glow", initial, committed: true);
            var first = initial with { Value = write.Text + initial.Value, Selection = new TextSpan(write.Text.Length, 0) };
            own.Confirm(true, first, true, true);
            var delayed = first with { Value = "\u200B" + write.Text + "Fictional signature.", Selection = new TextSpan(1 + write.Text.Length, 0) };
            if (own.Check(delayed) != null || own.Original.Start != 1) throw new Exception("Late placeholder replacement was refused");
            var finish = (LiveStep.Write)own.Finalize("Harbor lights shine.", delayed);
            if (finish.Range != new TextSpan(1, write.Text.Length) || delayed.Value![finish.Range.End..] != "Fictional signature.") throw new Exception("Final replacement included the signature");
            var bad = delayed with { Value = delayed.Value + "X" };
            if (own.Check(bad) == null) throw new Exception("Changed outside text was accepted");
        }
        Console.WriteLine("Late web layout: placeholder moves continue; changed words, excess residue and range fields refused PASS");
        Console.WriteLine($"Windows043: {count} shared spelling fixtures and engine environment PASS");
    }
}
