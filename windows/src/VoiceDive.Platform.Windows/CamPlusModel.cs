using System.IO;
using System.Security.Cryptography;
using SherpaOnnx;

namespace VoiceDive.Platform.Windows;

/// <summary>The same iic/speech_campplus_sv_zh-cn_16k-common checkpoint as FluidAudio's v2 conversion.
/// This FP32 ONNX export has corrected segment pooling and per-utterance feature mean normalization.</summary>
public sealed class CamPlusModel : VerifiedModelCache
{
    // https://huggingface.co/FluidInference/campplus-coreml
    // https://github.com/k2-fsa/sherpa-onnx/releases/download/speaker-recongition-models/checksum.txt
    private const string Revision = "7829dca2f727a909e19d85983779c16db91a8f98";
    private const string FileName = "3dspeaker_speech_campplus_sv_zh-cn_16k-common.onnx";
    internal const string Sha256 = "e6af4d4c444f3dab01d991bb9b7d5af98eb979e329f6c8880a19d5553561ed25";

    public static CamPlusModel Cache { get; } = new();
    public string ModelPath => FilePath(0);

    private CamPlusModel() : base("campplus-v2", "CAM++ 中文声纹",
        new Uri($"https://huggingface.co/csukuangfj/speaker-embedding-models/resolve/{Revision}/"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "VoiceDive", "models", "voiceprint"),
        [new AsrFile(FileName, 28_281_139, Sha256)]) { }
}

/// <summary>One shared, verified sherpa runtime. Each inference owns and disposes a fresh stream.</summary>
internal sealed class CamPlusEmbedder : IVoiceEmbedder
{
    private readonly object sync = new();
    private readonly SpeakerEmbeddingExtractor extractor;
    private bool disposed;

    public CamPlusEmbedder()
    {
        var model = CamPlusModel.Cache;
        // Hold a read-only sharing lock from final verification through the native open. A damaged
        // or substituted ONNX graph must not reach the native constructor, even after a prior check.
        using var file = File.Open(model.ModelPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (file.Length != model.DownloadBytes ||
            !Convert.ToHexString(SHA256.HashData(file)).Equals(CamPlusModel.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("声纹模型校验失败。");

        SherpaRuntime.EnsureLoaded();
        extractor = new SpeakerEmbeddingExtractor(new SpeakerEmbeddingExtractorConfig
        {
            Model = model.ModelPath,
            NumThreads = 2,
            Provider = "cpu",
            Debug = 0
        });
        if (extractor.Dim != VoiceFeatures.Dimension)
        {
            extractor.Dispose();
            throw new InvalidDataException("声纹模型维度无效。");
        }
    }

    public float[] Embed(float[] samples)
    {
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (samples.Length < VoiceFeatures.MinimumEmbed || Array.Exists(samples, x => !float.IsFinite(x)))
                throw new InvalidDataException("声纹输入无效。");
            using var stream = extractor.CreateStream();
            stream.AcceptWaveform(AudioRing.Rate, samples);
            stream.InputFinished();
            if (!extractor.IsReady(stream)) throw new InvalidDataException("声纹输入不足。");
            var vector = extractor.Compute(stream);
            if (vector is { Length: VoiceFeatures.Dimension } && Array.TrueForAll(vector, float.IsFinite))
                return vector; // The verifier normalizes and clears this owned buffer.
            if (vector != null) Array.Clear(vector);
            throw new InvalidDataException("声纹推理结果无效。");
        }
    }

    public void Dispose()
    {
        lock (sync)
        {
            if (disposed) return;
            disposed = true;
            extractor.Dispose();
        }
    }
}
