using System.Text.RegularExpressions;
using VoiceDive.Core;
using VoiceDive.Platform.Windows;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("VoiceDive.App.Tests")]

namespace VoiceDive.App;

// A proposal is inert. Only the controller can commit one, after a fresh desktop check.
internal sealed record Proposal(string Message, DiveAction? Action = null, bool Review = false,
    double Risk = 0, bool MemoryChange = false, CommandKind? Control = null, bool Voice = false);

internal sealed class CommandPlanner(AppIndex apps)
{
    private static readonly Regex MemoryCommand = new(
        @"^(?:请|帮我|please\s+)?(记住|记下|忘掉|忘记|remember\b|forget\b)[，,：:\s]*(.+)$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(150));

    public static bool Sensitive(string text) => Notebook.IsSecret(text) ||
        Regex.IsMatch(text, @"(?i)(?:\bsk-[a-z0-9_-]{10,}|\bbearer\s+\S+|-----BEGIN [^\r\n]*PRIVATE KEY-----)",
            RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(150));

    public async Task<Proposal> PlanAsync(string input, Notebook book, ScreenState state, Func<Brain?>? connect,
        CancellationToken ct, Func<CancellationToken, Task<byte[]?>>? capturePicture = null)
    {
        ct.ThrowIfCancellationRequested();
        string raw = input.Trim();
        if (raw.Length is 0 or > 2048 || Sensitive(raw)) return new("指令为空、过长或含敏感信息，已停止。");
        if (Candidates.Protected(state)) return new("受保护的窗口，已停止。");
        if (Memory(raw, book) is { } change) return change;
        string goal = Relay.Tidy(book.Correct(raw));
        if (goal.Length > 2048 || Sensitive(goal)) return new("纠错后的指令不适合处理。");
        if (Reflex.Match(goal, state.Windows, n => apps.Resolve(n)?.Name) is { } reflex)
        {
            if (reflex.Action is { } action) return new(action.Summary, action);
            return new(reflex.Kind switch
            {
                CommandKind.Voice => reflex.Voice ? "已开启语音播报。" : "已关闭语音播报。",
                CommandKind.Mute => "已停止收音。",
                CommandKind.Again => "请重新说出要执行的指令，避免重复操作。",
                CommandKind.Resume => "按 Q + 空格开始下一次会话。",
                CommandKind.Confirm => "需要确认时，请在浮窗里核对动作并点击确认。",
                _ => "已停止。"
            }, Control: reflex.Kind, Voice: reflex.Voice);
        }
        if (Reflex.IsFiller(goal)) return new("请说出完整指令。");
        var frontIsAgent = Relay.IsAgent(state.App, state.WindowTitle, state.BundleId);
        if (Relay.Match(goal, frontIsAgent, n => apps.Resolve(n) != null) is { } relay)
        {
            var name = relay.Agent;
            bool matches = name == null || Relay.Agent(state.App) == name ||
                state.WindowTitle.Contains(name, StringComparison.OrdinalIgnoreCase);
            if (!frontIsAgent || !matches || Gate.IsTerminal(state.BundleId))
                return new($"请先在 {name ?? "目标助手"} 的对话输入框按 Q + 空格。不会向终端转写。");
            return new("转告草稿，发送前请自行核对", DiveAction.Type(relay.Text), Review: true);
        }
        var intent = SurfaceIntent.Classify(goal);
        if (intent == SurfaceKind.Annotation) return new("当前版本尚不支持屏幕标注。");
        if (intent == SurfaceKind.Clarification) return new("请补充要操作的控件名称和动作。");
        if (intent == SurfaceKind.Action && LocalStep(goal, state) is { } local)
            return new(local.Summary, local);
        if (connect?.Invoke() is not { HasKey: true } brain) return new("没有匹配到本地指令。可在设置中配置并允许在线模型。");

        // Exclude other windows and sensitive labels from the online request, even with opt-in.
        var visible = state with
        {
            Windows = [], WindowTitle = Sensitive(state.WindowTitle) ? "" : state.WindowTitle,
            Items = Candidates.WithoutLabels(state.Items).Where(i => !Sensitive(i.Name)).ToArray()
        };
        var facts = book.Facts.Where(f => !Sensitive(f) && f.Length <= 200).Take(32).ToArray();
        bool needPicture = false;
        if (intent == SurfaceKind.Action)
        {
            var request = new DecisionRequest(goal, visible, Candidates.Build(goal, visible),
                known: facts, seed: (ulong)Random.Shared.NextInt64());
            var decision = await brain.DecideAsync(request, ct);
            ct.ThrowIfCancellationRequested();
            if (decision is { Finished: < .5 }) return new("这句话可能还没说完，请补充。");
            if (decision is { Choice: DecisionChoice.Act, Action: { } selected, Confidence: >= .7 })
                return new(selected.Summary, selected, Review: true, Risk: decision.Risky);
            needPicture = decision is { Choice: DecisionChoice.Look };
        }
        else if (intent == SurfaceKind.Answer && visible.Items.Count == 0)
        {
            needPicture = true;
        }

        byte[]? picture = needPicture && capturePicture != null ? await capturePicture(ct) : null;
        ct.ThrowIfCancellationRequested();
        var script = new Script();
        var lines = new List<ScriptLine>();
        var user = BrainPrompt.User(goal, visible, known: facts,
            words: book.Words.Select(w => w.Means).Where(w => !Sensitive(w)).Take(32));
        var system = BrainPrompt.System(book.Ack is { } ack && !Sensitive(ack) ? ack : "好");
        await foreach (var chunk in brain.StreamAsync(system, user, picture: picture, ct: ct)) lines.AddRange(script.Feed(chunk));
        ct.ThrowIfCancellationRequested();
        lines.AddRange(script.Finish());
        return Interpret(lines, goal, visible, intent);
    }

    internal Proposal Interpret(IReadOnlyList<ScriptLine> lines, string goal, ScreenState state, SurfaceKind intent)
    {
        var spoken = string.Join(" ", lines.Where(l => l.Kind == ScriptKind.Say && !Notebook.ClaimsChange(l.Text)
            && !Sensitive(l.Text)).Select(l => l.Text));
        var steps = lines.Where(l => l.Kind is not (ScriptKind.Say or ScriptKind.Done)).ToArray();
        if (intent != SurfaceKind.Action || steps.Length == 0)
            return new(spoken.Length == 0 ? "没有得到可用的回答。" : spoken);
        if (steps.Length != 1) return new("模型给出了多个动作，请分成单步指令后重试。");
        var step = steps[0];
        if (Sensitive(step.Text)) return new("动作含敏感信息，已停止。");
        DiveAction? action = step.Kind switch
        {
            ScriptKind.Step => LocalStep(step.Text, state),
            ScriptKind.Key when step.Key != null => DiveAction.Key(step.Key),
            ScriptKind.Type when !Gate.IsTerminal(state.BundleId) => DiveAction.Type(step.Text),
            ScriptKind.Open when apps.Resolve(step.Text) is { } app => DiveAction.OpenApp(app.Name),
            ScriptKind.Url when Page.IsAddress(step.Text) => DiveAction.OpenUrl(step.Text),
            ScriptKind.Mail when Page.WritesMail(goal) && !Sensitive(step.Second + step.Third)
                => DiveAction.OpenUrl(Page.Mail(step.Text, step.Second, step.Third, false)),
            ScriptKind.Event when Page.MakesEvent(goal) && Page.Moment(step.Second) is { } a &&
                Page.Moment(step.Third) is { } b && b > a => DiveAction.OpenUrl(Page.FeishuEvent(step.Text, a, b)),
            _ => null
        };
        return action == null ? new("这一步没有可核实的目标，请换成明确的单步指令。")
            : new(action.Summary, action, Review: true);
    }

    private static DiveAction? LocalStep(string goal, ScreenState state)
    {
        if (Reflex.Match(goal)?.Action is { } action) return action;
        var match = Regex.Match(goal, @"^(?:请|帮我|please\s+)?(?:点一下|点击|点|click\s+)(.+)$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(150));
        if (!match.Success) return null;
        var label = Reflex.Normalize(match.Groups[1].Value);
        var results = Candidates.WithoutLabels(state.Items)
            .Where(i => Reflex.Normalize(ScreenItem.Apart(i.Name).Bare) == label ||
                Reflex.Normalize(i.Label) == label).Take(2).ToArray();
        return results.Length == 1 ? DiveAction.Click(results[0]) : null;
    }

    private static Proposal? Memory(string raw, Notebook book)
    {
        static Proposal Change(bool ok, string description) => ok
            ? new(description, Review: true, MemoryChange: true) : new("未找到匹配的记忆，或内容不适合保存。");
        if (Notebook.AckTaught(raw, book.Ack) is { } ack) return Change(book.Answer(ack), $"应声词改为“{ack}”");
        if (Notebook.Taught(raw) is { } word) return Change(book.Learn(word), $"常用词：{word.Heard} → {word.Means}");
        if (Notebook.Patience(raw) is int adjustment && adjustment != 0)
            return Change(book.Wait((book.Pause ?? 1) + adjustment * .2), $"停顿改为 {book.Pause:F1} 秒");
        var match = MemoryCommand.Match(raw);
        if (!match.Success) return null;
        string text = match.Groups[2].Value.Trim();
        if (match.Groups[1].Value.ToLowerInvariant() is "忘掉" or "忘记" or "forget")
        {
            var removed = book.Forget(text);
            return Change(removed != null, $"忘掉“{removed}”");
        }
        return Change(book.Remember(text), $"记住“{text}”");
    }
}
