using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Speech.AudioFormat;
using System.Speech.Synthesis;

namespace VoiceDive.Platform.Windows.Tests;

[Collection("Voiceprint integration")]
public sealed class SherpaRecognizerTests
{
    private sealed class Fixture : IDisposable
    {
        private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("voicedive-stream-");
        public AsrModel Model { get; }
        public Fixture()
        {
            byte[] bytes = [1, 2, 3];
            Model = new("fixture", "Fixture", new Uri("https://example.invalid/"), folder.FullName,
                [new("stub", bytes.Length, Convert.ToHexString(SHA256.HashData(bytes)))]);
            File.WriteAllBytes(Model.EncoderPath, bytes);
        }
        public void Dispose() { File.Delete(Model.EncoderPath); folder.Delete(); }
    }

    private sealed class Stub : IAudioRecognizer
    {
        public event Action<Utterance>? Recognized { add { } remove { } }
        public event Action? Failed { add { } remove { } }
        public bool Started { get; private set; }
        public void Start() => Started = true;
        public void Accept(float[] samples, double endTime) { }
        public void Stop() => Started = false;
        public void Dispose() => Stop();
    }

    [Theory]
    [InlineData(false, "缺少文件")]
    [InlineData(true, "校验失败")]
    public async Task MissingOrTamperedCacheFallsBackBeforeNativeCode(bool corrupt, string reason)
    {
        using var fixture = new Fixture();
        if (corrupt) File.WriteAllBytes(fixture.Model.EncoderPath, [3, 2, 1]);
        else File.Delete(fixture.Model.EncoderPath);
        bool loaded = false;
        using var local = new Stub();
        var input = await SpeechInput.OpenAsync("fixture", .6, _ => fixture.Model,
            (m, p) => new SherpaRecognizer(m, p, (_, _) => { loaded = true; throw new InvalidOperationException(); }),
            _ => local, default);
        Assert.False(loaded);
        Assert.Same(local, input.Recognizer);
        Assert.True(local.Started);
        Assert.Contains(reason, input.Status);
        Assert.Contains("Windows", input.Status);
    }

    [Fact]
    public void RuntimeRequiresBothLibrariesInTheSameDeploymentDirectory()
    {
        var temp = Directory.CreateTempSubdirectory("voicedive-runtime-");
        try
        {
            var nested = temp.CreateSubdirectory(Path.Combine("runtimes", "win-x64", "native"));
            Assert.Throws<DllNotFoundException>(() => SherpaRuntime.Locate(temp.FullName));
            File.WriteAllBytes(Path.Combine(nested.FullName, "sherpa-onnx-c-api.dll"), []);
            Assert.Throws<DllNotFoundException>(() => SherpaRuntime.Locate(temp.FullName));
            File.WriteAllBytes(Path.Combine(nested.FullName, "onnxruntime.dll"), []);
            Assert.Equal(nested.FullName, SherpaRuntime.Locate(temp.FullName));
            File.WriteAllBytes(Path.Combine(temp.FullName, "onnxruntime.dll"), []);
            Assert.Throws<DllNotFoundException>(() => SherpaRuntime.Locate(temp.FullName));
            File.WriteAllBytes(Path.Combine(temp.FullName, "sherpa-onnx-c-api.dll"), []);
            Assert.Equal(temp.FullName, SherpaRuntime.Locate(temp.FullName));
        }
        finally { temp.Delete(recursive: true); }
    }

    [Fact]
    public void LockedNativePackagePassesValidationWithoutAnyModelOrMicrophone()
    {
        SherpaRuntime.EnsureLoaded();
        SherpaRuntime.EnsureLoaded();
    }

    [Fact]
    public async Task NativeLibraryFailureAndUnavailableWindowsSpeechOfferTextWithoutLeakingExceptionData()
    {
        using var fixture = new Fixture();
        var input = await SpeechInput.OpenAsync("fixture", null, _ => fixture.Model,
            (m, p) => new SherpaRecognizer(m, p, (_, _) => throw new DllNotFoundException("private-path")),
            _ => throw new NotSupportedException("private-path"), default);
        Assert.Null(input.Recognizer);
        Assert.Contains("原生运行库", input.Status);
        Assert.Contains("文字输入", input.Status);
        Assert.DoesNotContain("private-path", input.Status);
    }

    [Fact]
    public async Task UnknownIdHasAnExplanationAndNeverBecomesAPath()
    {
        using var local = new Stub();
        var input = await SpeechInput.OpenAsync("../example", 1, AsrModels.Find, (_, _) => throw new Exception(),
            _ => local, default);
        Assert.Same(local, input.Recognizer);
        Assert.Contains("不在清单", input.Status);
        Assert.DoesNotContain("example", input.Status);
    }

    [Fact]
    public async Task CancellationDoesNotStartAnotherEngine()
    {
        using var fixture = new Fixture();
        using var source = new CancellationTokenSource();
        bool fallback = false;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SpeechInput.OpenAsync("fixture", .65,
            _ => fixture.Model, (_, _) => { source.Cancel(); return new Stub(); },
            _ => { fallback = true; return new Stub(); }, source.Token));
        Assert.False(fallback);
    }

    [Theory]
    [InlineData(null, .65)]
    [InlineData(double.NaN, .65)]
    [InlineData(.1, .4)]
    [InlineData(1.4, 1.4)]
    [InlineData(6d, 3d)]
    public void NotebookPauseHasFiniteBounds(double? value, double expected) =>
        Assert.Equal(expected, SpeechInput.Pause(value));

    [Fact]
    public void BurstyCallbacksStillCutExactlyTheVoicedSamplesAndRejectOutages()
    {
        var timeline = new CaptureTimeline();
        var ring = new AudioRing();
        var span = new SpeechSpan();
        double[] callbacks = [42.02, 42.09, 42.091, 42.092, 42.10];
        for (int i = 0; i < callbacks.Length; i++)
        {
            var frame = new float[320];
            if (i == 1) Array.Fill(frame, .3f);
            double end = timeline.Advance(frame.Length, callbacks[i]);
            ring.Append(frame, end);
            span.Add(frame, end);
        }
        var phrase = span.Complete("停止")!;
        Assert.Equal(42.02, phrase.Start, 6);
        Assert.Equal(42.04, phrase.End, 6);
        var slice = ring.Slice(phrase.Start, phrase.End, pad: false);
        Assert.Equal(320, slice.Length);
        Assert.All(slice, s => Assert.Equal(.3f, s));
        Assert.Throws<InvalidOperationException>(() => timeline.Advance(320, 43));
    }

    private sealed class Decoder(Func<float[], DecoderStep?> feed) : IStreamDecoder
    {
        public int Resets { get; private set; }
        public bool Disposed { get; private set; }
        public DecoderStep? Feed(float[] samples) => feed(samples);
        public void Reset() => Resets++;
        public void Dispose() => Disposed = true;
    }

    [Fact]
    public async Task CallbackBufferCanBeClearedImmediatelyAndTimeUsesTheCaptureClock()
    {
        using var fixture = new Fixture();
        using var gate = new ManualResetEventSlim();
        var decoder = new Decoder(data =>
        {
            if (!gate.Wait(TimeSpan.FromSeconds(3))) throw new TimeoutException();
            return data[160] > 0 ? new(" 向下滚动 ", true) : null;
        });
        using var recognizer = new SherpaRecognizer(fixture.Model, 1.2, (_, _) => decoder);
        var result = new TaskCompletionSource<Utterance>(TaskCreationOptions.RunContinuationsAsynchronously);
        recognizer.Recognized += u => result.TrySetResult(u);
        recognizer.Start();
        var frame = new float[800];
        frame.AsSpan(160, 320).Fill(.25f);
        recognizer.Accept(frame, 53.05);
        Array.Clear(frame);
        gate.Set();
        var phrase = await result.Task.WaitAsync(TimeSpan.FromSeconds(4));
        Assert.True(phrase.FromMicrophone);
        Assert.Equal("向下滚动", phrase.Text);
        Assert.Equal(53.01, phrase.Start, 6);
        Assert.Equal(53.03, phrase.End, 6);
        Assert.Equal(1, decoder.Resets);
        recognizer.Stop();
        Assert.True(decoder.Disposed);
    }

    [Fact]
    public void EmptyAndSilentEndpointsDoNotReuseTheLastSpeechSpan()
    {
        using var fixture = new Fixture();
        var decoder = new Decoder(_ => new("向下滚动", true));
        using var recognizer = new SherpaRecognizer(fixture.Model, .65, (_, _) => decoder);
        var phrases = new List<Utterance>();
        recognizer.Recognized += phrases.Add;
        recognizer.Start();
        recognizer.AcceptForBenchmark([.2f, .2f], 10);
        recognizer.AcceptForBenchmark(new float[320], 10.02);
        Assert.Single(phrases);
        Assert.Equal(2, decoder.Resets);
    }

    [Fact]
    public async Task ClockGapAbortsTheStreamBeforeItCanSpliceTwoCommands()
    {
        using var fixture = new Fixture();
        var decoder = new Decoder(_ => null);
        using var recognizer = new SherpaRecognizer(fixture.Model, .65, (_, _) => decoder);
        var failed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        recognizer.Failed += () => failed.TrySetResult();
        recognizer.Start();
        recognizer.Accept([.1f], 1);
        recognizer.Accept([.1f], 2);
        await failed.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(0, decoder.Resets);
    }

    [Fact]
    public async Task BacklogAbortsInsteadOfExecutingATruncatedCommand()
    {
        using var fixture = new Fixture();
        using var gate = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var decoder = new Decoder(_ =>
        {
            entered.TrySetResult();
            gate.Wait(TimeSpan.FromSeconds(5));
            return new("停止", true);
        });
        using var recognizer = new SherpaRecognizer(fixture.Model, .65, (_, _) => decoder);
        int failed = 0, finals = 0;
        recognizer.Failed += () => Interlocked.Increment(ref failed);
        recognizer.Recognized += _ => Interlocked.Increment(ref finals);
        recognizer.Start();
        try
        {
            recognizer.Accept([.1f], 3);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            for (int i = 1; i <= 70; i++) recognizer.Accept([.1f], 3 + i / 16000d);
        }
        finally { gate.Set(); recognizer.Stop(); }
        Assert.Equal(1, failed);
        Assert.Equal(0, finals);
    }

    // No downloads during discovery or tests. Enable only on hosts with cached models and zh-CN SAPI.
    public sealed class CachedAsrTheoryAttribute : TheoryAttribute
    {
        public CachedAsrTheoryAttribute()
        {
            if (Environment.GetEnvironmentVariable("VOICEDIVE_TEST_ASR") != "1")
                Skip = "Requires both cached models and a local Mandarin desktop voice.";
        }
    }

    [CachedAsrTheory]
    [InlineData("zipformer-zh-14m")]
    [InlineData("zipformer-zh-en")]
    public async Task NativeQueueRecognizesInMemoryMandarinAndCutsAVoicedSlice(string id)
    {
        using var speaker = new SpeechSynthesizer();
        var voice = speaker.GetInstalledVoices().Where(v => v.Enabled && v.VoiceInfo.Culture.Name == "zh-CN")
            .OrderByDescending(v => v.VoiceInfo.Name.Contains("Huihui", StringComparison.OrdinalIgnoreCase)).First();
        speaker.SelectVoice(voice.VoiceInfo.Name);
        using var buffer = new MemoryStream();
        speaker.SetOutputToAudioStream(buffer, new SpeechAudioFormatInfo(AudioRing.Rate,
            AudioBitsPerSample.Sixteen, AudioChannel.Mono));
        try { speaker.Speak("向下滚动"); }
        finally { speaker.SetOutputToNull(); }
        var pcm = buffer.GetBuffer();
        int count = checked((int)buffer.Length / 2);
        var samples = new float[4000 + count + 35200];
        for (int i = 0; i < count; i++)
            samples[4000 + i] = BinaryPrimitives.ReadInt16LittleEndian(pcm.AsSpan(i * 2)) / 32768f;
        Array.Clear(pcm);
        using var cache = new SpeechModelCache();
        var input = await SpeechInput.OpenAsync(id, .65, cache: cache);
        using var engine = input.Recognizer;
        Assert.IsType<SherpaRecognizer>(engine);
        var result = new TaskCompletionSource<Utterance>(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.Recognized += u => result.TrySetResult(u);
        engine.Failed += () => result.TrySetException(new InvalidOperationException("ASR queue failed."));
        var ring = new AudioRing();
        const double epoch = 55;
        for (int i = 0; i < samples.Length; i += 1600)
        {
            var frame = samples.AsSpan(i, Math.Min(1600, samples.Length - i)).ToArray();
            double end = epoch + (i + frame.Length) / (double)AudioRing.Rate;
            ring.Append(frame, end);
            engine.Accept(frame, end);
            Array.Clear(frame);
        }
        Array.Clear(samples);
        var phrase = await result.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(phrase.FromMicrophone);
        Assert.Contains("向下滚动", phrase.Text.Replace(" ", ""));
        Assert.InRange(phrase.Start, epoch + .24, epoch + .25 + count / 16000d);
        Assert.InRange(phrase.End, phrase.Start + .15, epoch + .26 + count / 16000d);
        var slice = ring.Slice(phrase.Start, phrase.End, pad: false);
        Assert.Contains(slice, s => Math.Abs(s) > .005);
        Array.Clear(slice);
        ring.Clear();
        engine.Stop();
        Assert.True(cache.HasIdleModel);
        var reopened = await SpeechInput.OpenAsync(id, .65, cache: cache);
        using var next = reopened.Recognizer;
        Assert.IsType<SherpaRecognizer>(next);
        Assert.False(cache.HasIdleModel);
        cache.Clear(); // Simulate changing preferences before a previous command finishes.
        next.Stop();
        Assert.False(cache.HasIdleModel);
    }
}
