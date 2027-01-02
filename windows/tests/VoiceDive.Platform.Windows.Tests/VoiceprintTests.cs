using System.IO;
using System.Runtime.InteropServices;

namespace VoiceDive.Platform.Windows.Tests;

[Collection("Voiceprint integration")]
public sealed class VoiceprintTests : IDisposable
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("voicedive-voice-test-");
    private string FileName => Path.Combine(folder.FullName, "voiceprint.dat");
    private VoiceprintStore Store => new(folder.FullName);
    private static readonly IProgress<double> Silent = new Sink();
    private sealed class Sink : IProgress<double> { public void Report(double value) { } }

    public void Dispose() => folder.Delete(recursive: true);

    private static float[] Unit(float cosine = 1)
    {
        var result = new float[192];
        result[0] = cosine;
        result[1] = MathF.Sqrt(1 - cosine * cosine);
        return result;
    }

    private static float[] Speech()
    {
        var pcm = new float[16000];
        Array.Fill(pcm, .2f, 3200, 8000);
        return pcm;
    }

    private sealed class Stub(Func<float[], float[]> compute) : IVoiceEmbedder
    {
        public float[] Embed(float[] samples) => compute(samples);
        public void Dispose() { }
    }

    private static Task<int> NeverRecord(float[] samples, IProgress<double> progress, CancellationToken ct) =>
        throw new InvalidOperationException("Unexpected microphone access");

    private CamPlusVoiceprint Gate(Func<float[], float[]> compute, Func<double>? now = null,
        Func<CancellationToken, Task<bool>>? check = null,
        Func<float[], IProgress<double>, CancellationToken, Task<int>>? record = null)
        => new(folder.FullName, check ?? (_ => Task.FromResult(true)), () => new Stub(compute),
            now ?? (() => 100), record ?? NeverRecord);

    [Fact]
    public void DpapiRoundTripIsOpaqueAtomicAndRejectsDamagedOrWrongSizeData()
    {
        var store = Store;
        Assert.Null(store.Load());
        store.Delete();
        var vector = Unit(.64f);
        store.Save(vector, default);
        var first = File.ReadAllBytes(FileName);
        Assert.False(first.AsSpan().IndexOf(MemoryMarshal.AsBytes(vector.AsSpan())) >= 0);
        var read = store.Load();
        Assert.NotNull(read);
        Assert.Equal(1f, VoiceFeatures.Cosine(vector, read), 5);
        Assert.Throws<InvalidDataException>(() => store.Save(new float[192], default));
        Assert.Throws<InvalidDataException>(() => store.Save(new float[191], default));
        Assert.Throws<OperationCanceledException>(() => store.Save(Unit(), new CancellationToken(true)));
        Assert.Equal(first, File.ReadAllBytes(FileName));
        Assert.Single(folder.GetFiles());
        first[first.Length / 2] ^= 0x55;
        File.WriteAllBytes(FileName, first);
        Assert.Null(store.Load());
        File.WriteAllBytes(FileName, new byte[16_385]);
        Assert.Null(store.Load());
        store.Delete();
        Assert.False(store.Exists);
        store.Delete();
    }

    [Theory]
    [InlineData(.01f, .30f)]
    [InlineData(.62f, .62f)]
    [InlineData(.9f, .8f)]
    [InlineData(float.NaN, .55f)]
    public async Task DisabledOrUnregisteredDoesNotLoadTheEngine(float threshold, float expected)
    {
        int calls = 0;
        using var gate = Gate(_ => Unit(), check: _ => { calls++; return Task.FromResult(true); });
        Assert.Equal(.55f, gate.Threshold);
        gate.Configure(true, threshold);
        Assert.Equal(expected, gate.Threshold);
        Assert.False(gate.Enrolled);
        Assert.False(gate.Enabled);
        Assert.True(await gate.AcceptAsync(ReadOnlyMemory<float>.Empty, default));
        Store.Save(Unit(), default);
        using var off = Gate(_ => Unit(-1), check: _ => { calls++; return Task.FromResult(true); });
        Assert.True(off.Enrolled);
        Assert.False(await off.PrepareAsync(default));
        Assert.True(await off.AcceptAsync(Speech(), default));
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task ContinuityRelaxesByFourPointsOnlyBeforeSixSecondsAndNeverBelowThirtyPercent()
    {
        Store.Save(Unit(), default);
        double now = 100;
        float score = .53f;
        using var gate = Gate(_ => Unit(score), () => now);
        gate.Configure(true, .55f);
        Assert.False(await gate.AcceptAsync(Speech(), default));
        score = .56f;
        Assert.True(await gate.AcceptAsync(Speech(), default));
        now += 5.999;
        score = .52f;
        Assert.True(await gate.AcceptAsync(Speech(), default));
        score = .50f;
        Assert.False(await gate.AcceptAsync(Speech(), default));
        now += 6.01;
        score = .53f;
        Assert.False(await gate.AcceptAsync(Speech(), default));
        gate.Configure(true, .32f);
        Assert.True(await gate.AcceptAsync(Speech(), default));
        score = .29f;
        Assert.False(await gate.AcceptAsync(Speech(), default));
        gate.Configure(false, .55f);
        gate.Configure(true, .55f);
        score = .53f;
        Assert.False(await gate.AcceptAsync(Speech(), default));
    }

    [Fact]
    public async Task ShortFallbackDoesNotExtendContinuityAndEmptySlicesAreNeverMatches()
    {
        Store.Save(Unit(), default);
        double now = 75;
        using var gate = Gate(_ => Unit(), () => now);
        gate.Configure(true, .55f);
        Assert.False(await gate.AcceptAsync(new float[3200], default));
        Assert.True(await gate.AcceptAsync(Speech(), default));
        now += 4;
        Assert.False(await gate.AcceptAsync(Array.Empty<float>(), default));
        Assert.True(await gate.AcceptAsync(new float[3200], default));
        Assert.Equal(VoiceprintResult.Continuity, gate.Result);
        now += 2;
        Assert.False(await gate.AcceptAsync(new float[3200], default));
        Assert.Equal(VoiceprintResult.Rejected, gate.Result);
    }

    [Fact]
    public async Task MissingCorruptAndFailedModelsAllowInputAndAreRetriedOnTheNextSession()
    {
        Store.Save(Unit(), default);
        int checks = 0, calls = 0;
        using var gate = Gate(_ => ++calls switch
        {
            1 => throw new InvalidOperationException("private path"),
            2 => new float[192],
            3 => [1, 2],
            _ => Unit(0)
        }, check: _ => Task.FromResult(++checks > 1));
        gate.Configure(true, .55f);
        Assert.False(await gate.PrepareAsync(default));
        for (int i = 0; i < 4; i++)
        {
            Assert.True(await gate.AcceptAsync(Speech(), default));
            Assert.Equal(VoiceprintResult.Unavailable, gate.Result);
        }
        Assert.False(await gate.AcceptAsync(Speech(), default));
        Assert.Equal(5, checks);
        Assert.Equal(4, calls);
        Assert.Equal(VoiceprintResult.Rejected, gate.Result);
    }

    [Fact]
    public async Task PreparationCanOverlapRecognitionAndEachSessionRechecksFiles()
    {
        Store.Save(Unit(), default);
        int checks = 0;
        var begin = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var complete = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var gate = Gate(_ => Unit(), check: _ => { checks++; begin.TrySetResult(); return complete.Task; });
        gate.Configure(true, .55f);
        var pending = gate.PrepareAsync(default);
        await begin.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.False(pending.IsCompleted);
        var ring = new AudioRing();
        ring.Append(Speech(), 101);
        Assert.Equal(16000, ring.Count);
        complete.SetResult(true);
        Assert.True(await pending);
        Assert.Equal(VoiceprintResult.Ready, gate.Result);
        Assert.True(await gate.AcceptAsync(ring.Slice(100, 101), default));
        Assert.Equal(1, checks);
        Assert.True(await gate.AcceptAsync(Speech(), default));
        Assert.Equal(2, checks);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => gate.AcceptAsync(Speech(), new(true)).AsTask());
    }

    [Fact]
    public async Task EnrollmentAndVerificationZeroOwnedAudioAndDeleteDisablesImmediately()
    {
        float[]? captured = null, enrolledAudio = null, liveAudio = null, liveVector = null;
        int calls = 0;
        using var gate = Gate(input =>
        {
            if (++calls == 1) { enrolledAudio = input; return Unit(); }
            liveAudio = input;
            return liveVector = Unit(.8f);
        }, record: (samples, _, _) =>
        {
            captured = samples;
            Array.Fill(samples, .2f, 16_000, 48_000);
            return Task.FromResult(samples.Length);
        });
        await gate.EnrollAsync(Silent, default);
        Assert.True(gate.Enrolled);
        Assert.Equal(240_000, captured!.Length);
        Assert.True(Array.TrueForAll(captured, v => v == 0));
        Assert.True(Array.TrueForAll(enrolledAudio!, v => v == 0));
        Assert.Equal(FileName, Assert.Single(folder.GetFiles()).FullName);
        gate.Configure(true, .55f);
        Assert.True(await gate.AcceptAsync(Speech(), default));
        Assert.True(Array.TrueForAll(liveAudio!, v => v == 0));
        Assert.True(Array.TrueForAll(liveVector!, v => v == 0));
        gate.Delete();
        Assert.False(gate.HasStoredProfile);
        Assert.False(gate.Enrolled);
        Assert.False(gate.Enabled);
        Assert.True(await gate.AcceptAsync(Speech(), default));
        Assert.Equal(2, calls);
        gate.Delete();
    }

    [Theory]
    [InlineData("quiet")]
    [InlineData("short")]
    [InlineData("cancel")]
    [InlineData("disconnect")]
    [InlineData("bad-vector")]
    public async Task FailedOrCancelledEnrollmentPreservesThePreviousProfileAndClearsTheRecording(string mode)
    {
        Store.Save(Unit(), default);
        var original = File.ReadAllBytes(FileName);
        using var cancel = new CancellationTokenSource();
        float[]? recorded = null;
        using var gate = Gate(_ => new float[192], record: (samples, _, _) =>
        {
            recorded = samples;
            Array.Fill(samples, .35f, 16_000, mode == "quiet" ? 640 : 48_000);
            if (mode == "cancel") cancel.Cancel();
            if (mode == "disconnect") throw new IOException("private path");
            return Task.FromResult(mode == "short" ? 60_000 : samples.Length);
        });
        if (mode == "cancel")
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => gate.EnrollAsync(Silent, cancel.Token));
        else
        {
            var fail = await Assert.ThrowsAsync<InvalidOperationException>(() => gate.EnrollAsync(Silent, cancel.Token));
            Assert.DoesNotContain("private path", fail.Message);
        }
        Assert.True(Array.TrueForAll(recorded!, v => v == 0));
        Assert.Equal(original, File.ReadAllBytes(FileName));
        Assert.True(gate.Enrolled);
    }

    [Fact]
    public async Task NoModelMeansNoMicrophoneAndNoTemplate()
    {
        bool recorded = false;
        using var gate = Gate(_ => Unit(), check: _ => Task.FromResult(false),
            record: (_, _, _) => { recorded = true; return Task.FromResult(0); });
        await Assert.ThrowsAsync<InvalidOperationException>(() => gate.EnrollAsync(Silent, default));
        Assert.False(recorded);
        Assert.False(gate.HasStoredProfile);
    }

    [Fact]
    public async Task DeletionInvalidatesAnInFlightEnrollmentBeforeItCanWriteANewTemplate()
    {
        Store.Save(Unit(), default);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var gate = Gate(_ => Unit(), record: async (samples, _, _) =>
        {
            Array.Fill(samples, .3f, 16000, 48000);
            started.SetResult();
            await finish.Task;
            return samples.Length;
        });
        var task = gate.EnrollAsync(Silent, default);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await Assert.ThrowsAsync<InvalidOperationException>(() => gate.EnrollAsync(Silent, default));
        gate.Delete();
        finish.SetResult();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        Assert.False(gate.Enrolled);
        Assert.Empty(folder.GetFiles());
    }
}
