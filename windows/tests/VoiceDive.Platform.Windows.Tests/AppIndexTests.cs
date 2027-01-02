using VoiceDive.Core;
using VoiceDive.Platform.Windows;

namespace VoiceDive.Platform.Windows.Tests;

public sealed class AppIndexTests
{
    private static readonly IndexedApp[] Examples =
    [
        new("app-a", "Sample App", ["Example", "样例", "alpha"], "Fixture"),
        new("app-b", "Sample App Beta", ["Example Beta", "测试", "alpha"], "Fixture")
    ];

    [Theory]
    [InlineData("app-a", "app-a")]
    [InlineData("example beta", "app-b")]
    [InlineData("sAMpLe_app", "app-a")]
    [InlineData("样例", "app-a")]
    [InlineData("Sample App B", "app-b")]
    [InlineData("alpha", null)]
    [InlineData("sample", null)]
    [InlineData("", null)]
    [InlineData("sample.exe --flag", null)]
    [InlineData("https://example.org", null)]
    public void StableIdentityAndNonAmbiguousAliases(string query, string? id) =>
        Assert.Equal(id, AppIndex.Match(Examples, query)?.Id);

    [Theory]
    [InlineData("CredentialUIBroker")]
    [InlineData("consent.exe")]
    [InlineData("KeePassXC")]
    [InlineData("Bitwarden")]
    public void ProtectedProcessesAreHardFailures(string process)
    {
        var denied = Gate.Check(DiveAction.Type("sample"), process, userSaidIt: true,
            targetIntegrity: 0x2000, currentIntegrity: 0x2000);
        Assert.Equal(GateResult.Deny, denied.Result);
    }

    [Fact]
    public void MissingOrElevatedTargetIntegrityBlocksDispatch()
    {
        Assert.Equal(GateResult.Deny, Gate.Check(DiveAction.Click(new("按钮", "OK", default)), "fixture",
            targetIntegrity: 0x3000, currentIntegrity: 0x2000).Result);
        Assert.Equal(GateResult.Deny, Gate.Check(DiveAction.Type("sample"), "fixture",
            targetIntegrity: null, currentIntegrity: 0x2000).Result);
    }
}
