using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Windows.Threading;
using VoiceDive.Core;
using VoiceDive.Platform.Windows;

namespace VoiceDive.App;

/// <summary>One Q+Space invocation owns at most one target, one utterance and one action.</summary>
internal sealed class AgentController : IDisposable
{
    private readonly MainWindow window;
    private readonly HudWindow hud;
    private readonly AppIndex apps = new();
    private readonly DesktopAutomation desktop;
    private readonly CommandPlanner planner;
    private readonly LocalVoice speaker = new();
    private readonly SpeechModelCache speechModels = new();
    private readonly IVoiceprintVerifier verifier;
    private readonly IWindowVision vision;
    private readonly CancellationTokenSource lifetime = new();
    private readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly Stopwatch elapsed = new();
    private readonly Ledger ledger;
    private readonly TextRecognizer text = new();
    private CancellationTokenSource? current;
    private DesktopSnapshot? target;
    private Brain? brain;
    private Usage baseline;
    private bool disposed, ledgerAvailable = true, switchToTyping;
    private nint typedIn;
    private bool spoken;
    private readonly ChordHook hook = new();

    internal KeyVault Vault { get; }
    internal CamPlusVoiceprint Voiceprint { get; }
    internal Preferences Settings { get; private set; }
    private readonly string profileDirectory;
    private readonly string usagePath;
    internal string MemoryPath { get; }
    internal bool Busy => current != null;
    public Usage Total(int? days) => ledger.Total(days, DateTimeOffset.Now);

    public AgentController(MainWindow window, HudWindow hud, string profile, IVoiceprintVerifier? verifier = null,
        IWindowVision? vision = null, int? restrictedProcessId = null)
    {
        profileDirectory = profile;
        Settings = Preferences.Load(profile);
        Vault = new KeyVault(profile);
        usagePath = Path.Combine(profile, "usage.json");
        MemoryPath = Path.Combine(profile, "记忆.md");
        this.window = window;
        this.hud = hud;
        Voiceprint = new CamPlusVoiceprint(profile);
        Voiceprint.Configure(Settings.VoiceprintEnabled, Settings.VoiceprintThreshold);
        this.verifier = verifier ?? Voiceprint;
        this.vision = vision ?? new WindowsVision(restrictedProcessId, window.Dispatcher);
        desktop = new(apps, restrictedProcessId);
        planner = new(apps);
        spoken = Settings.Spoken;
        try { ledger = new(usagePath); }
        catch { ledger = new(); ledgerAvailable = false; }
        text.Recognized += phrase => _ = RunAsync(phrase.Text);
        text.Start();
        clock.Tick += (_, _) => UpdateClock();
        hook.Triggered += Toggle;
        hud.StopRequested += Stop;
        hud.TypeRequested += () =>
        {
            if (Busy)
            {
                switchToTyping = true;
                current?.Cancel();
            }
            else window.OpenPrompt();
        };
    }

    public void Initialize()
    {
        try { hook.Install(); }
        catch { window.ShortcutUnavailable(); }
        _ = IndexAsync(lifetime.Token);
        if (spoken) _ = Task.Run(speaker.Warm);
    }

    private async Task IndexAsync(CancellationToken token)
    {
        try { await apps.RefreshAsync(token); }
        catch (OperationCanceledException) { }
        catch { if (!disposed) window.Note("应用索引暂不可用，仍可使用固定按键指令。"); }
    }

    public void Configure(Preferences settings)
    {
        Stop();
        if (!settings.Microphone || Settings.AsrModelId != settings.AsrModelId) speechModels.Clear();
        brain?.Dispose();
        brain = null;
        Settings = settings;
        Voiceprint.Configure(settings.VoiceprintEnabled, settings.VoiceprintThreshold);
        spoken = settings.Spoken;
        if (spoken) _ = Task.Run(speaker.Warm);
    }

    internal void ConfigureVoiceprint(bool enabled, float threshold)
    {
        var next = Settings with
        {
            VoiceprintEnabled = enabled && Voiceprint.Enrolled,
            VoiceprintThreshold = CamPlusVoiceprint.ClampThreshold(threshold)
        };
        next.Save(profileDirectory);
        Settings = next;
        Voiceprint.Configure(next.VoiceprintEnabled, next.VoiceprintThreshold);
    }

    private Brain? OnlineClient()
    {
        if (!Settings.Online) return null;
        if (brain != null) return brain;
        var key = Vault.Load();
        if (string.IsNullOrWhiteSpace(key)) return null;
        brain = new Brain(key, Settings.Fast == Brain.DefaultFastModels[0] ? null : [Settings.Fast], Settings.Slow);
        _ = KeepReadyAsync(brain, lifetime.Token);
        return brain;
    }

    private static async Task KeepReadyAsync(Brain client, CancellationToken token)
    {
        try { await client.WarmAsync(token); await client.KeepWarmAsync(token); }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (HttpRequestException) { /* The next real request also handles route fallback. */ }
    }

    public void Select(DesktopSnapshot? view)
    {
        target = view;
        window.SetTarget(view?.ProcessName);
    }

    public void Stop()
    {
        switchToTyping = false;
        current?.Cancel();
        speaker.Stop();
        hud.Dismiss();
        Select(null);
    }

    public void Submit(string command)
    {
        if (window.EnrollingVoiceprint) return;
        if (Busy) { Stop(); return; }
        if (string.IsNullOrWhiteSpace(command)) { window.Note("请输入指令。"); return; }
        text.Submit(command);
    }

    public void Toggle()
    {
        if (window.EnrollingVoiceprint) return;
        if (Busy || target != null) { Stop(); return; }
        if (window.IsActive && !window.Dry)
        {
            hud.SetSpeakerNote("");
            window.Note("请切到要操作的窗口，再按 Q + 空格。");
            window.Hide();
            hud.Present("选择目标", "在目标窗口按 Q + 空格。", "");
            return;
        }
        _ = RunAsync(null);
    }

    private Usage Delta()
    {
        var now = brain?.Used ?? default;
        return new(Math.Max(0, now.Tokens - baseline.Tokens), Math.Max(0, now.Cost - baseline.Cost));
    }

    private string UpdateClock()
    {
        var usage = Delta();
        var stats = $"{elapsed.ElapsedMilliseconds} ms · {usage.Tokens} tokens · {usage.Money}";
        window.UpdateMetrics(stats);
        hud.UpdateStats(stats);
        return stats;
    }

    private void Report(string title, string message, bool live = false)
    {
        if (disposed) return;
        window.Report(title, message);
        string stats = UpdateClock();
        if (!window.IsVisible || hud.IsVisible || live) hud.Present(title, message, stats, live);
    }

    private async Task RunAsync(string? typed)
    {
        if (disposed || Busy || window.EnrollingVoiceprint) return;
        hud.SetSpeakerNote("");
        using var session = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        current = session;
        var ct = session.Token;
        bool dry = window.Dry, waitingForText = false, started = false;
        elapsed.Restart();
        baseline = brain?.Used ?? default;
        window.SetBusy(true);
        clock.Start();
        try
        {
            speaker.Stop();
            var book = Notebook.Load(MemoryPath);
            var original = book.Text;
            if (typed == null)
            {
                Select(null);
                if (!dry)
                {
                    Report("选择目标", "正在检查当前窗口和输入焦点…", true);
                    var snapshot = await desktop.CaptureAsync(ct);
                    ct.ThrowIfCancellationRequested();
                    if (!snapshot.IsAvailable || snapshot.State.Pid == Environment.ProcessId)
                    {
                        Report("已停止", snapshot.Reason ?? "请先切到其他窗口。");
                        return;
                    }
                    Select(snapshot);
                }
                if (Settings.Microphone)
                {
                    Report("准备语音", "正在初始化本机识别引擎…", true);
                    var heard = await ListenAsync(book.Pause, ct);
                    ct.ThrowIfCancellationRequested();
                    if (heard.Rejected)
                    {
                        Report("已忽略", "声纹未匹配或语音太短。本条指令已丢弃。");
                        return;
                    }
                    typed = heard.Text;
                }
                if (typed == null)
                {
                    waitingForText = true;
                    hud.Dismiss();
                    window.OpenPrompt();
                    window.Note(Settings.Microphone ? "未取得语音，请改用键盘输入。" : "输入指令后按 Enter。");
                    return;
                }
            }
            var pinned = target;
            if (!dry)
            {
                if (pinned == null)
                {
                    Report("需要目标窗口", "请切到目标窗口，按 Q + 空格，再输入这条指令。");
                    return;
                }
                if (DateTimeOffset.UtcNow - pinned.State.Updated > TimeSpan.FromMinutes(2))
                {
                    Report("已停止", "目标已过期，请在目标窗口重新按 Q + 空格。");
                    return;
                }
                if (window.IsActive && !window.RestoreTarget(pinned))
                {
                    Report("已停止", "无法返回选定窗口，请重新选择。");
                    return;
                }
                if (!await desktop.IsCurrentAsync(pinned, ct))
                {
                    Report("已停止", "窗口或焦点已改变，请重新按 Q + 空格。");
                    return;
                }
            }
            ct.ThrowIfCancellationRequested();
            started = true;
            Report(dry ? "本地演练" : "正在处理", book.Ack ?? "正在匹配指令…", !dry);
            using var highlight = !dry && pinned != null ? vision.Highlight(pinned, ct) : null;
            var state = pinned?.State ?? new ScreenState();
            if (!dry && pinned != null && state.Items.Count == 0)
            {
                var labels = await vision.ReadLabelsAsync(pinned, ct);
                state = state with { Items = labels.Where(i => i.Source == ItemSource.Text && !i.Secure &&
                    i.RuntimeId == null).Take(60).ToArray() };
            }
            Func<CancellationToken, Task<byte[]?>>? capturePicture = !dry && pinned != null
                ? token => vision.CaptureJpegAsync(pinned, token)
                : null;
            var plan = await planner.PlanAsync(typed, book, state, dry ? null : OnlineClient, ct, capturePicture);
            ct.ThrowIfCancellationRequested();
            if (dry)
            {
                string message = plan.Control != null ? "会话控制：" + plan.Control :
                    plan.Action == null ? plan.Message : plan.Action.Summary;
                Report("仅演练 · 未执行", message);
                return;
            }
            if (plan.MemoryChange)
            {
                if (!await hud.AskAsync(plan.Message, ct)) { Report("已取消", "未更改记忆。"); return; }
                ct.ThrowIfCancellationRequested();
                if (Notebook.Load(MemoryPath).Text != original) { Report("已停止", "记忆文档已更改，请重试。"); return; }
                book.Save(MemoryPath);
                Report("记忆已更新", plan.Message);
                return;
            }
            if (plan.Control == CommandKind.Voice) spoken = plan.Voice;
            if (plan.Action is not { } action)
            {
                Report(plan.Control != null ? "会话" : "VoiceDive", plan.Message);
                if (spoken && plan.Control is null or CommandKind.Voice) speaker.Say(plan.Message);
                return;
            }

            var priorType = typedIn == pinned!.Handle;
            var verdict = Gate.Check(action, state.BundleId, justTyped: priorType,
                focusSecure: state.FocusSecure, modelRisk: plan.Risk, targetIntegrity: state.TargetIntegrity,
                currentIntegrity: state.CurrentIntegrity, windowTitle: state.WindowTitle);
            if (verdict.Result == GateResult.Deny) { Report("已拦截", verdict.Reason); return; }
            bool review = plan.Review || verdict.Result == GateResult.Confirm ||
                action.Kind is ActionKind.Appearance or ActionKind.Type or ActionKind.OpenUrl ||
                Gate.IsTerminal(state.BundleId);
            if (review)
            {
                var detail = action.Kind switch
                {
                    ActionKind.Type => $"仅输入草稿，不发送：\n{action.Text}",
                    ActionKind.OpenUrl => Uri.UnescapeDataString(action.Text),
                    _ => action.Summary
                };
                if (!await hud.AskAsync($"{state.App}  ·  {detail}", ct))
                { Report("已取消", "未执行该动作。"); return; }
            }
            ct.ThrowIfCancellationRequested();
            var result = await desktop.ExecuteAsync(pinned, action, justTyped: priorType,
                modelRisk: plan.Risk, confirmed: review, cancellationToken: ct);
            ct.ThrowIfCancellationRequested();
            if (result.Success) typedIn = action.Kind == ActionKind.Type ? pinned.Handle : 0;
            Report(result.Success ? "已执行" : "已停止", result.Message);
            if (spoken && result.Success) speaker.Say(result.Message);
        }
        catch (OperationCanceledException)
        {
            if (!disposed && switchToTyping)
            {
                waitingForText = true;
                window.OpenPrompt();
            }
            else if (!disposed) window.Report("已停止", "已取消后续步骤。");
        }
        catch (BrainException e) { Report("模型不可用", e.Message); }
        catch (Exception) { Report("已停止", "无法完成这条指令，请检查设置、权限和目标窗口。"); }
        finally
        {
            current = null;
            switchToTyping = false;
            clock.Stop();
            elapsed.Stop();
            if (!disposed)
            {
                if (!waitingForText) Select(null);
                window.SetBusy(false);
                UpdateClock();
                if (started)
                {
                    ledger.Add(Delta() with { Sessions = 1, Seconds = elapsed.Elapsed.TotalSeconds });
                    try { if (ledgerAvailable) ledger.Write(usagePath); }
                    catch { ledgerAvailable = false; }
                    if (!ledgerAvailable) window.Note("本次用量仅保存在内存中。");
                }
            }
        }
    }

    internal readonly record struct ListenResult(string? Text, bool Rejected);

    // Do not return a rejected transcript to RunAsync, even in dry-run mode.
    internal static async Task<ListenResult> VerifyAsync(IVoiceprintVerifier gate, string text,
        float[] samples, CancellationToken ct)
    {
        try
        {
            bool pass = await gate.AcceptAsync(samples, ct);
            ct.ThrowIfCancellationRequested();
            return pass ? new(text, false) : new(null, true);
        }
        finally { Array.Clear(samples); }
    }

    private async Task ShowFilterReadinessAsync(CancellationToken ct)
    {
        if (!Voiceprint.Enabled)
        {
            if (Settings.VoiceprintEnabled)
            {
                hud.SetSpeakerNote("声纹模板不可用，本次未过滤。");
                window.VoiceprintStatus("声纹模板不可用，本次未过滤。请重新录入。");
            }
            return;
        }
        hud.SetSpeakerNote("正在准备本机声纹过滤…");
        bool ready = await Voiceprint.PrepareAsync(ct);
        if (disposed || ct.IsCancellationRequested || current?.Token != ct) return;
        hud.SetSpeakerNote(ready ? "已开启声纹过滤" : "声纹模型不可用，本次未过滤。");
        window.VoiceprintStatus(ready ? "" : "声纹模型不可用，本次未过滤。请检查模型或运行库。");
    }

    private async Task<ListenResult> ListenAsync(double? pause, CancellationToken ct)
    {
        IAudioRecognizer? recognizer = null;
        try
        {
            // The model loads alongside ASR. Never wait for it in the microphone callback.
            var readiness = ShowFilterReadinessAsync(ct);
            var input = await SpeechInput.OpenAsync(Settings.AsrModelId, pause, ct, speechModels);
            recognizer = input.Recognizer;
            ct.ThrowIfCancellationRequested();
            window.AsrStatus(input.Status);
            if (recognizer == null) return default;
            var ring = new AudioRing();
            using var mic = new Microphone(ring);
            var completion = new TaskCompletionSource<Utterance?>(TaskCreationOptions.RunContinuationsAsynchronously);
            recognizer.Recognized += u => completion.TrySetResult(u);
            recognizer.Failed += () => completion.TrySetResult(null);
            mic.Disconnected += () => completion.TrySetResult(null);
            mic.Frame += recognizer.Accept;
            mic.Start();
            Report("正在听", input.Status.Length == 0
                ? "请说一条指令。按 Q + 空格取消，或选择键入。"
                : input.Status + "请说一条指令。", true);
            var phrase = await completion.Task.WaitAsync(TimeSpan.FromSeconds(20), ct);
            ct.ThrowIfCancellationRequested();
            if (phrase == null)
            {
                window.AsrStatus(input.Status + "录音设备或识别中断，已切换到文字输入。");
                return default;
            }
            var samples = ring.Slice(phrase.Start, phrase.End);
            try
            {
                mic.Stop();
                await readiness;
                ct.ThrowIfCancellationRequested();
                var heard = await VerifyAsync(verifier, phrase.Text, samples, ct);
                if (Voiceprint.Enabled)
                {
                    var hint = Voiceprint.Result switch
                    {
                        VoiceprintResult.Matched => "声纹已匹配",
                        VoiceprintResult.Continuity => "短句沿用六秒内的声纹匹配",
                        VoiceprintResult.Unavailable => "声纹验证不可用，本次未过滤。",
                        _ => ""
                    };
                    hud.SetSpeakerNote(hint);
                    if (Voiceprint.Result == VoiceprintResult.Unavailable) window.VoiceprintStatus(hint);
                }
                return heard;
            }
            finally { Array.Clear(samples); }
        }
        catch (OperationCanceledException) { throw; }
        catch (TimeoutException) { return default; }
        catch (Exception)
        {
            window.AsrStatus("本机语音或麦克风不可用，已切换到文字输入。");
            return default;
        }
        finally
        {
            if (recognizer != null) await Task.Run(recognizer.Dispose);
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Stop();
        clock.Stop();
        lifetime.Cancel();
        hook.Dispose();
        text.Dispose();
        speechModels.Dispose();
        Voiceprint.Dispose();
        speaker.Dispose();
        brain?.Dispose();
        lifetime.Dispose();
    }
}
