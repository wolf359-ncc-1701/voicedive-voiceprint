using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;

namespace VoiceDive.App.Tests;

// Opt in separately from the platform suite. The two real windows cannot own focus concurrently.
internal static class DesktopSmoke
{
    public static void Run(string profile)
    {
        var output = new DirectoryInfo(AppContext.BaseDirectory);
        var fixtureExe = Path.Combine(output.Parent!.Parent!.Parent!.Parent!.FullName,
            "VoiceDive.DesktopFixture", "bin", output.Parent.Name, "net8.0-windows", "VoiceDive.DesktopFixture.exe");
        using var fixture = Process.Start(new ProcessStartInfo(fixtureExe, "--test") { UseShellExecute = false })!;
        try
        {
            Until(() => { fixture.Refresh(); return fixture.MainWindowHandle != 0; }, "Fixture window");
            var root = AutomationElement.FromHandle(fixture.MainWindowHandle);
            Assert.Equal(fixture.Id, root.Current.ProcessId);
            AutomationElement Element(string id) => root.FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.AutomationIdProperty, id));
            using var host = new MainWindow(profile, fixture.Id);
            host.DryRun.IsChecked = false;
            host.DryRun.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            void Pin()
            {
                Element("message").SetFocus();
                Until(() => Element("message").Current.HasKeyboardFocus, "Fixture focus");
                host.Toggle(); // Same dispatcher entry as the global hook. No synthetic keystrokes.
                Until(() => host.Prompt.IsEnabled, "Waiting for capture");
                Assert.True(host.IsVisible && host.InSession, "Pin: " + host.Result.Text);
            }
            void Run(string command)
            {
                host.Prompt.Text = command;
                host.RunButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            Pin();
            Run("点击 Increment");
            Until(() => !host.InSession, "First action");
            Assert.True(host.ResultTitle.Text == "已执行", host.ResultTitle.Text + " " + host.Result.Text);
            Until(() => Element("status").Current.Name == "Count 1", "Invoke did not reach the fixture");
            Pin();
            Run("点击 Delete");
            Until(() => Application.Current.Windows.OfType<HudWindow>().Any(w => w.IsVisible), "HUD");
            var hud = Application.Current.Windows.OfType<HudWindow>().Single(w => w.IsVisible);
            Until(() => hud.Confirmation.IsVisible, "Confirmation not displayed");
            var handle = new WindowInteropHelper(hud).Handle;
            Assert.True((GetWindowLongPtr(handle, -20) & 0x08000000) != 0, "HUD must not activate");
            Assert.True(hud.CaptureExcluded && GetWindowDisplayAffinity(handle, out uint affinity) && affinity == 0x11,
                "HUD capture exclusion unavailable on this Windows desktop");
            Assert.Contains("Delete", hud.Line.Text);
            WindowTests.Render(hud, "confirmation");
            ((Button)hud.Confirmation.Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Until(() => !host.InSession, "Cancel");
            Assert.Equal("已取消", host.ResultTitle.Text);
            Assert.Equal("Count 1", Element("status").Current.Name);
            Element("secret").SetFocus();
            Until(() => Element("secret").Current.HasKeyboardFocus, "Password focus");
            host.Toggle();
            Until(() => !host.InSession, "Password check");
            Assert.Contains("密码框", host.Result.Text);
        }
        finally
        {
            if (!fixture.HasExited)
            {
                fixture.WaitForInputIdle(2000);
                fixture.Refresh();
                fixture.CloseMainWindow();
                fixture.WaitForExit(3000);
            }
        }
        Assert.True(fixture.HasExited, "The test window did not close.");
    }

    internal static void Until(Func<bool> ready, string step)
    {
        var frame = new DispatcherFrame();
        var watch = Stopwatch.StartNew();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(35) };
        timer.Tick += (_, _) => { if (watch.ElapsedMilliseconds > 4500 || ready()) frame.Continue = false; };
        timer.Start();
        try { Dispatcher.PushFrame(frame); }
        finally { timer.Stop(); }
        Assert.True(ready(), step);
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern nint GetWindowLongPtr(nint window, int index);
    [DllImport("user32.dll")]
    private static extern bool GetWindowDisplayAffinity(nint window, out uint affinity);
}
