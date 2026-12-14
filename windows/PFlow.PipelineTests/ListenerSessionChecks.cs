namespace PFlow.Windows;

internal sealed partial class ListenerSession
{
    ListenerSession(StateStore store, string models) : this(store, new Whisper(), () => false, _ => { })
        => files = new ListenerStore(store.DirectoryPath, models);

    static async Task CheckStartup(string root)
    {
        string data = Path.Combine(root, "startup"), models = Path.Combine(root,"models");
        var store = new StateStore(data);
        var session = new ListenerSession(store, models);
        string Sparse(ListenerPack pack, string folder)
        {
            Directory.CreateDirectory(folder);
            string file = Path.Combine(folder, pack.Files[0].FileName);
            using var output = File.Create(file);
            output.SetLength(pack.Files[0].Bytes);
            return file;
        }
        string main = Sparse(ListenerPack.Base, models);
        string small = Sparse(ListenerPack.Small, session.files.Folder(ListenerPack.Small));
        string parakeet = Sparse(ListenerPack.Parakeet, session.files.Folder(ListenerPack.Parakeet));
        // Stand-in worker accepts the candidates. Any separate verifier will hit the exclusive handles.
        using (File.Open(parakeet, FileMode.Open, FileAccess.Read, FileShare.None))
        using (File.Open(main, FileMode.Open, FileAccess.Read, FileShare.None))
        using (File.Open(small, FileMode.Open, FileAccess.Read, FileShare.None)) {
            store.Preferences.SpeechListener = SpeechListeners.Base;
            await session.Scan();
            if (session.Deferred || session.Ready(ListenerPack.Parakeet) || session.Damaged.Contains(ListenerPack.Parakeet))
                throw new Exception("startup inspected unchosen Parakeet");
            if (session.Active != ListenerPack.Base || session.Deferred || session.Ready(ListenerPack.Small))
                throw new Exception("startup inspected an inactive pack or rehashed Base");
            store.Preferences.SpeechListener = SpeechListeners.Whisper;
            await session.Scan();
            if (session.Active != ListenerPack.Small || session.Deferred)
                throw new Exception("startup imported or rehashed stored Small");
        }
        File.Delete(parakeet);
        File.Delete(small);
        Sparse(ListenerPack.Small, data);
        var again = new ListenerSession(store, models) { Active = ListenerPack.Base };
        again.ready.Add(ListenerPack.Base, models);
        await again.Scan(true);
        if (!again.Damaged.Contains(ListenerPack.Small)) throw new Exception("unchecked bad legacy copy");
        using var locked = File.Create(small);
        await again.Scan(true);
        if (again.Deferred) throw new Exception("Settings checked the damaged pack twice");

        if (Environment.GetEnvironmentVariable("PFLOW_TEST_MODELS") is { } assets) {
            // A first update made by the old scripts brings its manifest and all the old weights.
            var old = new StateStore(Path.Combine(root,"carried"));
            old.Preferences.SpeechListener = SpeechListeners.Base;
            var carried = new ListenerSession(old, assets);
            string manifest = Path.Combine(AppContext.BaseDirectory, "package-hashes.json");
            using var marker = new FileStream(manifest, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
            await carried.Scan();
            if (carried.Active != ListenerPack.Base || !carried.files.Present(ListenerPack.Small) ||
                !carried.files.Present(ListenerPack.Parakeet) || carried.Deferred)
                throw new Exception("first old update must preserve inactive listeners without switching");
            // The next start must not hash the stored files or the legacy sources again.
            using var held = File.Open(Path.Combine(carried.files.Folder(ListenerPack.Small), SpeechModels.Small.FileName),
                FileMode.Open, FileAccess.Read, FileShare.None);
            var restart = new ListenerSession(old, assets);
            await restart.Scan();
            if (restart.Deferred || restart.Ready(ListenerPack.Small)) throw new Exception("carried listener reimported");
        }
    }

    internal static async Task CheckChoices(string root)
    {
        string stage = AppIdentity.Release.InstallRoot(root) + ".new-" + Guid.NewGuid().ToString("N");
        int CheckStage(string path) => Program.KeepListeners(AppIdentity.Release, root, path, false);
        // Only a real staging path reaches the missing Base check.
        if (CheckStage(stage) != 1 || CheckStage(Path.Combine(root, Path.GetFileName(stage))) != 2 ||
            CheckStage(stage + "-other") != 2 || CheckStage(AppIdentity.Release.InstallRoot(root)!) != 2)
            throw new Exception("listener import outside staging");
        await CheckStartup(root);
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
