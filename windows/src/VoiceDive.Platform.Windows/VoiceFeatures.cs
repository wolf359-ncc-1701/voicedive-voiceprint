using System.IO;

namespace VoiceDive.Platform.Windows;

internal interface IVoiceEmbedder : IDisposable
{
    float[] Embed(float[] samples);
}

/// <summary>All times refer to 16 kHz mono audio. Keep raw and expanded activity separate.</summary>
internal static class VoiceFeatures
{
    internal const int Dimension = 192;
    private const int Frame = 320, Hangover = 3, Rate = AudioRing.Rate;
    internal const int MinimumLive = 16 * Rate / 100, MinimumEmbed = 36 * Rate / 100, Context = 42 * Rate / 100;

    internal readonly record struct SpanInfo(float[] Voiced, int Active, int First, int Last) : IDisposable
    {
        public void Dispose() => Array.Clear(Voiced);
    }

    internal static SpanInfo Detect(ReadOnlySpan<float> input, float minimumGate)
    {
        int count = input.Length / Frame;
        var empty = new SpanInfo([], 0, 0, 0);
        if (count == 0) return empty;
        var energy = new float[count];
        var sorted = new float[count];
        try
        {
            for (int i = 0; i < count; i++)
            {
                double power = 0;
                foreach (float sample in input.Slice(i * Frame, Frame))
                {
                    if (!float.IsFinite(sample)) throw new InvalidDataException("无效音频帧。");
                    power += sample * (double)sample;
                }
                energy[i] = (float)Math.Sqrt(power / Frame);
            }
            energy.CopyTo(sorted, 0);
            Array.Sort(sorted);
            float noise = sorted[count / 10], peak = sorted[^1];
            if (peak < minimumGate || peak < noise * 1.6f) return empty;
            float gate = Math.Min(peak * .5f, Math.Max(minimumGate, Math.Max(peak * .055f, noise * 2.3f)));
            var keep = new bool[count];
            int active = 0;
            for (int i = 0; i < count; i++)
            {
                if (energy[i] < gate) continue;
                active += Frame;
                int low = Math.Max(0, i - Hangover), high = Math.Min(count, i + Hangover + 1);
                Array.Fill(keep, true, low, high - low);
            }
            if (active == 0) return empty;
            var voiced = new float[keep.Count(x => x) * Frame];
            int at = 0, first = Array.IndexOf(keep, true), last = Array.LastIndexOf(keep, true);
            for (int i = first; i <= last; i++)
            {
                if (!keep[i]) continue;
                input.Slice(i * Frame, Frame).CopyTo(voiced.AsSpan(at));
                at += Frame;
            }
            return new(voiced, active, first * Frame, (last + 1) * Frame);
        }
        finally { Array.Clear(energy); Array.Clear(sorted); }
    }

    // A short word needs real surrounding sound, not repeated syllables or synthetic silence.
    internal static float[]? Candidate(ReadOnlySpan<float> input)
    {
        var span = Detect(input, .0008f);
        if (span.Active >= MinimumLive && span.Voiced.Length >= MinimumEmbed) return span.Voiced;
        using (span)
        {
            if (span.Active < MinimumLive || input.Length < MinimumEmbed) return null;
            int mid = (span.First + span.Last) / 2;
            int start = Math.Max(0, Math.Min(input.Length - Context, mid - Context / 2));
            int count = Math.Min(input.Length - start, Math.Max(Context, span.Last - span.First));
            return input.Slice(start, count).ToArray();
        }
    }

    internal static void Normalize(Span<float> vector)
    {
        if (vector.Length != Dimension) throw new InvalidDataException("声纹维度无效。");
        double squares = 0;
        foreach (float item in vector) squares += item * (double)item;
        double norm = Math.Sqrt(squares);
        if (!double.IsFinite(norm) || norm <= 1e-8) throw new InvalidDataException("声纹向量无效。");
        for (int i = 0; i < vector.Length; i++) vector[i] = (float)(vector[i] / norm);
    }

    internal static float Cosine(ReadOnlySpan<float> normalized, ReadOnlySpan<float> profile)
    {
        if (normalized.Length != Dimension || profile.Length != Dimension) throw new InvalidDataException();
        double sum = 0;
        for (int i = 0; i < Dimension; i++) sum += normalized[i] * (double)profile[i];
        if (!double.IsFinite(sum)) throw new InvalidDataException();
        return (float)Math.Clamp(sum, -1, 1);
    }
}
