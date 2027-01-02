using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace VoiceDive.AsrBench;

internal static class Report
{
    private static string P(double? value) => value.HasValue ? value.Value.ToString("F0") : "—";
    private static string Stats(IEnumerable<double?> raw)
    {
        double[] list = raw.Where(n => n.HasValue).Select(n => n!.Value).Order().ToArray();
        if (list.Length == 0) return "—";
        double median = (list[(list.Length - 1) / 2] + list[list.Length / 2]) / 2;
        return $"{median:F0} / {list[(int)Math.Ceiling(.95 * list.Length) - 1]:F0} ({list.Length})";
    }

    public static string Render(string voice, string hash, IReadOnlyList<Result> results)
    {
        var doc = new StringBuilder();
        void Line(string text = "") => doc.AppendLine(text);
        var cpu = Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0",
            "ProcessorNameString", "")?.ToString()?.Trim();
        Line("# VoiceDive Windows M2.2 · 本地流式中文识别评测");
        Line();
        Line($"{DateTimeOffset.Now:yyyy-MM-dd HH:mm zzz} · {cpu} · {Environment.ProcessorCount} 个逻辑处理器 · " +
            $"{RuntimeInformation.OSDescription} · {RuntimeInformation.FrameworkDescription} {RuntimeInformation.ProcessArchitecture}");
        Line();
        Line("## 结果");
        Line();
        Line("| 模型 | 字错率（编辑数 / 参考字数） | 整句完全正确 | 无终稿 | 末字稳定 P50 / P95（毫秒） | 端点 P50 / P95（毫秒） | 峰值工作集 MiB |");
        Line("| --- | ---: | ---: | ---: | ---: | ---: | ---: |");
        foreach (var r in results)
        {
            var s = r.Singles;
            int err = s.Sum(x => x.Errors), chars = s.Sum(x => x.Reference.Length);
            Line($"| {r.Name} | {100.0 * err / chars:F1}% ({err}/{chars}) | {s.Count(x => x.Errors == 0 && x.Finals == 1)}/{s.Length} | " +
                $"{s.Count(x => x.Finals == 0)} | {Stats(s.Select(x => x.StableMs))} | " +
                $"{Stats(s.Where(x => x.Finals == 1).Select(x => x.EndpointMs))} | {r.PeakMiB:F1} |");
        }
        Line();
        Line("延迟列括号里为有效单句数。负值表示在能量参考终点之前已经出现稳定预判。缺失结果不计入延迟，无终稿按整句缺失计入字错率。");
        Line();
        Line("| 模型 ID | 首次启动 ms | 后续启动 P50 / P95 ms | 送入时长 s | 解码墙钟 s | 实时率 | 长停顿分对 | 短停顿连对 | 有声时间切片 |");
        Line("| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |");
        foreach (var r in results)
        {
            var all = r.Singles.Concat(r.Sequences).ToArray();
            var seconds = all.Sum(x => x.AudioSeconds);
            var decode = all.Sum(x => x.DecodeMs) / 1000;
            var separate = r.Sequences.Where(x => x.Expected > 1).ToArray();
            var together = r.Sequences.Where(x => x.Expected == 1).ToArray();
            Line($"| {r.Id} | {r.FirstStartMs:F0} | {Stats(all.Select(x => (double?)x.StartMs))} | " +
                $"{seconds:F2} | {decode:F3} | {decode / seconds:F3} | " +
                $"{separate.Count(x => x.Expected == x.Finals)}/{separate.Length} | " +
                $"{together.Count(x => x.Expected == x.Finals)}/{together.Length} | {all.Sum(x => x.ValidSlices)}/{all.Sum(x => x.Finals)} |");
        }
        Line();
        Line("## 单句明细");
        foreach (var r in results)
        {
            Line();
            Line($"### {r.Name} · {r.Kind}");
            Line();
            Line("| 参考指令 | 归一化终稿 | 编辑数 | 稳定 ms | 端点 ms | 计算 ms |");
            Line("| --- | --- | ---: | ---: | ---: | ---: |");
            foreach (var x in r.Singles)
                Line($"| {x.Reference} | {(x.Finals == 0 ? "无终稿" : x.Transcript)} | {x.Errors} | {P(x.StableMs)} | " +
                    $"{P(x.Finals == 1 ? x.EndpointMs : null)} | {x.DecodeMs:F1} |");
        }
        Line();
        Line("## 连续输入");
        Line();
        Line("| 模型 | 间隔 ms | 参考文本 | 实际 / 预期段数 | 终稿（斜线为断句） |");
        Line("| --- | ---: | --- | ---: | --- |");
        foreach (var r in results)
            foreach (var x in r.Sequences)
                Line($"| {r.Id} | {x.GapMs} | {x.Reference} | {x.Finals} / {x.Expected} | {(x.Finals == 0 ? "无终稿" : x.Transcript)} |");
        Line();
        Line("## 方法与限制");
        Line();
        Line($"- 使用 {voice}（zh-CN，速率 0，音量 100）在内存中合成 {Corpus.Commands.Length} 条指令。未调用真实麦克风或扬声器。相同的 16 kHz 单声道 PCM16 经管道送入各模型进程，转换为 Float32，未落盘。");
        Line($"- 按语料顺序拼接的裁剪后 PCM 的 SHA-256 为 {hash}。");
        Line("- 以 10 ms 帧 RMS ≥ 0.005 界定首尾有声区间。每条流前置 250 ms 静音、尾部补齐至少 2 秒静音。按 20 ms 块同步解码，不等待真实时间，断句阈值为 650 ms。");
        Line("- 末字稳定延迟从最后一个有效能量帧结束算到增量全文首次与终稿一致且此后不再变化。端点延迟算到触发终稿回调的输入块末尾。两项均以音频时钟衡量，不含设备、排队或网络延迟。P50 为中位数，P95 取最近秩，样本量较小。");
        Line("- 字错率为归一化后各单句的 Levenshtein 编辑数之和除以参考总字数。执行 NFKC、转小写并只保留文字和数字，不做同音字或语义纠正。连续输入按每组终稿数判断断句，180 ms 应连读，1300 ms 应分三段。断句数正确不保证文字正确或分界点准确。");
        Line("- 每个模型独立启动 CPU 进程，先核验模型，再用“打开记事本”预热。启动计时包含构造、Start 内的逐文件校验和新建识别流，不含进程启动与前置检查。首次加载权重，后续在两分钟内复用同一个 CPU 模型，每次重建音频流。实时率为同步解码和回调耗时除以送入音频时长，含静音，越低越快。峰值工作集含运行时、模型加载、预热与评测代码，不含合成父进程。");
        Line("- 对每条终稿检查时间戳范围和顺序，随后用该区间从 12 秒 AudioRing 原样回切，统计含有效采样的片段。结果只代表这台机器、这一种合成音色和安静环境，不能代替真人、口音、噪声或远场测试。");
        Line();
        Line("在 Windows 工程目录下先校验两套模型已缓存，再运行以下命令。");
        Line();
        Line("~~~powershell");
        Line(@"dotnet run -c Release --project tools\VoiceDive.AsrBench");
        Line("~~~");
        return doc.ToString();
    }
}
