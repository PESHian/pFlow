using System.Net;
using System.Security.Cryptography;
using PFlow.Core;

static class ParakeetDownloadChecks
{
    sealed class Bytes(byte[] data) : HttpMessageHandler
    {
        internal int Requests;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested(); Requests++;
            if (request.RequestUri is not { Host: "huggingface.co", AbsolutePath: var path } || !path.Contains("/ed5d745623472f97cfc2e6c2916ee248798fc5a8/")) throw new Exception("Unpinned model request");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(data) });
        }
    }
    sealed class Fractions : IProgress<double> { internal double Last; public void Report(double value) => Last = value; }
    public static async Task Run()
    {
        string root = Path.Combine(Path.GetTempPath(), "pflow043-model-" + Guid.NewGuid().ToString("N"));
        byte[] good = "fictional model bytes"u8.ToArray();
        var file = new SpeechModel("Fictional pinned model", "fixture.onnx", Convert.ToHexStringLower(SHA256.HashData(good)), good.Length);
        try {
            foreach (string kind in new[] { "good", "hash", "oversize", "short", "cancel", "existing", "incomplete" }) {
                string at = Path.Combine(root, kind), own = Path.Combine(at, ParakeetModel.Folder);
                byte[] data = kind switch { "hash" => good.Select(b => (byte)(b ^ 1)).ToArray(), "oversize" => [..good, 0], "short" => good[..^1], _ => good };
                var handler = new Bytes(data); var progress = new Fractions();
                var download = new ParakeetDownload(at, Path.Combine(at, "no-package"), [file], handler);
                if (kind is "existing" or "incomplete") { Directory.CreateDirectory(own); File.WriteAllBytes(Path.Combine(own, file.FileName), kind == "existing" ? good : [1]); }
                using var cancel = new CancellationTokenSource(); if (kind == "cancel") cancel.Cancel();
                bool failed = false; string? reason = null;
                try { await download.Download(progress, cancel.Token); }
                catch (Exception error) when (error is InvalidDataException or IOException or OperationCanceledException) { failed = true; reason = error.Message; }
                if (kind == "oversize" && reason != "The Parakeet download is larger than expected.") throw new Exception("Oversize stream was not stopped before writing");
                bool works = kind is "good" or "existing";
                if (failed == works) throw new Exception("Wrong model download result: " + kind);
                if (works) { await download.Verify(default); if (progress.Last != 1 || File.ReadAllBytes(Path.Combine(own, file.FileName)).SequenceEqual(good) == false) throw new Exception("Good model was not committed: " + kind); }
                else if (kind == "incomplete") { if (!File.ReadAllBytes(Path.Combine(own, file.FileName)).SequenceEqual(new byte[] { 1 })) throw new Exception("Existing folder replaced"); }
                else if (Directory.Exists(own)) throw new Exception("Invalid model committed: " + kind);
                if (Directory.Exists(at) && Directory.EnumerateDirectories(at, "*.download-*").Any()) throw new Exception("Staging folder leaked: " + kind);
            }
            Console.WriteLine("Parakeet download: pinned route, good/hash/oversize/short/cancel/existing/incomplete and progress PASS");
        } finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}
