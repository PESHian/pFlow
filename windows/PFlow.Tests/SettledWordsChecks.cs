using System.Text.Json;
using PFlow.Core;

/// Windows live latency: what a field typed with keys gets while a take is spoken (LiveSettledWords), the update
/// a window sends when it changed nothing (LiveSession), and the session rule that uses both (LiveInlineSession).
internal static class SettledWordsChecks
{
    static void Check(string name, bool ok) { if (!ok) throw new Exception("FAIL: " + name); Console.WriteLine("PASS: " + name); }
    static int Words(string text) => LiveTextUnits.Units(text).Count(unit => unit.Key.Length > 0);

    sealed class KeyField : ILiveTextField
    {
        public string Value = "Note: "; public TextSpan Caret = new(6, 0); public int Writes;
        public bool AppendOnly => true;
        public string Method => "keys";
        public string LineBreak => " ";
        public LiveFieldState State() => new(1, LiveFieldState.Target, false, true, Value, Caret);
        public bool CanWriteRanges() => true;
        public bool Replace(TextSpan range, string text) { Writes++; Value = Value[..range.Start] + text + Value[range.End..]; Caret = new(range.Start + text.Length, 0); return true; }
        public bool Select(TextSpan range) { Caret = range; return true; }
        public bool PersonActedSinceSelect() => false;
    }

    public static void Run()
    {
        // 1. The shared examples (fixtures/live-text/settled-words): every update of every case, in order.
        string file = Path.Combine(AppContext.BaseDirectory, "live-text", "settled-words", "settled-words.json");
        using var cases = JsonDocument.Parse(File.ReadAllText(file));
        int updates = 0;
        foreach (var item in cases.RootElement.EnumerateObject()) {
            var rule = new LiveSettledWords(); string last = ""; bool exact = true, grows = true, reaches = true;
            foreach (var update in item.Value.GetProperty("updates").EnumerateArray()) {
                string kept = update.GetProperty("kept").GetString()!; int passed = rule.PassedOver;
                string given = rule.Next(update.GetProperty("transcript").GetString()!, kept);
                exact &= given == update.GetProperty("settled").GetString();
                grows &= given.StartsWith(last, StringComparison.Ordinal);
                reaches &= rule.PassedOver > passed || rule.Reached >= Words(kept);
                last = given; updates++;
            }
            Check("settled words: " + item.Name + " gives the expected words after every update", exact);
            Check("settled words: " + item.Name + " only ever grows at its end", grows);
            Check("settled words: " + item.Name + " is never behind the kept words", reaches);
            Check("settled words: " + item.Name + " passes over as many updates as expected", rule.PassedOver == item.Value.GetProperty("passedOver").GetInt32());
        }
        Check("settled words: the examples were read (" + updates + " updates)", updates > 100);

        // 2. The session: a field typed with keys gets settled words, and a revised word never stops typing.
        {
            var f = new KeyField(); var slot = new LiveInlineSlot(); slot.Begin("t", f);
            slot.ReconcileCommitted("t", "we met at the fountain.", "");
            Check("keys: one update alone types nothing", f.Value == "Note: " && f.Writes == 0);
            Check("keys: words two updates share are typed, less the newest", slot.ReconcileCommitted("t", "we met at the fountain. then", "") == null && f.Value == "Note: we met at the");
            Check("keys: a typed word the recognizer respells never stops typing", slot.ReconcileCommitted("t", "We met at the fountain, then we walked", "") == null && f.Value == "Note: we met at the fountain,");
            Check("keys: typing goes on after it", slot.ReconcileCommitted("t", "We met at the fountain, then we walked home.", "") == null && f.Value == "Note: we met at the fountain, then we");
            Check("keys: every write only added at the end", f.Writes == 3);
            Check("keys: the finished text replaces exactly the typed words", slot.Finalize("t", "We met at the fountain, then we walked home.").Result == LiveFinal.Replace && f.Caret == new TextSpan(6, "we met at the fountain, then we".Length));
        }
        {
            var f = new KeyField(); var slot = new LiveInlineSlot(); slot.Begin("t", f);
            slot.ReconcileCommitted("t", "harbor lights glow", "harbor lights glow");
            Check("keys: kept words are typed at once", f.Value == "Note: harbor lights glow");
        }
        {
            var f = new KeyField(); var slot = new LiveInlineSlot(); slot.Begin("t", f);
            slot.ReconcileCommitted("t", "the bells rang at four", ""); slot.ReconcileCommitted("t", "the bells rang at four", "");
            Check("keys: the same words twice hold nothing back", f.Value == "Note: the bells rang at four");
        }

        // 3. The live session: a window that changed nothing is still an update (its repeat is how the newest words settle).
        {
            var session = new LiveSession(7);
            var loud = new short[1600]; for (int i = 0; i < loud.Length; i++) loud[i] = (short)(8000 * Math.Sin(i * 0.2));
            LiveWindowRequest? Window() { for (int block = 0; block < 40; block++) { session.Append(loud); if (session.Next() is { } request) return request; } return null; }
            WhisperWindowSegment[] heard = [new(0, 900, " harbor lights", 0.0)];
            var first = Window(); var one = first == null ? null : session.Complete(first, heard);
            var second = Window(); var two = second == null ? null : session.Complete(second, heard);
            Check("live session: the first window sends its words", one?.Text == "harbor lights");
            Check("live session: a window that changed nothing still sends an update", two != null && two.Text == "harbor lights" && two.Sequence > one!.Sequence);
        }
        {
            long now = 0;
            var session = new LiveSession(8, clock: () => now);
            var loud = Enumerable.Repeat((short)8000, 16000).ToArray();
            session.Append(loud); var first = session.Next()!; session.Begin(first);
            now = 100; session.Complete(first, [new(0, 800, " harbor lights", 0)]);
            session.Append(new short[11200]);
            Check("pause respects worker rest", session.Next() == null);
            now = 200; var repeat = session.Next();
            Check("quiet after speech runs one window across speech and quiet", repeat != null && repeat.StartSample == first.StartSample && repeat.EndSample == 27200 && repeat.Samples.Take(first.Samples.Length).SequenceEqual(first.Samples));
            session.Complete(repeat!, [new(0, 800, " harbor lights", 0)]);
            Check("quiet after repeat is skipped", session.Next() == null);
            session.Append(new short[11200]); now = 900;
            Check("more quiet runs no repeat", session.Next() == null);
            session.Append(loud); var speech = session.Next();
            Check("speech resumes after quiet", speech != null);
            session.Complete(speech!, [new(0, 800, " harbor lights glow", 0)]);
            session.Append(new short[11200]); now = 1000;
            Check("new speech earns one more pause repeat", session.Next() != null);
            Check("default stride is 700 ms", new LiveWindowPlanner().StrideMs == 700);
        }

    }
}
