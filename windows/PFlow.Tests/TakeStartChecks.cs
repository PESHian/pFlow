using PFlow.Core;

// W11c: listening from the key press. The microphone opens before the field lookup; its audio waits in memory until the
// lookup lets the take go ahead (HeldAudio), the key's actions during the start wait for its end (TakeStart), and the
// 0.3 s minimum counts the key press to the stop, never the lookup.
internal static class TakeStartChecks
{
    static int passed;
    static void Check(string name, bool value) { if (!value) throw new Exception("FAIL: " + name); passed++; Console.WriteLine("PASS: " + name); }
    static byte[] Block(int number) => BitConverter.GetBytes(number);
    static int Number(byte[] block) => BitConverter.ToInt32(block);

    // The shared cues are 48 kHz. Sample them at the microphone's 16 kHz.
    internal static short[] StartCue() => MemoryMarshal.Cast<byte, short>(
        PFlow.Windows.RecordingSound.Wave("classic", true).AsSpan(44)).ToArray().Where((_, i) => i % 3 == 0).ToArray();

    public static void Run()
    {
        // Held audio forwards once and in order.
        {
            var audio = new HeldAudio(); var got = new List<int>();
            for (int i = 0; i < 5; i++) audio.Add(Block(i));
            Check("before the start's answer: the audio is held and goes nowhere", audio.Held == 5 && !audio.Kept && got.Count == 0);
            audio.Keep(block => got.Add(Number(block)));
            audio.Add(Block(5)); audio.Add(Block(6));
            Check("the take goes ahead: the held blocks first, then each new one, once each and in order", got.SequenceEqual([0, 1, 2, 3, 4, 5, 6]) && audio.Held == 0 && audio.Kept);
            bool again = false; try { audio.Keep(_ => { }); } catch (InvalidOperationException) { again = true; }
            Check("the held audio is sent once: a second Keep is refused", again && got.Count == 7);
        }
        // A block that arrives while the held ones are sent (the writer thread) waits and follows them.
        {
            var audio = new HeldAudio(); var got = new List<int>(); var gate = new object();
            for (int i = 0; i < 5; i++) audio.Add(Block(i));
            Task? late = null; bool waited = false;
            audio.Keep(block => {
                lock (gate) got.Add(Number(block));
                if (late != null) return;
                late = Task.Run(() => audio.Add(Block(5)));
                waited = !late.Wait(200);
            });
            late!.Wait(); audio.Add(Block(6));
            Check("a block that arrives during the flush waits for it and follows the held ones", waited && got.SequenceEqual([0, 1, 2, 3, 4, 5, 6]));
        }
        // The microphone's writer thread adds all the time; the take goes ahead in the middle of it.
        for (int round = 0; round < 20; round++) {
            var audio = new HeldAudio(); var got = new List<int>(); var gate = new object(); int count = 2000;
            var writer = new Thread(() => { for (int i = 0; i < count; i++) { audio.Add(Block(i)); if (i % 50 == 0) Thread.Yield(); } });
            writer.Start();
            while (audio.Held < 10 + round * 20) Thread.Yield();
            audio.Keep(block => { lock (gate) got.Add(Number(block)); if (got.Count < 40) Thread.SpinWait(2000); });
            writer.Join();
            if (!got.SequenceEqual(Enumerable.Range(0, count))) Check("round " + round + ": every block once, in recorded order, across the writer thread", false);
        }
        Check("20 rounds with the writer thread adding during the start's answer: every block once, in recorded order", true);

        // A refused or failed start drops everything and writes nothing.
        {
            var audio = new HeldAudio(); int writes = 0;
            for (int i = 0; i < 5; i++) audio.Add(Block(i));
            audio.Drop(); audio.Add(Block(5));
            bool refused = false; try { audio.Keep(_ => writes++); } catch (InvalidOperationException) { refused = true; }
            audio.Add(Block(6));
            Check("refused start: the held audio is gone, nothing more is held, and nothing can be written later", audio.Held == 0 && !audio.Kept && refused && writes == 0);
        }
        {
            var audio = new HeldAudio(); var got = new List<int>();
            for (int i = 0; i < 5; i++) audio.Add(Block(i));
            bool failed = false;
            try { audio.Keep(block => { if (got.Count == 2) throw new IOException("fictional: the disk is full"); got.Add(Number(block)); }); } catch (IOException) { failed = true; }
            audio.Add(Block(5));
            Check("failed start (the file write fails): the error reaches the start, and nothing more is written or held", failed && got.SequenceEqual([0, 1]) && audio.Held == 0 && !audio.Kept);
        }

        // The minimum counts the hold, not the capture.
        Check("a 0.15 s tap is not a take, though the lookup and the double-tap wait made 0.81 s of audio",
            TakeStart.TooShort(pressedAt: 1000, stoppedAt: 1150, recordedSeconds: 0.81));
        Check("a 0.3 s hold is a take; 0.299 s is not", !TakeStart.TooShort(1000, 1300, 0.61) && TakeStart.TooShort(1000, 1299, 5.0));
        Check("hands-free: from the first tap's press to the stop", !TakeStart.TooShort(1000, 4000, 3.3));
        Check("a microphone that gave almost nothing is still not a take", TakeStart.TooShort(1000, 3000, 0.29) && !TakeStart.TooShort(1000, 3000, 0.3));

        // A second trigger during the start is ignored: no second take, nothing shown; what it asks waits for the end.
        {
            var start = new TakeStart();
            Check("a take starts; a second start while it runs is refused", start.Begin() && start.Starting && !start.Begin());
            start.Arrived(TriggerAction.Start, 1100, 1100); start.Arrived(TriggerAction.Continuous, 1120, 1120);
            Check("a press with no stop before it, during the start: ignored", start.End() == (TriggerAction.None, 0L, 0L) && !start.Starting);
            start.Begin(); start.Arrived(TriggerAction.Stop, 1150, 1170);
            Check("the key released during the start: the take stops once the start is over, at the release's own time (and when the key hook saw it)",
                start.End() == (TriggerAction.Stop, 1150L, 1170L));
            start.Begin(); start.Arrived(TriggerAction.Stop, 1080, 1100); start.Arrived(TriggerAction.Continuous, 1200, 1200);
            Check("a double tap during the start: the take goes on, hands-free, and the first tap's stop times go with it (W11d: nothing can cut the take there)",
                start.End() == (TriggerAction.Continuous, 0L, 0L));
            start.Begin(); start.Arrived(TriggerAction.Stop, 1080, 1100); start.Arrived(TriggerAction.Start, 1500, 1500);
            Check("pressed again after a stop during the start: the take goes on, held, with no stop time left", start.End() == (TriggerAction.Start, 0L, 0L));
            start.Begin(); start.Arrived(TriggerAction.Stop, 1080, 1100); start.Arrived(TriggerAction.Start, 1200, 1200); start.Arrived(TriggerAction.Stop, 1400, 1460);
            Check("released, pressed and released again during the start: the take stops, at the second release's own times", start.End() == (TriggerAction.Stop, 1400L, 1460L));
            start.Begin(); start.Arrived(TriggerAction.Cancel, 1100, 1100); start.Arrived(TriggerAction.Stop, 1150, 1150); start.Arrived(TriggerAction.Continuous, 1200, 1200);
            Check("a cancel during the start wins over anything after it", start.End().Action == TriggerAction.Cancel);
            start.Arrived(TriggerAction.Stop, 2000, 2000);
            Check("after the start, End has nothing to do; the next take starts clean", start.End() == (TriggerAction.None, 0L, 0L) && start.Begin() && start.End() == (TriggerAction.None, 0L, 0L));
        }

        // W11d: a take keeps no audio from later than its stop's own time plus the 310 ms wait, however long the field
        // lookup ran; a stop during the start finishes the take 310 ms after the stop, or at the start's end if later.
        // W11f: that wait counts from when the key hook saw the stop; only a stop from during the start cuts the take.
        {
            Check("released during the start, the start over 100 ms later: the take ends 310 ms after the release (210 ms more)", TakeStart.FinishWaitMs(seenAt: 1400, now: 1500) == 210);
            Check("released during a 2 s start: the take ends at once, the release's 310 ms long past", TakeStart.FinishWaitMs(1400, 3400) == 0);
            Check("the start over exactly 310 ms after the release: at once; 1 ms earlier: 1 ms more", TakeStart.FinishWaitMs(1400, 1710) == 0 && TakeStart.FinishWaitMs(1400, 1709) == 1);
            Check("never more than the 310 ms wait, never less than none", TakeStart.FinishWaitMs(1400, 1300) == 310 && TakeStart.FinishWaitMs(1400, 99999) == 0);
            Check("a stop with no time waits the whole 310 ms, as before", TakeStart.FinishWaitMs(0, 5000) == 310);
            // The brief's case: a 0.4 s hold, a 2 s field lookup, the microphone open 5 ms after the press.
            long open = 1005, press = 1000, stop = press + 400, startOver = press + 2000;
            Check("0.4 s hold, 2 s lookup: the take keeps 705 ms of audio (to the release plus 310 ms), not the 2.3 s heard until the start's end and the wait",
                TakeStart.KeptBytes(open, stop, startOver) == 705 * 32 && TakeStart.KeptBytes(open, stop, startOver) < (startOver + 310 - open) * 32);
            Check("a normal take, released 3 s after the press (its start over at 0.3 s): its whole recording, nothing cut", TakeStart.KeptBytes(1003, 4000, 1300) == long.MaxValue);
            Check("no stop time, no opening time, or no start's end: everything is kept, as before",
                TakeStart.KeptBytes(1005, 0, 3000) == long.MaxValue && TakeStart.KeptBytes(0, 1400, 3000) == long.MaxValue && TakeStart.KeptBytes(1005, 1400, 0) == long.MaxValue);
            Check("the microphone opened later than the release plus 310 ms: nothing of it is the take's", TakeStart.KeptBytes(2000, 1400, 2500) == 0);
            // Every hold, lookup, microphone delay and key hook delay: when the take ends (the stop during the start, or
            // after it with the whole wait), it ends no sooner than 310 ms after the hook saw the release, and what it keeps
            // runs exactly to the release's own time plus 310 ms: never later, and never a word before the release lost.
            int cases = 0;
            foreach (int hold in new[] { 150, 299, 300, 350, 400, 500, 900, 2500, 8000 })
                foreach (int lookup in new[] { 0, 3, 150, 300, 317, 400, 710, 1000, 2000, 6000 })
                    foreach (int late in new[] { 0, 2, 15, 30, 120 })
                        foreach (int seenLate in new[] { 0, 50 }) {
                            long pressedAt = 50_000, openedAt = pressedAt + late, stoppedAt = pressedAt + hold, seenAt = stoppedAt + seenLate, over = openedAt + lookup;
                            bool during = seenAt < over;
                            long finish = during ? over + TakeStart.FinishWaitMs(seenAt, over) : seenAt + TakeStart.StopWaitMs;
                            long heard = (finish - openedAt) * 32, kept = Math.Min(heard, TakeStart.KeptBytes(openedAt, stoppedAt, over));
                            long keptEnd = openedAt + kept / 32;
                            bool right = finish >= seenAt + TakeStart.StopWaitMs && (!during || finish == Math.Max(seenAt + TakeStart.StopWaitMs, over))
                                && keptEnd == Math.Max(openedAt, stoppedAt + TakeStart.StopWaitMs + (stoppedAt < over ? 0 : seenLate));
                            if (!right) Check($"hold {hold} ms, lookup {lookup} ms, microphone {late} ms late, seen {seenLate} ms late: the take ends at {finish - pressedAt} ms and keeps audio to {keptEnd - pressedAt} ms", false);
                            cases++;
                        }
            Check($"{cases} holds x lookups x microphone and key hook delays: the take ends no sooner than 310 ms after the hook saw the release, and a stop from during the start keeps audio exactly to the release plus 310 ms", cases == 900);
        }
        // W11f: the double tap during a slow start (W11d REVIEW minor 1). The release, seen 50 ms late by the key hook
        // during the field lookup; the start over 100 ms after the release; a second press 330 ms after the release, 280 ms
        // after the hook saw it, so the router takes it for a double tap. The take must still be waiting for it then; counted
        // from the release's own time it would have ended at 310 ms, and the hands-free take would end as too short.
        {
            var router = new Trigger(); var start = new TakeStart();
            long press = 20_000, release = press + 200, seen = release + 50, over = release + 100, second = release + 330;
            bool began = router.Press(press) == TriggerAction.Start && start.Begin();
            start.Arrived(router.Release(seen), release, seen);
            var (action, stoppedAt, seenAt) = start.End();
            long finish = over + TakeStart.FinishWaitMs(seenAt, over);
            var again = router.Press(second);
            Check("a release seen 50 ms late during the start, a second press 330 ms after it: a double tap to the router, and the take still waits for it (it ends 360 ms after the release, at the hook's 310)",
                began && action == TriggerAction.Stop && again == TriggerAction.Continuous && second < finish && finish == seen + TakeStart.StopWaitMs);
            Check("the cut keeps the release's own time, not when the hook saw it", stoppedAt == release && seenAt == seen && TakeStart.KeptBytes(press + 5, stoppedAt, over) == (release + 310 - press - 5) * 32);
            // Every hook delay and start length: each second press the router takes for a double tap comes before the take ends.
            int combos = 0, taps = 0;
            foreach (int seenLate in new[] { 0, 1, 20, 50, 120, 280 })
                foreach (int lookupAfter in new[] { 1, 40, 100, 200, 309, 330 }) {
                    long seenRelease = release + seenLate, overAt = release + lookupAfter;
                    if (overAt <= seenRelease) continue;
                    long ends = overAt + TakeStart.FinishWaitMs(seenRelease, overAt); combos++;
                    for (long at = seenRelease; at < seenRelease + 1000; at++) {
                        var tap = new Trigger(); tap.Press(seenRelease - 200); tap.Release(seenRelease);
                        if (tap.Press(at) != TriggerAction.Continuous) continue;
                        taps++;
                        if (at >= ends) Check($"seen {seenLate} ms late, start over {lookupAfter} ms after the release: a double tap's press at {at - release} ms came after the take ended at {ends - release} ms", false);
                    }
                }
            Check($"{taps} double-tap presses after {combos} releases seen late during the start: every one comes before the take ends", combos == 25 && taps == 25 * (Trigger.DoubleTapMs + 1));
        }
        // W11f: only a take whose stop came during its start is cut (W11d REVIEW minor 2). A 70-minute hands-free take on a
        // microphone whose clock runs 100 ppm fast holds about 420 ms more audio than Environment.TickCount64 counts; cut at
        // the stop plus 310 ms from the opening, its last 110 ms before the stop tap would be lost. Its stop came long after
        // its start, so the whole recording stays.
        {
            long open = 9_000, over = open + 290, stop = open + 70 * 60_000L, finish = stop + TakeStart.StopWaitMs;
            long recorded = (long)((finish - open) * RecordingFormat.BytesPerMs * 1.0001);
            Check("a 70-minute take on a microphone 100 ppm fast: nothing is cut, its last words stay", TakeStart.KeptBytes(open, stop, over) >= recorded);
            Check("a stop 1 ms after the start was over, or at its very end: nothing cut; 1 ms before it: cut at the stop plus 310 ms",
                TakeStart.KeptBytes(open, over + 1, over) == long.MaxValue && TakeStart.KeptBytes(open, over, over) == long.MaxValue
                && TakeStart.KeptBytes(open, over - 1, over) == (over - 1 + 310 - open) * 32);
            Check("a stop seen during the start but run after it (its own time is before the start's end): cut at its own time plus 310 ms",
                TakeStart.KeptBytes(open, open + 200, over + 400) == (200 + 310) * 32);
        }
        // W11f: one source for each rule (W11d REVIEW minor 4). The wait after a stop is the router's double-tap window plus
        // 10 ms, held by the router itself: the last second press it takes for a double tap comes 10 ms before a stop's
        // wait, counted from the same moment, runs out. And the recorder's format gives the bytes per millisecond.
        {
            long last = -1;
            for (int after = 0; after <= 1000; after++) { var tap = new Trigger(); tap.Press(0); tap.Release(250); if (tap.Press(250 + after) == TriggerAction.Continuous) last = after; }
            Check("the router's last double-tap press comes 10 ms before a stop's wait runs out (today 300 and 310 ms)",
                last == Trigger.DoubleTapMs && TakeStart.StopWaitMs - last == 10 && TakeStart.StopWaitMs == 310);
            Check("the recorder's format gives the bytes per millisecond, and the held audio's 10 s bound in them (16 kHz, 16-bit, mono: 32)",
                RecordingFormat.BytesPerMs * 1000 == RecordingFormat.SampleRate * RecordingFormat.Channels * RecordingFormat.Bits / 8
                && RecordingFormat.BytesPerMs == 32 && HeldAudio.LimitBytes == 10_000 * RecordingFormat.BytesPerMs);
        }
        // W11d: held audio has a bound. A start that has held 10 s has hung: the audio is dropped, the microphone is told to
        // stop, and the take cannot go ahead (a clear refusal, nothing written); once a take goes ahead there is no bound.
        {
            var audio = new HeldAudio(); int writes = 0; bool listening = true; int blocks = HeldAudio.LimitBytes / 3200;
            for (int i = 0; i < blocks; i++) listening &= audio.Add(new byte[3200]);
            Check("10 s held while the start runs: all of it held, the microphone still listening", listening && audio.Held == blocks && blocks == 100 && !audio.Overflowed);
            bool more = audio.Add(new byte[3200]);
            Check("one block past 10 s: the held audio is dropped and the microphone told to stop", !more && audio.Held == 0 && audio.Overflowed && !audio.Kept);
            Check("after that nothing more is held", !audio.Add(new byte[3200]) && audio.Held == 0);
            string? refusal = null; try { audio.Keep(_ => writes++); } catch (TimeoutException error) { refusal = error.Message; }
            Check("the start that outlasted it: refused with a plain reason, nothing written", refusal == HeldAudio.TooSlow && writes == 0 && !audio.Kept && HeldAudio.TooSlow.Contains("Try again"));
            var take = new HeldAudio(); long sent = 0;
            for (int i = 0; i < 3; i++) take.Add(new byte[3200]);
            take.Keep(block => sent += block.Length);
            bool all = true; for (int i = 0; i < 2 * blocks; i++) all &= take.Add(new byte[3200]);
            Check("a take that went ahead records on past 10 s: every block kept", all && sent == (3 + 2L * blocks) * 3200 && !take.Overflowed);
        }

        // Mix the shared start sound at each alignment with the speech clock.
        {
            var cue = StartCue(); var random = new Random(11);
            foreach (double gain in new[] { 1.0, 4.0 })
                foreach (double noise in new[] { 0.0, 0.002 })
                    for (int offset = 4800; offset < 4800 + 960; offset += 16) {
                        var samples = new float[16000];
                        for (int i = 0; i < samples.Length; i++) samples[i] = (float)((random.NextDouble() * 2 - 1) * noise);
                        for (int i = 0; i < cue.Length; i++) samples[offset + i] += (float)(cue[i] / 32768.0 * gain);
                        if (LiveAudioGate.SpeechStart(samples) >= 0) Check($"the start sound alone started the speech clock (gain {gain}, noise {noise}, at {offset})", false);
                    }
            Check("the start sound alone never starts the live speech clock: 240 mixes, every frame alignment, its own level and 4x, silence and room noise", cue.Length == 1440 && cue.Max() > 900);
        }
        Console.WriteLine($"{passed} take start checks passed.");
    }
}
