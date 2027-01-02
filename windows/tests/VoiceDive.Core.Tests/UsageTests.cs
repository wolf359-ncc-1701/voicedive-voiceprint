using System.Text.Json;

namespace VoiceDive.Core.Tests;

public class UsageTests
{
    [Fact]
    public void OpenRouterTokenShapesAndAbsentMetadata()
    {
        static Usage Read(string answer)
        {
            using var doc = JsonDocument.Parse(answer);
            return Usage.FromAnswer(doc.RootElement);
        }

        Assert.Equal(new Usage(32, .0000064),
            Read("""{"usage":{"prompt_tokens":27,"completion_tokens":5,"total_tokens":32,"cost":0.0000064}}"""));
        Assert.Equal(new Usage(322, .00002),
            Read("""{"usage":{"input_tokens":310,"output_tokens":12,"cost":0.00002}}"""));
        Assert.Equal(new Usage(32), Read("""{"usage":{"prompt_tokens":27,"completion_tokens":5}}"""));
        Assert.Equal(default, Read("""{"choices":[]}"""));
        Assert.Equal(default, Read("""{"usage":null}"""));
    }

    [Fact]
    public void LocalizedClockAndSummaryIgnoreMachineDecimalSeparator()
    {
        var usage = new Usage(48_210, 1.234, 3792.9, 3);
        Lang.Override = Language.Zh;
        Assert.Equal("01:12 · 3215 token · $0.0004", new Usage(3215, .0004, 72).Text);
        Assert.Equal("00:05", new Usage(Seconds: 5).Text);
        Assert.Equal("1:03:12 · 4.8 万 token · $1.23", usage.Text);
        Assert.Equal("3 次 · 1 小时 3 分 · 4.8 万 token · $1.23", usage.Summary);
        Assert.Equal("还没用过", new Usage().Summary);
        Lang.Override = Language.En;
        Assert.Equal("3 sessions · 1 h 3 min · 48.2K tokens · $1.23", usage.Summary);
        Assert.Equal("1 session · 25 min · 950 tokens · $0.0001", new Usage(950, .0001, 1500, 1).Summary);
        Assert.Equal("2.3M", new Usage(2_300_000).Amount);
        Assert.Equal(Language.Zh, Lang.SystemLanguage("zh-Hans-CN", "en-US"));
        Assert.Equal(Language.En, Lang.SystemLanguage("fr-FR", "zh-Hans"));
        Assert.Equal("en-GB", Language.En.Speech("fr-FR", "en-GB"));
        Assert.Equal("en-US", Language.En.Speech("en"));
        Assert.Equal("zh-CN", Language.Zh.Speech("en-GB"));
    }

    [Fact]
    public void MidnightAndSevenDayBoundariesUseTheSelectedTimeZone()
    {
        var zone = TimeZoneInfo.CreateCustomTimeZone("UTC+08", TimeSpan.FromHours(8), "UTC+08", "UTC+08");
        var ledger = new Ledger();
        var midnight = new DateTimeOffset(2026, 12, 31, 16, 0, 0, TimeSpan.Zero);
        ledger.Add(new(10, Seconds: 30, Sessions: 1), midnight.AddSeconds(-10), zone);
        ledger.Add(new(5, Seconds: 30), midnight.AddSeconds(20), zone);
        ledger.Add(new(100, Seconds: 60, Sessions: 1), midnight.AddDays(-6), zone);
        ledger.Add(new(1000, Seconds: 60, Sessions: 1), midnight.AddDays(-6).AddSeconds(-1), zone);
        ledger.Add(default, midnight.AddDays(-30), zone);
        Assert.Equal(["2026-12-25", "2026-12-26", "2026-12-31", "2027-01-01"], ledger.Days.Keys);
        var now = midnight.AddHours(9);
        Assert.Equal(new Usage(5, Seconds: 30), ledger.Total(1, now, zone));
        Assert.Equal(115, ledger.Total(7, now, zone).Tokens);
        Assert.Equal(new Usage(1115, Seconds: 180, Sessions: 3), ledger.Total());
    }

    [Fact]
    public void LedgerStoresOnlyNumbersAndPreservesCorruptedFiles()
    {
        var dir = Directory.CreateTempSubdirectory("VoiceDive-");
        var file = Path.Combine(dir.FullName, "usage.json");
        try
        {
            var ledger = new Ledger(file);
            Assert.Empty(ledger.Days);
            ledger.Add(new(7, .5, 1.5, 1));
            ledger.Write(file);
            Assert.Equal(ledger.Total(), new Ledger(file).Total());
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            var day = Assert.Single(doc.RootElement.EnumerateObject());
            Assert.All(day.Value.EnumerateObject(), pair => Assert.Equal(JsonValueKind.Number, pair.Value.ValueKind));
            File.WriteAllText(file, """{"2026-12-31":{"tokens":3,"later":true}}""");
            Assert.Equal(new Usage(3), new Ledger(file).Total());
            File.WriteAllText(file, "{ not json");
            Assert.Empty(new Ledger(file).Days);
            var aside = Assert.Single(dir.GetFiles());
            Assert.StartsWith("usage.damaged-", aside.Name);
            Assert.Equal("{ not json", File.ReadAllText(aside.FullName));
        }
        finally { dir.Delete(recursive: true); }
    }
}

public class RedPacketTests
{
    private static ScreenItem At(string name, int y, int x = 400) => new("文字", name, new(x, y, 80, 16), ItemSource.Text);

    [Fact]
    public void OnlyAnExplicitRequestIsRecognized()
    {
        foreach (var s in new[] { "抢红包", "快抢红包！", "帮我抢一下红包", "打开红包", "领一下红包", "把红包领了", "拆开这个红包",
            "抢群里的红包", "Open the red envelope" }) Assert.True(RedPacket.IsAsked(s), s);
        foreach (var s in new[] { "发红包", "给张伟发个红包", "红包是谁发的", "打开微信", "有人发红包就告诉我", "不要抢红包",
            "Do not open the red envelope" }) Assert.False(RedPacket.IsAsked(s), s);
    }

    [Fact]
    public void VisibleCardsUsePositionAndStateRatherThanPartialText()
    {
        ScreenItem[] opened = [At("恭喜发财，大吉大利", 300), At("已领取", 320), At("微信红包", 344)];
        Assert.Equal(140, RedPacket.Newest([At("微信红包", 140), .. opened])?.Frame.MinY);
        Assert.Null(RedPacket.Newest(opened));
        Assert.Equal(500, RedPacket.Newest([At("微信红包", 140), At("微信红包", 500)])?.Frame.MinY);
        Assert.Null(RedPacket.Newest([At("微信红包封面上线了", 100)]));
        Assert.Equal(90, RedPacket.Chat([At("[微信红包]恭喜发财", 200), At("张伟：[微信红包]恭喜发财", 90)])?.Frame.MinY);
        Assert.Equal("8.88", RedPacket.Amount([At("恭喜发财，大吉大利", 1), At("8.88元", 2)]));
        Assert.Null(RedPacket.Amount([At("12:30", 1), At("3个红包共10.00元", 2)]));
        Assert.Equal("開", RedPacket.Button([At("张伟的红包", 1), At("開", 2)])?.Name);
        Assert.Equal("手慢了，红包派完了", RedPacket.Refusal([At("手慢了，红包派完了", 1)]));
    }
}
