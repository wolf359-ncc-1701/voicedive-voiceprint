namespace VoiceDive.Core.Tests;

public class NotebookTests
{
    [Theory]
    [InlineData("打开奥卡", "打开Orca")]
    [InlineData("打开古罗伯", "打开Grok Bot")]
    [InlineData("打开古萝卜。", "打开Grok Bot。")]
    [InlineData("用古罗博搜一下", "用Grok Bot搜一下")]
    [InlineData("切到奥咖看看", "切到Orca看看")]
    [InlineData("帮我熬咖啡", "帮我熬咖啡")]
    [InlineData("买两根胡萝卜", "买两根胡萝卜")]
    [InlineData("打开微信", "打开微信")]
    [InlineData("资深", "ZhiSheng")]
    [InlineData("资深、资深", "ZhiSheng、ZhiSheng")]
    [InlineData("", "")]
    public void OfflinePhoneticsRespectWordBreaksAndTolerateAccent(string heard, string expected)
    {
        Notebook book = new("- 古罗伯 = Grok Bot\n- 奥卡 = Orca\n- 之声 = ZhiSheng\n");
        Assert.Equal(expected, book.Correct(heard));
    }

    [Theory]
    [InlineData("请记住，我语音让你打开欧卡时是 Orca")]
    [InlineData("请记住，我语音让你打开欧卡时，是 Orca。")]
    [InlineData("记住，我说欧卡的时候是 Orca")]
    [InlineData("记住我说打开欧卡，就打开 Orca")]
    [InlineData("请记住我让你打开欧卡，指的是 Orca")]
    [InlineData("以后我说欧卡就是 Orca")]
    [InlineData("记住，打开欧卡是打开 Orca")]
    [InlineData("记住，欧卡是 Orca")]
    [InlineData("记住我语音说的“欧卡”是 Orca")]
    [InlineData("以后欧卡 = Orca")]
    public void LearnsTheWordWithinTheSentence(string request)
    {
        var word = Notebook.Taught(request);
        Assert.Equal(new Notebook.Word("欧卡", "Orca"), word);
        Notebook book = new();
        Assert.True(book.Learn(word!));
        Assert.Equal("打开Orca", book.Correct("打开欧卡"));
    }

    [Fact]
    public void FactsAndInstructionsAreNotWordDefinitions()
    {
        foreach (var request in new[] { "记住我老板是 Tom", "记住我的名字是 Kin", "记住我用的是 Safari", "以后我用 Safari",
            "打开微信，然后打开 Safari", "我说的是 Orca", "记住打开微信之后打开 Safari", "记住明天下午是开会", "这个是 Orca",
            "打开微信", "记住我喜欢用 Safari", "Remember that my meeting is at three", "Open Notepad",
            "When I say go, open the door for me and then tell everyone outside to come in" })
            Assert.Null(Notebook.Taught(request));
        Assert.False(Notebook.IsAsked("打开朋友圈"));
        Assert.True(Notebook.IsAsked("记住我不吃辣"));
        Assert.True(Notebook.IsDirect("把不吃辣那条忘掉"));
        Assert.False(Notebook.IsDirect("在备忘录里记一下明天开会"));
        Assert.False(Notebook.IsDirect("勾上记住密码"));
        Assert.True(Notebook.ClaimsChange("OK, noted."));
        Assert.False(Notebook.ClaimsChange("There is a note"));
    }

    [Fact]
    public void HandwrittenMarkdownAndLineEndingsSurviveUpdatesAndAtomicSave()
    {
        Notebook book = new("# 我的\r\n随手写的一行\r\n## 常用词\r\n- 奥卡 = 奥卡斯\r\n## 记住的事\r\n- 用户喜欢深色模式\r\n");
        Assert.True(book.Learn(new("奥卡", "Orca")));
        Assert.True(book.Remember("用户周五下午不开会"));
        Assert.True(book.Remember("用户周五下午不开会"));
        Assert.Equal(new Notebook.Word("奥卡", "Orca"), Assert.Single(book.Words));
        Assert.Equal(["用户喜欢深色模式", "用户周五下午不开会"], book.Facts);
        Assert.Contains("随手写的一行\r\n", book.Text);
        Assert.DoesNotContain('\n', book.Text.Replace("\r\n", ""));
        Assert.Equal("用户喜欢深色模式", book.Forget("深色模式"));
        Assert.Null(book.Forget("天气"));
        Assert.True(book.Remember("古罗伯=Grok Bot"));
        Assert.Equal(new Notebook.Word("古罗伯", "Grok Bot"), book.NamedToForget("忘掉古罗伯。"));
        Assert.Equal(new Notebook.Word("奥卡", "Orca"), book.NamedToForget("把Orca忘掉"));
        Assert.NotNull(book.Forget("古罗伯 = Grok Bot"));
        Assert.Single(book.Words);

        string file = Path.Combine(Path.GetTempPath(), $"VoiceDive-{Guid.NewGuid():N}.md");
        try
        {
            book.Save(file);
            Assert.True(book.Answer("收到"));
            book.Save(file);
            var loaded = Notebook.Load(file);
            Assert.Equal(book.Text, loaded.Text);
            Assert.Equal(book.Words, loaded.Words);
            Assert.Equal(book.Facts, loaded.Facts);
            Assert.Equal("收到", loaded.Ack);
        }
        finally { File.Delete(file); }
    }

    [Theory]
    [InlineData("用户的开机密码是 123")]
    [InlineData("口令")]
    [InlineData("银行卡号")]
    [InlineData("API_KEY")]
    [InlineData("Token")]
    [InlineData("passcode")]
    [InlineData("secret")]
    [InlineData("验证码")]
    public void SecretLabelsAreRejectedAcrossAllEntryPoints(string label)
    {
        Notebook book = new();
        Assert.False(book.Remember(label));
        Assert.False(book.Learn(new("alias", label)));
        Assert.False(book.Answer(label));
        Assert.Equal(Notebook.Blank, book.Text);
        Notebook handwritten = new($"- {label}\n- alias = {label}\n- 应声：{label}\n- 保留这一条");
        Assert.Equal(["保留这一条"], handwritten.Facts);
        Assert.Empty(handwritten.Words);
        Assert.Null(handwritten.Ack);
    }

    [Fact]
    public void VoiceActivationIsNotAnAcknowledgementAndRulesCanBeReplaced()
    {
        foreach (var phrase in new[] { "语音回复要说话", "你语音回复说话", "回应我要说一声", "应声说一下", "回话的时候说话",
            "收到张伟的消息就回复他“我在路上”", "听到什么就说什么", "把标题改成奴才遵旨", "把好友备注改成小王" })
            Assert.Null(Notebook.AckTaught(phrase));
        foreach (var phrase in new[] { "把好改成奴才遵旨", "语音回复好改成奴才遵旨。", "以后应声说“奴才遵旨”", "别说好，改说奴才遵旨" })
            Assert.Equal("奴才遵旨", Notebook.AckTaught(phrase));
        Assert.Equal("好的老板", Notebook.AckTaught("把遵命改成好的老板", "遵命"));
        Assert.Null(Notebook.AckTaught("把遵命改成好的老板"));
        Notebook book = new("## 记住的事\n- 喜欢深色\n— 收到用户指令后，立即语音回复「奴才遵旨」\n## 说话方式\n- 应声：话\n");
        Assert.Equal("奴才遵旨", book.Ack);
        Assert.Equal(["喜欢深色"], book.Facts);
        Assert.True(book.Answer("嗻"));
        Assert.DoesNotContain("应声：话", book.Text);
        Assert.DoesNotContain("奴才遵旨", book.Text);
        Assert.False(book.Answer("换行\n- 新条目"));
        Assert.False(book.Learn(new("词", "换行\r- 新条目")));
        Assert.Equal("嗻", new Notebook(book.Text).Ack);
        Assert.Equal(["手写的一条", "另一条", "第三条"], new Notebook("— 手写的一条\n–另一条\n• 第三条\n---\n").Facts);
    }

    [Fact]
    public void PauseIsClampedAndReplacesTheOldPreference()
    {
        Assert.Equal(1, Notebook.Patience("别抢话"));
        Assert.Equal(1, Notebook.Patience("Let me finish!"));
        Assert.Equal(-1, Notebook.Patience("反应快一点"));
        Assert.Equal(-1, Notebook.Patience("Respond faster"));
        Assert.Equal(0, Notebook.Patience("打开微信"));
        Notebook book = new("- 停顿：99 秒");
        Assert.Equal(3, book.Pause);
        Assert.True(book.Wait(.1));
        Assert.Equal(.4, book.Pause);
        Assert.True(book.Wait(1.8));
        Assert.False(book.Wait(double.NaN));
        Assert.Equal(1.8, book.Pause);
        Assert.Empty(book.Facts);
        Assert.Contains("停顿：1.8 秒", book.Text);
        Assert.DoesNotContain("0.4", book.Text);
    }

    [Fact]
    public void EnglishAliasesMatchWholeWordsAndKeepTheExistingDocumentLanguage()
    {
        Lang.Override = Language.En;
        foreach (var t in new[] { "When I say rock bot, I mean Grok Bot.", "Remember that rock bot means Grok Bot",
            "Please remember, when I say \"rock bot\" it means Grok Bot", "rock bot = Grok Bot" })
            Assert.Equal(new Notebook.Word("rock bot", "Grok Bot"), Notebook.Taught(t));
        foreach (var t in new[] { "Say yes boss instead of OK", "From now on, say yes boss instead of okay.",
            "Change OK to yes boss", "Change as you wish to yes boss", "Instead of saying OK, say yes boss" })
            Assert.Equal("yes boss", Notebook.AckTaught(t));
        Notebook book = new();
        Assert.True(book.Learn(new("rock", "Grok")));
        Assert.True(book.Remember("The user does not eat meat"));
        Assert.True(book.Answer("Aye aye, captain"));
        Assert.True(book.Wait(1.4));
        Assert.Equal("open Grok, not the rocket", book.Correct("open Rock, not the rocket"));
        Assert.Equal("Aye aye, captain", book.Ack);
        Assert.False(book.Text.IsEastAsian());
        Assert.Equal(new Notebook.Word("rock", "Grok"), book.NamedToForget("Forget rock."));
        Assert.NotNull(book.Forget("eat meat"));
        Assert.Empty(book.Facts);
        var old = new Notebook("# 我的\n## 常用词\n- 奥卡 = Orca\n## 记住的事\n");
        Assert.True(old.Remember("Likes dark mode"));
        Assert.Equal(3, old.Text.Split("##").Length);
    }

    [Fact]
    public void CorrectionsKeepSimilarlyNamedAppsDistinct()
    {
        foreach (var text in new[] { "Grok Bot 不等于 Grok Build", "Grok Bot 不是 Grok Build，别打开错了",
            "记住，Grok Bot 不等于 Grok Build。", "Remember that Grok Bot is not Grok Build." })
        {
            Assert.Equal(("Grok Bot", "Grok Build"), Notebook.Different(text));
            Assert.Null(Notebook.Taught(text));
        }
        Notebook book = new("## 常用词\n- 古罗伯 = Grok Bot\n- Grok Bot = Grok Build\n## 记住的事\n");
        Assert.True(book.KeepApart("Grok Bot", "Grok Build"));
        Assert.Equal(new Notebook.Word("古罗伯", "Grok Bot"), Assert.Single(book.Words));
        Assert.Equal("打开Grok Bot", book.Correct("打开Grok Bot"));
        var once = book.Text;
        Assert.True(book.KeepApart("Grok Build", "Grok Bot"));
        Assert.Equal(once, book.Text);
    }
}
