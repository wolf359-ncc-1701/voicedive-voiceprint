using System.Text;
using System.Text.Json;
using VoiceDive.Core;

namespace VoiceDive.Core.Tests;

public class DecisionTests
{
    private static ScreenItem Item(string kind, string name, double y = 0) =>
        new(kind, name, new ScreenRect(0, y, 40, 16));

    [Fact]
    public void RankingKeepsRelevantControlsInVisualOrderAndAvoidsDuplicates()
    {
        var items = new[] { Item("按钮", "发送"), Item("标签", "通讯录"), Item("标签", "通讯录", 1) }
            .Concat(Enumerable.Range(0, 100).Select(i => Item("文字", $"行{i}", i * 20))).ToArray();
        var state = new ScreenState { App = "微信", Items = items };
        var choices = Candidates.Build("看看通讯录", state, ["日历"], limit: 20);
        Assert.Equal(24, choices.Count);
        Assert.Single(choices, a => a.Item?.Name == "通讯录");
        Assert.DoesNotContain(choices, a => a.Kind == ActionKind.OpenApp);
        Assert.Equal(DiveAction.Key(new KeyCombo("left", "alt")), choices[^2]);
        Assert.Equal(DiveAction.Key(new KeyCombo("escape")), choices[^1]);
        Assert.Equal([DiveAction.Scroll(6), DiveAction.Scroll(-6)], choices.Skip(20).Take(2).ToArray());
    }

    [Fact]
    public void LabelsOnlyCollapseOnTheSameRowAndRepeatedNamesKeepTheirRuntimeIds()
    {
        Lang.Override = Language.Zh;
        var state = new ScreenState
        {
            Items = [Item("文字", "蓝牙"), Item("开关", "蓝牙（开）"), Item("文字", "蓝牙", 300),
                Item("链接", "详情", 40), Item("链接", "详情", 60), Item("链接", "详情", 80) with { RuntimeId = "row3" }]
        };
        var choices = Candidates.Build("打开第三个详情", state);
        Assert.Single(choices, a => a.Summary == "点文字 蓝牙");
        Assert.Contains(choices, a => a.Summary == "关掉蓝牙（现在开着）");
        Assert.Equal("row3", Assert.Single(choices, a => a.Summary == "点链接 详情（第3个）").Item!.RuntimeId);
        Assert.Equal("详情", state.Items[^1].Name);
    }

    [Fact]
    public void SuggestionsLimitWindowsAndAppsAndSkipProtectedContent()
    {
        var state = new ScreenState
        {
            App = "Editor", BundleId = "Editor",
            Items = [Item("按钮", "public"), Item("输入框", "private") with { Secure = true }],
            Windows = Enumerable.Range(0, 12).Select(n => new WindowInfo("App", $"title-{n}", n, default)).ToArray()
        };
        var apps = Enumerable.Range(0, 10).Select(n => $"Foo {n}");
        var candidates = Candidates.Build("open Foo", state, apps);
        Assert.Equal(8, candidates.Count(x => x.Kind == ActionKind.FocusWindow));
        Assert.Equal(5, candidates.Count(x => x.Kind == ActionKind.OpenApp));
        Assert.DoesNotContain(candidates, a => a.Window?.Title == "title-0");
        Assert.DoesNotContain(candidates, a => a.Item?.Name == "private");
        Assert.DoesNotContain("private", BrainPrompt.User("read", state));
        var request = new DecisionRequest("read", state, [DiveAction.Click(state.Items[1])]);
        Assert.Empty(request.Actions);
        Assert.DoesNotContain(Candidates.Build("open Bitwarden", state, ["Bitwarden"]), a => a.Kind == ActionKind.OpenApp);
        Assert.Empty(new DecisionRequest("read", state, [DiveAction.OpenApp("Consent.exe")]).Actions);
        foreach (var restricted in new[] { state with { FocusSecure = true },
                     state with { TargetIntegrity = 8192 }, state with { CurrentIntegrity = 8192 },
                     state with { TargetIntegrity = -1, CurrentIntegrity = 8192 }, state with { Handle = 1 },
                     state with { BundleId = "1Password.exe" }, state with { CurrentIntegrity = 1, TargetIntegrity = 2 } })
        {
            Assert.Empty(Candidates.Build("read", restricted));
            Assert.DoesNotContain("public", BrainPrompt.User("read", restricted));
            Assert.Empty(new DecisionRequest("read", restricted, candidates).Actions);
        }
    }

    [Fact]
    public void RequestCarriesTheSameQuestionForEveryModelAndShufflesBySeed()
    {
        var state = new ScreenState { App = "文档", WindowTitle = "写字板" };
        var candidates = Enumerable.Range(0, 25).Select(i => DiveAction.OpenApp("app " + i)).ToList();
        DecisionRequest Make(ulong seed) => new("打开应用", state, candidates, ["已完成"], ["上一步"], ["记忆"], seed);
        var first = Make(1);
        Assert.Equal(first.Actions.Values, Make(1).Actions.Values);
        Assert.False(first.Actions.Values.SequenceEqual(Make(2).Actions.Values));
        Assert.Equal(candidates.Count, first.Actions.Values.Distinct().Count());
        using var body = JsonDocument.Parse(first.Body("vendor/model\"quoted"));
        using var other = JsonDocument.Parse(first.Body("other"));
        var root = body.RootElement;
        Assert.Equal("vendor/model\"quoted", root.GetProperty("model").GetString());
        string text = root.GetProperty("state").GetString()!;
        foreach (var word in new[] { "文档", "写字板", "打开应用", "已完成", "上一步", "记忆" }) Assert.Contains(word, text);
        var q = root.GetProperty("questions");
        Assert.Equal(other.RootElement.GetProperty("questions").GetRawText(), q.GetRawText());
        Assert.False(q.TryGetProperty("to_me", out _));
        var next = q.GetProperty("next");
        Assert.Equal("choice", next.GetProperty("type").GetString());
        var criteria = next.GetProperty("criteria");
        Assert.Equal(candidates.Count + 5, criteria.EnumerateObject().Count());
        foreach (var id in new[] { "done", "answer", "write", "plan", "look" }) Assert.True(criteria.TryGetProperty(id, out _));
        Assert.False(criteria.TryGetProperty("none", out _));
        foreach (var k in new[] { "risky", "finished", "single" }) Assert.Equal("noul", q.GetProperty(k).GetProperty("type").GetString());
    }

    [Fact]
    public void ChoiceIsBoundToItsSnapshotAndProbabilitiesTakePrecedence()
    {
        var action = DiveAction.Click(Item("标签", "通讯录"));
        var request = new DecisionRequest("通讯录", new(), [action]);
        var reply = """
            {"answers":{"next":{"choice":"c1","confidence":0.1,"probabilities":{"c1":0.97}},"risky":{"noul":0.02},"finished":{"noul":0.9},"single":{"noul":1}},"usage":{"input_tokens":310,"output_tokens":12,"cost":0.00002}}
            """u8.ToArray();
        var decision = Decision.Parse(reply, request.Actions);
        Assert.Equal(new Decision(DecisionChoice.Act, action, .97, .02, .9, 1, new Usage(322, .00002)), decision);
        Assert.Null(Decision.Parse(reply, new Dictionary<string, DiveAction>()));
    }

    [Theory]
    [InlineData("done", DecisionChoice.Done)]
    [InlineData("answer", DecisionChoice.Answer)]
    [InlineData("write", DecisionChoice.Write)]
    [InlineData("plan", DecisionChoice.Plan)]
    [InlineData("look", DecisionChoice.Look)]
    public void ModelExitsNeedNoMatchingAction(string id, DecisionChoice choice)
    {
        var reply = JsonSerializer.SerializeToUtf8Bytes(new { answers = new { next = new { choice = id, confidence = .65 } } });
        Assert.Equal(new Decision(choice, null, .65, 0, 1, 0, new Usage()), Decision.Parse(reply, new Dictionary<string, DiveAction>()));
    }

    [Theory]
    [InlineData("{")]
    [InlineData("{}")]
    [InlineData("null")]
    [InlineData("""{"answers":{"next":{"choice":"c12345"}}}""")]
    [InlineData("""{"answers":{"next":{"choice":1}}}""")]
    [InlineData("""{"answers":{"next":[]}}""")]
    public void InvalidOrInventedResponsesReturnNoAction(string input) =>
        Assert.Null(Decision.Parse(Encoding.UTF8.GetBytes(input), new Dictionary<string, DiveAction>()));

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(50)]
    [InlineData(500)]
    public void StreamPreservesMultilineTextAndMailAcrossArbitraryChunks(int width)
    {
        var text = "SAY Here it is\r\nSTEP click the page\r\nTYPE In the abyss,\r\nOpen your eyes,\r\n\r\nthe light is gone.\r\n" +
                   "KEY cmd+s\nTYPE one\\ntwo\nMAIL a@b.example ｜ 新年快乐 ｜ 您好：\n\n谢谢您。\\n祝好\nDONE";
        var script = new Script();
        var lines = text.Chunk(width).SelectMany(chunk => script.Feed(new string(chunk))).ToList();
        lines.AddRange(script.Finish());
        Assert.Equal(
        [
            new ScriptLine(ScriptKind.Say, "Here it is"),
            new ScriptLine(ScriptKind.Step, "click the page"),
            new ScriptLine(ScriptKind.Type, "In the abyss,\nOpen your eyes,\n\nthe light is gone."),
            new ScriptLine(ScriptKind.Key, Key: new KeyCombo("s", "ctrl")),
            new ScriptLine(ScriptKind.Type, "one\ntwo"),
            new ScriptLine(ScriptKind.Mail, "a@b.example", "新年快乐", "您好：\n\n谢谢您。\n祝好"),
            new ScriptLine(ScriptKind.Done)
        ], lines.ToArray());
        Assert.Empty(script.Finish());
    }

    [Fact]
    public void ScriptGrammarRejectsMalformedCommands()
    {
        foreach (var s in new[] { "KEY ", "KEY unknown+x", "MAIL | |", "WORD a=b=c", "EVENT 会 | 2027-01-01 17:00 | 2027-01-01 16:00",
                     "EVENT 飞书会议 | 明天 | 后天", "SHELL launch", "DONE extra" }) Assert.Null(ScriptLine.Parse(s));
        Assert.Equal(new ScriptLine(ScriptKind.Event, "会", "2027-01-01 16:00", "2027-01-01 17:00"),
            ScriptLine.Parse("EVENT 会 | 2027-01-01 16:00 | 2027-01-01 17:00"));
        Assert.Equal(new ScriptLine(ScriptKind.Word, "欧卡", "Orca"), ScriptLine.Parse("WORD：欧卡 ＝ Orca"));
        Assert.Equal(new ScriptLine(ScriptKind.Mail, "", "主题", "abc|def"), ScriptLine.Parse("MAIL |主题|abc|def"));
        Assert.Equal(ScriptKind.Open, ScriptLine.Parse("open: Editor")!.Kind);
        Assert.Equal(ScriptKind.Ack, ScriptLine.Parse("ACK 好")!.Kind);
        Assert.Equal(ScriptKind.Remember, ScriptLine.Parse("REMEMBER note")!.Kind);
        Assert.Equal(ScriptKind.Forget, ScriptLine.Parse("FORGET note")!.Kind);
    }

    [Fact]
    public void DraftsAndSummariesUseEncodedFieldsAndNeverExposeTheQuery()
    {
        Assert.Equal("https://a.example/?su=%E6%96%B0%E5%B9%B4%20%E5%A5%BD&body=%E4%BD%A0%E5%A5%BD%0A%E8%B0%A2%E8%B0%A2%20100%25",
            Page.Url("https://a.example/?su=新年 好&body=你好%0A谢谢 100%")!.AbsoluteUri);
        Assert.Equal("https://a.example/x?y=%E4%BD%A0#z", Page.Url("https://a.example/x?y=%E4%BD%A0#z")!.AbsoluteUri);
        var mail = Page.Mail("a@b.example", "新年 & 好", "你好\n再见", true);
        Assert.Equal("https://mail.google.com/mail/?view=cm&fs=1&to=a@b.example&su=%E6%96%B0%E5%B9%B4%20%26%20%E5%A5%BD&body=%E4%BD%A0%E5%A5%BD%0A%E5%86%8D%E8%A7%81", mail);
        Assert.Contains("“新年 & 好”", Page.Shown(mail));
        Assert.EndsWith(" a.example/x", Page.Shown("https://a.example/x?y=1"));
        Assert.Equal("mailto:a@b.example?subject=s&body=b", Page.Mail("a@b.example", "s", "b", false));
        Assert.True(Page.IsAddress(" https://a.example/x?y=1\n"));
        Assert.False(Page.IsAddress("file:///tmp/file"));
        Assert.False(Page.IsAddress("https://a.example@b.example"));
        Assert.True(Page.IsAddressBar("Address and search bar"));
        Assert.False(Page.IsAddressBar("收件地址"));
        Assert.True(Page.MeansAddressBar("点一下地址栏"));
        var from = Page.Moment("2027-01-01 16:00")!.Value;
        var to = Page.Moment("2027-01-01T17:00")!.Value;
        Assert.Equal(TimeSpan.FromHours(1), to - from);
        var form = Page.FeishuEvent("周会 A&B", from, to);
        Assert.True(Page.IsForm(form));
        Assert.Contains("“周会 A&B”", Page.Shown(form));
        Assert.Contains("SUMMARY:a\\, b\r\n", Page.CalendarFile("a, b", from, to));
        Assert.DoesNotContain("\r\nINJECT:", Page.CalendarFile("title\nINJECT:example", from, to));
    }

    [Fact]
    public void IntentAndRepeatFiltersMatchEnglishAndChinese()
    {
        Assert.True(Page.WritesMail("帮我写封邮件"));
        Assert.False(Page.WritesMail("Reply to this email"));
        Assert.True(Page.MakesEvent("Schedule a meeting tomorrow at 4 pm"));
        Assert.False(Page.MakesEvent("打开飞书"));
        Assert.True(Page.WantsNewest("播放最新的一期视频"));
        Assert.False(Page.WantsNewest("What is the latest news"));
        Assert.True(Script.Replaces("Make it shorter"));
        Assert.False(Script.Replaces("写一封邀请信"));
        Assert.True(Script.Repeats("嘿，这周六一起去潜水吗？期待你的回复！", "嗨，这周六一起去潜水吗？期待你的回复。"));
        Assert.False(Script.Repeats("milk", "eggs"));
        var splitter = new Splitter(SplitMode.Sentences);
        Assert.Equal(["今天有雨。"], splitter.Feed("今天有雨。记得带").ToArray());
        Assert.Equal(["记得带"], splitter.Finish().ToArray());
    }

    [Fact]
    public void EndpointDistinguishesShortPausesIncompleteSpeechAndNoise()
    {
        foreach (var s in new[] { "打开张伟的聊天", "刷新一下", "Open the chat with Sam.", "Zoom in", "Log in" })
            Assert.True(Endpointer.LooksFinished(s));
        foreach (var s in new[] { "帮我把", "打开设置然后", "给李娜发消息说我想要", "打开", "Open the", "Tell Sam that I am going to", "Click the," })
            Assert.False(Endpointer.LooksFinished(s));
        var e = new Endpointer();
        Assert.Equal(Endpointer.Verdict.Wait, e.Judge("往下翻", .3, .05, phrase: true));
        Assert.Equal(Endpointer.Verdict.Speculate, e.Judge("打开", .13, .05));
        Assert.Equal(Endpointer.Verdict.Commit, e.Judge("往下翻", .45, .45, phrase: true));
        Assert.Equal(Endpointer.Verdict.Commit, e.Judge("打开张伟的聊天", .8, .8, finished: .9));
        Assert.Equal(Endpointer.Verdict.Commit, e.Judge("给李娜发消息说我想要", 1.8, 1.8, finished: .1));
        Assert.NotEqual(Endpointer.Verdict.Commit, e.Judge("打开张伟的聊天", 1.7, 1.7, finished: .1));
        Assert.NotEqual(Endpointer.Verdict.Commit, e.Judge("打开张伟的聊天", 1.5, .05));
        Assert.Equal(Endpointer.Verdict.Commit, e.Judge("打开张伟的聊天", 2.6, 0));
        e.Pause = 1.5;
        Assert.NotEqual(Endpointer.Verdict.Commit, e.Judge("打开张伟的聊天", 1.15, 1.15, finished: .9));
    }
}
