using System.Windows;
using Forms = System.Windows.Forms;

namespace VoiceDive.App;

public partial class App : Application
{
    private Mutex? single;
    private Forms.NotifyIcon? tray;
    private System.Drawing.Icon? icon;
    private MainWindow? shell;
    private bool ownsInstance;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        single = new Mutex(true, @"Local\VoiceDive.Windows.Desktop", out ownsInstance);
        if (!ownsInstance)
        {
            MessageBox.Show("VoiceDive 已在运行。请双击托盘图标打开。", "VoiceDive");
            Shutdown();
            return;
        }
        shell = new MainWindow();
        MainWindow = shell;
        var menu = new Forms.ContextMenuStrip();
        var session = menu.Items.Add("开始会话", null, (_, _) => shell.Toggle());
        menu.Opening += (_, _) => session.Text = shell.InSession ? "停止会话" : "开始会话";
        menu.Items.Add("文字指令", null, (_, _) => shell.OpenPrompt());
        menu.Items.Add("打开记忆文档", null, (_, _) => shell.OpenMemory());
        menu.Items.Add("设置", null, (_, _) => shell.OpenSettings());
        menu.Items.Add("用量统计", null, (_, _) => shell.OpenUsage());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("退出 VoiceDive", null, (_, _) => Shutdown());
        using var stream = GetResourceStream(new Uri("Assets/VoiceDive.ico", UriKind.Relative)).Stream;
        icon = new System.Drawing.Icon(stream, 32, 32);
        tray = new Forms.NotifyIcon { Icon = icon, Text = "VoiceDive  ·  Q + 空格", ContextMenuStrip = menu, Visible = true };
        tray.DoubleClick += (_, _) => shell.OpenPrompt();
        shell.Show();
        shell.Start();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (tray != null)
        {
            tray.Visible = false;
            tray.ContextMenuStrip?.Dispose();
            tray.Dispose();
        }
        icon?.Dispose();
        shell?.Dispose();
        if (ownsInstance) single?.ReleaseMutex();
        single?.Dispose();
        base.OnExit(e);
    }
}
