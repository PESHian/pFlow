namespace PFlow.Windows;

internal sealed partial class ListenerSession
{
    internal static async Task CheckChoices(string root)
    {
        foreach (string scenario in new[] { "switch", "save", "load", "language", "quit", "cancel", "ineligible" }) {
            string dir = Path.Combine(root, "listener-" + scenario);
            var store = new StateStore(dir);
            store.Preferences.SpeechListener = SpeechListeners.Base; store.SavePreferences();
            var first = new Whisper();
            bool busy = true; int swaps = 0, notices = 0;
            var session = new ListenerSession(store, first, () => Volatile.Read(ref busy), _ => swaps++) { Active = ListenerPack.Base };
            session.Switched += _ => notices++;
            session.ready.Add(ListenerPack.Small, dir);
            session.ready.Add(ListenerPack.Base, dir);
            if (scenario == "ineligible") {
                store.Preferences.SpeechListener = SpeechListeners.Parakeet;
                store.Preferences.Language = "ja";
                busy = false;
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
                Volatile.Write(ref busy, false);
            }
            await action.WaitAsync(TimeSpan.FromSeconds(3));
            bool changed = scenario is "switch" or "cancel";
            if (swaps != (changed ? 1 : 0) || notices != swaps || first.Disposed != changed ||
                store.Preferences.SpeechListener != (changed ? SpeechListeners.Whisper : SpeechListeners.Base) ||
                session.Active != (changed ? ListenerPack.Small : ListenerPack.Base) || session.Pending != null)
                throw new Exception("bad listener change " + scenario);
            if (changed && (new StateStore(dir).Preferences.SpeechListener != SpeechListeners.Whisper ||
                session.Current.BaseOnly || session.Current.SmallDirectory != dir || session.Current.SelectedEngine() != SpeechListeners.Whisper))
                throw new Exception("wrong worker or saved choice");
        }
        Console.WriteLine("Listener switch after idle, failed load/save, language, quit and fallback PASS");
    }
}
