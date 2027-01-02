using System.Buffers.Binary;
using System.Diagnostics;
using NAudio.CoreAudioApi;
using NAudio.Dsp;
using NAudio.Wave;

namespace VoiceDive.Platform.Windows;

/// <summary>Monotonic seconds shared by capture, recognition and speaker verification.</summary>
public static class AudioClock
{
    public static double Now => (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency;
}

// WASAPI callbacks can be delivered in bursts. Anchor the first one to AudioClock and
// advance both the ring and the recognizer by sample count, never by scheduler jitter.
internal sealed class CaptureTimeline
{
    private double origin = double.NaN;
    private long count;
    public double Advance(int samples, double now)
    {
        if (samples <= 0 || !double.IsFinite(now)) throw new ArgumentOutOfRangeException();
        if (double.IsNaN(origin)) origin = now - samples / (double)AudioRing.Rate;
        count += samples;
        double end = origin + count / (double)AudioRing.Rate;
        if (Math.Abs(now - end) > .5) throw new InvalidOperationException("录音设备时钟中断。");
        return end;
    }
}

public sealed class AudioRing
{
    public const int Rate = 16000;
    private readonly object sync = new();
    private readonly float[] samples;
    private int next, used;
    private double last = double.NaN;
    public AudioRing(int seconds = 12)
    {
        if (seconds is < 1 or > 120) throw new ArgumentOutOfRangeException(nameof(seconds));
        samples = new float[seconds * Rate];
    }
    public int Count { get { lock (sync) return used; } }
    public int Capacity => samples.Length;
    public void Clear()
    {
        lock (sync) { Array.Clear(samples); used = next = 0; last = double.NaN; }
    }
    public void Append(ReadOnlySpan<float> data, double endTime)
    {
        if (data.IsEmpty) return;
        if (!double.IsFinite(endTime)) throw new ArgumentOutOfRangeException(nameof(endTime));
        lock (sync)
        {
            // Never splice audio across capture sessions or long device outages.
            if (!double.IsNaN(last) && (endTime < last || endTime - (double)data.Length / Rate - last > .5))
                Clear();
            if (data.Length > samples.Length) data = data[^samples.Length..];
            var first = Math.Min(data.Length, samples.Length - next);
            data[..first].CopyTo(samples.AsSpan(next));
            data[first..].CopyTo(samples);
            next = (next + data.Length) % samples.Length;
            used = Math.Min(samples.Length, used + data.Length);
            last = endTime;
        }
    }
    public float[] Slice(double start, double end, bool pad = true)
    {
        if (!double.IsFinite(start) || !double.IsFinite(end) || end <= start) return [];
        lock (sync)
        {
            if (used == 0 || start >= last || end <= last - (double)used / Rate) return [];
            var stop = Math.Min(last, end + (pad ? .08 : 0));
            var from = pad ? Math.Min(stop - .45, start > 0 ? start - .20 : stop - 1.2) : start;
            int Age(double t) => (int)Math.Clamp(Math.Round((last - t) * Rate), 0, used);
            var offset = Age(from);
            int length = offset - Age(stop);
            if (length <= 0) return [];
            var result = new float[length];
            int pos = (next - offset + samples.Length) % samples.Length;
            int first = Math.Min(length, samples.Length - pos);
            samples.AsSpan(pos, first).CopyTo(result);
            samples.AsSpan(0, length - first).CopyTo(result.AsSpan(first));
            return result;
        }
    }
}

/// <summary>Preserve resampler phase across irregular WASAPI packet boundaries.</summary>
public sealed class MonoConverter
{
    private readonly WdlResampler? resampler;
    private readonly WaveFormat format;
    private readonly bool floating;
    private long inputFrames, outputFrames;
    public MonoConverter(WaveFormat input)
    {
        format = input is WaveFormatExtensible ext ? ext.ToStandardWaveFormat() : input;
        floating = format.Encoding == WaveFormatEncoding.IeeeFloat && format.BitsPerSample == 32;
        if ((!floating && (format.Encoding != WaveFormatEncoding.Pcm || format.BitsPerSample is not (16 or 24 or 32)))
            || format.Channels < 1 || format.SampleRate is < 8000 or > 384000)
            throw new NotSupportedException("不支持这台输入设备的采样格式。");
        if (format.SampleRate == AudioRing.Rate) return;
        resampler = new WdlResampler();
        resampler.SetMode(true, 2, false);
        resampler.SetFilterParms();
        resampler.SetFeedMode(true);
        resampler.SetRates(format.SampleRate, AudioRing.Rate);
    }

    public float[] Convert(ReadOnlySpan<byte> data)
    {
        int frames = data.Length / format.BlockAlign;
        if (frames == 0) return [];
        int stride = format.BitsPerSample / 8;
        float[] mono;
        int pos = 0;
        if (resampler == null) mono = new float[frames];
        else if (resampler.ResamplePrepare(frames, 1, out mono, out pos) < frames)
            throw new InvalidOperationException("音频包过长。");
        for (int i = 0; i < frames; i++)
        {
            float sum = 0;
            for (int c = 0; c < format.Channels; c++)
            {
                var b = data.Slice(i * format.BlockAlign + c * stride, stride);
                float v = floating ? BinaryPrimitives.ReadSingleLittleEndian(b) : stride switch
                {
                    2 => BinaryPrimitives.ReadInt16LittleEndian(b) / 32768f,
                    3 => ((b[2] << 24) | (b[1] << 16) | (b[0] << 8)) / 2147483648f,
                    _ => BinaryPrimitives.ReadInt32LittleEndian(b) / 2147483648f
                };
                sum += float.IsFinite(v) ? Math.Clamp(v, -1f, 1f) : 0f;
            }
            mono[pos++] = sum / format.Channels;
        }
        if (resampler == null) return mono;
        // Request only complete output frames. Asking WDL for extra frames at integer
        // downsampling ratios rounds each packet up and accumulates clock drift.
        inputFrames += frames;
        int wanted = (int)(inputFrames * AudioRing.Rate / format.SampleRate - outputFrames);
        var output = new float[Math.Max(1, wanted)];
        var n = resampler.ResampleOut(output, 0, frames, wanted, 1);
        outputFrames += n;
        Array.Resize(ref output, n);
        return output;
    }
}

public sealed class Microphone : IDisposable
{
    private WasapiCapture? device;
    private readonly AudioRing ring;
    private readonly object sync = new();
    public event Action<float[], double>? Frame;
    public event Action? Disconnected;
    public Microphone(AudioRing ring) => this.ring = ring;
    public void Start()
    {
        Stop();
        var input = new WasapiCapture();
        try
        {
            var converter = new MonoConverter(input.WaveFormat);
            var timeline = new CaptureTimeline();
            input.DataAvailable += (_, e) =>
            {
                try
                {
                    var block = converter.Convert(e.Buffer.AsSpan(0, e.BytesRecorded));
                    try
                    {
                        lock (sync)
                        {
                            if (device != input || block.Length == 0) return;
                            var end = timeline.Advance(block.Length, AudioClock.Now);
                            ring.Append(block, end);
                            // Subscribers must consume or copy before returning to WASAPI.
                            Frame?.Invoke(block, end);
                        }
                    }
                    finally { Array.Clear(block); }
                }
                catch (Exception) { if (device == input) Disconnected?.Invoke(); }
            };
            input.RecordingStopped += (_, _) => { if (device == input) Disconnected?.Invoke(); };
            lock (sync) device = input;
            input.StartRecording();
        }
        catch { lock (sync) device = null; input.Dispose(); throw; }
    }
    public void Stop()
    {
        WasapiCapture? previous;
        lock (sync) { previous = device; device = null; }
        try { previous?.StopRecording(); }
        finally
        {
            try { previous?.Dispose(); }
            finally { ring.Clear(); }
        }
    }
    public void Dispose() => Stop();
}
