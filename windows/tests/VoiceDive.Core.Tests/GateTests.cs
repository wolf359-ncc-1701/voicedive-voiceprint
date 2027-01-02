namespace VoiceDive.Core.Tests;

public class GateTests
{
    private static DiveAction Button(string name, bool secure = false) =>
        DiveAction.Click(new("按钮", name, default, Secure: secure));

    [Fact]
    public void OnlyRiskyLabelsOrElevatedModelRiskAddConfirmation()
    {
        foreach (var label in new[] { "发送", "删除", "立即购买", "确认付款", "移到废纸篓", "提交订单", "Send",
            "Delete", "Place Order", "Pay now", "放弃所有更改", "视频通话", "Log out", "Discard changes" })
        {
            var action = Button(label);
            Assert.Equal(new GateVerdict(GateResult.Confirm, action.Summary), Gate.Check(action, "app"));
        }
        foreach (var label in new[] { "取消", "设置", "下一页", "Posts", "Information", "搜索", "撤销", "Cancel", "发送文件" })
            Assert.Equal(GateResult.Allow, Gate.Check(Button(label), "app").Result);
        Assert.Equal(GateResult.Confirm, Gate.Check(Button("搜索"), "app", modelRisk: .7).Result);
        Assert.Equal(GateResult.Deny, Gate.Check(Button("搜索"), "app", modelRisk: double.NaN).Result);
    }

    [Theory]
    [InlineData("1Password")]
    [InlineData(@"C:\Apps\BITWARDEN.EXE")]
    [InlineData("KeePassXC")]
    [InlineData("Dashlane")]
    [InlineData("LastPass")]
    [InlineData("Enpass")]
    [InlineData("CredentialUIBroker.exe")]
    [InlineData("Consent")]
    [InlineData("LockApp")]
    public void ProtectedProcessesBlockReadingAndActions(string process)
    {
        Assert.True(Gate.IsHidden(process));
        Assert.Equal(GateResult.Deny, Gate.Check(DiveAction.Scroll(1), process).Result);
        Assert.Equal(GateResult.Deny, Gate.Check(DiveAction.OpenApp(process), "app").Result);
        Assert.Equal(GateResult.Deny, Gate.Direct(Button("发送"), "确认发送", process).Result);
    }

    [Fact]
    public void HardDenialsCannotBeLiftedBySpeechOrModel()
    {
        var type = DiveAction.Type("text");
        Assert.Equal(GateResult.Deny, Gate.Check(Button("field", secure: true), "app").Result);
        Assert.Equal(GateResult.Deny, Gate.Check(type, "app", focusSecure: true, userSaidIt: true).Result);
        Assert.Equal(GateResult.Deny, Gate.Check(DiveAction.Key(new("enter")), "app", userSaidIt: true, focusSecure: true).Result);
        Assert.Equal(GateResult.Deny, Gate.Check(type, "app", windowTitle: "Windows Security").Result);
        Assert.Equal(GateResult.Deny, Gate.Check(DiveAction.FocusWindow(new("app", "Windows Hello", 1, default)), "app").Result);
        Assert.Equal(GateResult.Deny, Gate.Check(type, "app", targetIntegrity: 12288, currentIntegrity: 8192).Result);
        Assert.Equal(GateResult.Deny, Gate.Check(type, "app", targetIntegrity: 8192).Result);
        Assert.Equal(GateResult.Deny, Gate.Check(type, "app", currentIntegrity: 8192).Result);
        Assert.Equal(GateResult.Deny, Gate.Check(type, "app", targetIntegrity: -1, currentIntegrity: 8192).Result);
        Assert.Equal(GateResult.Allow, Gate.Check(type, "app", targetIntegrity: 8192, currentIntegrity: 8192).Result);
        Assert.Equal(GateResult.Deny, Gate.Check(new(ActionKind.Click), "app").Result);
        Assert.Equal(GateResult.Deny, Gate.Check(new(ActionKind.Key), "app").Result);
    }

    [Theory]
    [InlineData("Ctrl+Enter")]
    [InlineData("Alt+S")]
    [InlineData("Ctrl+Shift+D")]
    [InlineData("shift+cmd+d")]
    [InlineData("Alt+F4")]
    [InlineData("Ctrl+W")]
    [InlineData("Delete")]
    [InlineData("Shift+Del")]
    public void ConsequentialWindowsShortcutsNeedConfirmationEvenForSpokenPhrases(string keys)
    {
        var action = DiveAction.Key(KeyCombo.Parse(keys)!);
        Assert.Equal(GateResult.Confirm, Gate.Check(action, "app").Result);
        Assert.Equal(GateResult.Confirm, Gate.Check(action, "app", userSaidIt: true).Result);
    }

    [Fact]
    public void UnknownAndNonCanonicalShortcutsFailClosed()
    {
        foreach (var keys in new[] { "alt+f04", "alt+f-4", "f13", "ctrl+alt+del", "win+r", "unknown", "ctrl+alt" })
            Assert.Equal(GateResult.Deny, Gate.Check(DiveAction.Key(KeyCombo.Parse(keys)!), "app").Result);
        foreach (var keys in new[] { "f1", "f10", "f11", "f12", "win+tab", "ctrl++", "ctrl+7", "alt+left" })
            Assert.Equal(GateResult.Allow, Gate.Check(DiveAction.Key(KeyCombo.Parse(keys)!), "app").Result);
        Assert.Equal(GateResult.Deny, Gate.Check(DiveAction.Type("x\b"), "app").Result);
        Assert.Equal(GateResult.Allow, Gate.Check(DiveAction.Type("one\r\ntwo"), "notepad").Result);
    }

    [Fact]
    public void ConfirmationProtectsChatSubmitTerminalExecutionAndReturnAfterTyping()
    {
        var enter = DiveAction.Key(new("enter"));
        Assert.Equal(GateResult.Allow, Gate.Check(enter, "app").Result);
        Assert.Equal(GateResult.Confirm, Gate.Check(enter, "app", justTyped: true).Result);
        foreach (var chat in new[] { "WeChat.exe", "Weixin", "QQ", "Feishu", "Lark", "DingTalk", "WXWork", "Slack",
            "Telegram", "Discord", "WhatsApp", "ms-teams" })
        {
            Assert.True(Gate.IsChat(chat));
            Assert.Equal(GateResult.Confirm, Gate.Check(DiveAction.Type("one\r\ntwo"), chat).Result);
            Assert.Equal(GateResult.Confirm, Gate.Check(enter, chat, userSaidIt: true).Result);
            Assert.Equal(GateResult.Deny, Gate.Direct(enter, "写一句我晚点到", chat).Result);
        }
        foreach (var shell in new[] { "WindowsTerminal.exe", "cmd", "powershell", "pwsh", "wezterm-gui", "alacritty", "Warp" })
        {
            Assert.True(Gate.IsTerminal(shell));
            Assert.Equal(GateResult.Confirm, Gate.Check(enter, shell).Result);
            Assert.Equal(GateResult.Confirm, Gate.Check(DiveAction.Type("line\n"), shell).Result);
            Assert.Equal(GateResult.Confirm, Gate.Check(DiveAction.Type("line\r"), shell).Result);
        }
    }

    [Theory]
    [InlineData("帮我起草一封邮件，先别发")]
    [InlineData("写一封邮件给张伟，不要发送")]
    [InlineData("帮我给张伟发消息，先别发出去")]
    [InlineData("写好了先不发，我看看")]
    [InlineData("看看张伟刚才发了什么")]
    [InlineData("看看已发送的邮件")]
    [InlineData("别删这个文件")]
    [InlineData("Draft an email to Sam, don't send it")]
    [InlineData("Write a reply without sending")]
    [InlineData("Do not delete that file")]
    [InlineData("Show me this email")]
    [InlineData("Tell me what the post says")]
    [InlineData("Let me see the order")]
    [InlineData("Go to the commit list")]
    [InlineData("可以")]
    [InlineData("继续")]
    public void NegationReadOnlyAndVagueRequestsGrantNoPermission(string request)
    {
        Assert.False(Gate.Asked(request));
        foreach (var label in new[] { "删除", "发送", "确定", "OK" })
            Assert.Equal(GateResult.Deny, Gate.Direct(Button(label), request, "app").Result);
        Assert.Equal(GateResult.Deny, Gate.Direct(DiveAction.Key(new("enter", "ctrl")), request, "app").Result);
    }

    [Theory]
    [InlineData("不要删除，直接发送")]
    [InlineData("不要改标题，直接发送")]
    [InlineData("跟李娜说我到了，发出去")]
    [InlineData("Reply that I'm late and send it")]
    [InlineData("Text Sam I'm on my way")]
    [InlineData("Open Mail and email Sam the notes")]
    [InlineData("Can you call Sam?")]
    [InlineData("Let Sam know I'm late")]
    [InlineData("Please order it")]
    public void ExplicitRequestsAndNewAffirmativeCommandsAreRecognized(string request) =>
        Assert.True(Gate.Asked(request));

    [Fact]
    public void OnlyWebAndSupportedCompositionFormsAreAllowed()
    {
        foreach (var uri in new[] { "https://example.com", "mailto:a@b.example?subject=s",
            "lark://applink.feishu.cn/client/calendar/event/create?startTime=1", new Uri(Page.CalendarFilePath).AbsoluteUri })
            Assert.Equal(GateResult.Allow, Gate.Check(DiveAction.OpenUrl(uri), "app").Result);
        foreach (var uri in new[] { "file:///C:/other.ics", "ssh://host", "javascript:void(0)", "https://user@example.org",
            "lark://applink.feishu.cn/client/chat/open?openId=x", "http://a.example\nother", "not a url" })
            Assert.Equal(GateResult.Deny, Gate.Check(DiveAction.OpenUrl(uri), "app").Result);
    }
}
