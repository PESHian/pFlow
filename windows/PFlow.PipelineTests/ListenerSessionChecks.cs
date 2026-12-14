namespace PFlow.Windows;

internal sealed partial class ListenerSession
{
    internal static async Task CheckChoices(string root)
    {
        string data = Path.Combine(root,"remove");
        var old = new ListenerStore(data,root);
        Directory.CreateDirectory(old.Folder(ListenerPack.Small));
        Directory.CreateDirectory(old.Folder(ListenerPack.Parakeet));
        string stray = Path.Combine(old.Folder(ListenerPack.Small),"stray");
        File.WriteAllText(stray,"");
        File.WriteAllText(Path.Combine(data,"settings.json"),"");
        File.WriteAllText(Path.Combine(data,"history.json"),"");
        var removal = new Removal();
        removal.LiveWordsStayed();
        removal.DeleteData(data);
        removal.Attempt(() => throw new IOException("rollback"));
        if (!File.Exists(stray) || Directory.Exists(old.Folder(ListenerPack.Parakeet)) ||
            File.Exists(Path.Combine(data,"settings.json")) || File.Exists(Path.Combine(data,"history.json")) ||
            removal.Complete || !removal.Message.Contains(Path.Combine(data,"Listeners")) ||
            !removal.Message.Contains("pFlow Live Words") || !removal.Message.Contains("could not be removed completely"))
            throw new Exception("incomplete uninstall must still delete personal data and show all failures");
        foreach (string scenario in new[] { "switch", "save", "load", "language", "quit", "cancel", "ineligible" }) {
            string dir = Path.Combine(root, "listener-" + scenario);
            var store = new StateStore(dir);
            store.Preferences.SpeechListener = SpeechListeners.Base; store.SavePreferences();
            var first = new Whisper();
            using var take = new CancellationTokenSource();
            var gate = new OperationGate(); long owner = gate.Start();
            Whisper? handed = null; bool busy = true; int swaps = 0, notices = 0;
            var session = new ListenerSession(store, first, () => scenario == "cancel" ? gate.Busy : Volatile.Read(ref busy), next => { handed = next; swaps++; }) { Active = ListenerPack.Base };
            session.Switched += _ => notices++;
            session.ready.Add(ListenerPack.Small, dir);
            session.ready.Add(ListenerPack.Base, dir);
            if (scenario == "ineligible") {
                store.Preferences.SpeechListener = SpeechListeners.Parakeet;
                store.Preferences.Language = "ja";
                session.ready.Add(ListenerPack.Parakeet, dir);
                busy = false;
                await session.Use(ListenerPack.Parakeet);
                if (swaps != 0) throw new Exception("Use accepted unsupported Parakeet");
                await session.RestoreChoice();
                if (session.Active != ListenerPack.Small || store.Preferences.SpeechListener != SpeechListeners.Parakeet || notices != 0)
                    throw new Exception("language fallback must keep the saved choice");
                continue;
            }
            Whisper.FailLoad = scenario == "load";
            if (scenario == "save") { Directory.Delete(dir,true); File.WriteAllText(dir,"fixture"); }
            var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            session.Changed += () => { if (session.Message.StartsWith("Finishing")) waiting.TrySetResult(); };
            var action = session.Use(ListenerPack.Small);
            if (!Whisper.FailLoad) {
                await waiting.Task.WaitAsync(TimeSpan.FromSeconds(3));
                await Task.Delay(125);
                if (first.Disposed || swaps != 0 || store.Preferences.SpeechListener != SpeechListeners.Base) throw new Exception("changed inside a take");
                if (scenario == "language") store.Preferences.Language = "zh";
                if (scenario == "quit") session.End();
                if (scenario == "cancel") {
                    take.Cancel();
                    await Task.Delay(125);
                    if (swaps != 0 || !take.IsCancellationRequested) throw new Exception("swapped before cancel cleanup");
                    if (session.Pending != ListenerPack.Small) throw new Exception("canceling a take must keep its pending listener");
                    gate.Complete(owner);
                }
                Volatile.Write(ref busy, false);
            }
            await action.WaitAsync(TimeSpan.FromSeconds(3));
            bool changed = scenario is "switch" or "cancel";
            if (swaps != (changed ? 1 : 0) || notices != swaps || first.Disposed != changed ||
                store.Preferences.SpeechListener != (changed ? SpeechListeners.Whisper : SpeechListeners.Base) ||
                session.Active != (changed ? ListenerPack.Small : ListenerPack.Base) || session.Pending != null)
                throw new Exception("bad listener change " + scenario);
            if (changed && (handed != session.Current || handed == first || new StateStore(dir).Preferences.SpeechListener != SpeechListeners.Whisper ||
                session.Current.BaseOnly || session.Current.SmallDirectory != dir || session.Current.SelectedEngine() != SpeechListeners.Whisper))
                throw new Exception("wrong worker or saved choice");
        }
        Console.WriteLine("Listener switch after idle, failed load/save, language, quit and fallback PASS");
    }
}
