using System.Diagnostics;
using System.IO;
using System.Windows.Automation;
using VoiceDive.Core;
using VoiceDive.Platform.Windows;

namespace VoiceDive.Platform.Windows.Tests;

[CollectionDefinition("Fixture desktop", DisableParallelization = true)]
public sealed class DesktopFixtureCollection { }

[Collection("Fixture desktop")]
public sealed class DesktopAutomationTests
{
    private static string FixturePath()
    {
        DirectoryInfo output = new(AppContext.BaseDirectory);
        var configuration = output.Parent!.Name;
        var tests = output.Parent!.Parent!.Parent!.Parent!;
        return Path.Combine(tests.FullName, "VoiceDive.DesktopFixture", "bin", configuration,
            "net8.0-windows", "VoiceDive.DesktopFixture.exe");
    }

    private static async Task Eventually(Func<bool> check, string message)
    {
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < TimeSpan.FromSeconds(8))
        {
            if (check()) return;
            await Task.Delay(70);
        }
        Assert.Fail(message);
    }

    [Fact]
    public async Task UnavailableTargetCannotInjectEvenAfterConfirmation()
    {
        var desktop = new DesktopAutomation(new AppIndex(), restrictedProcessId: -1);
        var snapshot = await desktop.CaptureAsync();
        Assert.False(snapshot.IsAvailable);
        Assert.False(await desktop.IsCurrentAsync(snapshot));
        Assert.Empty(snapshot.State.Items);
        Assert.Empty(snapshot.State.Windows);
        var result = await desktop.ExecuteAsync(snapshot, DiveAction.Type("fixture"), confirmed: true);
        Assert.False(result.Success);
        Assert.False(result.NeedsConfirmation);
    }

    [Fact]
    public async Task CancellationPrecedesDesktopInspection()
    {
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        var desktop = new DesktopAutomation(new AppIndex(), restrictedProcessId: -1);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => desktop.CaptureAsync(cancel.Token));
    }

    [Fact]
    public async Task RealWpfProviderSupportsPatternsAndRejectsStaleOrSecureFocus()
    {
        var exe = FixturePath();
        Assert.True(File.Exists(exe), $"Build the controlled desktop fixture first: {exe}");
        using var fixture = Process.Start(new ProcessStartInfo(exe, "--test") { UseShellExecute = false })!;
        try
        {
            await Eventually(() =>
            {
                fixture.Refresh();
                return !fixture.HasExited && fixture.MainWindowHandle != 0;
            }, "The isolated WPF fixture did not create a window.");
            var root = AutomationElement.FromHandle(fixture.MainWindowHandle);
            Assert.Equal(fixture.Id, root.Current.ProcessId);
            AutomationElement Element(string id) => root.FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.AutomationIdProperty, id)) ??
                    throw new InvalidOperationException($"No such fixture element: {id}");
            Element("message").SetFocus();
            var desktop = new DesktopAutomation(new AppIndex(), restrictedProcessId: fixture.Id);
            DesktopSnapshot capture = await desktop.CaptureAsync();
            for (int i = 0; i < 25 && !capture.IsAvailable; i++)
            {
                await Task.Delay(100);
                capture = await desktop.CaptureAsync();
            }
            Assert.True(capture.IsAvailable, "Interactive test desktop required. " + capture.Reason);
            Assert.True(await desktop.IsCurrentAsync(capture));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                desktop.IsCurrentAsync(capture, new CancellationToken(true)));
            Assert.Equal(fixture.Id, capture.State.Pid);
            Assert.All(capture.State.Windows, w => Assert.Equal(fixture.Id, w.Pid));
            Assert.True(capture.State.TargetIntegrity <= capture.State.CurrentIntegrity);
            Assert.NotNull(capture.State.TargetIntegrity);
            Assert.DoesNotContain(capture.State.Items, i => i.Name.Contains("Protected fixture field"));
            Assert.True(Element("longName").Current.Name.Length > 256);
            Assert.DoesNotContain(capture.State.Items, i => i.Name.StartsWith("Oversized label", StringComparison.Ordinal));
            Assert.True(Element("secret").Current.IsPassword);
            var text = Element("message");
            var value = (ValuePattern)text.GetCurrentPattern(ValuePattern.Pattern);
            Assert.True(text.Current.HasKeyboardFocus);
            Assert.Empty(value.Current.Value);
            var typed = await desktop.ExecuteAsync(capture, DiveAction.Type("VoiceDive 测试"), userSaidIt: true);
            Assert.True(typed.Success, typed.Message);
            await Eventually(() => value.Current.Value == "VoiceDive 测试", "ValuePattern did not set test text.");
            // Restricted fixtures never fall back to native keystrokes, even after confirmation.
            Assert.False((await desktop.ExecuteAsync(capture, DiveAction.Type("never append"), confirmed: true)).Success);
            Assert.False((await desktop.ExecuteAsync(capture, DiveAction.Key(new KeyCombo("tab")), confirmed: true)).Success);
            Assert.True(text.Current.HasKeyboardFocus);

            async Task<DesktopResult> Click(string prefix)
            {
                var view = await desktop.CaptureAsync();
                Assert.True(view.IsAvailable, view.Reason);
                var item = Assert.Single(view.State.Items, i => i.Kind != "文字" && i.Name.StartsWith(prefix, StringComparison.Ordinal));
                return await desktop.ExecuteAsync(view, DiveAction.Click(item));
            }
            var invoked = await Click("Increment");
            Assert.True(invoked.Success, invoked.Message);
            await Eventually(() => Element("status").Current.Name == "Count 1", "InvokePattern did not run.");
            var toggled = await Click("Enable option");
            Assert.True(toggled.Success, toggled.Message);
            await Eventually(() => ((TogglePattern)Element("option").GetCurrentPattern(TogglePattern.Pattern))
                .Current.ToggleState == ToggleState.On, "TogglePattern did not run.");
            var selected = await Click("Second option");
            Assert.True(selected.Success, selected.Message);
            await Eventually(() => ((SelectionPattern)Element("options").GetCurrentPattern(SelectionPattern.Pattern))
                .Current.GetSelection().Single().Current.Name == "Second option", "SelectionItemPattern did not run.");
            var scroll = (ScrollPattern)Element("options").GetCurrentPattern(ScrollPattern.Pattern);
            Assert.True(scroll.Current.VerticallyScrollable);
            var scrollView = await desktop.CaptureAsync();
            var scrolled = await desktop.ExecuteAsync(scrollView, DiveAction.Scroll(200));
            Assert.True(scrolled.Success, scrolled.Message);
            await Eventually(() => scroll.Current.VerticalScrollPercent > 90, "ScrollPattern did not reach the last row.");
            var beforeMove = await desktop.CaptureAsync();
            var increment = beforeMove.State.Items.Single(i => i.Kind == "按钮" && i.Name == "Increment");
            var move = await Click("Move fixture");
            Assert.True(move.Success, move.Message);
            await Eventually(() => Element("count").Current.BoundingRectangle.X != increment.Frame.X, "The fixture did not move.");
            Assert.False(await desktop.IsCurrentAsync(beforeMove));
            Assert.False((await desktop.ExecuteAsync(beforeMove, DiveAction.Click(increment))).Success);
            Assert.Equal("Count 1", Element("status").Current.Name);
            var ready = await desktop.CaptureAsync();
            Assert.True(ready.IsAvailable, ready.Reason);
            ScreenItem button = ready.State.Items.Single(i => i.Kind == "按钮" && i.Name == "Delete");
            var confirm = await desktop.ExecuteAsync(ready, DiveAction.Click(button with { Name = "Innocent" }));
            Assert.False(confirm.Success);
            Assert.True(confirm.NeedsConfirmation);
            var fake = await desktop.ExecuteAsync(ready, DiveAction.Click(button with { RuntimeId = "fabricated" }), confirmed: true);
            Assert.False(fake.Success);
            var moved = await desktop.ExecuteAsync(ready, DiveAction.Click(button with { Frame = default }), confirmed: true);
            Assert.False(moved.Success);
            var otherOwner = new DesktopAutomation(new AppIndex(), fixture.Id);
            Assert.False(await otherOwner.IsCurrentAsync(ready));
            Assert.False((await otherOwner.ExecuteAsync(ready, DiveAction.Type("forbidden"))).Success);
            var denied = await desktop.ExecuteAsync(ready, DiveAction.OpenUrl("file:///C:/forbidden"));
            Assert.False(denied.Success);

            var vision = new WindowsVision(restrictedProcessId: fixture.Id);
            var jpeg = await vision.CaptureJpegAsync(ready, default);
            Assert.NotNull(jpeg);
            Assert.True(jpeg!.Length > 100 && jpeg[0] == 0xFF && jpeg[1] == 0xD8);
            var ocrLabels = await vision.ReadLabelsAsync(ready, default);
            Assert.All(ocrLabels, i =>
            {
                Assert.Equal(ItemSource.Text, i.Source);
                Assert.Null(i.RuntimeId);
                Assert.False(i.Secure);
            });
            if (WindowsVision.SelectOcrEngine() is not null) Assert.NotEmpty(ocrLabels);

            var focus = await Click("Focus protected field");
            Assert.True(focus.Success, focus.Message);
            await Eventually(() => Element("secret").Current.HasKeyboardFocus, "Fixture did not focus PasswordBox.");
            Assert.False(await desktop.IsCurrentAsync(ready));
            var oldResult = await desktop.ExecuteAsync(ready, DiveAction.Type("forbidden"), confirmed: true);
            Assert.False(oldResult.Success);
            var secure = await desktop.CaptureAsync();
            Assert.False(secure.IsAvailable);
            Assert.False(await desktop.IsCurrentAsync(secure));
            Assert.True(secure.FocusSecure);
            Assert.Empty(secure.State.Items);
            Assert.Empty(secure.State.Windows);
            Assert.Null(await vision.CaptureJpegAsync(secure, default));
            Assert.Empty(await vision.ReadLabelsAsync(secure, default));
            var blocked = await desktop.ExecuteAsync(secure, DiveAction.Key(new KeyCombo("return")), userSaidIt: true, confirmed: true);
            Assert.False(blocked.Success);
            Assert.False(blocked.NeedsConfirmation);
            Assert.Equal("VoiceDive 测试", value.Current.Value);
            Assert.Equal(GateResult.Deny, Gate.Check(DiveAction.Type("fixture"), "VoiceDive.DesktopFixture",
                focusSecure: secure.FocusSecure).Result);
        }
        finally
        {
            if (!fixture.HasExited)
            {
                fixture.CloseMainWindow();
                using var close = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await fixture.WaitForExitAsync(close.Token);
            }
        }
    }
}
