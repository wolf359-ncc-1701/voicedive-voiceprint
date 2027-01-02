using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using TinyPinyin;
using static VoiceDive.Core.Lang;

namespace VoiceDive.Core;

/// <summary>Editable Markdown. Keep arbitrary notes intact, exposing only recognized non-sensitive bullets.</summary>
public sealed class Notebook
{
    public sealed record Word(string Heard, string Means);
    public string Text { get; private set; }
    public IReadOnlyList<Word> Words { get; private set; } = [];
    public IReadOnlyList<string> Facts { get; private set; } = [];
    public string? Ack { get; private set; }
    public double? Pause { get; private set; }
    private string[][] sounds = [];
    private readonly string newline;
    public static string DefaultPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "VoiceDive", "记忆.md");
    public static string Blank => L("""
        # VoiceDive 的记忆

        这份文档可以直接改，保存后下一句话就生效。说“记住……”会往这里加一条，说“忘掉……”会删掉一条。
        每次请教模型时，这里的内容会一起发过去，所以不要写密码。

        ## 常用词（听到的 = 正确写法）

        ## 记住的事

        """, """
        # VoiceDive’s memory

        You can edit this document. Changes take effect with your next sentence. Say “Remember …” to add a line and “Forget …” to remove one.
        Everything here is sent along whenever a model is asked, so do not write passwords in it.

        ## Words (heard = correct)

        ## Things to remember

        """);
    public Notebook(string? text = null)
    {
        Text = text ?? Blank;
        newline = Text.Contains("\r\n") ? "\r\n" : "\n";
        Parse();
    }
    public static Notebook Load(string? path = null)
    {
        path ??= DefaultPath;
        return new(File.Exists(path) ? File.ReadAllText(path) : null);
    }
    public void Save(string? path = null) => AtomicText.Write(path ?? DefaultPath,Text);

    private static bool Short(string s) => s.Length > 0 && s.Length <= (s.IsEastAsian() ? 12 : 30);
    private static bool SingleLine(string s) => s.IndexOfAny(['\n','\r','\0','\u2028','\u2029']) < 0;
    private static string? Bullet(string line)
    {
        string l = line.Trim();
        if (!l.StartsWith("- ") && !l.StartsWith("* ") && !l.StartsWith('—') && !l.StartsWith('–') && !l.StartsWith('•')) return null;
        string b = l.TrimStart('-','*','—','–','•').Trim();
        return b.Length > 0 ? b : null;
    }
    private static Word? ReadWord(string b)
    {
        string[] p = b.Replace('＝','=').Split('=',StringSplitOptions.TrimEntries);
        return p.Length == 2 && Short(p[0]) && p[1].Length is >0 and <=40 ? new(p[0],p[1]) : null;
    }
    private static string? After(string s,params string[] prefixes) =>
        prefixes.FirstOrDefault(p => s.StartsWith(p,StringComparison.Ordinal)) is { } p ? s[p.Length..].Trim() : null;
    private static string? AfterAck(string b) => After(b,"应声：","应声:","Acknowledge with:");
    private static bool Vague(string a) => a.ToLowerInvariant().Trim(Reflex.Punctuation.ToCharArray()) is
        "话" or "说话" or "句话" or "一句话" or "一句" or "一声" or "一下" or "一遍" or "出来" or "什么" or "语音" or "声音" or "出声"
        or "回复" or "回话" or "我" or "给我听" or "something" or "out loud" or "a word";
    private static string? AckLine(string b) => AfterAck(b) is { } a && Short(a) && !Vague(a) ? a : null;
    private static string? AckRule(string s) => Groups(s,@"^(?:以后|每次|你|请|记住|，|,|\s)*(?:收到|听到|接到|听见)[^「“""『]{0,16}?(?:回复|回答|回应|应声|回话|说|答|应)(?:我|一声|一句|道)?[：:，,\s]*[「“""『]([^」”""』]{1,12})[」”""』](?:就行|即可)?[。.！!]?$")?[1].Value is { } a && Short(a) && !Vague(a) ? a : null;
    private static double? PauseLine(string b)
    {
        if (After(b,"停顿：","停顿:","Pause:") is not { } rest) return null;
        string digits = new(rest.Where(c => char.IsAsciiDigit(c) || c == '.').ToArray());
        return double.TryParse(digits,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var d) ? Math.Clamp(d,.4,3) : null;
    }

    private IEnumerable<string> Lines() => Text.ReplaceLineEndings("\n").Split('\n');
    private void Parse()
    {
        List<Word> words = [];
        List<string> facts = [];
        string? rule = null;
        Ack = null;
        Pause = null;
        foreach (string line in Lines())
        {
            if (Bullet(line) is not { } b || IsSecret(b)) continue;
            if (AckLine(b) is { } a) Ack = a;
            else if (AckRule(b) is { } r) rule = r;
            else if (AfterAck(b) is { } raw && Vague(raw)) continue;
            else if (PauseLine(b) is { } p) Pause = p;
            else if (ReadWord(b) is { } word) words.Add(word);
            else facts.Add(b);
        }
        Ack ??= rule;
        Words = words.OrderByDescending(w => w.Heard.Length).ToArray();
        Facts = facts;
        sounds = Words.Select(w => Sounds(w.Heard)).ToArray();
    }
    private static readonly string[] Secrets = ["密码","口令","验证码","密钥","私钥","银行卡号","password","passcode","api key",
        "apikey","api_key","api-key","secret","token","pin code","card number"];
    public static bool IsSecret(string s) => Secrets.Any(p => s.Contains(p,StringComparison.OrdinalIgnoreCase));

    private void Insert(string line,string zh,string en)
    {
        var lines = Lines().ToList();
        int h = lines.FindIndex(l => l.StartsWith("##") && (l.Contains(zh) || l.Contains(en)));
        if (h >= 0)
        {
            int at = h + 1;
            for (int i=at; i<lines.Count && !lines[i].StartsWith('#'); ++i)
                if (!string.IsNullOrWhiteSpace(lines[i])) at = i+1;
            lines.Insert(at,"- " + line);
        }
        else lines.AddRange(["", "## " + L(zh,en), "- " + line]);
        Text = string.Join(newline,lines);
        Parse();
    }
    private void Drop(Func<string,bool> match)
    {
        Text = string.Join(newline,Lines().Where(l => Bullet(l) is not { } b || !match(b)));
        Parse();
    }
    public bool Learn(Word w)
    {
        string entry = $"{w.Heard} = {w.Means}";
        if (!SingleLine(entry) || ReadWord(entry) != w || IsSecret(w.Heard + w.Means) || IsSecret(entry)) return false;
        Drop(b => ReadWord(b)?.Heard == w.Heard);
        Insert(entry,"常用词","Words");
        return true;
    }
    public bool Wait(double seconds)
    {
        if (!double.IsFinite(seconds)) return false;
        Drop(b => PauseLine(b) != null);
        string amount = Math.Clamp(seconds,.4,3).ToString("F1",CultureInfo.InvariantCulture);
        Insert(L($"停顿：{amount} 秒",$"Pause: {amount} s"),"说话方式","Manner");
        return true;
    }
    public bool Answer(string a)
    {
        if (!SingleLine(a) || AckLine("应声：" + a) != a || IsSecret(a)) return false;
        Drop(b => AfterAck(b) != null || AckRule(b) != null);
        Insert(L("应声：" + a,"Acknowledge with: " + a),"说话方式","Manner");
        return true;
    }
    public bool Remember(string fact)
    {
        string f = fact.ReplaceLineEndings(" ").Trim();
        if (f.Length is 0 or >200 || IsSecret(f) || !SingleLine(f)) return false;
        if (ReadWord(f) is { } w) return Learn(w);
        if ((AckLine(f) ?? AckRule(f)) is { } a) return Answer(a);
        if (!Facts.Contains(f)) Insert(f,"记住的事","Things to remember");
        return true;
    }
    public string? Forget(string about)
    {
        if (string.IsNullOrWhiteSpace(about)) return null;
        var g = Candidates.Bigrams(about);
        string? best = null;
        double top = 0;
        foreach (var text in Words.Select(w => $"{w.Heard} = {w.Means}").Concat(Facts))
        {
            var t = Candidates.Bigrams(text);
            double score = text.Contains(about,StringComparison.OrdinalIgnoreCase) || about.Contains(text,StringComparison.OrdinalIgnoreCase)
                ? 2 : (double)g.Intersect(t).Count()/Math.Max(1,Math.Min(g.Count,t.Count));
            if (score > top) { top=score; best=text; }
        }
        if (best == null || top < .5) return null;
        Word? w = ReadWord(best);
        Drop(b => b == best || w != null && ReadWord(b) == w);
        return best;
    }

    public static bool IsAsked(string s) =>
        new[] {"记住","记着","记得","记一下","记下","别忘","以后","下次","忘掉","忘了","忘记","别记","不用记","改成","改说","换成","应声","=","＝"}.Any(s.Contains)
        || s.Says("remember","forget","from now on","next time","keep in mind","note that","instead of","always","never","change","acknowledge","when I say");
    public static bool IsDirect(string s)
    {
        var t=Reflex.Normalize(s);
        return new[] {"记住","你记","你要记","你给我记","别忘了","忘掉","你忘掉","不用记","别记","remember","forget","dontforget","keepinmind"}.Any(t.StartsWith)
            || new[] {"记住","记着","忘掉"}.Any(t.EndsWith);
    }
    private static GroupCollection? Groups(string s,string pattern,RegexOptions options = RegexOptions.None)
    {
        if (s.Length > 1024) return null;
        try
        {
            var m = Regex.Match(s,pattern,options | RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(150));
            return m.Success ? m.Groups : null;
        }
        catch (RegexMatchTimeoutException) { return null; }
    }
    private static GroupCollection? Pieces(string s,params string[] patterns)
    {
        foreach (var p in patterns) if (Groups(s,p,RegexOptions.IgnoreCase) is { } groups) return groups;
        return null;
    }
    public static Word? Taught(string s)
    {
        if (!s.IsEastAsian())
        {
            var t = Pieces(s,@"^(?:please\s+)?(?:remember[,.:]*\s+(?:that\s+)?)?when(?:ever)? i say\s+(?:open\s+)?[“""]?(.{1,30}?)[”""]?[,.;]*\s+(?:please\s+|you\s+|just\s+)*(?:i mean|it means|that means|write|open|launch|start)\s+[“""]?(.{1,30}?)[”""]?[.!]?$",
                @"^(?:please\s+)?remember[,:]?\s+(?:that\s+)?[“""]?(.{1,30}?)[”""]?\s+(?:means|is spelled|is written|stands for)\s+[“""]?(.{1,30}?)[”""]?[.!]?$", @"^[“""]?(.{1,30}?)[”""]?\s*[=＝]\s*[“""]?(.{1,30}?)[”""]?[.!]?$");
            return t?.Count == 3 ? new(t[1].Value.Trim(),t[2].Value.Trim()) : null;
        }
        var g = Groups(s,@"^(?:请|你|要|帮我|给我)*(记住|记一下|记下|记着)?[，,:：\s]*[“""]?([^=＝，,]{1,28}?)[”""]?[，,\s]*(?:那?就|我?(?:其实|指|说|要|想)的|意思|打开的|要打开的|你|应该|要|去|给我)*(=|＝|等于|就是|是指|指的是|是|打开|写成|写作)\s*(?:打开|启动)?\s*[“""]?([A-Za-z][A-Za-z0-9 .+\-]{0,39}?)[”""]?[。.！!]?$");
        if (g == null) return null;
        string how = g[3].Value, right = g[4].Value, left = g[2].Value;
        if (left.TrimEnd().EndsWith('不')) return null;
        bool explained = false;
        if (Groups(left,@"^((?:以后|下次|每次|当|如果|只要|要是)*)((?:我(?:再|要是|如果)?(?:用?语音)?(?:对你|跟你)?(?:说的|说|让你|叫你|要你|喊的|喊|讲的|讲|念的|念|提到)+)?)(?:去|帮我|给我)*(打开|启动|切换到|切到|开启)?[“""]?") is { } prefix)
        {
            explained = prefix[2].Length != 0;
            if (explained || prefix[1].Length != 0 || prefix[3].Success) left = left[prefix[0].Length..];
        }
        foreach (string end in new[]{"的时候","的时","时候","时","的话","这个词"})
            if (left.EndsWith(end,StringComparison.Ordinal) && left.Length > end.Length) { left = left[..^end.Length]; break; }
        left = left.Trim('“','”','"',' ');
        if (!(g[1].Success || how is "=" or "＝" || explained && s.Contains("以后")) || how == "打开" && !explained ||
            !left.IsEastAsian() || !Short(left) || "我你的这那".Contains(left[0])) return null;
        return new(left,right);
    }
    public static (string First,string Second)? Different(string s)
    {
        const string name = @"([A-Za-z](?:[A-Za-z0-9.+]*[A-Za-z0-9+])?(?: (?:[A-Za-z0-9.+]*[A-Za-z0-9+])){0,2}?)";
        var g = Pieces(s,@"^(?:请|你|要|给我|记住|记着|，|,|：|:|\s)*" + name + @"\s*(?:不是|不等于|≠|并不是|可不是)\s*" + name + @"[，,。.！!\s]*(?:别|不要|不能)?(?:再)?(?:打开错|开错|弄错|弄混|搞错|搞混|混)?了?[。.！!]?$",
            @"(?i)^(?:please\s+)?(?:remember[,:]?\s+(?:that\s+)?)?" + name + @"\s+(?:is not|isn['’]t|does not mean|doesn['’]t mean)\s+" + name + "[.!]?$");
        return g != null && !g[1].Value.Equals(g[2].Value,StringComparison.OrdinalIgnoreCase) ?
            (g[1].Value,g[2].Value) : null;
    }
    public bool KeepApart(string a,string b)
    {
        if (!SingleLine(a + b) || IsSecret(a) || IsSecret(b) || a.Equals(b,StringComparison.OrdinalIgnoreCase)) return false;
        HashSet<string> pair = new(StringComparer.OrdinalIgnoreCase) {a,b};
        Drop(line => ReadWord(line) is { } w && pair.SetEquals([w.Heard,w.Means]));
        return Facts.Any(f => pair.All(n => f.Contains(n,StringComparison.OrdinalIgnoreCase))) ||
            Remember(L($"{a} 和 {b} 是两个应用，不能弄混",$"{a} and {b} are two different apps"));
    }

    public static string UsualAck => L("奴才遵旨","As you wish");
    public static IReadOnlyList<string> Acks => Current == Language.Zh ?
        [UsualAck,"好的老板","遵命，董事长","收到","好"] : [UsualAck,"Yes, boss","Aye aye, captain","On it","OK"];
    public static string? AckTaught(string s,string? now = null)
    {
        string names = Regex.Escape(UsualAck) + (string.IsNullOrEmpty(now) ? "" : "|" + Regex.Escape(now));
        if (!s.IsEastAsian())
        {
            string ok = @"[“""]?(?:" + "ok|okay|" + names + @")[”""]?";
            const string lead = @"^(?:please\s+|from now on,?\s+|remember to\s+)*";
            return Pieces(s,lead + @"say\s+[“""]?(.{1,30}?)[”""]?\s+instead of\s+(?:saying\s+)?" + ok + @"[.!]?$",
                lead + @"(?:instead of|don['’]t say)\s+(?:saying\s+)?" + ok + @",?\s+say\s+[“""]?(.{1,30}?)[”""]?[.!]?$",
                lead + @"(?:change|replace)\s+" + ok + @"\s+(?:to|with)\s+[“""]?(.{1,30}?)[”""]?[.!]?$",
                lead + @"acknowledge\s+(?:me\s+)?with[,.:]?\s+[“""]?(.{1,30}?)[”""]?[.!]?$",
                @"^(?:please\s+)?from now on[,.]?\s+(?:please\s+)?(?:(?:always\s+)?(?:answer|reply|respond)\s+(?:me\s+)?with|say)[,.:]?\s+[“""]?(.{1,30}?)[”""]?[.!]?$")?[1].Value.Trim();
        }
        string old = "好的?|" + names;
        string? ack = AckRule(s) ?? Groups(s,@"^(?:记住|以后|你|请|，|,|\s)*(?:(?:把|将)?(?:应声|语音回复|回话|回应)(?:用语|的时候|时|的话)?[^改换说]{0,6}|(?:把|别说|不要说|不要再说)[“""]?(?:" + old + @")[”""]?[，,\s]*)(?:都|就|要)*(?:改成|换成|改为|换为|改说|说成|说)[：:\s]*[“""「]?([^“”""「」。！!]{1,12})[”""」]?[。！!]?$")?[1].Value.Trim();
        return ack != null && !Vague(ack) ? ack : null;
    }
    public static int Patience(string s)
    {
        string t = Reflex.Normalize(s);
        if (t.Length > (s.IsEastAsian() ? 14 : 30)) return 0;
        if (new[]{"抢话","插嘴","等我说完","等我讲完","多等一会","多等我一会","慢点回","letmefinish","dontinterrupt",
            "stopinterrupting","dontcutmeoff","waituntilimdone","waittillimdone"}.Any(t.Contains)) return 1;
        return new[]{"反应快一点","反应快点","回得快一点","不用等那么久","别等那么久","respondfaster","answerfaster",
            "replyfaster","dontwaitsolong"}.Any(t.Contains) ? -1 : 0;
    }
    public Word? NamedToForget(string s)
    {
        string t = Reflex.Normalize(s);
        var p = new[]{"忘掉","你忘掉","不用记","别记","把","forgetabout","forget"}.FirstOrDefault(t.StartsWith);
        if (p == null) return null;
        string x = t[p.Length..];
        if (p == "把")
        {
            if (!x.EndsWith("忘掉",StringComparison.Ordinal)) return null;
            x = x[..^2];
        }
        return Words.FirstOrDefault(w => Reflex.Normalize(w.Heard) == x || Reflex.Normalize(w.Means) == x);
    }
    public static bool ClaimsChange(string s) =>
        new[]{"记住了","已记住","记下了","记好了","忘掉了","忘了","已经忘","已忘","删掉了","已删除"}.Any(s.Contains)
        || s.Says("remembered","I’ll remember","I'll remember","I will remember","noted","forgotten","I forgot","removed","saved");

    private static string[] Sounds(string s)
    {
        return s.Select(c =>
        {
            if (!PinyinHelper.IsChinese(c)) return char.ToLowerInvariant(c).ToString();
            return PinyinHelper.GetPinyin(c).ToLowerInvariant().Replace("zh","z").Replace("ch","c").Replace("sh","s")
                .Replace("ang","an").Replace("eng","en").Replace("ing","in");
        }).ToArray();
    }
    public string Correct(string s)
    {
        if (s.Length == 0 || Words.Count == 0) return s;
        string result = s;
        for (int n=0; n<Words.Count; ++n)
        {
            var w = Words[n];
            result = w.Heard.IsEastAsian() ? result.Replace(w.Heard,w.Means,StringComparison.OrdinalIgnoreCase) :
                Regex.Replace(result,"(?<![A-Za-z0-9])" + Regex.Escape(w.Heard) + "(?![A-Za-z0-9])",
                    _ => w.Means,RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (w.Heard.Length < 2 || !w.Heard.All(PinyinHelper.IsChinese)) continue;
            result = CorrectSounds(result,sounds[n],w.Means);
        }
        return result;
    }

    // Scan only the input, never the text just substituted (it might itself be a homophone).
    private static string CorrectSounds(string s,string[] want,string replacement)
    {
        var have = Sounds(s);
        HashSet<int>? edges = null;
        StringBuilder? changed = null;
        int consumed = 0;
        for (int i=0; i+want.Length<=have.Length; ++i)
        {
            int off = 0;
            bool ok = true;
            for (int j=0; j<want.Length; ++j)
            {
                if (have[i+j] == want[j]) continue;
                if (++off > 1 || want.Length < 3 || have[i+j].Length < 2 || have[i+j][0] != want[j][0])
                { ok = false; break; }
            }
            if (!ok) continue;
            edges ??= WordEdges.Find(s);
            int end = i + want.Length;
            if (!edges.Contains(i) || !edges.Contains(end)) continue;
            changed ??= new();
            changed.Append(s,consumed,i-consumed).Append(replacement);
            consumed = end;
            i = end-1;
        }
        return changed?.Append(s,consumed,s.Length-consumed).ToString() ?? s;
    }

    /// <summary>Windows ships the ICU word-break dictionary. Keep its UTF-16 buffer pinned for the entire iterator.</summary>
    private static class WordEdges
    {
        [DllImport("icu.dll",EntryPoint="ubrk_open",ExactSpelling=true,CallingConvention=CallingConvention.Cdecl)]
        private static extern nint Open(int kind,[MarshalAs(UnmanagedType.LPStr)] string locale,nint text,int length,ref int error);
        [DllImport("icu.dll",EntryPoint="ubrk_next",ExactSpelling=true,CallingConvention=CallingConvention.Cdecl)]
        private static extern int Next(nint iterator);
        [DllImport("icu.dll",EntryPoint="ubrk_close",ExactSpelling=true,CallingConvention=CallingConvention.Cdecl)]
        private static extern void Close(nint iterator);

        public static HashSet<int> Find(string s)
        {
            if (OperatingSystem.IsWindows())
            {
                try
                {
                    if (FromIcu(s) is { } found) return found;
                }
                catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException) { }
            }
            // Without ICU, accept only separated words or boundaries supplied by an explicit command.
            HashSet<int> edges = [0,s.Length];
            for (int i=1;i<s.Length;++i)
                if (!PinyinHelper.IsChinese(s[i-1]) || !PinyinHelper.IsChinese(s[i])) edges.Add(i);
            foreach (Match m in Regex.Matches(s,"打开|启动|切换到|切到|回到|转到|使用|用|让|请|去|关闭|退出|叫|问|在|跟|找|给"))
                edges.Add(m.Index + m.Length);
            foreach (Match m in Regex.Matches(s,"看看|搜索|搜|说|帮|做|打开|里面|一下|窗口|应用|然后|继续|执行|吧|吗|呢"))
                edges.Add(m.Index);
            return edges;
        }
        private static HashSet<int>? FromIcu(string s)
        {
            var pin = GCHandle.Alloc(s,GCHandleType.Pinned);
            try
            {
                int error = 0;
                nint iterator = Open(1,"zh_CN",pin.AddrOfPinnedObject(),s.Length,ref error);
                if (iterator == 0) return null;
                try
                {
                    if (error > 0) return null;
                    HashSet<int> edges = [0,s.Length];
                    for (int i = Next(iterator); i >= 0; i = Next(iterator)) edges.Add(i);
                    return edges;
                }
                finally { Close(iterator); }
            }
            finally { pin.Free(); }
        }
    }
}
