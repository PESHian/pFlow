using System.Text.Json;
using PFlow.Core;

static class Windows043Checks
{
    public static void Run()
    {
        using var stream = typeof(USSpelling).Assembly.GetManifestResourceStream("PFlow.USSpelling")!;
        using var json = JsonDocument.Parse(stream);
        int count = 0;
        foreach (var test in json.RootElement.GetProperty("fixtures").EnumerateArray()) {
            string actual = USSpelling.Finish(test.GetProperty("input").GetString()!, test.GetProperty("language").GetString()!, test.GetProperty("protected").EnumerateArray().Select(x => x.GetString()!));
            if (actual != test.GetProperty("expected").GetString()) throw new Exception("US spelling fixture failed: " + actual);
            count++;
        }
        var env = new Dictionary<string, string?> { ["LLAMA_ARG_MODEL_URL"] = "fictional", ["llama_arg_log_file"] = "fictional", ["HF_TOKEN"] = "fictional", ["HUGGINGFACE_HUB_TOKEN"] = "fictional", ["OTHER_API_KEY"] = "fictional", ["PATH"] = "keep", ["SystemRoot"] = "keep" };
        EngineEnvironment.Offline(env);
        if (env.Count != 4 || env["PATH"] != "keep" || env["HF_HUB_OFFLINE"] != "1" || env["HF_HUB_DISABLE_TELEMETRY"] != "1") throw new Exception("Engine environment was not scrubbed");
        Console.WriteLine($"Windows043: {count} shared spelling fixtures and engine environment PASS");
    }
}
