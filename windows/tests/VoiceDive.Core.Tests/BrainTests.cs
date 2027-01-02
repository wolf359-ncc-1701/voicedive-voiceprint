using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using VoiceDive.Core;

namespace VoiceDive.Core.Tests;

/// <summary>No test in this suite has a transport capable of leaving the process.</summary>
public class BrainTests
{
    private const string TestKey = "unit-test-only";
    private const string Good =
        """{"answers":{"next":{"choice":"c1","confidence":0.94},"single":{"noul":1}},"usage":{"input_tokens":10,"output_tokens":2,"cost":0.1}}""";
    private static readonly DecisionRequest Request = new("open notes", new(), [DiveAction.OpenApp("Notes")]);
    private static readonly BrainTimings Short = new()
    {
        WarmTimeout = TimeSpan.FromSeconds(1), HedgeDelay = TimeSpan.FromMilliseconds(80),
        DecisionTimeout = TimeSpan.FromSeconds(2), KeepAlive = TimeSpan.FromMilliseconds(20),
        StreamTimeout = TimeSpan.FromSeconds(2)
    };

    private delegate Task<HttpResponseMessage> Reply(HttpRequestMessage request, CancellationToken ct);

    private sealed class Handler(Reply reply) : HttpMessageHandler
    {
        public ConcurrentQueue<string> Calls { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Uri uri = request.RequestUri!;
            Assert.Equal("https", uri.Scheme);
            Assert.Equal("openrouter.ai", uri.Host);
            Assert.StartsWith("/api/v1/", uri.AbsolutePath);
            Calls.Enqueue(uri.AbsolutePath);
            return reply(request, ct);
        }
    }

    private static Task<HttpResponseMessage> Response(int status = 200, string body = "{}") =>
        Task.FromResult(new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });

    private static Task<HttpResponseMessage> Unavailable(HttpRequestMessage request, CancellationToken ct) => Response(503);
    private static Task<HttpResponseMessage> Offline(HttpRequestMessage request, CancellationToken ct) =>
        Task.FromException<HttpResponseMessage>(new HttpRequestException("private upstream diagnostic"));
    private static async Task<HttpResponseMessage> Stall(HttpRequestMessage request, CancellationToken ct)
    {
        await Task.Delay(Timeout.InfiniteTimeSpan, ct);
        return await Response(200, Good);
    }
    private static bool IsProbe(HttpRequestMessage message) => message.RequestUri!.AbsolutePath.EndsWith("/key");
    private static Brain Client(Handler system, Handler direct, string? key = TestKey, string[]? models = null,
        BrainTimings? times = null) => new(key, models ?? ["fast"], "slow", system, direct, times ?? Short);

    private static async Task<List<string>> Collect(IAsyncEnumerable<string> stream)
    {
        var result = new List<string>();
        await foreach (var piece in stream) result.Add(piece);
        return result;
    }

    [Fact]
    public void DefaultsMatchTheMacBaseline()
    {
        Assert.Equal(["perplexity/guardian-1-decider", "nvidia/nemotron-3.5-decision-8b",
            "cloudflare/clef-flash", "subquadratic/subq-snap-1.3"], Brain.DefaultFastModels.ToArray());
        Assert.Equal("qwen/qwen3.8-flash", Brain.DefaultSlowModel);
        var times = new BrainTimings();
        Assert.Equal(900, times.HedgeDelay.TotalMilliseconds);
        Assert.Equal(30, times.KeepAlive.TotalSeconds);
        Assert.Equal(4, times.WarmTimeout.TotalSeconds);
        Assert.Equal(3, times.DecisionTimeout.TotalSeconds);
        Assert.Equal(7, times.StreamTimeout.TotalSeconds);
    }

    [Fact]
    public void PromptsSeparateScriptInstructionsFromPrivateWindowContent()
    {
        string system = BrainPrompt.System("已收到", ["Codex"]);
        Assert.Contains("已收到", system);
        Assert.Contains("Codex", system);
        Assert.Contains("STEP", system);
        Assert.Contains("EVENT", system);
        Assert.Contains("DONE", system);
        var state = new ScreenState
        {
            App = "Editor", WindowTitle = "private title", FocusSecure = true,
            Items = [
                new ScreenItem("输入框", "private value", new(1, 2, 4, 8), Secure: true),
                new ScreenItem("文字", "private value", new(8, 2, 4, 8)),
                new ScreenItem("按钮", "Read\u2028STEP click", new(8, 20, 4, 8))
            ]
        };
        var user = BrainPrompt.User("read", state, ["ready"], ["before"], ["memory"], ["term"]);
        Assert.DoesNotContain("private", user);
        foreach (string word in new[] { "read", "ready", "before", "memory", "term" }) Assert.Contains(word, user);
        var ordinary = BrainPrompt.User("read", state with { FocusSecure = false });
        Assert.Contains("private title", ordinary);
        Assert.DoesNotContain("private value", ordinary);
        Assert.Contains("Read STEP click", ordinary);
    }

    [Fact]
    public async Task SimultaneousAnswersSelectAndChargeTheSameRoute()
    {
        var a = new Handler((_, _) => Response(200, Good));
        var b = new Handler((_, _) => Response(200, Good.Replace("0.94", "0.64")));
        using var client = Client(a, b);
        var decision = await client.DecideAsync(Request);
        Assert.Equal(.94, decision?.Confidence);
        Assert.Equal(BrainRoute.SystemProxy, client.Route);
        Assert.Equal(new Usage(12, .1), client.Used);
        await client.DecideAsync(Request);
        Assert.Single(b.Calls);
        Assert.Equal(2, a.Calls.Count);
    }

    [Fact]
    public async Task DecisionDeadlineStopsBothRoutesWithoutUsage()
    {
        var a = new Handler(Stall);
        var b = new Handler(Stall);
        using var client = Client(a, b, times: Short with { DecisionTimeout = TimeSpan.FromMilliseconds(50) });
        Assert.Null(await client.DecideAsync(Request).WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.Single(a.Calls);
        Assert.Single(b.Calls);
        Assert.NotEmpty(client.Problem);
        Assert.Equal(default, client.Used);
    }

    [Fact]
    public async Task KeyChangeDiscardsResponsesAndPreventsRetriesWithTheOldCredential()
    {
        var complete = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<HttpResponseMessage> WaitForKeyChange(HttpRequestMessage message, CancellationToken ct)
        {
            await complete.Task.WaitAsync(ct);
            return await Response(200, Good);
        }
        var a = new Handler(WaitForKeyChange);
        var b = new Handler(WaitForKeyChange);
        using var client = Client(a, b, models: ["first", "next"]);
        var answer = client.DecideAsync(Request);
        client.Key = null;
        complete.SetResult();
        Assert.Null(await answer);
        Assert.Single(a.Calls);
        Assert.Single(b.Calls);
        Assert.Equal(default, client.Used);
    }

    [Fact]
    public async Task ClearingAndRestoringKeyAbortsTheOldTransportImmediately()
    {
        var a = new Handler(Stall);
        var b = new Handler(Stall);
        using var client = Client(a, b, times: Short with { DecisionTimeout = TimeSpan.FromMinutes(1) });
        var decision = client.DecideAsync(Request);
        client.Key = null;
        client.Key = TestKey;
        Assert.Null(await decision.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.Empty(client.Problem);
        Assert.Equal(default, client.Used);
        Assert.Single(a.Calls);
        Assert.Single(b.Calls);
    }

    [Fact]
    public async Task RotatingKeyDuringOutputAbortsThePartialScriptAndDropsBufferedUsage()
    {
        var a = new Handler((_, _) => Response(200, """
            data: {"choices":[{"delta":{"content":"TYPE par"}}]}
            data: {"choices":[{"delta":{"content":"tial"}}],"usage":{"total_tokens":42}}
            data: [DONE]
            """));
        var b = new Handler(Offline);
        using var client = Client(a, b);
        await using var pieces = client.StreamAsync("s", "u").GetAsyncEnumerator();
        Assert.True(await pieces.MoveNextAsync());
        client.Key = null;
        client.Key = TestKey;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await pieces.MoveNextAsync());
        Assert.Equal(default, client.Used);
        Assert.Empty(b.Calls);
    }

    [Fact]
    public async Task StreamDeadlinePermitsFallbackBeforeTheFirstToken()
    {
        var a = new Handler(Stall);
        var b = new Handler((_, _) => Response(200, """data: {"choices":[{"delta":{"content":"ok"}}]}"""));
        using var client = Client(a, b, times: Short with { StreamTimeout = TimeSpan.FromMilliseconds(50) });
        Assert.Equal("ok", Assert.Single(await Collect(client.StreamAsync("s", "u")).WaitAsync(TimeSpan.FromSeconds(3))));
        Assert.Single(a.Calls);
        Assert.Single(b.Calls);
    }

    [Fact]
    public async Task MissingKeyProducesNoNetworkTrafficOrPlaintextOutput()
    {
        var a = new Handler(Offline);
        var b = new Handler(Offline);
        using var client = Client(a, b, key: null);
        await client.WarmAsync();
        Assert.Null(await client.DecideAsync(Request));
        Assert.False(client.HasKey);
        await Assert.ThrowsAsync<BrainException>(() => Collect(client.StreamAsync("s", "u")));
        Assert.Empty(a.Calls);
        Assert.Empty(b.Calls);
        client.Key = TestKey;
        Assert.True(client.HasKey);
        Assert.DoesNotContain(TestKey, JsonSerializer.Serialize(client));
        client.Key = "bad\r\nfragment";
        Assert.False(client.HasKey);
    }

    [Theory]
    [InlineData(200, true)]
    [InlineData(401, false)]
    [InlineData(403, false)]
    [InlineData(503, null)]
    public async Task KeyValidationUsesFirstReachableRouteWithoutReplacingStoredKey(int code, bool? expected)
    {
        var a = new Handler(Unavailable);
        var b = new Handler((r, _) =>
        {
            Assert.Equal(HttpMethod.Get, r.Method);
            Assert.Equal("Bearer", r.Headers.Authorization?.Scheme);
            Assert.Equal("candidate", r.Headers.Authorization?.Parameter);
            return Response(code);
        });
        using var client = Client(a, b);
        Assert.Equal(expected, await client.AcceptsAsync("candidate"));
        Assert.Equal(TestKey, client.Key);
        Assert.Single(a.Calls);
        Assert.Single(b.Calls);
    }

    [Fact]
    public async Task SingleUseAuthorizationCodeIsNeverHedged()
    {
        var a = new Handler(Unavailable);
        var b = new Handler(async (r, ct) =>
        {
            if (IsProbe(r)) return await Response(401);
            Assert.Null(r.Headers.Authorization);
            Assert.EndsWith("/auth/keys", r.RequestUri!.AbsolutePath);
            using var body = JsonDocument.Parse(await r.Content!.ReadAsByteArrayAsync(ct));
            Assert.Equal("S256", body.RootElement.GetProperty("code_challenge_method").GetString());
            Assert.Equal("test-verifier", body.RootElement.GetProperty("code_verifier").GetString());
            return await Response(200, """{"key":"test-output"}""");
        });
        using var client = Client(a, b);
        Assert.Equal("test-output", await client.RedeemAsync("single-use", "test-verifier"));
        Assert.Single(a.Calls.Concat(b.Calls), p => p.EndsWith("/auth/keys"));
        Assert.Equal(TestKey, client.Key);
    }

    [Fact]
    public async Task ColdStartRacesAnUnresponsiveRouteAndCountsOnlyTheWinner()
    {
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var a = new Handler(async (_, ct) =>
        {
            try { await Task.Delay(Timeout.Infinite, ct); }
            finally { cancelled.TrySetResult(); }
            return await Response(200, Good);
        });
        var b = new Handler((r, _) => Response(200, Good));
        using var client = Client(a, b);
        var usage = new List<Usage>();
        client.OnUse += usage.Add;
        var decision = await client.DecideAsync(Request);
        Assert.Equal(DecisionChoice.Act, decision?.Choice);
        Assert.Equal(DiveAction.OpenApp("Notes"), decision?.Action);
        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(BrainRoute.Direct, client.Route);
        Assert.Equal(new Usage(12, .1), Assert.Single(usage));
        Assert.Equal(usage[0], client.Used);
        Assert.Single(a.Calls);
        Assert.Single(b.Calls);
        await client.DecideAsync(Request);
        Assert.Single(a.Calls);
        Assert.Equal(2, b.Calls.Count);
        Assert.Equal(new Usage(24, .2), client.Used);
    }

    [Fact]
    public async Task WarmRunsThreeProbesAndReusesThePreferredRouteForDecisions()
    {
        var a = new Handler(async (r, ct) =>
        {
            Assert.Equal(TestKey, r.Headers.Authorization?.Parameter);
            if (IsProbe(r)) return await Response();
            Assert.Equal(HttpMethod.Post, r.Method);
            Assert.Equal("application/json", r.Content!.Headers.ContentType?.MediaType);
            using var body = JsonDocument.Parse(await r.Content.ReadAsByteArrayAsync(ct));
            Assert.Equal("fast", body.RootElement.GetProperty("model").GetString());
            Assert.True(body.RootElement.GetProperty("questions").TryGetProperty("next", out _));
            return await Response(200, Good);
        });
        var b = new Handler(Unavailable);
        using var client = Client(a, b);
        await client.WarmAsync();
        Assert.Equal(3, a.Calls.Count);
        Assert.Equal(BrainRoute.SystemProxy, client.Route);
        Assert.Equal(.94, (await client.DecideAsync(Request))?.Confidence);
        Assert.Equal(4, a.Calls.Count);
        Assert.Single(b.Calls);
    }

    [Fact]
    public async Task BothWorkingRoutesAreMeasuredAndKeepAliveUsesOnlyTheFasterOne()
    {
        var keepAlive = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int directCalls = 0;
        var a = new Handler(async (_, ct) =>
        {
            await Task.Delay(30, ct);
            return await Response();
        });
        var b = new Handler((_, _) =>
        {
            if (Interlocked.Increment(ref directCalls) == 4) keepAlive.TrySetResult();
            return Response();
        });
        using var client = Client(a, b);
        await client.WarmAsync();
        Assert.Equal(3, a.Calls.Count);
        Assert.Equal(3, b.Calls.Count);
        Assert.Equal(BrainRoute.Direct, client.Route);
        using var cancel = new CancellationTokenSource();
        var task = client.KeepWarmAsync(cancel.Token);
        await keepAlive.Task.WaitAsync(TimeSpan.FromSeconds(2));
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        Assert.Equal(3, a.Calls.Count);
        Assert.True(b.Calls.Count >= 4);
    }

    [Fact]
    public async Task SlowPreferredRouteHedgesOnlyAfterTheTimerAndCancelsItsLoser()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var a = new Handler(async (r, ct) =>
        {
            if (IsProbe(r)) return await Response();
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return await Response();
        });
        var b = new Handler((r, _) => IsProbe(r) ? Response(503) : Response(200, Good));
        using var client = Client(a, b, times: Short with { HedgeDelay = TimeSpan.FromMilliseconds(180) });
        await client.WarmAsync();
        var resolving = client.DecideAsync(Request);
        await started.Task;
        Assert.DoesNotContain(b.Calls, p => p.EndsWith("/decisions"));
        Assert.NotNull(await resolving.WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.Equal(BrainRoute.Direct, client.Route);
        Assert.Single(b.Calls, p => p.EndsWith("/decisions"));
    }

    [Theory]
    [InlineData(400)]
    [InlineData(403)]
    [InlineData(404)]
    [InlineData(422)]
    public async Task PerModelRefusalsAreRememberedButResetWithANewKey(int refusal)
    {
        var models = new ConcurrentQueue<string>();
        async Task<HttpResponseMessage> Route(HttpRequestMessage message, CancellationToken ct)
        {
            using var doc = JsonDocument.Parse(await message.Content!.ReadAsByteArrayAsync(ct));
            string model = doc.RootElement.GetProperty("model").GetString()!;
            models.Enqueue(model);
            return model == "bad" ? await Response(refusal) : await Response(200, Good);
        }
        using var client = Client(new Handler(Route), new Handler(Route), models: ["bad", "working"]);
        Assert.NotNull(await client.DecideAsync(Request));
        Assert.Contains("bad", models);
        Assert.Contains("working", models);
        models.Clear();
        Assert.NotNull(await client.DecideAsync(Request));
        Assert.Equal("working", Assert.Single(models));
        client.Key = "rotated-test";
        Assert.NotNull(await client.DecideAsync(Request));
        Assert.Contains("bad", models);
    }

    [Fact]
    public async Task AllRefusedModelsCanBeRetriedAndFailureDoesNotEchoTheServerBody()
    {
        bool recovered = false;
        Task<HttpResponseMessage> Serve(HttpRequestMessage _, CancellationToken ct) =>
            recovered ? Response(200, Good) : Response(403, "private upstream diagnostic");
        using var client = Client(new Handler(Serve), new Handler(Serve));
        Assert.Null(await client.DecideAsync(Request));
        Assert.NotEmpty(client.Problem);
        Assert.DoesNotContain("private", client.Problem);
        Assert.DoesNotContain(TestKey, client.Problem);
        recovered = true;
        Assert.NotNull(await client.DecideAsync(Request));
        Assert.Empty(client.Problem);
    }

    [Fact]
    public async Task MalformedResponseAndTransportBreakBothPermitAlternateRoute()
    {
        var preferred = new Handler((r, _) => IsProbe(r) ? Response() : Response(200, "{malformed"));
        var fallback = new Handler((r, _) => IsProbe(r) ? Response(502) : Response(200, Good));
        using var client = Client(preferred, fallback);
        await client.WarmAsync();
        Assert.NotNull(await client.DecideAsync(Request));
        Assert.Equal(BrainRoute.Direct, client.Route);
        using var second = Client(new Handler(Offline), new Handler(Offline));
        Assert.Null(await second.DecideAsync(Request));
        Assert.DoesNotContain("private", second.Problem);
    }

    [Fact]
    public async Task CancellingDecisionCannotStartMoreModelsOrPublishAnAnswer()
    {
        var block = new Handler(async (_, ct) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return await Response(200, Good);
        });
        var alternate = new Handler(async (_, ct) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return await Response(200, Good);
        });
        using var client = Client(block, alternate, models: ["primary", "second"]);
        using var cancel = new CancellationTokenSource();
        var task = client.DecideAsync(Request, cancel.Token);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        Assert.Single(block.Calls);
        Assert.Single(alternate.Calls);
        Assert.Equal(default, client.Used);
    }

    [Fact]
    public async Task StreamHandlesTextUsageCommentsAndMultimodalContent()
    {
        var a = new Handler(async (r, ct) =>
        {
            Assert.EndsWith("/chat/completions", r.RequestUri!.AbsolutePath);
            using var data = JsonDocument.Parse(await r.Content!.ReadAsByteArrayAsync(ct));
            var root = data.RootElement;
            Assert.Equal("slow", root.GetProperty("model").GetString());
            Assert.Equal(83, root.GetProperty("max_tokens").GetInt32());
            Assert.Equal(.2, root.GetProperty("temperature").GetDouble());
            Assert.True(root.GetProperty("stream").GetBoolean());
            Assert.True(root.GetProperty("usage").GetProperty("include").GetBoolean());
            Assert.False(root.GetProperty("reasoning").GetProperty("enabled").GetBoolean());
            var messages = root.GetProperty("messages");
            Assert.Equal("instructions", messages[0].GetProperty("content").GetString());
            var content = messages[1].GetProperty("content");
            Assert.Equal("request", content[0].GetProperty("text").GetString());
            Assert.Equal("data:image/jpeg;base64,AQID", content[1].GetProperty("image_url").GetProperty("url").GetString());
            return await Response(200, """
                : heartbeat
                data: {bad}
                data: {"choices":[{"delta":{"content":"SAY 你"}}]}
                data:{"choices":[{"delta":{"content":"好\nDONE"}}]}
                data: {"choices":[],"usage":{"total_tokens":42,"cost":0.012}}
                data: [DONE]
                data: {"choices":[{"delta":{"content":"ignored"}}]}
                """);
        });
        var b = new Handler(Offline);
        using var client = Client(a, b);
        var events = new List<Usage>();
        client.OnUse += events.Add;
        var pieces = await Collect(client.StreamAsync("instructions", "request", [1, 2, 3], 83));
        Assert.Equal(["SAY 你", "好\nDONE"], pieces.ToArray());
        Assert.Equal(new Usage(42, .012), Assert.Single(events));
        Assert.Equal(events[0], client.Used);
        Assert.Empty(b.Calls);
    }

    [Fact]
    public async Task StreamRetriesOnlyBeforeTheFirstToken()
    {
        var fallback = new Handler(async (r, ct) =>
        {
            using var json = JsonDocument.Parse(await r.Content!.ReadAsByteArrayAsync(ct));
            Assert.Equal("text", json.RootElement.GetProperty("messages")[1].GetProperty("content").GetString());
            return await Response(200, "data: {\"choices\":[{\"delta\":{\"content\":\"ok\"}}]}\n\n");
        });
        using var client = Client(new Handler(Offline), fallback);
        Assert.Equal("ok", Assert.Single(await Collect(client.StreamAsync("s", "text"))));
        Assert.Single(fallback.Calls);
    }

    [Fact]
    public async Task StreamFailureAfterOutputCannotRepeatInstructions()
    {
        var a = new Handler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new BrokenStream("data: {\"choices\":[{\"delta\":{\"content\":\"STEP click\"}}]}\n"))
        }));
        var b = new Handler(Offline);
        using var client = Client(a, b);
        await using var reader = client.StreamAsync("s", "text").GetAsyncEnumerator();
        Assert.True(await reader.MoveNextAsync());
        Assert.Equal("STEP click", reader.Current);
        var error = await Assert.ThrowsAsync<BrainException>(async () => await reader.MoveNextAsync());
        Assert.DoesNotContain("private", error.Message);
        Assert.Empty(b.Calls);
    }

    [Theory]
    [InlineData("""{"error":{"message":"private provider failure"}}""")]
    [InlineData("""{"choices":[{"error":{"message":"private provider failure"}}]}""")]
    [InlineData("""{"choices":[{"delta":{"refusal":"private provider refusal"}}]}""")]
    [InlineData("""{"choices":[{"finish_reason":"length"}]}""")]
    [InlineData("""{"choices":[{"finish_reason":"content_filter"}]}""")]
    [InlineData("""{"choices":[{"finish_reason":"error"}]}""")]
    public async Task StreamDoesNotFinishATruncatedOrRefusedScript(string errorFrame)
    {
        var a = new Handler((_, _) => Response(200, "data: " + errorFrame + "\r\ndata: [DONE]\r\n"));
        var b = new Handler(Offline);
        using var client = Client(a, b);
        var error = await Assert.ThrowsAsync<BrainException>(() => Collect(client.StreamAsync("s", "u")));
        Assert.DoesNotContain("private", error.Message);
        Assert.Empty(b.Calls);
    }

    [Fact]
    public async Task StreamBoundsUnterminatedLinesWhileReading()
    {
        var a = new Handler((_, _) => Response(200, "data: " + new string('x', 1_048_576)));
        var b = new Handler(Offline);
        using var client = Client(a, b);
        await Assert.ThrowsAsync<BrainException>(() => Collect(client.StreamAsync("s", "u")));
        Assert.Empty(b.Calls);
    }

    [Fact]
    public async Task FragmentedUtf8AndCrLfSurviveNetworkBoundaries()
    {
        var a = new Handler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new FragmentedStream(
                ": keepalive\r\ndata: {\"choices\":[{\"delta\":{\"content\":\"语音\"}}]}\r\ndata:[DONE]"))
        }));
        using var client = Client(a, new Handler(Offline));
        Assert.Equal("语音", Assert.Single(await Collect(client.StreamAsync("s", "u"))));
    }

    [Theory]
    [InlineData(401)]
    [InlineData(402)]
    [InlineData(500)]
    public async Task HttpFailuresAreSanitizedAndNeverRetriedOnASecondRoute(int status)
    {
        var a = new Handler((_, _) => Response(status, "private upstream diagnostic"));
        var b = new Handler(Offline);
        using var client = Client(a, b);
        var error = await Assert.ThrowsAsync<BrainException>(() => Collect(client.StreamAsync("s", "u")));
        Assert.Equal(status, error.StatusCode);
        Assert.DoesNotContain("private", error.Message);
        Assert.Empty(b.Calls);
    }

    [Fact]
    public async Task CallerCanStopAnInFlightStreamBeforeHeaders()
    {
        var a = new Handler(async (_, ct) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return await Response();
        });
        var b = new Handler(Offline);
        using var client = Client(a, b);
        using var cancel = new CancellationTokenSource();
        var task = Collect(client.StreamAsync("s", "u", ct: cancel.Token));
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        Assert.Empty(b.Calls);
    }

    private sealed class FragmentedStream(string data) : MemoryStream(Encoding.UTF8.GetBytes(data))
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) =>
            base.ReadAsync(buffer[..1], ct);
    }

    private sealed class BrokenStream(string first) : MemoryStream(Encoding.UTF8.GetBytes(first))
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (Position >= Length) throw new IOException("private stream failure");
            return base.ReadAsync(buffer, ct);
        }
    }
}
