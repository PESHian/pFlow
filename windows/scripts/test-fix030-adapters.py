"""Run the actual adapter methods with fake OS calls. No Windows runtime claim.
Extract method bodies from this checkout, compile them against Core, then run.
--mutant restores each reviewed behavior in the extracted source, never the tree.
"""
import argparse, re, subprocess
from pathlib import Path
p=argparse.ArgumentParser();p.add_argument('--dotnet',required=True);p.add_argument('--out',required=True)
p.add_argument('--mutant',choices=['placeholder','clipboard-fallback','clipboard-sequence','paste-twice','key-reset','key-lock','key-replay','pieces-on']);a=p.parse_args()
r=Path(__file__).resolve().parents[1];out=Path(a.out);out.mkdir(parents=True,exist_ok=True)
def method(file,signature):
 s=(r/'PFlow.App'/file).read_text();at=s.index(signature);start=s.index('{',at);depth=1;end=start+1
 while depth:
  if s[end]=='{':depth+=1
  if s[end]=='}':depth-=1
  end+=1
 return s[at:end]
put=method('ClipboardLease.cs','public void Put(')
paste=method('InsertionTarget.cs','async Task<string> Paste(')
prepare=method('InsertionTarget.cs','internal static Payload Prepare(')
s=(r/'PFlow.App/InsertionTarget.cs').read_text()
refresh=re.search(r'var latest = Prepare\(current, words, richWords[^;]*;',s)[0]
tail='    void DropHeldBack()'+(r/'PFlow.App/KeyboardHook.cs').read_text().split('    void DropHeldBack()')[1].split('    public void Dispose()')[0]
k='\n'.join(method('KeyboardHook.cs',x) for x in ['internal bool ProcessKey(', 'bool RouteKey(', 'void Post(', 'static long EventTime('])+'\n'+tail
recognizer=(r/'PFlow.App/LiveRecognizer.cs').read_text()
flag=re.search(r'internal static bool RecognizePieces[^\n]*',recognizer)[0]
assignment=re.search(r'this.vocabulary = [^;]+;',recognizer)[0]
if a.mutant=='clipboard-fallback':paste=paste.replace('typeFallback != null','false')
if a.mutant=='placeholder':refresh=refresh.replace(', EmptyEditor','')
if a.mutant=='clipboard-sequence':put=put.replace('if (wrote) InstalledSequence','InstalledSequence')
if a.mutant=='paste-twice':paste=paste.replace('throw new InvalidOperationException("The field changed. Your text is in History.")','lease.Put(latest.Text, latest.Rtf)')
if a.mutant=='key-reset':k=k.replace('if (value != TriggerAction.Cancel && generation != Volatile.Read(ref resetGeneration)) return;','')
if a.mutant=='key-lock':k=k.replace('=> router.Selected.Matches(Normalize(key), key.Scan & 255, (key.Flags & 1) != 0);','{ lock (sync) return router.Selected.Matches(Normalize(key), key.Scan & 255, (key.Flags & 1) != 0); }')
if a.mutant=='key-replay':k=k.replace('lock (sync) consume = RouteKey(key, down, time, out replayKey);','lock (sync) { consume = RouteKey(key, down, time, out replayKey);').replace('        return consume;','        return consume; }',1)
if a.mutant=='pieces-on':flag=flag.replace('= false','= true');assignment='this.vocabulary = vocabulary?.ToArray();'
source='''using PFlow.Core;
using System.Text;
class Program {
 static void Check(string n,bool ok) { if(!ok) throw new Exception("FAIL: "+n); Console.WriteLine("PASS: "+n); }
 static async Task Main() {
  var p = new PasteDriver();
  var payload = p.Refresh(new FieldState(1,1,"field","Message #general",0,0),"Hello there.",new EditorPlaceholder.Start("Message #general"));
  Check("refreshed empty editor has no stray space",payload.Text=="Hello there." && payload.Expected=="Hello there.");
  var lease=new ClipboardLease();lease.Put("Fictional first");uint ours=lease.InstalledSequence;Native.Sequence++;
  try { lease.Put("Fictional second"); } catch(InvalidOperationException) { }
  Check("rejected write cannot adopt a newer copy",lease.InstalledSequence==ours);
  var refreshed=new ClipboardLease();int calls=0;
  try { await p.Run(refreshed,()=> { calls++; return new PasteDriver.Payload(calls==1?"first":"changed",null,""); }); } catch(InvalidOperationException) { }
  Check("changed payload never triggers second clipboard write",refreshed.Writes==1 && !refreshed.Pasted);
  var stable=new ClipboardLease();await p.Run(stable,()=>new("fresh",null,""));
  Check("stable paste writes once and dispatches",stable.Writes==1 && stable.Pasted);
  var changed=new ClipboardLease();Native.Sequence++;uint newer=Native.Sequence;
  await p.Run(changed,()=>new("fresh",null,""));
  Check("clipboard changed before Put types once without pasting or overwriting newer copy",p.Typed && !changed.Pasted && Native.Sequence==newer);
  var hook=new Hook();hook.ProcessKey(new Native.HookKey{Vk=0x78},true,1000);hook.Reset();Application.Current.Dispatcher.Drain();
  Check("queued start before reset never starts microphone",hook.Actions.Count==0);
  hook.ProcessKey(new Native.HookKey{Vk=0x78},false,1100);Application.Current.Dispatcher.Drain();
  hook.ProcessKey(new Native.HookKey{Vk=0x78},true,2000);hook.ProcessKey(new Native.HookKey{Vk=0x78},false,2500);Application.Current.Dispatcher.Drain();
  Check("fresh take has matched start and stop",hook.Actions.SequenceEqual(new[]{TriggerAction.Start,TriggerAction.Stop}));
  bool read=false;Task lookup;
  lock(hook.sync) { lookup=Task.Run(()=>read=hook.IsActivationKey(new Native.HookKey{Vk=0x78})); Check("activation lookup never waits for router lock",lookup.Wait(200)); }
  await lookup;
  var replay=new Hook("rightControl");bool outside=false;replay.replay=_=>outside=!Monitor.IsEntered(replay.sync);
  replay.ProcessKey(new Native.HookKey{Vk=0xA3},true,3000);replay.ProcessKey(new Native.HookKey{Vk=0x43},true,3050);
  Check("shortcut replay runs outside router lock",outside);
  var piece=new PieceMode(new[]{"fictional"});Check("finished recognition defaults to whole recording",!PieceMode.RecognizePieces && !piece.HasPieces);
 }
}
class PieceMode { FLAG readonly string[]? vocabulary; public bool HasPieces=>vocabulary!=null; public PieceMode(IEnumerable<string>? vocabulary) { ASSIGN } }
class PasteDriver {
 public readonly record struct Payload(string Text,string? Rtf,string Expected);
 PREPARE
 public Payload Refresh(FieldState current,string words,EditorPlaceholder.Start? EmptyEditor) { string? richWords=null; REFRESH return latest; }
 public bool Typed;
 public Task<string> Run(ClipboardLease lease,Func<Payload> refresh)=>Paste(lease,"old",null,false,"",()=>Task.FromResult("Inserted"),()=>false,()=>true,default,refresh,_=>{Typed=true;return Task.FromResult("Inserted");});
 void Validate(){} void Ready(bool keys){} void Log(string s){}
 static Action<string,uint>? ClipboardStep; Action<bool>? Landing;
 PASTE
}
class ClipboardLease : IDisposable {
 public int Writes;public bool Pasted;public uint InstalledSequence,SourceSequence=Native.Sequence;public bool Installed;bool Preserve=true;
 static (string,byte[])[] Private=[];
 static IntPtr Allocate(byte[] b)=>new(1);static byte[] CodePageText(string t,uint c)=>[];static void Free(uint f,IntPtr h){}static void Open(){}
 static Func<uint,IntPtr,IntPtr> SetData=Native.SetData;
 PUT
 public void DispatchPaste(){Pasted=true;}public bool Restore()=>true;public void Defer(Func<bool> f){}public void Keep(){}public void Dispose(){}
}
class Hook {
 readonly ActivationRouter router;public readonly object sync=new();long resetGeneration;
 public readonly List<TriggerAction> Actions=[];readonly Action<TriggerAction> action;public Action<Native.Input[]> replay=_=>{};
 readonly Func<uint,bool> held=_=>false;KeyCapture? capture;uint lastDown;long lastControlTime=long.MinValue;
 TriggerAction heldBack;long heldBackAt,heldBackSeen;Timer? heldBackTimer;object? hookDispatcher;
 static Action<uint,long>? KeySeen; public long ActionTime,ActionSeen;public static nuint PersonTag;public event Action<uint,uint>? PhysicalKey;
 public Hook(string id="f9"){router=new(id);action=Actions.Add;}
 void Report(KeyCapture c,ActivationKey? k,string? s){}
 static uint Normalize(Native.HookKey key)=>key.Vk;
 KEYMETHODS
}
class Application {public static Application Current=new();public Dispatcher Dispatcher=new();}
class Dispatcher {readonly Queue<Action> q=new();public void BeginInvoke(Action a)=>q.Enqueue(a);public void Drain(){while(q.TryDequeue(out var a))a();}}
class Timer {public Timer(TimeSpan t,object p,Action<object,object> a,object? d){}public void Start(){}public void Stop(){}}
namespace System.Windows.Threading {class DispatcherPriority {public static object Send=new();}}
static class Native {
 public struct Input {}public struct HookKey {public uint Vk,Scan,Flags,Time;public nuint Extra;}
 public static Input Key(ushort k,bool extended=false)=>new();public static Input ScanKey(ushort k,bool e)=>new();
 public static uint Sequence=1;public static uint GetClipboardSequenceNumber()=>Sequence;
 public static bool EmptyClipboard(){Sequence++;return true;}public static void CloseClipboard(){}
 public static uint RegisterClipboardFormat(string s)=>1;public static uint GetSystemDefaultLCID()=>1;
 public static IntPtr SetData(uint f,IntPtr h){Sequence++;return h;}
}
'''
for key,val in [('FLAG',flag),('ASSIGN',assignment),('PREPARE',prepare),('REFRESH',refresh),('PASTE',paste),('PUT',put),('KEYMETHODS',k)]:source=source.replace(key,val)
# Count Put attempts at its fake Open boundary.
source=source.replace('static void Open(){}','void Open(){Writes++;}')
(out/'Program.cs').write_text(source)
(out/'AdapterChecks.csproj').write_text(f'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable></PropertyGroup><ItemGroup><ProjectReference Include="{r}/PFlow.Core/PFlow.Core.csproj" /></ItemGroup></Project>')
proc=subprocess.run([a.dotnet,'run','--project',str(out/'AdapterChecks.csproj'),'-c','Release'],stdout=subprocess.PIPE,stderr=subprocess.STDOUT,text=True)
print(proc.stdout,end='');raise SystemExit(proc.returncode)
