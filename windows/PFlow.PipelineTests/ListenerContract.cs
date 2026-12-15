using System.Text.Json;
using System.Text.RegularExpressions;

namespace PFlow.Windows;

// The real listener panel builds its rows here, with just the WPF controls replaced.
internal sealed partial class SettingsWindow
{
    readonly ListenerSession listeners;
    readonly StateStore store;
    event EventHandler? Closed, Loaded;
    static bool busy() => false;
    static void Save() { }
    sealed record Rect(int X, int Y, int Width, int Height);
    sealed class ComboBox {
        public bool IsEnabled;
        public object? SelectedValue;
        public event EventHandler? SelectionChanged { add { } remove { } }
    }
    sealed class StackPanel {
        public readonly List<object> Children = [];
        public void BringIntoView(Rect rect) { }
    }
    sealed class ProgressBar { public double Minimum, Maximum, Height, Value; }
    sealed class Label(string text) { public string Text = text; }
    static Label Text(string text) => new(text);
    static Label Muted(string text) => new(text);
    static Label Button(string text, Action action) => new(text);

    internal SettingsWindow(ListenerSession session, StateStore data) { listeners = session; store = data; }
    internal string[] Lines()
    {
        var panel = new StackPanel();
        ListenerList(panel, new(), new() { [listeners.Language] = listeners.Language });
        Loaded?.Invoke(this,EventArgs.Empty);
        Closed?.Invoke(this,EventArgs.Empty);
        return panel.Children.OfType<StackPanel>().Single().Children.OfType<Label>().Select(l => l.Text).ToArray();
    }
}

internal sealed partial class ListenerSession
{
    internal static async Task CheckContract(string root)
    {
        var path = SharedData.PathOf("listeners.json");
        using var json = JsonDocument.Parse(File.ReadAllText(path));
        var table = json.RootElement;
        var packs = new[] { ListenerPack.Base, ListenerPack.Small, ListenerPack.Parakeet }.ToDictionary(p => p.Id);
        static string Get(JsonElement row, string key) => row.GetProperty(key).GetString()!;
        static IEnumerable<string> Ids(JsonElement row, string key) => row.GetProperty(key).EnumerateArray().Select(s => s.GetString()!);
        static void Require(bool ok, string why) { if (!ok) throw new Exception("listener contract: " + why); }
        var rows = table.GetProperty("rows").EnumerateArray().ToDictionary(r => Get(r, "id"));
        Require(packs.Keys.ToHashSet().SetEquals(rows.Keys), "listener list");
        foreach (var (id, pack) in packs) {
            Require(pack.Name == Get(rows[id],"name") && pack.Bytes == rows[id].GetProperty("bytes").GetInt64(), id);
        }
        var data = new StateStore(Path.Combine(root,"list"));
        var prefs = data.Preferences;
        foreach (var row in table.GetProperty("order").EnumerateArray()) {
            prefs.Language = Get(row,"language");
            var session = new ListenerSession(data, root) { Active = ListenerPack.Base, Offer = true };
            session.ready[ListenerPack.Base] = root;
            Require(row.GetProperty("supported").GetBoolean() == (session.Recommended == ListenerPack.Parakeet), "language");
            var lines = new SettingsWindow(session,data).Lines();
            int last = -1;
            Require(packs.Keys.ToHashSet().SetEquals(Ids(row,"rows")), "row list");
            foreach (string id in Ids(row,"rows")) {
                var pack = packs[id];
                int at = Array.IndexOf(lines,$"{pack.Name} · {Math.Round(pack.Bytes/1e6)} MB");
                Require(at > last && lines[at+1] == Get(rows[id],"description"), "order or description "+id);
                last = at;
            }
            Require(lines.Any(l => l.EndsWith("while it downloads.")), "missing download offer");
            session.Offer = true;
            session.ready[session.Recommended] = root;
            lines = new SettingsWindow(session,data).Lines();
            Require(!lines.Any(l => l.EndsWith("while it downloads.")) && lines.Contains("Use "+session.Recommended.Name), "already installed");
        }
        var broken = new ListenerSession(data, root) { Active = ListenerPack.Base };
        broken.ready[ListenerPack.Base] = root;
        broken.Current.BaseDamaged = true;
        var checkedFiles = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        broken.Changed += () => { if (!broken.Checking) checkedFiles.TrySetResult(); };
        broken.Inspect();
        await checkedFiles.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var repair = new SettingsWindow(broken, data).Lines();
        Require(!repair.Contains("In use") && repair.Contains("Run pFlow Setup to add Whisper Base.")
            && repair.Contains("No listener is ready. Run pFlow Setup again."), "damaged Base still listed in use");

        foreach (var row in table.GetProperty("startup").EnumerateArray()) {
            prefs.Language = row.GetProperty("supported").GetBoolean() ? "en" : "zh";
            prefs.SpeechListener = Get(row,"saved");
            var session = new ListenerSession(data,root);
            foreach (var id in Ids(row,"installed")) session.ready[packs[id]] = root;
            await session.RestoreChoice();
            Require(session.Active?.Id == Get(row,"active") && prefs.SpeechListener == Get(row,"saved"), "startup "+row);
        }
        prefs.Language = "en";
        foreach (var row in table.GetProperty("fallback").EnumerateArray()) {
            var selected = prefs.SpeechListener = Get(row,"selected");
            var session = new ListenerSession(data,root);
            session.ready[ListenerPack.Base] = session.ready[ListenerPack.Parakeet] = root;
            if (row.GetProperty("smallReady").GetBoolean()) session.ready[ListenerPack.Small] = root;
            await session.RestoreChoice();
            var calls = new List<string>();
            await SpeechListeners.Finish(session.Current.SelectedEngine() == SpeechListeners.Parakeet, true,
                () => { calls.Add("parakeet"); return Task.FromResult<string?>(null); },
                () => { calls.Add(session.Current.BaseOnly ? "base" : "whisper"); return Task.FromResult("ok"); }, _=>{}, default);
            Require(calls.SequenceEqual(Ids(row,"order")), "fallback "+selected);
        }
        // Include error-only text, even on hosts that can't exercise every OS and disk error.
        var windows = Path.Combine(Path.GetDirectoryName(path)!, "..", "windows");
        string Read(string file) => File.ReadAllText(Path.Combine(windows,file+".cs"));
        string Normalize(string s) => s.Replace("{label}","{language}").Replace("{recommended.Name}","{recommended}")
            .Replace("{pack.Name}","{name}").Replace("{Active.Name}","{active}")
            .Replace("{Math.Round(pack.Bytes / 1e6)}","{size}").Replace("{bytes / 1000000}","{received}");
        var panel = Normalize(Read("PFlow.App/SettingsWindow.Listeners"));
        var actual = Regex.Matches(panel, "\"([^\"\\n]+)\"").Select(m => m.Groups[1].Value.Trim()).ToHashSet();
        var expected = Ids(table,"labels").Concat(rows.Values.Select(r => Get(r,"description"))).ToHashSet();
        Require(actual.SetEquals(expected), "label differences "+string.Join(", ",actual.Except(expected).Concat(expected.Except(actual))));
        var messages = Normalize(Read("PFlow.App/ListenerSession")+Read("PFlow.App/ProgramUpdates"));
        foreach (var line in Ids(table,"messages")) Require(line == ListenerStore.Stopped || messages.Contains("\""+line+"\""), line);
        Console.WriteLine($"listener contract: {rows.Count} rows, {actual.Count} labels PASS");
    }
}
