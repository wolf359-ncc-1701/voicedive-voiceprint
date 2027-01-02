using VoiceDive.Core;

namespace VoiceDive.Platform.Windows;

/// <summary>
/// Optional M2 fallback. Implementations must revalidate the snapshot before and after capture,
/// keep pixels local and return only non-sensitive, window-relative OCR labels. Never synthesize
/// a UIA runtime ID. OCR labels are informational until an independent live hit test exists.
/// </summary>
public interface IWindowVision
{
    Task<IReadOnlyList<ScreenItem>> ReadLabelsAsync(DesktopSnapshot window, CancellationToken token);
    /// <summary>Non-activating highlight removed on cancellation, target change or disposal.</summary>
    IDisposable? Highlight(DesktopSnapshot window, CancellationToken token);
}

/// <summary>M1 is UIA only. No screen pixels are captured and no overlay grants input permissions.</summary>
public sealed class NoWindowVision : IWindowVision
{
    public Task<IReadOnlyList<ScreenItem>> ReadLabelsAsync(DesktopSnapshot window, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Task.FromResult<IReadOnlyList<ScreenItem>>([]);
    }
    public IDisposable? Highlight(DesktopSnapshot window, CancellationToken token) => null;
}
