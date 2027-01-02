namespace VoiceDive.Platform.Windows;

/// <summary>Opens just one engine. Falling back never replays an already captured command.</summary>
public sealed record SpeechInput(IAudioRecognizer? Recognizer, string Status)
{
    internal static double Pause(double? seconds) => seconds is double value && double.IsFinite(value)
        ? Math.Clamp(value, .4, 3) : .65;

    public static Task<SpeechInput> OpenAsync(string? id, double? pause, CancellationToken token = default,
        SpeechModelCache? cache = null) =>
        OpenAsync(id, pause, AsrModels.Find, (m, delay) => cache?.Create(m, delay) ?? new SherpaRecognizer(m, delay),
            static delay => new WindowsRecognizer { Pause = TimeSpan.FromSeconds(delay) }, token);

    internal static Task<SpeechInput> OpenAsync(string? id, double? pause, Func<string, AsrModel?> find,
        Func<AsrModel, double, IAudioRecognizer> sherpa, Func<double, IAudioRecognizer> windows,
        CancellationToken token) => Task.Run(() =>
    {
        double delay = Pause(pause);
        IAudioRecognizer Start(IAudioRecognizer engine)
        {
            try
            {
                token.ThrowIfCancellationRequested();
                if (engine is SherpaRecognizer streaming) streaming.Start(token);
                else engine.Start();
                token.ThrowIfCancellationRequested();
                return engine;
            }
            catch { engine.Dispose(); throw; }
        }

        string problem = "";
        if (!string.IsNullOrWhiteSpace(id))
        {
            var model = find(id);
            if (model == null) problem = "已选模型不在清单中。";
            else
            {
                try { return new SpeechInput(Start(sherpa(model, delay)), ""); }
                catch (OperationCanceledException) { throw; }
                catch (ModelUnavailableException ex) { problem = ex.Message; }
                catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException
                    or BadImageFormatException or PlatformNotSupportedException or TypeInitializationException)
                { problem = "sherpa-onnx 原生运行库不可用。"; }
                catch (Exception) { problem = "离线模型初始化失败。"; }
            }
        }
        token.ThrowIfCancellationRequested();
        try { return new SpeechInput(Start(windows(delay)), problem == "" ? "" : problem + "已改用 Windows 本机语音。"); }
        catch (OperationCanceledException) { throw; }
        catch (Exception) { return new SpeechInput(null, problem + "Windows 语音不可用，请改用文字输入。"); }
    }, token);
}
