using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Speech.AudioFormat;
using System.Speech.Synthesis;
using Xunit.Abstractions;

namespace VoiceDive.Platform.Windows.Tests;

[Collection("Voiceprint integration")]
public sealed class VoiceprintPipelineTests(ITestOutputHelper output)
{
    public sealed class PipelineFactAttribute : FactAttribute
    {
        public PipelineFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("VOICEDIVE_TEST_VOICEPRINT") != "1" ||
                Environment.GetEnvironmentVariable("VOICEDIVE_TEST_ASR") != "1")
                Skip = "Requires the cached CAM++ and Chinese ASR models and a local Mandarin desktop voice.";
        }
    }

    private static float[] Synthesize(SpeechSynthesizer speaker, string text)
    {
        using var memory = new MemoryStream();
        speaker.SetOutputToAudioStream(memory, new SpeechAudioFormatInfo(16000, AudioBitsPerSample.Sixteen, AudioChannel.Mono));
        try { speaker.Speak(text); }
        finally { speaker.SetOutputToNull(); }
        var bytes = memory.GetBuffer();
        var pcm = new float[checked((int)memory.Length / 2)];
        try
        {
            for (int i = 0; i < pcm.Length; i++)
                pcm[i] = BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(i * 2)) / 32768f;
            return pcm;
        }
        finally { Array.Clear(bytes); }
    }

    [PipelineFact]
    public async Task EnrollReloadFilterAndRemoveWithAnIndependentAsrStream()
    {
        var folder = Directory.CreateTempSubdirectory("voicedive-cam-pipeline-");
        using var speaker = new SpeechSynthesizer();
        var voices = speaker.GetInstalledVoices().Where(v => v.Enabled).Select(v => v.VoiceInfo).ToArray();
        var primary = voices.Where(v => v.Culture.Name == "zh-CN")
            .OrderByDescending(v => v.Name.Contains("Huihui", StringComparison.OrdinalIgnoreCase)).First();
        speaker.SelectVoice(primary.Name);
        var enrollment = Synthesize(speaker, "向下滚动，我正在核对这段声音。请打开记事本并新建一个标签页。");
        var prompt = Synthesize(speaker, "向下滚动");
        try
        {
            using (var registration = new CamPlusVoiceprint(folder.FullName,
                async token => (await CamPlusModel.Cache.CheckForUseAsync(token)).Ready,
                () => new CamPlusEmbedder(), () => AudioClock.Now,
                (destination, _, _) =>
                {
                    for (int at = 4000; at + enrollment.Length <= destination.Length; at += enrollment.Length + 4000)
                        enrollment.CopyTo(destination, at);
                    return Task.FromResult(destination.Length);
                }))
            {
                await registration.EnrollAsync(new Progress<double>(), default);
                Assert.True(registration.Enrolled);
                Assert.Equal("voiceprint.dat", Assert.Single(folder.GetFiles()).Name);
            }

            using var gate = new CamPlusVoiceprint(folder.FullName);
            Assert.True(gate.Enrolled);
            gate.Configure(true, .55f);
            var warm = gate.PrepareAsync(default);
            var input = await SpeechInput.OpenAsync("zipformer-zh-14m", .65);
            using var engine = input.Recognizer;
            Assert.IsType<SherpaRecognizer>(engine);
            var result = new TaskCompletionSource<Utterance>(TaskCreationOptions.RunContinuationsAsynchronously);
            engine.Recognized += u => result.TrySetResult(u);
            engine.Failed += () => result.TrySetException(new InvalidOperationException("ASR failed."));
            var ring = new AudioRing();
            var audio = new float[4000 + prompt.Length + 35200];
            prompt.CopyTo(audio, 4000);
            try
            {
                for (int i = 0; i < audio.Length; i += 1600)
                {
                    var chunk = audio.AsSpan(i, Math.Min(1600, audio.Length - i)).ToArray();
                    double time = 91 + (i + chunk.Length) / 16000d;
                    ring.Append(chunk, time);
                    engine.Accept(chunk, time);
                    Array.Clear(chunk);
                }

                var phrase = await result.Task.WaitAsync(TimeSpan.FromSeconds(10));
                Assert.True(await warm);
                var cut = ring.Slice(phrase.Start, phrase.End);
                try
                {
                    var timer = Stopwatch.StartNew();
                    var passed = await gate.AcceptAsync(cut, default);
                    output.WriteLine("Native gate after timestamp slice: {0} ms, {1} samples, {2}",
                        timer.ElapsedMilliseconds, cut.Length, gate.Result);
                    Assert.True(passed);
                    Assert.Equal(VoiceprintResult.Matched, gate.Result);
                }
                finally { Array.Clear(cut); }
            }
            finally { ring.Clear(); Array.Clear(audio); }

            // Optional fixed comparison on the standard pair installed on the review host.
            // Language and voice both differ, so this is a path check, not an accuracy estimate.
            var other = voices.FirstOrDefault(v => v.Name.Contains("Zira", StringComparison.OrdinalIgnoreCase));
            if (primary.Name.Contains("Huihui", StringComparison.OrdinalIgnoreCase) && other != null)
            {
                speaker.SelectVoice(other.Name);
                var different = Synthesize(speaker, "Go to the next page and open a window.");
                try
                {
                    Assert.False(await gate.AcceptAsync(different, default));
                    Assert.Equal(VoiceprintResult.Rejected, gate.Result);
                    output.WriteLine("Second synthetic voice was rejected during continuity.");
                }
                finally { Array.Clear(different); }
            }
            using var process = Process.GetCurrentProcess();
            Assert.Single(process.Modules.Cast<ProcessModule>(),
                m => m.ModuleName.Equals("onnxruntime.dll", StringComparison.OrdinalIgnoreCase));
            gate.Delete();
            Assert.False(gate.Enrolled);
            Assert.Empty(folder.GetFiles());
        }
        finally { Array.Clear(enrollment); Array.Clear(prompt); folder.Delete(recursive: true); }
    }
}
