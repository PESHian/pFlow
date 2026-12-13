using System.Text.Json;
using PFlow.Core;

namespace PFlow.Windows;

internal sealed record RecordingSound(string Id, string Name, string Start, string End)
{
    static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "sounds");
    public static readonly RecordingSound[] All = JsonSerializer.Deserialize<RecordingSound[]>(
        File.ReadAllBytes(Path.Combine(Folder, "sounds.json")), StateStore.Json)!;

    public static RecordingSound Resolve(string? id) => All.FirstOrDefault(x => x.Id == id) ?? All[0];

    public static byte[] Wave(string? id, bool start)
    {
        // Existing profiles have no choice saved. Keep their original Windows tones until they pick.
        if (id == null) return Original(start);
        var choice = Resolve(id);
        var wave = File.ReadAllBytes(Path.Combine(Folder, start ? choice.Start : choice.End));
        // Shared cues are mono 16-bit PCM at about 4,915 RMS. Windows cues are about 500 RMS.
        var samples = MemoryMarshal.Cast<byte, short>(wave.AsSpan(44));
        for (int i = 0; i < samples.Length; i++) samples[i] /= 10;
        return wave;
    }

    static byte[] Original(bool start)
    {
        using var memory = new MemoryStream();
        using var writer = new BinaryWriter(memory);
        const int rate = CueSound.Rate, count = CueSound.Count;
        writer.Write("RIFF"u8); writer.Write(36 + count * 2); writer.Write("WAVEfmt "u8);
        writer.Write(16); writer.Write((short)1); writer.Write((short)1); writer.Write(rate); writer.Write(rate * 2);
        writer.Write((short)2); writer.Write((short)16); writer.Write("data"u8); writer.Write(count * 2);
        foreach (short sample in CueSound.Pcm(start)) writer.Write(sample);
        return memory.ToArray();
    }
}

internal sealed class SoundPreview(Preferences preferences, Func<bool> busy, Action<bool> play)
{
    int generation;
    public void Cancel() => generation++;
    public async Task Play()
    {
        int request = ++generation;
        if (!preferences.Sounds || busy()) return;
        play(true);
        await Task.Delay(300);
        if (request == generation && preferences.Sounds && !busy()) play(false);
    }
}
