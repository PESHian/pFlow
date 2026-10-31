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
            start.Arrived(TriggerAction.Start, 1100); start.Arrived(TriggerAction.Continuous, 1120);
            Check("a press with no stop before it, during the start: ignored", start.End() == (TriggerAction.None, 0L) && !start.Starting);
            start.Begin(); start.Arrived(TriggerAction.Stop, 1150);
            Check("the key released during the start: the take stops once the start is over, at the release's own time", start.End() == (TriggerAction.Stop, 1150L));
            start.Begin(); start.Arrived(TriggerAction.Stop, 1080); start.Arrived(TriggerAction.Continuous, 1200);
            Check("a double tap during the start: the take goes on, hands-free", start.End().Action == TriggerAction.Continuous);
            start.Begin(); start.Arrived(TriggerAction.Stop, 1080); start.Arrived(TriggerAction.Start, 1500);
            Check("pressed again after a stop during the start: the take goes on, held", start.End().Action == TriggerAction.Start);
            start.Begin(); start.Arrived(TriggerAction.Stop, 1080); start.Arrived(TriggerAction.Start, 1200); start.Arrived(TriggerAction.Stop, 1400);
            Check("released, pressed and released again during the start: the take stops, at the second release's own time", start.End() == (TriggerAction.Stop, 1400L));
            start.Begin(); start.Arrived(TriggerAction.Cancel, 1100); start.Arrived(TriggerAction.Stop, 1150); start.Arrived(TriggerAction.Continuous, 1200);
            Check("a cancel during the start wins over anything after it", start.End().Action == TriggerAction.Cancel);
            start.Arrived(TriggerAction.Stop, 2000);
            Check("after the start, End has nothing to do; the next take starts clean", start.End() == (TriggerAction.None, 0L) && start.Begin() && start.End() == (TriggerAction.None, 0L));
        }

        // The live recognizer's speech clock never starts on the start sound alone (70 ms: at most three 30 ms frames
        // where speech needs four in a row), at its own level and 4x louder, on silence and on quiet room noise, at every
        // alignment with the 30 ms frames.
        {
            var cue = CueSound.Pcm(true); var random = new Random(11);
            foreach (double gain in new[] { 1.0, 4.0 })
                foreach (double noise in new[] { 0.0, 0.002 })
                    for (int offset = 4800; offset < 4800 + 960; offset += 16) {
                        var samples = new float[16000];
                        for (int i = 0; i < samples.Length; i++) samples[i] = (float)((random.NextDouble() * 2 - 1) * noise);
                        for (int i = 0; i < cue.Length; i++) samples[offset + i] += (float)(cue[i] / 32768.0 * gain);
                        if (LiveAudioGate.SpeechStart(samples) >= 0) Check($"the start sound alone started the speech clock (gain {gain}, noise {noise}, at {offset})", false);
                    }
            Check("the start sound alone never starts the live speech clock: 240 mixes, every frame alignment, its own level and 4x, silence and room noise", cue.Length == 1120 && cue.Max() > 900);
        }
        Console.WriteLine($"{passed} take start checks passed.");
    }
}
