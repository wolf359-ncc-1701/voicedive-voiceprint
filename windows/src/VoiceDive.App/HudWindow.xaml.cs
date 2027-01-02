using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace VoiceDive.App;

public partial class HudWindow : Window
{
    private const int ExStyle = -20, NoActivate = 0x08000000, ToolWindow = 0x80;
    private readonly DispatcherTimer hide = new() { Interval = TimeSpan.FromSeconds(5) };
    private TaskCompletionSource<bool>? decision;
    public event Action? StopRequested, TypeRequested;
    public bool CaptureExcluded { get; private set; }
    public HudWindow()
    {
        InitializeComponent();
        hide.Tick += (_, _) => { hide.Stop(); if (decision == null) Hide(); };
        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            SetWindowLongPtr(hwnd, ExStyle, GetWindowLongPtr(hwnd, ExStyle) | NoActivate | ToolWindow);
            CaptureExcluded = SetWindowDisplayAffinity(hwnd, 0x11);
        };
    }
    public void Present(string title, string message, string stats, bool linger = false)
    {
        if (decision != null) return;
        hide.Stop();
        State.Text = title; Line.Text = message; Stats.Text = stats;
        Details.ScrollToTop();
        if (!IsVisible) Show();
        Reposition();
        if (!linger) hide.Start();
    }
    public void UpdateStats(string text) { if (decision == null) Stats.Text = text; }
    internal void SetSpeakerNote(string note)
    {
        SpeakerNote.Text = note;
        SpeakerNote.Visibility = note.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (IsVisible) Reposition();
    }
    private void Reposition()
    {
        UpdateLayout();
        var work = SystemParameters.WorkArea;
        Left = work.Left + (work.Width - ActualWidth) / 2;
        Top = work.Bottom - ActualHeight - 32;
    }
    public async Task<bool> AskAsync(string description, CancellationToken token)
    {
        if (decision != null) return false;
        var pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Confirmation.Visibility = Visibility.Visible;
        Present("请确认", description, "20 秒后自动取消", true);
        decision = pending;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        using var registration = timeout.Token.Register(() => pending.TrySetResult(false));
        try { return await pending.Task; }
        finally
        {
            decision = null;
            Confirmation.Visibility = Visibility.Collapsed;
            Reposition();
        }
    }
    public void Dismiss() { decision?.TrySetResult(false); hide.Stop(); if (IsVisible) Hide(); }
    private void YesClick(object sender, RoutedEventArgs e) => decision?.TrySetResult(true);
    private void CancelClick(object sender, RoutedEventArgs e) => decision?.TrySetResult(false);
    private void TypeClick(object sender, RoutedEventArgs e) { Dismiss(); TypeRequested?.Invoke(); }
    private void StopClick(object sender, RoutedEventArgs e) { Dismiss(); StopRequested?.Invoke(); }
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern nint GetWindowLongPtr(nint hwnd,int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern nint SetWindowLongPtr(nint hwnd,int index,nint value);
    [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(nint hwnd, uint affinity);
}
