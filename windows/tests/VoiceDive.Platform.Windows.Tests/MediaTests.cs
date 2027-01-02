using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using NAudio.Wave;
using VoiceDive.Platform.Windows;

namespace VoiceDive.Platform.Windows.Tests;

public sealed class MediaTests
{
    [Fact] public void TwelveSecondsWrapPreservesOrder()
    {
        var ring = new AudioRing();
        var audio = Enumerable.Range(0, AudioRing.Rate * 14).Select(x => (float)x).ToArray();
        ring.Append(audio.AsSpan(0, 160000), 20);
        ring.Append(audio.AsSpan(160000), 24);
        Assert.Equal(192000, ring.Count);
        Assert.Equal(audio[32000..], ring.Slice(10, 24, false));
        Assert.Empty(ring.Slice(10, 11));
        Assert.Empty(ring.Slice(25, 29));
        Assert.Equal(audio[^16000..], ring.Slice(23, 24, false));
        ring.Clear();
        Assert.Empty(ring.Slice(22, 24));
    }

    [Fact] public void LongPacketsAndDiscontinuityCannotLeakPreviousSession()
    {
        var ring = new AudioRing(1);
        ring.Append(Enumerable.Repeat(1f, 35000).ToArray(), 30);
        Assert.Equal(AudioRing.Rate, ring.Count);
        Assert.Equal(7200, ring.Slice(29.90, 29.95).Length);
        ring.Append(new float[160], 40);
        Assert.Empty(ring.Slice(29, 30));
        Assert.Equal(160, ring.Slice(39, 40).Length);
        ring.Append(new float[60], 9);
        Assert.Equal(60, ring.Count);
    }

    [Fact] public async Task ConcurrentSnapshotsAreIndependentCopies()
    {
        var ring = new AudioRing(1);
        var block = Enumerable.Repeat(.27f, 160).ToArray();
        ring.Append(block, 1);
        var writer = Task.Run(() => { for (int i = 1; i <= 160; i++) ring.Append(block, 1 + i * .01); });
        for (int i = 0; i < 30; i++) { var view = ring.Slice(.1, 4); Assert.True(view.All(x => x == .27f)); Array.Clear(view); }
        await writer;
        Assert.Equal(.27f, ring.Slice(2.58, 2.6)[^1]);
    }

    [Theory]
    [InlineData(8000)] [InlineData(16000)] [InlineData(44100)] [InlineData(48000)] [InlineData(96000)]
    public void StreamingRateConversionHandlesUnevenStereoPackets(int rate)
    {
        var converter = new MonoConverter(WaveFormat.CreateIeeeFloatWaveFormat(rate, 2));
        var src = new byte[rate * 8];
        for (int i = 0; i < rate; i++)
        {
            BinaryPrimitives.WriteSingleLittleEndian(src.AsSpan(i*8), .75f);
            BinaryPrimitives.WriteSingleLittleEndian(src.AsSpan(i*8+4), -.25f);
        }
        var audio = new List<float>();
        for (int frame = 0; frame < rate; frame += 317)
            audio.AddRange(converter.Convert(src.AsSpan(frame*8, Math.Min(317,rate-frame)*8)));
        Assert.InRange(audio.Count, 15993, 16003);
        Assert.InRange(audio.Skip(100).Average(), .245f, .255f);
    }

    [Theory]
    [InlineData(16)] [InlineData(24)] [InlineData(32)]
    public void SignedPcmDecoding(int bits)
    {
        var converter = new MonoConverter(new WaveFormat(16000, bits, 1));
        var bytes = new byte[bits / 8 * 2];
        bytes[bits/8-1] = 128;
        bytes[^1] = 64;
        Assert.Equal(new float[]{-1f,.5f}, converter.Convert(bytes));
    }

    [Fact] public async Task ManualInputIsExplicitAndVerifierIsNotPretendingToMatch()
    {
        var text = new TextRecognizer();
        var seen = new List<Utterance>();
        text.Recognized += seen.Add;
        text.Submit("ignored");
        text.Start(); text.Submit(" 你好 "); text.Stop(); text.Submit("ignored");
        Assert.Equal("你好", Assert.Single(seen).Text);
        Assert.False(seen[0].FromMicrophone);
        var verifier = new NoVoiceprint();
        Assert.False(verifier.Enrolled);
        Assert.True(await verifier.AcceptAsync(ReadOnlyMemory<float>.Empty, default));
    }

    [Fact] public async Task WindowsSpeechStreamKeepsBoundariesAndUnblocksOnStop()
    {
        using var pipe = new PcmPipe();
        Assert.True(pipe.WriteSamples([]));
        Assert.True(pipe.WriteSamples([-2, -.5f, float.NaN, float.PositiveInfinity]));
        Assert.True(pipe.WriteSamples([.5f, 2]));
        var pcm = new byte[12];
        Assert.Equal(long.MaxValue, pipe.Length);
        Assert.Equal(0, pipe.Seek(0, SeekOrigin.Begin));
        Assert.Equal(3, pipe.Read(pcm, 0, 3));
        Assert.Equal(3, pipe.Position);
        Assert.Equal(9, pipe.Read(pcm, 3, pcm.Length - 3));
        Assert.Equal(12, pipe.Seek(0, SeekOrigin.Current));
        Assert.Throws<NotSupportedException>(() => pipe.Seek(-1, SeekOrigin.Current));
        Assert.Equal(new short[] { short.MinValue, -16384, 0, 0, 16384, short.MaxValue },
            Enumerable.Range(0, 6).Select(i => BinaryPrimitives.ReadInt16LittleEndian(pcm.AsSpan(i * 2))));
        Assert.True(pipe.WriteSamples([.5f]));
        var read = Task.Run(() => pipe.Read(pcm, 0, pcm.Length));
        pipe.Complete();
        Assert.Equal(2, await read.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.Equal(0, pipe.Read(pcm, 0, pcm.Length));
        Assert.False(pipe.WriteSamples([.125f]));
    }

    [Fact] public void WindowsSpeechStreamBackpressureIsBounded()
    {
        using var pipe = new PcmPipe();
        for (int i = 0; i < 48; i++) Assert.True(pipe.WriteSamples([.25f]));
        Assert.False(pipe.WriteSamples([.5f]));
        Assert.Equal(2, pipe.Read(new byte[2], 0, 2));
        Assert.True(pipe.WriteSamples([.5f]));
    }

    [Fact] public async Task InstalledWindowsRecognizerConsumesSyntheticPcmAcrossSessions()
    {
        // Feed only generated silence through the in-memory pipe. No microphone, TTS or network.
        using var recognizer = new WindowsRecognizer();
        if (System.Speech.Recognition.SpeechRecognitionEngine.InstalledRecognizers().Count == 0)
        {
            Assert.Throws<NotSupportedException>(recognizer.Start);
            return;
        }
        int failures = 0, phrases = 0;
        recognizer.Failed += () => Interlocked.Increment(ref failures);
        recognizer.Recognized += _ => Interlocked.Increment(ref phrases);
        for (int session = 0; session < 2; session++)
        {
            recognizer.Start();
            var silence = new float[1600];
            for (int i = 0; i < 20; i++) recognizer.Accept(silence, 10 + i * .1);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            while (recognizer.ConsumedBytes < 32000 && Volatile.Read(ref failures) == 0)
                await Task.Delay(20, timeout.Token);
            Assert.Equal(0, Volatile.Read(ref failures));
            Assert.Equal(0, Volatile.Read(ref phrases));
            Assert.True(recognizer.ConsumedBytes >= 32000);
            recognizer.Stop();
            Assert.Equal(0, recognizer.ConsumedBytes);
        }
    }

    [Fact] public void CurrentUserCredentialRoundTripAndTamperRejection()
    {
        var directory = Directory.CreateTempSubdirectory("voicedive-vault-");
        try
        {
            var vault = new KeyVault(directory.FullName);
            Assert.Null(vault.Load());
            string value = Guid.NewGuid().ToString("N");
            vault.Save(value);
            var file = Assert.Single(directory.GetFiles());
            var data = File.ReadAllBytes(file.FullName);
            Assert.DoesNotContain(value, Encoding.UTF8.GetString(data));
            Assert.Equal(value, vault.Load());
            data[^1] ^= 1;
            File.WriteAllBytes(file.FullName, data);
            Assert.ThrowsAny<CryptographicException>(() => vault.Load());
            vault.Clear();
            Assert.False(vault.Exists);
            Assert.Throws<ArgumentException>(() => vault.Save("bad\nvalue"));
        }
        finally { directory.Delete(true); }
    }

    [Fact] public void ClearOnMissingDirectoryDoesNotThrow()
    {
        var missing = Path.Combine(Path.GetTempPath(), "voicedive-missing-" + Guid.NewGuid().ToString("N"));
        Assert.False(Directory.Exists(missing));
        var vault = new KeyVault(missing);
        Assert.False(vault.Exists);
        Assert.Null(vault.Load());
        vault.Clear();
        Assert.False(Directory.Exists(missing));
    }
}
