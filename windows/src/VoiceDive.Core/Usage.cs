using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using static VoiceDive.Core.Lang;

namespace VoiceDive.Core;

public readonly record struct Usage(int Tokens = 0, double Cost = 0, double Seconds = 0, int Sessions = 0)
{
    public static Usage FromAnswer(JsonElement answer)
    {
        if (answer.ValueKind != JsonValueKind.Object || !answer.TryGetProperty("usage", out var usage)
            || usage.ValueKind != JsonValueKind.Object) return default;
        int? N(string key) => usage.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number &&
            v.TryGetInt32(out int n) ? n : null;
        int tokens = N("total_tokens") ?? (N("prompt_tokens") ?? N("input_tokens") ?? 0) +
                     (N("completion_tokens") ?? N("output_tokens") ?? 0);
        double cost = usage.TryGetProperty("cost", out var c) && c.ValueKind == JsonValueKind.Number &&
            c.TryGetDouble(out double value) && double.IsFinite(value) ? value : 0;
        return new(tokens, cost);
    }
    public static Usage operator +(Usage a, Usage b) => new(a.Tokens + b.Tokens, a.Cost + b.Cost,
        a.Seconds + b.Seconds, a.Sessions + b.Sessions);
    private static string Number(double n, string format = "F1") => n.ToString(format,CultureInfo.InvariantCulture);
    [JsonIgnore] public string Money => "$" + Number(Cost, Cost < 1 ? "F4" : "F2");
    [JsonIgnore] public string Amount => Current == Language.Zh
        ? Tokens < 10000 ? Tokens.ToString(CultureInfo.InvariantCulture) : Number(Tokens / 10000.0) + " 万"
        : Tokens < 1000 ? Tokens.ToString(CultureInfo.InvariantCulture)
            : Tokens < 1000000 ? Number(Tokens / 1000.0) + "K" : Number(Tokens / 1000000.0) + "M";
    [JsonIgnore] public string Clock
    {
        get
        {
            int s = (int)Seconds;
            return s < 3600 ? $"{s/60:D2}:{s%60:D2}" : $"{s/3600}:{s/60%60:D2}:{s%60:D2}";
        }
    }
    private string Span
    {
        get
        {
            int s = (int)Seconds, m = s / 60;
            return s < 60 ? L($"{s} 秒",$"{s} s") : m < 60 ? L($"{m} 分钟",$"{m} min")
                : L($"{m/60} 小时 {m%60} 分",$"{m/60} h {m%60} min");
        }
    }
    private string Spent => $"{Amount} {L("token","tokens")} · {Money}";
    [JsonIgnore] public string Text => Tokens > 0 ? $"{Clock} · {Spent}" : Clock;
    [JsonIgnore] public string Summary => Sessions == 0 ? L("还没用过", "Not used")
        : L($"{Sessions} 次", Sessions == 1 ? "1 session" : $"{Sessions} sessions") + $" · {Span} · {Spent}";
}

public sealed class Ledger
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true, WriteIndented = true
    };
    private readonly SortedDictionary<string, Usage> days = new(StringComparer.Ordinal);
    public IReadOnlyDictionary<string, Usage> Days => days;
    public Ledger(string? file = null)
    {
        if (file == null || !File.Exists(file)) return;
        try
        {
            var data = JsonSerializer.Deserialize<Dictionary<string,Usage>>(File.ReadAllText(file), Json)
                       ?? throw new JsonException();
            foreach (var entry in data) days[entry.Key] = entry.Value;
        }
        catch (JsonException)
        {
            File.Move(file, Path.ChangeExtension(file, $"damaged-{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}.json"));
        }
    }
    private static string Day(DateTimeOffset date, TimeZoneInfo? zone) =>
        TimeZoneInfo.ConvertTime(date, zone ?? TimeZoneInfo.Local).ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
    public void Add(Usage usage, DateTimeOffset? on = null, TimeZoneInfo? zone = null)
    {
        if (usage == default) return;
        var key = Day(on ?? DateTimeOffset.Now, zone);
        days[key] = days.GetValueOrDefault(key) + usage;
    }
    public Usage Total(int? days = null, DateTimeOffset? until = null, TimeZoneInfo? zone = null)
    {
        var local = TimeZoneInfo.ConvertTime(until ?? DateTimeOffset.Now, zone ?? TimeZoneInfo.Local);
        var start = days == null ? "" : local.Date.AddDays(1 - days.Value).ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
        var end = local.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        Usage total = default;
        foreach (var (date,u) in this.days)
            if (string.CompareOrdinal(date,start)>=0 && (until == null || string.CompareOrdinal(date,end)<=0)) total += u;
        return total;
    }
    public void Write(string file) => AtomicText.Write(file, JsonSerializer.Serialize(days,Json));
}

internal static class AtomicText
{
    public static void Write(string path, string text)
    {
        string file = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, text);
            File.Move(temp, file, overwrite:true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
