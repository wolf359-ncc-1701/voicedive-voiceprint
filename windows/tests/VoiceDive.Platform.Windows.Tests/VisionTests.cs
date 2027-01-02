using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VoiceDive.Core;
using VoiceDive.Platform.Windows;

namespace VoiceDive.Platform.Windows.Tests;

[Collection("Fixture desktop")]
public sealed class VisionTests
{
    [Fact]
    public void EncodeJpegRespectsLongEdgeAndProducesValidJpeg()
    {
        int w = 3200, h = 1600;
        var bgra = new byte[w * h * 4];
        for (int i = 0; i < bgra.Length; i += 4) { bgra[i] = 40; bgra[i + 1] = 120; bgra[i + 2] = 220; bgra[i + 3] = 255; }
        var jpeg = WindowsVision.EncodeJpeg(bgra, w, h, maxLongEdge: 2560, quality: 70);
        Assert.True(jpeg.Length > 100);
        Assert.Equal(0xFF, jpeg[0]);
        Assert.Equal(0xD8, jpeg[1]);
        using var stream = new MemoryStream(jpeg);
        var decoder = new JpegBitmapDecoder(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        var frame = Assert.Single(decoder.Frames);
        Assert.Equal(2560, frame.PixelWidth);
        Assert.Equal(1280, frame.PixelHeight);
    }

    [Fact]
    public async Task UnavailableSnapshotBlocksCaptureAndOcrAndRespectsCancellation()
    {
        var desktop = new DesktopAutomation(new AppIndex(), restrictedProcessId: -1);
        var blocked = await desktop.CaptureAsync();
        Assert.False(blocked.IsAvailable);

        var vision = new WindowsVision(restrictedProcessId: -1);
        Assert.Null(await vision.CaptureJpegAsync(blocked, default));
        Assert.Empty(await vision.ReadLabelsAsync(blocked, default));
        Assert.Null(vision.Highlight(blocked, default));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            vision.CaptureJpegAsync(blocked, new CancellationToken(true)));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            vision.ReadLabelsAsync(blocked, new CancellationToken(true)));
    }

    [Fact]
    public async Task OcrRecognizesRenderedTextFiltersSecretsAndNeverSynthesizesRuntimeId()
    {
        Assert.True(WindowsVision.IsSensitiveText("密码 123456"));
        Assert.True(WindowsVision.IsSensitiveText("sk-or-v1-abcdefghijklmnop"));
        Assert.True(WindowsVision.IsSensitiveText("Bearer secret-token"));
        Assert.False(WindowsVision.IsSensitiveText("VoiceDive OK"));

        if (WindowsVision.SelectOcrEngine() is null) return;

        var (pixels, width, height) = await RenderTestCardAsync();
        var origin = new ScreenRect(100, 200, width, height);
        var items = await WindowsVision.RecognizeBitmapAsync(pixels, width, height, origin, default);
        Assert.NotEmpty(items);
        Assert.All(items, i =>
        {
            Assert.Equal("文字", i.Kind);
            Assert.Equal(ItemSource.Text, i.Source);
            Assert.False(i.Secure);
            Assert.Null(i.RuntimeId);
            Assert.True(i.Frame.X >= origin.X && i.Frame.Y >= origin.Y);
            Assert.DoesNotContain("sk-testtoken", i.Name, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("密码", i.Name, StringComparison.Ordinal);
        });
        Assert.Contains(items, i => i.Name.Contains("VoiceDive", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task GlowOverlaySetsClickThroughNoActivateAndCaptureExclusion()
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sta = new Thread(() =>
        {
            try
            {
                using var glow = new GlowOverlay(0, new ScreenRect(-4000, -4000, 320, 200));
                glow.BeginTracking();
                Assert.NotEqual(0, glow.OverlayHandle);
                var exStyle = GetWindowLongPtr(glow.OverlayHandle, -20);
                Assert.True((exStyle & 0x20) != 0, "WS_EX_TRANSPARENT missing");
                Assert.True((exStyle & 0x08000000) != 0, "WS_EX_NOACTIVATE missing");
                Assert.True((exStyle & 0x80) != 0, "WS_EX_TOOLWINDOW missing");
                Assert.True(glow.CaptureExcluded, "SetWindowDisplayAffinity failed");
                Assert.True(GetWindowDisplayAffinity(glow.OverlayHandle, out uint affinity) && affinity == 0x11,
                    "WDA_EXCLUDEFROMCAPTURE not reported by Win32");
                glow.Dispose();
                Assert.False(glow.IsVisible);
                done.TrySetResult();
            }
            catch (Exception ex) { done.TrySetException(ex); }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        }) { IsBackground = true };
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(15));
    }

    private static Task<(byte[] Pixels, int Width, int Height)> RenderTestCardAsync()
    {
        var tcs = new TaskCompletionSource<(byte[], int, int)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var sta = new Thread(() =>
        {
            try
            {
                const int w = 640, h = 240;
                var panel = new StackPanel { Width = w, Height = h, Background = Brushes.White, Margin = new Thickness(0) };
                panel.Children.Add(new TextBlock
                {
                    Text = "VoiceDive Ready",
                    FontSize = 36, FontWeight = FontWeights.Bold, Foreground = Brushes.Black,
                    Margin = new Thickness(24, 24, 24, 12)
                });
                panel.Children.Add(new TextBlock
                {
                    Text = "密码 123456 sk-testtoken987654321",
                    FontSize = 28, Foreground = Brushes.Black,
                    Margin = new Thickness(24, 12, 24, 12)
                });
                panel.Measure(new Size(w, h));
                panel.Arrange(new Rect(0, 0, w, h));
                panel.UpdateLayout();
                var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
                rtb.Render(panel);
                var pixels = new byte[w * h * 4];
                rtb.CopyPixels(pixels, w * 4, 0);
                tcs.TrySetResult((pixels, w, h));
            }
            catch (Exception ex) { tcs.TrySetException(ex); }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        }) { IsBackground = true };
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        return tcs.Task.WaitAsync(TimeSpan.FromSeconds(15));
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern nint GetWindowLongPtr(nint hwnd, int index);
    [DllImport("user32.dll")]
    private static extern bool GetWindowDisplayAffinity(nint hwnd, out uint affinity);
}
