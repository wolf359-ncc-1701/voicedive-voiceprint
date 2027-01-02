using System.Text.RegularExpressions;
using static VoiceDive.Core.Lang;

namespace VoiceDive.Core;

public enum GateResult { Allow, Confirm, Deny }
public readonly record struct GateVerdict(GateResult Result, string Reason = "");

/// <summary>Pure policy. The platform rechecks the live context immediately before dispatch.</summary>
public static class Gate
{
    private static readonly HashSet<string> Hidden = new(StringComparer.OrdinalIgnoreCase)
    {
        "1Password", "1Password-BrowserSupport", "Bitwarden", "KeePass", "KeePassXC", "Dashlane", "LastPass",
        "Enpass", "CredentialUIBroker", "Consent", "LockApp", "LogonUI", "Winlogon", "CredentialManager",
        "Microsoft.AAD.BrokerPlugin", "SecurityHealthHost", "BioEnrollmentHost", "UserAccountControlSettings",
        "Windows.Security.Authentication.Web.Core", "com.apple.keychainaccess", "com.apple.SecurityAgent"
    };
    private static readonly HashSet<string> Terminals = new(StringComparer.OrdinalIgnoreCase)
    {
        "WindowsTerminal", "WindowsTerminalPreview", "OpenConsole", "conhost", "cmd", "powershell", "pwsh",
        "powershell_ise", "wezterm", "wezterm-gui", "alacritty", "Warp", "WarpTerminal", "mintty",
        "ubuntu", "wsl", "bash", "git-bash", "putty", "kitty", "Tabby", "Hyper", "Cmder", "ConEmu64",
        "com.apple.Terminal", "com.googlecode.iterm2", "dev.warp.Warp-Stable"
    };
    private static readonly HashSet<string> Chats = new(StringComparer.OrdinalIgnoreCase)
    {
        "WeChat", "Weixin", "QQ", "QQNT", "Feishu", "Lark", "DingTalk", "WXWork", "Slack", "Telegram",
        "Discord", "WhatsApp", "ms-teams", "Teams", "WeCom", "Signal", "com.tencent.xinWeChat", "com.tencent.qq"
    };
    private static readonly string[] ProtectedWindows =
        ["Windows 安全中心", "Windows 安全性", "Windows Security", "Windows Hello", "用户账户控制", "用户帐户控制",
         "User Account Control", "输入网络凭据", "Enter network credentials", "Windows 凭据", "Windows Credentials",
         "1Password", "Bitwarden", "KeePassXC", "KeePass", "LastPass", "Dashlane", "Enpass", "密码管理器", "Password Manager"];
    private static string ProcessName(string name)
    {
        string stem = name.Trim().Replace('\\','/').Split('/')[^1];
        return stem.EndsWith(".exe",StringComparison.OrdinalIgnoreCase) ? stem[..^4] : stem;
    }
    public static bool IsHidden(string bundleId,string windowTitle = "") =>
        Hidden.Contains(ProcessName(bundleId)) || ProtectedWindows.Any(t => windowTitle.Contains(t,StringComparison.OrdinalIgnoreCase));
    public static bool IsTerminal(string bundleId) => Terminals.Contains(ProcessName(bundleId));
    public static bool IsChat(string bundleId) => Chats.Contains(ProcessName(bundleId));

    // A pure rule or synthetic snapshot has no OS identity. A live target must provide both levels.
    internal static bool UnsafeIntegrity(int? target, int? current) =>
        target.HasValue != current.HasValue || target > current || target < 0 || current < 0;

    private static readonly string[] Risky = [
        "发送", "发出", "发布", "发表", "提交", "删除", "移除", "移到废纸篓", "清空", "清除", "抹掉", "放弃", "丢弃", "还原", "重置", "付款", "支付", "购买", "下单", "结算", "转账", "充值", "订阅",
        "拨打", "语音通话", "视频通话", "退出登录", "注销", "卸载", "格式化", "授权", "同意并", "推送", "同步更改", "关机", "重新启动", "接受邀请", "群发",
        "send", "post", "publish", "submit", "delete", "remove", "trash", "erase", "discard", "reset", "pay", "purchase", "buy", "checkout", "place order", "transfer",
        "subscribe", "call", "sign out", "log out", "uninstall", "format", "authorize", "push", "commit", "merge", "shut down", "restart", "empty",
    ];
    private static readonly string[] Harmless = ["取消", "撤销", "发送文件", "已发送", "通话记录", "cancel", "undo", "posts", "callback", "formatting", "information"];
    private static readonly string[] Intents = ["发", "回复", "回他", "回她", "通知", "传给", "结账", "告诉", "删", "扔", "清", "移除", "卸载", "买", "付", "下单", "支付", "转账", "提交", "推送", "打电话", "打个", "拨", "通话", "视频", "语音", "退出", "注销", "关机", "重启", "重置", "放弃", "订阅", "授权", "同意", "执行", "运行", "跑", "确认", "确定",
                          ];
    private static readonly string[] English = ["send", "sends", "sending", "delete", "remove", "erase", "buy", "purchase", "pay", "check out", "submit", "publish", "log out", "sign out", "quit", "shut down", "restart", "reboot", "discard", "execute", "confirm", "accept", "approve", "authorize", "subscribe", "unsubscribe", "uninstall"];
    private static readonly string[] Agreeing = ["确定", "确认", "好", "好的", "是", "继续", "允许", "ok", "yes", "confirm", "continue", "allow", "done"];
    private static readonly Regex RiskWords = Pattern(@"\b(?:" + string.Join("|",
        Risky.Where(w=>char.IsAscii(w[0])).Select(Regex.Escape)) + @")\b");
    private static readonly Regex Verbs = Pattern(@"(?:^|[,.;:!?]\s*|\b(?:and|then|please|just|now|also|you|you to|want to|need to|have to|remember to)\s+)(?:reply|respond|answer|text|message|email|e-mail|dm|say|tell(?!\s+me)|let(?!\s+me|\s+us|['’]s)|forward|share|trash|clear|empty|order|transfer|post|push|commit|merge|call|dial|ring|facetime|reset|run|agree|allow|book|format|cancel)\b");
    private static readonly Regex NegatedChinese = Pattern(@"(?:先|暂时|千万|一定|可|还是)?(?:别|不要|不用|不必|先不|暂不|不能|不准|不可|切勿|没让你|不要帮我|别帮我)(?:直接|马上|立刻|就|去|按|点|帮我|给我|替我|自己|自动)?(?:发送|发出|发出去|发掉|发给|发|回复|回他|回她|删除|删掉|删了|删|移除|清空|清除|清掉|清|买|购买|付款|支付|下单|结账|转账|提交|发布|发表|推送|拨打|打电话|通话|退出登录|退出|注销|卸载|关机|重启|重置|放弃|订阅|授权|同意|执行|运行|跑|确认|确定|按回车|回车)");
    private static readonly Regex NegatedEnglish = Pattern(@"(?i)\b(?:don['’]?t|do\s+not|never|without|not\s+to|hold\s+off\s+on|no\s+need\s+to)\s+(?:actually\s+|just\s+|automatically\s+)?(?:send(?:ing)?|post(?:ing)?|publish(?:ing)?|submit(?:ting)?|delete|deleting|remove|removing|buy(?:ing)?|pay(?:ing)?|purchase|checkout|check\s+out|transfer(?:ring)?|call(?:ing)?|sign\s+out|log\s+out|quit|shut\s+down|restart|execute|run(?:ning)?|confirm|press\s+return|hit\s+enter)\b");
    private static readonly Regex ReadOnlyChinese = Pattern(@"已发送|发件箱|发来的|发给我的|发了什么|发的(?:消息|邮件|文件|图|照片|链接|内容|什么)|买了什么|删了(?:什么|没有|吗)|谁(?:发|打|删)的|有没有(?:发|删|买|付)");
    private static Regex Pattern(string pattern) => new(pattern, RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        TimeSpan.FromMilliseconds(200));

    public static bool IsRisky(string name)
    {
        string n = name.ToLowerInvariant();
        foreach (string h in Harmless) n = n.Replace(h, " ");
        return Risky.Any(w => !char.IsAscii(w[0]) && n.Contains(w)) || RiskWords.IsMatch(n);
    }
    public static bool Asked(string goal)
    {
        if (goal.Length > 8192) return false;
        try
        {
            string g = ReadOnlyChinese.Replace(goal.ToLowerInvariant(), " ");
            foreach (var re in new[]{ NegatedChinese, NegatedEnglish })
            {
                var matches = re.Matches(g);
                if (matches.Count > 0) g = g[(matches[^1].Index + matches[^1].Length)..];
            }
            return g.Says(English) || (g.IsEastAsian() ? IsRisky(g) || Intents.Any(g.Contains) : Verbs.IsMatch(g));
        }
        catch (RegexMatchTimeoutException) { return false; }
    }

    private static GateVerdict Allow => new(GateResult.Allow);
    private static GateVerdict Deny(string zh, string en) => new(GateResult.Deny,L(zh,en));
    private static GateVerdict Confirm(string label) => new(GateResult.Confirm,label);

    // Match the canonical keys understood by NativeInput. In particular "f04" must not
    // turn into F4 downstream after bypassing the Alt+F4 confirmation here.
    private static bool Supported(KeyCombo key)
    {
        var mods = key.Mods;
        if (mods.Any(m => m is not ("ctrl" or "alt" or "shift" or "win")) ||
            mods.Contains("win") && key.Key is not ("down" or "tab" or "s") ||
            key.Key == "delete" && mods.Contains("ctrl") && mods.Contains("alt")) return false;
        return key.Key switch
        {
            "win" => mods.Count == 0,
            "return" or "escape" or "tab" or "space" or "delete" or "backspace" or "home" or "end" or
            "left" or "right" or "up" or "down" or "pageup" or "pagedown" or "=" or "-" or "[" or "]" or "/" => true,
            ['f', >= '1' and <= '9'] or ['f', '1', >= '0' and <= '2'] => true,
            [var c] => char.IsAsciiLetterOrDigit(c),
            _ => false
        };
    }

    public static GateVerdict Direct(DiveAction action,string goal,string bundleId)
    {
        var check = Check(action,bundleId);
        if (check.Result == GateResult.Deny) return check;
        if (Asked(goal)) return Allow;
        if (action is { Kind:ActionKind.Key, Combo:{ Key:"return",Mods.Count:0 } }
            && !IsChat(bundleId) && !IsTerminal(bundleId)) return Allow;
        if (action is { Kind:ActionKind.Click, Item:{} item } && !IsRisky(item.Name)
            && !Agreeing.Contains(item.Name.Trim(),StringComparer.OrdinalIgnoreCase)) return Allow;
        return Deny("未明确要求这项操作，已暂停。", "This action needs an explicit request.");
    }

    public static GateVerdict Check(DiveAction action,string bundleId,bool justTyped = false,bool userSaidIt = false,
        bool focusSecure = false,double modelRisk = 0,int? targetIntegrity = null,int? currentIntegrity = null,
        string windowTitle = "")
    {
        // Both levels must be supplied together. A speech flag never overrides a hard deny.
        if (UnsafeIntegrity(targetIntegrity, currentIntegrity))
            return Deny("无法安全操作权限更高或身份不明的窗口。","The target has higher or unknown integrity.");
        if (IsHidden(bundleId,windowTitle) || action.Window is { } w && IsHidden(w.App,w.Title) ||
            action.Kind == ActionKind.OpenApp && IsHidden(action.Text))
            return Deny("这是密码或系统授权窗口，我不操作。","This is a password or system permission window.");
        if (focusSecure || action.Item?.Secure == true)
            return Deny("这是密码框，请自己输入。","Password fields require manual input.");
        if (!double.IsFinite(modelRisk)) return Deny("无效风险值。","Invalid risk value.");
        switch (action.Kind)
        {
            case ActionKind.Click when action.Item != null:
                if (IsRisky(action.Item.Name)) return Confirm(action.Summary);
                break;
            case ActionKind.Type:
                if (action.Text.Length == 0 || action.Text.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t')))
                    return Deny("无效的输入内容。","Invalid text input.");
                if (action.Text.IndexOfAny(['\n','\r']) >= 0)
                {
                    if (IsTerminal(bundleId)) return Confirm(L("在终端执行命令","Run a command in the terminal"));
                    if (IsChat(bundleId)) return Confirm(L("输入多行文字，可能会发送消息。","Multiline input may send a message."));
                }
                break;
            case ActionKind.Key when action.Combo is { } key:
                var m = key.Mods;
                if (!Supported(key))
                    return Deny("未知按键。","Unknown keyboard shortcut.");
                if (key.Key == "return" && m.Contains("ctrl") || key.Key == "s" && m.Contains("alt") ||
                    key.Key == "d" && m.Contains("ctrl") && m.Contains("shift") ||
                    key.Key == "f4" && m.Contains("alt") || key.Key is "w" or "q" or "backspace" && m.Contains("ctrl") ||
                    key.Key == "delete" || key.Key == "return" && (justTyped || IsTerminal(bundleId) || IsChat(bundleId)))
                    return Confirm(action.Summary);
                break;
            case ActionKind.OpenUrl:
                if (action.Text.Any(char.IsControl) || !Uri.TryCreate(action.Text,UriKind.Absolute,out var uri) ||
                    !((uri.Scheme is "https" or "http" && uri.Host.Length > 0 && uri.UserInfo.Length == 0) || Page.IsForm(action.Text)))
                    return Deny("只能打开网页及受支持的表单。","Only web addresses and supported forms are allowed.");
                break;
            case ActionKind.OpenApp when !string.IsNullOrWhiteSpace(action.Text):
            case ActionKind.FocusWindow when action.Window != null:
            case ActionKind.Volume:
            case ActionKind.Scroll:
            case ActionKind.Appearance:
                break;
            default:
                return Deny("操作信息不完整。","Incomplete action.");
        }
        return modelRisk >= .7 ? Confirm(action.Summary) : Allow;
    }
}
