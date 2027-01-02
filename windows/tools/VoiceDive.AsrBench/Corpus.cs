using System.Buffers.Binary;
using System.IO;
using System.Speech.AudioFormat;
using System.Speech.Synthesis;

namespace VoiceDive.AsrBench;

internal static class Corpus
{
    public const int Rate = 16000;
    public const int Frame = 320;
    public static readonly string[] Commands =
    [
        "停止", "复制", "下一页", "向下滚动", "回到顶部", "打开记事本",
        "新建标签页", "返回上一页", "请打开计算器", "切换到深色模式",
        "把音量调小一点", "帮我打开文件资源管理器"
    ];

    public static (string Voice, byte[][] Samples) Synthesize()
    {
        using var speaker = new SpeechSynthesizer();
        var voice = speaker.GetInstalledVoices()
            .Where(x => x.Enabled && x.VoiceInfo.Culture.Name == "zh-CN")
            .OrderByDescending(x => x.VoiceInfo.Name.Contains("Huihui", StringComparison.OrdinalIgnoreCase))
            .FirstOrDefault()?.VoiceInfo ?? throw new InvalidOperationException("请先安装本机普通话桌面语音包。");
        speaker.SelectVoice(voice.Name);
        speaker.Rate = 0;
        speaker.Volume = 100;
        var format = new SpeechAudioFormatInfo(Rate, AudioBitsPerSample.Sixteen, AudioChannel.Mono);
        var samples = new List<byte[]>();
        foreach (var command in Commands)
        {
            using var buffer = new MemoryStream();
            speaker.SetOutputToAudioStream(buffer, format);
            try { speaker.Speak(command); }
            finally { speaker.SetOutputToNull(); }
            var bytes = buffer.GetBuffer().AsSpan(0, checked((int)buffer.Length));
            try { samples.Add(Trim(bytes)); }
            finally { bytes.Clear(); }
        }
        return (voice.Name, samples.ToArray());
    }

    // Exclude SAPI's variable leading/trailing silence. Reference end is the end of
    // the last 10 ms frame whose RMS exceeds 0.005 full scale.
    private static byte[] Trim(ReadOnlySpan<byte> bytes)
    {
        const int block = Rate / 100 * sizeof(short);
        int first = -1, last = -1;
        for (int i = 0; i + block <= bytes.Length; i += block)
        {
            double energy = 0;
            for (int j = i; j < i + block; j += sizeof(short))
            {
                double sample = BinaryPrimitives.ReadInt16LittleEndian(bytes[j..]) / 32768d;
                energy += sample * sample;
            }
            if (energy < .005 * .005 * (block / sizeof(short))) continue;
            if (first == -1) first = i;
            last = i + block;
        }
        if (first == -1 || last - first < block * 10)
            throw new InvalidOperationException("合成语音缺少有效帧。");
        return bytes[first..last].ToArray();
    }

    public static float[][] Read(BinaryReader input)
    {
        var result = new float[Commands.Length][];
        for (int i = 0; i < Commands.Length; i++)
        {
            int length = input.ReadInt32();
            if (length <= 0 || length % 2 != 0 || length > Rate * 2 * 10)
                throw new InvalidDataException("音频片段长度无效。");
            var bytes = input.ReadBytes(length);
            if (bytes.Length != length) throw new EndOfStreamException();
            result[i] = new float[length / 2];
            for (int j = 0; j < result[i].Length; j++)
                result[i][j] = BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(j * 2)) / 32768f;
            Array.Clear(bytes);
        }
        return result;
    }

    public static float[] Join(IEnumerable<float[]> clips, int gapMs, out int lastSpeech)
    {
        var parts = clips.ToArray();
        int gap = gapMs * Rate / 1000;
        int at = Rate / 4;
        lastSpeech = at + parts.Sum(x => x.Length) + (parts.Length - 1) * gap;
        int length = lastSpeech + 2 * Rate;
        var samples = new float[(length + Frame - 1) / Frame * Frame];
        foreach (var part in parts)
        {
            part.CopyTo(samples, at);
            at += part.Length + gap;
        }
        return samples;
    }
}
