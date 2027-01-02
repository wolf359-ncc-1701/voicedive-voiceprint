using System.Diagnostics;
using System.Windows.Automation;
using VoiceDive.Core;
using Identity = VoiceDive.Platform.Windows.WindowSecurity.Identity;

namespace VoiceDive.Platform.Windows;

public sealed class DesktopSnapshot
{
    internal DesktopSnapshot(ScreenState state, string? reason, object owner, Identity? front = null,
        string? focus = null, IReadOnlyList<Identity>? windows = null)
    {
        State = state;
        Reason = reason;
        Owner = owner;
        Front = front;
        FocusId = focus;
        Windows = windows ?? [];
    }

    internal object Owner { get; }
    internal Identity? Front { get; }
    internal string? FocusId { get; }
    internal IReadOnlyList<Identity> Windows { get; }
    public ScreenState State { get; }
    public bool IsAvailable => Front != null && Reason == null;
    public string? Reason { get; }
    public nint Handle => State.Handle;
    public string ProcessName => State.BundleId;
    public bool FocusSecure => State.FocusSecure;
}

public sealed record DesktopResult(bool Success, bool NeedsConfirmation, string Message)
{
    internal static DesktopResult Block(string reason) => new(false, false, reason);
    internal static DesktopResult Ask(string message) => new(false, true, message);
    internal static DesktopResult Done(string message) => new(true, false, message);
}

/// <summary>UIA runs on the MTA pool, never inside the keyboard hook or the WPF dispatcher.</summary>
public sealed class DesktopAutomation
{
    private readonly AppIndex index;
    private readonly int? restrictedPid;
    private readonly object owner = new();
    private readonly SemaphoreSlim serial = new(1, 1);
    private int version;
    private const string Changed = "窗口或焦点已经变化，请重新选择目标。";
    private const string Denied = "无法核实窗口权限，或目标受系统保护。请手动操作。";
    private const string Password = "焦点在密码框，已停止读取和操作。";

    /// <param name="restrictedProcessId">Restrict the client to one fixture. Only provider-bound UIA
    /// actions are allowed. Global input, external launches and system settings are disabled.</param>
    public DesktopAutomation(AppIndex index, int? restrictedProcessId = null)
    {
        this.index = index;
        restrictedPid = restrictedProcessId;
    }

    public Task<DesktopSnapshot> CaptureAsync(CancellationToken cancellationToken = default) =>
        Run(() => Capture(cancellationToken), cancellationToken);

    /// <summary>Verify a pinned snapshot without activating a window or reading its control tree again.</summary>
    public Task<bool> IsCurrentAsync(DesktopSnapshot snapshot, CancellationToken cancellationToken = default) =>
        Run(() =>
        {
            try
            {
                if (!ReferenceEquals(snapshot.Owner, owner) || !snapshot.IsAvailable ||
                    snapshot.Front is not { } front || snapshot.FocusId is not { } focus ||
                    front.Handle != WindowSecurity.GetForegroundWindow() || !WindowSecurity.OnUserDesktop() ||
                    WindowSecurity.Inspect(front.Handle, restrictedPid) != front) return false;
                var root = AutomationElement.FromHandle(front.Handle);
                bool current = StillCurrent(front, root, focus);
                cancellationToken.ThrowIfCancellationRequested();
                return current;
            }
            catch (Exception e) when (e is not OperationCanceledException) { return false; }
        }, cancellationToken);

    public Task<DesktopResult> ExecuteAsync(DesktopSnapshot snapshot, DiveAction action, bool justTyped = false,
        bool userSaidIt = false, double modelRisk = 0, bool confirmed = false, CancellationToken cancellationToken = default) =>
        Run(() => Execute(snapshot, action, justTyped, userSaidIt, modelRisk, confirmed, cancellationToken), cancellationToken);

    private async Task<T> Run<T>(Func<T> call, CancellationToken cancellationToken)
    {
        await serial.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { return await Task.Run(call, cancellationToken).ConfigureAwait(false); }
        finally { serial.Release(); }
    }

    private DesktopSnapshot Blocked(string reason, bool secure = false) =>
        new(new ScreenState { FocusSecure = secure }, reason, owner);

    private DesktopSnapshot Capture(CancellationToken ct)
    {
        try
        {
            if (!WindowSecurity.OnUserDesktop()) return Blocked("当前桌面不可访问。");
            nint hwnd = WindowSecurity.GetForegroundWindow();
            if (restrictedPid.HasValue && !WindowSecurity.IsOwnedBy(hwnd, restrictedPid.Value)) return Blocked("测试窗口不在前台。");
            var front = WindowSecurity.Inspect(hwnd, restrictedPid);
            if (front == null) return Blocked(Denied);
            var root = AutomationElement.FromHandle(hwnd);
            var focus = Focus(front, root, out bool secure);
            if (secure) return Blocked(Password, true);
            if (focus is null) return Blocked(Changed);
            var focusId = Id(focus);
            var windows = WindowSecurity.ListWindows(front, restrictedPid);
            var controls = new List<ScreenItem>();
            foreach (var item in Walk(root, front.Pid, ct))
                if (Describe(item) is { } description) controls.Add(description);
            ct.ThrowIfCancellationRequested();
            if (!StillCurrent(front, root, focusId)) return Blocked(Changed);
            var state = new ScreenState
            {
                App = front.ProcessName, BundleId = front.ProcessName, WindowTitle = front.Title,
                Windows = Array.AsReadOnly(windows.Select(w => new WindowInfo(w.ProcessName, w.Title, w.Pid, w.Frame, w.Handle)).ToArray()),
                Items = controls.AsReadOnly(), Pid = front.Pid, Handle = front.Handle,
                TargetIntegrity = front.Integrity, CurrentIntegrity = front.SelfIntegrity,
                Version = Interlocked.Increment(ref version), Updated = DateTimeOffset.UtcNow
            };
            return new DesktopSnapshot(state, null, owner, front, focusId, windows);
        }
        catch (Exception e) when (e is not OperationCanceledException) { return Blocked(Denied); }
    }

    private DesktopResult Execute(DesktopSnapshot view, DiveAction requested, bool justTyped, bool userSaidIt,
        double risk, bool confirmed, CancellationToken ct)
    {
        try
        {
            ct.ThrowIfCancellationRequested();
            if (!ReferenceEquals(view.Owner, owner) || !view.IsAvailable || view.Front is not { } front ||
                view.FocusId == null || !double.IsFinite(risk)) return DesktopResult.Block(view.Reason ?? Denied);
            if (!WindowSecurity.OnUserDesktop() || front.Handle != WindowSecurity.GetForegroundWindow() ||
                WindowSecurity.Inspect(front.Handle, restrictedPid) != front) return DesktopResult.Block(Changed);
            var root = AutomationElement.FromHandle(front.Handle);
            var focus = Focus(front, root, out bool secure);
            if (secure) return DesktopResult.Block(Password);
            if (focus == null || Id(focus) != view.FocusId) return DesktopResult.Block(Changed);
            bool Valid() => !ct.IsCancellationRequested && StillCurrent(front, root, view.FocusId);
            // Use the provider's current name for Gate. A model-facing numbered alias cannot lower risk.
            var action = requested;
            AutomationElement? target = null;
            if (requested.Kind == ActionKind.Click)
            {
                if (requested.Item is not { RuntimeId: not null, Secure: false } item) return DesktopResult.Block(Denied);
                var old = view.State.Items.SingleOrDefault(x => x.RuntimeId == item.RuntimeId);
                if (old == null || old.Secure || old.Kind != item.Kind || old.Frame != item.Frame) return DesktopResult.Block(Changed);
                target = Walk(root, front.Pid, ct).FirstOrDefault(x => Id(x) == old.RuntimeId);
                if (target == null || Describe(target) != old || !target.Current.IsEnabled)
                    return DesktopResult.Block(Changed);
                action = DiveAction.Click(old);
            }
            var gate = Gate.Check(action, front.ProcessName, justTyped, userSaidIt,
                secure, risk, front.Integrity, front.SelfIntegrity, front.Title);
            if (gate.Result == GateResult.Deny) return DesktopResult.Block(gate.Reason);
            if (gate.Result == GateResult.Confirm && !confirmed) return DesktopResult.Ask(gate.Reason);
            if (!Valid()) return DesktopResult.Block(Changed);
            bool dispatched = action.Kind switch
            {
                ActionKind.Click when target != null => Click(target, front, () => Valid() && Describe(target) == action.Item),
                ActionKind.Key when action.Combo != null && restrictedPid == null => NativeInput.Keys(action.Combo, Valid),
                ActionKind.Type => Type(focus, action.Text, Valid),
                ActionKind.Scroll => Scroll(root, focus, front, action.Amount, ct, Valid),
                ActionKind.FocusWindow when action.Window is { } window => Activate(view, window, Valid),
                ActionKind.OpenApp when restrictedPid == null => index.Open(action.Text, view.Windows, Valid),
                ActionKind.OpenUrl when restrictedPid == null => OpenPage(action.Text, Valid),
                ActionKind.Volume when restrictedPid == null => NativeInput.Volume(action.Amount, Valid),
                ActionKind.Appearance when restrictedPid == null => NativeInput.Theme(action.Dark, Valid),
                _ => false
            };
            return dispatched ? DesktopResult.Done(action.Outcome ?? "操作已执行。") :
                DesktopResult.Block("未能安全完成操作，请检查焦点或手动操作。");
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Provider errors can contain field values. Never surface them or retry an uncertain action.
            return DesktopResult.Block("窗口已失效或控件未响应，请先核对结果。");
        }
    }

    private bool Activate(DesktopSnapshot view, WindowInfo requested, Func<bool> valid)
    {
        var w = view.Windows.SingleOrDefault(w => w.Handle == requested.Handle && w.Pid == requested.Pid &&
            w.ProcessName == requested.App && w.Title == requested.Title && w.Frame == requested.Frame);
        return w != null && valid() && WindowSecurity.Activate(w, restrictedPid);
    }

    private static bool OpenPage(string text, Func<bool> valid)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Any(char.IsControl) ||
            !Uri.TryCreate(text, UriKind.Absolute, out var uri) ||
            !(uri.Scheme is "http" or "https" || Page.IsForm(text)) || !valid()) return false;
        using var started = Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        return true;
    }

    private bool StillCurrent(Identity front, AutomationElement root, string focusId)
    {
        if (!WindowSecurity.OnUserDesktop() || front.Handle != WindowSecurity.GetForegroundWindow() ||
            WindowSecurity.Inspect(front.Handle, restrictedPid) != front) return false;
        var current = Focus(front, root, out bool secure);
        return !secure && current != null && Id(current) == focusId &&
               front.Handle == WindowSecurity.GetForegroundWindow();
    }

    private static string Id(AutomationElement node)
    {
        var id = node.GetRuntimeId();
        return id is { Length: > 0 } ? string.Join(".", id) : throw new ElementNotAvailableException();
    }

    private static bool Secret(AutomationElement e)
    {
        object value = e.GetCurrentPropertyValue(AutomationElement.IsPasswordProperty, true);
        if (value is bool password) return password;
        // An edit provider without a password classification cannot prove the field is safe.
        return e.Current.ControlType == ControlType.Edit || e.Current.ControlType == ControlType.Document;
    }

    private static AutomationElement? Focus(Identity front, AutomationElement root, out bool secure)
    {
        secure = false;
        if (front.Handle != WindowSecurity.GetForegroundWindow()) return null;
        var focused = AutomationElement.FocusedElement;
        if (focused == null || !focused.Current.HasKeyboardFocus || focused.Current.ProcessId != front.Pid) return null;
        var node = focused;
        for (int i = 0; i < 48 && node != null; i++, node = TreeWalker.RawViewWalker.GetParent(node))
        {
            if (node.Current.ProcessId != front.Pid) return null;
            if (Secret(node)) { secure = true; return null; }
            if (Automation.Compare(node, root)) return focused;
        }
        return null;
    }

    private static IEnumerable<AutomationElement> Walk(AutomationElement root, int pid, CancellationToken ct)
    {
        var walker = TreeWalker.ControlViewWalker;
        var queue = new Queue<AutomationElement>();
        var timer = Stopwatch.StartNew();
        queue.Enqueue(root);
        int budget = 400;
        while (queue.TryDequeue(out var parent))
        {
            ct.ThrowIfCancellationRequested();
            for (var child = walker.GetFirstChild(parent); child != null; child = walker.GetNextSibling(child))
            {
                ct.ThrowIfCancellationRequested();
                if (--budget < 0 || timer.ElapsedMilliseconds > 2200) yield break;
                if (child.Current.ProcessId != pid || Secret(child) || child.Current.IsOffscreen) continue;
                yield return child;
                queue.Enqueue(child);
            }
        }
    }

    private static ScreenItem? Describe(AutomationElement e)
    {
        if (Secret(e) || e.Current.IsOffscreen || !e.Current.IsEnabled) return null;
        string? kind = e.Current.ControlType.ProgrammaticName switch
        {
            "ControlType.Button" => "按钮", "ControlType.Hyperlink" => "链接", "ControlType.Edit" => "输入框",
            "ControlType.CheckBox" => "开关", "ControlType.RadioButton" or "ControlType.ListItem" or
            "ControlType.TreeItem" => "选项", "ControlType.ComboBox" => "下拉菜单",
            "ControlType.MenuItem" => "菜单项", "ControlType.TabItem" => "标签",
            "ControlType.Slider" => "滑块", "ControlType.Text" => "文字", "ControlType.Image" => "图片",
            _ => null
        };
        if (kind == null) return null;
        var rect = e.Current.BoundingRectangle;
        if (rect.IsEmpty || rect.Width <= 0 || rect.Height <= 0 || !double.IsFinite(rect.X + rect.Y + rect.Width + rect.Height))
            return null;
        // UIA Name is the accessible label. Never include Value, document ranges or password subtrees.
        var name = (e.Current.Name ?? "").Trim();
        if (name.Length == 0 && kind == "输入框") name = kind;
        if (name.Length == 0) return null;
        // An elided suffix might contain a destructive verb. Never put an abbreviated
        // label in the action list or use it to decide whether a click is safe.
        if (name.Length > 256) return null;
        if (e.TryGetCurrentPattern(TogglePattern.Pattern, out var p) && p is TogglePattern toggle)
        {
            kind = "开关";
            var state = toggle.Current.ToggleState;
            if (state != ToggleState.Indeterminate)
                name += ScreenItem.State(state == ToggleState.On);
        }
        return new ScreenItem(kind, name, new ScreenRect(rect.X, rect.Y, rect.Width, rect.Height), RuntimeId: Id(e));
    }

    private bool Click(AutomationElement target, Identity front, Func<bool> valid)
    {
        if (Secret(target) || !target.Current.IsEnabled || !valid()) return false;
        if (target.TryGetCurrentPattern(TogglePattern.Pattern, out var toggle))
        { if (!valid()) return false; ((TogglePattern)toggle).Toggle(); return true; }
        if (target.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var select))
        { if (!valid()) return false; ((SelectionItemPattern)select).Select(); return true; }
        if (target.TryGetCurrentPattern(InvokePattern.Pattern, out var invoke))
        { if (!valid()) return false; ((InvokePattern)invoke).Invoke(); return true; }
        if (target.Current.ControlType == ControlType.Edit && target.Current.IsKeyboardFocusable)
        { if (!valid()) return false; target.SetFocus(); return true; }
        // Only fall back when no pattern exists. A failed or timed-out invocation might already have run.
        if (restrictedPid.HasValue || !target.TryGetClickablePoint(out var point) || !ValidHit(point, front, target)) return false;
        return NativeInput.MouseClick(point, () => valid() && ValidHit(point, front, target));
    }

    private static bool ValidHit(System.Windows.Point point, Identity front, AutomationElement target)
    {
        if (WindowSecurity.GetForegroundWindow() != front.Handle) return false;
        var hit = AutomationElement.FromPoint(point);
        return hit != null && hit.Current.ProcessId == front.Pid && !Secret(hit) && Automation.Compare(target, hit);
    }

    private bool Type(AutomationElement focus, string text, Func<bool> valid)
    {
        if (text.Length is 0 or > 16384 || Secret(focus) || !focus.Current.IsEnabled || !focus.Current.HasKeyboardFocus)
            return false;
        if (focus.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern))
        {
            var value = (ValuePattern)pattern;
            if (value.Current.IsReadOnly) return false;
            // SetValue replaces the whole field. Preserve the user's selection/caret in a populated control.
            if (value.Current.Value.Length == 0)
            {
                if (!valid()) return false;
                value.SetValue(text);
                return true;
            }
        }
        else if (focus.Current.ControlType != ControlType.Edit && focus.Current.ControlType != ControlType.Document &&
                 !focus.TryGetCurrentPattern(TextPattern.Pattern, out _)) return false;
        return restrictedPid == null && NativeInput.Unicode(text, valid);
    }

    private bool Scroll(AutomationElement root, AutomationElement focus, Identity front, int delta,
        CancellationToken ct, Func<bool> valid)
    {
        if (delta == 0) return false;
        foreach (var element in new[] { focus, root }.Concat(Walk(root, front.Pid, ct)))
        {
            if (!element.TryGetCurrentPattern(ScrollPattern.Pattern, out var p)) continue;
            var scroll = (ScrollPattern)p;
            if (!scroll.Current.VerticallyScrollable || !valid()) continue;
            if (delta is >= 200 or <= -200) scroll.SetScrollPercent(ScrollPattern.NoScroll, delta > 0 ? 100 : 0);
            else scroll.Scroll(ScrollAmount.NoAmount, delta switch
            {
                > 4 => ScrollAmount.LargeIncrement, > 0 => ScrollAmount.SmallIncrement,
                < -4 => ScrollAmount.LargeDecrement, _ => ScrollAmount.SmallDecrement
            });
            return true;
        }
        return restrictedPid == null && NativeInput.Keys(new KeyCombo(delta switch
        {
            >= 200 => "end", <= -200 => "home", > 0 => "pagedown", _ => "pageup"
        }), valid);
    }
}
