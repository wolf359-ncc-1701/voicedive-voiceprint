using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using static VoiceDive.Core.Lang;

namespace VoiceDive.Core;

public enum BrainRoute { SystemProxy, Direct }

public sealed record BrainTimings
{
    public TimeSpan WarmTimeout { get; init; } = TimeSpan.FromSeconds(4);
    public TimeSpan KeepAlive { get; init; } = TimeSpan.FromSeconds(30);
    public TimeSpan KeyTimeout { get; init; } = TimeSpan.FromSeconds(10);
    public TimeSpan DecisionTimeout { get; init; } = TimeSpan.FromSeconds(3);
    public TimeSpan HedgeDelay { get; init; } = TimeSpan.FromMilliseconds(900);
    public TimeSpan StreamTimeout { get; init; } = TimeSpan.FromSeconds(7);
}

public sealed class BrainException(string message, int? statusCode = null) : Exception(message)
{
    public int? StatusCode { get; } = statusCode;
}

/// <summary>OpenRouter transports with independent connection pools. Only parsed proposals leave this class.</summary>
public sealed class Brain : IDisposable
{
    public static IReadOnlyList<string> DefaultFastModels { get; } = Array.AsReadOnly(new[]
    {
        "perplexity/guardian-1-decider", "nvidia/nemotron-3.5-decision-8b",
        "cloudflare/clef-flash", "subquadratic/subq-snap-1.3"
    });
    public const string DefaultSlowModel = "qwen/qwen3.8-flash";
    private static readonly Uri Origin = new("https://openrouter.ai/api/v1/");
    private readonly object _sync = new();
    private readonly CancellationTokenSource _lifetime = new();
    private CancellationTokenSource _credential = new();
    private readonly HttpClient _system, _direct;
    private readonly BrainTimings _times;
    private readonly HashSet<string> _refused = new(StringComparer.Ordinal);
    private readonly string[] _fast;
    private readonly string _slow;
    private string? _key;
    private string _problem = "";
    private bool _warmed, _degraded, _disposed;
    private BrainRoute _route = BrainRoute.SystemProxy;
    private Usage _used = new();

    public event Action<Usage>? OnUse;
    public Usage Used { get { lock (_sync) return _used; } }
    public string Problem { get { lock (_sync) return _problem; } }
    public BrainRoute Route { get { lock (_sync) return _route; } }
    public bool HasKey { get { lock (_sync) return _key != null; } }

    [JsonIgnore]
    public string? Key
    {
        get { lock (_sync) return _key; }
        set
        {
            var key = CleanKey(value);
            CancellationTokenSource previous;
            lock (_sync)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (key == _key) return;
                previous = _credential;
                _credential = new();
                _key = key;
                _refused.Clear();
                _problem = "";
                _warmed = _degraded = false;
            }
            // Cancel outside the lock. Removing and then restoring the same key must
            // never make an old in-flight instruction eligible for execution again.
            previous.Cancel();
            previous.Dispose();
        }
    }

    public Brain(string? key = null, IEnumerable<string>? fastModels = null, string? slowModel = null,
        HttpMessageHandler? systemHandler = null, HttpMessageHandler? directHandler = null,
        BrainTimings? timings = null)
    {
        if ((systemHandler is null) != (directHandler is null))
            throw new ArgumentException("Provide both network handlers or neither.");
        var models = fastModels?.Select(m => m.Trim()).Where(m => m.Length > 0)
            .Distinct(StringComparer.Ordinal).ToArray();
        _fast = models is { Length: > 0 } ? models : DefaultFastModels.ToArray();
        _slow = string.IsNullOrWhiteSpace(slowModel) ? DefaultSlowModel : slowModel.Trim();
        _times = timings ?? new();
        _system = Client(systemHandler, true);
        _direct = Client(directHandler, false);
        _key = CleanKey(key);
    }

    private static HttpClient Client(HttpMessageHandler? handler, bool proxy) => new(
        handler ?? new SocketsHttpHandler
        {
            UseProxy = proxy, UseCookies = false, AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionIdleTimeout = TimeSpan.FromMinutes(2),
            PooledConnectionLifetime = TimeSpan.FromMinutes(30)
        })
    {
        BaseAddress = Origin, Timeout = Timeout.InfiniteTimeSpan, MaxResponseContentBufferSize = 1_048_576
    };

    private static string? CleanKey(string? key)
    {
        key = key?.Trim();
        return string.IsNullOrEmpty(key) || key.Any(c => c <= ' ' || c >= 127) ? null : key;
    }

    private CancellationTokenSource Linked(CancellationToken ct)
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return CancellationTokenSource.CreateLinkedTokenSource(ct, _lifetime.Token);
        }
    }

    private CancellationTokenSource ForCurrentKey(CancellationToken ct, out string? key)
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            key = _key;
            return CancellationTokenSource.CreateLinkedTokenSource(ct, _lifetime.Token, _credential.Token);
        }
    }

    private static CancellationTokenSource Deadline(CancellationToken ct, TimeSpan timeout)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        return cts;
    }

    private static HttpRequestMessage Request(string path, string? key, byte[]? body = null)
    {
        var message = new HttpRequestMessage(body is null ? HttpMethod.Get : HttpMethod.Post, path);
        if (key != null) message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        if (body != null)
        {
            message.Content = new ByteArrayContent(body);
            message.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        }
        return message;
    }

    private static BrainRoute Other(BrainRoute route) =>
        route == BrainRoute.SystemProxy ? BrainRoute.Direct : BrainRoute.SystemProxy;

    private HttpClient ClientFor(BrainRoute route) => route == BrainRoute.SystemProxy ? _system : _direct;

    private void Count(Usage usage)
    {
        if (usage == new Usage()) return;
        lock (_sync) _used += usage;
        OnUse?.Invoke(usage);
    }

    private static string Describe(int code) => code switch
    {
        401 => L("密钥无效", "Invalid API key"),
        402 => L("余额不足", "Insufficient OpenRouter balance"),
        _ => L($"模型服务出错 {code}", $"Model service error {code}")
    };

    private async Task<int?> ProbeAsync(BrainRoute route, string key, TimeSpan limit, CancellationToken ct)
    {
        using var deadline = Deadline(ct, limit);
        using var request = Request("key", key);
        try
        {
            using var response = await ClientFor(route).SendAsync(request, deadline.Token).ConfigureAwait(false);
            return (int)response.StatusCode;
        }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException)
        {
            ct.ThrowIfCancellationRequested();
            return null;
        }
    }

    public async Task WarmAsync(CancellationToken ct = default)
    {
        using var life = ForCurrentKey(ct, out var key);
        if (key is null) return;
        async Task<(BrainRoute Route, double Milliseconds)?> Measure(BrainRoute route)
        {
            double total = 0;
            for (int i = 0; i < 3; i++)
            {
                if (Key != key) return null;
                var start = Stopwatch.GetTimestamp();
                var code = await ProbeAsync(route, key, _times.WarmTimeout, life.Token).ConfigureAwait(false);
                if (code != 200) return null;
                if (i != 0) total += Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            }
            return (route, total / 2);
        }
        var probes = new[] { Measure(BrainRoute.SystemProxy), Measure(BrainRoute.Direct) }.ToList();
        double best = double.PositiveInfinity;
        while (probes.Count != 0)
        {
            var task = await Task.WhenAny(probes).ConfigureAwait(false);
            probes.Remove(task);
            if (await task.ConfigureAwait(false) is not { } answer || answer.Milliseconds >= best) continue;
            best = answer.Milliseconds;
            lock (_sync)
            {
                if (_key != key || life.IsCancellationRequested) return;
                _route = answer.Route;
                _warmed = true;
                _degraded = false;
            }
        }
    }

    public async Task KeepWarmAsync(CancellationToken ct = default)
    {
        using var life = Linked(ct);
        while (true)
        {
            await Task.Delay(_times.KeepAlive, life.Token).ConfigureAwait(false);
            using var probe = ForCurrentKey(life.Token, out var key);
            if (key is null) continue;
            try { await ProbeAsync(Route, key, _times.WarmTimeout, probe.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!life.IsCancellationRequested) { /* key changed */ }
        }
    }

    private async Task<(BrainRoute Route, int Status)?> AnswerAsync(string key, CancellationToken ct)
    {
        using var race = Linked(ct);
        async Task<(BrainRoute Route, int? Status)> Check(BrainRoute route)
            => (route, await ProbeAsync(route, key, _times.KeyTimeout, race.Token).ConfigureAwait(false));
        var probes = new[] { Check(BrainRoute.SystemProxy), Check(BrainRoute.Direct) }.ToList();
        while (probes.Count > 0)
        {
            var first = await Task.WhenAny(probes).ConfigureAwait(false);
            probes.Remove(first);
            var result = await first.ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (result.Status is int status && status < 500)
            {
                race.Cancel();
                return (result.Route, status);
            }
        }
        return null;
    }

    public async Task<bool?> AcceptsAsync(string key, CancellationToken ct = default)
    {
        if (CleanKey(key) is not { } candidate) return false;
        var result = await AnswerAsync(candidate, ct).ConfigureAwait(false);
        return result is null ? null : result.Value.Status == 200;
    }

    // An authorization code is single-use. Probe connectivity first, then redeem exactly once.
    public async Task<string?> RedeemAsync(string code, string verifier, CancellationToken ct = default)
    {
        using var life = Linked(ct);
        var answer = await AnswerAsync("none", life.Token).ConfigureAwait(false);
        if (answer is null) return null;
        using var request = Request("auth/keys", null, JsonSerializer.SerializeToUtf8Bytes(
            new { code, code_verifier = verifier, code_challenge_method = "S256" }));
        using var deadline = Deadline(life.Token, TimeSpan.FromSeconds(15));
        try
        {
            using var response = await ClientFor(answer.Value.Route).SendAsync(request, deadline.Token).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.OK) return null;
            using var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(deadline.Token).ConfigureAwait(false));
            var value = Decision.Field(doc.RootElement, "key");
            return value.ValueKind == JsonValueKind.String ? CleanKey(value.GetString()) : null;
        }
        catch (Exception e) when (e is HttpRequestException or IOException or JsonException or OperationCanceledException)
        {
            life.Token.ThrowIfCancellationRequested();
            return null;
        }
    }

    public async Task<Decision?> DecideAsync(DecisionRequest request, CancellationToken ct = default)
    {
        using var session = ForCurrentKey(ct, out var key);
        using var race = CancellationTokenSource.CreateLinkedTokenSource(session.Token);
        var token = race.Token;
        ct.ThrowIfCancellationRequested();
        string[] models;
        bool triedOther;
        BrainRoute route;
        lock (_sync)
        {
            if (key != _key || session.IsCancellationRequested) return null;
            if (key == null)
            {
                _problem = L("尚未设置模型密钥", "No model key configured");
                return null;
            }
            _problem = "";
            route = _route;
            triedOther = !_warmed || _degraded;
            models = _fast.Where(m => !_refused.Contains(m)).ToArray();
            if (models.Length == 0) models = _fast;
        }
        var pending = new List<Task<(Decision? Answer, BrainRoute Route)>>();
        async Task<(Decision? Answer, BrainRoute Route)> Via(string model, bool second)
        {
            var destination = second ? Other(route) : route;
            var answer = await AskAsync(model, request, key, destination, second, token).ConfigureAwait(false);
            return (answer, destination);
        }
        void Send(string model, bool second) => pending.Add(Via(model, second));
        Send(models[0], false);
        if (triedOther) Send(models[0], true);
        int next = 1;
        var hedge = Task.Delay(_times.HedgeDelay, token);
        bool timerSpent = false;
        try
        {
            while (pending.Count != 0)
            {
                Task first = timerSpent
                    ? await Task.WhenAny(pending).ConfigureAwait(false)
                    : await Task.WhenAny(pending.Cast<Task>().Append(hedge)).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                if (session.IsCancellationRequested || key != Key) return null;
                if (first == hedge) timerSpent = true;
                else
                {
                    var completed = (Task<(Decision? Answer, BrainRoute Route)>)first;
                    pending.Remove(completed);
                    var candidate = await completed.ConfigureAwait(false);
                    if (candidate.Answer is { } decision)
                    {
                        race.Cancel();
                        ct.ThrowIfCancellationRequested();
                        // Only the selected winner may change the preferred route, even if both completed.
                        lock (_sync)
                        {
                            if (_key != key || session.IsCancellationRequested || _disposed) return null;
                            _route = candidate.Route;
                            _warmed = true;
                            _degraded = false;
                            _problem = "";
                        }
                        Count(decision.Usage);
                        return decision;
                    }
                }
                if (!triedOther)
                {
                    triedOther = true;
                    Send(models[0], true);
                }
                else if (next < models.Length) Send(models[next++], false);
            }
            return null;
        }
        finally { race.Cancel(); }
    }

    private async Task<Decision?> AskAsync(string model, DecisionRequest query, string key, BrainRoute route,
        bool otherRoute, CancellationToken ct)
    {
        if (key != Key || ct.IsCancellationRequested) return null;
        using var deadline = Deadline(ct, _times.DecisionTimeout);
        using var request = Request("decisions", key, query.Body(model));
        try
        {
            using var response = await ClientFor(route).SendAsync(request, deadline.Token).ConfigureAwait(false);
            int code = (int)response.StatusCode;
            if (code != 200)
            {
                lock (_sync)
                {
                    if (_key != key || ct.IsCancellationRequested) return null;
                    if (code is 400 or 403 or 404 or 422) _refused.Add(model);
                    _problem = code == 403
                        ? L("判断模型在当前地区不可用", "The decision model is not offered in this region")
                        : Describe(code);
                }
                return null;
            }
            var data = await response.Content.ReadAsByteArrayAsync(deadline.Token).ConfigureAwait(false);
            var decision = Decision.Parse(data, query.Actions);
            lock (_sync)
            {
                if (_key != key || ct.IsCancellationRequested) return null;
                if (decision is null) _problem = L("模型响应格式错误", "Invalid decision response");
            }
            return decision;
        }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException)
        {
            lock (_sync)
            {
                if (_key != key || ct.IsCancellationRequested) return null;
                if (!otherRoute) _degraded = true;
                _problem = e is OperationCanceledException
                    ? L("模型超时没回话", "The model took too long") : L("网络不通", "No network");
            }
            return null;
        }
    }

    public async IAsyncEnumerable<string> StreamAsync(string system, string user, byte[]? picture = null,
        int maxTokens = 700, [EnumeratorCancellation] CancellationToken ct = default)
    {
        using var life = ForCurrentKey(ct, out var key);
        var token = life.Token;
        token.ThrowIfCancellationRequested();
        if (key is null) throw new BrainException(L("尚未设置模型密钥", "No model key configured"));
        object content = picture is null ? user : new object[]
        {
            new { type = "text", text = user },
            new { type = "image_url", image_url = new { url = "data:image/jpeg;base64," + Convert.ToBase64String(picture) } }
        };
        var body = JsonSerializer.SerializeToUtf8Bytes(new
        {
            model = _slow, stream = true, max_tokens = maxTokens, temperature = .2,
            reasoning = new { enabled = false }, usage = new { include = true },
            messages = new object[] { new { role = "system", content = system }, new { role = "user", content } }
        });
        var preferred = Route;
        bool emitted = false;
        foreach (var route in new[] { preferred, Other(preferred) })
        {
            token.ThrowIfCancellationRequested();
            if (Key != key) throw new OperationCanceledException(token);
            await using var pieces = ReadStreamAsync(route, key, body, token).GetAsyncEnumerator(token);
            while (true)
            {
                bool more;
                try { more = await pieces.MoveNextAsync().ConfigureAwait(false); }
                catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException)
                {
                    token.ThrowIfCancellationRequested();
                    if (emitted || route != preferred)
                        throw new BrainException(e is OperationCanceledException
                            ? L("模型超时没回话", "The model took too long") : L("网络不通", "No network"));
                    break;
                }
                token.ThrowIfCancellationRequested();
                if (Key != key) throw new OperationCanceledException(token);
                if (!more) yield break;
                emitted = true;
                yield return pieces.Current;
            }
        }
    }

    private async IAsyncEnumerable<string> ReadStreamAsync(BrainRoute route, string key, byte[] body,
        [EnumeratorCancellation] CancellationToken ct)
    {
        using var deadline = Deadline(ct, _times.StreamTimeout);
        using var request = Request("chat/completions", key, body);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        using var response = await ClientFor(route).SendAsync(request, HttpCompletionOption.ResponseHeadersRead,
            deadline.Token).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK)
            throw new BrainException(Describe((int)response.StatusCode), (int)response.StatusCode);
        await using var stream = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        await foreach (var line in ReadLinesAsync(reader, deadline, ct).ConfigureAwait(false))
        {
            ct.ThrowIfCancellationRequested();
            if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
            var data = line[5..].Trim();
            if (data == "[DONE]") yield break;
            if (data.Length == 0 || data[0] != '{') continue;
            JsonDocument doc;
            try { doc = JsonDocument.Parse(data); }
            catch (JsonException) { continue; }
            using (doc)
            {
                var root = doc.RootElement;
                var choices = Decision.Field(root, "choices");
                var choice = choices.ValueKind == JsonValueKind.Array && choices.GetArrayLength() > 0 ? choices[0] : default;
                var finish = Decision.Field(choice, "finish_reason");
                var delta = Decision.Field(choice, "delta");
                var refusal = Decision.Field(delta, "refusal");
                Count(Usage.FromAnswer(root));
                if (HasError(root) || HasError(choice) ||
                    (refusal.ValueKind == JsonValueKind.String && !refusal.ValueEquals("")) ||
                    (finish.ValueKind == JsonValueKind.String &&
                    (finish.ValueEquals("error") || finish.ValueEquals("length") || finish.ValueEquals("content_filter"))))
                    throw new BrainException(L("模型返回错误", "Model stream failed"));
                var value = Decision.Field(delta, "content");
                if (value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } piece)
                    yield return piece;
            }
        }

        static bool HasError(JsonElement obj) => Decision.Field(obj, "error").ValueKind
            is not (JsonValueKind.Undefined or JsonValueKind.Null);
    }

    // ReadLineAsync allocates an unbounded line before the caller can check its size.
    // Apply the limit while reading and pause the idle timer while the caller acts.
    private async IAsyncEnumerable<string> ReadLinesAsync(StreamReader reader, CancellationTokenSource deadline,
        [EnumeratorCancellation] CancellationToken ct)
    {
        const int limit = 1_048_576;
        var buffer = new char[4096];
        var line = new StringBuilder();
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            deadline.CancelAfter(_times.StreamTimeout);
            int read = await reader.ReadAsync(buffer.AsMemory(), deadline.Token).ConfigureAwait(false);
            deadline.CancelAfter(Timeout.InfiniteTimeSpan);
            if (read == 0)
            {
                if (line.Length != 0) yield return line.ToString();
                yield break;
            }
            for (int i = 0; i < read; i++)
            {
                if (buffer[i] is '\r' or '\n')
                {
                    if (line.Length != 0) yield return line.ToString();
                    line.Clear();
                    continue;
                }
                if (line.Length >= limit)
                    throw new BrainException(L("模型响应过长", "Model response is too large"));
                line.Append(buffer[i]);
            }
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            _key = null;
        }
        _lifetime.Cancel();
        _credential.Dispose();
        _system.Dispose();
        _direct.Dispose();
        _lifetime.Dispose();
    }
}
