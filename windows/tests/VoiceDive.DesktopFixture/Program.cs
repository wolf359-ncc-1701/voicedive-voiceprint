using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace VoiceDive.DesktopFixture;

// A separate real UIA provider. It has no network, shell, clipboard, or file actions.
public static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        var app = new Application();
        var window = new Window
        {
            Title = "VoiceDive · Desktop Fixture", Width = 430, Height = 498,
            ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Background = Brushes.WhiteSmoke, ShowInTaskbar = true
        };
        var stack = new StackPanel { Margin = new Thickness(20) };
        window.Content = stack;
        stack.Children.Add(new TextBlock
        {
            Text = "VoiceDive · UI Automation", FontSize = 22, FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 12)
        });
        var input = Add(new TextBox { ToolTip = "Message" }, "Message", "message");
        var button = Add(new Button { Content = "Increment" }, "Increment", "count");
        var toggle = Add(new CheckBox { Content = "Enable option", VerticalContentAlignment = VerticalAlignment.Center },
            "Enable option", "option");
        var pick = Add(new ListBox { Height = 58 }, "Options", "options");
        pick.Items.Add(new ListBoxItem { Content = "First option", IsSelected = true });
        pick.Items.Add(new ListBoxItem { Content = "Second option" });
        for (int i = 3; i <= 16; i++) pick.Items.Add(new ListBoxItem { Content = $"Option {i}" });
        var move = Add(new Button { Content = "Move fixture" }, "Move fixture", "move");
        move.Click += (_, _) => window.Left += 16;
        var password = Add(new PasswordBox { ToolTip = "Protected fixture field" }, "Protected fixture field", "secret");
        var secure = Add(new Button { Content = "Focus protected field" }, "Focus protected field", "focusSecure");
        Add(new Button { Content = "Delete" }, "Delete", "boundary");
        var status = new TextBlock { Text = "Count 0", Margin = new Thickness(0, 6, 0, 0) };
        // The actionable suffix must not disappear behind a truncated UIA label.
        var longName = new TextBlock { Text = "Test label", Height = 15 };
        AutomationProperties.SetName(longName, "Oversized label " + new string('x', 260) + " Delete");
        AutomationProperties.SetAutomationId(longName, "longName");
        stack.Children.Add(longName);
        AutomationProperties.SetAutomationId(status, "status");
        stack.Children.Add(status);
        int clicks = 0;
        button.Click += (_, _) => status.Text = "Count " + ++clicks;
        secure.Click += (_, _) => Keyboard.Focus(password);
        T Add<T>(T control, string name, string id) where T : Control
        {
            if (double.IsNaN(control.Height)) control.Height = 31;
            control.Margin = new Thickness(0, 3, 0, 3);
            AutomationProperties.SetName(control, name);
            AutomationProperties.SetAutomationId(control, id);
            stack.Children.Add(control);
            return control;
        }
        window.ContentRendered += (_, _) =>
        {
            window.Activate();
            Keyboard.Focus(input);
        };
        if (args.Contains("--test"))
        {
            // A watchdog closes only this fixture if the caller crashes mid-test.
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(70) };
            timer.Tick += (_, _) => { timer.Stop(); window.Close(); };
            timer.Start();
        }
        app.Run(window);
    }
}
