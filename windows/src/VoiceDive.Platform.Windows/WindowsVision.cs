using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VoiceDive.Core;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Security.Cryptography;

namespace VoiceDive.Platform.Windows;

/// <summary>
/// Single-window in-memory capture, local Windows.Media.Ocr label extraction and click-through glow overlay.
/// Revalidates window identity, user desktop and security gates both before and after pixel capture.
/// </summary>
public sealed class WindowsVision : IWindowVision
{
    public const int MaxLongEdge = 2560;
    public const int DefaultJpegQuality = 70;
    private const uint PwRenderFullContent = 0x00000002;
    private static readonly Regex SecretPattern = new(
        @"(?i)(?:\bsk-[a-z0-9_-]{10,}|\bbearer\s+\S+|-----BEGIN [^\r\n]*PRIVATE KEY-----)",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(150));

    private readonly int? restrictedPid;
    private readonly Dispatcher? uiDispatcher;

    public WindowsVision(int? restrictedProcessId = null, Dispatcher? dispatcher = null)
    {
        restrictedPid = restrictedProcessId;
        uiDispatcher = dispatcher;
    }

    internal sealed record CapturedFrame(byte[] Pixels, int Width, int Height, ScreenRect Bounds);

    public async Task<IReadOnlyList<ScreenItem>> ReadLabelsAsync(DesktopSnapshot window, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var frame = await Task.Run(() => CaptureWindow(window, token), token).ConfigureAwait(false);
        if (frame is null) return [];
        try
        {
            return await RecognizeBitmapAsync(frame.Pixels, frame.Width, frame.Height, frame.Bounds, token)
                .ConfigureAwait(false);
        }
        finally { CryptographicOperations.ZeroMemory(frame.Pixels); }
    }

    public async Task<byte[]?> CaptureJpegAsync(DesktopSnapshot window, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var frame = await Task.Run(() => CaptureWindow(window, token), token).ConfigureAwait(false);
        if (frame is null) return null;
        try { return EncodeJpeg(frame.Pixels, frame.Width, frame.Height, MaxLongEdge, DefaultJpegQuality); }
        finally { CryptographicOperations.ZeroMemory(frame.Pixels); }
    }

    public IDisposable? Highlight(DesktopSnapshot window, CancellationToken token)
    {
        if (token.IsCancellationRequested || !CanInspect(window, out var front)) return null;
        var dispatcher = uiDispatcher ?? Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished) return null;
        var bounds = WindowSecurity.ExtendedBounds(front.Handle) ?? front.Frame;
        return new GlowHandle(dispatcher, front.Handle, bounds, restrictedPid, token);
    }

    private bool CanInspect(DesktopSnapshot window, out WindowSecurity.Identity front)
    {
        front = null!;
        if (!window.IsAvailable || window.FocusSecure || window.Front is not { } identity) return false;
        if (Gate.IsHidden(identity.ProcessName, identity.Title)) return false;
        if (!WindowSecurity.OnUserDesktop() || WindowSecurity.GetForegroundWindow() != identity.Handle) return false;
        if (WindowSecurity.Inspect(identity.Handle, restrictedPid) != identity) return false;
        front = identity;
        return true;
    }

    private CapturedFrame? CaptureWindow(DesktopSnapshot window, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!CanInspect(window, out var front)) return null;
        var bounds = WindowSecurity.ExtendedBounds(front.Handle) ?? front.Frame;
        int width = (int)Math.Round(bounds.Width), height = (int)Math.Round(bounds.Height);
        if (width is < 16 or > 16384 || height is < 16 or > 16384) return null;

        byte[]? pixels = CaptureHwndBgra(front.Handle, width, height);
        if (pixels is null) return null;
        if (token.IsCancellationRequested || !CanInspect(window, out _))
        {
            CryptographicOperations.ZeroMemory(pixels);
            return null;
        }
        return new CapturedFrame(pixels, width, height, bounds);
    }

    private static byte[]? CaptureHwndBgra(nint hwnd, int width, int height)
    {
        nint screenDc = GetDC(0);
        if (screenDc == 0) return null;
        nint memDc = 0, dib = 0, old = 0;
        try
        {
            memDc = CreateCompatibleDC(screenDc);
            if (memDc == 0) return null;
            var info = new BitmapInfo
            {
                Header = new BitmapInfoHeader
                {
                    Size = (uint)Marshal.SizeOf<BitmapInfoHeader>(),
                    Width = width,
                    Height = -height, // top-down DIB
                    Planes = 1,
                    BitCount = 32,
                    Compression = 0 // BI_RGB
                }
            };
            dib = CreateDIBSection(memDc, ref info, 0, out nint bits, 0, 0);
            if (dib == 0 || bits == 0) return null;
            old = SelectObject(memDc, dib);
            if (!PrintWindow(hwnd, memDc, PwRenderFullContent)) return null;
            int length = checked(width * height * 4);
            var pixels = new byte[length];
            Marshal.Copy(bits, pixels, 0, length);
            // Reject an all-zero buffer (e.g. protected/unavailable compositor surface).
            if (!HasVisiblePixels(pixels))
            {
                CryptographicOperations.ZeroMemory(pixels);
                return null;
            }
            return pixels;
        }
        finally
        {
            if (old != 0 && memDc != 0) SelectObject(memDc, old);
            if (dib != 0) DeleteObject(dib);
            if (memDc != 0) DeleteDC(memDc);
            ReleaseDC(0, screenDc);
        }
    }

    private static bool HasVisiblePixels(ReadOnlySpan<byte> bgra)
    {
        int step = Math.Max(4, (bgra.Length / 4096) & ~3);
        for (int i = 0; i + 3 < bgra.Length; i += step)
            if ((bgra[i] | bgra[i + 1] | bgra[i + 2] | bgra[i + 3]) != 0) return true;
        return false;
    }

    internal static byte[] EncodeJpeg(byte[] bgraPixels, int width, int height,
        int maxLongEdge = MaxLongEdge, int quality = DefaultJpegQuality)
    {
        if (width <= 0 || height <= 0 || bgraPixels.Length < checked(width * height * 4))
            throw new ArgumentException("Invalid BGRA bitmap dimensions.");
        BitmapSource source = BitmapSource.Create(
            width, height, 96, 96, PixelFormats.Bgra32, null, bgraPixels, width * 4);
        int longest = Math.Max(width, height);
        if (longest > maxLongEdge)
        {
            double scale = (double)maxLongEdge / longest;
            source = new TransformedBitmap(source, new ScaleTransform(scale, scale));
        }
        source.Freeze();
        var encoder = new JpegBitmapEncoder { QualityLevel = Math.Clamp(quality, 1, 100) };
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(source));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    internal static OcrEngine? SelectOcrEngine()
    {
        foreach (string tag in new[] { "zh-Hans-CN", "zh-Hans" })
        {
            var lang = new global::Windows.Globalization.Language(tag);
            if (OcrEngine.IsLanguageSupported(lang) && OcrEngine.TryCreateFromLanguage(lang) is { } zh)
                return zh;
        }
        if (OcrEngine.TryCreateFromUserProfileLanguages() is { } profile) return profile;
        var en = new global::Windows.Globalization.Language("en-US");
        return OcrEngine.IsLanguageSupported(en) ? OcrEngine.TryCreateFromLanguage(en) : null;
    }

    internal static bool IsSensitiveText(string text)
    {
        if (Notebook.IsSecret(text)) return true;
        try { return SecretPattern.IsMatch(text); }
        catch (RegexMatchTimeoutException) { return true; }
    }

    internal static async Task<IReadOnlyList<ScreenItem>> RecognizeBitmapAsync(
        byte[] bgraPixels, int width, int height, ScreenRect origin, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var engine = SelectOcrEngine();
        if (engine is null || width <= 0 || height <= 0 || bgraPixels.Length < checked(width * height * 4))
            return [];
        var buffer = CryptographicBuffer.CreateFromByteArray(bgraPixels);
        using var softwareBitmap = SoftwareBitmap.CreateCopyFromBuffer(
            buffer, BitmapPixelFormat.Bgra8, width, height, BitmapAlphaMode.Premultiplied);
        var result = await engine.RecognizeAsync(softwareBitmap).AsTask(token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (result?.Lines is null || result.Lines.Count == 0) return [];

        var items = new List<ScreenItem>(Math.Min(60, result.Lines.Count));
        foreach (var line in result.Lines)
        {
            if (items.Count >= 60) break;
            var text = (line.Text ?? "").Trim();
            if (text.Length is 0 or > 256 || IsSensitiveText(text)) continue;
            var rect = LineBounds(line, origin);
            if (rect.Width <= 0 || rect.Height <= 0) continue;
            // Never synthesize a UIA RuntimeId for OCR labels.
            items.Add(new ScreenItem("文字", text, rect, ItemSource.Text, Secure: false, RuntimeId: null));
        }
        return items.AsReadOnly();
    }

    private static ScreenRect LineBounds(OcrLine line, ScreenRect origin)
    {
        if (line.Words is null || line.Words.Count == 0) return default;
        double minX = double.PositiveInfinity, minY = double.PositiveInfinity;
        double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;
        foreach (var word in line.Words)
        {
            var r = word.BoundingRect;
            minX = Math.Min(minX, r.X);
            minY = Math.Min(minY, r.Y);
            maxX = Math.Max(maxX, r.X + r.Width);
            maxY = Math.Max(maxY, r.Y + r.Height);
        }
        if (!double.IsFinite(minX + minY + maxX + maxY) || maxX <= minX || maxY <= minY) return default;
        return new ScreenRect(origin.X + minX, origin.Y + minY, maxX - minX, maxY - minY);
    }

    private sealed class GlowHandle : IDisposable
    {
        private readonly Dispatcher dispatcher;
        private readonly CancellationTokenRegistration registration;
        private GlowOverlay? overlay;
        private int disposed;

        public GlowHandle(Dispatcher dispatcher, nint hwnd, ScreenRect bounds, int? restrictedPid, CancellationToken token)
        {
            this.dispatcher = dispatcher;
            dispatcher.BeginInvoke(() =>
            {
                if (Volatile.Read(ref disposed) != 0 || token.IsCancellationRequested) return;
                overlay = new GlowOverlay(hwnd, bounds, restrictedPid);
                overlay.BeginTracking();
            });
            registration = token.Register(Dispose);
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            registration.Dispose();
            if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished) return;
            dispatcher.BeginInvoke(() =>
            {
                overlay?.Dispose();
                overlay = null;
            });
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public uint Size;
        public int Width, Height;
        public ushort Planes, BitCount;
        public uint Compression, SizeImage;
        public int XPelsPerMeter, YPelsPerMeter;
        public uint ClrUsed, ClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public BitmapInfoHeader Header;
        public uint Colors;
    }

    [DllImport("user32.dll")] private static extern nint GetDC(nint hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint hwnd, nint dc);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc, nint obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint obj);
    [DllImport("gdi32.dll")] private static extern nint CreateDIBSection(nint dc, ref BitmapInfo info, uint usage, out nint bits, nint section, uint offset);
    [DllImport("user32.dll")] private static extern bool PrintWindow(nint hwnd, nint dc, uint flags);
}
