using PFlow.Core;

internal static class KeyCaptureChecks
{
    public static void Run()
    {
        int passed=0;
        void Check(string label,bool value) { if(!value) throw new Exception("FAIL: "+label);passed++;Console.WriteLine("PASS: "+label); }
        string root=Path.Combine(Path.GetTempPath(),"pflow-learn-fictional-"+Guid.NewGuid().ToString("N"));
        try {
            var store=new StateStore(root);
            foreach(var (vk,scan,extended) in new (uint,uint,bool)[] { (0xA5,0x38,true),(0xA2,0x1D,false),(0xA3,0x1D,true),(0x5D,0x5D,true),(0xB6,0x6B,true),(0xB7,0x21,true),(0xE8,0x65,false),(0xFF,0x7E,false),(0x13,0x45,false),(0x91,0x46,false),(0x70,0x3B,false),(0x87,0x76,false),(0x7C,0x64,false),(0xA4,0x38,false),(0x5C,0x5C,true) }) {
                var capture=new KeyCapture();
                CaptureRoute Event(bool down,long time,bool injected=false)=>capture.Process(vk,scan,extended,down,injected,time);
                Check("learn ignores injected event",Event(true,900,true)==default);
                Check("learn consumes down without selecting",Event(true,1000)==new CaptureRoute(true));
                Check("learn repeat does not complete",Event(true,1100)==new CaptureRoute(true));
                var selected=Event(false,1400).Key;
                Check("learn only selects on release",selected!=null && capture.Drained);
                store.Preferences.ActivationKey=selected!.Id;store.SavePreferences();
                Check("learned identity persists and validates",new StateStore(root).Preferences.ActivationKey==selected.Id);
                var router=new ActivationRouter(selected.Id);
                KeyRoute Route(bool down,long time)=>router.Process(vk,down,false,time,_=>false,scan,extended);
                Check("learned key starts hold",Route(true,2000)==new KeyRoute(TriggerAction.Start,true));
                Check("learned key stops hold",Route(false,2400)==new KeyRoute(TriggerAction.Stop,true));
                Route(true,3000);Route(false,3050);
                Check("learned key double tap starts continuous",Route(true,3100).Action==TriggerAction.Continuous);
                Route(false,3150);Route(true,4000);
                Check("learned key tap stops continuous",Route(false,4050).Action==TriggerAction.Stop);
            }
            foreach(string invalid in new[]{"key:1B:01:0","key:01:00:0","key:100:00:0","key:41:123:0","key:41:01:2","key:GG:00:0","key:10:00:0","key:41:00:0:extra"})
                Check("invalid custom identity uses default",ActivationKeys.Resolve(invalid).Id==ActivationKeys.DefaultId);
            var f13=ActivationKeys.FromEvent(0x7C,0x64);
            Check("physical identity survives keyboard layout change",new ActivationRouter(f13.Id).Process(0xFF,true,false,1000,_=>false,0x64,false).Action==TriggerAction.Start);
            var pause=ActivationKeys.FromEvent(0x13,0x45,false);
            Check("Pause and Num Lock (same scan, extended) stay distinct",new ActivationRouter(pause.Id).Process(0x90,true,false,1000,_=>false,0x45,true)==default);
            foreach(uint heldKey in new uint[]{0xA2,0x0D,0x20}) {
                bool rejected=false;
                try { _=new KeyCapture([heldKey]); } catch(InvalidOperationException error) {rejected=error.Message.StartsWith("Release held keys");}
                Check("held snapshot refuses capture instead of guessing physical key releases",rejected);
                var fresh=new KeyCapture();fresh.Process(0x7C,0x64,false,true,false,1400);
                Check("new selection after opening or held key release learns normally",fresh.Process(0x7C,0x64,false,false,false,1500).Key?.VirtualKey==0x7C);
            }
            var cancel=new KeyCapture();cancel.Process(0x7C,0x64,false,true,false,1000);cancel.Cancel();
            Check("cancel still owns repeats",cancel.Process(0x7C,0x64,false,true,false,1100).Consume);
            Check("cancel preserves other typing",cancel.Process(0x42,0x30,false,true,false,1200)==default);
            Check("cancel drains suppressed up",cancel.Process(0x7C,0x64,false,false,false,1300).Consume && cancel.Drained);
            var escape=new KeyCapture();escape.Process(0x7C,0x64,false,true,false,1000);
            Check("Escape cancels selection",escape.Process(0x1B,1,false,true,false,1100).Issue!=null);
            escape.Process(0x7C,0x64,false,false,false,1200);
            Check("Escape cancellation retains its owned up",escape.Process(0x1B,1,false,false,false,1300).Consume && escape.Drained);
            var chord=new KeyCapture();chord.Process(0xA2,0x1D,false,true,false,1000);
            Check("chords are rejected without saving a partial key",chord.Process(0x43,0x2E,false,true,false,1050).Issue!=null);
            chord.Process(0x43,0x2E,false,false,false,1100);chord.Process(0xA2,0x1D,false,false,false,1200);
            Check("rejected chord drains both ups",chord.Drained);
            var altGr=new KeyCapture();altGr.Process(0xA2,0x1D,false,true,false,1000);var pair=altGr.Process(0xA5,0x38,true,true,false,1000);
            Check("AltGr pair (the layout's Left Ctrl with Right Alt) is refused, even when no layout was found with AltGr",pair.Consume&&pair.Key==null&&pair.Issue==ActivationKeys.Refusal(0xA5,true)&&!altGr.Listening);
            Check("refused AltGr pair learns nothing from its releases",altGr.Process(0xA5,0x38,true,false,false,1100)==new CaptureRoute(true)&&altGr.Process(0xA2,0x1D,false,false,false,1100)==new CaptureRoute(true)&&altGr.Drained);
            var ordinary=new ActivationRouter("rightAlt");
            Check("real modifier before Right Alt preserves shortcut",ordinary.Process(0xA5,true,false,1000,k=>k==0xA2)==default);
        } finally { Directory.Delete(root,true); }
        Console.WriteLine($"{passed} learned-key core checks passed.");
    }
}
