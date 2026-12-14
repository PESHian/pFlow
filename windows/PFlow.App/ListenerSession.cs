using System.Net.Http;
using System.Runtime.InteropServices;

namespace PFlow.Windows;

// Owned by the app. Closing Settings only detaches the view.
internal sealed partial class ListenerSession(StateStore store, Whisper initial, Func<bool> busy, Action<Whisper> replace)
{
    readonly ListenerStore files = new(store.DirectoryPath, Path.Combine(AppContext.BaseDirectory, "models"));
    readonly Dictionary<ListenerPack,string> ready = [];
    readonly CancellationTokenSource lifetime = new();
    CancellationTokenSource? download;
    Whisper? preparing;
    internal Whisper Current { get; private set; } = initial;
    internal event Action? Changed;
    internal event Action<long>? Progress;
    internal event Action<string>? Switched;
    internal HashSet<ListenerPack> Damaged { get; } = [];
    internal ListenerPack? Retry { get; private set; }
    internal bool Checking { get; private set; }
    internal bool Offer { get; set; }
    internal bool Deferred { get; private set; }
    internal ListenerPack? Pending { get; private set; }
    internal ListenerPack? Active { get; private set; }
    internal ListenerPack? Downloading => download == null ? null : Pending;
    internal long Received { get; private set; }
    internal string Message { get; private set; } = "";
    internal string Language => store.Preferences.Language;
    internal ListenerPack Recommended => ListenerPack.Recommend(Language, RuntimeInformation.ProcessArchitecture.ToString());
    internal bool Ready(ListenerPack pack) => ready.ContainsKey(pack);
    internal long Partial(ListenerPack pack)
    {
        try { return files.Partial(pack); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 0; }
    }
    internal void Stop() => download?.Cancel();
    internal void End() { lifetime.Cancel(); preparing?.Abort(); }
    internal void Delete(ListenerPack pack)
    {
        if (Pending != null || Checking) return;
        try { files.DeletePartial(pack); Message = ""; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Message = SaveFailure; }
        Changed?.Invoke();
    }
    const string SaveFailure = "pFlow couldn’t save the download. Check that you can save files here and try again.";
    internal async Task Scan()
    {
        if (Checking || Pending != null) return;
        Checking = true; Deferred = false; Damaged.Clear(); Retry = null; Message = ""; Changed?.Invoke();
        try {
            foreach (var pack in new[] { ListenerPack.Base, ListenerPack.Small, ListenerPack.Parakeet }) {
                ready.Remove(pack);
                try {
                    var path = await Task.Run(() => files.Import(pack, lifetime.Token));
                    if (path != null) ready.Add(pack,path);
                    else if (pack.Files.Any(f => File.Exists(Path.Combine(files.Folder(pack), f.FileName)))) Damaged.Add(pack);
                } catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) {
                    Deferred = true;
                    var fallback = await Task.Run(() => files.Legacy(pack, lifetime.Token));
                    if (fallback != null) ready.Add(pack,fallback);
                }
            }
            if (!Ready(ListenerPack.Base) && !Ready(ListenerPack.Small)) {
                Offer = false; Message = "No listener is ready. Run pFlow Setup again."; return;
            }
            await RestoreChoice();
            if (Active == null && (Retry != null || Damaged.Count > 0)) {
                var other = Ready(ListenerPack.Base) && Retry != ListenerPack.Base ? ListenerPack.Base : ListenerPack.Small;
                if (Ready(other) && Retry != other) await Use(other, false);
            }
        } catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        finally { Checking = false; if (!lifetime.IsCancellationRequested) Changed?.Invoke(); }
    }
    async Task<bool> StillValid(ListenerPack pack, CancellationToken token)
    {
        try { return await files.Valid(pack, ready[pack], token); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
    internal async Task RestoreChoice()
    {
        if (Pending != null) return;
        var saved = SpeechListeners.Resolve(store.Preferences.SpeechListener);
        var choice = saved == SpeechListeners.Parakeet && Recommended == ListenerPack.Parakeet && Ready(ListenerPack.Parakeet)
            ? ListenerPack.Parakeet : saved != SpeechListeners.Base && Ready(ListenerPack.Small) ? ListenerPack.Small : ListenerPack.Base;
        if (!Ready(choice)) choice = ListenerPack.Small;
        if (Ready(choice) && choice != Active) await Use(choice, false);
    }
    internal async Task Use(ListenerPack pack, bool requested = true)
    {
        if (Pending != null || (requested && Checking) || lifetime.IsCancellationRequested) return;
        string language = Language;
        if (pack == ListenerPack.Parakeet && Recommended != pack) return;
        Pending = pack; Message = ""; Retry = null; if (requested) Offer = false;
        var token = lifetime.Token;
        try {
            if (!Ready(pack)) {
                if (!requested || pack == ListenerPack.Base) return;
                using var transfer = CancellationTokenSource.CreateLinkedTokenSource(token);
                download = transfer;
                Received = Partial(pack); Changed?.Invoke();
                var progress = new Progress<long>(bytes => {
                    if (download == transfer) { Received = bytes; Progress?.Invoke(bytes); }
                });
                try {
                    await Task.Run(() => files.Download(pack, progress, transfer.Token));
                    token.ThrowIfCancellationRequested();
                    ready[pack] = files.Folder(pack);
                    Damaged.Remove(pack);
                    if (transfer.IsCancellationRequested) return;
                } catch (OperationCanceledException) when (transfer.IsCancellationRequested) { Message = "Download paused."; return; }
                catch (InvalidDataException) { Damaged.Add(pack); Message = "The download was damaged. Download it again."; return; }
                catch (Exception e) when (e is HttpRequestException or OperationCanceledException or EndOfStreamException) {
                    Message = "The download stopped. Check your connection and try again."; return;
                } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
                    Message = (e.HResult & 65535) is 39 or 112 ? "There isn’t enough space. Free up some space and try again." : SaveFailure; return;
                } finally { download = null; }
            }
            if (language != Language) return;
            Message = $"Checking {pack.Name}…"; Changed?.Invoke();
            var next = new Whisper(store.DirectoryPath) {
                SelectedEngine = () => pack.Id,
                BaseOnly = pack == ListenerPack.Base || !Ready(ListenerPack.Small),
                SmallDirectory = ready.GetValueOrDefault(ListenerPack.Small),
                ParakeetDirectory = ready.GetValueOrDefault(ListenerPack.Parakeet)
            };
            preparing = next;
            try { await Task.Run(() => next.LoadChoice(token)); }
            catch (Exception) when (token.IsCancellationRequested) { return; }
            catch (Exception error) {
                if (error is InvalidDataException or FileNotFoundException && !await StillValid(pack, token)) {
                    ready.Remove(pack); Damaged.Add(pack); Message = ""; return;
                }
                Retry = pack;
                Message = Active == null ? "No listener is ready. Run pFlow Setup again." : $"{pack.Name} couldn’t start. You’re still using {Active.Name}.";
                return;
            }
            token.ThrowIfCancellationRequested();
            if (busy()) { Message = $"Finishing your dictation. pFlow will use {pack.Name} next."; Changed?.Invoke(); }
            while (busy()) await Task.Delay(100, token);
            token.ThrowIfCancellationRequested();
            if (Language != language) { Message = ""; return; }
            // No await between the final idle check and the swap on the trigger's dispatcher.
            if (requested) {
                var old = store.Preferences.SpeechListener;
                store.Preferences.SpeechListener = pack.Id;
                try { store.SavePreferences(); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
                    store.Preferences.SpeechListener = old;
                    Message = Active == null ? "No listener is ready. Run pFlow Setup again." : $"pFlow couldn’t save your choice. You’re still using {Active.Name}."; return;
                }
            }
            var previous = Current;
            Current = next; Active = pack; preparing = null; replace(next);
            Message = "";
            if (requested) Switched?.Invoke($"You’re now using {pack.Name}.");
            await previous.DisposeAsync();
        } catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally {
            if (preparing != null) { await preparing.DisposeAsync(); preparing = null; }
            Pending = null; if (!token.IsCancellationRequested) Changed?.Invoke();
        }
    }
}
