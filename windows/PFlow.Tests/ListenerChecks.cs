using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using PFlow.Core;

static class ListenerChecks
{
    static void Require(bool ok, string why) { if (!ok) throw new Exception("Listener: " + why); }
    sealed class Host(byte[] bytes, string mode) : HttpMessageHandler
    {
        internal int Requests;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            Requests++;
            Require(request.RequestUri!.Scheme == "https" && request.RequestUri.AbsolutePath.Contains("/5359861c739e955e79d9a303bcbc70fb988958b1/"), "pinned route");
            int offset = (int)(request.Headers.Range?.Ranges.Single().From ?? 0);
            Require(offset == (mode == "drop" ? 0 : 4), "resume offset");
            if (mode == "restart") offset = 0;
            var content = new ByteArrayContent(mode == "drop" ? bytes[..4] : mode == "extra" ? [..bytes[offset..], 0] : bytes[offset..]);
            if (offset > 0) content.Headers.ContentRange = new ContentRangeHeaderValue(mode == "bent" ? 3 : offset, bytes.Length-1, bytes.Length);
            return Task.FromResult(new HttpResponseMessage(offset == 0 ? HttpStatusCode.OK : HttpStatusCode.PartialContent) { Content = content });
        }
    }
    sealed class Stop(CancellationTokenSource cancel) : IProgress<long>
    {
        int reports;
        public void Report(long _) { if (++reports == 2) cancel.Cancel(); }
    }

    internal static async Task Run()
    {
        string root = Path.Combine(Path.GetTempPath(), "listeners-" + Guid.NewGuid());
        byte[] bytes = "fictional audio model"u8.ToArray();
        var file = new SpeechModel("fixture", "fixture.bin", Convert.ToHexString(SHA256.HashData(bytes)), bytes.Length);
        try {
            Require(SpeechListeners.Resolve("base") == "base" && SpeechListeners.Resolve(null) == "whisper", "Base and legacy choice");
            Require(ListenerPack.Recommend("en","X64") == ListenerPack.Parakeet && ListenerPack.Recommend("en","X86") == ListenerPack.Small &&
                ListenerPack.Recommend("zh","Arm64") == ListenerPack.Small, "language and machine");
            foreach (var mode in new[] { "resume", "restart", "bent", "extra", "delete", "corrupt" }) {
                var store = new ListenerStore(Path.Combine(root, mode), root);
                var pack = ListenerPack.Small with { Files = [file] };
                var drop = new Host(bytes,"drop");
                try { await store.Download(pack, null, default, drop); throw new Exception("short accepted"); } catch (EndOfStreamException) { }
                Require(store.Partial(pack) == 4 && !await store.Valid(pack, store.Folder(pack), default), "short stays paused");
                if (mode == "delete") { store.DeletePartial(pack); Require(store.Partial(pack) == 0, "delete partial"); continue; }
                var host = new Host(mode == "corrupt" ? new byte[bytes.Length] : bytes, mode);
                try { await store.Download(pack, null, default, host); Require(mode is "resume" or "restart", "invalid accepted"); }
                catch (InvalidDataException) when (mode is "corrupt" or "bent" or "extra") { }
                Require(host.Requests == 1 && await store.Valid(pack, store.Folder(pack), default) == (mode is "resume" or "restart"), mode);
            }
            using (var token = new CancellationTokenSource()) {
                var pause = new ListenerStore(Path.Combine(root,"pause"), root);
                var pack = ListenerPack.Small with { Files = [file] };
                try { await pause.Download(pack,null,default,new Host(bytes,"drop")); } catch (EndOfStreamException) { }
                try { await pause.Download(pack,new Stop(token),token.Token,new Host(bytes,"resume")); throw new Exception("cancel published"); }
                catch (OperationCanceledException) { }
                Require(!pause.Present(pack) && pause.Partial(pack) > 0, "quit preserves partial only");
                var again = new ListenerStore(Path.Combine(root,"pause"), root);
                await again.Download(pack,null,default,new Host(bytes,"resume"));
                Require(await again.Valid(pack,again.Folder(pack),default), "resume after restart");
            }
            if (Environment.GetEnvironmentVariable("PFLOW_TEST_MODELS") is { } assets) {
                string scratch = Path.Combine(root, "full");
                var actual = new ListenerStore(scratch, assets);
                foreach (var pack in new[] { ListenerPack.Base, ListenerPack.Small, ListenerPack.Parakeet }) {
                    var path = await actual.Import(pack, default);
                    Require(path == actual.Folder(pack) && await actual.Valid(pack,path,default), "packaged files " + pack.Name);
                    var offline = new ListenerStore(scratch, Path.Combine(root,"no-package"));
                    if (pack != ListenerPack.Base) Require(await offline.Import(pack, default) == path, "offline " + pack.Name);
                }
                try { actual.DeletePartial(ListenerPack.Base); throw new Exception("deleted Base"); } catch (InvalidOperationException) { }
                ListenerStore.RemoveForUninstall(scratch);
                Require(!Directory.Exists(Path.Combine(scratch,"Listeners")) && actual.Present(ListenerPack.Base), "remove keeps included Base");
                Console.WriteLine("Real Base, Small, Parakeet migration, offline reuse and uninstall PASS");
            }
            string data = Path.Combine(root, "data"), models = Path.Combine(root, "models");
            Directory.CreateDirectory(data); Directory.CreateDirectory(models);
            var migration = new ListenerStore(data, models);
            var small = ListenerPack.Small with { Files = [file] };
            File.WriteAllBytes(Path.Combine(data,file.FileName), new byte[bytes.Length]);
            File.WriteAllBytes(Path.Combine(models,file.FileName), bytes);
            Require(await migration.Import(small, default) == migration.Folder(small), "bad old personal copy skipped");
            Require(File.ReadAllBytes(Path.Combine(models,file.FileName)).SequenceEqual(bytes), "rollback intact");
            Directory.Delete(models,true);
            Require(await migration.Import(small, default) == migration.Folder(small), "store wins offline");
            File.WriteAllBytes(Path.Combine(data,file.FileName), bytes);
            Directory.Delete(migration.Folder(small),true);
            Require(await migration.Import(small, default) == migration.Folder(small), "personal import");
            if (!OperatingSystem.IsWindows()) {
                Directory.Delete(migration.Folder(small),true);
                Directory.CreateSymbolicLink(migration.Folder(small), data);
                try { await migration.Import(small, default); throw new Exception("followed link"); } catch (IOException) { }
                try { ListenerStore.RemoveForUninstall(data); throw new Exception("uninstall followed link"); } catch (IOException) { }
                Require(File.Exists(Path.Combine(data,file.FileName)), "outside data intact");
            }
            Console.WriteLine("Listener resume, restart, bad range, delete, corrupt, import, language PASS");
        } finally { if (Directory.Exists(root)) Directory.Delete(root,true); }
    }
}
