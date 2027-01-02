using VoiceDive.Platform.Windows;

namespace VoiceDive.Platform.Windows.Tests;

public sealed class HandsTests
{
    [Fact]
    public void UnicodePairsAndSurrogatesSurviveChunking()
    {
        var text = new string('中', 31) + "🐉 + 安全测试";
        var captured = new List<string>();
        Assert.True(NativeInput.Unicode(text, () => true, events =>
        {
            Assert.True(events.Length <= 64);
            for (int i = 0; i < events.Length; i += 2)
            {
                Assert.Equal(4u, events[i].Flags); // KEYEVENTF_UNICODE
                Assert.Equal(6u, events[i + 1].Flags); // KEYEVENTF_UNICODE | KEYEVENTF_KEYUP
                Assert.Equal(events[i].Scan, events[i + 1].Scan);
            }
            var chunk = new string(events.Where((_, index) => index % 2 == 0).Select(e => (char)e.Scan).ToArray());
            Assert.False(char.IsHighSurrogate(chunk[^1]));
            Assert.False(char.IsLowSurrogate(chunk[0]));
            captured.Add(chunk);
            return true;
        }));
        Assert.Equal(2, captured.Count);
        Assert.Equal(text, string.Concat(captured));
    }

    [Fact]
    public void LostFocusOrPartialSendDoesNotReplay()
    {
        int sent = 0;
        Assert.False(NativeInput.Unicode(new string('a', 90), () => sent == 0, _ => { sent++; return true; }));
        Assert.Equal(1, sent);
        Assert.False(NativeInput.Unicode("input", () => true, _ => { sent++; return false; }));
        Assert.Equal(2, sent);
        foreach (var malformed in new[] { "", "bad\0value", "bad\ud800", "\udc00", "line\rbreak", "line\nbreak", "next\tfield" })
            Assert.False(NativeInput.Unicode(malformed, () => true, _ => throw new InvalidOperationException("Unexpected dispatch")));
    }

    [Theory]
    [InlineData("f04", "alt")]
    [InlineData("f+4", "alt")]
    [InlineData("f 4", "alt")]
    [InlineData("r", "q")]
    public void MalformedShortcutsAreRejectedBeforeDispatch(string key, string modifier) =>
        Assert.False(NativeInput.Keys(new VoiceDive.Core.KeyCombo(key, modifier),
            () => throw new InvalidOperationException("Unexpected dispatch")));
}
