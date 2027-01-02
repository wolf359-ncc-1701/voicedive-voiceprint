using System.Text;
using System.Text.RegularExpressions;
using static VoiceDive.Core.Lang;

namespace VoiceDive.Core;

/// <summary>Local, verbatim message routing. Never use a sound-alike to guess a terminal or a person.</summary>
public static class Relay
{
    public sealed record Message(string? Agent, string Text);
    public sealed record AgentInfo(string Name, IReadOnlyList<string> Heard);
    public static IReadOnlyList<AgentInfo> Agents { get; } = [
        new("Claude Code", ["claudecode", "cloudcode", "clockcode", "cloco", "克劳德code", "克劳德扣的"]),
        new("Grok Bot", ["grokbot"]),
        new("Grok Build", ["grokbuild"]),
        new("GitHub Copilot", ["githubcopilot", "copilot"]),
        new("Gemini CLI", ["geminicli"]),
        new("Claude", ["claude", "claud", "cloud", "clock", "clod", "clo", "克劳德", "克洛德", "克劳的", "克劳", "可劳德"]),
        new("Codex", ["codex", "codecs", "codes", "todex", "科德克斯", "扣德克斯", "寇德克斯"]),
        new("ChatGPT", ["chatgpt", "chadgpt", "gpt"]),
        new("Cursor", ["cursor", "克瑟", "科瑟"]),
        new("Gemini", ["gemini", "杰米尼", "杰米奈"]),
        new("Grok", ["grok", "grow", "格罗克", "古罗克"]),
        new("Kimi", ["kimi"]),
        new("豆包", ["豆包", "豆糕"]),
        new("DeepSeek", ["deepseek", "deep", "深度求索"]),
        new("通义千问", ["通义千问", "千问", "通义", "qwen"]),
        new("腾讯元宝", ["腾讯元宝", "元宝"]),
        new("Perplexity", ["perplexity"]),
        new("Windsurf", ["windsurf"]),
        new("Trae", ["trae"]),
        new("Antigravity", ["antigravity"]),
        new("Kiro", ["kiro"]),
        new("OpenCode", ["opencode"]),
        new("Manus", ["manus"]),
        new("Orca", ["orca"]),
        new("Warp", ["warp"]),
        new("Zed", ["zed"]),
    ];
    private static readonly Dictionary<string, string[]> English = new()
    {
        ["Claude Code"] = ["cloudcode", "clodcode", "clawedcode"],
        ["Claude"] = ["claud", "clod", "cloud", "clawed", "clode"],
        ["Codex"] = ["codecs", "kodex", "goldex", "godex", "godecs", "goldexs"],
        ["ChatGPT"] = ["chadgpt", "gpt"],
        ["Grok"] = ["grock", "groc"],
        ["Grok Bot"] = ["grockbot", "grokbob", "grockbob", "grockbach", "grokbach", "grockback", "grokbought", "grockbought", "growbot", "grogbot", "grockbut", "grokbut", "grokbat", "grockbat", "grockbop", "grokbop"],
        ["Grok Build"] = ["grockbuild", "grokbuilt", "grockbuilt", "grokbill", "growbuild", "gropbild"],
        ["Gemini"] = ["jemini", "geminy", "jemmyandi", "gemmini"],
        ["GitHub Copilot"] = ["copilot"],
        ["豆包"] = ["doubao"],
        ["通义千问"] = ["qwen", "tongyi"],
        ["腾讯元宝"] = ["yuanbao"],
        ["Kimi"] = ["kimmy"],
    };
    private static readonly HashSet<string> Browsers = new(StringComparer.OrdinalIgnoreCase)
        { "msedge","chrome","firefox","brave","vivaldi","opera","arc","dia","atlas","browser","360chrome" };
    public static string Shown(string name) => L(name, name switch
        { "豆包" => "Doubao", "通义千问" => "Qwen", "腾讯元宝" => "Yuanbao", _ => name });
    public static string Plain(string s) => new string(s.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
    private static string Squeeze(string s) => new string(s.Where(c => c != '-' && !char.IsWhiteSpace(c)).ToArray()).ToLowerInvariant();
    public static string? Agent(string name)
    {
        var t = Squeeze(name);
        return Agents.FirstOrDefault(a => t.StartsWith(Squeeze(a.Name),StringComparison.Ordinal) || a.Heard.Contains(t))?.Name;
    }
    public static bool IsTerminal(string bundleId) => Gate.IsTerminal(bundleId);
    public static bool IsAgent(string app, string title, string bundleId)
    {
        if (IsTerminal(bundleId) || Agent(app) != null) return true;
        string process = bundleId.Replace('\\','/').Split('/')[^1];
        if (process.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) process = process[..^4];
        return Browsers.Contains(process) && Agents.Any(a => a.Name.Length > 3 &&
            title.Contains(a.Name, StringComparison.OrdinalIgnoreCase));
    }

    private static string? Grok(string name)
    {
        string t = Squeeze(name);
        const string zh = "(?:格|古|哥|葛)(?:罗|洛|落|萝)(?:克|可|科)?";
        string latin = t == name.ToLowerInvariant() ? "gr[ou]+[ckgptwx]{0,3}" : "gr[ou]+w?[ckgx]{1,3}";
        string stem = "^(?:" + latin + "|" + zh + ")";
        if (Regex.IsMatch(t,stem + "(?:b(?:ui|ue|i|u)l+[dt]?s?|(?:比|必|碧|毕)(?:尔|而|欧)?(?:德|的|得))$")) return "Grok Build";
        if (Regex.IsMatch(t,stem + "(?:b[aeou]+(?:gh)?[tpbkdc]{0,2}h?|(?:波|伯|博|勃|巴|鲍)(?:特|的|得))$")) return "Grok Bot";
        return null;
    }
    public static string Tidy(string s)
    {
        if (!s.IsEastAsian()) return s;
        return Regex.Replace(s, @"[A-Za-z]+(?:[ -][A-Za-z]+){0,2}|[格古哥葛][罗洛落萝][克可科]?\s*(?:[A-Za-z]+|[波伯博勃巴鲍比必碧毕][尔而欧]?[特的得德])", m =>
        {
            var words = Regex.Matches(m.Value, "[^ -]+");
            for (int i=0; i<words.Count; ++i)
                for (int j=words.Count-1; j>=i; --j)
                {
                    int start = words[i].Index, end = words[j].Index + words[j].Length;
                    if (Grok(m.Value[start..end]) is { } name) return m.Value[..start] + name + m.Value[end..];
                }
            return m.Value;
        });
    }
    public static string? Known(string name)
    {
        var t = Squeeze(name);
        return Grok(name) ?? Agents.FirstOrDefault(a => Squeeze(a.Name) == t ||
            English.GetValueOrDefault(a.Name)?.Contains(t) == true || Current == Language.Zh && a.Heard.Contains(t))?.Name;
    }
    public static string Meant(string chosen,string goal,IReadOnlyList<string> apps)
    {
        static string First(string s) => s.ToLowerInvariant().Split(' ',StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        string f = First(chosen);
        if (f.Length <= 2) return chosen;
        string g = goal.ToLowerInvariant().Split('\0')[0];
        bool Said(string n)
        {
            var name = string.Join(@"[\s-]*", n.ToLowerInvariant().Split(' ',StringSplitOptions.RemoveEmptyEntries).Select(Regex.Escape));
            string left = Regex.Replace(g,@"(?:不是|不要|不用|不等于|别|没让你|not|don['’]t)\s*(?:打开|开|切到|用|open|use)?\s*(?:the\s+)?" + name + "(?![a-z])","");
            return Regex.IsMatch(left,"(?<![a-z])" + name + "(?![a-z])");
        }
        if (Said(chosen)) return chosen;
        return apps.Where(a => a != chosen && First(a) == f && Said(a)).MaxBy(a => a.Length) ?? chosen;
    }

    private const string Mark = @"[，,：:、\s]*", Saying = "(?:说一声|说一下|说一句|说|讲|发一句|发消息说|发消息)";
    private static Regex Form(string pattern) => new(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(300));
    private static string Pattern(IEnumerable<string> names) => string.Join("|", names.Distinct().OrderByDescending(n => n.Length)
        .Select(n => string.Join(@"[\s-]*",n.Select(c => Regex.Escape(c.ToString()))) + (char.IsAscii(n[^1]) ? "(?![A-Za-z])" : "")));
    private static readonly Regex[] ChineseForms = BuildChinese(false);
    private static readonly Regex[] ForeignForms = BuildChinese(true);
    private static Regex[] BuildChinese(bool foreign)
    {
        const string polite = "^(?:请|麻烦|帮我|替我|给我|你|去|再|那|然后)*";
        string prefix = foreign ? "^(?:请|麻烦|帮我|替我|你|再)*" : polite;
        string names = foreign ? "" : @"\s*(" + Pattern(Agents.SelectMany(a => a.Heard.Prepend(Squeeze(a.Name)))) + "|他|她|它)";
        string to = foreign ? @"\s*([A-Za-z][A-Za-z .'-]{1,15}?)" : names;
        string tell = foreign ? @"\s*([A-Za-z][A-Za-z.'-]{1,15})(?![A-Za-z])" : names;
        return [Form(prefix + "(?:跟|和|对|给|向)" + to + Mark + Saying + Mark + "(.+)$"),
            Form(prefix + (foreign ? "(?:让|叫|告诉|通知|转告|问一下|问问|问下|问)" : "(?:让|叫|请|告诉|通知|转告|问一下|问问|问下|问)") +
                tell + Mark + "(?:" + Saying + "[，,：:、]+)?" + Mark + "(.+)$")];
    }
    private static readonly (Regex Re,int Name,int Text)[] EnglishForms = BuildEnglish();
    private static (Regex,int,int)[] BuildEnglish()
    {
        string known = Pattern(Agents.SelectMany(a => (a.Name.IsEastAsian() ? Array.Empty<string>() : [Squeeze(a.Name)])
            .Concat(English.GetValueOrDefault(a.Name) ?? [])));
        const string p = @"^(?:(?:please|now|then|and|can you|could you|would you|go)[\s,]+)*";
        string name = "(" + known + "|it)";
        return [(Form(p + @"(?:tell|ask|message)\s+" + name + @"(?:[\s,:]+(?:to|that)\s+|[\s,:]+)(.+)$"), 1, 2),
            (Form("^(" + known + @")\s+to\s+(.+)$"),1,2),
            (Form(p + @"let\s+" + name + @"\s+know[\s,:]+(?:that\s+)?(.+)$"),1,2),
            (Form(p + @"say[\s,:]+(.+?)\s+to\s+" + name + @"[.!?]?$"),2,1)];
    }

    private static readonly string[] Guessable =
        ["Claude","Codex","ChatGPT","Cursor","Gemini","Grok","Kimi","DeepSeek","Perplexity","Windsurf"];
    private static readonly string[] People = ["claudia","claudio","clyde","claudie","cloe","chloe"];
    private static string Sound(string s)
    {
        string t = new(s.ToLowerInvariant().Where(char.IsAsciiLetter).ToArray());
        foreach (var (a,b) in new[] {("ph","f"),("ck","k"),("ch","C"),("ge","je"),("gi","ji"),("ce","se"),
            ("ci","si"),("c","k"),("C","c"),("q","k"),("x","ks"),("z","s"),("sh","s")}) t = t.Replace(a,b);
        StringBuilder result = new();
        foreach (char c in t)
            if (result.Length == 0 || !"aeiouywh".Contains(c) && result[^1] != c) result.Append(c);
        if (result.Length > 0 && result[^1] == 'd') result[^1] = 't';
        return result.ToString();
    }
    private static string? Guess(string heard,Func<string,bool>? reachable)
    {
        if (reachable == null || People.Contains(heard,StringComparer.OrdinalIgnoreCase)) return null;
        string h = Sound(heard);
        if (h.Length < 2 || h.Length == 2 && !"aeiy".Contains(char.ToLowerInvariant(heard[^1]))) return null;
        var same = Guessable.Where(n => Sound(n) == h && reachable(n)).Take(2).ToList();
        return same.Count == 1 ? same[0] : null;
    }
    public static Message? Match(string heard,bool front,Func<string,bool>? reachable = null,Func<string,bool>? taken = null)
    {
        string s = heard.Trim();
        if (s.Length > 8192) return null;
        try
        {
            foreach (Regex form in ChineseForms)
            {
                var m = form.Match(s);
                if (!m.Success) continue;
                string name = Squeeze(m.Groups[1].Value), body = m.Groups[2].Value.Trim('，',',','：',':','、',' ');
                if (Reflex.Normalize(body).Length == 0) return null;
                if (name is "他" or "她" or "它") return front ? new(null,body) : null;
                var agent = Agents.FirstOrDefault(a => Squeeze(a.Name) == name || a.Heard.Contains(name));
                return agent == null ? null : new(agent.Name,body);
            }
            if (!s.IsEastAsian() || Regex.IsMatch(s,@"^\s*(?:please|tell|ask|let|say|message|can|could)\b",RegexOptions.IgnoreCase))
            {
                foreach (var (form,n,t) in EnglishForms)
                {
                    var m = form.Match(s);
                    if (!m.Success) continue;
                    string name = Squeeze(m.Groups[n].Value), body = m.Groups[t].Value.Trim(',',':',' ');
                    if (Reflex.Normalize(body).Length == 0) return null;
                    if (name == "it") return front ? new(null,body) : null;
                    var agent = Agents.FirstOrDefault(a => Squeeze(a.Name) == name ||
                        English.GetValueOrDefault(a.Name)?.Contains(name) == true);
                    return agent == null ? null : new(agent.Name,body);
                }
                return null;
            }
            foreach (Regex form in ForeignForms)
            {
                var m = form.Match(s);
                if (!m.Success) continue;
                string name = m.Groups[1].Value, body = m.Groups[2].Value.Trim('，',',','：',':','、',' ');
                if (Reflex.Normalize(body).Length > 0 && taken?.Invoke(name) != true && Guess(name,reachable) is { } a)
                    return new(a,body);
            }
            return null;
        }
        catch (RegexMatchTimeoutException) { return null; }
    }
}
