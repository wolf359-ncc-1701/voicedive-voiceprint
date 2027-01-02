using System.Windows;
using System.Windows.Controls;
using VoiceDive.Platform.Windows;

namespace VoiceDive.App;

public partial class MainWindow
{
    private sealed record AsrChoice(string Id, string Name);
    private CancellationTokenSource? asrWork;
    private bool downloadingAsr, loadingAsr;
    private AsrModel? SelectedAsr => AsrPicker.SelectedItem is AsrChoice { Id.Length: > 0 } choice
        ? AsrModels.Find(choice.Id) : null;

    private void LoadAsrSettings(string id)
    {
        SettingsScroll.ScrollToTop();
        // Navigating to another page does not detach or change a user-initiated download.
        if (downloadingAsr) return;
        loadingAsr = true;
        try
        {
            AsrPicker.ItemsSource ??= new[] { new AsrChoice("", "Windows 本机语音") }
                .Concat(AsrModels.All.Select(m => new AsrChoice(m.Id, $"sherpa-onnx  ·  {m.Name}"))).ToArray();
            AsrPicker.SelectedValue = id;
            if (AsrPicker.SelectedIndex < 0) AsrPicker.SelectedIndex = 0;
        }
        finally { loadingAsr = false; }
        if (id.Length > 0 && SelectedAsr == null)
            AsrStatus("已保存的识别模型不在当前清单中，将改用 Windows 语音。");
        _ = RefreshAsrAsync();
    }

    // Keep actual session diagnostics independent from the selected model's cache status.
    // The controller passes fixed, user-facing messages, never transcripts or exception text.
    internal void AsrStatus(string message)
    {
        if (Dispatcher.HasShutdownStarted || disposed) return;
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => AsrStatus(message));
            return;
        }
        AsrRuntimeStatus.Text = message;
        AsrRuntimeStatus.Visibility = string.IsNullOrWhiteSpace(message) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void AsrSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (loadingAsr || downloadingAsr) return;
        SaveStatus.Text = (SelectedAsr?.Id ?? "") == controller.Settings.AsrModelId
            ? "已选择当前使用的识别引擎。" : "点击「保存设置」应用所选引擎。";
        _ = RefreshAsrAsync();
    }

    private void CancelAsrCheck()
    {
        if (downloadingAsr) return;
        asrWork?.Cancel();
        asrWork = null;
    }

    private void VerifyAsrClick(object sender, RoutedEventArgs e) => _ = RefreshAsrAsync();

    private void DownloadAsrClick(object sender, RoutedEventArgs e)
    {
        if (!downloadingAsr) { _ = RefreshAsrAsync(download: true); return; }
        AsrDownload.IsEnabled = false;
        AsrCacheStatus.Text = "正在取消下载…";
        asrWork?.Cancel();
    }

    private async Task RefreshAsrAsync(bool download = false)
    {
        if (disposed || downloadingAsr) return;
        CancelAsrCheck();
        var model = SelectedAsr;
        AsrVerify.Visibility = AsrDownload.Visibility = model == null ? Visibility.Collapsed : Visibility.Visible;
        if (model == null)
        {
            AsrCacheStatus.Text = "使用系统安装的语音包。不可用时切换到文字输入。";
            return;
        }

        using var job = new CancellationTokenSource();
        asrWork = job;
        downloadingAsr = download;
        AsrPicker.IsEnabled = !download;
        AsrVerify.IsEnabled = false;
        AsrDownload.IsEnabled = download;
        string size = $"{model.DownloadBytes / 1048576d:0.#} MiB";
        string caption = $"下载模型 · {size}";
        AsrDownload.Content = download ? "取消下载" : caption;
        AsrProgress.Visibility = download ? Visibility.Visible : Visibility.Collapsed;
        AsrProgress.Value = 0;
        AsrCacheStatus.Text = download ? $"正在下载 {size}…" : "正在校验本地模型…";
        bool ready = false;
        try
        {
            if (download)
            {
                var progress = new Progress<double>(fraction =>
                {
                    if (disposed || asrWork != job || job.IsCancellationRequested || !double.IsFinite(fraction)) return;
                    AsrProgress.Value = Math.Clamp(fraction, 0, 1);
                    AsrCacheStatus.Text = fraction >= 1 ? "下载完成，正在校验…" : $"正在下载 {size} · {AsrProgress.Value:P0}";
                });
                await Task.Run(() => model.DownloadAsync(progress, job.Token), job.Token);
                job.Token.ThrowIfCancellationRequested();
                AsrCacheStatus.Text = "正在校验下载文件…";
            }
            var status = await Task.Run(() => model.CheckAsync(job.Token), job.Token);
            if (disposed || asrWork != job) return;
            job.Token.ThrowIfCancellationRequested();
            ready = status.Ready;
            AsrCacheStatus.Text = ready
                ? status.Message
                : $"{status.Message}  将尝试 Windows 语音，必要时切换到文字输入。";
        }
        catch (OperationCanceledException) when (job.IsCancellationRequested)
        {
            if (!disposed && asrWork == job) AsrCacheStatus.Text = "已取消下载。可重新校验本地文件。";
        }
        catch (Exception)
        {
            if (!disposed && asrWork == job)
                AsrCacheStatus.Text = download ? "下载或校验失败，请检查网络和磁盘空间后重试。"
                    : "无法验证本地文件，将尝试 Windows 语音或文字输入。";
        }
        finally
        {
            if (asrWork == job && !disposed)
            {
                asrWork = null;
                downloadingAsr = false;
                AsrPicker.IsEnabled = AsrVerify.IsEnabled = true;
                AsrDownload.IsEnabled = !ready;
                AsrDownload.Content = ready ? "已下载" : caption;
                AsrProgress.Visibility = Visibility.Collapsed;
            }
        }
    }
}
