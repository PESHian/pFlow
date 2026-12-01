using PFlow.Core;
using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

// Live text: the same fixtures as the Mac app (fixtures/live-text, linked into
// the test output, never copied), settings, worker framing and the scheduler.
internal static class LiveTextChecks
{
    static int passed;
    static void Check(string name, bool value) { if (!value) throw new Exception("FAIL: " + name); passed++; Console.WriteLine("PASS: " + name); }
    static string Fixtures(string folder) => Path.Combine(AppContext.BaseDirectory, "live-text", folder);

    public static async Task<int> Run()
    {
        passed = 0;
        TranscriptFixtures(); WindowFixtures(); Settings(); Scheduler(); FirstWindow(); LoneClick(); Resting(); Slowness(); Recovery(); PreviewText(); Placement();
        await Framing();
        Console.WriteLine($"{passed} live text checks passed.");
        return passed;
    }

    static void TranscriptFixtures()
    {
        var files = Directory.GetFiles(Fixtures("transcript-updates"), "*.json").OrderBy(x => x).ToArray();
        Check("all eight shared transcript fixtures are present", files.Select(Path.GetFileNameWithoutExtension).SequenceEqual(new[] {
            "before-begin", "corrections", "duplicates", "late-after-cancel", "late-after-finish", "reordered", "silence", "stale-session" }));
        foreach (var file in files) {
            var root = JsonNode.Parse(File.ReadAllText(file))!;
            var reconciler = new LiveTranscriptReconciler(); var shown = new List<string>();
            foreach (var step in root["events"]!.AsArray()) {
                switch ((string)step!["op"]!) {
                    case "begin": reconciler.Begin((string)step["session"]!); break;
                    case "cancel": reconciler.Cancel(); break;
                    case "update":
                        var update = new TranscriptUpdate((string)step["session"]!, (long)step["sequence"]!, (string)step["text"]!, (bool)step["isFinal"]!);
                        if (reconciler.Apply(update)) shown.Add(reconciler.Text);
                        break;
                    default: throw new Exception("Unknown fixture op in " + file);
                }
            }
            var expected = root["expected"]!;
            string name = Path.GetFileNameWithoutExtension(file);
            Check("transcript fixture shows the same texts: " + name, shown.SequenceEqual(expected["shown"]!.AsArray().Select(x => (string)x!)));
            Check("transcript fixture keeps the same text: " + name, reconciler.Text == (string)expected["text"]!);
            Check("transcript fixture ends in the same phase: " + name, reconciler.Phase.ToString().ToLowerInvariant() == (string)expected["phase"]!);
        }
    }

    static WhisperWindow Window(JsonNode node) => new((int)node["startMs"]!, (int)node["endMs"]!, node["segments"]!.AsArray().Select(segment =>
        new WhisperWindowSegment((int)segment!["fromMs"]!, (int)segment["toMs"]!, (string)segment["text"]!, (double)segment["noSpeechProbability"]!)).ToList());

    static void WindowFixtures()
    {
        var files = Directory.GetFiles(Fixtures("whisper-windows"), "*.json").OrderBy(x => x).ToArray();
        Check("all nine shared Whisper window fixtures are present", files.Select(Path.GetFileNameWithoutExtension).SequenceEqual(new[] {
            "boundary-correction", "long-session", "multilingual-chinese", "multilingual-spanish", "overlap-duplicates",
            "settled-boundary-repeat", "settled-segments", "silence-hallucination", "stale-window" }));
        foreach (var file in files) {
            var root = JsonNode.Parse(File.ReadAllText(file))!; var expected = root["expected"]!;
            string name = Path.GetFileNameWithoutExtension(file);
            var merger = new WhisperLiveMerger(); var after = new List<string>();
            foreach (var window in root["windows"]!.AsArray()) { merger.Apply(Window(window!)); after.Add(merger.Text); }
            if (expected["afterEach"] is JsonArray each)
                Check("window fixture matches after every window: " + name, after.SequenceEqual(each.Select(x => (string)x!)));
            if (expected["checkpoints"] is JsonArray checkpoints)
                Check("window fixture matches every checkpoint: " + name, checkpoints.Count > 0 && checkpoints.All(point => after[(int)point!["afterWindow"]!] == (string)point["text"]!));
            Check("window fixture ends with the same text: " + name, merger.Text == (string)expected["text"]!);
            Check("window fixture keeps the same words up to: " + name, merger.CommittedEndMs == (int)expected["committedEndMs"]!);
        }
    }

    static void Settings()
    {
        Check("Live text labels match the Mac app", LiveTextModes.All.Select(x => x.ToString()).SequenceEqual(new[] { "Off", "Type in the current app" }));
        Check("Live text is Off for new users", new Preferences().LiveTextMode == LiveTextModes.Off);
        foreach (string? unknown in new[] { null, "", "Off", "Preview", "inline", "type ", "on" }) {
            var preferences = new Preferences { LiveTextMode = unknown! }; preferences.Validate();
            Check($"unknown Live text value '{unknown}' becomes Off", preferences.LiveTextMode == LiveTextModes.Off);
        }
        string directory = Path.Combine(Path.GetTempPath(), "pflow-live-text-fictional-" + Guid.NewGuid().ToString("N"));
        try {
            Directory.CreateDirectory(directory);
            string settings = Path.Combine(directory, "settings.json");
            // A copy of a settings file written before Live text existed; the original fixture is never touched.
            File.Copy(Path.Combine(AppContext.BaseDirectory, "settings-before-live-text.json"), settings);
            string original = File.ReadAllText(settings);
            var store = new StateStore(directory);
            Check("settings from before Live text load as Off", store.Preferences.LiveTextMode == LiveTextModes.Off);
            Check("catalog upgrade keeps the original settings backup", File.ReadAllText(Path.Combine(directory, "settings-before-custom-templates.json")) == original);
            var before = JsonNode.Parse(original)!.AsObject();
            var loaded = JsonNode.Parse(JsonSerializer.Serialize(store.Preferences, StateStore.Json))!.AsObject();
            // The AI cleanup switch was retired in 0.1.25: it is read without complaint and never written again.
            var changed = before.Where(pair => pair.Key is not ("useAICleanup" or "templateCatalogVersion" or "templates") && !JsonNode.DeepEquals(pair.Value, loaded[pair.Key])).Select(pair => pair.Key).ToList();
            Check("every earlier setting survives unchanged " + string.Join(",", changed), changed.Count == 0);
            Check("the retired AI cleanup switch is dropped", before.ContainsKey("useAICleanup") && !loaded.ContainsKey("useAICleanup"));
            Check("new fields keep Live text and logs off and the old listener on Whisper",
                loaded.Select(x => x.Key).Except(before.Select(x => x.Key)).SequenceEqual(new[] { "speechListener", "listenerNoticeSeen", "templateDownloadNoticeSeen", "liveTextMode", "troubleshootingLog" }) && loaded["troubleshootingLog"]!.GetValue<bool>() == false && loaded["speechListener"]!.GetValue<string>() == SpeechListeners.Whisper);
            store.Preferences.LiveTextMode = "preview"; store.SavePreferences();
            Check("a saved Preview in pFlow choice loads as Type in the current app", new StateStore(directory).Preferences.LiveTextMode == LiveTextModes.TypeInApp);
            store.Preferences.LiveTextMode = LiveTextModes.TypeInApp; store.SavePreferences();
            var reopened = new StateStore(directory).Preferences;
            Check("Type in the current app persists with other settings intact", reopened.LiveTextMode == LiveTextModes.TypeInApp && reopened.Language == "es" && reopened.Templates.Any(t => t.Name == "Garden log"));
            File.WriteAllText(settings, File.ReadAllText(settings).Replace("\"liveTextMode\": \"type\"", "\"liveTextMode\": \"sideways\""));
            Check("an unknown saved Live text value loads as Off", new StateStore(directory).Preferences.LiveTextMode == LiveTextModes.Off);
            Check("Type in the current app runs live words; Off and unknown values do not", LiveTextModes.ShowsPreview(LiveTextModes.TypeInApp) && !LiveTextModes.ShowsPreview(LiveTextModes.Off) && !LiveTextModes.ShowsPreview("sideways"));
            // W029 W10: the card shows whenever typing is not going on (0.1.28 never showed it: the owner saw live words nowhere).
            Check("while typing works the recording control is all a take shows; when it cannot type the card shows; Off and unknown values never show it",
                !LiveTextModes.ShowsCard(LiveTextModes.TypeInApp, LiveTypingState.Writing, 0, false) && LiveTextModes.ShowsCard(LiveTextModes.TypeInApp, LiveTypingState.NotStarted, 0, false)
                && LiveTextModes.ShowsCard("preview", LiveTypingState.NotStarted, 0, false) && !LiveTextModes.ShowsCard(LiveTextModes.Off, LiveTypingState.NotStarted, 0, false)
                && !LiveTextModes.ShowsCard("sideways", LiveTypingState.NotStarted, 0, false) && LiveTextModes.All.Count == 2);
        } finally { Directory.Delete(directory, true); }
    }

    /// Two windows in a row slower than real time end live words for the take;
    /// the words shown stay. A quick window in between starts the count over,
    /// a window canceled at the limit counts, and a stop never counts.
    static void Slowness()
    {
        static long AudioMs(LiveWindowRequest request) => (request.EndSample - request.StartSample) / LiveWindowPlanner.SamplesPerMs;
        long now = 0; var take = new LiveSession(30, clock: () => now);
        take.Append(Tone(2000)); var first = take.Next()!; take.Begin(first);
        Check("the slow-window floor is three seconds", LiveSession.SlowWindowFloorMs == 3000 && AudioMs(first) == 2000);
        now = 3001; take.Complete(first, [new(0, 2000, " Copper", .05)]);
        Check("one slow window keeps live words going", !take.TooSlow && take.Text.Trim() == "Copper");
        now = 7000; take.Append(Tone(5000)); var second = take.Next()!; take.Begin(second);
        long limit = Math.Max(AudioMs(second), LiveSession.SlowWindowFloorMs);
        now += limit; take.Complete(second, [new(0, 7000, " Copper kettle", .05)]);
        Check("a window exactly as long as its audio is not slow", !take.TooSlow);
        now += 2 * limit; take.Append(Tone(1000)); var third = take.Next()!; take.Begin(third);
        now += Math.Max(AudioMs(third), LiveSession.SlowWindowFloorMs) + 1; take.Complete(third, [new(0, 8000, " Copper kettle lid", .05)]);
        Check("slow, quick, slow is not two in a row", !take.TooSlow);
        now += 100_000; take.Append(Tone(1000)); var fourth = take.Next()!; take.Begin(fourth);
        now += Math.Max(AudioMs(fourth), LiveSession.SlowWindowFloorMs) + 1; take.Complete(fourth, [new(0, 9000, " Copper kettle lid on", .05)]);
        Check("two slow windows in a row end live words and keep the words shown", take.TooSlow && take.Text.Trim() == "Copper kettle lid on" && !take.Failed);
        now += 100_000; take.Append(Tone(2000));
        Check("after that nothing more is planned for the take", take.Next() == null && !take.Busy);
        Check("stopping still returns the words", take.Close().Trim() == "Copper kettle lid on");

        // A window canceled at the limit (no result) counts as slow too.
        long clock2 = 0; var canceled = new LiveSession(31, clock: () => clock2);
        canceled.Append(Tone(1000)); var a = canceled.Next()!; canceled.Begin(a);
        clock2 = LiveSession.WindowLimitMs; canceled.Abandon(a);
        clock2 += LiveSession.WindowLimitMs; canceled.Append(Tone(1000)); var b = canceled.Next()!; canceled.Begin(b);
        clock2 += 1; canceled.Abandon(b); // the recognizer's clock, not the session's, decides when a window is canceled
        Check("two windows canceled at the limit end live words", canceled.TooSlow && LiveSession.WindowLimitMs == 10_000);

        // Waiting for the worker (a launch prewarm, a model load) is not slowness: the clock starts at Begin.
        long clock5 = 0; var waited = new LiveSession(34, clock: () => clock5);
        waited.Append(Tone(1000)); var w1 = waited.Next()!;
        clock5 = 8000; waited.Begin(w1); clock5 = 8500; waited.Complete(w1, [new(0, 1000, " Lantern", .05)]);
        clock5 = 9000; waited.Append(Tone(1000)); var w2 = waited.Next();
        Check("the rest after a waited window is its 500 ms of recognition, not the 8 s wait", w2 != null && w2.Sequence == 1);
        clock5 = 17_000; waited.Begin(w2!); clock5 = 17_400; waited.Complete(w2!, [new(0, 2000, " Lantern light", .05)]);
        Check("an 8 s wait for the worker before a short window is not slow", !waited.TooSlow && waited.Text.Trim() == "Lantern light");
        long clock6 = 0; var neverBegan = new LiveSession(35, clock: () => clock6);
        neverBegan.Append(Tone(1000)); var n1 = neverBegan.Next()!; clock6 = 20_000; neverBegan.Abandon(n1);
        clock6 = 20_100; neverBegan.Append(Tone(1000)); var n2 = neverBegan.Next();
        Check("a window canceled before it ran leaves no rest behind", n2 != null);
        clock6 = 41_000; neverBegan.Abandon(n2!);
        Check("windows canceled while still waiting for the worker never count as slow", !neverBegan.TooSlow);
        clock6 = 100_000; neverBegan.Append(Tone(1000)); var n3 = neverBegan.Next();
        Check("live words go on after waits", n3 != null);
        neverBegan.Begin(n1); // not the window in flight: ignored
        clock6 = 100_000 + LiveSession.SlowWindowFloorMs + 1; neverBegan.Complete(n3!, [new(0, 3000, " Lamp", .05)]);
        Check("Begin for a window that is not in flight is ignored; the live one was never begun, so it is not judged", !neverBegan.TooSlow && neverBegan.Text.Trim() == "Lamp");

        // A stop cancels the window in flight; that is not slowness and must not end anything for the next take.
        long clock3 = 0; var stopped = new LiveSession(32, clock: () => clock3);
        stopped.Append(Tone(1000)); var c0 = stopped.Next()!; stopped.Begin(c0);
        clock3 = LiveSession.SlowWindowFloorMs + 1; stopped.Complete(c0, [new(0, 1000, " Slow", .05)]); // one slow window
        clock3 *= 2; stopped.Append(Tone(1000)); var c = stopped.Next()!; stopped.Begin(c);
        clock3 += 50_000; stopped.Close(); stopped.Abandon(c);
        Check("a window canceled by the stop does not count as a second slow window", !stopped.TooSlow);

        // Fast machine: a 15 s window in 1 s on the test VM is far from slow.
        long clock4 = 0; var quick = new LiveSession(33, clock: () => clock4);
        quick.Append(Tone(15_000)); var d = quick.Next()!; quick.Begin(d); clock4 = 1000; quick.Complete(d, [new(0, 15_000, " Harbor", .05)]);
        clock4 = 3000; quick.Append(Tone(2000)); var e = quick.Next()!; quick.Begin(e); clock4 = 4000; quick.Complete(e, [new(0, 17_000, " Harbor light", .05)]);
        Check("quick windows never trip the slow rule", !quick.TooSlow && quick.Inferences == 2);
        Check("the note tells the person what happens next", LiveTake.TooSlowNote.Contains("when you stop") && LiveTake.TooSlowNote.Length <= 60);
    }

    static short[] Tone(int milliseconds, double amplitude = .2) =>
        Enumerable.Range(0, milliseconds * 16).Select(i => (short)(Math.Sin(i * 2 * Math.PI * 220 / 16000) * amplitude * 32767)).ToArray();

    static void Scheduler()
    {
        var session = new LiveSession(7);
        session.Append(Tone(500));
        Check("no window before 600 ms of speech", session.Next() == null);
        session.Append(Tone(700));
        var first = session.Next();
        Check("first window covers the audio so far", first != null && first.StartSample == 0 && first.EndSample == 1200 * 16 && first.Samples.Length == 1200 * 16);
        session.Append(Tone(5000));
        Check("at most one window runs at a time", session.Next() == null && session.Busy);
        var update = session.Complete(first!, [new(0, 1200, " Marigold", .05)]);
        Check("a finished window updates the live text", update != null && update.Text == "Marigold" && update.Session == "7" && update.Sequence == 0 && !update.IsFinal);
        Check("a repeated reply for the same window is ignored", session.Complete(first!, [new(0, 1200, " Other", .05)]) == null);
        var second = session.Next();
        Check("audio that arrived while busy is coalesced into one window of the newest audio", second != null && second.EndSample == 6200 * 16 && second.Sequence == 1);
        var foreign = new LiveSession(8); foreign.Append(Tone(1500)); var other = foreign.Next()!;
        Check("a reply for another take is ignored", session.Complete(other, [new(0, 1000, " stray", .05)]) == null && session.Busy);
        session.Abandon(second!);
        Check("a canceled window frees the slot", !session.Busy);
        session.Append(Tone(1000));
        var third = session.Next()!;
        Check("sequences keep increasing after a canceled window", third.Sequence == 2);
        string kept = session.Close();
        Check("a reply after stop is discarded", session.Complete(third, [new(0, 1000, " late words", .05)]) == null && session.Text == kept && kept == "Marigold");
        Check("nothing is planned after stop", session.Next() == null);

        var quiet = new LiveSession(9);
        quiet.Append(new short[16 * 3000]);
        Check("silence runs no inference", quiet.Next() == null && quiet.Inferences == 0 && quiet.SilentWindows == 1);

        // A long take: every window stays bounded and the ring never grows.
        var longTake = new LiveSession(10); int largest = 0; long previousEnd = 0; bool ordered = true;
        for (int second2 = 0; second2 < 330; second2++) {
            longTake.Append(Tone(1000));
            if (longTake.Next() is { } window) {
                largest = Math.Max(largest, window.Samples.Length); ordered &= window.EndSample > previousEnd; previousEnd = window.EndSample;
                longTake.Complete(window, [new(0, (int)((window.EndSample - window.StartSample) / 16), " word" + second2, .05)]);
            }
        }
        Check("a 330 s take never sends a window over 15 s", largest > 0 && largest <= 15_000 * 16);
        Check("windows only move forward", ordered && longTake.Inferences > 300);
        Check("the audio ring holds 20 s however long the take", longTake.RingCapacity == 20 * 16_000 && longTake.TotalSamples == 330L * 16_000);

        var failing = new LiveSession(11); failing.Append(Tone(1500)); var lost = failing.Next()!;
        failing.Complete(lost, [new(0, 1500, " Quiet harbor", .05)]);
        failing.Append(Tone(1000)); var broken = failing.Next()!;
        failing.Fail();
        Check("after a live failure nothing more is planned and the words stay", failing.Next() == null && failing.Text == "Quiet harbor" && failing.Complete(broken, [new(0, 1000, " later", .05)]) == null);
    }

    /// W029 W4a: the first window comes 600 ms after speech starts (the audio gate
    /// decides speech), not after a second of audio; every later one after a
    /// second of new audio, as before. Audio is appended as it would arrive.
    static void FirstWindow()
    {
        Check("the gate puts the start of speech at its first loud frame",
            LiveAudioGate.SpeechStart(Floats([.. new short[16 * 450], .. Tone(200)])) == 450 * 16 && LiveAudioGate.SpeechStart(Floats(Tone(200))) == 0);
        Check("four loud frames are not speech, five are", LiveAudioGate.SpeechStart(Floats(Tone(120))) == -1 && LiveAudioGate.SpeechStart(Floats(Tone(150))) == 0
            && !LiveAudioGate.HasSpeech(Floats(Tone(120))) && LiveAudioGate.HasSpeech(Floats(Tone(150))));

        var take = new LiveSession(40);
        take.Append(new short[16 * 300]); take.Append(Tone(500));
        Check("500 ms of speech after 300 ms of silence plans nothing yet", take.Next() == null && take.Inferences == 0 && take.SilentWindows == 0);
        take.Append(Tone(100));
        var first = take.Next();
        Check("600 ms after speech starts the first window covers all the audio so far", first is { Sequence: 0, StartSample: 0, EndSample: 900 * 16 } && first.Samples.Length == 900 * 16);
        Check("a first window asked for as soon as it was due came 0 ms late", take.FirstWindowLateMs == 0);
        take.Complete(first!, [new(0, 900, " Juniper", .05)]);
        take.Append(Tone(600));
        Check("the next window waits for 700 ms of new audio", take.Next() == null);
        take.Append(Tone(100));
        Check("then covers the newest audio", take.Next() is { Sequence: 1, StartSample: 0, EndSample: 1600 * 16 });

        var late = new LiveSession(41);
        late.Append(new short[16 * 1000]);
        Check("a second of silence counts once as silent and plans nothing", late.Next() == null && late.SilentWindows == 1);
        late.Append(new short[16 * 400]);
        Check("more silence under a second plans nothing and is not counted yet", late.Next() == null && late.SilentWindows == 1 && late.Inferences == 0);
        late.Append(Tone(500));
        Check("speech after the silence is waited for until 600 ms of it", late.Next() == null);
        late.Append(Tone(100));
        Check("then the first window covers the take from its start", late.Next() is { Sequence: 0, StartSample: 0, EndSample: 2000 * 16 });

        var slowLoop = new LiveSession(42);
        slowLoop.Append(new short[16 * 300]); slowLoop.Append(Tone(400));
        Check("no first window is late before there is one", slowLoop.Next() == null && slowLoop.FirstWindowLateMs == -1);
        slowLoop.Append(Tone(500));
        Check("a loop that asks 300 ms after the first window was due sees it 300 ms late", slowLoop.Next() is { EndSample: 1200 * 16 } && slowLoop.FirstWindowLateMs == 300);
    }

    static float[] Floats(short[] pcm) => pcm.Select(sample => sample / 32768f).ToArray();
    static short[] Quiet(int milliseconds) => new short[16 * milliseconds];

    /// W029 FINAL: a lone click before speech (a key's, the second tap of a double-tap) never starts the speech
    /// clock, so the first window is not spent on a click and quiet: speech starts at the first run of four loud
    /// frames in a row. Audio is appended as it would arrive; clicks are short loud bursts.
    static void LoneClick()
    {
        // The reviewer's trace: a 30 ms click at 0 ms, quiet to 480 ms, speech from 480 ms.
        Check("a click, quiet, then speech: speech starts where the speech does",
            LiveAudioGate.SpeechStart(Floats([.. Tone(30, .5), .. Quiet(450), .. Tone(300)])) == 480 * 16);
        Check("a 50 ms click across three frames does not start speech either",
            LiveAudioGate.SpeechStart(Floats([.. Quiet(25), .. Tone(50, .5), .. Quiet(405), .. Tone(300)])) == 480 * 16);
        var click = new LiveSession(43);
        click.Append(Tone(30, .5)); click.Append(Quiet(450)); click.Append(Tone(150));
        Check("a click before speech brings no window 150 ms into the speech", click.Next() == null && click.Inferences == 0);
        click.Append(Tone(450));
        Check("after a click the first window comes 600 ms after the speech starts, from the take's start",
            click.Next() is { Sequence: 0, StartSample: 0, EndSample: 1080 * 16 } && click.FirstWindowLateMs == 0);

        Check("two clicks (a double-tap), quiet, then speech: speech starts where the speech does",
            LiveAudioGate.SpeechStart(Floats([.. Tone(30, .5), .. Quiet(270), .. Tone(30, .5), .. Quiet(270), .. Tone(300)])) == 600 * 16);
        var twice = new LiveSession(44);
        twice.Append(Tone(30, .5)); twice.Append(Quiet(270)); twice.Append(Tone(30, .5)); twice.Append(Quiet(270)); twice.Append(Tone(500));
        Check("two clicks before speech bring no window 500 ms into the speech", twice.Next() == null && twice.Inferences == 0);
        twice.Append(Tone(100));
        Check("after two clicks the first window comes 600 ms after the speech starts", twice.Next() is { StartSample: 0, EndSample: 1200 * 16 } && twice.FirstWindowLateMs == 0);

        var atZero = new LiveSession(45);
        atZero.Append(Tone(500));
        Check("speech from the first frame starts at 0 and plans nothing before 600 ms", LiveAudioGate.SpeechStart(Floats(Tone(300))) == 0 && atZero.Next() == null);
        atZero.Append(Tone(100));
        Check("speech from the first frame gets its first window at 600 ms", atZero.Next() is { StartSample: 0, EndSample: 600 * 16 } && atZero.FirstWindowLateMs == 0);

        var silent = new LiveSession(46);
        silent.Append(Quiet(3000));
        Check("silence only: no speech, no window, one silent second counted",
            LiveAudioGate.SpeechStart(Floats(Quiet(3000))) == -1 && silent.Next() == null && silent.Inferences == 0 && silent.SilentWindows == 1);
        var lone = new LiveSession(47);
        lone.Append(Tone(30, .5)); lone.Append(Quiet(2970));
        Check("a click followed by quiet never starts the speech clock", lone.Next() == null && lone.Inferences == 0 && lone.SilentWindows == 1);

        var brief = new LiveSession(48);
        brief.Append(Quiet(300)); brief.Append(Tone(400)); brief.Append(Quiet(100));
        Check("speech shorter than 600 ms plans nothing until 600 ms after it starts", brief.Next() == null);
        brief.Append(Quiet(100));
        Check("speech shorter than 600 ms still gets its first window 600 ms after it starts", brief.Next() is { StartSample: 0, EndSample: 900 * 16 });
        var clickBrief = new LiveSession(49);
        clickBrief.Append(Tone(30, .5)); clickBrief.Append(Quiet(450)); clickBrief.Append(Tone(400)); clickBrief.Append(Quiet(100));
        Check("a click, quiet, then speech shorter than 600 ms: no window until 600 ms after the speech starts", clickBrief.Next() == null);
        clickBrief.Append(Quiet(100));
        Check("then one window holds all of that speech", clickBrief.Next() is { StartSample: 0, EndSample: 1080 * 16 });
    }

    /// Live recognition rests as long as each window took. Time comes from a
    /// test clock; audio is appended as it would arrive.
    static void Resting()
    {
        long now = 0;
        var take = new LiveSession(20, clock: () => now);
        take.Append(Tone(1000));
        var slow = take.Next()!; take.Begin(slow);
        Check("the first window starts at once", slow != null && slow.Sequence == 0);
        now = 900; take.Append(Tone(1000));
        take.Complete(slow!, [new(0, 1000, " Copper", .05)]);
        Check("after a 900 ms window nothing starts during the next 900 ms", take.Next() == null && !take.Busy);
        now = 1799; Check("still resting 1 ms before the rest ends", take.Next() == null);
        now = 1800; var next = take.Next(); take.Begin(next!);
        Check("the next window starts when the rest ends and covers the newest audio", next != null && next.EndSample == 2000 * 16);

        // A fast machine: a 100 ms window never holds the next one back.
        now = 1900; take.Complete(next!, [new(0, 2000, " Copper kettle", .05)]);
        now = 2900; take.Append(Tone(1000));
        Check("a quick window is followed by the next one as soon as there is a second of new audio", take.Next() != null);

        // Cancel: an abandoned slow window rests too, and stopping during a rest keeps the words.
        long clock2 = 0; var canceled = new LiveSession(21, clock: () => clock2);
        canceled.Append(Tone(1000)); var first = canceled.Next()!; canceled.Begin(first);
        clock2 = 800; canceled.Abandon(first); canceled.Append(Tone(1000));
        Check("a canceled slow window does not restart back to back", canceled.Next() == null && !canceled.Busy);
        Check("stopping during a rest ends the take with its words", canceled.Close() == "" && canceled.Next() == null);
        clock2 = 10_000; Check("nothing is planned after stop, even once the rest is over", canceled.Next() == null);

        // Device change: the recorder pauses while the new microphone opens, then audio resumes.
        long clock3 = 0; var device = new LiveSession(22, clock: () => clock3);
        device.Append(Tone(1000)); var before = device.Next()!; device.Begin(before);
        clock3 = 700; device.Complete(before, [new(0, 1000, " Harbor", .05)]);
        clock3 = 4000; Check("no audio during the switch plans nothing", device.Next() == null);
        device.Append(Tone(300)); device.Append(Tone(400)); device.Append(Tone(300));
        var after = device.Next();
        Check("audio from the new device is recognized once a second has arrived", after != null && after.EndSample == 2000 * 16 && after.Sequence == 1);

        // Language change applies from the next take: a new take never waits for the last one's rest.
        long clock4 = 0; var english = new LiveSession(23, clock: () => clock4);
        english.Append(Tone(1000)); var englishWindow = english.Next()!;
        clock4 = 1500; english.Complete(englishWindow, [new(0, 1000, " Lantern", .05)]); english.Close();
        var spanish = new LiveSession(24, clock: () => clock4); spanish.Append(Tone(1000));
        Check("the next take starts its first window at once", spanish.Next() is { Sequence: 0 } && english.Next() == null);
    }

    static void Recovery()
    {
        Check("live words are kept when the final pass fails", LiveTake.Recoverable("  Copper kettle  ") == "Copper kettle");
        Check("no live words means nothing to keep", LiveTake.Recoverable(null) == null && LiveTake.Recoverable(" \n ") == null);
        Check("kept words say plainly nothing was typed", LiveTake.KeptStatus.Contains("Kept in History") && LiveTake.KeptStatus.Contains("nothing was typed"));
    }

    static void PreviewText()
    {
        string story = string.Join(" ", Enumerable.Range(0, 120).Select(i => "lantern" + i));
        string tail = LivePreviewText.Tail(story);
        Check("a long narration shows a bounded tail", tail.StartsWith('…') && tail.Length <= 241 && story.EndsWith(tail[1..]));
        Check("the tail never opens on half a word", story.Split(' ').Contains(tail[1..].Split(' ')[0]));
        Check("short text shows as is", LivePreviewText.Tail("  Quiet river  ") == "Quiet river");
    }

    static void Placement()
    {
        var left = new WorkArea(0, 0, 1920, 1040); var right = new WorkArea(1920, 0, 2560, 1400);
        var (x, y) = LivePreviewPlacement.Place([left, right], new WorkArea(1920 + 1220, 1200, 120, 32), 570, 150, 12);
        Check("preview sits above the control on the control's display", x == 1920 + 1220 + 60 - 285 && y == 1200 - 12 - 150);
        (x, y) = LivePreviewPlacement.Place([left, right], new WorkArea(900, 10, 120, 32), 570, 150, 12);
        Check("no room above puts the preview below the control", y == 10 + 32 + 12 && x >= 0 && x + 570 <= 1920);
        (x, y) = LivePreviewPlacement.Place([left], new WorkArea(1850, 900, 120, 32), 570, 150, 12);
        Check("the preview stays inside the work area", x == 1920 - 570 && y == 900 - 12 - 150);
        (x, _) = LivePreviewPlacement.Place([new WorkArea(0, 0, 320, 480)], new WorkArea(100, 400, 120, 32), 400, 150, 12);
        Check("a display narrower than the preview starts it at the left edge", x == 0);
    }

    static byte[] Reply(uint kind, uint version, uint session, uint sequence, Action<BinaryWriter> body)
    {
        using var data = new MemoryStream(); using (var writer = new BinaryWriter(data, Encoding.UTF8, true)) {
            writer.Write(kind); writer.Write(version); writer.Write(session); writer.Write(sequence); body(writer);
        }
        return data.ToArray();
    }
    static void Segment(BinaryWriter writer, int from, int to, float noSpeech, byte[] text) { writer.Write(from); writer.Write(to); writer.Write(noSpeech); writer.Write(text.Length); writer.Write(text); }
    static byte[] Result(uint session, uint sequence, params (int From, int To, string Text)[] segments) => Reply(LiveWorkerProtocol.Result, LiveWorkerProtocol.Version, session, sequence, writer => {
        writer.Write(segments.Length); foreach (var s in segments) Segment(writer, s.From, s.To, .05f, Encoding.UTF8.GetBytes(s.Text)); writer.Write(12.5);
    });
    static async Task<bool> Rejected(byte[] bytes, uint session = 1, uint sequence = 1)
    {
        try { await LiveWorkerProtocol.ReadReply(new MemoryStream(bytes), session, sequence, CancellationToken.None); return false; }
        catch (InvalidDataException) { return true; }
        catch (EndOfStreamException) { return true; }
    }

    static async Task Framing()
    {
        var request = LiveWorkerProtocol.EncodeRequest(3, 4, "es", new float[] { .5f, -.25f });
        Check("live request carries its magic, version, take and window", BinaryPrimitives.ReadUInt32LittleEndian(request) == 0x31534650
            && BinaryPrimitives.ReadUInt32LittleEndian(request.AsSpan(4)) == LiveWorkerProtocol.Version && LiveWorkerProtocol.Version == 5 && BinaryPrimitives.ReadUInt32LittleEndian(request.AsSpan(8)) == 3 && BinaryPrimitives.ReadUInt32LittleEndian(request.AsSpan(12)) == 4);
        Check("live request carries the language and samples exactly", request.Length == 20 + 2 + 4 + 8 && Encoding.UTF8.GetString(request, 20, 2) == "es"
            && BinaryPrimitives.ReadUInt32LittleEndian(request.AsSpan(22)) == 2 && BinaryPrimitives.ReadSingleLittleEndian(request.AsSpan(26)) == .5f);
        Check("cancel frame names its window", LiveWorkerProtocol.EncodeCancel(3, 4).SequenceEqual(Reply(0x31434650, LiveWorkerProtocol.Version, 3, 4, _ => { })));
        bool Throws(Action action) { try { action(); return false; } catch (InvalidDataException) { return true; } }
        Check("empty and oversized windows are never sent", Throws(() => LiveWorkerProtocol.EncodeRequest(1, 1, "en", [])) && Throws(() => LiveWorkerProtocol.EncodeRequest(1, 1, "en", new float[30 * 16000 + 1])));
        Check("an empty or oversized language is never sent", Throws(() => LiveWorkerProtocol.EncodeRequest(1, 1, "", new float[1])) && Throws(() => LiveWorkerProtocol.EncodeRequest(1, 1, new string('e', 65), new float[1])));

        var (good, skipped) = await LiveWorkerProtocol.ReadReply(new MemoryStream(Result(1, 1, (0, 900, " Brave turtles"), (900, 1800, " 游泳"))), 1, 1, CancellationToken.None);
        Check("a well-formed reply is read", skipped == 0 && good.Segments!.Count == 2 && good.Segments[1].Text == " 游泳" && good.Segments[0].ToMs == 900 && good.Milliseconds == 12.5);
        var error = Reply(LiveWorkerProtocol.Error, LiveWorkerProtocol.Version, 1, 1, writer => { var text = Encoding.UTF8.GetBytes("Canceled."); writer.Write(text.Length); writer.Write(text); });
        var (canceled, _) = await LiveWorkerProtocol.ReadReply(new MemoryStream(error), 1, 1, CancellationToken.None);
        Check("an error reply is read as an error, not words", canceled.Segments == null && canceled.Error == "Canceled.");

        Check("an older protocol version is rejected", await Rejected(Reply(LiveWorkerProtocol.Result, 2, 1, 1, writer => { writer.Write(0); writer.Write(1.0); })));
        Check("a whole-recording reply where a live reply belongs is rejected", await Rejected(Reply(2, 2, 1, 1, writer => writer.Write(0))));
        Check("an unknown reply kind is rejected", await Rejected(Reply(9, 2, 1, 1, _ => { })));
        Check("garbage is rejected", await Rejected(Encoding.ASCII.GetBytes("not a pFlow worker reply at all")));
        Check("too many segments are rejected", await Rejected(Reply(4, 2, 1, 1, writer => writer.Write(513))));
        Check("an oversized segment text is rejected before it is read", await Rejected(Reply(4, 2, 1, 1, writer => { writer.Write(1); Segment(writer, 0, 10, .1f, Encoding.ASCII.GetBytes(new string('a', 4097))); writer.Write(1.0); })));
        Check("too much text overall is rejected", await Rejected(Reply(4, 2, 1, 1, writer => { writer.Write(100); for (int i = 0; i < 100; i++) Segment(writer, 0, 10, .1f, Encoding.ASCII.GetBytes(new string('a', 4096))); writer.Write(1.0); })));
        Check("text that is not UTF-8 is rejected", await Rejected(Reply(4, 2, 1, 1, writer => { writer.Write(1); Segment(writer, 0, 10, .1f, [0xFF, 0xFE]); writer.Write(1.0); })));
        Check("a non-number no-speech value is rejected", await Rejected(Reply(4, 2, 1, 1, writer => { writer.Write(1); Segment(writer, 0, 10, float.NaN, Encoding.ASCII.GetBytes("x")); writer.Write(1.0); })));
        var truncated = Result(1, 1, (0, 900, " Brave turtles"));
        Check("a reply cut short is rejected", await Rejected(truncated[..^5]));

        // Sequence numbers start again each take, so the older take's late reply
        // carries the same sequence as the current request; only the take tells them apart.
        var late = Result(2, 1, (0, 900, " old window")).Concat(Result(1, 2, (0, 900, " old take"))).Concat(Result(2, 2, (0, 900, " current"))).ToArray();
        var (current, discarded) = await LiveWorkerProtocol.ReadReply(new MemoryStream(late), 2, 2, CancellationToken.None);
        Check("late replies for older windows and takes are discarded", discarded == 2 && current.Segments!.Single().Text == " current");
        var flood = Enumerable.Range(0, 3).SelectMany(i => Result(1, (uint)i, (0, 900, " old"))).Concat(Result(1, 5, (0, 900, " current"))).ToArray();
        Check("more stale replies than the limit end the worker", await Rejected(flood, 1, 5));
    }
}
