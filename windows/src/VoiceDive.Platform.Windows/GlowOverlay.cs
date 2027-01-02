using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using VoiceDive.Core;

namespace VoiceDive.Platform.Windows;

/// <summary>
/// Soft blue gradient edge glow along the pinned target window while VoiceDive is working.
/// Click-through, non-activating, excluded from screen capture, and DPI-aware.
/// </summary>
internal sealed class GlowOverlay : Window, IDisposable
{
    private const int GwlExStyle = -20;
    private const nint WsExTransparent = 0x20, WsExToolWindow = 0x80, WsExNoActivate = 0x08000000;
    private const uint WdaExcludeFromCapture = 0x11;

    private readonly nint targetHwnd;
    private readonly int? restrictedPid;
    private readonly DispatcherTimer tracker;
    private readonly Border ring;
    private bool disposed;

    public nint OverlayHandle { get; private set; }
    public bool CaptureExcluded { get; private set; }

    public GlowOverlay(nint targetHwnd, ScreenRect initialBounds, int? restrictedPid = null)
    {
        this.targetHwnd = targetHwnd;
        this.restrictedPid = restrictedPid;

        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        IsHitTestVisible = false;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.Manual;

        var gradient = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 1),
            GradientStops =
            {
                new GradientStop(Color.FromRgb(0x35, 0x66, 0xF0), 0.00),
                new GradientStop(Color.FromRgb(0xA7, 0xC4, 0xFF), 0.28),
                new GradientStop(Color.FromRgb(0xD9, 0xEC, 0xFF), 0.50),
                new GradientStop(Color.FromRgb(0x35, 0x66, 0xF0), 0.74),
                new GradientStop(Color.FromRgb(0x1A, 0x2B, 0x72), 1.00)
            }
        };
        gradient.Freeze();

        ring = new Border
        {
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(3.5),
            BorderBrush = gradient,
            Background = Brushes.Transparent,
            Margin = new Thickness(2),
            IsHitTestVisible = false,
            Effect = new DropShadowEffect
            {
                Color = Color.FromRgb(0x35, 0x66, 0xF0),
                BlurRadius = 18,
                ShadowDepth = 0,
                Opacity = 0.85
            }
        };
        Content = ring;

        SourceInitialized += (_, _) =>
        {
            OverlayHandle = new WindowInteropHelper(this).Handle;
            var style = GetWindowLongPtr(OverlayHandle, GwlExStyle);
            SetWindowLongPtr(OverlayHandle, GwlExStyle, style | WsExTransparent | WsExNoActivate | WsExToolWindow);
            CaptureExcluded = SetWindowDisplayAffinity(OverlayHandle, WdaExcludeFromCapture);
            PositionTo(initialBounds);
            StartBreathing();
        };

        tracker = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(80)
        };
        tracker.Tick += (_, _) => SyncBounds();
        PositionTo(initialBounds);
    }

    public void BeginTracking()
    {
        if (disposed) return;
        if (!IsVisible) Show();
        SyncBounds();
        if (targetHwnd != 0) tracker.Start();
    }

    private void StartBreathing()
    {
        if (!SystemParameters.ClientAreaAnimation) return;
        var pulse = new DoubleAnimation(1.0, 0.74, TimeSpan.FromSeconds(1.5))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
        };
        ring.BeginAnimation(OpacityProperty, pulse);
    }

    private void SyncBounds()
    {
        if (disposed || targetHwnd == 0) return;
        if (!WindowSecurity.OnUserDesktop() || WindowSecurity.GetForegroundWindow() != targetHwnd ||
            WindowSecurity.Inspect(targetHwnd, restrictedPid) == null)
        {
            if (IsVisible) Hide();
            return;
        }
        if (WindowSecurity.ExtendedBounds(targetHwnd) is { } bounds)
        {
            PositionTo(bounds);
            if (!IsVisible) Show();
        }
    }

    private void PositionTo(ScreenRect physical)
    {
        if (physical.Width <= 0 || physical.Height <= 0) return;
        var transform = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
        var topLeft = transform.Transform(new Point(physical.X, physical.Y));
        var bottomRight = transform.Transform(new Point(physical.X + physical.Width, physical.Y + physical.Height));
        double w = Math.Max(1, bottomRight.X - topLeft.X);
        double h = Math.Max(1, bottomRight.Y - topLeft.Y);
        if (Math.Abs(Left - topLeft.X) > 0.5) Left = topLeft.X;
        if (Math.Abs(Top - topLeft.Y) > 0.5) Top = topLeft.Y;
        if (Math.Abs(Width - w) > 0.5) Width = w;
        if (Math.Abs(Height - h) > 0.5) Height = h;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        tracker.Stop();
        ring.BeginAnimation(OpacityProperty, null);
        if (IsVisible) Hide();
        Close();
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern nint GetWindowLongPtr(nint hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern nint SetWindowLongPtr(nint hwnd, int index, nint value);
    [DllImport("user32.dll")]
    private static extern bool SetWindowDisplayAffinity(nint hwnd, uint affinity);
}
