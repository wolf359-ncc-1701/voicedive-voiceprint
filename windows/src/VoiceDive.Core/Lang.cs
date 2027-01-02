using System.Globalization;
using System.Text.RegularExpressions;

namespace VoiceDive.Core;

public enum Language { Zh, En }
public static class Lang
{
    private static readonly AsyncLocal<Language?> Forced = new();
    private static volatile Language _chosen = Language.Zh;
    public static Language Current { get => Forced.Value ?? _chosen; set => _chosen = value; }
    public static Language? Override { get => Forced.Value; set => Forced.Value = value; }
    public static Language SystemLanguage(params string[] preferred) =>
        (preferred.FirstOrDefault() ?? CultureInfo.CurrentUICulture.Name).StartsWith("zh", StringComparison.OrdinalIgnoreCase)
            ? Language.Zh : Language.En;
    public static string Name(this Language lang) => lang == Language.Zh ? "中文" : "English";
    public static string Speech(this Language lang, params string[] preferred) => lang == Language.Zh ? "zh-CN" :
        preferred.FirstOrDefault(s => s.Length == 5 && s.StartsWith("en-", StringComparison.OrdinalIgnoreCase)) ?? "en-US";
    public static string L(string zh, string en) => Current == Language.Zh ? zh : en;
    public static bool IsEastAsian(this string s) => s.Any(c => c > 0x2e80);
    public static bool Says(this string s, params string[] words) =>
        words.Length > 0 && Regex.IsMatch(s, @"\b(?:" + string.Join("|", words.Select(Regex.Escape)) + @")\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));
}

public static class Punctuation
{
    public static string Tidy(string s)
    {
        if (s.Length > 0 && char.IsAsciiLetterLower(s[0])) s = char.ToUpperInvariant(s[0]) + s[1..];
        if (!s.Contains("..") && !s.Contains("?.") && !s.Contains(",.")) return s;
        s = Regex.Replace(s, @"[.?!,]*\.{2,}\s*(?=[a-z])", " ");
        s = Regex.Replace(s, @"[.,]*\.{2,}", ".");
        return Regex.Replace(s, @"([?!])\.+", "$1");
    }
}
