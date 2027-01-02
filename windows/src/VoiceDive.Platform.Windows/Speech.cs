using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Speech.AudioFormat;
using System.Speech.Recognition;
using System.Speech.Synthesis;

namespace VoiceDive.Platform.Windows;

public sealed record Utterance(string Text, double Start, double End, bool FromMicrophone);
public interface ISpeechRecognizer : IDisposable
{
    event Action<Utterance>? Recognized;
    void Start();
    void Accept(float[] samples, double endTime);
    void Stop();
}

public interface IAudioRecognizer : ISpeechRecognizer
{
    event Action? Failed;
}

public interface IVoiceprintVerifier
{
    bool Enrolled { get; }
    ValueTask<bool> AcceptAsync(ReadOnlyMemory<float> window, CancellationToken cancellationToken);
}

/// <summary>No biometric model or enrollment in milestone 1. This is never an authorization decision.</summary>
public sealed class NoVoiceprint : IVoiceprintVerifier
{
    public bool Enrolled => false;
    public ValueTask<bool> AcceptAsync(ReadOnlyMemory<float> window, CancellationToken cancellationToken)
        => ValueTask.FromResult(true);
}

public sealed class TextRecognizer : ISpeechRecognizer
{
    private bool listening;
    public event Action<Utterance>? Recognized;
    public void Start() => listening = true;
    public void Stop() => listening = false;
    public void Accept(float[] samples, double endTime) { }
    public void Submit(string text)
    {
        if (listening && !string.IsNullOrWhiteSpace(text))
            Recognized?.Invoke(new(text.Trim(), AudioClock.Now, AudioClock.Now, false));
    }
    public void Dispose() => Stop();
}

/// <summary>Bounded in-memory PCM16 stream for local Windows Speech. No files or cloud dictation.</summary>
internal sealed class PcmPipe : Stream
{
    private readonly BlockingCollection<byte[]> buffers = new(48);
    private byte[]? current;
    private int offset;
    private long consumed;
    public bool WriteSamples(ReadOnlySpan<float> samples)
    {
        if (samples.IsEmpty) return !buffers.IsAddingCompleted;
        var bytes = new byte[samples.Length * 2];
        for (int i = 0; i < samples.Length; i++)
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(2 * i),
                float.IsFinite(samples[i]) ? (short)Math.Clamp(MathF.Round(samples[i] * 32768f), short.MinValue, short.MaxValue) : (short)0);
        try { return buffers.TryAdd(bytes); }
        catch (InvalidOperationException) { return false; }
    }
    public override int Read(byte[] buffer, int start, int count)
    {
        ValidateBufferArguments(buffer, start, count);
        // The SAPI IStream consumer treats a short read as end-of-stream. Collect
        // whole requests across WASAPI callbacks, unless Complete wakes the reader.
        int read = 0;
        while (read < count)
        {
            if (current == null || offset == current.Length)
            {
                if (!buffers.TryTake(out current, Timeout.Infinite)) break;
                offset = 0;
            }
            int n = Math.Min(count - read, current.Length - offset);
            Buffer.BlockCopy(current, offset, buffer, start + read, n);
            offset += n;
            read += n;
        }
        Interlocked.Add(ref consumed, read);
        return read;
    }
    public void Complete() { if (!buffers.IsAddingCompleted) buffers.CompleteAdding(); }
    protected override void Dispose(bool disposing) { if (disposing) Complete(); base.Dispose(disposing); }
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override void Flush() { }
    // System.Speech's SpStreamWrapper reads Length and Position during setup, even
    // for non-seekable live PCM. A completed, drained queue signals EOF via Read.
    public override long Length => long.MaxValue;
    public override long Position { get => Interlocked.Read(ref consumed); set => throw new NotSupportedException(); }
    public override long Seek(long offset, SeekOrigin origin)
    {
        // SAPI also probes the current cursor via IStream::Seek(0, CUR).
        long position = Position;
        if (origin == SeekOrigin.Current && offset == 0 || origin == SeekOrigin.Begin && offset == position)
            return position;
        throw new NotSupportedException();
    }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

public sealed class WindowsRecognizer : IAudioRecognizer
{
    private SpeechRecognitionEngine? engine;
    private PcmPipe? pipe;
    private double first = double.NaN;
    public event Action<Utterance>? Recognized;
    public event Action? Failed;
    internal long ConsumedBytes => Volatile.Read(ref pipe)?.Position ?? 0;
    public string CultureName { get; private set; } = "";
    public TimeSpan Pause { get; init; } = TimeSpan.FromMilliseconds(650);
    public void Start()
    {
        Stop();
        var all = SpeechRecognitionEngine.InstalledRecognizers();
        var choice = all.FirstOrDefault(x => x.Culture.Name == "zh-CN")
            ?? all.FirstOrDefault(x => x.Culture.TwoLetterISOLanguageName == "zh")
            ?? all.FirstOrDefault(x => x.Culture.Name == CultureInfo.CurrentUICulture.Name)
            ?? all.FirstOrDefault();
        if (choice == null) throw new NotSupportedException("没有可用的 Windows 离线语音包。");
        var local = new SpeechRecognitionEngine(choice);
        engine = local;
        CultureName = choice.Culture.DisplayName;
        try
        {
            first = double.NaN;
            pipe = new PcmPipe();
            local.LoadGrammar(new DictationGrammar());
            local.EndSilenceTimeout = TimeSpan.FromMilliseconds(Math.Clamp(Pause.TotalMilliseconds, 150, 5000));
            local.EndSilenceTimeoutAmbiguous = local.EndSilenceTimeout;
            local.SpeechRecognized += (_, e) =>
            {
                if (engine != local || e.Result.Confidence < .35 || string.IsNullOrWhiteSpace(e.Result.Text)) return;
                var audio = e.Result.Audio;
                var start = first + audio.AudioPosition.TotalSeconds;
                var end = start + audio.Duration.TotalSeconds;
                if (double.IsFinite(start) && end > start) Recognized?.Invoke(new(e.Result.Text, start, end, true));
            };
            local.RecognizeCompleted += (_, e) => { if (engine == local && !e.Cancelled) Failed?.Invoke(); };
            local.SetInputToAudioStream(pipe, new SpeechAudioFormatInfo(16000, AudioBitsPerSample.Sixteen, AudioChannel.Mono));
            local.RecognizeAsync(RecognizeMode.Multiple);
        }
        catch { Stop(); throw; }
    }
    public void Accept(float[] samples, double endTime)
    {
        if (samples.Length == 0 || !double.IsFinite(endTime)) return;
        if (double.IsNaN(first)) first = endTime - (double)samples.Length / AudioRing.Rate;
        if (pipe?.WriteSamples(samples) == false) Failed?.Invoke();
    }
    public void Stop()
    {
        var old = Interlocked.Exchange(ref engine, null);
        var input = Interlocked.Exchange(ref pipe, null);
        input?.Complete();
        try { old?.RecognizeAsyncCancel(); }
        catch (InvalidOperationException) { }
        finally { old?.Dispose(); input?.Dispose(); }
    }
    public void Dispose() => Stop();
}

public sealed class LocalVoice : IDisposable
{
    private readonly object sync = new();
    private SpeechSynthesizer? speaker;
    private bool disposed;
    public bool Warm()
    {
        lock (sync)
        {
            if (disposed) return false;
            if (speaker != null) return true;
            try
            {
                speaker = new SpeechSynthesizer();
                var available = speaker.GetInstalledVoices().Where(x => x.Enabled).Select(x => x.VoiceInfo).ToArray();
                var voice = available.FirstOrDefault(x => x.Culture.TwoLetterISOLanguageName == "zh") ?? available.First();
                speaker.SelectVoice(voice.Name);
                speaker.SetOutputToDefaultAudioDevice();
                return true;
            }
            catch { speaker?.Dispose(); speaker = null; return false; }
        }
    }
    public void Say(string text)
    {
        lock (sync)
        {
            if (string.IsNullOrWhiteSpace(text) || !Warm()) return;
            try { speaker!.SpeakAsyncCancelAll(); speaker.SpeakAsync(text[..Math.Min(650, text.Length)]); }
            catch (InvalidOperationException) { }
        }
    }
    public void Stop()
    {
        lock (sync) { try { speaker?.SpeakAsyncCancelAll(); } catch (InvalidOperationException) { } }
    }
    public void Dispose()
    {
        lock (sync) { disposed = true; Stop(); speaker?.Dispose(); speaker = null; }
    }
}
