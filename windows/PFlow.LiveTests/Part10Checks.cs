using System.IO;
using System.Windows.Automation;
using PFlow.Windows;
using PFlow.Core;
internal static partial class Program
{
    static Task Part11ClipboardGuard()
    {
        using var owner = new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters("pFlow fictional clipboard guard") { Width = 10, Height = 10 });
        System.Windows.Clipboard.SetText("Fictional first copy.");
        using var lease = new ClipboardLease(owner.Handle, true);
        lease.Put("Fictional dictation.");
        System.Windows.Clipboard.SetText("Fictional newer copy.");
        bool refused = false;
        try { lease.Put("Fictional second write."); }
        catch (InvalidOperationException) { refused = true; }
        Check("native clipboard guard refuses a second write", refused);
        Check("native clipboard guard keeps newer copy", System.Windows.Clipboard.GetText() == "Fictional newer copy.");
        return Task.CompletedTask;
    }

    static async Task Part9Blocked()
    {
        var rig = Rig("part10-blocked");
        var pipeline = new DictationPipeline(rig.Store, rig.Whisper, rig.Text);
        try {
        foreach (string browser in new[] { "chrome", "edge" }) {
            var page = await OpenPage(browser, "part9blocked", "Fictional prefix.", accessible: true);
            try {
                await Front(page.Window, "fictional blocked " + browser); await Task.Delay(500);
                using var tracking = LiveKeyField.BeginTakeTracking();
                var target = InsertionTarget.Capture(); var slot = new PFlow.Core.LiveInlineSlot();
                Check("blocked " + browser + ": live field starts", slot.Begin("blocked", target.LiveField()) == null);
                Keys(0x78); await Task.Delay(80);
                var person = Native.UnicodeText(" handword");
                for (int i = 0; i < person.Length; i++) person[i].Data.Keyboard.Extra = PersonTag;
                Native.Send(person);
                slot.Reconcile("blocked", "Fictional live words");
                var stop = slot.Reconcile("blocked", "Fictional live words stay");
                await Task.Delay(2400);
                string shown = Title(page.Window);
                Console.WriteLine("PART9 fictional blocked readback=[" + shown + "] stop=" + stop);
                Check("blocked " + browser + ": page blocked two seconds", shown.Contains("stallMs:2"));
                Check("blocked " + browser + ": queued hand word remains after first live update", Occurrences(shown, "handword") == 1);
                const string finished = "Fictional live words stay.";
                var result = await pipeline.Deliver(new DictationPipeline.Prepared(finished, null, 5, false), 3, target, rig.Owner.Handle, (_, _) => { }, CancellationToken.None,
                    new LiveTyping(text => slot.Finalize("blocked", text), () => slot.Typed("blocked"), () => slot.Cancel("blocked"), () => slot.Collapse("blocked"), () => slot.Selection("blocked")));
                var card = new PromptCard(rig.Store);
                try {
                    if (result.Prompt is { } prompt) card.ShowWords(prompt.Text, prompt.Reason, page.Window);
                    await Task.Delay(2500);
                    string landed = Title(page.Window);
                    Console.WriteLine("PART10 fictional after landing=[" + landed + "] status=" + result.Status + " card=" + card.IsVisible);
                    Check("blocked " + browser + ": hand word once after release landing", Occurrences(landed, "handword") == 1);
                    Check("blocked " + browser + ": no pFlow words doubled after delayed keys", Occurrences(landed, "Fictional live words") <= 1);
                    Check("blocked " + browser + ": final in History, refusal shows card", new StateStore(rig.Directory).History.Last().Text == finished && (result.Status == "Inserted" || card.IsVisible));
                } finally { card.Close(); }
                Console.WriteLine("PART9 blocked " + browser + " stop=" + stop);
            } finally { await ClosePage(browser, page); }
        }
        } finally { await CleanUp("", null, "", rig); }
    }

    static async Task Part10Osk()
    {
        var page = await OpenPage("edge", "guard", "Fictional prefix.", accessible: true);
        System.Diagnostics.Process? osk = null;
        try {
            await Front(page.Window, "fictional OSK page");
            osk = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("osk.exe") { UseShellExecute = true });
            await Task.Delay(2000);
            var keyboard = AutomationElement.RootElement.FindFirst(TreeScope.Children, new PropertyCondition(AutomationElement.ClassNameProperty, "OSKMainClass"));
            if (keyboard == null) { Console.WriteLine("NOT RUN: OSK letter, Windows did not expose an on-screen keyboard in this remote session; requires a person."); return; }
            var buttons = keyboard.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button)).Cast<AutomationElement>().ToList();
            var letter = buttons.FirstOrDefault(b => string.Equals(b.Current.Name, "a", StringComparison.OrdinalIgnoreCase));
            if (letter == null) { Console.WriteLine("NOT RUN: OSK letter, no A key exposed by OSK; requires a person."); return; }
            await Front(page.Window, "fictional OSK page");
            var fieldElement = AutomationElement.FocusedElement;
            using var tracking = LiveKeyField.BeginTakeTracking();
            var target = InsertionTarget.Capture(); var slot = new LiveInlineSlot();
            Check("OSK quiet take begins", slot.Begin("osk", target.LiveField()) == null);
            slot.Reconcile("osk", "harbor lights"); slot.Reconcile("osk", "harbor lights glow");
            await Task.Delay(250);
            Native.Send(Native.Key(0x10));
            for (int i = 0; i < "harbor lights".Length; i++) Native.Send(Native.Key(0x25, extended:true), Native.Key(0x25, true, true));
            Native.Send(Native.Key(0x10, true)); Native.Send(Native.UnicodeText("harbour lights"));
            await Task.Delay(250);
            // Click the real OSK letter. OSK keeps the browser focused and sends its own injected input.
            string beforeOsk = Title(page.Window);
            var rect = letter.Current.BoundingRectangle;
            SetCursorPos((int)(rect.Left+rect.Width/2), (int)(rect.Top+rect.Height/2));
            Native.Send(PersonMouse(2), PersonMouse(4)); await Task.Delay(400);
            string before = Title(page.Window);
            Check("OSK letter reached fictional page", before.Count(c => c == 'a') == beforeOsk.Count(c => c == 'a') + 1);
            var final = slot.Finalize("osk", "Harbor lights glow tonight.");
            Check("OSK letter during rewrite refuses landing", final.Result == LiveFinal.Left && Title(page.Window) == before);
        } catch (System.ComponentModel.Win32Exception error) { Console.WriteLine("NOT RUN: OSK requires a person in this session (" + error.NativeErrorCode + ")."); }
        finally { Kill(osk); await ClosePage("edge", page); }
    }
    static async Task Part10Keys()
    {
        var (window, box, seen) = await KeyTarget();
        KeyboardHook.PersonTag = PersonTag;
        try {
            var actions = new List<PFlow.Core.TriggerAction>();
            using var keys = new KeyboardHook(actions.Add, "f9");
            for (int i = 0; i < 50; i++) {
                actions.Clear();
                // Queue a press at landing/reset, then let the UI dispatch it. This uses the real native hook.
                Native.Send(Person(0x78, false));
                keys.Reset();
                await Task.Delay(25);
                Native.Send(Person(0x78, true)); await Task.Delay(25);
                Check("landing/reset repress " + i + ": no stale start or stuck release", actions.Count == 0);
            }
            actions.Clear();
            using var watch = LiveKeyField.BeginTakeTracking();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            Native.Send(Person(0x78, false)); await Task.Delay(80);
            Native.Send(Person(0x45, false), Person(0x45, true));
            Native.Send(Person(0x78, true)); await Task.Delay(100);
            Check("held activation plus other key returns without hook deadlock", clock.ElapsedMilliseconds < 500 && actions.Contains(PFlow.Core.TriggerAction.Cancel));
        } finally { KeyboardHook.PersonTag = 0; window.Close(); }
    }
    static async Task Part10Pointer()
    {
        var rig = Rig("part10-pointer");
        var page = await OpenPage("edge", "body", "Fictional prefix.", accessible:true);
        var gaps = new List<double>();
        bool moving = true;
        var thread = new Thread(() => {
            var clock = System.Diagnostics.Stopwatch.StartNew(); double last = 0;
            while (Volatile.Read(ref moving)) {
                Native.Send(new Native.Input { Type=0, Data=new() { Mouse=new() { X=1, Y=0, Flags=1 } } }, new Native.Input { Type=0, Data=new() { Mouse=new() { X=-1, Y=0, Flags=1 } } });
                double now = clock.Elapsed.TotalMilliseconds; gaps.Add(now-last); last=now; Thread.Sleep(5);
            }
        }) { IsBackground=true };
        try {
            await rig.Whisper.Prewarm(); await Front(page.Window, "fictional pointer take");
            thread.Start();
            var result = await TypeTake("part10-pointer", "part10-pointer-60.wav", rig.Whisper, rig.Store, rig.Text, rig.Preview, rig.Capsule, rig.Owner.Handle, rig.Directory, "msedge");
            moving=false; thread.Join();
            Console.WriteLine("POINTER synthetic movement: events="+gaps.Count+" maxSendIntervalMs="+gaps.Max().ToString("F1")+" audioMs="+result.Report.AudioMs);
            Check("pointer movement throughout long hands-free browser take, no 100ms stall", result.Report.AudioMs >= 59900 && gaps.Count > 1000 && gaps.Max() < 100 && result.Status == "Inserted");
            Console.WriteLine("NOT RUN: physical pointer feel needs a person; narration is the recorded fixture, not a physical microphone take.");
        } finally { moving=false; if(thread.IsAlive)thread.Join(); await ClosePage("edge",page); await CleanUp("",null,"",rig); }
    }

    sealed class Part10Baseline : IDisposable
    {
        readonly System.Diagnostics.Process process;
        readonly BinaryWriter input; readonly BinaryReader output;
        void Text(string s) { var b=System.Text.Encoding.UTF8.GetBytes(s); input.Write((uint)b.Length);input.Write(b); }
        uint Kind() { uint k;do {k=output.ReadUInt32();}while(k==6);return k; }
        public Part10Baseline(string exe,string model)
        {
            process=System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe) {UseShellExecute=false,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true})!;
            _=process.StandardError.BaseStream.CopyToAsync(Stream.Null);
            input=new BinaryWriter(process.StandardInput.BaseStream);output=new BinaryReader(process.StandardOutput.BaseStream);
            input.Write(0x32574650u);input.Write((uint)SpeechThreads.Final(SpeechWorker.LogicalProcessors));input.Write((uint)SpeechThreads.Live(SpeechWorker.LogicalProcessors));Text(model);Text("");input.Flush();
            Check("A2 baseline worker ready",Kind()==1);output.ReadDouble();Console.WriteLine("A2 baseline protocol="+output.ReadUInt32());
        }
        public string Whole(string wav)
        {
            input.Write(0x31514650u);Text(wav);Text("en");Text("");input.Flush();
            uint k=Kind();int count=checked((int)output.ReadUInt32());string s=System.Text.Encoding.UTF8.GetString(output.ReadBytes(count));
            if(k!=2)throw new Exception("Fictional baseline worker failed");
            output.ReadDouble();output.ReadDouble();output.ReadDouble();output.ReadUInt32();return s.Trim();
        }
        public void Dispose(){if(!process.HasExited)process.Kill();process.WaitForExit();process.Dispose();}
    }
    static async Task Part10A2()
    {
        var rig=Rig("part10-a2");rig.Store.Preferences.LiveTextMode=LiveTextModes.Off;
        try {
            await rig.Whisper.Prewarm();
            string old=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Programs","pFlow","engine","pflow-whisper.exe");
            using var baseline=new Part10Baseline(old,Path.Combine(PackageAssets,"models","ggml-small.bin"));
            var pipeline=new DictationPipeline(rig.Store,rig.Whisper,rig.Text);
            for(int order=0;order<2;order++)for(int n=0;n<10;n++) {
                int i=order==0?n:9-n;string name=(i<5?"short-":"medium-")+(i%5+1)+".wav",wav=Path.Combine(root,name);
                string before=await Task.Run(()=>baseline.Whole(wav));
                string rawBefore=before;
                var shapedBefore=await pipeline.Shape(TextProcessing.JoinRecognitionLines(before),rig.Directory,(_,_)=>{},CancellationToken.None);
                before=shapedBefore.Text;
                Console.WriteLine("A2 fictional baseline shaping changed="+(rawBefore!=before));
                var prepared=await pipeline.Prepare(wav,(new FileInfo(wav).Length-44)/32000.0,rig.Directory,(_,_)=>{},CancellationToken.None);
                Check("A2 VM Off whole-pass bytes equal 0.1.29 "+order+"/"+name,System.Text.Encoding.UTF8.GetBytes(before).SequenceEqual(System.Text.Encoding.UTF8.GetBytes(prepared.Text)));
            }
        }finally{await CleanUp("",null,"",rig);}
    }

    static async Task Part10Repress(Hosted pflow, int cable)
    {
        string hostDir=Path.Combine(pflow.Directory,"pflow-fictional-host-repress");hostDirectory=hostDir;
        await StartHost(hostDir);var host=await WindowWith(Path.GetFileName(hostDir)+" host");var rich=Named(host,"Fictional rich");
        try {
            for(int i=0;i<50;i++) {
                await Place(host,rich);End(rich);
                int before=pflow.Store.History.Count; bool running=true,wrapped=false,pressed=false;
                var observer=new Thread(()=>{
                    while(Volatile.Read(ref running)) {
                        if(!wrapped && InsertionTarget.Landing is { } landing) {
                            wrapped=true;
                            InsertionTarget.Landing=confirmed=>{
                                landing(confirmed);pressed=true;
                                Native.Send(Person(ListenKey,false,ListenExtended));
                                new Thread(()=>{Thread.Sleep(100);Native.Send(Person(ListenKey,true,ListenExtended));}){IsBackground=true}.Start();
                            };
                        }
                        Thread.Sleep(1);
                    }
                }){IsBackground=true};observer.Start();
                string? text;
                try { text=await ListenTake(pflow,cable,"short-1.wav"); }
                finally{running=false;observer.Join();}
                await Task.Delay(500);
                Check("real landing repress "+i+": reset drops stale start, microphone closed, one History take",pressed && text!=null && pflow.Store.History.Count==before+1 && !pflow.Recording && WaveRecorder.OpenNow==0);
            }
        } finally { if(Directory.Exists(hostDir))QuitHost(hostDir); }
    }

    static void Part10Timing(string file)
    {
        using var json=System.Text.Json.JsonDocument.Parse(File.ReadAllText(file));
        var numbers=new HashSet<string>(("releaseDelayMs microphoneOpenMs captureMs holdMs microphoneStopMs audioCutMs liveStopMs liveWindows recognitionMs reportMs historySaveMs insertionMs firstLiveUpdateMs firstTypedMs releaseToTextMs liveSlowWindows finalThreads liveThreads totalAfterReleaseMs recordingSeconds warmModelReused modelInitializationMs workerCpuMs nativeRecognitionMs audioContextFrames encoderMs decoderMs").Split(' '));
        bool good=json.RootElement.EnumerateObject().All(p=>p.Value.ValueKind==System.Text.Json.JsonValueKind.Number
            ? numbers.Contains(p.Name)&&p.Value.TryGetDouble(out double n)&&double.IsFinite(n)
            : p.Value.ValueKind==System.Text.Json.JsonValueKind.String && (p.Name switch {
                "engine"=>new[]{"pflow-whisper.exe","pflow-whisper-avx.exe","pflow-whisper-avx2.exe"}.Contains(p.Value.GetString()),
                "liveStopCode"=>new[]{"none","tooSlow","failed"}.Contains(p.Value.GetString()),
                "typingStopCode"=>p.Value.GetString()=="none"||Enum.GetNames<LiveStop>().Contains(p.Value.GetString()),_=>false}));
        Check("timing record contains only allowlisted numbers, engine filename and stop codes",good);
        Check("timing record has thread, CPU, first-live, first-typed and release metrics",new[]{"engine","liveStopCode","typingStopCode","finalThreads","liveThreads","firstLiveUpdateMs","firstTypedMs","releaseToTextMs"}.All(k=>json.RootElement.TryGetProperty(k,out _)));
        Console.WriteLine("TIMING allowlist fields="+json.RootElement.EnumerateObject().Count());
    }

    static async Task Part10A1()
    {
        var rig=Rig("part10-a1");
        bool rest=harnessArgs.Contains("--part10-a1-rest");
        var deadline=SpeechWorker.StallLimit;
        if(rest) { SpeechWorker.StallLimit=TimeSpan.FromMinutes(3); Console.WriteLine("A1 diagnostic: test-only180s progress deadline for x64 emulation; app retry is not exercised by this raw worker benchmark."); }
        try {
            var pcm=Pcm(Path.Combine(root,"short-2.wav"));var samples=new float[pcm.Length/2];
            for(int i=0;i<samples.Length;i++)samples[i]=BitConverter.ToInt16(pcm,i*2)/32768f;
            foreach(string arch in rest ? new[]{"x64"} : new[]{"arm64","x64"}) {
                string exe=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"pFlowBuild","w030","worker-"+arch+".exe");
                using var worker=await SpeechWorker.Start(exe,Path.Combine(PackageAssets,"models",SpeechModels.Small.FileName),Path.Combine(PackageAssets,"models",LiveSpeechModel.FileName),CancellationToken.None);
                var free=new Dictionary<string,(string Text,double Ms)>();
                foreach(string wav in rest ? new[]{"minute-1.wav"} : new[]{"short-1.wav","minute-1.wav"}) {
                    var result=await worker.Transcribe(Path.Combine(root,wav),"en","",CancellationToken.None);free[wav]=(result.Text,result.Metrics.RecognitionMs);
                }
                var liveFree=await worker.RecognizeLive(new LiveWindowRequest(1,1,0,samples.Length,samples),"en",TimeSpan.FromSeconds(30),CancellationToken.None);
                var host=System.Diagnostics.Process.GetCurrentProcess();var child=System.Diagnostics.Process.GetProcessById(worker.Id);
                var original=host.ProcessorAffinity;bool running=true;
                var threads=Enumerable.Range(0,2).Select(_=>new Thread(()=>{while(Volatile.Read(ref running))Thread.SpinWait(1000);}){IsBackground=true}).ToArray();
                try {
                    host.ProcessorAffinity=(IntPtr)15;child.ProcessorAffinity=(IntPtr)15;foreach(var thread in threads)thread.Start();await Task.Delay(200);
                    foreach(string wav in rest ? new[]{"minute-1.wav"} : new[]{"short-1.wav","minute-1.wav"}) {
                        var busy=await worker.Transcribe(Path.Combine(root,wav),"en","",CancellationToken.None);var before=free[wav];
                        Console.WriteLine($"A1 {arch}/{wav}: freeMs={before.Ms:F1} loadedMs={busy.Metrics.RecognitionMs:F1} ratio={busy.Metrics.RecognitionMs/before.Ms:F2}");
                        Check("A1 "+arch+" "+wav+" loaded within4x and byte-identical",busy.Text==before.Text&&busy.Metrics.RecognitionMs<=before.Ms*4);
                    }
                    var liveBusy=await worker.RecognizeLive(new LiveWindowRequest(1,2,0,samples.Length,samples),"en",TimeSpan.FromSeconds(30),CancellationToken.None);
                    string WordsOf(LiveWorkerProtocol.Response r)=>string.Join("|",r.Segments?.Select(s=>s.Text)??[]);
                    Console.WriteLine($"A1 {arch} live: freeMs={liveFree.Milliseconds:F1} loadedMs={liveBusy.Milliseconds:F1}");
                    Check("A1 "+arch+" live windows within2s and byte-identical",liveFree.Error==null&&liveBusy.Error==null&&liveFree.Milliseconds<=2000&&liveBusy.Milliseconds<=2000&&WordsOf(liveFree)==WordsOf(liveBusy));
                }finally{running=false;foreach(var thread in threads)if(thread.IsAlive)thread.Join();host.ProcessorAffinity=original;}
            }
        }finally{await CleanUp("",null,"",rig);}
    }

}
