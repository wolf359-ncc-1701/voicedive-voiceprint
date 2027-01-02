using SherpaOnnx;

namespace VoiceDive.Platform.Windows;

/// <summary>One idle CPU model per controller. Every command owns a fresh stream and verifies all files.</summary>
public sealed class SpeechModelCache : IDisposable
{
    private readonly object sync = new();
    private Idle? idle;
    private int generation;
    private bool disposed;
    internal bool HasIdleModel { get { lock (sync) return idle != null; } }

    private sealed record Idle(AsrModel Model, double Pause, OnlineRecognizer Engine)
    {
        public Timer? Expiry { get; set; }
    }

    public SherpaRecognizer Create(AsrModel model, double pause) => new(model, pause, Acquire);

    private IStreamDecoder Acquire(AsrModel model, double pause)
    {
        int version;
        Idle? previous;
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            version = generation;
            previous = Take();
        }

        OnlineRecognizer? engine = previous?.Engine;
        if (previous != null && (!ReferenceEquals(previous.Model, model) || previous.Pause != pause))
        {
            engine!.Dispose();
            engine = null;
        }
        engine ??= ZipformerDecoder.Load(model, pause);
        return new ZipformerDecoder(engine, released => Return(version, new(model, pause, released)));
    }

    private Idle? Take()
    {
        var item = idle;
        idle = null;
        item?.Expiry?.Dispose();
        return item;
    }

    private void Return(int version, Idle item)
    {
        lock (sync)
        {
            if (!disposed && generation == version && idle == null)
            {
                idle = item;
                item.Expiry = new Timer(_ => Expire(item), null, TimeSpan.FromMinutes(2), Timeout.InfiniteTimeSpan);
                return;
            }
        }
        item.Engine.Dispose();
    }

    private void Expire(Idle item)
    {
        lock (sync)
        {
            if (!ReferenceEquals(item, idle)) return;
            Take();
        }
        item.Engine.Dispose();
    }

    // A late return after a settings change or shutdown must never repopulate the cache.
    public void Clear() => Invalidate(false);
    public void Dispose() => Invalidate(true);
    private void Invalidate(bool shutdown)
    {
        Idle? previous;
        lock (sync)
        {
            disposed |= shutdown;
            generation++;
            previous = Take();
        }
        previous?.Engine.Dispose();
    }
}
