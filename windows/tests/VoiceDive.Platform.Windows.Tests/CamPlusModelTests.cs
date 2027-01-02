using System.Diagnostics;
using System.IO;

namespace VoiceDive.Platform.Windows.Tests;

[Collection("Voiceprint integration")]
public sealed class CamPlusModelTests
{
    [Fact]
    public void VoiceprintWeightsAreSeparateFromTheAsrCatalog()
    {
        var model = CamPlusModel.Cache;
        Assert.Equal("campplus-v2", model.Id);
        Assert.IsNotType<AsrModel>((object)model);
        Assert.Null(AsrModels.Find(model.Id));
        Assert.Equal(28_281_139L, model.DownloadBytes);
        Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "VoiceDive", "models", "voiceprint", "3dspeaker_speech_campplus_sv_zh-cn_16k-common.onnx"),
            model.ModelPath);
    }

    public sealed class CachedCamPlusFactAttribute : FactAttribute
    {
        public CachedCamPlusFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("VOICEDIVE_TEST_VOICEPRINT") != "1")
                Skip = "Requires the cached Chinese CAM++ model. This test never downloads weights.";
        }
    }

    [CachedCamPlusFact]
    public async Task NativeCpuExtractorHandlesShortAndUnevenLengthsWithoutLoadingASecondRuntime()
    {
        var check = await CamPlusModel.Cache.CheckAsync();
        Assert.True(check.Ready, check.Message);
        using var embedder = new CamPlusEmbedder();
        Assert.Throws<InvalidDataException>(() => embedder.Embed(new float[VoiceFeatures.MinimumEmbed - 1]));
        var invalid = new float[VoiceFeatures.Context];
        invalid[^1] = float.NaN;
        Assert.Throws<InvalidDataException>(() => embedder.Embed(invalid));

        // A synthetic chirp exercises the native graph without a microphone or a speech pack.
        foreach (int size in new[] { 5760, 6720, 32_000, 36_800 })
        {
            var samples = new float[size];
            for (int i = 0; i < samples.Length; i++)
            {
                double seconds = i / (double)AudioRing.Rate;
                samples[i] = (float)(.2 * Math.Sin(Math.Tau * seconds * (120 + 85 * seconds)));
            }
            var first = embedder.Embed(samples);
            var second = embedder.Embed(samples);
            try
            {
                Assert.Equal(192, first.Length);
                Assert.NotSame(first, second);
                VoiceFeatures.Normalize(first);
                VoiceFeatures.Normalize(second);
                Assert.InRange(VoiceFeatures.Cosine(first, second), .999f, 1f);
            }
            finally { Array.Clear(first); Array.Clear(second); Array.Clear(samples); }
        }

        using var process = Process.GetCurrentProcess();
        var ort = Assert.Single(process.Modules.Cast<ProcessModule>(),
            m => m.ModuleName.Equals("onnxruntime.dll", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(Path.Combine(SherpaRuntime.Locate(AppContext.BaseDirectory), "onnxruntime.dll"),
            ort.FileName, ignoreCase: true);
        embedder.Dispose();
        Assert.Throws<ObjectDisposedException>(() => embedder.Embed(new float[VoiceFeatures.Context]));
    }
}
