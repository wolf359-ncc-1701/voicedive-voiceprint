using VoiceDive.Core;

namespace VoiceDive.Platform.Windows;

/// <summary>
/// M2 window vision contract. Implementations must revalidate the snapshot before and after capture,
/// keep pixels in memory only and return only non-sensitive, screen-relative OCR labels. Never
/// synthesize a UIA runtime ID. OCR labels are informational until an independent live hit test exists.
/// </summary>
public interface IWindowVision
{
    Task<IReadOnlyList<ScreenItem>> ReadLabelsAsync(DesktopSnapshot window, CancellationToken token);
    /// <summary>Captures only the pinned target window as an in-memory JPEG (long edge &lt;= 2560, quality 70).</summary>
    Task<byte[]?> CaptureJpegAsync(DesktopSnapshot window, CancellationToken token);
    /// <summary>Non-activating highlight removed on cancellation, target change or disposal.</summary>
    IDisposable? Highlight(DesktopSnapshot window, CancellationToken token);
}

/// <summary>No-op fallback when vision capture and overlay are explicitly disabled.</summary>
public sealed class NoWindowVision : IWindowVision
{
    public Task<IReadOnlyList<ScreenItem>> ReadLabelsAsync(DesktopSnapshot window, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Task.FromResult<IReadOnlyList<ScreenItem>>([]);
    }
    public Task<byte[]?> CaptureJpegAsync(DesktopSnapshot window, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Task.FromResult<byte[]?>(null);
    }
    public IDisposable? Highlight(DesktopSnapshot window, CancellationToken token) => null;
}
