using System.Windows;
using VoiceDive.Platform.Windows;

namespace VoiceDive.App;

public partial class MainWindow
{
    private CancellationTokenSource? voiceModelWork, voiceEnrollment;
    private bool voiceReady, downloadingVoice, loadingVoice;

    // Keep the microphone exclusive until the recorder has stopped and cleared its buffer.
    internal bool EnrollingVoiceprint => voiceEnrollment != null || VoiceWizard.Visibility == Visibility.Visible;

    internal void VoiceprintStatus(string message)
    {
        if (disposed || Dispatcher.HasShutdownStarted) return;
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => VoiceprintStatus(message));
            return;
        }
        VoiceRuntimeStatus.Text = message;
        VoiceRuntimeStatus.Visibility = string.IsNullOrWhiteSpace(message) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void LoadVoiceSettings()
    {
        RefreshVoiceControls();
        if (voiceModelWork == null) _ = RefreshVoiceModelAsync(false);
    }

    private void RefreshVoiceControls()
    {
        var voice = controller.Voiceprint;
        bool enrolled = voice.Enrolled, exists = voice.HasStoredProfile;
        loadingVoice = true;
        try
        {
            VoiceThreshold.Value = Math.Round(controller.Settings.VoiceprintThreshold, 2);
            VoiceThresholdLabel.Text = VoiceThreshold.Value.ToString("F2");
            VoiceEnabled.IsChecked = enrolled && voice.Enabled;
            VoiceEnabled.IsEnabled = enrolled && (voiceReady || voice.Enabled);
            VoiceDelete.IsEnabled = exists;
            VoiceEnroll.IsEnabled = voiceReady && voiceModelWork == null && !InSession;
            VoiceEnroll.Content = exists ? "重新录入" : "录入声纹";
            VoiceProfileState.Text = !enrolled ? (exists ? "模板无效" : "尚未录入")
                : !voice.Enabled ? "已关闭" : voiceReady ? "已开启" : "等待模型";
        }
        finally { loadingVoice = false; }
    }

    private void VoiceEnabledClick(object sender, RoutedEventArgs e) =>
        ApplyVoiceChoice(VoiceEnabled.IsChecked == true, (float)VoiceThreshold.Value);

    private void VoiceThresholdChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (loadingVoice || disposed) return;
        ApplyVoiceChoice(controller.Voiceprint.Enabled, (float)Math.Round(e.NewValue, 2));
    }

    private void ApplyVoiceChoice(bool enabled, float threshold)
    {
        try
        {
            controller.ConfigureVoiceprint(enabled, threshold);
            if (!enabled) VoiceprintStatus("");
        }
        catch { VoiceprintStatus("未能保存声纹设置，请检查当前用户的存储权限。"); }
        RefreshVoiceControls();
    }

    private void VoiceDeleteClick(object sender, RoutedEventArgs e)
    {
        if (disposed || EnrollingVoiceprint) return;
        try
        {
            controller.Voiceprint.Delete();
            VoiceprintStatus("本机声纹已删除，过滤已关闭。");
            controller.ConfigureVoiceprint(false, controller.Settings.VoiceprintThreshold);
        }
        catch
        {
            VoiceprintStatus(controller.Voiceprint.HasStoredProfile
                ? "无法删除声纹，请检查文件权限。" : "已删除声纹，未能更新偏好设置。");
        }
        RefreshVoiceControls();
    }

    private void CancelVoiceCheck()
    {
        // An explicit download may continue while the user visits another page.
        if (!downloadingVoice) voiceModelWork?.Cancel();
    }

    private void VoiceDownloadClick(object sender, RoutedEventArgs e)
    {
        if (!downloadingVoice) { _ = RefreshVoiceModelAsync(!voiceReady); return; }
        VoiceDownload.IsEnabled = false;
        VoiceModelStatus.Text = "正在取消下载…";
        voiceModelWork?.Cancel();
    }

    private async Task RefreshVoiceModelAsync(bool download)
    {
        if (disposed || voiceModelWork != null) return;
        using var job = new CancellationTokenSource();
        var model = CamPlusModel.Cache;
        voiceModelWork = job;
        downloadingVoice = download;
        voiceReady = false;
        RefreshVoiceControls();
        VoiceDownload.IsEnabled = download;
        VoiceDownload.Content = download ? "取消下载" : "校验中…";
        VoiceDownloadProgress.Value = 0;
        VoiceDownloadProgress.Visibility = download ? Visibility.Visible : Visibility.Collapsed;
        VoiceModelStatus.Text = download ? "正在下载 CAM++…" : "正在校验本机模型…";
        try
        {
            if (download)
            {
                var progress = new Progress<double>(n =>
                {
                    if (disposed || voiceModelWork != job || job.IsCancellationRequested || !double.IsFinite(n)) return;
                    VoiceDownloadProgress.Value = Math.Clamp(n, 0, 1);
                    VoiceModelStatus.Text = n >= 1 ? "正在校验文件…" : $"正在下载 CAM++ · {VoiceDownloadProgress.Value:P0}";
                });
                await Task.Run(() => model.DownloadAsync(progress, job.Token), job.Token);
            }
            var status = await Task.Run(() => model.CheckAsync(job.Token), job.Token);
            job.Token.ThrowIfCancellationRequested();
            if (disposed) return;
            voiceReady = status.Ready;
            VoiceModelStatus.Text = voiceReady ? "CAM++ 已通过 SHA-256 校验" : status.Message;
        }
        catch (OperationCanceledException) when (job.IsCancellationRequested)
        {
            if (!disposed && download) VoiceModelStatus.Text = "已取消下载。";
        }
        catch
        {
            if (!disposed) VoiceModelStatus.Text = download ? "下载未完成，请检查网络或磁盘空间。" : "模型校验失败，请检查缓存目录。";
        }
        finally
        {
            voiceModelWork = null;
            downloadingVoice = false;
            if (!disposed)
            {
                VoiceDownload.IsEnabled = true;
                VoiceDownload.Content = voiceReady ? "重新校验" : $"下载模型 · {model.DownloadBytes / 1048576d:0.#} MiB";
                VoiceDownloadProgress.Visibility = Visibility.Collapsed;
                RefreshVoiceControls();
                if (!download && job.IsCancellationRequested && SettingsPane.IsVisible) _ = RefreshVoiceModelAsync(false);
            }
        }
    }

    private void VoiceEnrollClick(object sender, RoutedEventArgs e)
    {
        if (disposed || EnrollingVoiceprint || !voiceReady || InSession) return;
        VoiceWizard.Visibility = Visibility.Visible;
        SettingsScroll.Visibility = SettingsActions.Visibility = Visibility.Collapsed;
        SessionButton.IsEnabled = false;
        VoiceRecordingProgress.Value = 0;
        VoiceRemaining.Text = "15 秒";
        VoiceStep.Text = "准备好后再开始";
        VoiceWizardNotice.Text = "重新录入成功后，将替换当前声纹。";
        VoiceWizardNotice.Visibility = controller.Voiceprint.HasStoredProfile ? Visibility.Visible : Visibility.Collapsed;
        VoiceStart.IsEnabled = VoiceCancel.IsEnabled = true;
        VoiceCancel.Focus();
    }

    private void VoiceCancelClick(object sender, RoutedEventArgs e) => CancelVoiceWizard();

    private void CancelVoiceWizard()
    {
        if (!EnrollingVoiceprint || disposed) return;
        if (voiceEnrollment != null)
        {
            VoiceCancel.IsEnabled = false;
            VoiceStep.Text = "正在停止录音…";
            voiceEnrollment.Cancel();
        }
        else CloseVoiceWizard();
    }

    private void CloseVoiceWizard()
    {
        VoiceWizard.Visibility = Visibility.Collapsed;
        SettingsScroll.Visibility = SettingsActions.Visibility = Visibility.Visible;
        SessionButton.IsEnabled = true;
        RefreshVoiceControls();
        if (SettingsPane.IsVisible) VoiceEnroll.Focus();
    }

    private async void VoiceStartClick(object sender, RoutedEventArgs e)
    {
        if (disposed || !VoiceWizard.IsVisible || voiceEnrollment != null || InSession || !voiceReady) return;
        using var job = new CancellationTokenSource();
        voiceEnrollment = job;
        VoiceStart.IsEnabled = false;
        VoiceWizardNotice.Visibility = Visibility.Collapsed;
        VoiceRecordingProgress.Value = 0;
        VoiceRemaining.Text = "15 秒";
        VoiceStep.Text = "正在准备本机模型和麦克风…";
        VoiceCancel.Focus();
        var progress = new Progress<double>(fraction =>
        {
            if (disposed || voiceEnrollment != job || job.IsCancellationRequested || !double.IsFinite(fraction)) return;
            double value = Math.Clamp(fraction, 0, 1);
            VoiceRecordingProgress.Value = value;
            VoiceRemaining.Text = $"{Math.Ceiling(15 * (1 - value))} 秒";
            VoiceStep.Text = value >= 1 ? "录音结束，正在提取声纹…" : "正在录音，请自然说话";
        });

        bool saved = false;
        try
        {
            await controller.Voiceprint.EnrollAsync(progress, job.Token);
            if (disposed) return;
            saved = true;
            VoiceprintStatus("");
            ApplyVoiceChoice(true, controller.Settings.VoiceprintThreshold);
        }
        catch (OperationCanceledException) when (job.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (disposed || job.IsCancellationRequested) return;
            VoiceStep.Text = "录入未完成";
            VoiceRemaining.Text = "";
            VoiceWizardNotice.Text = error is InvalidOperationException ? error.Message : "无法录入，请检查本机模型、麦克风和文件权限。";
            VoiceWizardNotice.Visibility = Visibility.Visible;
        }
        finally
        {
            voiceEnrollment = null;
            if (!disposed)
            {
                VoiceStart.IsEnabled = VoiceCancel.IsEnabled = true;
                if (saved || job.IsCancellationRequested) CloseVoiceWizard();
            }
        }
    }
}
