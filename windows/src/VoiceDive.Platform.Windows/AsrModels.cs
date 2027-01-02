using System.IO;
using System.Net.Http;
using System.Security.Cryptography;

namespace VoiceDive.Platform.Windows;

public sealed record AsrModelStatus(bool Ready, string Message);

internal sealed record AsrFile(string Name, long Bytes, string Sha256);

/// <summary>Fixed upstream revisions and per-file hashes. A preference can select an ID, never a URL or path.</summary>
public static class AsrModels
{
    private static readonly string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "VoiceDive", "models", "asr");

    // Upstream int8 recipe uses a floating-point decoder for both models.
    // https://k2-fsa.github.io/sherpa/onnx/pretrained_models/online-transducer/zipformer-transducer-models.html
    public static IReadOnlyList<AsrModel> All { get; } = Array.AsReadOnly(new[]
    {
        Create("zipformer-zh-14m", "Zipformer 中文 14M", "sherpa-onnx-streaming-zipformer-zh-14M-2023-02-23",
            "204ad334e2e683fd295359930cc16fc0432a23ac",
            new("encoder-epoch-99-avg-1.int8.onnx", 21621684, "1c556ea57cec304e55ec4b72e52c1cc098bb01476ed7d90f3de939fe126487b1"),
            new("decoder-epoch-99-avg-1.onnx", 7509745, "5ee0f03a2768ff1d5c83ef3a493243c7935d316cd41280037b14783a3467cc78"),
            new("joiner-epoch-99-avg-1.int8.onnx", 1795562, "a7cf9d82757bdcf786059454495a9ca95e4bd7347f72473fc08d794475c36169"),
            new("tokens.txt", 48697, "8b294db9045d6e5f94647f4c1eec1af4da143a75053c399611444b378ff966ac")),
        Create("zipformer-zh-en", "Zipformer 中英双语", "sherpa-onnx-streaming-zipformer-bilingual-zh-en-2023-02-20",
            "98590b7ed6443e77b714204da2757d75e1a642f4",
            new("encoder-epoch-99-avg-1.int8.onnx", 181895032, "8fa764187a261844f859d7143ebaa563af5d10adfece4c18a8f414c88cba2a9b"),
            new("decoder-epoch-99-avg-1.onnx", 13876452, "2e3b5ec371f8899ee6acd829fd753ba45772df57a91bdf37cde3136354e7db7d"),
            new("joiner-epoch-99-avg-1.int8.onnx", 3228404, "1ed689c5ed19dbaa725d9d191bb4822b5f4855a39e1ffd28cbc1f340d25b2ee0"),
            new("tokens.txt", 56317, "a8e0e4ec53810e433789b54a5c0134a7eaa2ffca595a6334d54c00da858841d3"))
    });

    public static AsrModel? Find(string? id) => All.FirstOrDefault(m => m.Id == id);

    private static AsrModel Create(string id, string name, string repository, string revision, params AsrFile[] files) =>
        new(id, name, new Uri($"https://huggingface.co/csukuangfj/{repository}/resolve/{revision}/"),
            Path.Combine(Root, id), files);
}

public sealed class AsrModel : VerifiedModelCache
{
    internal AsrModel(string id, string name, Uri source, string directory, AsrFile[] files, HttpClient? client = null)
        : base(id, name, source, directory, files, client) { }

    public string Kind => "transducer";
    public string EncoderPath => FilePath(0);
    public string DecoderPath => FilePath(1);
    public string JoinerPath => FilePath(2);
    public string TokensPath => FilePath(3);
}

/// <summary>Shared transfer and integrity checks. Model types expose only their own file layout.</summary>
public abstract class VerifiedModelCache
{
    private static readonly HttpClient Web = new(new SocketsHttpHandler
    {
        UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(25), MaxAutomaticRedirections = 5,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    }) { Timeout = TimeSpan.FromMinutes(2) };
    private readonly SemaphoreSlim download = new(1, 1);
    private readonly HttpClient client;
    private readonly Uri source;
    private readonly AsrFile[] files;
    public string Id { get; }
    public string Name { get; }
    public string DirectoryPath { get; }
    public long DownloadBytes { get; }
    protected string FilePath(int index) => Path.Combine(DirectoryPath, files[index].Name);
    public override string ToString() => Name;

    internal VerifiedModelCache(string id, string name, Uri source, string directory, AsrFile[] files, HttpClient? client = null)
    {
        Id = id;
        Name = name;
        DirectoryPath = directory;
        this.source = source;
        this.files = files.ToArray();
        DownloadBytes = files.Sum(f => f.Bytes);
        this.client = client ?? Web;
    }

    private static void RejectLink(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("模型缓存不支持重解析点。");
    }

    private static async Task<bool> MatchesAsync(string path, AsrFile file, CancellationToken ct)
    {
        RejectLink(path);
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 131072,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (stream.Length != file.Bytes) return false;
        byte[] hash = await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);
        return Convert.ToHexString(hash).Equals(file.Sha256, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Local only. Verify bytes even if timestamps and lengths have not changed.</summary>
    public Task<AsrModelStatus> CheckAsync(CancellationToken ct = default) => CheckCoreAsync(false, ct);

    // A settings-page hash may still be finishing when a hotkey starts a new session. Give
    // it a bounded head start without queuing the session behind an entire network transfer.
    internal Task<AsrModelStatus> CheckForUseAsync(CancellationToken ct) => CheckCoreAsync(true, ct);

    private async Task<AsrModelStatus> CheckCoreAsync(bool forUse, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!download.Wait(0, ct) && (!forUse || !await download.WaitAsync(750, ct).ConfigureAwait(false)))
            return new(false, "正在下载或校验模型，请稍后再试。");
        try
        {
            if (!Directory.Exists(DirectoryPath)) return new(false, "模型尚未下载。");
            RejectLink(DirectoryPath);
            foreach (var file in files)
            {
                string path = Path.Combine(DirectoryPath, file.Name);
                if (!File.Exists(path)) return new(false, "模型缺少文件，请重新下载。");
                if (!await MatchesAsync(path, file, ct).ConfigureAwait(false))
                    return new(false, "模型校验失败，请重新下载。");
            }
            return new(true, "模型已就绪，SHA-256 校验通过。");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException)
        { return new(false, "无法读取模型，请检查缓存目录。"); }
        finally { download.Release(); }
    }

    /// <summary>Only an explicit settings action invokes this. Repair damaged files and leave the rest untouched.</summary>
    public async Task DownloadAsync(IProgress<double>? progress = null, CancellationToken ct = default)
    {
        await download.WaitAsync(ct).ConfigureAwait(false);
        var pending = new List<(string Temp, string Destination)>();
        try
        {
            Directory.CreateDirectory(DirectoryPath);
            RejectLink(DirectoryPath);
            long completed = 0;
            progress?.Report(0);
            foreach (var file in files)
            {
                ct.ThrowIfCancellationRequested();
                var destination = Path.Combine(DirectoryPath, file.Name);
                if (!File.Exists(destination) || !await MatchesAsync(destination, file, ct).ConfigureAwait(false))
                {
                    var temp = Path.Combine(DirectoryPath, $".{Guid.NewGuid():N}.part");
                    pending.Add((temp, destination));
                    await FetchAsync(file, temp, completed, progress, ct).ConfigureAwait(false);
                    if (!await MatchesAsync(temp, file, ct).ConfigureAwait(false))
                        throw new InvalidDataException("下载文件校验失败。");
                }
                completed += file.Bytes;
                progress?.Report(.99 * completed / DownloadBytes);
            }

            // No live file changes until every transfer passes. Each replacement is on the same volume.
            // If interrupted during promotion, the next offline check rejects incomplete sets.
            ct.ThrowIfCancellationRequested();
            RejectLink(DirectoryPath);
            foreach (var (temp, destination) in pending) File.Move(temp, destination, overwrite: true);
            progress?.Report(1);
        }
        finally
        {
            foreach (var (temp, _) in pending)
            {
                try { File.Delete(temp); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            download.Release();
        }
    }

    private async Task FetchAsync(AsrFile file, string temp, long completed, IProgress<double>? progress, CancellationToken ct)
    {
        using var response = await OpenAsync(new Uri(source, file.Name), ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is long length && length != file.Bytes)
            throw new InvalidDataException("模型文件长度不符。");
        await using var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var buffer = new byte[131072];
        long bytes = 0;
        while (true)
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(60));
            int size = await input.ReadAsync(buffer, timeout.Token).ConfigureAwait(false);
            if (size == 0) break;
            bytes += size;
            if (bytes > file.Bytes) throw new InvalidDataException("模型文件过大。");
            await output.WriteAsync(buffer.AsMemory(0, size), ct).ConfigureAwait(false);
            progress?.Report(.99 * (completed + bytes) / DownloadBytes);
        }
        if (bytes != file.Bytes) throw new InvalidDataException("模型文件下载不完整。");
    }

    // Only retry a transient connection failure before the body starts. Never retry a user cancellation,
    // a validation failure or a request rejected by the server.
    private async Task<HttpResponseMessage> OpenAsync(Uri url, CancellationToken ct)
    {
        Task<HttpResponseMessage> Send() => client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        try { return await Send().ConfigureAwait(false); }
        catch (Exception e) when (!ct.IsCancellationRequested &&
            e is HttpRequestException { StatusCode: null } or OperationCanceledException)
        {
            await Task.Delay(500, ct).ConfigureAwait(false);
            return await Send().ConfigureAwait(false);
        }
    }
}
