namespace VoiceDive.Platform.Windows;

/// <summary>Invoked only by the explicit enrollment action, never by a recognition session.</summary>
internal static class VoiceprintRecorder
{
    internal const int Seconds = 15, Capacity = Seconds * AudioRing.Rate;

    // The caller owns and zeroes the destination on success, cancellation and device failure.
    public static async Task<int> RecordAsync(float[] destination, IProgress<double> progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var mic = new Microphone(new AudioRing(1));
        var complete = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int position = 0;
        mic.Frame += Copy;
        mic.Disconnected += () => complete.TrySetException(new InvalidOperationException("麦克风已断开。"));
        void Copy(float[] block, double _)
        {
            int length = Math.Min(destination.Length - position, block.Length);
            if (length <= 0) return;
            block.AsSpan(0, length).CopyTo(destination.AsSpan(position));
            position += length;
            if (position == destination.Length) complete.TrySetResult();
            else progress.Report(position / (double)destination.Length);
        }

        progress.Report(0);
        mic.Start();
        try
        {
            try { await complete.Task.WaitAsync(TimeSpan.FromSeconds(Seconds), token).ConfigureAwait(false); }
            catch (TimeoutException) { /* Hardware can deliver a final partial frame. */ }
        }
        finally { mic.Stop(); }
        token.ThrowIfCancellationRequested();
        progress.Report(1);
        return position;
    }
}
