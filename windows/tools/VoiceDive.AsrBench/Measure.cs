using System.Diagnostics;
using System.IO;
using System.Text;
using VoiceDive.Platform.Windows;

namespace VoiceDive.AsrBench;

internal sealed record Sample(string Reference, string Transcript, int Expected, int Finals, int GapMs,
    int Errors, double? StableMs, double? EndpointMs, double StartMs, double AudioSeconds, double DecodeMs,
    int ValidSlices);
internal sealed record Result(string Id, string Name, string Kind, double FirstStartMs, double PeakMiB,
    Sample[] Singles, Sample[] Sequences);

internal static class Measure
{
    public const double Pause = .65;

    public static async Task<Result> RunAsync(AsrModel model)
    {
        using var input = new BinaryReader(Console.OpenStandardInput());
        var clips = Corpus.Read(input);
        try
        {
            var status = await model.CheckAsync();
            if (!status.Ready) throw new InvalidOperationException(status.Message);
            using var cache = new SpeechModelCache();
            var warm = Stream(cache, model, clips, [5], 0);
            var singles = Enumerable.Range(0, Corpus.Commands.Length)
                .Select(i => Stream(cache, model, clips, [i], 0)).ToArray();
            var sequences = new List<Sample>();
            foreach (int gap in new[] { 180, 1300 })
            {
                sequences.Add(Stream(cache, model, clips, [5, 6, 7], gap));
                sequences.Add(Stream(cache, model, clips, [3, 3, 4], gap));
            }
            using var self = Process.GetCurrentProcess();
            var peak = self.PeakWorkingSet64 / 1048576d;
            return new(model.Id, model.Name, model.Kind, warm.StartMs, peak, singles, sequences.ToArray());
        }
        finally { foreach (var clip in clips) Array.Clear(clip); }
    }

    private static Sample Stream(SpeechModelCache cache, AsrModel model, float[][] clips, int[] ids, int gapMs)
    {
        const double origin = 100; // Deliberately nonzero to detect mistaken stream-relative timestamps.
        var audio = Corpus.Join(ids.Select(i => clips[i]), gapMs, out int speechEnd);
        var reference = Normalize(string.Concat(ids.Select(i => Corpus.Commands[i])));
        var ring = new AudioRing();
        var finals = new List<string>();
        var partials = new List<(string Text, double Time)>();
        int slices = 0;
        double? endpoint = null;
        double cursor = origin;
        bool failed = false;
        long decode = 0;
        var begin = Stopwatch.GetTimestamp();
        using var engine = cache.Create(model, Pause);
        engine.Failed += () => failed = true;
        engine.Partial += (text, time) =>
        {
            if (!double.IsFinite(time) || time < origin - .001 || time > cursor + .001)
                throw new InvalidDataException("增量结果超出已送入的音频区间。");
            partials.Add((Normalize(text), time));
        };
        engine.Recognized += phrase =>
        {
            if (!phrase.FromMicrophone || !double.IsFinite(phrase.Start + phrase.End) ||
                phrase.Start < origin - .001 || phrase.Start >= phrase.End || phrase.End > cursor + .001)
                throw new InvalidDataException($"无效的语句时间戳 {phrase.Start:F3}–{phrase.End:F3}，当前时钟 {cursor:F3}。");
            var sliced = ring.Slice(phrase.Start, phrase.End, pad: false);
            if (sliced.Any(value => Math.Abs(value) >= .005)) slices++;
            Array.Clear(sliced);
            finals.Add(Normalize(phrase.Text));
            endpoint = cursor;
        };

        try
        {
            engine.Start();
            var startMs = Stopwatch.GetElapsedTime(begin).TotalMilliseconds;
            for (int offset = 0; offset < audio.Length; offset += Corpus.Frame)
            {
                var block = audio.AsSpan(offset, Corpus.Frame).ToArray();
                cursor = origin + (offset + Corpus.Frame) / (double)Corpus.Rate;
                ring.Append(block, cursor);
                var t = Stopwatch.GetTimestamp();
                engine.AcceptForBenchmark(block, cursor);
                decode += Stopwatch.GetTimestamp() - t;
                Array.Clear(block);
                if (failed) throw new InvalidOperationException("流式识别器报告失败。");
            }
            string transcript = string.Concat(finals);
            double end = origin + speechEnd / (double)Corpus.Rate;
            double? stable = null;
            if (finals.Count == 1 && transcript.Length > 0)
            {
                // Earliest member of the uninterrupted suffix equal to the final hypothesis.
                for (int i = partials.Count - 1; i >= 0; i--)
                {
                    if (partials[i].Text.Length == 0 && stable == null) continue;
                    if (partials[i].Text != transcript) break;
                    stable = (partials[i].Time - end) * 1000;
                }
            }
            return new(reference, string.Join(" / ", finals), gapMs > Pause * 1000 ? ids.Length : 1,
                finals.Count, gapMs, Edits(reference, transcript), stable, (endpoint - end) * 1000,
                startMs, audio.Length / (double)Corpus.Rate, decode * 1000d / Stopwatch.Frequency, slices);
        }
        finally { engine.Stop(); ring.Clear(); Array.Clear(audio); }
    }

    private static string Normalize(string text) =>
        string.Concat(text.Normalize(NormalizationForm.FormKC).Where(char.IsLetterOrDigit)).ToLowerInvariant();

    // The test set consists entirely of BMP Mandarin characters. Extra symbols
    // in recognition outputs are counted, not silently aligned out.
    internal static int Edits(string a, string b)
    {
        var row = Enumerable.Range(0, a.Length + 1).ToArray();
        for (int j = 1; j <= b.Length; j++)
        {
            int previous = row[0];
            row[0] = j;
            for (int i = 1; i <= a.Length; i++)
            {
                int replace = previous + (a[i - 1] == b[j - 1] ? 0 : 1);
                previous = row[i];
                row[i] = Math.Min(replace, Math.Min(row[i] + 1, row[i - 1] + 1));
            }
        }
        return row[^1];
    }
}
