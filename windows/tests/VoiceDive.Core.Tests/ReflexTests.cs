namespace VoiceDive.Core.Tests;

public class ReflexTests
{
    [Theory]
    [InlineData("新建标签页", "ctrl+t")]
    [InlineData("new window", "ctrl+n")]
    [InlineData("复制", "ctrl+c")]
    [InlineData("paste it here", "ctrl+v")]
    [InlineData("全选", "ctrl+a")]
    [InlineData("undo", "ctrl+z")]
    [InlineData("重做", "ctrl+shift+z")]
    [InlineData("保存", "ctrl+s")]
    [InlineData("find on page", "ctrl+f")]
    [InlineData("请帮我刷新一下", "ctrl+r")]
    [InlineData("Could you refresh the page, please?", "ctrl+r")]
    [InlineData("放大", "ctrl++")]
    [InlineData("zoom out", "ctrl+-")]
    [InlineData("后退", "alt+left")]
    [InlineData("go forward", "alt+right")]
    [InlineData("最小化", "win+down")]
    [InlineData("全屏", "f11")]
    [InlineData("task view", "win+tab")]
    [InlineData("系统搜索", "win")]
    public void FixedPhrasesUseWindowsShortcuts(string phrase, string keys)
    {
        var action = Reflex.Match(phrase)?.Action;
        Assert.Equal(DiveAction.Key(KeyCombo.Parse(keys)!), action);
        Assert.Equal(GateResult.Allow, Gate.Check(action!, "app").Result);
    }

    [Theory]
    [InlineData("往下滑一下", 6)]
    [InlineData("再往下滑一点", 2)]
    [InlineData("网页往下滑", 6)]
    [InlineData("鼠标往上滚", -6)]
    [InlineData("往上划一点", -2)]
    [InlineData("往下翻两页", 14)]
    [InlineData("滑到底", 200)]
    [InlineData("回到顶部", -200)]
    [InlineData("Scroll down.", 6)]
    [InlineData("Please scroll down a bit", 2)]
    [InlineData("scroll the page up", -6)]
    [InlineData("Keep scrolling down.", 6)]
    [InlineData("Scroll down two pages", 14)]
    [InlineData("scroll to the bottom", 200)]
    [InlineData("Go to the top.", -200)]
    [InlineData("Can you scroll down a little more?", 2)]
    [InlineData("go up", -6)]
    public void ScrollDistanceAndDirection(string phrase, int amount) =>
        Assert.Equal(DiveAction.Scroll(amount), Reflex.Match(phrase)?.Action);

    [Fact]
    public void WholeCommandsOnly()
    {
        foreach (var t in new[] { "我刚才说往下翻的时候它没动", "", "关掉", "删了", "发出去", "不要打开深色模式",
            "Don't turn on dark mode", "写一段话介绍深色模式", "下一页", "往下看看有没有价格", "上海往下",
            "把第二张往下拉到相册里", "scroll down to the comments", "move the file down", "go up to the office" })
            Assert.Null(Reflex.Match(t));
        foreach (var (phrase, kind) in new (string, CommandKind)[] { ("停", CommandKind.Stop), ("退下", CommandKind.EndSession),
            ("Hold on.", CommandKind.Stop), ("Don’t.", CommandKind.Cancel), ("That's all.", CommandKind.EndSession),
            ("Go ahead.", CommandKind.Confirm), ("Keep going", CommandKind.Resume), ("Do it again.", CommandKind.Again),
            ("Stop listening.", CommandKind.Mute) })
            Assert.Equal(kind, Reflex.Match(phrase)?.Kind);
        Assert.True(Reflex.IsFiller("嗯。"));
        Assert.True(Reflex.IsFiller("you know"));
        Assert.False(Reflex.IsFiller("好的"));
        Assert.False(Reflex.IsFiller("嗯打开微信"));
    }

    [Fact]
    public void OpeningAppsRequiresAnExactResolvedNameAndAllowsMoreTimeToFinishSpeaking()
    {
        static string? Resolve(string s) => s switch { "设置" => "系统设置", "notes" => "Notes", _ => null };
        var w = new WindowInfo("Edge", "Inbox", 1, default);
        var command = Reflex.Match("打开设置", resolveApp: Resolve);
        Assert.Equal(DiveAction.OpenApp("系统设置"), command?.Action);
        Assert.True(command?.Settle > Reflex.Match("刷新")?.Settle);
        Assert.Equal(DiveAction.OpenApp("Notes"), Reflex.Match("open the notes app", resolveApp: Resolve)?.Action);
        foreach (var t in new[] { "切到Edge", "Go back to Edge.", "go to the Edge window" })
            Assert.Equal(DiveAction.FocusWindow(w), Reflex.Match(t, [w], Resolve)?.Action);
        foreach (var t in new[] { "打开设置里的蓝牙", "open notes and write milk", "start recording" })
            Assert.Null(Reflex.Match(t, [w], Resolve));
    }

    [Fact]
    public void AppearanceAndSpokenRepliesAreLocalOnlyForExplicitPhrases()
    {
        foreach (var t in new[] { "深色模式", "天黑了，帮我换成深色模式。", "切换到深色模式吧", "Switch to dark mode, please." })
            Assert.Equal(DiveAction.Appearance(true), Reflex.Match(t)?.Action);
        foreach (var t in new[] { "换回来，用浅色模式", "关掉深色模式", "Switch back to light mode." })
            Assert.Equal(DiveAction.Appearance(false), Reflex.Match(t)?.Action);
        foreach (var t in new[] { "语音回复我", "你要用语音回复我", "打开语音回复", "语音回复要说话", "你怎么不说话",
            "你怎么没有语音回复我", "怎么没声音", "你说话", "Turn on spoken replies", "Talk to me.", "Why don’t you talk to me?" })
            Assert.True(Reflex.Match(t) is { Kind: CommandKind.Voice, Voice: true }, t);
        foreach (var t in new[] { "关闭语音回复", "把语音回复关掉", "不要语音回复", "只显示文字", "turn off spoken replies" })
            Assert.True(Reflex.Match(t) is { Kind: CommandKind.Voice, Voice: false }, t);
        foreach (var t in new[] { "用语音回复张伟", "别说话", "闭嘴", "他怎么不说话", "声音大一点", "打开声音设置", "talk to me about the weather" })
            Assert.NotEqual(CommandKind.Voice, Reflex.Match(t)?.Kind);
    }

    [Fact]
    public void QuestionsPoliteCommandsAnnotationsAndAmbiguousReferencesAreSeparated()
    {
        foreach (var t in new[] { "能不能帮我打开微信", "你能帮我把音量调大吗", "可以帮我写首诗吗？", "帮我打开微信好吗",
            "把那几张图发给他", "帮我看看他说了什么", "打开第几集都行", "麻烦你搜一下附近有哪些咖啡店", "给张伟发消息说我几点到",
            "Can you open it?", "打开绘图软件", "继续", "再来一次", "取消" })
            Assert.True(SurfaceIntent.Classify(t) == SurfaceKind.Action, t);
        foreach (var t in new[] { "他说了什么？", "现在几点了", "你能听到我说话吗", "这个多少钱", "为什么打不开", "帮我发了吗",
            "写什么好呢", "打开了没有", "What did he say?", "你是谁", "Can you hear me?" })
            Assert.True(SurfaceIntent.Classify(t) == SurfaceKind.Answer, t);
        foreach (var t in new[] { "把这句标出来", "圈一下第三行", "帮我画一个箭头", "给这张图加批注", "draw a diagram",
            "highlight this paragraph", "circle that button" })
            Assert.True(SurfaceIntent.Classify(t) == SurfaceKind.Annotation, t);
        foreach (var t in new[] { "弄一下这个", "那个怎么办", "改一下它", "fix it", "do that" })
            Assert.True(SurfaceIntent.Classify(t) == SurfaceKind.Clarification, t);
    }

    [Fact]
    public void EchoAndPunctuationKeepShortCommandsAndDecimalPoints()
    {
        Assert.True(Echo.Matches("the review moved to three", "Sam says the review moved to three on Friday."));
        Assert.True(Echo.Matches("评审改到下午三点", "张伟说周五的评审改到下午三点"));
        Assert.False(Echo.Matches("yes", "Send it, yes or no?"));
        Assert.False(Echo.Matches("scroll down", "I scrolled down the page for you"));
        Assert.False(Echo.Matches("打开微信", "张伟说周五的评审改到下午三点"));
        Assert.Equal("Go diving on Saturday and give it a subject.", Punctuation.Tidy("Go diving on Saturday.. and give it a subject."));
        Assert.Equal("Open notes and write. Buy milk", Punctuation.Tidy("Open notes and write... Buy milk"));
        Assert.Equal("Ready? Then go", Punctuation.Tidy("Ready?. Then go"));
        Assert.Equal("Version 1.5 is out.", Punctuation.Tidy("Version 1.5 is out."));
    }
}
