// This fixture exercises the production helper's pipe lifetime without allocating a speech model.
namespace SherpaOnnx;
public class OfflineRecognizerConfig {
    public Features FeatConfig = new(); public Model ModelConfig = new();
    public class Features { public int SampleRate; public int FeatureDim; }
    public class Model { public TransducerConfig Transducer = new(); public string Tokens = "", ModelType = "", Provider = ""; public int NumThreads; }
    public class TransducerConfig { public string Encoder = "", Decoder = "", Joiner = ""; }
}
public class OfflineRecognizer : IDisposable {
    public OfflineRecognizer(OfflineRecognizerConfig config) { Thread.Sleep(600); }
    public OfflineStream CreateStream() => new(); public void Decode(OfflineStream stream) { } public void Dispose() { }
}
public class OfflineStream : IDisposable {
    public void AcceptWaveform(int rate, float[] samples) { } public ResultData Result = new(); public void Dispose() { }
    public class ResultData { public string Text = "fictional"; public string[] Tokens = []; public float[] Timestamps = []; }
}
