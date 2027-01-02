using System.Globalization;
using System.Text;
using static VoiceDive.Core.Lang;

namespace VoiceDive.Core;

/// <summary>Pure form builders. Nothing here launches a browser, sends a message or writes a file.</summary>
public static class Page
{
    public static string CalendarFilePath { get; } = Path.Combine(Path.GetTempPath(), "VoiceDive.ics");
    private const string Feishu = "lark://applink.feishu.cn/client/calendar/event/create?";

    public static bool IsAddress(string input)
    {
        var s = input.Trim();
        return s.Length > 10 && !s.Any(char.IsWhiteSpace) &&
            Uri.TryCreate(s, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" &&
            uri.Host.Length != 0 && uri.UserInfo.Length == 0;
    }

    public static Uri? Url(string input)
    {
        var text = input.Trim().Replace("\\n", "%0A");
        var output = new StringBuilder();
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '%' && (i + 2 >= text.Length || !Uri.IsHexDigit(text[i + 1]) || !Uri.IsHexDigit(text[i + 2])))
                output.Append("%25");
            else output.Append(text[i]);
        }
        return Uri.TryCreate(output.ToString(), UriKind.Absolute, out var uri) ? uri : null;
    }

    public static string Mail(string to, string subject, string body, bool gmail)
    {
        static string Encode(string value) => Uri.EscapeDataString(value).Replace("%40", "@").Replace("%2C", ",");
        static string Header(string value) => Encode(value.ReplaceLineEndings(" "));
        return gmail
            ? $"https://mail.google.com/mail/?view=cm&fs=1&to={Header(to)}&su={Header(subject)}&body={Encode(body)}"
            : $"mailto:{Header(to)}?subject={Header(subject)}&body={Encode(body.ReplaceLineEndings("\r\n"))}";
    }

    public static DateTimeOffset? Moment(string input) => DateTimeOffset.TryParseExact(
        input.Replace('T', ' '), "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var result)
        ? result : null;

    public static string FeishuEvent(string title, DateTimeOffset from, DateTimeOffset to) =>
        $"{Feishu}startTime={from.ToUnixTimeSeconds()}&endTime={to.ToUnixTimeSeconds()}&summary={Uri.EscapeDataString(title)}";

    public static bool IsForm(string value) =>
        value.StartsWith("mailto:", StringComparison.Ordinal) ||
        value.StartsWith(Feishu, StringComparison.Ordinal) ||
        value == new Uri(CalendarFilePath).AbsoluteUri;

    public static string CalendarFile(string title, DateTimeOffset from, DateTimeOffset to)
    {
        static string Time(DateTimeOffset d) => d.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        string escaped = title.Replace("\\", "\\\\").Replace(",", "\\,").Replace(";", "\\;").ReplaceLineEndings("\\n");
        return string.Join("\r\n", "BEGIN:VCALENDAR", "VERSION:2.0", "PRODID:-//VoiceDive//EN", "BEGIN:VEVENT",
            $"UID:{Guid.NewGuid()}", $"DTSTAMP:{Time(DateTimeOffset.UtcNow)}", $"DTSTART:{Time(from)}",
            $"DTEND:{Time(to)}", $"SUMMARY:{escaped}", "END:VEVENT", "END:VCALENDAR", "");
    }

    public static string Shown(string input)
    {
        if (!Uri.TryCreate(input, UriKind.Absolute, out var uri))
            return L("打开网页 ", "Open the page ") + input[..Math.Min(60, input.Length)];
        string? Query(string key)
        {
            foreach (string field in uri.Query.TrimStart('?').Split('&'))
                if (field.StartsWith(key + "=", StringComparison.Ordinal))
                    return Uri.UnescapeDataString(field[(key.Length + 1)..]);
            return null;
        }
        if ((uri.Scheme == "mailto" || uri.Host == "mail.google.com") && (Query("su") ?? Query("subject")) is { } subject)
            return L($"写邮件“{subject}”", $"Write the mail “{subject}”");
        if (uri.AbsolutePath.EndsWith("/calendar/event/create", StringComparison.Ordinal) && Query("summary") is { } title)
            return L($"新建日程“{title}”", $"Create the event “{title}”");
        string address = uri.Host + (uri.AbsolutePath == "/" ? "" : uri.AbsolutePath);
        return L("打开网页 ", "Open the page ") + (address.Length > 48 ? address[..47] + "…" : address);
    }

    private static bool Has(string input, params string[] words) => words.Any(input.Contains);
    public static bool MakesEvent(string request) =>
        Has(request, "约", "安排", "新建", "创建", "建一个", "建个", "定一个", "定个", "订", "加一个", "加个")
        && Has(request, "会", "日程") && request.Any(c => char.IsNumber(c) || "一二两三四五六七八九十".Contains(c))
        && Has(request, "点", ":", "：")
        || request.Says("schedule", "book", "set up", "create", "add")
        && request.Says("meeting", "event", "call", "appointment") && request.Any(char.IsNumber);

    public static bool WantsNewest(string request) =>
        Has(request, "最新", "最近", "刚发", "刚更") && Has(request, "视频", "期", "集", "文章", "帖", "动态", "节目", "投稿", "作品")
        || request.Says("latest", "newest", "most recent") && request.Says("video", "episode", "post", "article", "upload", "show");

    public static bool WritesMail(string request) =>
        Has(request, "邮件", "封信") && Has(request, "写", "起草", "拟") && !Has(request, "点", "按", "回复")
        || request.Says("write", "draft", "compose") && request.Says("email", "e-mail", "mail", "e mail")
        && !request.Says("click", "press", "reply");

    public static bool IsAddressBar(string name) =>
        Has(name, "地址和搜索栏", "地址栏", "智能搜索", "搜索或输入网", "网址") ||
        name.Says("address bar", "address and search bar", "search or enter address", "smart search field", "search or enter website name");

    public static bool MeansAddressBar(string request) =>
        Has(request, "地址栏", "网址", "搜索栏", "搜索框") || request.Says("address", "address bar", "url", "search bar", "search field");
}
