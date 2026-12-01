namespace PFlow.Core;

public static class SpeechListeners
{
    // New installs use Parakeet; saved choices and the Whisper fallback stay available.
    public const string Whisper = "whisper";
    public const string Parakeet = "parakeet";
    public static string Resolve(string? value) => value == Parakeet ? Parakeet : Whisper;
    public static async Task<string> WholeTake(string selected, Func<CancellationToken, Task<string?>>? pieces,
        Func<CancellationToken, Task<string>> recognize, CancellationToken cancel)
    {
        // Live pieces come from Whisper; they cannot stand in for another listener.
        return (pieces == null || selected == Parakeet ? null : await pieces(cancel)) ?? await recognize(cancel);
    }
    public static async Task<string> Finish(bool selected, bool supported,
        Func<Task<string?>> primary, Func<Task<string>> backup, Action<string> fallback, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if (!selected) return await backup();
        if (!supported) { fallback("unsupported language or processor"); return await backup(); }
        try {
            var text = await primary();
            cancel.ThrowIfCancellationRequested();
            if (!string.IsNullOrWhiteSpace(text)) return text;
            fallback("no result");
        } catch (OperationCanceledException) when (cancel.IsCancellationRequested) { throw; }
        catch (Exception error) { cancel.ThrowIfCancellationRequested(); fallback(error.GetType().Name); }
        return await backup();
    }
}

