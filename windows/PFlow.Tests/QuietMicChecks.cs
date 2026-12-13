using PFlow.Core;

/// W031: the owner's Intel laptop, real microphone (2026-11-17). Speech under the fixed line (RMS 0.01) was skipped
/// as silence: no live window for the first 7 s of take 1 (25 words spoken), none for 15 s in the take before it.
/// The speech check now follows the take's own quiet level (LiveQuietLevel). Sound here is made as the microphone
/// would give it, 100 ms at a time: steady room noise with spoken "syllables" over it.
internal static class QuietMicChecks
{
    static void Check(string name, bool ok) { if (!ok) throw new Exception("FAIL: " + name); Console.WriteLine("PASS: " + name); }

    /// Room noise at `noise` RMS; where `speech` > 0, syllables at that RMS: 150 ms on, 90 ms off.
    sealed class Microphone(double noise, int seed = 7)
    {
        readonly Random random = new(seed);
        long at;
        public short[] Block(int milliseconds, double speech = 0)
        {
            var pcm = new short[milliseconds * 16];
            for (int i = 0; i < pcm.Length; i++, at++) {
                // Uniform noise of RMS `noise`; a 180 Hz tone of RMS `speech` while a syllable sounds.
                double value = (random.NextDouble() * 2 - 1) * noise * Math.Sqrt(3);
                if (speech > 0 && at % (240 * 16) < 150 * 16) value += Math.Sin(at * 2 * Math.PI * 180 / 16000) * speech * Math.Sqrt(2);
                pcm[i] = (short)Math.Round(Math.Clamp(value, -1, 1) * 32767);
            }
            return pcm;
        }
    }

    /// A take fed 100 ms at a time, asked for a window after every block, every window answered at once.
    static (int Windows, int Silent, long FirstAtMs) Take(LiveSession take, Microphone microphone, int quietMs, int speechMs, double speech)
    {
        int windows = 0; long first = -1;
        for (int ms = 0; ms < quietMs + speechMs; ms += 100) {
            take.Append(microphone.Block(100, ms >= quietMs ? speech : 0));
            if (take.Next() is not { } window) continue;
            if (first < 0) first = window.EndSample / 16;
            windows++;
            take.Complete(window, [new(0, (int)((window.EndSample - window.StartSample) / 16), " word" + windows, .05)]);
        }
        return (windows, take.SilentWindows, first);
    }

    public static void Run()
    {
        // The owner's case: a quiet room (RMS 0.0005) and speech at half the fixed line (RMS 0.005).
        {
            var take = new LiveSession(310);
            var (windows, silent, first) = Take(take, new Microphone(0.0005), quietMs: 1200, speechMs: 6000, speech: 0.005);
            Check("quiet speech in a quiet room gets its first live window within a second of starting", first >= 1800 && first <= 2200);
            Check("and a window for every stride of it: none is skipped as silent", windows >= 7 && silent <= 2);
            Check("the line it was judged by sits between the room and the speech", take.GateLevel >= 0.0015f && take.GateLevel <= 0.003f && take.QuietLevel > 0.0003f && take.QuietLevel < 0.0008f);
            Check("the loudest frame is reported for the log", take.LoudLevel > 0.004f && take.LoudLevel < 0.008f);
        }
        // Speech from the first moment of the take: the quiet level is learned from the gaps between syllables.
        {
            var take = new LiveSession(311);
            var (windows, _, first) = Take(take, new Microphone(0.0005), quietMs: 0, speechMs: 5000, speech: 0.005);
            Check("quiet speech from the key press on is heard once a second of sound gave the room's level", first >= 600 && first <= 1500 && windows >= 5);
        }
        // What must not change.
        {
            var room = new LiveSession(312);
            var (windows, silent, _) = Take(room, new Microphone(0.0005), quietMs: 6000, speechMs: 0, speech: 0);
            Check("a quiet room alone runs no window", windows == 0 && silent >= 7 && room.Inferences == 0);
            var loudRoom = new LiveSession(313);
            (windows, silent, _) = Take(loudRoom, new Microphone(0.004), quietMs: 6000, speechMs: 0, speech: 0);
            Check("a louder room alone runs no window, and its line stays the fixed one", windows == 0 && silent >= 7 && loudRoom.GateLevel == LiveAudioGate.Threshold);
            var faint = new LiveSession(314);
            (windows, _, _) = Take(faint, new Microphone(0.0005), quietMs: 1200, speechMs: 5000, speech: 0.0012);
            Check("sound under the lowest line (RMS 0.002) is still not speech", windows == 0 && faint.GateLevel == LiveQuietLevel.Minimum);
            var loud = new LiveSession(315);
            var (loudWindows, _, loudFirst) = Take(loud, new Microphone(0.0005), quietMs: 1200, speechMs: 5000, speech: 0.05);
            Check("loud speech is heard as before: first window 600 ms after it starts", loudFirst == 1800 && loudWindows >= 6);
        }
        // Digital silence (a virtual cable, a muted device) says nothing about a room: the fixed line stays.
        {
            var level = new LiveQuietLevel();
            level.Add(new short[16 * 5000]);
            Check("digital silence alone leaves the fixed line", level.Quiet == 0 && level.Threshold == LiveAudioGate.Threshold && level.Loudest == 0);
            var tone = new short[16 * 2000];
            for (int i = 0; i < tone.Length; i++) tone[i] = (short)(Math.Sin(i * 2 * Math.PI * 220 / 16000) * .2 * 32767);
            level.Add(tone);
            Check("loud sound between digital silence leaves the fixed line too", level.Quiet > 0.1f && level.Threshold == LiveAudioGate.Threshold);
            var early = new LiveQuietLevel(); var microphone = new Microphone(0.0005);
            early.Add(microphone.Block(900));
            Check("under a second of sound the room's level is not known yet", early.Quiet == 0 && early.Threshold == LiveAudioGate.Threshold);
            early.Add(microphone.Block(200));
            Check("after a second of sound it is", early.Quiet > 0 && early.Threshold == LiveQuietLevel.Minimum);
            Check("the line is never above the fixed one and never under the lowest", new[] { 0.00001, 0.0002, 0.001, 0.003, 0.02 }.All(noise => {
                var any = new LiveQuietLevel(); any.Add(new Microphone(noise).Block(3000));
                return any.Threshold <= LiveAudioGate.Threshold && any.Threshold >= LiveQuietLevel.Minimum;
            }));
        }
        // The start sound (90 ms) in a quiet room never starts the speech clock, with the lower line either.
        {
            var cue = TakeStartChecks.StartCue(); bool started = false;
            foreach (int gain in new[] { 1, 4 }) {
                var take = new LiveSession(316); var microphone = new Microphone(0.0005, seed: 3 + gain);
                var head = microphone.Block(400);
                for (int i = 0; i < cue.Length; i++) head[1600 + i] = (short)Math.Clamp(head[1600 + i] + cue[i] * gain, short.MinValue, short.MaxValue);
                take.Append(head); started |= take.Next() != null;
                for (int ms = 400; ms < 4000; ms += 100) { take.Append(microphone.Block(100)); started |= take.Next() != null; }
            }
            Check("the start sound in a quiet room starts no window, at its own level and 4x", !started);
        }
        Check("levels go to the log in dB below full scale", LiveQuietLevel.Decibels(0.01f) == -40 && LiveQuietLevel.Decibels(0.002f) == -54 && LiveQuietLevel.Decibels(0) == null);
    }
}
