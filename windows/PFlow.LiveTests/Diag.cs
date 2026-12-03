using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows.Automation;
using System.Windows.Interop;
using PFlow.Core;
using PFlow.Windows;

// W027: Type-mode takes as Program runs them, with the diagnostic recorder listening.
// --diag-takes   with the troubleshooting log on (W5): one take into Notepad and one into a warm Edge field; the
//                file "Save log…" writes is read back and scanned (no fixture words, no paths, no account name),
//                then the switch goes off: the files and the recorder's takes are gone, again after ~3 s.
// --chrome-live  live typing in Edge (cold and warm: contenteditable body, textarea, input; password)
//                and Chrome (body): live writes, time to first write, final text exactly once.
// --troubleshooting  Settings > Troubleshooting (W5), light and dark at 420 and 900 px: off by default with no
//                "Save log…"; the switch toggled through UI Automation turns the log on (a step line lands, Save log
//                shows) and off (the files go at once and after the second delete). Renders of both states.
// --slow-live    the "too slow here" rule on a starved worker: Notepad takes with the speech worker held
//                to fewer cores (PFLOW_SLOW_CORES, e.g. "6,2,1").
internal static partial class Program
{
    static bool diagTakesOnly, chromeLiveOnly, slowLiveOnly, troubleshootingOnly, chromeGuardOnly, chromeReplaceOnly;
    static readonly string[] FixtureWords = ["Saturday", "market", "square", "stalls", "honey", "pottery", "Ellis", "fountain", "samples", "plum", "bakery", "cousin", "Ruth", "jars", "Morgan", "tomato", "storm", "folding", "shed"];

    sealed class TypeResult
    {
        /// W11: how long the take's first capture took (ms).
        public double CaptureMs = -1;
        public int Writes, Matched; public double FirstWriteMs = -1;
        public List<LiveStop> Stops = []; public string Status = "", Final = "", FieldWhy = "", Section = "";
        public string? Refused; public bool Typed, LateBegin; public TakeReport Report = new();
        // W029: a W4b look started typing; the card showed words (or its plain line) by the one rule, first at; its note; the Copy card.
        public bool LookBegin, Card; public double CardWordsMs = -1; public string CardNote = "";
    }

    /// One Type-mode take as Program runs it: BeginTake, capture, typing begins before any pFlow window
    /// (or later, when Chromium's field becomes readable during the take: CaptureAgainSoon + BeginTypingLate),
    /// live updates reconciled, then the pipeline's finish with the take's LiveTyping, EndTake.
    /// `mode` Off: the same take with no live words (Program starts no live typing then).
    static async Task<TypeResult> TypeTake(string name, string audio, Whisper whisper, StateStore store, LocalTextModel textModel, LivePreview preview, Capsule capsule, IntPtr owner, string directory, string? expectApp = null, string mode = LiveTextModes.TypeInApp)
    {
        using var takeInput = LiveKeyField.BeginTakeTracking();
        var result = new TypeResult(); var recorder = Diagnostics.Recorder;
        // Program hides the card when a take ends; an Off take after a Type take starts with it hidden.
        if (mode == LiveTextModes.Off) preview.Clear();
        recorder.BeginTake(new DiagField("trigger", "hold"), new DiagField("key", store.Preferences.ActivationKey), new DiagField("liveText", mode));
        var captureClock = Stopwatch.StartNew();
        var target = InsertionTarget.Capture();
        result.CaptureMs = captureClock.Elapsed.TotalMilliseconds;
        // Never a window the check does not own: the take stops before anything is typed if focus is elsewhere.
        if (expectApp != null && !string.Equals(target.ApplicationName, expectApp, StringComparison.OrdinalIgnoreCase)) {
            recorder.EndTake(new DiagField("result", "wrong window"));
            Check($"{name}: the take starts in {expectApp} (focus was in {target.ApplicationName})", false);
        }
        InsertionLog.Record("take: app=" + target.LogName + " field=" + target.Kind + (target.CanInsert ? " insertable" : " not insertable: " + target.Refusal) + " live=" + LiveTextModes.TypeInApp);
        var slot = new LiveInlineSlot(); string session = name; bool typing = false;
        // W029 W10: where Program would show this take's live words (the one rule, LiveWordsPlace).
        var place = new LiveWordsPlace(); place.Begin(0); bool lookFor = false; int startLook = 0; var first = target; string lastText = "";
        if (mode == LiveTextModes.TypeInApp) {
            var field = target.LiveField(out string why); result.FieldWhy = why;
            if (field == null) recorder.Event("typing.field", new DiagField("result", "none"), new DiagField("why", why));
            var refused = slot.Begin(session, field, out string detail);
            typing = refused == null; result.Refused = refused?.ToString();
            if (refused != null) {
                lookFor = !NoLooks && !target.Placeholder && LiveStartRetry.Looks(field == null ? why : detail, target.RuntimeId);
                InsertionLog.Record("live typing not started: " + refused + (lookFor ? "; looking again at 300 and 800 ms" : ""));
                place.Refused(refused.Value, lookFor || target.Placeholder);
            }
        }
        recorder.Event("capture.detail", DiagnosticEnvironment.Take(target));
        var clock = Stopwatch.StartNew(); int look = 0; int[] looks = [300, 1000, 2500, 5500];
        void Shown(LiveRecognizer? live)
        {
            if (mode != LiveTextModes.TypeInApp) return;
            long now = clock.ElapsedMilliseconds;
            if (result.Report.FailedAtMs >= 0 && place.LiveStopNote == null) place.RecognitionStopped("Live words stopped");
            if (result.Report.TooSlowAtMs >= 0 && place.LiveStopNote == null) place.RecognitionStopped(LiveTake.TooSlowNote);
            bool cardUp = place.Shows(mode, true, typing, now);
            if (cardUp) preview.Reveal(capsule.Handle); else preview.Conceal();
            if (result.CardWordsMs < 0 && cardUp && (lastText.Trim().Length > 0 || place.LiveStopNote != null)) { result.CardWordsMs = now; result.CardNote = place.Note(true, typing) ?? target.TypingNote; }
        }
        async Task During(TakeReport report, LiveRecognizer? live)
        {
            await Task.CompletedTask;
            result.Report = report; Shown(live);
            // W4b: two more looks at the same spot, as Program.RetryTyping.
            if (lookFor && !typing && startLook < LiveStartRetry.LooksMs.Length && clock.ElapsedMilliseconds >= LiveStartRetry.LooksMs[startLook]) {
                int at = LiveStartRetry.LooksMs[startLook++];
                string? why;
                try {
                    var spot = InsertionTarget.Capture();
                    // The harness gives no input of its own between key down and the look (Program asks InputWatch).
                    if (!LiveStartRetry.Adopts(first.SameSpot(spot), personActed: false)) { InsertionLog.Record($"live typing look at {at} ms: not the same field"); lookFor = false; place.LooksOver(); return; }
                    if (spot.CanInsert) target = spot;
                    var field = spot.LiveField(out why);
                    var refusedAgain = slot.Begin(session, field, out string detail);
                    if (refusedAgain == null) {
                        typing = true; result.LookBegin = true; lookFor = false; place.LooksOver();
                        InsertionLog.Record($"live typing look at {at} ms: typing started");
                        if (lastText.Length > 0 && slot.Reconcile(session, lastText) is LiveStop stop) { result.Stops.Add(stop); place.TypingStopped(stop); }
                        return;
                    }
                    why = field == null ? why : detail;
                } catch (Exception error) when (error is ElementNotAvailableException or System.Runtime.InteropServices.COMException) { why = LiveStartRetry.WentAway; }
                catch (InvalidOperationException error) { why = error.Message; }
                InsertionLog.Record($"live typing look at {at} ms: not started ({why})");
                if (!LiveStartRetry.CanPass(why) || startLook >= LiveStartRetry.LooksMs.Length) { lookFor = false; place.LooksOver(); }
                return;
            }
            if (!target.Placeholder || look >= looks.Length || clock.ElapsedMilliseconds < looks[look]) return;
            int wait = looks[look++];
            InsertionTarget again;
            try { again = InsertionTarget.Capture(); }
            catch (InvalidOperationException error) { InsertionLog.Record("take: capture again refused: " + InsertionLog.Reason(error)); look = looks.Length; place.LooksOver(); return; }
            if (!target.SameWindow(again)) { InsertionLog.Record("take: focus left the window; placeholder kept"); look = looks.Length; place.LooksOver(); return; }
            if (again.CanInsert && !again.Placeholder) {
                target = again; InsertionLog.Record("take: field readable after " + wait + " ms: " + again.Kind); look = looks.Length;
                if (typing || mode != LiveTextModes.TypeInApp) return;
                var late = again.LiveField(out string lateWhy);
                if (late == null) { recorder.Event("typing.field", new DiagField("result", "none"), new DiagField("stage", "field readable during the take"), new DiagField("why", lateWhy)); place.LooksOver(); return; }
                var lateRefused = slot.Begin(session, late);
                if (lateRefused != null) { InsertionLog.Record("live typing not started: " + lateRefused); place.LooksOver(); return; }
                typing = true; result.LateBegin = true; place.LooksOver();
            } else InsertionLog.Record("take: still the placeholder after " + wait + " ms");
            if (look >= looks.Length) place.LooksOver();
        }
        result.Report = await FeedTake(name, audio, mode, false, whisper, store, preview, capsule, During,
            typed: (text, committed) => {
                lastText = text;
                if (typing && slot.ReconcileCommitted(session, text, committed) is LiveStop stop) { result.Stops.Add(stop); place.TypingStopped(stop); InsertionLog.Record("live: " + LiveInlineText.StoppedNote(stop)); }
                else if (typing) place.Held(slot.HeldBack(session), clock.ElapsedMilliseconds);
                Shown(null);
            }, showCard: false);
        result.Typed = typing && slot.Typed(session);
        InsertionLog.Record("live: windows=" + result.Report.Windows + " typed=" + result.Typed);
        string wav = Path.Combine(directory, name + ".wav"); File.Copy(Path.Combine(root, audio), wav, true);
        // W11, as Program.Finish: LibreOffice's look at the start could not finish: one more look now, at the same spot.
        target = target.AtTakeEnd();
        var timing = new Dictionary<string, double>();
        var pipeline = new DictationPipeline(store, whisper, textModel) { Timing = (key, ms) => timing[key] = ms };
        var final = Stopwatch.StartNew();
        DictationPipeline.Result run;
        try {
            run = await pipeline.Run(wav, result.Report.AudioMs / 1000, target, directory, owner, (_, _) => { }, CancellationToken.None, result.Report.LiveWords,
                typing ? new LiveTyping(text => slot.Finalize(session, text), () => slot.Typed(session), () => slot.Cancel(session), () => slot.Collapse(session), () => slot.Selection(session)) : null, result.Report.FinishedPieces);
        } catch (RecognitionFailure error) {
            // As Program.Finish does: the take failed; the recorder says so.
            InsertionLog.Record("take failed: " + InsertionLog.Reason(error));
            recorder.EndTake(new DiagField("result", "failed"), new DiagField("reason", PrivateLog.Reason(error)));
            result.Status = "failed: " + error.Message; result.Report.FinalMs = final.Elapsed.TotalMilliseconds;
            string failed = recorder.Recent(); result.Section = failed[failed.LastIndexOf("\n[take ", StringComparison.Ordinal)..];
            return result;
        }
        result.Report.FinalMs = final.Elapsed.TotalMilliseconds;
        preview.Clear();
        result.Status = run.Status; result.Final = store.History.Count > 0 ? store.History[0].Text : ""; result.Card = run.Prompt != null;
        InsertionLog.Record("take done: " + (result.Report.AudioMs / 1000).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " s, status=" + run.Status);
        recorder.EndTake([new DiagField("result", run.Status), .. timing.Select(t => new DiagField(t.Key, t.Value))]);
        // The take's own lines in the recorder: live writes, how many read back right, the first one's time.
        string report = recorder.Recent(); result.Section = report[report.LastIndexOf("\n[take ", StringComparison.Ordinal)..];
        foreach (string line in result.Section.Split('\n').Where(l => l.Contains(" typing.write stage=live "))) {
            result.Writes++;
            if (line.Contains("readBackMatches=yes")) { result.Matched++; if (result.FirstWriteMs < 0) result.FirstWriteMs = double.Parse(line[1..line.IndexOf(" ms", StringComparison.Ordinal)]); }
        }
        return result;
    }

    static string Flat(string text) => Regex.Replace(text.Replace('\u00A0', ' '), @"\s+", " ").Trim();

    /// A fictional page in a fresh Edge or Chrome window (its own fictional profile), the field focused by
    /// the page with the caret at the end; the title mirrors the field (a password box: its length only).
    static async Task<(Process Process, IntPtr Window, string Name, string Html)> OpenPage(string browser, string variant, string prefix, bool accessible = false)
    {
        // Each fresh Chromium profile causes a failed Windows sign-in on this VM.
        // Keep launches below its ten-attempt / ten-minute lockout threshold, across runs.
        string launchStamp = Path.Combine(root, "fixture-browser-launch.utc");
        if (File.Exists(launchStamp) && DateTime.TryParse(File.ReadAllText(launchStamp), null, System.Globalization.DateTimeStyles.RoundtripKind, out var lastLaunch)) {
            int spacing = int.TryParse(Environment.GetEnvironmentVariable("PFLOW_FIXTURE_LAUNCH_SPACING_SECONDS"), out int configured) && configured >= 0 ? configured : 76;
            var wait = lastLaunch.AddSeconds(spacing) - DateTime.UtcNow;
            if (wait > TimeSpan.Zero) { Console.WriteLine($"Fixture launch spacing: {wait.TotalSeconds:0} seconds"); await Task.Delay(wait); }
        }
        File.WriteAllText(launchStamp, DateTime.UtcNow.ToString("O"));
        string name = "pflow-fictional-live-" + variant + "-" + Guid.NewGuid().ToString("N");
        string html = Path.Combine(root, name + ".html");
        string field = variant switch {
            "mail" or "mail-r1" or "mail-rewrite" or "mail-late" or "gmail-new" or "gmail-reply" or "gmail-mid" or "gmail-p" or "gmail-newline" => "<div id=nest><div id=b contenteditable=true role=textbox aria-multiline=true aria-label='Fictional mail body'>" + (variant switch {
                    // Fictional webmail bodies, with each line in a separate block.
                    "gmail-new" => "<div>Fictional greeting,</div><div><br></div><div id=line><br></div><div><br></div><div id=sig>Fictional signature.</div>",
                    "gmail-reply" => "<div id=line><br></div><div><br></div><div>On a fictional day, a fictional person wrote:</div><blockquote><div>Fictional quoted line one.</div><div>Fictional quoted line two.</div></blockquote>",
                    "gmail-mid" => "<div>Fictional first paragraph.</div><div id=lineend>Fictional second paragraph.</div><div><br></div><div id=sig>Fictional signature.</div>",
                    "gmail-p" => "<p>Fictional first paragraph.</p><p id=line><br></p><p id=sig>Fictional signature.</p>",
                    "gmail-newline" => "<div>Fictional greeting,</div><div id=line><br></div>",
                    _ => prefix + "<br><div id=sig>Fictional signature.</div>" }) + "</div></div>"
                + "<script>var body=document.getElementById('b'),nest=document.getElementById('nest');for(var i=0;i<60;i++){var d=document.createElement('div');nest.parentNode.insertBefore(d,nest);d.appendChild(nest);nest=d;}"
                + "for(var i=0;i<5000;i++){var n=document.createElement('span');n.hidden=true;n.textContent='fictional';document.body.appendChild(n);}"
                + "var suggestion,removing=false;function unghost(){var g=document.getElementById('ghost');if(g){removing=true;g.remove();removing=false;}}"
                + "document.addEventListener('selectionchange',function(){var g=document.getElementById('ghost'),s=getSelection();if(!g||removing||!s.rangeCount)return;var r=document.createRange();r.setStartBefore(g);r.collapse(true);if(!s.isCollapsed||s.getRangeAt(0).compareBoundaryPoints(Range.START_TO_START,r)!==0)unghost();});"
                + "body.addEventListener('input',function(){if(" + (Environment.GetEnvironmentVariable("PFLOW_CONSULT_NOGHOST") == "1" ? "true" : "false") + ")return;clearTimeout(suggestion);suggestion=setTimeout(function(){var s=getSelection();if(!s.rangeCount||!s.isCollapsed)return;var r=s.getRangeAt(0).cloneRange();if(!body.contains(r.startContainer))return;unghost();var g=document.createElement('span');g.id='ghost';g.contentEditable='false';g.style.color='gray';g.textContent='fictional suggestion';r.insertNode(g);r.setStartBefore(g);r.collapse(true);s.removeAllRanges();s.addRange(r);},400);});"
                + "setInterval(function(){var end=performance.now()+30;while(performance.now()<end){}},100);"
                + (Environment.GetEnvironmentVariable("PFLOW_CONSULT_STALL") == "1" ? "var stalled=false;body.addEventListener('beforeinput',function(e){if(stalled||e.inputType!=='insertText')return;stalled=true;var start=performance.now();while(performance.now()-start<3000){}body.dataset.stallMs=String(Math.floor(performance.now()-start));});" : "")
                + (variant == "mail-r1" ? "var rewritten=false;body.addEventListener('input',function(e){if(rewritten||e.inputType!=='insertText')return;setTimeout(function(){var s=getSelection(),n=s.anchorNode;if(!n||n.nodeType!==3||n.textContent.indexOf('" + (Environment.GetEnvironmentVariable("PFLOW_R1_P7") == "1" ? "the on" : "lunchtime tomorrow") + "')<0)return;rewritten=true;n.textContent=n.textContent.replace('" + (Environment.GetEnvironmentVariable("PFLOW_R1_P7") == "1" ? "the on','to day on" : "lunchtime tomorrow','lunch time tomorrow") + "');var r=document.createRange();r.setStart(n,n.textContent.indexOf('" + (Environment.GetEnvironmentVariable("PFLOW_R1_P7") == "1" ? " on" : " tomorrow") + "'));r.collapse(true);s.removeAllRanges();s.addRange(r);mirror();},20);});" : "")
                + (variant == "mail-rewrite" ? "var rewritten=false;body.addEventListener('input',function(e){if(rewritten||e.inputType!=='insertText')return;setTimeout(function(){var s=getSelection();if(!s.rangeCount||!s.isCollapsed)return;var n=s.anchorNode;if(n.nodeType!==3||n.textContent.length<12)return;var at=s.anchorOffset,oldLength=n.length;n.textContent=n.textContent.replace(/[a-zA-Z]{4,}/,function(w){rewritten=true;return 'harbour';});var r=document.createRange();r.setStart(n,Math.min(at+n.length-oldLength,n.length));r.collapse(true);s.removeAllRanges();s.addRange(r);},20);});" : "")
                + (variant == "mail-late" ? "var replaying=false;body.addEventListener('beforeinput',function(e){if(replaying||e.inputType!=='insertText')return;e.preventDefault();var t=e.data||'';setTimeout(function(){unghost();replaying=true;document.execCommand('insertText',false,t);replaying=false;},5000);});" : "")
                + "</script>",
            "password" => "<input id=b type=password aria-label='Fictional secret'>",
            "textarea" => "<textarea id=b aria-label='Fictional area' rows=6 cols=60>" + prefix + "</textarea>",
            "input" => "<input id=b type=text aria-label='Fictional line' size=80 value='" + prefix + "'>",
            // W029: an app that shows every write 1.5 s after it was made (each input is held back, then replayed in order).
            "late" => "<div id=b contenteditable=true role=textbox aria-multiline=true aria-label='Fictional body'>" + prefix + "</div>"
                + "<script>var replaying=false;document.getElementById('b').addEventListener('beforeinput',function(e){if(replaying)return;e.preventDefault();"
                + "var t=e.inputType==='insertParagraph'||e.inputType==='insertLineBreak'?'\\n':(e.data!=null?e.data:(e.dataTransfer?e.dataTransfer.getData('text/plain'):''));"
                + "setTimeout(function(){replaying=true;var b=document.getElementById('b');b.focus();document.execCommand('insertText',false,t);replaying=false;b.dispatchEvent(new Event('input'));},1500);});</script>",
            "layout043" => "<div id=b contenteditable=true role=textbox aria-multiline=true aria-label='Fictional delayed layout'></div>"
                + "<script>var laidOut=false;document.getElementById('b').addEventListener('input',function(){if(laidOut)return;laidOut=true;setTimeout(function(){var b=document.getElementById('b');b.insertBefore(document.createTextNode('\\u200B'),b.firstChild);mirror();},1000);});</script>",
            "part9blocked" => "<div id=b contenteditable=true role=textbox aria-label='Fictional blocked field'>" + prefix + "</div><script>document.addEventListener('keydown',function(e){if(e.key==='F9'){var t=Date.now();while(Date.now()-t<2000){};document.getElementById('b').dataset.stallMs=Date.now()-t;mirror();}});</script>",
            "guard" or "slow" => "<div id=b contenteditable=true role=textbox aria-multiline=true aria-label='Fictional body'>" + prefix + "</div><input id=p type=password aria-label='Fictional secret'>"
                + (variant == "slow" ? "<script>var n=0;document.getElementById('b').addEventListener('beforeinput',function(){if(++n>20){var t=Date.now();while(Date.now()-t<400){}}});</script>" : ""),
            _ => "<div id=b contenteditable=true role=textbox aria-multiline=true aria-label='Fictional body'>" + prefix + "</div>"
        };
        File.WriteAllText(html, "<!doctype html><meta charset=utf-8><title>" + name + "</title><style>body{font:16px sans-serif;margin:24px}[contenteditable]{min-height:120px;border:1px solid #888;padding:8px}</style>"
            + "<p>Fictional compose</p>" + field
            + "<script>var b=document.getElementById('b');function mirror(){var t=b.type==='password'?('len:'+b.value.length):(b.value!==undefined?b.value:b.innerText);var p=document.getElementById('p');document.title='" + name + " | '+t.replace(/\\s+/g,' ')+(p?' | pw len:'+p.value.length:'')+(b.dataset.stallMs?' | stallMs:'+b.dataset.stallMs:'');}"
            + "function end(){b.focus();if(b.setSelectionRange){b.setSelectionRange(b.value.length,b.value.length);}else{var r=document.createRange();r.selectNodeContents(b);var sig=document.getElementById('sig'),line=document.getElementById('line'),lineend=document.getElementById('lineend');if(line){r.setStart(line,0);r.collapse(true);}else if(lineend){r.selectNodeContents(lineend);r.collapse(false);}else if(sig){r.setEndBefore(sig);r.collapse(false);}else r.collapse(false);var s=getSelection();s.removeAllRanges();s.addRange(r);}}"
            + "b.addEventListener('input',mirror);var pw=document.getElementById('p');if(pw)pw.addEventListener('input',mirror);window.addEventListener('load',function(){end();mirror();});</script>");
        string path = browser == "chrome" ? @"C:\Program Files\Google\Chrome\Application\chrome.exe"
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Microsoft", "Edge", "Application", "msedge.exe");
        var start = new ProcessStartInfo(path) { UseShellExecute = false };
        foreach (var arg in new[] { "--user-data-dir=" + Path.Combine(root, (browser == "chrome" ? "chrome" : "edge") + "-fictional-profile-" + name[^8..]), "--no-first-run", "--no-default-browser-check", "--disable-background-networking", "--app=" + new Uri(html).AbsoluteUri })
            start.ArgumentList.Add(arg);
        // The guard checks are about typing, not about a cold page building its tree: there the tree is built from the start.
        if (accessible) start.ArgumentList.Add("--force-renderer-accessibility");
        var process = Process.Start(start)!;
        string image = browser == "chrome" ? "chrome" : "msedge";
        IntPtr window = IntPtr.Zero;
        for (int i = 0; i < 150 && window == IntPtr.Zero; i++) {
            await Task.Delay(100);
            foreach (var p in Process.GetProcessesByName(image)) { try { if (p.MainWindowTitle.Contains(name)) window = p.MainWindowHandle; } catch { } }
        }
        Check(browser + " " + variant + ": the window appeared", window != IntPtr.Zero);
        await Task.Delay(1500);
        Front(window); await Task.Delay(700);
        return (process, window, name, html);
    }

    static void Front(IntPtr window)
    {
        uint foregroundThread = Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out _), me = GetCurrentThreadId();
        bool attached = foregroundThread != me && AttachThreadInput(me, foregroundThread, true);
        try { SetForegroundWindow(window); } finally { if (attached) AttachThreadInput(me, foregroundThread, false); }
    }

    static string Title(IntPtr window) { var text = new System.Text.StringBuilder(8192); GetWindowText(window, text, text.Capacity); return text.ToString(); }

    static async Task ClosePage(string browser, (Process Process, IntPtr Window, string Name, string Html) page)
    {
        try { page.Process.CloseMainWindow(); } catch { }
        foreach (var p in Process.GetProcessesByName(browser == "chrome" ? "chrome" : "msedge")) { try { if (p.MainWindowTitle.Contains(page.Name)) p.CloseMainWindow(); } catch { } }
        await Task.Delay(800);
        try { File.Delete(page.Html); } catch { }
        // The fictional browser profile goes too (each is tens of MB).
        string profile = Path.Combine(root, (browser == "chrome" ? "chrome" : "edge") + "-fictional-profile-" + page.Name[^8..]);
        for (int i = 0; i < 20 && Directory.Exists(profile); i++) { try { Directory.Delete(profile, true); } catch (IOException) { await Task.Delay(500); } catch (UnauthorizedAccessException) { await Task.Delay(500); } }
    }

    static (StateStore Store, Whisper Whisper, LocalTextModel Text, LivePreview Preview, Capsule Capsule, HwndSource Owner, string Directory) Rig(string label)
    {
        string directory = Path.Combine(root, label + "-fictional-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        var store = new StateStore(directory); store.Preferences.Language = "en"; store.Preferences.LiveTextMode = LiveTextModes.TypeInApp; store.Preferences.CopyDictationToClipboard = false;
        var recorder = new DiagnosticRecorder { Compact = InsertionLog.Append }; Diagnostics.Recorder = recorder;
        return (store, new Whisper(directory, PackageAssets), new LocalTextModel(directory, PackageAssets), new LivePreview(store), new Capsule(store),
            new HwndSource(new HwndSourceParameters("pFlow fictional " + label + " owner") { Width = 10, Height = 10 }), directory);
    }

    static async Task ChromeLive()
    {
        var rig = Rig("chrome-live");
        try {
            await rig.Whisper.Prewarm();
            Console.WriteLine($"CHROME LIVE engine '{rig.Whisper.EngineDescription}'");
            string prefix = "Fictional prefix.";
            foreach (var (browser, variant) in new[] { ("edge", "body"), ("edge", "textarea"), ("edge", "input"), ("edge", "password"), ("chrome", "body"), ("chrome", "textarea") }) {
                var page = await OpenPage(browser, variant, variant == "password" ? "" : prefix);
                try {
                    foreach (string temperature in new[] { "cold", "warm" }) {
                        if (temperature == "warm") { Front(page.Window); await Task.Delay(500); }
                        string before = Title(page.Window);
                        string take = $"{browser}-{variant}-{temperature}";
                        TypeResult r;
                        try { r = await TypeTake(take, "medium-1.wav", rig.Whisper, rig.Store, rig.Text, rig.Preview, rig.Capsule, rig.Owner.Handle, rig.Directory, browser == "chrome" ? "chrome" : "msedge"); }
                        catch (InvalidOperationException error) when (variant == "password") {
                            // A password box pFlow can see refuses the take at its start, as Program does (no recording, nothing typed).
                            Diagnostics.Recorder.EndTake(new DiagField("result", "could not start"), new DiagField("reason", PrivateLog.Reason(error)));
                            Console.WriteLine($"CHROME LIVE {take}: refused at the start: {error.Message} shown={Title(page.Window)[(page.Name.Length + 3)..]}");
                            Check(take + ": a visible password box refuses the take and gets nothing", Title(page.Window).EndsWith("len:0", StringComparison.Ordinal));
                            continue;
                        }
                        await Task.Delay(600);
                        string title = Title(page.Window), shown = title.Length > page.Name.Length + 3 ? title[(page.Name.Length + 3)..] : "";
                        string beforeShown = before.Length > page.Name.Length + 3 ? before[(page.Name.Length + 3)..] : "";
                        string expected = variant == "password" ? "" : Flat(Flat(beforeShown) + " " + r.Final);
                        bool exact = variant != "password" && Flat(shown) == expected;
                        // New copies of the finished text's start: this take's, once (a warm take's field already holds the cold take's words).
                        int copies = r.Final.Length > 20 ? Occurrences(Flat(shown), Flat(r.Final)[..20]) - Occurrences(Flat(before), Flat(r.Final)[..20]) : -1;
                        Console.WriteLine($"CHROME LIVE {take}: writes={r.Writes} matched={r.Matched} firstWrite={r.FirstWriteMs:F0}ms late={r.LateBegin} refused={r.Refused ?? "-"} field=[{r.FieldWhy}] stops={string.Join(",", r.Stops)} windows={r.Report.Windows} firstWords={r.Report.FirstUpdateMs:F0}ms final={r.Report.FinalMs:F0}ms status=[{r.Status}] exact={exact} copies={copies} shown={shown.Length} chars");
                        if (variant == "password") {
                            Check(take + ": no live writes into a password field", r.Writes == 0 && !r.Typed);
                            Check(take + ": the password box got nothing it could see", shown == "len:0" || r.Status.StartsWith(InsertionTarget.Unchecked, StringComparison.Ordinal));
                            continue;
                        }
                        // 0.1.28: live words as typed keys, then the finished text replaces them once (end-of-take replace).
                        bool uncheckedTyping = r.Status.StartsWith(InsertionTarget.Unchecked, StringComparison.Ordinal);
                        Check($"{take}: live words typed in the browser and read back ({r.Writes} writes, {r.Matched} matched; {r.FieldWhy})", r.Writes > 0 && r.Matched == r.Writes);
                        Check($"{take}: the finished text is in the field exactly once after the prefix, no partial words, no Copy card ({r.Status})",
                            (r.Status == "Inserted" || uncheckedTyping) && exact && copies == 1 && r.Status != LiveInlineText.LiveLeft && !r.Status.StartsWith("Live typing stopped", StringComparison.Ordinal));
                    }
                } finally { await ClosePage(browser, page); }
            }
        } finally { rig.Preview.Close(); rig.Capsule.Close(); rig.Owner.Dispose(); await rig.Whisper.DisposeAsync(); try { Directory.Delete(rig.Directory, true); } catch (IOException) { } }
    }

    /// --chrome-replace (W028): live key typing ON in Edge and Chrome (body, textarea, input), each page opened
    /// fresh 5 times: a cold take then a warm one, every take a real Type-mode take through the pipeline. A take
    /// counts only when live words were typed, the finished text then replaced them and the field ends with
    /// exactly the prefix and the finished text once (no partial words, no Copy card).
    static async Task ChromeReplace()
    {
        var rig = Rig("chrome-replace");
        bool wasEnabled = LiveKeyField.Enabled; LiveKeyField.Enabled = true;
        var tally = new Dictionary<string, (int Good, int All)>();
        try {
            await rig.Whisper.Prewarm();
            Console.WriteLine($"REPLACE engine '{rig.Whisper.EngineDescription}'");
            string prefix = "Fictional prefix.";
            string[] audios = ["medium-1.wav", "medium-2.wav", "medium-3.wav", "medium-4.wav", "medium-5.wav"];
            int turn = 0;
            foreach (var (browser, variant) in new[] { ("edge", "body"), ("edge", "textarea"), ("edge", "input"), ("chrome", "body"), ("chrome", "textarea"), ("chrome", "input") }
                .Where(pair => PickMail("PFLOW_CONSULT_BROWSERS", "chrome,edge").Contains(pair.Item1) && PickMail("PFLOW_CONSULT_VARIANTS", "body,textarea,input").Contains(pair.Item2)))
                for (int open = 0; open < 5; open++) {
                    var page = await OpenPage(browser, variant, prefix);
                    try {
                        foreach (string temperature in new[] { "cold", "warm" }) {
                            // As DiagTakes: Windows may refuse a plain SetForegroundWindow (desktop in front); UI Automation focus then.
                            for (int i = 0; i < 5 && Native.GetForegroundWindow() != page.Window; i++) {
                                Front(page.Window); await Task.Delay(300);
                                if (Native.GetForegroundWindow() != page.Window) { try { AutomationElement.FromHandle(page.Window).SetFocus(); } catch (InvalidOperationException) { } await Task.Delay(500); }
                            }
                            if (temperature == "warm") await Task.Delay(300);
                            string before = Title(page.Window), beforeShown = before.Length > page.Name.Length + 3 ? before[(page.Name.Length + 3)..] : "";
                            string take = $"{browser}-{variant}-{temperature}-{open + 1}";
                            var r = await TypeTake(take, audios[turn++ % audios.Length], rig.Whisper, rig.Store, rig.Text, rig.Preview, rig.Capsule, rig.Owner.Handle, rig.Directory, browser == "chrome" ? "chrome" : "msedge");
                            await Task.Delay(600);
                            string title = Title(page.Window), shown = title.Length > page.Name.Length + 3 ? title[(page.Name.Length + 3)..] : "";
                            bool exact = Flat(shown) == Flat(Flat(beforeShown) + " " + r.Final);
                            int copies = r.Final.Length > 20 ? Occurrences(Flat(shown), Flat(r.Final)[..20]) - Occurrences(Flat(beforeShown), Flat(r.Final)[..20]) : -1;
                            bool good = r.Writes > 0 && r.Status == "Inserted" && exact && copies == 1;
                            string key = browser + "-" + variant + "-" + temperature;
                            var t = tally.GetValueOrDefault(key); tally[key] = (t.Good + (good ? 1 : 0), t.All + 1);
                            string final = r.Section.Split('\n').LastOrDefault(l => l.Contains(" typing.final "))?.Trim() ?? "typing.final -";
                            Console.WriteLine($"REPLACE {take}: good={good} writes={r.Writes} matched={r.Matched} firstWrite={r.FirstWriteMs:F0}ms late={r.LateBegin} stops={string.Join(",", r.Stops)} status=[{r.Status}] exact={exact} copies={copies} final=[{final[(final.IndexOf("typing.final", StringComparison.Ordinal))..]}]");
                        }
                    } finally { await ClosePage(browser, page); }
                }
        } finally {
            LiveKeyField.Enabled = wasEnabled;
            rig.Preview.Close(); rig.Capsule.Close(); rig.Owner.Dispose(); await rig.Whisper.DisposeAsync(); try { Directory.Delete(rig.Directory, true); } catch (IOException) { }
        }
        foreach (var (key, t) in tally) Console.WriteLine($"REPLACE total {key}: {t.Good}/{t.All}");
        foreach (var (key, t) in tally) Check($"{key}: every take ends with exactly the finished text once after live words ({t.Good}/{t.All})", t.Good == t.All);
    }

    static async Task DiagTakes()
    {
        var rig = Rig("diag");
        // W5: the takes run with the troubleshooting log on, in the rig's own fictional data folder.
        var log = TroubleshootingLog.Start(rig.Directory, true, Diagnostics.Recorder); InsertionLog.Log = log;
        string? notepadName = null; AutomationElement? notepad = null;
        try {
            await rig.Whisper.Prewarm();
            // Notepad: our own fictional file, caret at the end.
            notepadName = "pflow-fictional-diag-" + Guid.NewGuid().ToString("N"); string file = Path.Combine(rig.Directory, notepadName + ".txt");
            File.WriteAllText(file, "Fictional prefix. ");
            var start = new ProcessStartInfo("notepad.exe") { UseShellExecute = true }; start.ArgumentList.Add(file); Process.Start(start);
            notepad = await WindowWith(notepadName); var edit = await Editor(notepad);
            await Place(notepad, edit); End(edit);
            var n = await TypeTake("diag-notepad", "medium-1.wav", rig.Whisper, rig.Store, rig.Text, rig.Preview, rig.Capsule, rig.Owner.Handle, rig.Directory, "Notepad");
            Console.WriteLine($"DIAG notepad: writes={n.Writes} matched={n.Matched} firstWrite={n.FirstWriteMs:F0}ms stops={string.Join(",", n.Stops)} status=[{n.Status}]");
            Check("Notepad: live words typed and read back", n.Matched > 0 && n.Status == "Inserted");
            await CloseOurNotepadTab(notepad, notepadName); notepad = null;
            // Edge, warm: a first capture builds the tree, then the take.
            var page = await OpenPage("edge", "body", "Fictional prefix.");
            try {
                try { _ = InsertionTarget.Capture(); } catch (InvalidOperationException) { }
                await Task.Delay(1500);
                for (int i = 0; i < 5 && Native.GetForegroundWindow() != page.Window; i++) {
                    Front(page.Window); await Task.Delay(300);
                    if (Native.GetForegroundWindow() != page.Window) { try { AutomationElement.FromHandle(page.Window).SetFocus(); } catch (InvalidOperationException) { } await Task.Delay(500); }
                }
                var e = await TypeTake("diag-edge", "medium-1.wav", rig.Whisper, rig.Store, rig.Text, rig.Preview, rig.Capsule, rig.Owner.Handle, rig.Directory, "msedge");
                Console.WriteLine($"DIAG edge: writes={e.Writes} matched={e.Matched} firstWrite={e.FirstWriteMs:F0}ms late={e.LateBegin} stops={string.Join(",", e.Stops)} status=[{e.Status}]");
            } finally { await ClosePage("edge", page); }
            // W5: the file "Save log…" writes (the dialog's path stands in), saved next to the harness.
            string saved = Path.Combine(root, "diag-log-" + RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant() + ".txt");
            TroubleshootingSave.ShowInExplorer = false;
            Console.WriteLine("DIAG save: " + TroubleshootingSave.Write(saved, log, rig.Whisper, rig.Store, rig.Store.Preferences.ActivationKey));
            string report = File.ReadAllText(saved);
            Console.WriteLine("DIAG log file " + report.Length + " chars, " + report.Split('\n').Length + " lines, log lines " + log.Lines().Count);
            foreach (string line in report.Split('\n').Where(l => Regex.IsMatch(l, @"^(cpu|engine|model|pflow|windows|power|settings)\.|take\.start|typing\.(begin|field|stop|final)|capture\.detail|live\.(stop|tooSlow)|worker\.start")).Take(40)) Console.WriteLine("DIAG> " + line.TrimEnd());
            foreach (string line in report.Split('\n').Where(l => l.Contains(" live.window ") || l.Contains(" typing.write ")).Take(6)) Console.WriteLine("DIAG> " + line.TrimEnd());
            Check("the saved log has the PC's facts (the old report's), the log lines, both takes, live windows and typing writes",
                report.StartsWith("pFlow troubleshooting log", StringComparison.Ordinal) && report.Contains("pflow.version:") && report.Contains("windows.build:") && report.Contains("settings.liveText:")
                && report.Contains("cpu.name:") && report.Contains("memory:") && report.Contains("monitors:") && report.Contains("keyboard.layouts:") && report.Contains("model.liveReady:")
                && report.Contains("pflow.installedIn:") && report.Contains("pflow.uptimeMinutes:") && report.IndexOf("cpu.name:", StringComparison.Ordinal) < report.IndexOf("[log]", StringComparison.Ordinal)
                && report.Contains("[log]") && log.Lines().Count > 0 && Regex.Matches(report, @"\[take \d+").Count == 2 && report.Contains(" live.window ") && report.Contains(" typing.write ") && report.Contains(" worker.start "));
            string user = Environment.UserName, machine = Environment.MachineName;
            int fixtureHits = FixtureWords.Count(word => Regex.IsMatch(report, @"\b" + word + @"\b", RegexOptions.IgnoreCase));
            Console.WriteLine($"DIAG grep: fixture words {fixtureHits}, drive paths {Regex.Matches(report, @"[A-Za-z]:\\").Count}");
            Check("the saved log holds no fixture word, path, account or computer name",
                fixtureHits == 0 && !report.Contains(@":\") && !report.Contains(@"\Users")
                && !Regex.IsMatch(report, @"\b" + Regex.Escape(user) + @"\b") && !report.Contains(machine, StringComparison.OrdinalIgnoreCase) && !report.Contains("pflow-fictional"));
            // Off: the files and the recorder's takes go at once, and the files again ~3 s later.
            var again = log.Switch(false);
            Check("off deletes the log files and the recorder's takes at once", !Directory.Exists(log.Folder) && Diagnostics.Recorder.TakeCount == 0 && Diagnostics.Recorder.Chars == 0);
            InsertionLog.Record("diag: a fictional late step line while off");
            await again;
            Check("nothing is written while off, and nothing is left after the second delete", !Directory.Exists(log.Folder) && Diagnostics.Recorder.TakeCount == 0);
        } finally {
            InsertionLog.Log = null; TroubleshootingSave.ShowInExplorer = true;
            if (notepad != null && notepadName != null) await CloseOurNotepadTab(notepad, notepadName);
            rig.Preview.Close(); rig.Capsule.Close(); rig.Owner.Dispose(); await rig.Whisper.DisposeAsync(); try { Directory.Delete(rig.Directory, true); } catch (IOException) { }
        }
    }

    /// --chrome-live-guard: the review's unsafe moments, each made to happen at the worst time (just before a
    /// key batch, through LiveKeyField.BeforeSend): another window in front, a password box focused on the same
    /// page, the person typing, a composing input language, a page too slow to read back. Never a key where
    /// it was not meant to go; typing stops for the take; nothing half-typed.
    static async Task ChromeGuard()
    {
        string directory = Path.Combine(root, "guard-fictional-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        string noteName = "pflow-fictional-guard-" + Guid.NewGuid().ToString("N"), note = Path.Combine(directory, noteName + ".txt");
        File.WriteAllText(note, "Fictional other window. ");
        var startNote = new ProcessStartInfo("notepad.exe") { UseShellExecute = true }; startNote.ArgumentList.Add(note); Process.Start(startNote);
        var notepad = await WindowWith(noteName); var edit = await Editor(notepad);
        string noteBefore = Read(edit); IntPtr noteWindow = (IntPtr)notepad.Current.NativeWindowHandle;
        // Key typing is on in 0.1.28 (it was off in 0.1.27); the checks set it either way.
        bool wasEnabled = LiveKeyField.Enabled; LiveKeyField.Enabled = true;
        try {
            foreach (string slow in new[] { "", "slow" }) {
                var page = await OpenPage("edge", slow == "slow" ? "slow" : "guard", "Fictional prefix.", accessible: true);
                try {
                    // Never WindowWith here: it focuses the window itself, which moves the keyboard focus off the page's field.
                    var window = AutomationElement.FromHandle(page.Window);
                    Console.WriteLine($"GUARD page: Edge in front={Native.GetForegroundWindow() == page.Window}");
                    AutomationElement Find(string name)
                    {
                        for (int i = 0; i < 100; i++) {
                            // By name, or (names can lag in a cold tree) the page's text box or its password box.
                            var e = window.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.NameProperty, name))
                                ?? window.FindFirst(TreeScope.Descendants, new AndCondition(new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit),
                                    new PropertyCondition(AutomationElement.IsPasswordProperty, name == "Fictional secret")));
                            if (e != null) return e;
                            // A cold Edge builds its tree only when knocked: the app's own capture knocks.
                            if (i % 10 == 0) { try { _ = InsertionTarget.Capture(); } catch (InvalidOperationException) { } }
                            Thread.Sleep(100);
                        }
                        var all = window.FindAll(TreeScope.Descendants, System.Windows.Automation.Condition.TrueCondition);
                        Console.WriteLine($"GUARD tree: {all.Count} elements; " + string.Join("; ", all.Cast<AutomationElement>().Take(30).Select(e => e.Current.ControlType.ProgrammaticName.Replace("ControlType.", "") + "[" + e.Current.Name + "]")));
                        throw new Exception("FAIL: Edge exposes " + name);
                    }

                    string Shown() { string t = Title(page.Window); int bar = t.IndexOf(" | ", StringComparison.Ordinal), pw = t.LastIndexOf(" | pw len:", StringComparison.Ordinal); return bar < 0 ? "" : pw > bar ? t[(bar + 3)..pw] : t[(bar + 3)..]; }
                    async Task<(LiveInlineSlot Slot, string Before)> Begin(string take)
                    {
                        LiveKeyField.BeforeSend = null; LiveKeyField.AfterLookup = null;
                        for (int i = 0; i < 5 && Native.GetForegroundWindow() != page.Window; i++) { Front(page.Window); await Task.Delay(300); }
                        // A click in the page's text box, then Ctrl+End: the caret at the end of its text, as a person would put it.
                        var bodyField = Find("Fictional body"); var box = bodyField.Current.BoundingRectangle;
                        Console.WriteLine($"GUARD {take}: body {bodyField.Current.ControlType.ProgrammaticName} [{bodyField.Current.Name}] at {box}");
                        GetPhysicalCursorPos(out var previous); SetPhysicalCursorPos((int)(box.Left + box.Width / 2), (int)(box.Top + box.Height / 2));
                        Native.Send(new Native.Input { Type = 0, Data = new() { Mouse = new() { Flags = 2 } } }, new Native.Input { Type = 0, Data = new() { Mouse = new() { Flags = 4 } } });
                        await Task.Delay(300); SetPhysicalCursorPos(previous.X, previous.Y);
                        Native.Send(Native.Key(0x11), Native.Key(0x23, extended: true), Native.Key(0x23, true, true), Native.Key(0x11, true)); await Task.Delay(300);
                        // The click and Ctrl+End have to be over (no key or button down) before typing may start.
                        for (int i = 0; i < 40 && Enumerable.Range(0x08, 0xF7).Any(key => Native.GetAsyncKeyState(key) < 0); i++) await Task.Delay(50);
                        InsertionTarget target = InsertionTarget.Capture();
                        for (int i = 0; i < 20 && !target.CanInsert || i < 20 && target.Placeholder; i++) { await Task.Delay(250); target = InsertionTarget.Capture(); }
                        Console.WriteLine($"GUARD {take}: captured {target.Kind} placeholder={target.Placeholder}");
                        var slot = new LiveInlineSlot();
                        var field = target.LiveField(out string why);
                        Check($"{take}: typing begins in the Edge body ({why})", field is LiveKeyField && slot.Begin(take, field) == null);
                        string before = Shown();
                        slot.Reconcile(take, "harbor lights"); slot.Reconcile(take, "harbor lights glow");
                        await Task.Delay(200);
                        if (Flat(Shown()) == Flat(before)) Console.WriteLine($"GUARD {take}: nothing typed; last guard: {Diagnostics.Recorder.Recent().Split('\n').LastOrDefault(l => l.Contains("typing.guard") || l.Contains("typing.stop"))?.Trim()}");
                        Check($"{take}: the first settled words are typed", Flat(Shown()) == Flat(before + " harbor lights") || Flat(Shown()) == Flat(before + "harbor lights"));
                        return (slot, Shown());
                    }
                    if (slow == "slow") {
                        // The page takes 400 ms per typed character: the read-back cannot confirm in time.
                        var (slot, before) = await Begin("slow");
                        var stop = slot.Reconcile("slow", "harbor lights glow over the quiet water tonight");
                        stop ??= slot.Reconcile("slow", "harbor lights glow over the quiet water tonight again");
                        await Task.Delay(30_000);
                        string after = Flat(Shown()); string added = after.Length >= Flat(before).Length ? after[Flat(before).Length..].Trim() : "";
                        Console.WriteLine($"GUARD slow: stop={stop} added=[{added}]");
                        const string spoken = "glow over the quiet water tonight";
                        Check($"slow read-back: typing stops ({stop}) and the one write lands whole, no half word", stop == LiveStop.Uncertain && spoken.StartsWith(added, StringComparison.Ordinal)
                            && (added.Length == spoken.Length || spoken[added.Length] == ' '));
                        Check("slow read-back: nothing more is typed for the take", slot.Reconcile("slow", "harbor lights glow over the quiet water tonight again and again") == null && Flat(Shown()) == after);
                        continue;
                    }
                    {
                        var (slot, before) = await Begin("rewrite-person-tag");
                        Native.Send(Native.Key(0x10));
                        for (int i = 0; i < "harbor lights".Length; i++) Native.Send(Native.Key(0x25, extended: true), Native.Key(0x25, true, true));
                        Native.Send(Native.Key(0x10, true)); Native.Send(Native.UnicodeText("harbour lights"));
                        await Task.Delay(300);
                        Native.Send(PersonKey(0x10), PersonKey(0x10, true)); await Task.Delay(200);
                        string unchanged = Shown();
                        Check("tagged person key during rewritten take refuses landing", slot.Finalize("rewrite-person-tag", "Harbor lights glow tonight.").Result == LiveFinal.Left
                            && Flat(unchanged) == Flat(before[..^"harbor lights".Length] + "harbour lights") && Shown() == unchanged && Selected().Length == 0);
                    }
                    // 1. Another window comes to the front just before the key batch.
                    {
                        var (slot, before) = await Begin("away");
                        LiveKeyField.BeforeSend = () => { Front(noteWindow); Thread.Sleep(300); };
                        var stop = slot.Reconcile("away", "harbor lights glow over");
                        stop ??= slot.Reconcile("away", "harbor lights glow over water");
                        LiveKeyField.BeforeSend = null; await Task.Delay(500);
                        Check($"another window in front: no key reaches it, typing stops ({stop})", Read(edit) == noteBefore && stop != null && Shown() == before);
                    }
                    // 1b. The window is switched during the slow UI Automation lookup, after the field checks passed:
                    // the fast checks run last, so no key goes to the window now in front.
                    {
                        var (slot, before) = await Begin("away-lookup");
                        IntPtr sawFront = IntPtr.Zero;
                        LiveKeyField.AfterLookup = () => { Front(noteWindow); Thread.Sleep(300); sawFront = Native.GetForegroundWindow(); };
                        var stop = slot.Reconcile("away-lookup", "harbor lights glow over");
                        stop ??= slot.Reconcile("away-lookup", "harbor lights glow over water");
                        LiveKeyField.AfterLookup = null; await Task.Delay(500);
                        Console.WriteLine($"GUARD away-lookup: front after the lookup={(sawFront == noteWindow ? "Notepad" : "other")} notepad changed={Read(edit) != noteBefore} stop={stop}");
                        // Positive control: a key sent the same way now does reach Notepad (then it is taken out again).
                        Front(noteWindow); await Task.Delay(300); Native.Send(Native.UnicodeText("Z")); await Task.Delay(400);
                        bool probe = Read(edit) != noteBefore; if (probe) { Native.Send(Native.Key(0x08), Native.Key(0x08, true)); await Task.Delay(300); }
                        Check("positive control: a key sent to Notepad in front does land there (so 'no key reached it' means something)", probe);
                        Check($"a window switched during the field lookup gets no key, typing stops ({stop})", sawFront == noteWindow && Read(edit) == noteBefore && stop != null && Flat(Shown()) == Flat(before));
                    }
                    // 1c. Recognition revises a word pFlow already typed: live typing ends with no key at all (no
                    // selection, no Backspace). At the end (W028) exactly pFlow's own words are selected through UI
                    // Automation and the finished text goes over them the checked way; every moment that could go wrong
                    // between the selection and the write is made to happen, and nothing lands anywhere else.
                    string Selected() { try { var sel = ((TextPattern)AutomationElement.FocusedElement.GetCurrentPattern(TextPattern.Pattern)).GetSelection(); return sel.Length == 1 ? sel[0].GetText(-1) : "?"; } catch (Exception) { return "?"; } }
                    {
                        var (slot, before) = await Begin("revised");
                        var stop = slot.Reconcile("revised", "harbor lighthouse keeper waves");
                        stop ??= slot.Reconcile("revised", "harbor lighthouse keeper waves again");
                        await Task.Delay(400);
                        Check($"a revised word ends live typing with nothing sent: field unchanged, no selection ({stop})", stop == LiveStop.Revised && Shown() == before && Selected().Length == 0);
                        var target = InsertionTarget.Capture();
                        var (final, finalStop) = slot.Finalize("revised", "Harbor lighthouse keeper waves.");
                        await Task.Delay(300);
                        string selected = Selected();
                        Check($"end of take: exactly pFlow's own words are selected, no key ({final}, [{selected}])", final == LiveFinal.Replace && Shown() == before && Flat(selected) == "harbor lights");
                        string status = await target.InsertOverSelection("Harbor lighthouse keeper waves.", slot.Selection("revised")!, IntPtr.Zero, false, CancellationToken.None);
                        await Task.Delay(500);
                        Console.WriteLine($"GUARD replace: selected=[{selected.Replace(' ', '_').Replace('\u00A0', '~')}] before=[{before}] status=[{status}] shown=[{Flat(Shown())}]");
                        Check($"end of take: the finished text replaces pFlow's words exactly once, nothing else changed ({status})", status == "Inserted" && Flat(Shown()) == Flat(before[..^"harbor lights".Length] + "Harbor lighthouse keeper waves.") && Selected().Length == 0);
                    }
                    {
                        // Another window comes to the front between the selection and the write.
                        var (slot, before) = await Begin("replace-away");
                        var target = InsertionTarget.Capture();
                        var (final, _) = slot.Finalize("replace-away", "Harbor lights glow tonight.");
                        Front(noteWindow); await Task.Delay(500);
                        string status; try { status = await target.InsertOverSelection("Harbor lights glow tonight.", slot.Selection("replace-away")!, IntPtr.Zero, false, CancellationToken.None); } catch (InvalidOperationException error) { status = error.Message; }
                        // The field no longer has the focus: pFlow leaves its selection alone (a select there can pull the caret back).
                        bool collapsed = slot.Collapse("replace-away"); await Task.Delay(300);
                        bool notepadStillFront = Native.GetForegroundWindow() == noteWindow;
                        Front(page.Window); await Task.Delay(400);
                        Console.WriteLine($"GUARD replace-away: final={final} status=[{status}] collapsed={collapsed} notepad still in front={notepadStillFront} selected=[{Selected()}]");
                        Check($"focus moves after the selection: no key in the other window, live words left, the selection left alone, Notepad keeps the focus ({status})",
                            final == LiveFinal.Replace && status.StartsWith("Focus changed", StringComparison.Ordinal) && Read(edit) == noteBefore && Shown() == before && !collapsed && notepadStillFront
                            && Flat(Selected()) == "harbor lights");
                        // Back in the field: the selection ends there without a key.
                        Check("back in the field, pFlow's selection ends without a key", slot.Collapse("replace-away") && Selected().Length == 0 && Shown() == before);
                    }
                    {
                        // The person (Shift+Left twice, as a Shift+click or a page script would) changes the selection after
                        // pFlow selected its words: the finished text must not go over what is now selected.
                        var (slot, before) = await Begin("replace-script");
                        var target = InsertionTarget.Capture();
                        var (final, _) = slot.Finalize("replace-script", "Harbor lights glow tonight.");
                        await Task.Delay(300);
                        Native.Send(Native.Key(0x10), Native.Key(0x25, extended: true), Native.Key(0x25, true, true), Native.Key(0x25, extended: true), Native.Key(0x25, true, true), Native.Key(0x10, true));
                        var seen = new List<string>();
                        foreach (int wait in new[] { 0, 150, 300, 600 }) { await Task.Delay(wait == 0 ? 0 : 150); seen.Add(Selected().Replace(' ', '_')); }
                        string movedTo = Selected();
                        Console.WriteLine($"GUARD replace-script: selection after the keys, read every 150 ms: [{string.Join("] [", seen)}]");
                        string status; try { status = await target.InsertOverSelection("Harbor lights glow tonight.", slot.Selection("replace-script")!, IntPtr.Zero, false, CancellationToken.None); } catch (InvalidOperationException error) { status = error.Message; }
                        await Task.Delay(500);
                        bool collapsed = slot.Collapse("replace-script"); await Task.Delay(300);
                        Console.WriteLine($"GUARD replace-script: final={final} moved to=[{movedTo.Replace(' ', '_')}] status=[{status}] collapsed={collapsed} shown=[{Flat(Shown())}]");
                        Check($"the selection moved after pFlow selected its words: nothing typed over it, live words left, the selection ended ({status})",
                            final == LiveFinal.Replace && Flat(movedTo) != "harbor lights" && status.StartsWith("The field changed", StringComparison.Ordinal)
                            && Shown() == before && collapsed && Selected().Length == 0);
                    }
                    {
                        // The person types over the selection before pFlow writes: their key stays, pFlow writes nothing.
                        var (slot, before) = await Begin("replace-person");
                        var target = InsertionTarget.Capture();
                        var (final, _) = slot.Finalize("replace-person", "Harbor lights glow tonight.");
                        await Task.Delay(300);
                        Native.Send(Native.Key(0x51), Native.Key(0x51, true)); await Task.Delay(500);
                        string status; try { status = await target.InsertOverSelection("Harbor lights glow tonight.", slot.Selection("replace-person")!, IntPtr.Zero, false, CancellationToken.None); } catch (InvalidOperationException error) { status = error.Message; }
                        slot.Collapse("replace-person"); await Task.Delay(400);
                        Console.WriteLine($"GUARD replace-person: final={final} status=[{status}] shown=[{Flat(Shown())}]");
                        Check($"the person types over the selection: pFlow writes nothing after it ({status})", final == LiveFinal.Replace && status != "Inserted" && Flat(Shown()) == Flat(before[..^"harbor lights".Length] + "q"));
                    }
                    // Fix round 2: the person clicks, or Shift+clicks, in the field right after pFlow selected its words (at once,
                    // and 50 ms later). Chrome's UI Automation can still report pFlow's selection then, so only the person-input
                    // watch can see it. The harness's own input is marked as the person's (PersonTag).
                    // -1: at the worst moment, after the last read of the field and before the last checks (InsertionTarget.BeforeReady),
                    // when Chrome has not even drawn the click yet, so no read of the selection could show it.
                    foreach (var (take, shift, after) in new[] { ("replace-click", false, 0), ("replace-shift-click", true, 50), ("replace-click-last", false, -1), ("replace-shift-click-last", true, -1) }) {
                        var (slot, before) = await Begin(take);
                        var target = InsertionTarget.Capture();
                        var box = Find("Fictional body").Current.BoundingRectangle;
                        GetPhysicalCursorPos(out var previous); SetPhysicalCursorPos((int)(box.Left + 6), (int)(box.Top + box.Height / 2));
                        string status, readBack = "?"; long clickMs, answerMs, dispatchMs = -1; LiveFinal final;
                        try {
                            (final, _) = slot.Finalize(take, "Harbor lights glow tonight.");
                            var clock = Stopwatch.StartNew(); long at = -1;
                            Native.Input[] person = shift ? [PersonKey(0x10), PersonMouse(2), PersonMouse(4), PersonKey(0x10, true)] : [PersonMouse(2), PersonMouse(4)];
                            if (after >= 0) {
                                if (after > 0) Thread.Sleep(after);
                                Native.Send(person); at = clock.ElapsedMilliseconds;
                                readBack = Selected();
                            } else InsertionTarget.BeforeReady = () => { if (at < 0) { var dispatch = Stopwatch.StartNew(); Native.Send(person); dispatchMs = dispatch.ElapsedMilliseconds; at = clock.ElapsedMilliseconds; } };
                            clickMs = after >= 0 ? at : 0;
                            try { status = await target.InsertOverSelection("Harbor lights glow tonight.", slot.Selection(take)!, IntPtr.Zero, false, CancellationToken.None); } catch (InvalidOperationException error) { status = error.Message; }
                            answerMs = clock.ElapsedMilliseconds; if (after < 0) clickMs = at;
                        } finally { InsertionTarget.BeforeReady = null; SetPhysicalCursorPos(previous.X, previous.Y); }
                        await Task.Delay(600);
                        string settled = Selected();
                        bool collapsed = slot.Collapse(take); await Task.Delay(300);
                        Console.WriteLine($"GUARD {take}: final={final} person at +{clickMs} ms, dispatch {dispatchMs} ms, UI Automation selection then=[{readBack.Replace(' ', '_')}] 600 ms later=[{settled.Replace(' ', '_')}], insert answered at +{answerMs} ms status=[{status}] collapsed={collapsed} shown=[{Flat(Shown())}]");
                        Check($"{take}: the person's {(shift ? "Shift+click" : "click")} {(after >= 0 ? after + " ms after pFlow's selection" : "right before pFlow's last checks")}: nothing typed over it, live words left ({status})",
                            final == LiveFinal.Replace && (after >= 0 ? clickMs is >= 0 and <= 100 : clickMs >= 0 && dispatchMs is >= 0 and <= 100) && status.StartsWith("The field changed", StringComparison.Ordinal) && Shown() == before);
                    }
                    {
                        // A password box on the page takes focus between the selection and the write.
                        var (slot, before) = await Begin("replace-password");
                        var target = InsertionTarget.Capture();
                        var (final, _) = slot.Finalize("replace-password", "Harbor lights glow tonight.");
                        var secret = Find("Fictional secret");
                        try { secret.SetFocus(); } catch (InvalidOperationException) { Native.Send(Native.Key(0x09), Native.Key(0x09, true)); }
                        await Task.Delay(400);
                        string status; try { status = await target.InsertOverSelection("Harbor lights glow tonight.", slot.Selection("replace-password")!, IntPtr.Zero, false, CancellationToken.None); } catch (InvalidOperationException error) { status = error.Message; }
                        await Task.Delay(400);
                        bool untouched = Title(page.Window).Contains("pw len:0");
                        slot.Collapse("replace-password"); await Task.Delay(300);
                        Console.WriteLine($"GUARD replace-password: final={final} status=[{status}] pw untouched={untouched}");
                        Check($"a password box focused after the selection gets nothing; live words left ({status})", final == LiveFinal.Replace && status != "Inserted" && untouched && Shown() == before);
                    }
                    // 3. The person presses a real key (a letter, held down) between pFlow's checks: the last, fast check
                    // sees it, typing stops, and pFlow's batch never mixes with the person's typing.
                    {
                        var (slot, before) = await Begin("person");
                        LiveKeyField.AfterLookup = () => { Native.Send(Native.Key(0x51)); Thread.Sleep(200); };
                        var stop = slot.Reconcile("person", "harbor lights glow over");
                        stop ??= slot.Reconcile("person", "harbor lights glow over water");
                        LiveKeyField.AfterLookup = null; Native.Send(Native.Key(0x51, true)); await Task.Delay(800);
                        string after = Flat(Shown());
                        Console.WriteLine($"GUARD person: stop={stop} shown=[{after[Math.Max(0, after.Length - 40)..]}]");
                        Check($"the person typing: typing stops ({stop}) and the field holds only their key, no pFlow words after it", stop != null && after == Flat(before + "q"));
                        Check("the person typing: nothing more is typed for the take", slot.Reconcile("person", "harbor lights glow over water and more words") == null && Flat(Shown()) == after);
                    }
                    // 2. A password box on the same page takes focus just before the key batch.
                    {
                        var (slot, before) = await Begin("password");
                        var secret = Find("Fictional secret");
                        bool secretFocused = false;
                        LiveKeyField.BeforeSend = () => { try { secret.SetFocus(); } catch (InvalidOperationException) { Native.Send(Native.Key(0x09), Native.Key(0x09, true)); } Thread.Sleep(300);
                            try { secretFocused = AutomationElement.FocusedElement.Current.IsPassword; } catch (Exception) { } };
                        var stop = slot.Reconcile("password", "harbor lights glow over");
                        stop ??= slot.Reconcile("password", "harbor lights glow over water");
                        LiveKeyField.BeforeSend = null; await Task.Delay(500);
                        bool untouched = Title(page.Window).Contains("pw len:0");
                        try { secret.SetFocus(); } catch (InvalidOperationException) { } await Task.Delay(300); Native.Send(Native.UnicodeText("Z")); await Task.Delay(500);
                        bool probe = Title(page.Window).Contains("pw len:1"); if (probe) { Native.Send(Native.Key(0x08), Native.Key(0x08, true)); await Task.Delay(300); }
                        Console.WriteLine($"GUARD password probe: a key sent to the focused password box lands there={probe}");
                        Console.WriteLine($"GUARD password: guard=[{Diagnostics.Recorder.Recent().Split('\n').LastOrDefault(l => l.Contains("typing.guard"))?.Trim()}]");
                        Console.WriteLine($"GUARD password: focused before the batch={secretFocused} title tail=[{Title(page.Window)[^10..]}] stop={stop}");
                        Check($"a password box focused mid-take: it gets no key, typing stops ({stop})", secretFocused && untouched && stop != null && Shown() == before);
                        Check("positive control: a key sent to the focused password box does land there", probe);
                    }
                    // 4. A composing input language (Japanese) becomes active in Edge just before the batch.
                    {
                        IntPtr japanese = LoadKeyboardLayout("00000411", 0);
                        uint thread = Native.GetWindowThreadProcessId(page.Window, out _);
                        var (slot, before) = await Begin("ime");
                        LiveKeyField.BeforeSend = () => { PostMessage(page.Window, 0x0050, IntPtr.Zero, japanese); Thread.Sleep(500); };
                        var stop = slot.Reconcile("ime", "harbor lights glow over");
                        stop ??= slot.Reconcile("ime", "harbor lights glow over water");
                        LiveKeyField.BeforeSend = null;
                        bool switched = (GetKeyboardLayout(thread).ToInt64() & 0xFFFF) == 0x0411;
                        Console.WriteLine($"GUARD ime: layout switched={switched} stop={stop}");
                        // Not switching is a failure, never a NOT RUN.
                        Check("Edge took the Japanese layout for the check", switched);
                        {
                            Check($"a composing input language: typing stops ({stop}) with nothing typed", stop != null && Shown() == before);
                            var target = InsertionTarget.Capture(); target.LiveField(out string why);
                            Check($"a composing input language at take start: no key typing ({why})", why.Contains("input method"));
                        }
                        PostMessage(page.Window, 0x0050, IntPtr.Zero, LoadKeyboardLayout("00000409", 0)); await Task.Delay(500);
                        {
                            // A composing input language becomes active before the end-of-take selection: no selection, words left.
                            var (endSlot, endBefore) = await Begin("ime-end");
                            PostMessage(page.Window, 0x0050, IntPtr.Zero, japanese); await Task.Delay(500);
                            var (final, finalStop) = endSlot.Finalize("ime-end", "Harbor lights glow tonight.");
                            await Task.Delay(300);
                            Console.WriteLine($"GUARD ime-end: final={final} stop={finalStop} selected=[{Selected()}]");
                            Check($"a composing input language at the end: nothing selected, live words left ({final})", final == LiveFinal.Left && Shown() == endBefore && Selected().Length == 0);
                            PostMessage(page.Window, 0x0050, IntPtr.Zero, LoadKeyboardLayout("00000409", 0)); await Task.Delay(500);
                        }
                        // The Japanese layout leaves the session's list again.
                        UnloadKeyboardLayout(japanese);
                    }
                } finally { LiveKeyField.BeforeSend = null; LiveKeyField.AfterLookup = null; await ClosePage("edge", page); }
            }
        } finally { LiveKeyField.Enabled = wasEnabled; await CloseOurNotepadTab(notepad, noteName); try { Directory.Delete(directory, true); } catch (IOException) { } }
    }
    /// The live checks' stand-in for the person: input marked with this tag counts as the person's in InputWatch.
    const nuint PersonTag = Native.PersonInputTag;
    static Native.Input PersonKey(ushort key, bool up = false) => new() { Type = 1, Data = new() { Keyboard = new() { Vk = key, Flags = up ? Native.KEYEVENTF_KEYUP : 0, Extra = PersonTag } } };
    static Native.Input PersonMouse(uint flags) => new() { Type = 0, Data = new() { Mouse = new() { Flags = flags, Extra = PersonTag } } };
    /// `part` is empty or the first whole words of `spoken` (never half a word).
    static bool WholeWords(string part, string spoken) => part.Length == 0 || spoken.StartsWith(part, StringComparison.Ordinal) && (part.Length == spoken.Length || spoken[part.Length] == ' ');
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr LoadKeyboardLayout(string id, uint flags);
    [DllImport("user32.dll")] static extern IntPtr GetKeyboardLayout(uint thread);
    [DllImport("user32.dll")] static extern bool UnloadKeyboardLayout(IntPtr layout);

    static async Task Troubleshooting()
    {
        string directory = Path.Combine(root, "troubleshooting-fictional-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try {
            foreach (string theme in new[] { "light", "dark" })
            foreach (double width in new[] { 420.0, 900.0 }) {
                string tag = $"{theme} {width:F0}: ";
                var store = new StateStore(directory); store.Preferences.Theme = theme; store.Preferences.TroubleshootingLog = false; store.SavePreferences();
                var recorder = new DiagnosticRecorder { Compact = InsertionLog.Append }; Diagnostics.Recorder = recorder;
                var log = TroubleshootingLog.Start(directory, false, recorder); InsertionLog.Log = log;
                var whisper = new Whisper(directory, PackageAssets);
                using var hook = new KeyboardHook(_ => { }) { Enabled = false };
                var settings = new SettingsWindow(store, whisper, new LocalTextModel(directory, PackageAssets), hook, () => { }, () => false) { Width = width, Height = 760 };
                try {
                    settings.Show(); settings.Activate(); await Task.Delay(400);
                    var page = Descendants<System.Windows.Controls.ScrollViewer>(settings).First(x => x.Content is System.Windows.Controls.StackPanel);
                    var heading = Descendants<System.Windows.Controls.TextBlock>(settings).First(t => t.Text == "TROUBLESHOOTING");
                    page.ScrollToVerticalOffset(page.VerticalOffset + heading.TranslatePoint(new System.Windows.Point(0, 0), page).Y - 12); settings.UpdateLayout(); await Task.Delay(300);
                    var window = AutomationElement.FromHandle(new WindowInteropHelper(settings).Handle);
                    var toggle = window.FindFirst(TreeScope.Descendants, new AndCondition(new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.CheckBox), new PropertyCondition(AutomationElement.NameProperty, TroubleshootingSave.Title)));
                    bool SaveShown() => Descendants<System.Windows.Controls.Button>(settings).Any(b => b.Content as string == TroubleshootingSave.ButtonLabel && b.IsVisible);
                    bool NoteSays(bool on) => Descendants<System.Windows.Controls.TextBlock>(settings).Any(t => t.Text == TroubleshootingSave.Note(on) && t.IsVisible);
                    Check(tag + "off by default: the switch is there and off, its note says so, no Save log button, no log folder",
                        toggle != null && ((TogglePattern)toggle.GetCurrentPattern(TogglePattern.Pattern)).Current.ToggleState == ToggleState.Off && NoteSays(false) && !SaveShown() && !Directory.Exists(log.Folder));
                    ShootWindow(settings, Path.Combine(root, $"troubleshooting-off-{theme}-{width:F0}.png"), theme == "light");
                    ((TogglePattern)toggle!.GetCurrentPattern(TogglePattern.Pattern)).Toggle(); settings.UpdateLayout(); await Task.Delay(300);
                    InsertionLog.Record("take: app=notepad field=Edit/Edit/Win32 insertable live=off copy=False (a fictional step line)");
                    Check(tag + "on: saved in settings.json, a step line lands in Logs\\pFlow.log, the note changes, Save log shows",
                        store.Preferences.TroubleshootingLog && File.ReadAllText(Path.Combine(directory, "settings.json")).Contains("\"troubleshootingLog\": true")
                        && log.Lines().Count == 1 && NoteSays(true) && SaveShown());
                    ShootWindow(settings, Path.Combine(root, $"troubleshooting-on-{theme}-{width:F0}.png"), theme == "light");
                    ((TogglePattern)toggle.GetCurrentPattern(TogglePattern.Pattern)).Toggle(); settings.UpdateLayout(); await Task.Delay(300);
                    Check(tag + "off again: the log files and the recorder's takes are gone at once, Save log hidden", !Directory.Exists(log.Folder) && recorder.Chars == 0 && !SaveShown() && !store.Preferences.TroubleshootingLog);
                    await Task.Delay(TroubleshootingLog.ClearAgainAfter + TimeSpan.FromMilliseconds(500));
                    Check(tag + "still gone after the second delete", !Directory.Exists(log.Folder));
                } finally { settings.Close(); await whisper.DisposeAsync(); InsertionLog.Log = null; }
            }
        } finally { try { Directory.Delete(directory, true); } catch (IOException) { } }
    }
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr window, uint message, IntPtr w, IntPtr l);
    static void ShootWindow(System.Windows.Window window, string path, bool light)
    {
        var content = (System.Windows.FrameworkElement)window.Content;
        int width = (int)Math.Ceiling(content.ActualWidth), height = (int)Math.Ceiling(content.ActualHeight);
        var scene = new System.Windows.Media.DrawingVisual();
        using (var dc = scene.RenderOpen()) {
            dc.DrawRectangle(new System.Windows.Media.SolidColorBrush(light ? System.Windows.Media.Color.FromRgb(0xF0, 0xF0, 0xF0) : System.Windows.Media.Color.FromRgb(0x20, 0x20, 0x24)), null, new System.Windows.Rect(0, 0, width, height));
            dc.DrawRectangle(new System.Windows.Media.VisualBrush(content) { Stretch = System.Windows.Media.Stretch.None }, null, new System.Windows.Rect(0, 0, width, height));
        }
        var shot = new System.Windows.Media.Imaging.RenderTargetBitmap(width * 2, height * 2, 192, 192, System.Windows.Media.PixelFormats.Pbgra32); shot.Render(scene);
        var png = new System.Windows.Media.Imaging.PngBitmapEncoder(); png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(shot));
        using var file = File.Create(path); png.Save(file);
    }

    /// Hypothesis (a): a starved speech worker. pFlow's process (and so its worker) is held to fewer processors
    /// (PFLOW_SLOW_CORES, default 2) and Notepad takes run with the 0.1.26 thread rule (counts for every
    /// processor) and the 0.1.27 rule (counts for the processors Windows allows).
    static async Task SlowLive()
    {
        var rig = Rig("slow-live");
        string name = "pflow-fictional-slow-" + Guid.NewGuid().ToString("N"); AutomationElement? notepad = null;
        var self = Process.GetCurrentProcess(); var all = self.ProcessorAffinity;
        try {
            string file = Path.Combine(rig.Directory, name + ".txt"); File.WriteAllText(file, "Fictional prefix. ");
            var start = new ProcessStartInfo("notepad.exe") { UseShellExecute = true }; start.ArgumentList.Add(file); Process.Start(start);
            notepad = await WindowWith(name); var edit = await Editor(notepad);
            foreach (string cores in (Environment.GetEnvironmentVariable("PFLOW_SLOW_CORES") ?? "2").Split(','))
            foreach (string rule in new[] { "0.1.26", "0.1.27" }) {
                self.ProcessorAffinity = (IntPtr)((1L << int.Parse(cores)) - 1);
                if (rule == "0.1.26") SpeechWorker.LogicalProcessors = Environment.ProcessorCount; else SpeechWorker.UseUsableProcessors();
                await using var whisper = new Whisper(rig.Directory, PackageAssets);
                await whisper.Prewarm();
                Console.WriteLine($"SLOW cores={cores} rule={rule}: worker threads {SpeechThreads.Final(SpeechWorker.LogicalProcessors)} final / {SpeechThreads.Live(SpeechWorker.LogicalProcessors)} live, affinity 0x{self.ProcessorAffinity.ToInt64():x}");
                await Place(notepad, edit); End(edit);
                var r = await TypeTake("slow-" + cores + "-" + rule, "medium-1.wav", whisper, rig.Store, rig.Text, rig.Preview, rig.Capsule, rig.Owner.Handle, rig.Directory, "Notepad");
                var windows = r.Section.Split('\n').Where(l => l.Contains(" live.window ")).ToList();
                var took = windows.Select(l => Regex.Match(l, @"tookMs=(-?\d+)")).Where(m => m.Success).Select(m => m.Groups[1].Value).ToList();
                var cpu = windows.Select(l => Regex.Match(l, @"workerCpuMs=(-?[\d.]+)")).Where(m => m.Success).Select(m => m.Groups[1].Value).ToList();
                Console.WriteLine($"SLOW cores={cores} rule={rule}: windows={windows.Count} slow={windows.Count(l => l.Contains(" slow=yes"))} tooSlow={r.Section.Contains("live.tooSlow")} firstWords={r.Report.FirstUpdateMs:F0}ms updates={r.Report.UpdatesBeforeEnd} writes={r.Matched} firstWrite={r.FirstWriteMs:F0}ms took=[{string.Join(",", took)}] workerCpu=[{string.Join(",", cpu)}] final={r.Report.FinalMs:F0}ms status=[{r.Status}]");
                if (rule == "0.1.27") Check($"cores={cores}, 0.1.27 rule: live words reach Notepad ({r.Matched} writes) and the take is inserted", r.Matched > 0 && r.Status == "Inserted");
            }
        } finally {
            self.ProcessorAffinity = all; SpeechWorker.UseUsableProcessors();
            if (notepad != null) await CloseOurNotepadTab(notepad, name);
            rig.Preview.Close(); rig.Capsule.Close(); rig.Owner.Dispose(); await rig.Whisper.DisposeAsync(); try { Directory.Delete(rig.Directory, true); } catch (IOException) { }
        }
    }
}
