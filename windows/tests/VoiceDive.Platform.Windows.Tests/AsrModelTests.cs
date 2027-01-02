using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using VoiceDive.Platform.Windows;

namespace VoiceDive.Platform.Windows.Tests;

public sealed class AsrModelTests
{
    [Fact]
    public void OnlyKnownIdsCanResolveToACache()
    {
        Assert.Null(AsrModels.Find(null));
        Assert.Null(AsrModels.Find("../zipformer-zh-14m"));
        Assert.Null(AsrModels.Find("https://example.org/model"));
        Assert.Equal(2, AsrModels.All.Select(m => m.Id).Distinct().Count());
        foreach (var m in AsrModels.All)
        {
            Assert.Same(m, AsrModels.Find(m.Id));
            Assert.Equal("transducer", m.Kind);
            Assert.Equal(m.Id, Path.GetFileName(m.DirectoryPath));
            Assert.Equal(m.Name, m.ToString());
            Assert.All(new[] { m.EncoderPath, m.DecoderPath, m.JoinerPath, m.TokensPath },
                p => Assert.Equal(m.DirectoryPath, Path.GetDirectoryName(p)));
            Assert.EndsWith("tokens.txt", m.TokensPath);
            Assert.InRange(m.DownloadBytes, 1_000_000, 256_000_000);
        }
    }

    private sealed class Route : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];
        public Func<string, byte[]> GetBytes { get; set; } = Encoding.UTF8.GetBytes;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken token)
        {
            Assert.Equal("https", req.RequestUri!.Scheme);
            Assert.Equal("models.example", req.RequestUri.Host);
            Assert.Null(req.Headers.Authorization);
            var name = req.RequestUri.Segments.Last();
            Requests.Add(name);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(GetBytes(name))
            });
        }
    }

    private sealed class Sandbox : IDisposable
    {
        private readonly DirectoryInfo temp = Directory.CreateTempSubdirectory("voicedive-asr-");
        private readonly HttpClient client;
        public Route Route { get; } = new();
        public AsrModel Model { get; }
        public Sandbox()
        {
            client = new(Route);
            var files = new[] { "encoder", "decoder", "joiner", "tokens.txt" }.Select(name =>
            {
                var bytes = Encoding.UTF8.GetBytes(name);
                return new AsrFile(name, bytes.Length, Convert.ToHexString(SHA256.HashData(bytes)));
            }).ToArray();
            Model = new("local", "Offline test", new Uri("https://models.example/fixture/"),
                Path.Combine(temp.FullName, "model"), files, client);
        }
        public void Dispose()
        {
            client.Dispose();
            temp.Delete(true);
        }
    }

    private sealed class ProgressReport(Action<double> update) : IProgress<double>
    {
        public void Report(double value) => update(value);
    }

    [Fact]
    public async Task EmptyAndMissingCachesAreOfflineAndDoNotCreateDirectories()
    {
        using var tmp = new Sandbox();
        var model = tmp.Model;
        Assert.False((await model.CheckAsync()).Ready);
        Assert.False(Directory.Exists(model.DirectoryPath));
        Directory.CreateDirectory(model.DirectoryPath);
        var result = await model.CheckAsync();
        Assert.False(result.Ready);
        Assert.DoesNotContain(model.DirectoryPath, result.Message);
        Assert.Empty(tmp.Route.Requests);
    }

    [Fact]
    public async Task DownloadIsIdempotentAndOnlyRepairsFilesWithAnInvalidDigestOrSize()
    {
        using var tmp = new Sandbox();
        var model = tmp.Model;
        List<double> progress = [];
        await model.DownloadAsync(new ProgressReport(progress.Add));
        Assert.Equal(0, progress.First());
        Assert.Equal(1, progress.Last());
        Assert.Equal(progress.Order().ToArray(), progress.ToArray());
        Assert.True((await model.CheckAsync()).Ready);
        Assert.Equal(4, tmp.Route.Requests.Count);
        tmp.Route.Requests.Clear();
        await model.DownloadAsync();
        Assert.Empty(tmp.Route.Requests);
        var stamp = File.GetLastWriteTimeUtc(model.EncoderPath);
        File.WriteAllText(model.EncoderPath, "ENCODER"); // Same length, same modification time.
        File.SetLastWriteTimeUtc(model.EncoderPath, stamp);
        Assert.False((await model.CheckAsync()).Ready);
        File.WriteAllText(model.TokensPath, "short");
        await model.DownloadAsync();
        Assert.Equal(["encoder", "tokens.txt"], tmp.Route.Requests);
        Assert.True((await model.CheckAsync()).Ready);
        Assert.Equal(4, Directory.GetFiles(model.DirectoryPath).Length);
    }

    [Theory]
    [InlineData("TOKENS.TXT")]
    [InlineData("truncated")]
    [InlineData("oversized response")]
    public async Task ARejectedLastFileDoesNotReplaceAnyExistingFile(string invalid)
    {
        using var tmp = new Sandbox();
        var model = tmp.Model;
        Directory.CreateDirectory(model.DirectoryPath);
        File.WriteAllText(model.EncoderPath, "original");
        tmp.Route.GetBytes = name => Encoding.UTF8.GetBytes(name == "tokens.txt" ? invalid : name);
        await Assert.ThrowsAsync<InvalidDataException>(() => model.DownloadAsync());
        Assert.Equal("original", File.ReadAllText(model.EncoderPath));
        Assert.Equal(model.EncoderPath, Assert.Single(Directory.GetFiles(model.DirectoryPath)));
        Assert.False((await model.CheckAsync()).Ready);
    }

    [Fact]
    public async Task CancelledTransferLeavesNoPartialModelAndMayBeRetried()
    {
        using var tmp = new Sandbox();
        using var cancel = new CancellationTokenSource();
        var model = tmp.Model;
        var progress = new ProgressReport(f => { if (f > 0) cancel.Cancel(); });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => model.DownloadAsync(progress, cancel.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => model.CheckAsync(cancel.Token));
        Assert.Empty(Directory.GetFiles(model.DirectoryPath));
        await model.DownloadAsync();
        Assert.True((await model.CheckAsync()).Ready);
    }

    [Fact]
    public async Task VerificationNeverInspectsAnInFlightPromotionAndReleasesItsLease()
    {
        using var tmp = new Sandbox();
        Task<AsrModelStatus>? during = null;
        Task<AsrModelStatus>? session = null;
        await tmp.Model.DownloadAsync(new ProgressReport(_ =>
        {
            during ??= tmp.Model.CheckAsync();
            session ??= tmp.Model.CheckForUseAsync(default);
            Assert.False(session.IsCompleted);
        }));
        Assert.NotNull(during);
        Assert.NotNull(session);
        var busy = await during;
        Assert.False(busy.Ready);
        Assert.Contains("稍后", busy.Message);
        Assert.True((await session).Ready);
        Assert.True((await tmp.Model.CheckAsync()).Ready);
        Assert.True((await tmp.Model.CheckAsync()).Ready);
        await tmp.Model.DownloadAsync().WaitAsync(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task ConcurrentRequestsUseOnlyOneTransferPerFile()
    {
        using var tmp = new Sandbox();
        var model = tmp.Model;
        await Task.WhenAll(model.DownloadAsync(), model.DownloadAsync());
        Assert.True((await model.CheckAsync()).Ready);
        Assert.Equal(4, tmp.Route.Requests.Count);
    }

    [Fact]
    public async Task ConnectionFailureIsRetriedOnceButExplicitCancellationIsNeverRetried()
    {
        using var tmp = new Sandbox();
        tmp.Route.GetBytes = name => tmp.Route.Requests.Count == 1
            ? throw new HttpRequestException("transient") : Encoding.UTF8.GetBytes(name);
        await tmp.Model.DownloadAsync();
        Assert.Equal(5, tmp.Route.Requests.Count);
        Assert.True((await tmp.Model.CheckAsync()).Ready);

        using var cancelled = new Sandbox();
        using var cts = new CancellationTokenSource();
        cancelled.Route.GetBytes = _ => { cts.Cancel(); throw new OperationCanceledException(cts.Token); };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled.Model.DownloadAsync(ct: cts.Token));
        Assert.Single(cancelled.Route.Requests);
        Assert.Empty(Directory.GetFiles(cancelled.Model.DirectoryPath));
    }
}
