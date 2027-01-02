namespace VoiceDive.Core.Tests;

public class RelayTests
{
    [Fact]
    public void EveryAgentHasAnUnambiguousCanonicalRoute()
    {
        Assert.Equal(26, Relay.Agents.Count);
        foreach (var agent in Relay.Agents)
        {
            Assert.Equal(agent.Name, Relay.Agent(agent.Name));
            Assert.Equal(new Relay.Message(agent.Name, "继续"), Relay.Match($"跟 {agent.Name} 说继续", false));
        }
    }

    [Theory]
    [InlineData("让Claude把测试跑一下。", "Claude", "把测试跑一下。")]
    [InlineData("跟 Claude Code 说，先别提交", "Claude Code", "先别提交")]
    [InlineData("告诉 Codex 改用中文回复", "Codex", "改用中文回复")]
    [InlineData("问一下 ChatGPT 明天适合跑步吗？", "ChatGPT", "明天适合跑步吗？")]
    [InlineData("帮我问问豆包今天吃什么", "豆包", "今天吃什么")]
    [InlineData("对 Grok Bot 说继续", "Grok Bot", "继续")]
    [InlineData("让 chat gpt 写个标题", "ChatGPT", "写个标题")]
    [InlineData("跟克劳德说一声我到了", "Claude", "我到了")]
    [InlineData("叫 Cursor 说：你好", "Cursor", "你好")]
    [InlineData("让千问翻译这一段", "通义千问", "翻译这一段")]
    [InlineData("Tell Claude to run the tests.", "Claude", "run the tests.")]
    [InlineData("Ask ChatGPT what changed today?", "ChatGPT", "what changed today?")]
    [InlineData("Please tell Claude Code not to commit yet", "Claude Code", "not to commit yet")]
    [InlineData("Let Codex know that the build is broken", "Codex", "the build is broken")]
    [InlineData("Say continue to Grok Bot.", "Grok Bot", "continue")]
    [InlineData("Can you ask Cursor to rename this file", "Cursor", "rename this file")]
    [InlineData("tell cloud to summarize this", "Claude", "summarize this")]
    [InlineData("Ask Doubao for a recipe", "豆包", "for a recipe")]
    [InlineData("message chat GPT hello there", "ChatGPT", "hello there")]
    [InlineData("Tell Grock Bob to continue.", "Grok Bot", "continue.")]
    [InlineData("Ask Jemmy and I what the weather is like.", "Gemini", "what the weather is like.")]
    [InlineData("Ask Jemini to summarize this page", "Gemini", "summarize this page")]
    [InlineData("Code X to fix the failing test.", "Codex", "fix the failing test.")]
    public void VerbatimMessageRoutes(string command, string agent, string message) =>
        Assert.Equal(new Relay.Message(agent, message), Relay.Match(command, false));

    [Fact]
    public void PronounsRequireAnAgentInFront()
    {
        foreach (var t in new[] { "跟它说继续", "跟他说继续", "让它继续", "Tell it to 继续" })
        {
            Assert.Equal(new Relay.Message(null, "继续"), Relay.Match(t, true));
            Assert.Null(Relay.Match(t, false));
        }
        Assert.True(Relay.IsAgent("Codex 西雅图", "", "app"));
        Assert.True(Relay.IsAgent("终端", "", "WindowsTerminal.exe"));
        Assert.True(Relay.IsAgent("Edge", "ChatGPT", @"C:\Apps\msedge.exe"));
        Assert.False(Relay.IsAgent("Chromium", "天气预报", "chrome"));
        Assert.False(Relay.IsAgent("微信", "Claude 交流群", "WeChat"));
    }

    [Theory]
    [InlineData("让 Clock把测试跑一遍", "Claude")]
    [InlineData("问一下 Jaminie今天几号", "Gemini")]
    [InlineData("让 Jemminie继续", "Gemini")]
    [InlineData("让 Depsek翻译这一段", "DeepSeek")]
    [InlineData("叫 Kimmy总结一下", "Kimi")]
    [InlineData("告诉 Crsir改用中文回复", "Cursor")]
    [InlineData("跟 Grow说继续", "Grok")]
    [InlineData("跟 Todex说先别提交", "Codex")]
    [InlineData("让 Deep翻译这一段", "DeepSeek")]
    [InlineData("让 Cloth把测试跑一遍", "Claude")]
    public void RecognizesSpeechVariants(string phrase, string agent) =>
        Assert.Equal(agent, Relay.Match(phrase, false, _ => true)?.Agent);

    [Fact]
    public void NamesOfPeopleAndUnreachableAppsAreNotGuessed()
    {
        Assert.Null(Relay.Match("问一下 Jaminie今天几号", false));
        Assert.Null(Relay.Match("问一下 Jaminie今天几号", false, _ => true, _ => true));
        foreach (var t in new[] { "打开 Claude", "跟 Claude 聊聊", "让 Claude", "跟张伟说我晚点到", "告诉李娜材料好了",
            "Claude 是什么", "让屏幕亮一点", "问一下明天的天气", "跟 Claude 说", "跟 Claude 说。", "往下滑",
            "让 Word保存一下", "让 Chrome打开新标签", "跟 Lark说一声", "告诉 Lisa我到了", "跟 Tom说晚点到", "让 Slack静音",
            "告诉 David材料好了", "让 Excel求和", "跟 Kevin说好的", "问 Jimmy来不来", "跟 Cindy说一下", "让 Notion新建一页",
            "告诉 Grace开会了", "跟 Claire说我晚点到", "告诉 Chris我到了", "跟 Carson说一声谢谢", "问 Kim来不来", "告诉 Cody材料好了",
            "让 Claudia给我打电话", "跟 Clyde说我到了", "Ask deep questions about this", "Tell Claudia to call me",
            "Tell Clyde to call me", "Ask the cloud team to call", "Tell Grace to come", "clock in", "Tell Bob to continue",
            "Ask Jimmy and I'll pay", "Tell Jimmy and Ann to come", "Say hello to everyone" })
            Assert.True(Relay.Match(t, false, _ => true) == null, t);
    }

    [Fact]
    public void SimilarNamesStaySeparateAndSpokenNameOverridesTheModelsChoice()
    {
        foreach (var t in new[] { "打开 grockbop", "打开 grockbut", "打开 grockbo", "打开 Grok Bot", "打开grok bot",
            "打开格罗克波特", "打开古罗克 bot", "打开 grok but", "打开 growbot" })
            Assert.Equal("打开GrokBot", Relay.Tidy(t).Replace(" ", ""));
        foreach (var t in new[] { "打开 gropbild", "打开古罗克 bild", "打开 Grok build", "打开格罗克比尔德", "打开 grockbuilt", "打开 grok bill" })
            Assert.Equal("打开GrokBuild", Relay.Tidy(t).Replace(" ", ""));
        foreach (var t in new[] { "打开微信", "打开 Google", "用 Grok 查一下", "格罗宁根在哪", "买两根胡萝卜", "ask Grok but not now",
            "打开 GitHub", "跟 Bob 说 grab a boat", "把 group bought 翻译一下" })
            Assert.Equal(t, Relay.Tidy(t));
        string[] apps = ["Grok Bot", "Grok Build", "Google Chrome", "Google Drive", "WeChat"];
        Assert.Equal("Grok Bot", Relay.Meant("Grok Build", "不是 Grok Build，是 Grok Bot", apps));
        Assert.Equal("Grok Bot", Relay.Meant("Grok Build", "别打开 Grok Build，打开 Grok Bot", apps));
        Assert.Equal("Google Chrome", Relay.Meant("Google Drive", "open Google Chrome", apps));
        Assert.Equal("Grok Build", Relay.Meant("Grok Build", "打开 Grok Bot 和 Grok Build", apps));
        Assert.Equal("WeChat", Relay.Meant("WeChat", "打开 Grok Bot", apps));
    }
}
