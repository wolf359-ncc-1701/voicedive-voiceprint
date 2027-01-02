namespace VoiceDive.Platform.Windows;

public enum VoiceprintResult { Disabled, Preparing, Ready, Matched, Continuity, Rejected, Unavailable }

/// <summary>Optional interference filter. Never grants permission to perform an action.</summary>
public sealed class CamPlusVoiceprint : IVoiceprintVerifier, IDisposable
{
    private readonly object state = new(), inference = new();
    private readonly VoiceprintStore store;
    private readonly Func<CancellationToken, Task<bool>> check;
    private readonly Func<IVoiceEmbedder> create;
    private readonly Func<float[], IProgress<double>, CancellationToken, Task<int>> record;
    private readonly Func<double> clock;
    private readonly CancellationTokenSource shutdown = new();
    private float[]? profile;
    private float threshold = .55f;
    private double lastMatch = double.NegativeInfinity;
    private bool enabled, disposed, enrolling;
    private int generation;
    private Task<bool>? prepared;
    private IVoiceEmbedder? embedder;
    private VoiceprintResult result;

    public bool Enrolled { get { lock (state) return profile != null; } }
    public bool HasStoredProfile => store.Exists;
    public bool Enabled { get { lock (state) return enabled; } }
    public float Threshold { get { lock (state) return threshold; } }
    public VoiceprintResult Result { get { lock (state) return result; } }

    public CamPlusVoiceprint(string directory)
        : this(directory, async ct => (await CamPlusModel.Cache.CheckForUseAsync(ct).ConfigureAwait(false)).Ready,
            static () => new CamPlusEmbedder(), static () => AudioClock.Now, VoiceprintRecorder.RecordAsync) { }

    internal CamPlusVoiceprint(string directory, Func<CancellationToken, Task<bool>> check,
        Func<IVoiceEmbedder> create, Func<double> clock,
        Func<float[], IProgress<double>, CancellationToken, Task<int>> record)
    {
        store = new VoiceprintStore(directory);
        profile = store.Load();
        this.check = check;
        this.create = create;
        this.clock = clock;
        this.record = record;
    }

    public static float ClampThreshold(float value) => float.IsFinite(value) ? Math.Clamp(value, .30f, .80f) : .55f;

    public void Configure(bool on, float value)
    {
        lock (state)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            threshold = ClampThreshold(value);
            bool next = on && profile != null;
            if (next == enabled) return;
            enabled = next;
            ResetSession();
        }
    }

    private void ResetSession()
    {
        generation++;
        prepared = null;
        lastMatch = double.NegativeInfinity;
        result = VoiceprintResult.Disabled;
    }

    public void Delete()
    {
        lock (state)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            store.Delete();
            if (profile != null) Array.Clear(profile);
            profile = null;
            enabled = false;
            ResetSession();
        }
    }

    // Session start overlaps verification of the local weights and model warm-up with ASR startup.
    // A successful check can be consumed only once. The next session must verify the cache again.
    public Task<bool> PrepareAsync(CancellationToken token)
    {
        lock (state)
        {
            token.ThrowIfCancellationRequested();
            if (disposed || !enabled) return Task.FromResult(false);
            result = VoiceprintResult.Preparing;
            return prepared = PrepareSessionAsync(generation, token);
        }
    }

    private async Task<bool> PrepareSessionAsync(int version, CancellationToken token)
    {
        var ready = await PrepareCoreAsync(token).ConfigureAwait(false);
        lock (state)
        {
            if (version != generation || token.IsCancellationRequested) return false;
            result = ready ? VoiceprintResult.Ready : VoiceprintResult.Unavailable;
            return ready;
        }
    }

    private Task<bool> PrepareCoreAsync(CancellationToken token) => Task.Run(async () =>
    {
        try
        {
            if (!await check(token).ConfigureAwait(false)) return false;
            lock (inference)
            {
                token.ThrowIfCancellationRequested();
                lock (state) if (disposed) return false;
                embedder ??= create();
                return true;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return false; }
        catch (Exception) { return false; }
    });

    private float[] Embed(float[] input, CancellationToken token)
    {
        lock (inference)
        {
            token.ThrowIfCancellationRequested();
            if (embedder == null) throw new InvalidOperationException();
            float[] vector;
            try { vector = embedder.Embed(input); }
            catch { embedder.Dispose(); embedder = null; throw; }
            try
            {
                VoiceFeatures.Normalize(vector);
                token.ThrowIfCancellationRequested();
                return vector;
            }
            catch { Array.Clear(vector); throw; }
        }
    }

    public async ValueTask<bool> AcceptAsync(ReadOnlyMemory<float> window, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        int version;
        Task<bool> warm;
        lock (state)
        {
            if (disposed || !enabled || profile == null) return true;
            version = generation;
            warm = prepared ?? PrepareCoreAsync(cancellationToken);
            prepared = null;
        }

        try
        {
            bool ready = await warm.ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (!ready) return Unavailable(version);
            return await Task.Run(() => Evaluate(window, version, cancellationToken), cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception) { return Unavailable(version); }
    }

    private bool Unavailable(int version)
    {
        lock (state)
        {
            if (generation == version)
            {
                result = VoiceprintResult.Unavailable;
                lastMatch = double.NegativeInfinity;
            }
        }
        return true;
    }

    private bool Evaluate(ReadOnlyMemory<float> window, int version, CancellationToken token)
    {
        float[]? samples = VoiceFeatures.Candidate(window.Span), vector = null;
        try
        {
            if (samples != null) vector = Embed(samples, token);
            token.ThrowIfCancellationRequested();
            lock (state)
            {
                if (disposed || !enabled || profile == null || generation != version) return true;
                double now = clock();
                bool recent = now - lastMatch is >= 0 and < 6;
                if (vector == null)
                {
                    bool pass = !window.IsEmpty && recent;
                    result = pass ? VoiceprintResult.Continuity : VoiceprintResult.Rejected;
                    return pass;
                }
                float required = recent ? Math.Max(.30f, threshold - .04f) : threshold;
                bool match = VoiceFeatures.Cosine(vector, profile) >= required;
                if (match) lastMatch = now;
                result = match ? VoiceprintResult.Matched : VoiceprintResult.Rejected;
                return match;
            }
        }
        finally
        {
            if (samples != null) Array.Clear(samples);
            if (vector != null) Array.Clear(vector);
        }
    }

    public async Task EnrollAsync(IProgress<double> progress, CancellationToken token)
    {
        int version;
        CancellationTokenSource session;
        lock (state)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (enrolling) throw new InvalidOperationException("已经在录入声纹。");
            session = CancellationTokenSource.CreateLinkedTokenSource(token, shutdown.Token);
            enrolling = true;
            version = generation;
        }
        try
        {
            using (session)
            {
                var ct = session.Token;
                ct.ThrowIfCancellationRequested();
                bool ready = await PrepareCoreAsync(ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                if (!ready) throw new InvalidOperationException("声纹模型不可用，请先下载并校验模型。");
                await Task.Run(() => CaptureAndSaveAsync(progress, version, ct), ct).ConfigureAwait(false);
            }
        }
        finally { lock (state) enrolling = false; }
    }

    private async Task CaptureAndSaveAsync(IProgress<double> progress, int version, CancellationToken token)
    {
        float[] recording = new float[VoiceprintRecorder.Capacity];
        float[]? candidate = null;
        try
        {
            int count;
            try { count = await record(recording, progress, token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception) { throw new InvalidOperationException("麦克风不可用或录音中断，请检查设备和权限。"); }
            token.ThrowIfCancellationRequested();
            if (count < AudioRing.Rate * 5 || count > recording.Length)
                throw new InvalidOperationException("录音太短，请检查麦克风后重新录入。");
            using (var span = VoiceFeatures.Detect(recording.AsSpan(0, count), .00045f))
            {
                Array.Clear(recording);
                if (span.Voiced.Length < AudioRing.Rate * 2)
                    throw new InvalidOperationException("有效语音不足两秒，请自然地多说几句。");
                try { candidate = Embed(span.Voiced, token); }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                catch (Exception) { throw new InvalidOperationException("未能提取有效声纹，请重新录入。"); }
            }
            lock (state)
            {
                token.ThrowIfCancellationRequested();
                if (disposed || generation != version) throw new OperationCanceledException();
                try { store.Save(candidate, token); }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                catch (Exception) { throw new InvalidOperationException("声纹未能保存，请检查当前用户的存储权限。"); }
                if (profile != null) Array.Clear(profile);
                profile = candidate;
                candidate = null;
                ResetSession();
            }
        }
        finally
        {
            Array.Clear(recording);
            if (candidate != null) Array.Clear(candidate);
        }
    }

    public void Dispose()
    {
        lock (state)
        {
            if (disposed) return;
            disposed = true;
            enabled = false;
            ResetSession();
            if (profile != null) Array.Clear(profile);
            profile = null;
        }
        shutdown.Cancel();
        shutdown.Dispose();
        lock (inference) { embedder?.Dispose(); embedder = null; }
    }
}
