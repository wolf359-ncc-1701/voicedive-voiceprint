using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using VoiceDive.Platform.Windows;

namespace VoiceDive.AsrBench;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        try
        {
            if (args is ["--worker", var id])
            {
                var model = AsrModels.Find(id) ?? throw new InvalidDataException("模型 ID 不在清单中。");
                Console.WriteLine(JsonSerializer.Serialize(await Measure.RunAsync(model)));
                return 0;
            }
            if (args.Length != 0) throw new ArgumentException("运行基准时不需要参数。");
            if (AsrModels.All.Count < 2) throw new InvalidOperationException("需要至少两套流式中文模型。");
            foreach (var model in AsrModels.All)
            {
                var status = await model.CheckAsync();
                if (!status.Ready) throw new InvalidOperationException($"{model.Id} · {status.Message}");
            }

            var (voice, samples) = Corpus.Synthesize();
            try
            {
                using var audioHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                foreach (var clip in samples) audioHash.AppendData(clip);
                var hash = Convert.ToHexString(audioHash.GetHashAndReset()).ToLowerInvariant();
                var results = new List<Result>();
                foreach (var model in AsrModels.All)
                {
                    Console.WriteLine($"正在评测 {model.Id}");
                    var result = await WorkerAsync(model, samples);
                    if (result.Singles.All(x => x.Finals == 0))
                        throw new InvalidDataException($"{model.Id} 所有指令均无最终结果。");
                    results.Add(result);
                }
                var root = new DirectoryInfo(AppContext.BaseDirectory);
                while (root != null && !File.Exists(Path.Combine(root.FullName, "VoiceDive.Windows.sln")))
                    root = root.Parent;
                if (root == null) throw new DirectoryNotFoundException("请从工程内运行评测。");
                string folder = Path.Combine(root.FullName, "artifacts", "review");
                Directory.CreateDirectory(folder);
                var file = Path.Combine(folder, "M2.2-asr-bench.md");
                File.WriteAllText(file, Report.Render(voice, hash, results), new UTF8Encoding(false));
                Console.WriteLine("已生成 windows/artifacts/review/M2.2-asr-bench.md");
                return 0;
            }
            finally { foreach (var clip in samples) Array.Clear(clip); }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"基准测试未完成 · {ex.GetType().Name} · {ex.Message}");
            return 1;
        }
    }

    private static async Task<Result> WorkerAsync(AsrModel model, byte[][] samples)
    {
        string exe = Environment.ProcessPath ?? throw new InvalidOperationException("无法获取评测进程。");
        var info = new ProcessStartInfo(exe)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true, StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        if (Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            info.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
        info.ArgumentList.Add("--worker");
        info.ArgumentList.Add(model.Id);
        using var worker = Process.Start(info) ?? throw new InvalidOperationException("无法启动评测进程。");
        var json = worker.StandardOutput.ReadToEndAsync();
        var errors = worker.StandardError.ReadToEndAsync();
        using (var writer = new BinaryWriter(worker.StandardInput.BaseStream))
        {
            foreach (var clip in samples)
            {
                writer.Write(clip.Length);
                writer.Write(clip);
            }
        }
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        try { await worker.WaitForExitAsync(deadline.Token); }
        catch (OperationCanceledException) { if (!worker.HasExited) worker.Kill(); throw; }
        if (worker.ExitCode != 0) throw new InvalidOperationException($"{model.Id} · {await errors}");
        var result = JsonSerializer.Deserialize<Result>(await json) ?? throw new InvalidDataException("评测结果为空。");
        if (result.Id != model.Id) throw new InvalidDataException("评测模型 ID 不一致。");
        return result;
    }
}
