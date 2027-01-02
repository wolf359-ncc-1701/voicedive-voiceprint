using System.IO;

namespace VoiceDive.Platform.Windows.Tests;

public sealed class VoiceFeaturesTests
{
    private static float[] Speech(int length, int start, int frames, float level = .2f)
    {
        var audio = new float[length * 320];
        Array.Fill(audio, level, start * 320, frames * 320);
        return audio;
    }

    [Fact]
    public void DilationKeepsThreeFramesOnBothSidesButCountsOnlyTheOriginalSpeech()
    {
        var audio = Speech(60, 8, 10);
        Array.Fill(audio, .1f, 38 * 320, 5 * 320);
        using var span = VoiceFeatures.Detect(audio, .0008f);
        Assert.Equal(15 * 320, span.Active);
        Assert.Equal(5 * 320, span.First);
        Assert.Equal(46 * 320, span.Last);
        Assert.Equal(27 * 320, span.Voiced.Length);
        Assert.Equal(audio[(5 * 320)..(21 * 320)].Concat(audio[(35 * 320)..(46 * 320)]), span.Voiced);
        span.Dispose();
        Assert.True(Array.TrueForAll(span.Voiced, v => v == 0));
    }

    [Fact]
    public void MinimumGateIsLowerForEnrollmentAndNoiseIsAdaptive()
    {
        var soft = Speech(55, 7, 12, .0006f);
        using var live = VoiceFeatures.Detect(soft, .0008f);
        using var enrollment = VoiceFeatures.Detect(soft, .00045f);
        Assert.Equal(0, live.Active);
        Assert.Equal(12 * 320, enrollment.Active);
        var hum = Enumerable.Repeat(.02f, 60 * 320).ToArray();
        Array.Fill(hum, .029f, 10 * 320, 30 * 320);
        using var steady = VoiceFeatures.Detect(hum, .0008f);
        Assert.Empty(steady.Voiced);
        Array.Fill(hum, .18f, 20 * 320, 10 * 320);
        using var speech = VoiceFeatures.Detect(hum, .0008f);
        Assert.Equal(10 * 320, speech.Active);
    }

    [Fact]
    public void GateUsesPeakFractionAndDiscardsPartialTrailingFrames()
    {
        var audio = Speech(50, 12, 10, .5f);
        Array.Fill(audio, .026f, 320, 320 * 5);
        Array.Fill(audio, .028f, 320 * 30, 320 * 3);
        using var span = VoiceFeatures.Detect([.. audio, 1f, 1f], .0008f);
        Assert.Equal(13 * 320, span.Active);
        Assert.Equal(36 * 320, span.Last);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(2, 0)]
    [InlineData(20, 4320)]
    [InlineData(42, 9280)]
    public void Exactly160msUses420msOfRealContextClampedAtTheEdges(int start, int offset)
    {
        var audio = Speech(50, start, 8);
        for (int i = 0; i < audio.Length; i++) audio[i] += i / 200_000_000f;
        var candidate = VoiceFeatures.Candidate(audio);
        Assert.NotNull(candidate);
        Assert.Equal(6720, candidate.Length);
        Assert.Equal(audio[offset..(offset + 6720)], candidate);
    }

    [Fact]
    public void ShortWordsNeedRealSurroundingSamplesAndAtLeastEightActiveFrames()
    {
        Assert.Null(VoiceFeatures.Candidate(Speech(70, 20, 7)));
        Assert.Null(VoiceFeatures.Candidate(Speech(17, 4, 8)));
        Assert.Null(VoiceFeatures.Candidate(new float[16000]));
        Assert.Null(VoiceFeatures.Candidate([]));
        Assert.Equal(5760, VoiceFeatures.Candidate(Speech(18, 5, 8))!.Length);
        Assert.Equal(32 * 320, VoiceFeatures.Candidate(Speech(50, 10, 26))!.Length);
        var bad = Speech(50, 10, 15);
        bad[0] = float.NaN;
        Assert.Throws<InvalidDataException>(() => VoiceFeatures.Candidate(bad));
    }

    [Fact]
    public void NormalizationAndCosineEnforceFinite192DimensionalVectors()
    {
        var a = new float[192];
        var b = new float[192];
        a[0] = 3; a[1] = 4; b[0] = -17;
        VoiceFeatures.Normalize(a);
        VoiceFeatures.Normalize(b);
        Assert.Equal(.6f, a[0], 5);
        Assert.Equal(1f, VoiceFeatures.Cosine(a, a), 5);
        Assert.Equal(-.6f, VoiceFeatures.Cosine(a, b), 5);
        Assert.Throws<InvalidDataException>(() => VoiceFeatures.Normalize(new float[192]));
        Assert.Throws<InvalidDataException>(() => VoiceFeatures.Normalize(new float[191]));
        Assert.Throws<InvalidDataException>(() => VoiceFeatures.Cosine(a, new float[193]));
        a[5] = float.PositiveInfinity;
        Assert.Throws<InvalidDataException>(() => VoiceFeatures.Normalize(a));
        a[5] = float.NaN;
        Assert.Throws<InvalidDataException>(() => VoiceFeatures.Normalize(a));
    }
}
