using System.Text.RegularExpressions;

namespace VoiceDive.Core;

public enum CommandKind { Act, Stop, EndSession, Mute, Resume, Again, Confirm, Cancel, Voice }
public sealed record ReflexMatch(CommandKind Kind, DiveAction? Action = null, bool Voice = false, double Settle = .12);

public static class Reflex
{
    public const string Punctuation = "，。！？、,.!?;；：:~～…\"“”'‘’";
    private static readonly string[] OpenPrefixes = ["打开","切换到","切到","启动","回到","去","open","switchbackto","switchto","launch","start","gobackto","goto","bringup"];
    private static readonly Dictionary<string,ReflexMatch> Table = BuildTable();

    public static string Normalize(string s)
    {
        string t = new(s.ToLowerInvariant().Where(c => !char.IsWhiteSpace(c) && !Punctuation.Contains(c)).ToArray());
        foreach (string p in new[]{"请你","请","麻烦你","麻烦","帮我","给我","please","canyou","couldyou","wouldyou","please"})
            if (t.Length > p.Length && t.StartsWith(p,StringComparison.Ordinal)) t = t[p.Length..];
        foreach (string p in new[]{"一下子","一下","吧","呗","啊","呀","哈","了","please","forme"})
            if (t.Length > p.Length+1 && t.EndsWith(p,StringComparison.Ordinal)) t = t[..^p.Length];
        return t;
    }

    private static Dictionary<string,ReflexMatch> BuildTable()
    {
        var d = new Dictionary<string,ReflexMatch>(StringComparer.Ordinal);
        void Add(ReflexMatch command, params string[] phrases)
        {
            foreach (var p in phrases) d[Normalize(p)] = command;
        }
        static ReflexMatch Act(DiveAction action) => new(CommandKind.Act, action);
        static ReflexMatch Key(string key, params string[] mods) => Act(DiveAction.Key(new(key,mods)));
        Add(Act(DiveAction.Scroll(6)), "往下翻", "往下滚", "向下滚动", "往下滑", "下滑", "往下", "向下翻", "继续往下");
        Add(Act(DiveAction.Scroll(-6)), "往上翻", "往上滚", "向上滚动", "往上滑", "上滑", "往上", "向上翻", "继续往上");
        Add(Key("pagedown"), "下一屏", "往下翻一页", "page down");
        Add(Key("pageup"), "上一屏", "往上翻一页", "page up");
        Add(Act(DiveAction.Scroll(-200)), "回到顶部", "翻到最上面", "到顶", "最上面", "滑到顶", "滑到顶部", "滑到最上面", "拉到顶", "滚到顶", "翻到顶", "scroll to top", "scroll to the top", "scroll all the way up", "go to the top", "back to top", "back to the top", "top of the page");
        Add(Act(DiveAction.Scroll(200)), "翻到底部", "翻到最下面", "到底", "最下面", "滑到底", "滑到底部", "滑到最下面", "拉到底", "滚到底", "翻到底", "scroll to bottom", "scroll to the bottom", "scroll all the way down", "go to the bottom", "bottom of the page", "scroll to the end");
        Add(Key("tab", "ctrl"), "下一个标签", "下一个标签页", "next tab", "go to the next tab");
        Add(Key("tab", "ctrl", "shift"), "上一个标签", "上一个标签页", "previous tab", "go to the previous tab");
        Add(Key("t", "ctrl"), "新建标签", "新建标签页", "新标签页", "打开新标签页", "new tab", "open a new tab", "open new tab");
        Add(Key("n", "ctrl"), "新建窗口", "new window", "open a new window");
        Add(Key("c", "ctrl"), "复制", "拷贝", "copy", "copy that", "copy this", "copy it");
        Add(Key("v", "ctrl"), "粘贴", "paste", "paste it", "paste that", "paste it here");
        Add(Key("a", "ctrl"), "全选", "select all", "select everything");
        Add(Key("z", "ctrl"), "撤销", "撤回上一步", "undo", "undo that", "undo it");
        Add(Key("z", "ctrl", "shift"), "重做", "redo", "redo that");
        Add(Key("s", "ctrl"), "保存", "save", "save it", "save this", "save that");
        Add(Key("f", "ctrl"), "页内查找", "查找", "find", "find on page", "find in page");
        Add(Key("r", "ctrl"), "刷新", "刷新页面", "重新加载", "reload", "refresh", "reload the page", "refresh the page", "refresh this page");
        Add(Key("left", "alt"), "后退", "返回上一页", "回到上一页", "上一页网页", "go back", "back", "previous page");
        Add(Key("right", "alt"), "前进", "go forward");
        Add(Key("=", "ctrl"), "放大", "zoom in");
        Add(Key("-", "ctrl"), "缩小", "zoom out");
        Add(Key("down", "win"), "最小化", "minimize", "minimize this", "minimize the window", "minimise");
        Add(Key("f11"), "全屏", "退出全屏", "full screen", "enter full screen", "exit full screen", "go full screen", "leave full screen");
        Add(Key("tab", "win"), "显示所有窗口", "调度中心", "mission control", "show all windows");
        Add(Key("win"), "聚焦搜索", "spotlight");
        Add(Key("return"), "回车", "按回车", "press enter", "press return", "hit enter", "hit return");
        Add(Key("tab"), "下一个输入框", "按tab", "press tab", "next field");
        Add(Key("escape"), "按esc", "退出弹窗", "escape", "press escape");
        Add(Act(DiveAction.Volume(12)), "大声点", "声音大一点", "音量大一点", "调大音量", "volume up", "louder", "turn it up", "turn up the volume", "turn the volume up");
        Add(Act(DiveAction.Volume(-12)), "小声点", "声音小一点", "音量小一点", "调小音量", "volume down", "quieter", "turn it down", "turn down the volume", "turn the volume down");
        Add(new(CommandKind.Stop), "停", "停下", "停止", "停一停", "别动", "暂停", "先停", "stop", "pause", "stop it", "stop that", "hold on", "wait", "freeze");
        Add(new(CommandKind.EndSession), "退下", "你退下", "结束会话", "可以退下了", "没事了", "goodbye", "bye", "bye bye", "end session", "end the session", "that's all", "that will be all", "we're done", "dismissed");
        Add(new(CommandKind.Mute), "静音", "别听了", "mute", "stop listening", "mute yourself");
        Add(new(CommandKind.Resume), "继续", "接着做", "继续做", "resume", "continue", "go on", "keep going", "carry on");
        Add(new(CommandKind.Again), "再来一次", "再来", "重复一次", "again", "do it again", "one more time", "once more", "do that again");
        Add(new(CommandKind.Confirm), "确认", "同意", "可以", "确定", "是的", "好的", "发吧", "行", "confirm", "yes", "ok", "okay", "yeah", "yep", "sure", "go ahead", "do it", "yes please");
        Add(new(CommandKind.Cancel), "取消", "不要", "不行", "算了", "不用", "cancel", "no", "nope", "never mind", "forget it", "don't", "no thanks");
        Add(Key("win"), "Windows 搜索", "系统搜索", "打开开始菜单", "open start menu", "windows search");
        Add(Key("tab","win"), "任务视图", "打开任务视图", "task view");
        return d;
    }

    public static bool IsFiller(string s) => Normalize(s) is "嗯" or "嗯嗯" or "呃" or "额" or "啊" or "哦" or "噢" or "哎" or "诶" or "唉" or "那个" or "这个" or "就是" or "然后" or "um" or "uh" or "uhm" or "hmm" or "mm" or "er" or "ah" or "oh" or "well" or "so" or "and" or "like" or "youknow";
    private static bool? Appearance(string t)
    {
        if (t.Length > 40) return null;
        foreach (var (dark,names) in new[]{ (true,new[]{"深色模式","暗色模式","黑暗模式","夜间模式","darkmode"}),
                                             (false,new[]{"浅色模式","亮色模式","明亮模式","日间模式","白天模式","lightmode"}) })
        {
            var n = names.FirstOrDefault(x=>t.EndsWith(x,StringComparison.Ordinal));
            if (n == null) continue;
            string before = t[..^n.Length];
            if (before.Length == 0) return dark;
            if (new[]{"不要","别","dont","donot"}.Any(before.Contains)) return null;
            if (new[]{"换成","切换到","切换成","切到","切成","换到","调成","改成","变成","打开","开启","用","switchto","changeto","goto","turnon","enable","use","backto"}.Any(before.EndsWith)) return dark;
            if (new[]{"关掉","关闭","退出","turnoff","disable"}.Any(before.EndsWith)) return !dark;
        }
        return null;
    }

    private static bool? Voice(string t)
    {
        if (t.Length > 40) return null;
        bool Fits(string p) => Regex.IsMatch(t,"^(?:" + p + ")$",RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));
        if (Fits("(?:你|把|以后|先)*(?:关闭|关掉|关上|不要|不用|别用|取消)(?:语音|声音)(?:回复|回答|回话)(?:我)?|(?:把)?(?:语音|声音)(?:回复|回答|回话)(?:关闭|关掉|关上|关)|(?:以后)?只(?:显示|用)文字(?:回复)?(?:我)?") ||
            Fits("(?:turnoff|disable|stop)(?:the)?(?:spokenreplies|voicereplies)")) return false;
        if (Fits("(?:你|把|以后|都|要|得|应该|可以|记得|必须|也)*(?:打开|开启|恢复|用|使用)?(?:语音|声音|说话)(?:来)?(?:回复|回答|回应|回话)(?:我|打开|开启|要|说话|出来|有声音)*|(?:你)?(?:怎么|为什么|为啥|咋)(?:都|又|还)?(?:不|没|没有)(?:用)?(?:语音|声音|说话|出声|吭声)(?:回复|回答|回应|回话)?(?:我)?|(?:你)?(?:开口|要|得|应该)*(?:说话|出声)") ||
            Fits("(?:turnon|enable)(?:the)?(?:spokenreplies|voicereplies)|(?:speak|talk|reply|answer)(?:tome)?(?:outloud|aloud)|(?:speak|talk)tome|whyareyou(?:so)?(?:silent|quiet)|whydontyou(?:speak|talk)(?:tome)?")) return true;
        return null;
    }
    public static bool IsQuestion(string s)
    {
        bool Has(string p) => Regex.IsMatch(s,p,RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(200));
        if (!s.IsEastAsian()) return Has(@"^(?:so|and|but|well|hey)?[\s,]*(?:what|how|why|who|whose|where|which|when|is|are|am|do|does|did|was|were|has|have|should|will)\b");
        const string lead = @"^(?:请问|请|你|麻烦你?|再|先|然后|那|就|现在|，|,|\s)*";
        const string verb = "(?:给.{1,8}?(?:发|打|写|说|留言|回)|跟.{1,8}?说|帮我?|给我|替我|把|打开|关闭|关掉|关上|播放|搜索?|切换?到?|换成|新建|发给?|写|读一下|念一下|翻译|总结|整理|记住?|告诉|回复|约|订|放大|缩小|点一下|点击|往下|往上)(?!了|过|什么|谁|哪|几|多少)";
        if (Has(@"(?:了|过)(?:吗|没有|没)[？?。\s]*$")) return true;
        if (Has(lead+"(?:能不能|可不可以|可以|能|可否|能否)(?:请|麻烦|再|先|也|你)*"+verb) ||
            Has(lead+"(?:帮我|给我|替我|麻烦)(?!什么|谁|哪|几|多少)")) return false;
        if (Has(@"(?:吗|呢|没有|没)[？?。\s]*$") && !Has(@"(?:好|行|可以)吗[？?。\s]*$")) return true;
        if (Has(lead+verb)) return false;
        return new[]{"吗","呢","什么","怎么","为什么","谁","哪","多少","几","是不是","能不能","有没有","?","？"}.Any(s.Contains);
    }

    private static int? Scroll(string t)
    {
        if (t.Length > 120) return null;
        var m = Regex.Match(t, t.IsEastAsian() ? @"^(?:再|继续|接着|然后|把|让|网页|页面|屏幕|浏览器|鼠标|滚轮|窗口|内容|给我|帮我|你)*(?:往|向|朝)?(下|上)(?:面|边)?(?:滑动|滚动|滑|翻|滚|拉|划|刷|挪)(?:下去|上去|下来|上来|一下)?(?:网页|页面|屏幕|鼠标|滚轮)?(一点点|一点儿|一点|一些|点|半屏|半页|一页|一屏|两页|两屏|三页|三屏)?$"
            : @"^(?:now|then|and|just|keep|continue)*(?:scroll|scrolling|swipe|go|move)(?:the|this)?(?:page|window|screen)?(down|up)(?:the|this)?(?:page|window|screen)?(alittlebit|alittle|abit|slightly|halfapage|apage|onepage|ascreen|twopages|threepages)?(?:more|further|again)?$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));
        if (!m.Success) return null;
        var n = m.Groups[2].Value switch
        {
            "" => 6, "半页" or "半屏" or "halfapage" => 4, "一页" or "一屏" or "apage" or "onepage" or "ascreen" => 7,
            "两页" or "两屏" or "twopages" => 14, "三页" or "三屏" or "threepages" => 21, _ => 2
        };
        return m.Groups[1].Value is "下" or "down" ? n : -n;
    }

    private static string Bare(string name)
    {
        foreach (var p in new[]{"the","my"})
            if (name.StartsWith(p,StringComparison.Ordinal) && name.Length > p.Length) { name=name[p.Length..]; break; }
        foreach (var p in new[]{"application","app","window"})
            if (name.EndsWith(p,StringComparison.Ordinal) && name.Length > p.Length) { name=name[..^p.Length]; break; }
        return name;
    }
    public static ReflexMatch? Match(string heard, IReadOnlyList<WindowInfo>? windows = null,
        Func<string,string?>? resolveApp = null)
    {
        string t = Normalize(heard);
        if (t.Length == 0) return null;
        if (Table.TryGetValue(t,out var command)) return command;
        if (Scroll(t) is {} n) return new(CommandKind.Act,DiveAction.Scroll(n));
        if (Voice(t) is {} on) return new(CommandKind.Voice, Voice:on, Settle:.2);
        if (Appearance(t) is {} dark) return new(CommandKind.Act,DiveAction.Appearance(dark),Settle:.2);
        foreach (var p in OpenPrefixes.Where(p => t.StartsWith(p,StringComparison.Ordinal) && t.Length>p.Length))
        {
            string full=t[p.Length..], shortName=char.IsAscii(p[0]) ? Bare(full) : full;
            foreach (var name in new[]{full,shortName}.Distinct())
            {
                if (p is not ("打开" or "open" or "启动" or "launch" or "start") &&
                    windows?.FirstOrDefault(w => Normalize(w.App)==name || (w.Title.Length>0 && Normalize(w.Title)==name)) is {} window)
                    return new(CommandKind.Act,DiveAction.FocusWindow(window),Settle:.3);
                if (resolveApp?.Invoke(name) is {} app) return new(CommandKind.Act,DiveAction.OpenApp(app),Settle:.3);
            }
        }
        return null;
    }
}

public static class Echo
{
    public static bool Matches(string heard,string said)
    {
        var h=Reflex.Normalize(heard);
        var r=Reflex.Normalize(said);
        if (r.Length==0) return false;
        if (h.Length==0) return true;
        if (heard.IsEastAsian() || said.IsEastAsian())
        {
            if (r.Contains(h)) return true;
            var a=Candidates.Bigrams(h);
            var b=Candidates.Bigrams(r);
            return (double)a.Count(b.Contains) / Math.Max(1,a.Count) > .5;
        }
        static string[] Words(string s) => s.ToLowerInvariant().Split((Reflex.Punctuation+" \t\r\n").ToCharArray(),StringSplitOptions.RemoveEmptyEntries);
        var words=Words(heard);
        if (words.Length < 3 && Reflex.Match(heard)!=null) return false;
        var known=Words(said).ToHashSet();
        return words.Count(known.Contains) >= .75 * words.Length;
    }
}
