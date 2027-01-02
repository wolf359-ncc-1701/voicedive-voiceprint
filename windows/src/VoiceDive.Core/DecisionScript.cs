using System.Text;

namespace VoiceDive.Core;

public enum ScriptKind { Say, Step, Type, Key, Open, Url, Done, Mail, Event, Remember, Word, Forget, Ack }

public sealed record ScriptLine(ScriptKind Kind, string Text = "", string Second = "", string Third = "", KeyCombo? Key = null)
{
    internal static readonly char[] Separators = [' ', ':', '：'];

    public static ScriptLine? Parse(string raw)
    {
        string line = raw.Trim();
        if (line.Equals("DONE", StringComparison.OrdinalIgnoreCase)) return new(ScriptKind.Done);
        int pos = line.IndexOfAny(Separators);
        if (pos <= 0) return null;
        string text = line[(pos + 1)..].Trim();
        if (text.Length == 0) return null;
        switch (line[..pos].ToUpperInvariant())
        {
            case "SAY": return new(ScriptKind.Say, text);
            case "STEP": return new(ScriptKind.Step, text);
            case "TYPE": return new(ScriptKind.Type, text.Replace("\\n", "\n"));
            case "KEY": return KeyCombo.Parse(text) is { } combo ? new(ScriptKind.Key, Key: combo) : null;
            case "OPEN": return new(ScriptKind.Open, text);
            case "URL": return new(ScriptKind.Url, text);
            case "REMEMBER": return new(ScriptKind.Remember, text);
            case "FORGET": return new(ScriptKind.Forget, text);
            case "ACK": return new(ScriptKind.Ack, text);
            case "EVENT":
                var ev = text.Replace('｜', '|').Split('|', StringSplitOptions.TrimEntries);
                return ev.Length == 3 && ev[0] != "" && Page.Moment(ev[1]) is { } a && Page.Moment(ev[2]) is { } b && b > a
                    ? new(ScriptKind.Event, ev[0], ev[1], ev[2]) : null;
            case "MAIL":
                var mail = text.Replace("\\n", "\n").Replace('｜', '|').Split('|', 3, StringSplitOptions.TrimEntries);
                return mail.Length == 3 && (mail[1] != "" || mail[2] != "") ? new(ScriptKind.Mail, mail[0], mail[1], mail[2]) : null;
            case "WORD":
                var pair = text.Replace('＝', '=').Split('=', StringSplitOptions.TrimEntries);
                return pair.Length == 2 && pair[0] != "" && pair[1] != "" ? new(ScriptKind.Word, pair[0], pair[1]) : null;
            default: return null;
        }
    }
}

/// <summary>Consumes arbitrary SSE chunks. Hold multiline TYPE and MAIL until the next capitalized instruction.</summary>
public sealed class Script
{
    private static readonly HashSet<string> Commands = Enum.GetNames<ScriptKind>()
        .Select(x => x.ToUpperInvariant()).ToHashSet(StringComparer.Ordinal);
    private readonly StringBuilder _line = new();
    private readonly List<string> _typing = [];
    private bool _mail, _carriageReturn;

    public static bool Replaces(string request) =>
        new[] { "替换", "换成", "换掉", "改", "重写", "重新", "清空", "清掉", "删", "覆盖", "全选", "全部选",
            "润色", "翻译", "翻成", "译成", "缩短", "精简", "扩写", "纠正", "修", "撤", "整理", "去掉" }.Any(request.Contains)
        || request.Says("replace", "rewrite", "change", "clear", "delete", "erase", "remove", "overwrite", "select all",
            "select everything", "instead", "fix", "correct", "translate", "shorten", "shorter", "longer", "edit", "improve",
            "polish", "redo", "start over", "turn this", "turn it", "make this", "make it");

    public static bool Repeats(string text, string old)
    {
        if (text == old) return true;
        string a = Relay.Plain(text), b = Relay.Plain(old);
        int min = Math.Min(a.Length, b.Length);
        if (min < 12) return false;
        if (a.Contains(b) || b.Contains(a) || a[..Math.Min(14, a.Length)] == b[..Math.Min(14, b.Length)]) return true;
        var x = Candidates.Pairs(a);
        var y = Candidates.Pairs(b);
        return x.Count(y.Contains) >= .72 * Math.Min(x.Count, y.Count) && Math.Max(a.Length, b.Length) < 2 * min;
    }

    public IReadOnlyList<ScriptLine> Feed(string chunk)
    {
        var result = new List<ScriptLine>();
        foreach (char ch in chunk)
        {
            if (ch == '\n' && _carriageReturn) { _carriageReturn = false; continue; }
            _carriageReturn = ch == '\r';
            if (ch is '\r' or '\n' or '\u0085' or '\u2028' or '\u2029') Take(result);
            else _line.Append(ch);
        }
        return result;
    }

    public IReadOnlyList<ScriptLine> Finish()
    {
        var result = new List<ScriptLine>();
        Take(result);
        Close(result);
        _carriageReturn = false;
        return result;
    }

    private void Take(List<ScriptLine> result)
    {
        string line = _line.ToString().Trim();
        _line.Clear();
        int pos = line.IndexOfAny(ScriptLine.Separators);
        var verb = pos < 0 ? line : line[..pos];
        if (_typing.Count != 0 && !Commands.Contains(verb))
        {
            if (!line.StartsWith("```", StringComparison.Ordinal))
                _typing.Add(line.Replace("\\n", "\n"));
            return;
        }
        Close(result);
        if (verb == "MAIL") { _typing.Add(line); _mail = true; return; }
        if (ScriptLine.Parse(line) is not { } parsed) return;
        if (parsed.Kind == ScriptKind.Type) { _typing.Add(parsed.Text); _mail = false; }
        else result.Add(parsed);
    }

    private void Close(List<ScriptLine> result)
    {
        if (_typing.Count == 0) return;
        string body = string.Join("\n", _typing).Trim('\n');
        _typing.Clear();
        var instruction = _mail ? ScriptLine.Parse(body) : new ScriptLine(ScriptKind.Type, body);
        if (instruction != null) result.Add(instruction);
    }
}

public enum SplitMode { Lines, Sentences }

public sealed class Splitter(SplitMode mode)
{
    private readonly StringBuilder _buffer = new();
    public IReadOnlyList<string> Feed(string chunk)
    {
        var result = new List<string>();
        foreach (char ch in chunk)
        {
            if (ch is '\n' or '\r') { Flush(result); continue; }
            _buffer.Append(ch);
            if (mode == SplitMode.Sentences && ("。！？!?；".Contains(ch) || (ch == '，' && _buffer.Length >= 18)))
                Flush(result);
        }
        return result;
    }
    public IReadOnlyList<string> Finish()
    {
        var result = new List<string>();
        Flush(result);
        return result;
    }
    private void Flush(List<string> result)
    {
        string text = _buffer.ToString().Trim();
        _buffer.Clear();
        if (text != "") result.Add(text);
    }
}

public sealed class Endpointer
{
    public enum Verdict { Wait, Speculate, Commit }
    public double SpeculateAfter { get; set; } = .12;
    public double Pause { get; set; } = 1;
    private static readonly string[] Dangling = ["把", "给", "和", "跟", "在", "到", "去", "从", "对", "的", "然后", "再",
        "那个", "这个", "因为", "所以", "如果", "就是", "想", "要", "我想", "帮我", "打开", "切到", "点", "一个", "嗯", "呃"];
    private static readonly HashSet<string> DanglingEnglish = new(StringComparer.OrdinalIgnoreCase)
    {
        "and", "or", "but", "so", "because", "if", "then", "the", "a", "an", "to", "of", "with", "from", "into",
        "about", "my", "your", "his", "her", "their", "our", "i", "open", "tell", "ask", "uh", "um"
    };
    private static readonly char[] Breaks = "，。！？、,.!?;；：:~～…\"“”'‘’ \n\r\t".ToCharArray();

    public static bool LooksFinished(string text)
    {
        string normalized = Reflex.Normalize(text);
        string last = text.Split(Breaks, StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? "";
        return normalized.Length >= 2 && !DanglingEnglish.Contains(last) &&
            !Dangling.Any(s => normalized.EndsWith(s, StringComparison.Ordinal));
    }

    public Verdict Judge(string text, double stable, double silence, bool phrase = false, double? finished = null)
    {
        bool done = LooksFinished(text);
        double need = phrase ? .45 : finished >= .8 ? done ? .8 : 1.1 : !done || finished < .4 ? 1.8 : 1.1;
        if (Math.Min(stable, silence) >= need * Pause || stable >= Math.Max(2.6, 2.6 * Pause)) return Verdict.Commit;
        return stable >= SpeculateAfter && finished == null && !phrase ? Verdict.Speculate : Verdict.Wait;
    }
}
