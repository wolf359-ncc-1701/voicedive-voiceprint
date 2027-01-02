using static VoiceDive.Core.Lang;

namespace VoiceDive.Core;

public readonly record struct ScreenRect(double X, double Y, double Width, double Height)
{
    public double MidX => X + Width / 2;
    public double MidY => Y + Height / 2;
    public double MinX => X;
    public double MinY => Y;
    public double MaxX => X + Width;
    public double MaxY => Y + Height;
}

public enum ItemSource { Control, Text }
public sealed record ScreenItem(string Kind, string Name, ScreenRect Frame, ItemSource Source = ItemSource.Control,
    bool Secure = false, string? RuntimeId = null)
{
    private static readonly Dictionary<string,string> English = new()
    {
        ["按钮"]="button", ["链接"]="link", ["输入框"]="text box", ["搜索框"]="search box", ["开关"]="switch",
        ["选项"]="option", ["下拉菜单"]="pop-up menu", ["菜单按钮"]="menu button", ["菜单项"]="menu item",
        ["菜单"]="menu", ["标签"]="tab", ["展开箭头"]="disclosure arrow", ["滑块"]="slider", ["文字"]="text",
        ["图片"]="image", ["图标"]="icon", ["会话"]="chat"
    };
    public string EnglishKind => English.GetValueOrDefault(Kind, Kind);
    public string Label => $"{L(Kind,EnglishKind)} {Name}";
    public (double X,double Y) Center => (Frame.MidX,Frame.MidY);
    public static string State(bool on) => on ? L("（开）"," (on)") : L("（关）"," (off)");
    public static (string Bare,bool? On) Apart(string name)
    {
        foreach (var (suffix,on) in new[] { ("（开）",true), ("（关）",false), (" (on)",true), (" (off)",false) })
            if (name.EndsWith(suffix,StringComparison.Ordinal)) return (name[..^suffix.Length], on);
        return (name,null);
    }
}

public sealed record WindowInfo(string App, string Title, int Pid, ScreenRect Frame, nint Handle = 0);
public sealed record ScreenState
{
    public string App { get; init; } = "";
    public string BundleId { get; init; } = "";
    public string WindowTitle { get; init; } = "";
    public IReadOnlyList<WindowInfo> Windows { get; init; } = [];
    public IReadOnlyList<ScreenItem> Items { get; init; } = [];
    public int Version { get; init; }
    public DateTimeOffset Updated { get; init; } = DateTimeOffset.MinValue;
    public int Pid { get; init; }
    public nint Handle { get; init; }
    public bool FocusSecure { get; init; }
    public int? TargetIntegrity { get; init; }
    public int? CurrentIntegrity { get; init; }
}

/// Modifiers have set equality regardless of order. Mac names are translated at the protocol boundary.
public sealed class KeyCombo : IEquatable<KeyCombo>
{
    public string Key { get; }
    public IReadOnlySet<string> Mods { get; }
    public KeyCombo(string key, params string[] mods)
    {
        var set = mods.Select(m => m.Trim().ToLowerInvariant() switch {
            "cmd" or "command" or "⌘" or "control" => "ctrl", "option" or "opt" => "alt",
            "windows" or "meta" => "win", var mod => mod
        }).ToHashSet(StringComparer.Ordinal);
        Key = key.Trim().ToLowerInvariant() switch
        {
            "enter" => "return", "esc" => "escape", "del" or "forwarddelete" => "delete",
            "plus" or "+" => "=", "minus" => "-", var k => k
        };
        Mods = set;
    }
    public static KeyCombo? Parse(string s)
    {
        var clean = s.Replace(" ", "");
        if (clean.EndsWith("++", StringComparison.Ordinal)) clean = clean[..^1] + "=";
        var parts = clean.Split('+');
        if (parts.Any(string.IsNullOrWhiteSpace)) return null;
        var combo = new KeyCombo(parts[^1], parts[..^1]);
        return combo.Mods.All(m => m is "ctrl" or "alt" or "shift" or "win") ? combo : null;
    }
    public bool Equals(KeyCombo? other) => other != null && Key == other.Key && Mods.SetEquals(other.Mods);
    public override bool Equals(object? obj) => Equals(obj as KeyCombo);
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(ToString());
    public override string ToString() => string.Join("+", Mods.Order(StringComparer.Ordinal).Append(Key));
}

public enum ActionKind { Click, OpenApp, FocusWindow, OpenUrl, Key, Type, Scroll, Volume, Appearance }
public sealed record DiveAction(ActionKind Kind, string Text = "", ScreenItem? Item = null,
    WindowInfo? Window = null, KeyCombo? Combo = null, int Amount = 0, bool Dark = false)
{
    public static DiveAction Click(ScreenItem item) => new(ActionKind.Click, Item:item);
    public static DiveAction OpenApp(string name) => new(ActionKind.OpenApp, name);
    public static DiveAction FocusWindow(WindowInfo w) => new(ActionKind.FocusWindow, Window:w);
    public static DiveAction OpenUrl(string url) => new(ActionKind.OpenUrl, url);
    public static DiveAction Key(KeyCombo combo) => new(ActionKind.Key, Combo:combo);
    public static DiveAction Type(string text) => new(ActionKind.Type, text);
    public static DiveAction Scroll(int n) => new(ActionKind.Scroll, Amount:n);
    public static DiveAction Volume(int n) => new(ActionKind.Volume, Amount:n);
    public static DiveAction Appearance(bool dark) => new(ActionKind.Appearance, Dark:dark);
    public string Summary => Kind switch
    {
        ActionKind.Click when Item != null => ClickLabel(Item),
        ActionKind.OpenApp => L($"打开{Text}", $"Open {Text}"),
        ActionKind.FocusWindow when Window != null => L($"切到{Window.App} {Window.Title}", $"Switch to {Window.App} {Window.Title}").TrimEnd(),
        ActionKind.OpenUrl => Page.Shown(Text),
        ActionKind.Key => L($"按键 {Combo}", $"Press {Combo}"),
        ActionKind.Type => L("输入", "Type ") + "“" + (Text.Length > 40 ? Text[..40] + "…" : Text) + "”",
        ActionKind.Scroll => Amount > 0 ? L("往下滚动","Scroll down") : L("往上滚动","Scroll up"),
        ActionKind.Appearance => Dark ? L("换成深色模式","Switch to dark mode") : L("换成浅色模式","Switch to light mode"),
        ActionKind.Volume => Amount > 0 ? L("调大音量","Turn the volume up") : L("调小音量","Turn the volume down"),
        _ => ""
    };
    private static string ClickLabel(ScreenItem i)
    {
        var (n,on) = ScreenItem.Apart(i.Name);
        if (i.Kind == "开关" && on.HasValue)
            return on.Value ? L($"关掉{n}（现在开着）",$"Turn off {n} (now on)") : L($"打开{n}（现在关着）",$"Turn on {n} (now off)");
        return L($"点{i.Label}",i.Kind == "文字" ? $"Click the text “{i.Name}”" : $"Click the {i.Name} {i.EnglishKind}");
    }
    public string? Outcome => Kind switch
    {
        ActionKind.OpenApp => L($"{Text}打开了",$"{Text} is open"),
        ActionKind.FocusWindow => L($"切到{Window?.App}了",$"{Window?.App} is in front"),
        ActionKind.OpenUrl => L("打开了","It’s open"),
        ActionKind.Type => L("写好了","It’s written"),
        ActionKind.Appearance => Dark ? L("换成深色了","Dark mode is on") : L("换成浅色了","Light mode is on"),
        ActionKind.Click => L("办好了","Done"),
        _ => null
    };
}
