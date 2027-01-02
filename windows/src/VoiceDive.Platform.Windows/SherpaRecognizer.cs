using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using SherpaOnnx;

[assembly: InternalsVisibleTo("VoiceDive.AsrBench")]

namespace VoiceDive.Platform.Windows;

/// <summary>Streams a single mono 16 kHz clock domain. No audio leaves this process.</summary>
public sealed class SherpaRecognizer : IAudioRecognizer
{
    private readonly AsrModel model;
    private readonly double pause;
    private readonly object lifecycle = new();
    private readonly Func<AsrModel, double, IStreamDecoder> create;
    private Session? current;
    private bool disposed;
    public event Action<Utterance>? Recognized;
    public event Action<string, double>? Partial;
    public event Action? Failed;

    public SherpaRecognizer(AsrModel model, double pauseSeconds = .65)
        : this(model, pauseSeconds, static (m, p) => new ZipformerDecoder(m, p)) { }

    internal SherpaRecognizer(AsrModel model, double pauseSeconds, Func<AsrModel, double, IStreamDecoder> create)
    {
        this.model = model;
        pause = SpeechInput.Pause(pauseSeconds);
        this.create = create;
    }

    public void Start() => Start(CancellationToken.None);

    internal void Start(CancellationToken token)
    {
        lock (lifecycle)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            StopCore();
            token.ThrowIfCancellationRequested();
            var check = model.CheckForUseAsync(token).GetAwaiter().GetResult();
            if (!check.Ready) throw new ModelUnavailableException(check.Message);
            token.ThrowIfCancellationRequested();
            var decoder = create(model, pause);
            if (token.IsCancellationRequested) { decoder.Dispose(); token.ThrowIfCancellationRequested(); }
            var session = new Session(this, decoder);
            Volatile.Write(ref current, session);
            session.Run();
        }
    }

    public void Accept(float[] samples, double endTime) => Volatile.Read(ref current)?.Post(samples, endTime);

    // The benchmark measures decode time without waiting on the real-time input queue.
    internal void AcceptForBenchmark(float[] samples, double endTime) =>
        (Volatile.Read(ref current) ?? throw new InvalidOperationException()).Process(samples, endTime);

    private void StopCore() => Interlocked.Exchange(ref current, null)?.Close();
    public void Stop() { lock (lifecycle) StopCore(); }
    public void Dispose() { lock (lifecycle) { disposed = true; StopCore(); } }

    private sealed class Session(SherpaRecognizer owner, IStreamDecoder decoder)
    {
        private readonly record struct Frame(float[] Samples, double End);
        private readonly Channel<Frame> queue = Channel.CreateBounded<Frame>(new BoundedChannelOptions(64)
        {
            SingleReader = true, SingleWriter = false, AllowSynchronousContinuations = false,
            FullMode = BoundedChannelFullMode.Wait
        });
        private readonly object native = new();
        private readonly SpeechSpan span = new();
        private int closed;
        private string partial = "";
        private bool Active => Volatile.Read(ref closed) == 0 && ReferenceEquals(Volatile.Read(ref owner.current), this);

        public void Run() => _ = Task.Run(DrainAsync);

        public void Post(float[] samples, double end)
        {
            if (!Active || samples.Length == 0) return;
            if (samples.Length > AudioRing.Rate || !double.IsFinite(end)) { Fail(); return; }
            // WASAPI owns its input buffer. Bound pending audio; never drop a word and run the remainder.
            var copy = samples.AsSpan().ToArray();
            if (queue.Writer.TryWrite(new(copy, end))) return;
            Array.Clear(copy);
            Fail();
        }

        private async Task DrainAsync()
        {
            try
            {
                await foreach (var frame in queue.Reader.ReadAllAsync().ConfigureAwait(false))
                {
                    try { if (Active) Process(frame.Samples, frame.End); }
                    finally { Array.Clear(frame.Samples); }
                }
            }
            catch (Exception) { Fail(); }
            finally
            {
                queue.Writer.TryComplete();
                while (queue.Reader.TryRead(out var rest)) Array.Clear(rest.Samples);
            }
        }

        internal void Process(float[] samples, double end)
        {
            if (samples.Length == 0 || !Active) return;
            string? changed = null;
            Utterance? phrase = null;
            lock (native)
            {
                if (!Active) return;
                span.Add(samples, end);
                var step = decoder.Feed(samples);
                if (step is null) return;
                var text = step.Value.Text.Trim();
                if (text != partial) { partial = text; changed = text; }
                if (step.Value.Endpoint)
                {
                    if (text.Length > 0) phrase = span.Complete(text);
                    decoder.Reset();
                    span.Clear();
                    partial = "";
                }
            }
            if (Active && changed != null) owner.Partial?.Invoke(changed, end);
            if (Active && phrase != null) owner.Recognized?.Invoke(phrase);
        }

        private void Fail()
        {
            if (Interlocked.Exchange(ref closed, 1) != 0) return;
            queue.Writer.TryComplete();
            if (ReferenceEquals(Volatile.Read(ref owner.current), this)) owner.Failed?.Invoke();
        }

        public void Close()
        {
            Interlocked.Exchange(ref closed, 1);
            queue.Writer.TryComplete();
            // Never free native handles until the in-flight decode has left the critical section.
            lock (native) decoder.Dispose();
        }
    }
}

internal sealed class ModelUnavailableException(string message) : Exception(message);

internal readonly record struct DecoderStep(string Text, bool Endpoint);
internal interface IStreamDecoder : IDisposable
{
    DecoderStep? Feed(float[] samples);
    void Reset();
}

/// <summary>Align speech to microphone time, excluding trailing endpoint silence and decode latency.
/// Inspect 10 ms energy windows, never store the waveform. Timestamp discontinuities abort the command.</summary>
internal sealed class SpeechSpan
{
    private double first = double.NaN, last = double.NaN, start = double.NaN, stop;
    public void Add(ReadOnlySpan<float> samples, double end)
    {
        const int rate = AudioRing.Rate, hop = rate / 100;
        var begin = end - samples.Length / (double)rate;
        if (!double.IsFinite(end) || end < last || begin - last > .5)
            throw new InvalidDataException("音频时间不连续。");
        if (double.IsNaN(first)) first = begin;
        last = end;
        for (int i = 0; i < samples.Length; i += hop)
        {
            double power = 0;
            int count = Math.Min(hop, samples.Length - i);
            foreach (var sample in samples.Slice(i, count))
            {
                if (!float.IsFinite(sample)) throw new InvalidDataException("无效音频帧。");
                power += sample * sample;
            }
            if (power < count * .0015 * .0015) continue;
            if (double.IsNaN(start)) start = Math.Max(first, begin + i / (double)rate);
            stop = begin + (i + count) / (double)rate;
        }
    }

    public Utterance? Complete(string text)
    {
        if (double.IsNaN(start) || stop <= start || string.IsNullOrWhiteSpace(text)) return null;
        return new(text, start, Math.Min(stop, last), true);
    }

    public void Clear() { first = last = start = double.NaN; stop = 0; }
}

internal sealed class ZipformerDecoder : IStreamDecoder
{
    private readonly OnlineRecognizer engine;
    private readonly OnlineStream stream;
    private readonly Action<OnlineRecognizer>? release;
    private bool faulted;

    public ZipformerDecoder(AsrModel model, double pause) : this(Load(model, pause), null) { }

    internal ZipformerDecoder(OnlineRecognizer engine, Action<OnlineRecognizer>? release)
    {
        this.engine = engine;
        this.release = release;
        try { stream = engine.CreateStream(); }
        catch { engine.Dispose(); throw; }
    }

    internal static OnlineRecognizer Load(AsrModel model, double pause)
    {
        if (RuntimeInformation.ProcessArchitecture != Architecture.X64 || model.Kind != "transducer")
            throw new PlatformNotSupportedException();
        SherpaRuntime.EnsureLoaded();
        var config = new OnlineRecognizerConfig
        {
            EnableEndpoint = 1,
            Rule1MinTrailingSilence = (float)Math.Max(2.4, pause + .5),
            Rule2MinTrailingSilence = (float)pause,
            Rule3MinUtteranceLength = 20,
            DecodingMethod = "greedy_search"
        };
        config.FeatConfig.SampleRate = AudioRing.Rate;
        config.FeatConfig.FeatureDim = 80;
        config.ModelConfig.Provider = "cpu";
        config.ModelConfig.NumThreads = 2;
        config.ModelConfig.Transducer.Encoder = model.EncoderPath;
        config.ModelConfig.Transducer.Decoder = model.DecoderPath;
        config.ModelConfig.Transducer.Joiner = model.JoinerPath;
        config.ModelConfig.Tokens = model.TokensPath;
        return new OnlineRecognizer(config);
    }

    public DecoderStep? Feed(float[] samples)
    {
        try
        {
            stream.AcceptWaveform(AudioRing.Rate, samples);
            if (!engine.IsReady(stream)) return null;
            do { engine.Decode(stream); } while (engine.IsReady(stream));
            return new(engine.GetResult(stream).Text, engine.IsEndpoint(stream));
        }
        catch { faulted = true; throw; }
    }

    public void Reset()
    {
        try { engine.Reset(stream); }
        catch { faulted = true; throw; }
    }
    public void Dispose()
    {
        try { stream.Dispose(); }
        catch { engine.Dispose(); throw; }
        if (release == null || faulted) engine.Dispose();
        else release(engine);
    }
}
