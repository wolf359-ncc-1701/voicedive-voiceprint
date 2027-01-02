using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using VoiceDive.Core;
using VoiceDive.Platform.Windows;

namespace VoiceDive.App;

public partial class MainWindow : Window, IDisposable
{
    private readonly HudWindow hud;
    private readonly AgentController controller;
    private readonly string profile;
    private CancellationTokenSource? probe;
    private bool hasTarget, disposed, busy;
    internal bool Dry => DryRun.IsChecked == true;
    internal bool InSession => busy || hasTarget;

    public MainWindow() : this(Preferences.DirectoryPath) { }

    internal MainWindow(string profile, int? restrictedProcessId = null)
    {
        this.profile = profile;
        InitializeComponent();
        hud = new HudWindow();
        controller = new(this, hud, profile, restrictedProcessId: restrictedProcessId);
        VoiceThreshold.ValueChanged += VoiceThresholdChanged;
        IsVisibleChanged += (_, _) => { if (!IsVisible) CancelVoiceWizard(); };
        StateChanged += (_, _) => { if (WindowState == WindowState.Minimized) CancelVoiceWizard(); };
        double[] heights = [7, 13, 21, 13, 29, 48, 31, 16, 28, 55, 82, 59, 39, 67, 45, 22, 33, 48, 28, 17, 31, 20, 12, 7];
        for (int i = 0; i < heights.Length; i++)
        {
            double f = (double)i / (heights.Length - 1);
            Wave.Children.Add(new Border
            {
                Width = 4, Height = heights[i], Margin = new Thickness(1.4, 0, 1.4, 0),
                CornerRadius = new CornerRadius(2),
                Background = new SolidColorBrush(Color.FromRgb((byte)(144 + f * 49), (byte)(253 - f * 76), 242))
            });
        }
        SelectPane(HomePane);
        SetTarget(null);
    }

    internal void Start() { controller.Initialize(); Prompt.Focus(); }
    internal void Toggle() => controller.Toggle();
    internal void Note(string message) => Footer.Text = message;
    internal void Report(string title, string message) { ResultTitle.Text = title; Result.Text = message; }
    internal void UpdateMetrics(string value) => Metrics.Text = value;
    internal void ShortcutUnavailable() { ShortcutHint.Text = "快捷键不可用"; Note("快捷键注册失败，请使用托盘菜单。"); }

    internal void SetBusy(bool active)
    {
        busy = active;
        RunButton.Content = active ? "停止" : "运行   ↵";
        DryRun.IsEnabled = !active;
        SettingsTab.IsEnabled = !active;
        Prompt.IsEnabled = !active;
        RefreshMode();
        if (!busy && IsActive && HomePane.IsVisible) Prompt.Focus();
    }

    internal void SetTarget(string? process)
    {
        hasTarget = process != null;
        TargetName.Text = hasTarget ? "目标 · " + process : Dry ? "不会操作桌面" : "请在目标窗口按 Q + 空格";
        RefreshMode();
    }

    private void RefreshMode()
    {
        var prefs = controller.Settings;
        EngineState.Text = Dry ? "本地演练" : prefs.Online ? "在线模型已允许" : "本地模式";
        HeroTitle.Text = busy ? "正在处理…" : hasTarget ? "请输入一条指令" : "想做点什么？";
        SessionButton.Content = InSession ? "停止会话" : "开始会话";
        StatusLight.Fill = Dry ? Brushes.Aquamarine : Brushes.Gold;
    }

    private void SelectPane(FrameworkElement pane)
    {
        foreach (var (view, button) in new (FrameworkElement, Button)[]
                 { (HomePane, HomeTab), (SettingsPane, SettingsTab), (UsagePane, UsageTab) })
        {
            bool current = pane == view;
            view.Visibility = current ? Visibility.Visible : Visibility.Collapsed;
            button.Background = current ? Brushes.White : Brushes.Transparent;
            button.Foreground = (Brush)FindResource(current ? "Accent" : "Quiet");
            button.FontWeight = current ? FontWeights.SemiBold : FontWeights.Normal;
        }
        if (pane != SettingsPane)
        {
            CancelProbe();
            ApiKey.Clear();
            CancelAsrCheck();
            CancelVoiceWizard();
            CancelVoiceCheck();
        }
        if (pane == SettingsPane && !EnrollingVoiceprint) LoadSettings();
        if (pane == UsagePane) RenderUsage();
    }

    private void Reveal(FrameworkElement pane)
    {
        SelectPane(pane);
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        if (pane == HomePane) { Prompt.Focus(); Prompt.SelectAll(); }
    }

    internal void OpenPrompt() => Reveal(HomePane);
    internal void OpenSettings() { controller.Stop(); Reveal(SettingsPane); }
    internal void OpenUsage() { controller.Stop(); Reveal(UsagePane); }

    internal bool RestoreTarget(DesktopSnapshot snapshot)
    {
        if (!IsActive || snapshot.Handle == 0 || snapshot.State.Pid == Environment.ProcessId ||
            GetWindowThreadProcessId(snapshot.Handle, out int pid) == 0 || pid != snapshot.State.Pid) return false;
        bool activated = SetForegroundWindow(snapshot.Handle);
        if (activated) Hide();
        return activated;
    }

    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out int pid);

    private void HomeClick(object sender, RoutedEventArgs e) => OpenPrompt();
    private void SettingsClick(object sender, RoutedEventArgs e) => OpenSettings();
    private void UsageClick(object sender, RoutedEventArgs e) => OpenUsage();
    private void OptionsChanged(object sender, RoutedEventArgs e)
    {
        if (Dry) controller.Configure(controller.Settings);
        else controller.Stop();
        Report(Dry ? "仅演练" : "桌面操作已开启", Dry ? "演练只在本机预览指令。" :
            "切到目标窗口，按 Q + 空格。一次只执行一个动作，目标变化会中止操作。");
    }

    private void Example(object sender, RoutedEventArgs e)
    {
        Prompt.Text = (string)((Button)sender).Content;
        Prompt.Focus();
        Prompt.CaretIndex = Prompt.Text.Length;
    }
    private void RunClick(object sender, RoutedEventArgs e) => controller.Submit(Prompt.Text);
    private void PromptKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || e.IsRepeat) return;
        e.Handled = true;
        controller.Submit(Prompt.Text);
    }
    private void SessionClick(object sender, RoutedEventArgs e) => Toggle();
    private void QuitClick(object sender, RoutedEventArgs e) => Application.Current.Shutdown();
    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        if (EnrollingVoiceprint)
        {
            e.Handled = true;
            CancelVoiceWizard();
            return;
        }
        if (AsrPicker.IsDropDownOpen) return;
        e.Handled = true;
        CancelProbe();
        controller.Stop();
        Note("已停止。按 Q + 空格开始新会话。");
    }
    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (disposed || Dispatcher.HasShutdownStarted) return;
        e.Cancel = true;
        controller.Stop();
        ApiKey.Clear();
        CancelProbe();
        CancelAsrCheck();
        CancelVoiceWizard();
        CancelVoiceCheck();
        Hide();
    }

    private void LoadSettings()
    {
        var prefs = controller.Settings;
        if (probe == null) SaveStatus.Text = "密钥由 Windows DPAPI 加密，仅供当前用户使用。";
        Fast.Text = prefs.Fast;
        Slow.Text = prefs.Slow;
        Online.IsChecked = prefs.Online;
        UseMic.IsChecked = prefs.Microphone;
        LoadAsrSettings(prefs.AsrModelId);
        LoadVoiceSettings();
        Spoken.IsChecked = prefs.Spoken;
        try { Ack.Text = Notebook.Load(controller.MemoryPath).Ack ?? "好"; }
        catch { Ack.Text = ""; }
        ShowKeyStatus();
    }

    private void ShowKeyStatus() => KeyStatus.Text = controller.Vault.Exists
        ? "已在当前 Windows 用户下加密保存密钥。留空可保留原值。"
        : "未保存密钥。无需密钥即可使用本地固定指令。";

    private void SaveClick(object sender, RoutedEventArgs e)
    {
        CancelProbe();
        try
        {
            var prefs = controller.Settings with
            {
                Fast = Fast.Text.Trim(), Slow = Slow.Text.Trim(), Online = Online.IsChecked == true,
                Microphone = UseMic.IsChecked == true, Spoken = Spoken.IsChecked == true,
                AsrModelId = SelectedAsr?.Id ?? ""
            };
            if (!Preferences.ValidModel(prefs.Fast) || !Preferences.ValidModel(prefs.Slow) ||
                CommandPlanner.Sensitive(prefs.Fast) || CommandPlanner.Sensitive(prefs.Slow))
            { SaveStatus.Text = "请用 provider/model 格式填写模型名。"; return; }
            string key = ApiKey.Password.Trim();
            if (key.Any(c => c <= ' ' || c >= 127))
            { SaveStatus.Text = "密钥中含有空格或无效字符。"; return; }
            if (prefs.Online && key.Length == 0 && !controller.Vault.Exists)
            { SaveStatus.Text = "请先输入密钥，或关闭在线模型。"; return; }
            var book = Notebook.Load(controller.MemoryPath);
            string ack = Ack.Text.Trim();
            bool changed = ack != (book.Ack ?? "好");
            if (changed && (CommandPlanner.Sensitive(ack) || !book.Answer(ack)))
            { SaveStatus.Text = "请填写简短、不含敏感信息的应声词。"; return; }
            if (key.Length != 0) controller.Vault.Save(key);
            if (changed) book.Save(controller.MemoryPath);
            prefs.Save(profile);
            if (controller.Settings.AsrModelId != prefs.AsrModelId) AsrStatus("");
            controller.Configure(prefs);
            ShowKeyStatus();
            RefreshMode();
            SaveStatus.Text = "已保存。下次会话将使用新设置。";
        }
        catch { SaveStatus.Text = "设置未能全部保存，请检查当前用户的存储权限。"; }
        finally { ApiKey.Clear(); }
    }

    private void CancelProbe()
    {
        probe?.Cancel();
        probe = null;
        TestKey.IsEnabled = true;
    }

    private async void TestKeyClick(object sender, RoutedEventArgs e)
    {
        CancelProbe();
        using var attempt = new CancellationTokenSource();
        probe = attempt;
        TestKey.IsEnabled = false;
        try
        {
            var key = ApiKey.Password.Trim();
            if (key.Length == 0) key = controller.Vault.Load();
            if (string.IsNullOrEmpty(key)) { SaveStatus.Text = "请先输入密钥。"; return; }
            using var client = new Brain();
            SaveStatus.Text = "正在验证连接…";
            var valid = await client.AcceptsAsync(key, attempt.Token);
            if (!attempt.IsCancellationRequested) SaveStatus.Text = valid switch
            {
                true => "连接成功。新密钥需点击保存后生效。",
                false => "验证未通过，请核对密钥。", null => "暂时无法连接，请检查网络。"
            };
        }
        catch (OperationCanceledException) { }
        catch { if (!attempt.IsCancellationRequested) SaveStatus.Text = "无法验证密钥。"; }
        finally { if (probe == attempt) { TestKey.IsEnabled = true; probe = null; } }
    }

    private void ClearKeyClick(object sender, RoutedEventArgs e)
    {
        CancelProbe();
        ApiKey.Clear();
        try
        {
            var offline = controller.Settings with { Online = false };
            controller.Configure(offline);
            Online.IsChecked = false;
            controller.Vault.Clear();
            offline.Save(profile);
            ShowKeyStatus();
            RefreshMode();
            SaveStatus.Text = "密钥已清除，在线模型已关闭。";
        }
        catch { SaveStatus.Text = "未能完成清除，请检查存储权限。"; }
    }

    private void MemoryClick(object sender, RoutedEventArgs e) => OpenMemory();
    internal void OpenMemory()
    {
        try
        {
            if (!File.Exists(controller.MemoryPath)) new Notebook().Save(controller.MemoryPath);
            using var editor = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "notepad.exe"))
            { UseShellExecute = false, ArgumentList = { controller.MemoryPath } });
        }
        catch { Note("无法打开记忆文档，请检查文件权限。"); }
    }

    private void RenderUsage()
    {
        UsageRows.Children.Clear();
        foreach (var (label, days) in new (string, int?)[] { ("今天", 1), ("近 7 天", 7), ("近 30 天", 30), ("累计", null) })
        {
            var row = new DockPanel();
            row.Children.Add(new TextBlock { Text = label, Width = 110, FontWeight = FontWeights.SemiBold });
            row.Children.Add(new TextBlock { Text = controller.Total(days).Summary, Foreground = (Brush)FindResource("Quiet") });
            UsageRows.Children.Add(new Border { Child = row, Padding = new Thickness(18, 16, 18, 16),
                Margin = new Thickness(0, 0, 0, 9), CornerRadius = new CornerRadius(12), Background = (Brush)FindResource("Tile") });
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        CancelProbe();
        voiceEnrollment?.Cancel();
        voiceModelWork?.Cancel();
        asrWork?.Cancel();
        asrWork = null;
        controller.Dispose();
        hud.Dismiss();
    }
}
