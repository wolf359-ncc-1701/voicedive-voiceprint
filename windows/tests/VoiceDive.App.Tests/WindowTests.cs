using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace VoiceDive.App.Tests;

public sealed class WindowTests
{
    [Fact]
    public async Task WpfLoadsAndDryRunNeverWritesMemoryOrRecordsTheCommand()
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sta = new Thread(() =>
        {
            var temp = Directory.CreateTempSubdirectory("VoiceDive-ui-");
            try
            {
                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
                app.Resources = new ResourceDictionary { Source = new Uri("/VoiceDive.App;component/Theme.xaml", UriKind.Relative) };
                using var window = new MainWindow(temp.FullName)
                {
                    WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false,
                    ShowInTaskbar = false, Left = -10000, Top = -10000
                };
                window.Show();
                Assert.True(window.Dry);
                Assert.False(window.InSession);
                Render(window, "home");
                void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                window.Prompt.Text = "新建标签页";
                Click(window.RunButton);
                Assert.Contains("ctrl+t", window.Result.Text);
                Assert.Contains("未执行", window.ResultTitle.Text);
                window.Prompt.Text = "记住本地演练不会保存这句话";
                Click(window.RunButton);
                Assert.False(File.Exists(Path.Combine(temp.FullName, "记忆.md")));
                var ledger = File.ReadAllText(Path.Combine(temp.FullName, "usage.json"));
                Assert.DoesNotContain("本地演练", ledger);
                Assert.Contains("\"sessions\": 2", ledger);
                Click(window.SettingsTab);
                Assert.False(window.Online.IsChecked);
                Assert.False(window.UseMic.IsChecked);
                Assert.Equal("", window.ApiKey.Password);
                DesktopSmoke.Until(() => window.VoiceDownload.IsEnabled, "Voiceprint cache check");
                Assert.False(window.VoiceEnabled.IsChecked);
                Assert.False(window.VoiceEnabled.IsEnabled);
                Assert.False(window.VoiceDelete.IsEnabled);
                Assert.Equal(.55, window.VoiceThreshold.Value, 2);
                Assert.Equal(.30, window.VoiceThreshold.Minimum);
                Assert.Equal(.80, window.VoiceThreshold.Maximum);
                Assert.False(window.EnrollingVoiceprint);
                Assert.False(File.Exists(Path.Combine(temp.FullName, "voiceprint.dat")));
                Render(window, "settings");
                Assert.Equal(3, window.AsrPicker.Items.Count);
                Assert.Equal("", window.AsrPicker.SelectedValue);
                Assert.Equal(Visibility.Collapsed, window.AsrDownload.Visibility);
                window.AsrPicker.SelectedIndex = 1;
                DesktopSmoke.Until(() => window.AsrVerify.IsEnabled, "ASR cache check");
                Assert.True(window.AsrVerify.IsVisible && window.AsrDownload.IsVisible);
                Assert.False(window.UseMic.IsChecked);
                Assert.False(window.Online.IsChecked);
                // Live threshold changes must not persist a pending ASR choice or enable capture.
                window.VoiceThreshold.Value = .62;
                var live = Preferences.Load(temp.FullName);
                Assert.Equal(.62f, live.VoiceprintThreshold);
                Assert.False(live.VoiceprintEnabled);
                Assert.False(live.Microphone);
                Assert.Equal("", live.AsrModelId);
                Click(window.SaveSettings);
                Assert.Equal("zipformer-zh-14m", Preferences.Load(temp.FullName).AsrModelId);
                Assert.Equal(.62f, Preferences.Load(temp.FullName).VoiceprintThreshold);
                Render(window, "settings-asr");
                window.AsrStatus("本机识别中断，已切换到文字输入。");
                Assert.True(window.AsrRuntimeStatus.IsVisible);
                Assert.Contains("文字输入", window.AsrRuntimeStatus.Text);
                window.AsrStatus("");
                Assert.False(window.AsrRuntimeStatus.IsVisible);
                window.VoiceprintStatus("声纹模型不可用，本次指令未过滤。");
                Assert.True(window.VoiceRuntimeStatus.IsVisible);
                Assert.Contains("未过滤", window.VoiceRuntimeStatus.Text);
                window.VoiceprintStatus("");
                Assert.False(window.VoiceRuntimeStatus.IsVisible);
                if (Environment.GetEnvironmentVariable("VOICEDIVE_TEST_VOICEPRINT") == "1")
                {
                    Assert.True(window.VoiceEnroll.IsEnabled, window.VoiceModelStatus.Text);
                    Click(window.VoiceEnroll);
                    Assert.True(window.EnrollingVoiceprint);
                    Assert.False(window.SessionButton.IsEnabled);
                    Assert.Equal(0, window.VoiceRecordingProgress.Value);
                    Assert.Contains("内存", window.VoicePrivacy.Text);
                    window.Toggle();
                    Assert.False(window.InSession);
                    Assert.True(window.EnrollingVoiceprint);
                    Render(window, "voiceprint-enrollment");
                    // Inspect and cancel the consent step only. Never invoke the recording button.
                    Click(window.VoiceCancel);
                    Assert.False(window.EnrollingVoiceprint);
                    Assert.True(window.SessionButton.IsEnabled);
                    Click(window.VoiceEnroll);
                    window.Hide();
                    Assert.False(window.EnrollingVoiceprint);
                    window.Show();
                    Click(window.VoiceEnroll);
                    Assert.True(window.EnrollingVoiceprint);
                }
                Click(window.UsageTab);
                Assert.False(window.EnrollingVoiceprint);
                Assert.True(window.SessionButton.IsEnabled);
                Assert.False(window.UseMic.IsChecked);
                Assert.False(File.Exists(Path.Combine(temp.FullName, "voiceprint.dat")));
                Assert.Equal(4, window.UsageRows.Children.Count);
                Render(window, "usage");
                window.Hide();
                window.Dispose();
                window.Close();
                // An unreadable local template must still be removable without opening a microphone.
                var damaged = Path.Combine(temp.FullName, "voiceprint.dat");
                File.WriteAllBytes(damaged, [1, 2, 3]);
                using (var repair = new MainWindow(temp.FullName)
                {
                    WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false,
                    ShowInTaskbar = false, Left = -10000, Top = -10000
                })
                {
                    repair.Show();
                    Click(repair.SettingsTab);
                    Assert.False(repair.VoiceEnabled.IsEnabled);
                    Assert.True(repair.VoiceDelete.IsEnabled);
                    Assert.Equal("模板无效", repair.VoiceProfileState.Text);
                    Click(repair.VoiceDelete);
                    Assert.False(File.Exists(damaged));
                    Assert.False(repair.VoiceDelete.IsEnabled);
                    Assert.False(Preferences.Load(temp.FullName).VoiceprintEnabled);
                    Assert.Equal(.62f, Preferences.Load(temp.FullName).VoiceprintThreshold);
                    repair.Hide();
                    repair.Dispose();
                    repair.Close();
                }
                if (Environment.GetEnvironmentVariable("VOICEDIVE_TEST_DESKTOP") == "1")
                    DesktopSmoke.Run(temp.FullName);
                completion.TrySetResult();
            }
            catch (Exception ex) { completion.TrySetException(ex); }
            finally
            {
                foreach (var file in temp.EnumerateFiles()) file.Delete();
                temp.Delete();
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        }) { IsBackground = true };
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        await completion.Task.WaitAsync(TimeSpan.FromSeconds(20));
    }

    // Optional local visual review, with no production profile, hooks, network, capture or microphone.
    internal static void Render(Window window, string name)
    {
        window.UpdateLayout();
        var body = (FrameworkElement)window.Content;
        if (window is MainWindow) Assert.True(body.ActualWidth > 500 && body.ActualHeight > 380);
        if (Environment.GetEnvironmentVariable("VOICEDIVE_TEST_RENDER") is not { Length: > 0 } folder) return;
        Directory.CreateDirectory(folder);
        var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(folder, name + ".png"));
        encoder.Save(file);
    }
}
