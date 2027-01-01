import Foundation

/// What the compact surface is allowed to show for one spoken or typed request.
public enum SurfaceIntent: Equatable, Sendable {
    /// Keep the screen quiet: only a short action label is allowed.
    case action
    /// The answer belongs on screen and should be revealed as text.
    case answer
    /// The user explicitly asked for an annotation or drawing.
    case annotation
    /// The request does not contain enough information to act on.
    case clarification

    public static func classify(_ text: String) -> SurfaceIntent {
        if isAnnotation(text) { return .annotation }
        if isAmbiguous(text) { return .clarification }
        if Reflex.isQuestion(text) || isSpokenQuestion(text) { return .answer }
        return .action
    }

    /// Explicit requests to mark, annotate, draw or diagram something.
    public static func isAnnotation(_ text: String) -> Bool {
        let raw = text.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !raw.isEmpty else { return false }
        let compact = raw.lowercased().components(separatedBy: .whitespacesAndNewlines).joined()
        let chinese = [
            "标注", "批注", "圈出", "圈一下", "圈起来", "画圈", "画个圈", "画箭头", "标箭头", "高亮",
            "标出来", "标一下", "划重点", "画一下", "画出来", "画个", "画一张", "画一幅", "帮我画", "给我画",
            "绘制", "画张图", "画个图", "示意图",
        ]
        if chinese.contains(where: compact.contains) { return true }
        let english = #"\b(?:annotat\w*|highlight|mark\s*up|underline|sketch(?:ing)?|draw|diagram|arrow|point\s+to)\b|\bcircle\s+(?:this|that|the|it)\b"#
        return raw.range(of: english, options: [.regularExpression, .caseInsensitive]) != nil
    }

    /// Questions about the assistant itself do not use the interrogative openers in `Reflex`,
    /// because “Can you open it?” must stay an action request.
    private static func isSpokenQuestion(_ text: String) -> Bool {
        let pattern = #"^\s*(?:can you|could you)\s+(?:hear|see|understand|follow)\b"#
        return text.range(of: pattern, options: [.regularExpression, .caseInsensitive]) != nil
    }

    /// References with no usable object or action, such as “弄一下这个” or “fix it”.
    /// Short complete reflexes such as “继续” are deliberately left alone; the agent decides
    /// whether they have something to resume.
    public static func isAmbiguous(_ text: String) -> Bool {
        let raw = Reflex.normalize(text)
        guard !raw.isEmpty else { return false }
        let compact = raw.filter { !$0.isWhitespace }
        let exact: Set<String> = [
            "这个", "那个", "它", "这里", "那里", "弄一下", "弄一下这个", "弄一下那个", "处理一下", "改一下",
            "看看", "这个怎么办", "那个怎么办", "this", "that", "it", "thisone", "thatone",
            "doit", "dothat", "fixit", "changeit", "handleit", "lookatthis", "lookatthat",
        ]
        if exact.contains(raw) || exact.contains(compact) { return true }
        guard raw.count <= 12 else { return false }
        let demonstrative = ["这个", "那个", "它", "这里", "那里", "this", "that", "it"]
        let vague = ["弄", "搞", "处理", "改", "看看", "做", "用", "fix", "change", "handle", "do", "use"]
        return demonstrative.contains(where: raw.contains) && vague.contains(where: raw.contains)
    }
}
