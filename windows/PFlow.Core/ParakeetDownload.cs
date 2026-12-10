using System.Net.Http;
using System.Security.Cryptography;

namespace PFlow.Core;

/// A downloaded listener is committed as one directory only after all pinned files pass.
public sealed class ParakeetDownload(string root, string packaged)
{
    const string Source = "https://huggingface.co/csukuangfj/sherpa-onnx-nemo-parakeet-tdt-0.6b-v3-int8/resolve/ed5d745623472f97cfc2e6c2916ee248798fc5a8/";
    readonly SemaphoreSlim gate = new(1);
    readonly IReadOnlyList<SpeechModel> files = ParakeetModel.Files;
    readonly HttpMessageHandler? handler;
    internal ParakeetDownload(string root, string packaged, IReadOnlyList<SpeechModel> files, HttpMessageHandler handler) : this(root, packaged)
    { this.files = files; this.handler = handler; }
    string Own => Path.Combine(root, ParakeetModel.Folder);
    bool Present(string directory) => files.All(f => File.Exists(Path.Combine(directory, f.FileName)) && new FileInfo(Path.Combine(directory, f.FileName)).Length == f.Bytes);
    public string DirectoryPath => Present(Own) ? Own : packaged;
    public bool FilesPresent => Present(DirectoryPath);
    public async Task Verify(CancellationToken cancel)
    {
        string directory = DirectoryPath;
        foreach (var file in files) await VerifyFile(Path.Combine(directory, file.FileName), file, cancel);
    }
    static async Task VerifyFile(string path, SpeechModel file, CancellationToken cancel)
    {
        await using var stream = File.OpenRead(path);
        if (stream.Length != file.Bytes || !Convert.ToHexString(await SHA256.HashDataAsync(stream, cancel)).Equals(file.Sha, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The Parakeet model is incomplete or damaged. Whisper is still available.");
    }
    public async Task Download(IProgress<double> progress, CancellationToken cancel)
    {
        await gate.WaitAsync(cancel);
        string staging = Path.Combine(root, ParakeetModel.Folder + ".download-" + Guid.NewGuid().ToString("N"));
        try {
            Directory.CreateDirectory(staging);
            using var http = new HttpClient(handler ?? new SocketsHttpHandler()) { Timeout = TimeSpan.FromHours(2) };
            long total = files.Sum(f => f.Bytes), received = 0;
            foreach (var file in files) {
                using var response = await http.GetAsync(Source + file.FileName, HttpCompletionOption.ResponseHeadersRead, cancel); response.EnsureSuccessStatusCode();
                await using (var input = await response.Content.ReadAsStreamAsync(cancel))
                await using (var output = new FileStream(Path.Combine(staging, file.FileName), FileMode.CreateNew, FileAccess.Write)) {
                    byte[] buffer = new byte[1024 * 1024]; long count = 0; int n;
                    while ((n = await input.ReadAsync(buffer, cancel)) > 0) {
                        if ((count += n) > file.Bytes) throw new InvalidDataException("The Parakeet download is larger than expected.");
                        await output.WriteAsync(buffer.AsMemory(0, n), cancel); received += n; progress.Report((double)received / total);
                    }
                }
                await VerifyFile(Path.Combine(staging, file.FileName), file, cancel);
            }
            cancel.ThrowIfCancellationRequested();
            // Never replace a working model, including one currently leased by a listener.
            if (Present(Own)) { await Verify(cancel); return; }
            if (Directory.Exists(Own)) throw new IOException("An incomplete Parakeet folder is already here. Whisper is still available.");
            Directory.Move(staging, Own);
        } finally { if (Directory.Exists(staging)) Directory.Delete(staging, true); gate.Release(); }
    }
}
