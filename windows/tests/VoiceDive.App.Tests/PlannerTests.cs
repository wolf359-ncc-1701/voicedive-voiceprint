using System.Net;
using System.Net.Http;
using System.Text;
using VoiceDive.Core;
using VoiceDive.Platform.Windows;

namespace VoiceDive.App.Tests;

public sealed class PlannerTests
{
    private readonly CommandPlanner planner = new(new AppIndex());
    private static readonly ScreenState Front = new() { App = "Notepad", BundleId = "notepad",
        TargetIntegrity = 8192, CurrentIntegrity = 8192 };
    private Task<Proposal> Local(string goal, ScreenState? state = null, Notebook? book = null) =>
        planner.PlanAsync(goal, book ?? new(), state ?? Front, null, default);

    [Theory]
    [InlineData("新建标签页", "ctrl+t")]
    [InlineData("往下翻一页", "pagedown")]
    [InlineData("复制", "ctrl+c")]
    public async Task LocalCommandsDoNotRequireAKey(string goal, string combo)
    {
        Assert.Equal(combo, (await Local(goal)).Action?.Combo?.ToString());
    }

    [Fact]
    public async Task CorrectionRunsBeforeReflex()
    {
        var book = new Notebook();
        Assert.True(book.Learn(new("心标签", "新建标签页")));
        Assert.Equal("ctrl+t", (await Local("心标签", book: book)).Action?.Combo?.ToString());
    }

    [Fact]
    public async Task NeverGuessAnAmbiguousTarget()
    {
        var item = new ScreenItem("按钮", "下一页", new(0, 0, 32, 20), RuntimeId: "a");
        var other = item with { RuntimeId = "b" };
        Assert.Equal(item, (await Local("点击下一页", Front with { Items = [item] })).Action?.Item);
        Assert.Null((await Local("点击下一页", Front with { Items = [item, other] })).Action);
        Assert.Null((await Local("点击下一页", Front with { Items = [item with { Secure = true }] })).Action);
    }

    [Fact]
    public async Task ProposedMemoryChangeRequiresApprovalAndNoImplicitDiskWrite()
    {
        var book = new Notebook();
        var plan = await Local("记住我用深色主题", book: book);
        Assert.True(plan.Review && plan.MemoryChange);
        Assert.Contains("我用深色主题", book.Facts);
        Assert.False((await Local("记住我的验证码是123456", book: book)).MemoryChange);
        Assert.Single(book.Facts);
    }

    [Fact]
    public async Task RelayOnlyStagesDraftInTheNamedAgent()
    {
        const string prompt = "告诉 Codex，检查单元测试";
        var result = await Local(prompt, Front with { App = "Codex", BundleId = "Codex" });
        Assert.Equal(ActionKind.Type, result.Action?.Kind);
        Assert.Equal("检查单元测试", result.Action?.Text);
        Assert.True(result.Review);
        Assert.Null((await Local(prompt, Front with { App = "Claude", BundleId = "Claude" })).Action);
        Assert.Null((await Local(prompt, Front with { App = "cmd", BundleId = "cmd", WindowTitle = "Codex" })).Action);
    }

    [Fact]
    public void IgnoreCommandsInAnswersAndRejectBatches()
    {
        ScriptLine key = new(ScriptKind.Key, Key: new KeyCombo("return"));
        ScriptLine say = new(ScriptKind.Say, "只有一个选项。");
        var result = planner.Interpret([say, key], "有几个选项？", Front, SurfaceKind.Answer);
        Assert.Null(result.Action);
        Assert.Equal(say.Text, result.Message);
        Assert.Null(planner.Interpret([key, key], "执行", Front, SurfaceKind.Action).Action);
        Assert.Null(planner.Interpret([new(ScriptKind.Url, "file:///C:/private")], "打开", Front, SurfaceKind.Action).Action);
        Assert.Null(planner.Interpret([new(ScriptKind.Remember, "new fact")], "打开", Front, SurfaceKind.Action).Action);
        Assert.True(planner.Interpret([key], "执行", Front, SurfaceKind.Action).Review);
    }

    private sealed class MockRoute : HttpMessageHandler
    {
        public List<string> Bodies { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = await request.Content!.ReadAsStringAsync(ct);
            Bodies.Add(body);
            var stream = "data: {\"choices\":[{\"delta\":{\"content\":\"SAY Read only\\nKEY ctrl+w\\nDONE\"}}]}\n\n" +
                         "data: {\"choices\":[],\"usage\":{\"total_tokens\":26}}\n\ndata: [DONE]\n\n";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(stream, Encoding.UTF8, "text/event-stream") };
        }
    }

    [Fact]
    public async Task MockStreamOmitsPrivateFieldsAndNeverExecutesOnQuestion()
    {
        var route = new MockRoute();
        var other = new MockRoute();
        using var brain = new Brain("fixture", systemHandler: route, directHandler: other);
        var screen = Front with
        {
            Items = [new("输入框", "HiddenValue", new(0, 0, 40, 20), Secure: true),
                     new("文字", "HiddenValue", new(20, 0, 40, 20)), new("按钮", "Visible", new(0, 60, 10, 10))],
            Windows = [new("Other", "Unrelated", 100, default)]
        };
        Task<Proposal> Ask(ScreenState state, string goal = "What is on screen?") =>
            planner.PlanAsync(goal, new(), state, () => brain, default);
        Assert.Null((await Ask(screen with { FocusSecure = true })).Action);
        Assert.Null((await Ask(screen with { TargetIntegrity = 12288 })).Action);
        Assert.Null((await Ask(screen with { CurrentIntegrity = null })).Action);
        Assert.Null((await Ask(screen with { App = "Bitwarden" })).Action);
        Assert.Null((await Ask(screen, "my password is test")).Action);
        Assert.Empty(route.Bodies.Concat(other.Bodies));
        var response = await Ask(screen);
        Assert.Null(response.Action);
        Assert.Equal("Read only", response.Message);
        var body = Assert.Single(route.Bodies.Concat(other.Bodies));
        Assert.DoesNotContain("HiddenValue", body);
        Assert.DoesNotContain("Unrelated", body);
        Assert.Contains("Visible", body);
        Assert.Equal(26, brain.Used.Tokens);
    }

    [Fact]
    public async Task FixedCommandsNeverInitializeTheOnlineClient()
    {
        var proposal = await planner.PlanAsync("新建标签页", new(), Front,
            () => throw new InvalidOperationException("Unexpected online call"), default);
        Assert.Equal("ctrl+t", proposal.Action?.Combo?.ToString());
    }

    [Fact]
    public async Task CancellationPrecedesPlanning()
    {
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            planner.PlanAsync("复制", new(), Front, null, new CancellationToken(true)));
    }

    private sealed class LookAndStreamRoute : HttpMessageHandler
    {
        public List<string> Bodies { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = await request.Content!.ReadAsStringAsync(ct);
            Bodies.Add(body);
            if (request.RequestUri!.AbsolutePath.EndsWith("/decisions", StringComparison.Ordinal))
            {
                const string json = "{\"answers\":{\"next\":{\"choice\":\"look\",\"confidence\":0.92},\"risky\":{\"noul\":0},\"finished\":{\"noul\":1},\"single\":{\"noul\":1}}}";
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
            }
            const string stream = "data: {\"choices\":[{\"delta\":{\"content\":\"SAY Saw the icon\\nDONE\"}}]}\n\ndata: [DONE]\n\n";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(stream, Encoding.UTF8, "text/event-stream") };
        }
    }

    [Fact]
    public async Task VisualFallbackCapturesPictureOnlyWhenNeededAndOnline()
    {
        var route = new LookAndStreamRoute();
        var other = new LookAndStreamRoute();
        using var brain = new Brain("fixture", systemHandler: route, directHandler: other);
        int captures = 0;
        Task<byte[]?> FakeCapture(CancellationToken _) { captures++; return Task.FromResult<byte[]?>([0xFF, 0xD8, 0xFF, 0xD9]); }

        // Protected window never triggers capture.
        var blocked = await planner.PlanAsync("What is on screen?", new(), Front with { FocusSecure = true }, () => brain, default, FakeCapture);
        Assert.Equal(0, captures);
        Assert.Null(blocked.Action);

        // Question with UIA items does not capture pixels.
        var withItems = Front with { Items = [new("按钮", "OK", new(0, 0, 20, 20))] };
        await planner.PlanAsync("What is on screen?", new(), withItems, () => brain, default, FakeCapture);
        Assert.Equal(0, captures);

        // Question with empty UIA items captures JPEG and attaches it to slow brain.
        await planner.PlanAsync("What is on screen?", new(), Front, () => brain, default, FakeCapture);
        Assert.Equal(1, captures);
        Assert.Contains(route.Bodies.Concat(other.Bodies), b => b.Contains("data:image/jpeg;base64,", StringComparison.Ordinal));

        // Fast-brain "look" decision triggers capture for slow brain.
        await planner.PlanAsync("点那个无文字的蓝色图标", new(), withItems, () => brain, default, FakeCapture);
        Assert.Equal(2, captures);
    }
}
