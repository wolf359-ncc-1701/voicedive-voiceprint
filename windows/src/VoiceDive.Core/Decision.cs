using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using System.Text.Json;
using static VoiceDive.Core.Lang;

namespace VoiceDive.Core;

/// <summary>Build a bounded, screen-ordered list. The model receives labels, never UIA handles.</summary>
public static class Candidates
{
    public static bool Protected(ScreenState state) => state.FocusSecure ||
        Gate.UnsafeIntegrity(state.TargetIntegrity, state.CurrentIntegrity) ||
        (state.Handle != 0 || state.Pid != 0) && state.TargetIntegrity == null ||
        Gate.IsHidden(state.BundleId, state.WindowTitle) ||
        Gate.IsHidden(state.App);

    public static HashSet<string> Bigrams(string text) => Pairs(Reflex.Normalize(text));

    internal static HashSet<string> Pairs(string text)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        var elements = StringInfo.GetTextElementEnumerator(text);
        if (!elements.MoveNext()) return result;
        var previous = elements.GetTextElement();
        while (elements.MoveNext())
        {
            var current = elements.GetTextElement();
            result.Add(previous + current);
            previous = current;
        }
        if (result.Count == 0) result.Add(previous);
        return result;
    }

    private static double Overlap(HashSet<string> goal, string name)
    {
        if (goal.Count == 0) return 0;
        var other = Bigrams(name);
        if (other.Count == 0) return 0;
        int hits = other.Count(goal.Contains);
        return hits == 0 ? 0 : ((double)hits / Math.Min(goal.Count, other.Count)) + .2;
    }

    public static IEnumerable<ScreenItem> WithoutLabels(IEnumerable<ScreenItem> items)
    {
        // Password fields are never candidates. Also suppress their same-row text labels.
        var list = items.ToArray();
        var controls = list.Where(i => i.Kind != "文字").ToLookup(i => ScreenItem.Apart(i.Name).Bare);
        return list.Where(t => !t.Secure && (t.Kind != "文字" || !controls[t.Name].Any(i =>
            Math.Abs(i.Frame.MidY - t.Frame.MidY) < Math.Max(i.Frame.Height, t.Frame.Height))));
    }

    private static IEnumerable<ScreenItem> Number(IReadOnlyList<ScreenItem> items)
    {
        var counts = items.GroupBy(i => i.Label).ToDictionary(g => g.Key, g => g.Count());
        var positions = new Dictionary<string, int>();
        foreach (var item in items)
        {
            if (counts[item.Label] == 1)
            {
                yield return item;
                continue;
            }
            int index = positions[item.Label] = positions.GetValueOrDefault(item.Label) + 1;
            yield return item with { Name = item.Name + L($"（第{index}个）", $" (no. {index})") };
        }
    }

    public static IReadOnlyList<DiveAction> Build(string goal, ScreenState state,
        IEnumerable<string>? apps = null, int limit = 60)
    {
        if (Protected(state)) return [];
        var terms = Bigrams(goal);
        var seen = new HashSet<(string Label, int X, int Y)>();
        var top = WithoutLabels(state.Items)
            .Where(i => !string.IsNullOrEmpty(i.Name) &&
                seen.Add((i.Label, (int)(i.Frame.MidX / 8), (int)(i.Frame.MidY / 8))))
            .Select((item, index) => (item, index, score: Overlap(terms, item.Name) +
                (item.Source == ItemSource.Control && item.Kind != "文字" ? .15 : 0)))
            .OrderByDescending(x => x.score).Take(limit).OrderBy(x => x.index)
            .Select(x => x.item).ToArray();
        var result = Number(top).Select(DiveAction.Click).ToList();
        result.AddRange(state.Windows.Skip(1).Where(w => !Gate.IsHidden(w.App, w.Title))
            .Take(8).Select(DiveAction.FocusWindow));
        if (apps != null)
            result.AddRange(apps.Where(a => !Gate.IsHidden(a) && Overlap(terms, a) > .3).Take(5).Select(DiveAction.OpenApp));
        result.Add(DiveAction.Scroll(6));
        result.Add(DiveAction.Scroll(-6));
        result.Add(DiveAction.Key(new KeyCombo("left", "alt")));
        result.Add(DiveAction.Key(new KeyCombo("escape")));
        return result;
    }
}

/// <summary>Deterministic SplitMix64 plus unbiased multiply-high sampling for the Swift shuffle.</summary>
internal struct SplitMix(ulong state)
{
    public ulong Next()
    {
        unchecked
        {
            state += 0x9E3779B97F4A7C15UL;
            var z = state;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }
    }

    public int Below(int count)
    {
        ulong n = (ulong)count;
        var threshold = unchecked(0UL - n) % n;
        while (true)
        {
            UInt128 product = (UInt128)Next() * n;
            if ((ulong)product >= threshold) return (int)(product >> 64);
        }
    }
}

public sealed class DecisionRequest
{
    public static IReadOnlyDictionary<string, string> Exits => new Dictionary<string, string>
    {
        ["done"] = L("用户的要求已经全部完成，不用再做什么", "Everything the user asked for is already done. Nothing is left to do."),
        ["answer"] = L("用户在提问、打招呼、闲聊、抱怨，或者想听你讲屏幕上的内容，用话回应就够了，不用动手", "The user is asking a question, greeting, chatting, complaining, or wants to hear what is on the screen. A spoken reply is enough."),
        ["write"] = L("需要起草或输入一段文字", "Some text has to be drafted or typed"),
        ["plan"] = L("需要拆成好几步才能完成，其中没有哪个候选能直接当第一步", "It takes several steps, and none of the candidates can serve as the first one"),
        ["look"] = L("目标大概在屏幕上，但候选里没有（例如没有文字的图标）", "The target is probably on the screen but not among the candidates (an icon without a label, for example)")
    };

    public IReadOnlyDictionary<string, DiveAction> Actions { get; }
    private readonly JsonElement _questions;
    private readonly string _state;

    public DecisionRequest(string heard, ScreenState state, IEnumerable<DiveAction> actions,
        IEnumerable<string>? history = null, IEnumerable<string>? before = null, IEnumerable<string>? known = null,
        ulong seed = 1)
    {
        var map = new Dictionary<string, DiveAction>();
        var criteria = new Dictionary<string, string>();
        var lines = new List<string>();
        bool restricted = Candidates.Protected(state);
        var shuffled = restricted ? Array.Empty<DiveAction>() : actions.Where(a => a.Item?.Secure != true &&
            (a.Kind != ActionKind.OpenApp || !Gate.IsHidden(a.Text)) &&
            (a.Window is null || !Gate.IsHidden(a.Window.App, a.Window.Title))).ToArray();
        var random = new SplitMix(seed);
        for (int i = 0; i < shuffled.Length; i++)
        {
            int remain = shuffled.Length - i;
            int j = remain > 1 ? i + random.Below(remain) : i;
            (shuffled[i], shuffled[j]) = (shuffled[j], shuffled[i]);
            var action = shuffled[i];
            var id = $"c{i + 1}";
            map.Add(id, action);
            criteria.Add(id, action.Summary);
            lines.Add($"{id} {action.Summary}");
        }
        Actions = new ReadOnlyDictionary<string, DiveAction>(map);
        foreach (var exit in Exits) criteria.Add(exit.Key, exit.Value);
        string app = restricted ? L("受保护的窗口", "Protected window") : state.App;
        string window = restricted || state.WindowTitle.Length == 0 ? "" : L($"，窗口：{state.WindowTitle}", $", window: {state.WindowTitle}");
        var text = new StringBuilder(L($"用户说：{heard}\n前台应用：{app}{window}\n",
            $"The user said: {heard}\nApp in front: {app}{window}\n"));
        void List(string title, IEnumerable<string>? entries)
        {
            if (entries is null) return;
            bool first = true;
            foreach (var entry in entries)
            {
                if (first) text.Append(title).Append('\n');
                first = false;
                text.Append("- ").Append(entry).Append('\n');
            }
        }
        List(L("用户让你记住的事：", "Things the user asked you to remember:"), known);
        List(L("这句话之前：", "Before this sentence:"), before);
        List(L("已经做完的步骤：", "Steps already done:"), history);
        text.Append(L("现在可以做的动作：\n", "Actions possible now:\n")).AppendJoin('\n', lines);
        _state = text.ToString();
        _questions = JsonSerializer.SerializeToElement(new
        {
            next = new
            {
                type = "choice",
                instructions = L("用户在用语音操作电脑，每句话都是对电脑说的。照现在的屏幕，选出最符合用户这句话的下一步；能动手满足的就选动作。",
                    "The user operates the computer by voice. Every sentence is meant for the computer. Given the present screen, choose the next step that best fits the sentence. If an action can satisfy it, choose the action."),
                criteria
            },
            risky = new { type = "noul", instructions = L("用户要的这一步是否涉及发送、拨打、提交、删除、丢弃或付款？", "Does the step the user wants involve sending, calling, submitting, deleting, discarding or paying?") },
            finished = new { type = "noul", instructions = L("只看“用户说”这句话：它是一句已经说完的话，而不是说到一半？", "Looking only at what the user said: is it a finished sentence, rather than one cut off half way?") },
            single = new { type = "noul", instructions = L("只做一个动作就能满足用户这句话的全部要求？", "Does a single action satisfy everything the user asked for in this sentence?") }
        });
    }

    public byte[] Body(string model) => JsonSerializer.SerializeToUtf8Bytes(new { model, state = _state, questions = _questions });
}

public enum DecisionChoice { Act, Done, Answer, Write, Plan, Look }

public sealed record Decision(DecisionChoice Choice, DiveAction? Action, double Confidence, double Risky,
    double Finished, double Single, Usage Usage)
{
    public static Decision? Parse(ReadOnlyMemory<byte> data, IReadOnlyDictionary<string, DiveAction> actions)
    {
        try
        {
            using var doc = JsonDocument.Parse(data);
            var root = doc.RootElement;
            var answers = Field(root, "answers");
            var next = Field(answers, "next");
            var choice = Field(next, "choice");
            if (choice.ValueKind != JsonValueKind.String || choice.GetString() is not { Length: > 0 } id) return null;
            DiveAction? action = null;
            DecisionChoice? result = id switch
            {
                "done" => DecisionChoice.Done,
                "answer" => DecisionChoice.Answer,
                "write" => DecisionChoice.Write,
                "plan" => DecisionChoice.Plan,
                "look" => DecisionChoice.Look,
                _ when actions.TryGetValue(id, out action) && action.Item?.Secure != true => DecisionChoice.Act,
                _ => null
            };
            if (result == null) return null;
            var confidence = Probability(Field(next, "probabilities"), id) ?? Probability(next, "confidence") ?? 0;
            double Noul(string name, double fallback) => Probability(Field(answers, name), "noul") ?? fallback;
            return new(result.Value, action, confidence, Noul("risky", 0), Noul("finished", 1), Noul("single", 0), Usage.FromAnswer(root));
        }
        catch (JsonException) { return null; }
        catch (FormatException) { return null; }
        catch (InvalidOperationException) { return null; }
        catch (OverflowException) { return null; }
    }

    internal static JsonElement Field(JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var field) ? field : default;

    private static double? Probability(JsonElement obj, string name)
    {
        var value = Field(obj, name);
        return value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetDouble(out var number) && number is >= 0 and <= 1 => number,
            JsonValueKind.True => 1,
            JsonValueKind.False => 0,
            _ => null
        };
    }
}
