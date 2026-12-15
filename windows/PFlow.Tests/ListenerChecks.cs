using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using PFlow.Core;

static class ListenerChecks
{
    static void Require(bool ok, string why) { if (!ok) throw new Exception("Listener: " + why); }
    sealed class TooLong(byte[] bytes) : MemoryStream(bytes)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            if (Position != 0) throw new Exception("download kept reading past the cap");
            return base.ReadAsync(buffer, token);
        }
    }
    sealed class Redirect(int hops, bool plain, byte[] bytes) : HttpMessageHandler
    {
        internal int Requests;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Requests++;
            if (Requests > hops) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) });
            var response = new HttpResponseMessage(HttpStatusCode.Redirect);
            response.Headers.Location = new Uri((plain ? "http" : "https") + "://fictional.invalid/" + Requests);
            return Task.FromResult(response);
        }
    }
    sealed class Host(byte[] bytes, string mode) : HttpMessageHandler
    {
        internal int Requests;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            Requests++;
            Require(request.RequestUri!.Scheme == "https" && request.RequestUri.AbsolutePath.Contains("/5359861c739e955e79d9a303bcbc70fb988958b1/"), "pinned route");
            int offset = (int)(request.Headers.Range?.Ranges.Single().From ?? 0);
            Require(offset == (mode is "drop" or "bad-full" ? 0 : 4), "resume offset");
            if (mode == "restart") offset = 0;
            HttpContent content = mode == "extra" ? new StreamContent(new TooLong([..bytes[offset..], 0]))
                : new ByteArrayContent(mode == "drop" ? bytes[..4] : bytes[offset..]);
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
            foreach (int code in new[] { 112, 39, 32, 5, 112 + 65536 })
                Require(ListenerStore.InstallFailure(new IOException("fixture", unchecked((int)0x80070000) + code))
                    == (code is 112 or 39 ? 3 : 2), "disk full classification " + code);
            using (var transport = ListenerStore.Transport())
                Require(!transport.AllowAutoRedirect, "only Fetch can follow redirects");
            foreach (var (hops,plain) in new[] { (5,false), (6,false), (1,true) }) {
                var redirects = new Redirect(hops,plain,bytes);
                var store = new ListenerStore(Path.Combine(root, "hops" + hops),root);
                try {
                    await store.Download(ListenerPack.Small with { Files = [file] },null,default,redirects);
                    Require(hops == 5, "unsafe redirect followed");
                } catch (HttpRequestException e) {
                    Require(hops != 5 && e.Message == "The download stopped. Check your connection and try again." &&
                        redirects.Requests == (plain ? 1 : 6), "redirect refusal");
                }
            }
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
                Require(mode != "extra" || store.Partial(pack) <= file.Bytes, "oversize partial");
                Require(host.Requests == 1 && await store.Valid(pack, store.Folder(pack), default) == (mode is "resume" or "restart"), mode);
            }
            {
                var pack = ListenerPack.Small with { Files = [file] };
                var repair = new ListenerStore(Path.Combine(root,"repair"),root);
                Directory.CreateDirectory(repair.Folder(pack));
                string target = Path.Combine(repair.Folder(pack),file.FileName);
                File.WriteAllBytes(target,new byte[bytes.Length]);
                Require(await repair.Import(pack,default) == null,"bad store trusted by size");
                Directory.CreateDirectory(repair.Folder(pack)+".partial");
                File.WriteAllBytes(Path.Combine(repair.Folder(pack)+".partial",file.FileName),new byte[bytes.Length]);
                var host = new Host(bytes,"bad-full");
                await repair.Download(pack,null,default,host);
                Require(host.Requests == 1 && File.ReadAllBytes(target).SequenceEqual(bytes), "bad full partial reused");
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
            var assets = Environment.GetEnvironmentVariable("PFLOW_TEST_MODELS");
            var checks = RealChecks(root, assets ?? "").ToArray();
            using var report = new StringWriter();
            await RunModels(checks, false, report);
            Require(checks.Length > 0 && report.ToString().TrimEnd() ==
                $"Skipped {checks.Length} real-listener checks (PFLOW_TEST_MODELS is not set).", "skipped check count");
            await RunModels(checks, assets != null, Console.Out);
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
                string redirected = Directory.CreateDirectory(Path.Combine(root, "root-link")).FullName;
                Directory.CreateSymbolicLink(Path.Combine(redirected, "Listeners"), Path.Combine(data, "Listeners"));
                try { new ListenerStore(redirected, models).Present(small); throw new Exception("followed store root"); }
                catch (IOException) { }
                string link = Path.Combine(root, "linked");
                Directory.CreateSymbolicLink(link,data);
                var moved = new ListenerStore(link,link);
                Require(await moved.Valid(small,moved.Folder(small),default) && await moved.Valid(small,link,default), "linked profile");
                Directory.Delete(migration.Folder(small),true);
                Directory.CreateSymbolicLink(migration.Folder(small), data);
                try { await migration.Import(small, default); throw new Exception("followed link"); } catch (IOException) { }
                try { ListenerStore.RemoveForUninstall(data); throw new Exception("uninstall followed link"); } catch (IOException) { }
                Require(File.Exists(Path.Combine(data,file.FileName)), "outside data intact");
            }
            Console.WriteLine("Listener resume, restart, bad range, delete, corrupt, import, language PASS");
        } finally { if (Directory.Exists(root)) Directory.Delete(root,true); }
    }

    static async Task RunModels(Func<Task>[] checks, bool available, TextWriter output)
    {
        if (!available) {
            output.WriteLine($"Skipped {checks.Length} real-listener checks (PFLOW_TEST_MODELS is not set).");
            return;
        }
        foreach (var check in checks) await check();
        output.WriteLine($"Real Base, Small, Parakeet migration, offline reuse and uninstall PASS ({checks.Length})");
    }

    // Enumerating this list counts the checks without reading any model files.
    static IEnumerable<Func<Task>> RealChecks(string root, string assets)
    {
        string scratch = Path.Combine(root, "full"), setup = Path.Combine(root, "base");
        var actual = new ListenerStore(scratch, assets);
        string included = Path.Combine(setup, LiveSpeechModel.FileName);
        yield return async () => {
            Directory.CreateDirectory(setup);
            Require(await actual.PrepareInstall(setup, false) == 1, "missing Base allowed");
        };
        yield return async () => {
            File.Copy(Path.Combine(assets, LiveSpeechModel.FileName), included);
            using (var bad = File.OpenWrite(included)) bad.WriteByte(0);
            Require(await actual.PrepareInstall(setup, false) == 1, "same-size damaged Base allowed");
        };
        yield return async () => {
            File.Copy(Path.Combine(assets, LiveSpeechModel.FileName), included, true);
            Directory.CreateDirectory(scratch);
            File.WriteAllText(Path.Combine(scratch, "Listeners"), "blocked");
            Require(await actual.PrepareInstall(setup, false) == 2, "lost old listeners on write failure");
            File.Delete(Path.Combine(scratch, "Listeners"));
        };
        yield return async () => {
            string unreadable = Path.Combine(scratch, SpeechModels.Small.FileName);
            using (File.Open(unreadable, FileMode.Create, FileAccess.Write, FileShare.None))
                Require(await actual.PrepareInstall(setup, false) == 2 && !actual.Present(ListenerPack.Small), "unreadable old listener must block swap");
            File.Delete(unreadable);
        };
        yield return async () => {
            string writer = Path.Combine(Directory.CreateDirectory(Path.Combine(scratch, "Listeners")).FullName, ".writer");
            using (File.Open(writer, FileMode.Create, FileAccess.Write, FileShare.None))
                Require(await actual.PrepareInstall(setup, false) == 2 && !actual.Present(ListenerPack.Small), "installer bypassed store writer");
        };
        yield return async () => Require(await actual.PrepareInstall(setup, false) == 0 &&
            actual.Present(ListenerPack.Small) && actual.Present(ListenerPack.Parakeet), "upgrade keeps both listeners");
        yield return async () => {
            File.Delete(included);
            File.Copy(Path.Combine(assets, SpeechModels.Small.FileName), Path.Combine(setup, SpeechModels.Small.FileName));
            Require(await actual.PrepareInstall(setup, false) == 1 && await actual.PrepareInstall(setup, true) == 0, "only updates allow Small alone");
        };
        foreach (var pack in new[] { ListenerPack.Base, ListenerPack.Small, ListenerPack.Parakeet }) {
            yield return async () => {
                var path = await actual.Import(pack, default);
                Require(path == actual.Folder(pack) && await actual.Valid(pack, path, default), "packaged files " + pack.Name);
            };
            if (pack != ListenerPack.Base) yield return async () => {
                var offline = new ListenerStore(scratch, Path.Combine(root, "no-package"));
                Require(await offline.Import(pack, default) == actual.Folder(pack), "offline " + pack.Name);
            };
        }
        yield return () => {
            try { actual.DeletePartial(ListenerPack.Base); throw new Exception("deleted Base"); } catch (InvalidOperationException) { }
            return Task.CompletedTask;
        };
        yield return () => {
            ListenerStore.RemoveForUninstall(scratch);
            Require(!Directory.Exists(Path.Combine(scratch, "Listeners")) && actual.Present(ListenerPack.Base), "remove keeps included Base");
            return Task.CompletedTask;
        };
    }
}
