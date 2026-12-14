using System.IO;
using PFlow.Core;
using PFlow.Windows;

internal static partial class Program
{
    static async Task HashRestart030()
    {
        string directory = Path.Combine(root, "hash030-fictional-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        string copy = Path.Combine(directory, SpeechModels.Small.FileName);
        File.Copy(Path.Combine(PackageAssets, "models", SpeechModels.Small.FileName), copy);
        await using var whisper = new Whisper(directory, PackageAssets);
        try {
            int before = SpeechWorker.ModelHashes;
            await whisper.Prewarm(); int first = SpeechWorker.ModelHashes;
            Check("4.5 first start hashes the main model", first > before);
            whisper.EndLiveWorker(); await Task.Delay(150); await whisper.Prewarm();
            Check("4.5 restart reuses verified stamps", SpeechWorker.ModelHashes == first);
            whisper.EndLiveWorker(); await Task.Delay(150);
            // EnsureWorker disposes the old read lease before taking the new stamp.
            await whisper.DisposeAsync();
            File.SetLastWriteTimeUtc(copy, File.GetLastWriteTimeUtc(copy).AddSeconds(2));
            await using var changed = new Whisper(directory, PackageAssets);
            await changed.Prewarm();
            Check("4.5 changed model stamp hashes again", SpeechWorker.ModelHashes == first + 1);
        } finally { await whisper.DisposeAsync(); Directory.Delete(directory, true); }
    }
}
