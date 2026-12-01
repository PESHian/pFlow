using PFlow.Core;

internal static class Windows030Checks
{
    static void Check(string name, bool ok) { if (!ok) throw new Exception("FAIL: " + name); Console.WriteLine("PASS: " + name); }
    sealed class Field : ILiveTextField
    {
        public string Value = "Note: "; public TextSpan Caret = new(6, 0); public bool Curly;
        public bool AppendOnly => true;
        public string Method => "keys";
        public string LineBreak => " ";
        public LiveFieldState State() => new(1, LiveFieldState.Target, false, true, Value, Caret);
        public bool CanWriteRanges() => true;
        public bool Replace(TextSpan range, string text) {
            Value = Value[..range.Start] + text + Value[range.End..];
            if (Curly) Value = Value.Replace('\'', '\u2019');
            Caret = new(range.Start + text.Length, 0); return true;
        }
        public bool Select(TextSpan range) { Caret = range; return true; }
        public bool PersonActedSinceSelect() => false;
    }
    public static void Run()
    {
        PasteRuleChecks.Run(); SpeechChecks.Run();
        {
            var f = new Field(); var slot = new LiveInlineSlot(); slot.Begin("t", f);
            slot.ReconcileCommitted("t", "harbor lights", "");
            Check("one update alone types nothing", f.Value == "Note: ");
            slot.ReconcileCommitted("t", "harbor lights glow", "");
            Check("words two updates share are typed, less the newest", f.Value == "Note: harbor");
            slot.ReconcileCommitted("t", "harbor lights glow softly", "harbor lights");
            Check("kept words are typed", f.Value == "Note: harbor lights");
            f.Value += " signature";
            var stop = slot.ReconcileCommitted("t", "harbor lights glow softly tonight", "harbor lights glow");
            Check("page interference stops live typing", stop == LiveStop.Text);
            f.Value = "Note: harbor lights";
            slot.ReconcileCommitted("t", "harbor lights glow softly tonight again", "harbor lights glow softly");
            Check("fallback never resumes keys after the page restores itself", f.Value == "Note: harbor lights");
            f.Value += " signature";
            Check("intact owned words may be selected despite an outside page edit", slot.Finalize("t", "Harbor lights glow.").Result == LiveFinal.Replace && f.Caret == new TextSpan(6, 13));
        }
        {
            var f = new Field(); var slot = new LiveInlineSlot(); slot.Begin("t", f);
            slot.ReconcileCommitted("t", "harbor lights", "harbor lights");
            f.Value = "Note: harbour lights";
            Check("changed owned word refuses replacement and duplication", slot.Finalize("t", "Harbor lights glow.").Result == LiveFinal.Left);
        }
        {
            var f = new Field { Curly = true }; var slot = new LiveInlineSlot(); slot.Begin("t", f);
            Check("curly readback confirms live write", slot.ReconcileCommitted("t", "it's late", "it's late") == null);
            Check("curly readback also permits next update", slot.ReconcileCommitted("t", "it's late tonight", "it's late tonight") == null && f.Value == "Note: it’s late tonight");
            Check("typographic readback still selects only intact owned words", slot.Finalize("t", "It is late tonight.").Result == LiveFinal.Replace && slot.Selection("t")?.Text == "it’s late tonight");
        }
        {
            var cache = new VerifiedModelStamp(); var time = new DateTime(2026, 11, 11);
            Check("unverified stamp is never trusted", !cache.Matches("model", 7, time, "sha"));
            cache.Remember("model", 7, time, "sha");
            Check("unchanged model stamp skips second hash", cache.Matches("model", 7, time, "sha"));
            Check("changed model size requires hash", !cache.Matches("model", 8, time, "sha"));
            Check("changed model date requires hash", !cache.Matches("model", 7, time.AddTicks(1), "sha"));
            Check("changed model path or expected hash requires hash", !cache.Matches("other", 7, time, "sha") && !cache.Matches("model", 7, time, "other"));
        }
        {
            var planner = new FinishedPiecePlanner();
            short[] speech = Enumerable.Repeat((short)10000, 16000 * 8).ToArray();
            planner.Append(speech); Check("eight seconds of speech alone is not cut", planner.Next() == null);
            planner.Append(new short[23999]); Check("pause shorter than one and a one and a half seconds is not cut", planner.Next() == null);
            planner.Append(new short[1]);
            Check("one and a half second pause waits for speech", planner.Next() == null);
            planner.Append(Enumerable.Repeat((short)10000, 1600).ToArray()); var first = planner.Next();
            Check("speech after one and a half second pause closes the piece", first is { Start: 0 } && first.End == 152000);
            planner.Append(new short[] { 12345 }); var tail = planner.Tail(153601);
            Check("tail keeps last sample exactly once", tail is { Start: 152000 } && tail.Samples.Length == 1601 && tail.Samples[^1] == 12345 / 32768f);
            Check("a recording cut before a closed piece falls back", planner.Tail(100) == null);
        }
        {
            var planner = new FinishedPiecePlanner();
            planner.Append(Enumerable.Repeat((short)10000, 7 * 16000).ToArray()); planner.Append(new short[8000]);
            Check("quiet before eight seconds does not cut", planner.Next() == null);
        }
        {
            var planner = new FinishedPiecePlanner(); var pcm = Enumerable.Repeat((short)10000, 25 * 16000).ToArray();
            Array.Clear(pcm, 22 * 16000, 1600); planner.Append(pcm); var first = planner.Next();
            Check("forced cut picks quietest block in last five seconds", first?.End == 22 * 16000 + 1600);
            var tail = planner.Tail(pcm.Length);
            Check("forced pieces partition every sample", first != null && tail != null && first.End == tail.Start && first.Samples.Length + tail.Samples.Length == pcm.Length);
        }
        foreach (int pauseMs in new[] { 500, 700, 1000, 1400, 1500 }) {
            var planner = new FinishedPiecePlanner();
            planner.Append(Enumerable.Repeat((short)10000, 10 * 16000).ToArray());
            planner.Append(Enumerable.Range(0, pauseMs * 16).Select(i => (short)(i % 2 == 0 ? 49 : -49)).ToArray());
            planner.Append(Enumerable.Repeat((short)10000, 1600).ToArray());
            Check("noisy mid-sentence pause threshold " + pauseMs, (planner.Next() != null) == (pauseMs >= 1500));
        }
        {
            var planner = new FinishedPiecePlanner();
            planner.Append(new short[25 * 16000]);
            Check("maximum also cuts sustained quiet", planner.Next() != null);
        }
        {
            byte[] frame = LiveWorkerProtocol.EncodePiece("en", "harbor", [0.5f, -0.5f]);
            Check("main-model memory request carries version prompt and PCM", BitConverter.ToUInt32(frame, 0) == LiveWorkerProtocol.Piece && BitConverter.ToUInt32(frame, 4) == 5
                && BitConverter.ToSingle(frame, frame.Length - 8) == 0.5f && BitConverter.ToSingle(frame, frame.Length - 4) == -0.5f);
            bool refused = false; try { LiveWorkerProtocol.EncodePiece("en", "", [float.NaN]); } catch (InvalidDataException) { refused = true; }
            Check("memory request rejects nonfinite audio", refused);
        }
    }
}
