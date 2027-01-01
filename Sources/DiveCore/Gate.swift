import Foundation

/// Local safety rules. Model risk scores may add a confirmation, never remove one.
public enum Gate {
    public enum Verdict: Equatable, Sendable { case allow, confirm(String), deny(String) }

    public static let hiddenBundles: Set<String> = [
        "com.1password.1password", "com.agilebits.onepassword7", "com.bitwarden.desktop", "com.apple.Passwords",
        "com.apple.keychainaccess", "com.dashlane.dashlanephonefinal", "com.lastpass.LastPass", "org.keepassxc.keepassxc",
        "in.sinew.Enpass-Desktop", "com.apple.SecurityAgent", "com.apple.LocalAuthentication.UIAgent",
    ]
    static let terminals: Set<String> = [
        "com.apple.Terminal", "com.googlecode.iterm2", "dev.warp.Warp-Stable", "com.mitchellh.ghostty", "net.kovidgoyal.kitty", "org.alacritty", "com.github.wez.wezterm",
    ]
    static let risky = [
        "发送", "发出", "发布", "发表", "提交", "删除", "移除", "移到废纸篓", "清空", "清除", "抹掉", "放弃", "丢弃", "还原", "重置", "付款", "支付", "购买", "下单", "结算", "转账", "充值", "订阅",
        "拨打", "语音通话", "视频通话", "退出登录", "注销", "卸载", "格式化", "授权", "同意并", "推送", "同步更改", "关机", "重新启动", "接受邀请", "群发",
        "send", "post", "publish", "submit", "delete", "remove", "trash", "erase", "discard", "reset", "pay", "purchase", "buy", "checkout", "place order", "transfer",
        "subscribe", "call", "sign out", "log out", "uninstall", "format", "authorize", "push", "commit", "merge", "shut down", "restart", "empty",
    ]
    static let harmless = ["取消", "撤销", "发送文件", "已发送", "通话记录", "cancel", "undo", "posts", "callback", "formatting", "information"]

    public static func isRisky(_ name: String) -> Bool {
        var n = name.lowercased()
        for h in harmless { n = n.replacingOccurrences(of: h, with: " ") }
        return risky.contains { w in
            guard w.first!.isASCII else { return n.contains(w) }
            return n.range(of: "\\b\(NSRegularExpression.escapedPattern(for: w))\\b", options: .regularExpression) != nil
        }
    }

    static let chats: Set<String> = ["com.tencent.xinWeChat", "com.tencent.qq", "com.electron.lark", "com.bytedance.lark", "com.alibaba.DingTalkMac", "com.tencent.WeWorkMac", "com.apple.MobileSMS", "com.tinyspeck.slackmacgap", "ru.keepcoder.Telegram", "com.hnc.Discord", "net.whatsapp.WhatsApp", "com.microsoft.teams2"]
    static let intents = ["发", "回复", "回他", "回她", "通知", "传给", "结账", "告诉", "删", "扔", "清", "移除", "卸载", "买", "付", "下单", "支付", "转账", "提交", "推送", "打电话", "打个", "拨", "通话", "视频", "语音", "退出", "注销", "关机", "重启", "重置", "放弃", "订阅", "授权", "同意", "执行", "运行", "跑", "确认", "确定",
                          ]
    static let intentsEnglish = ["send", "sends", "sending", "delete", "remove", "erase", "buy", "purchase", "pay", "check out", "submit", "publish", "log out", "sign out", "quit", "shut down", "restart", "reboot", "discard", "execute", "confirm", "accept", "approve", "authorize", "subscribe", "unsubscribe", "uninstall"]
    /// Words that are things as often as deeds: "email Sam" asks for something, "show me this email" does not. They count where a sentence has its verb.
    private static let verbs = #"(?:^|[,.;:!?]\s*|\b(?:and|then|please|just|now|also|you|you to|want to|need to|have to|remember to)\s+)(?:reply|respond|answer|text|message|email|e-mail|dm|say|tell(?!\s+me)|let(?!\s+me|\s+us|['’]s)|forward|share|trash|clear|empty|order|transfer|post|push|commit|merge|call|dial|ring|facetime|reset|run|agree|allow|book|format|cancel)\b"#
    /// Explicit prohibition of a consequential action ("先别发", "不要发送", "don't send", "without deleting").
    private static let negatedChinese = #"(?:先|暂时|千万|一定|可|还是)?(?:别|不要|不用|不必|先不|暂不|不能|不准|不可|切勿|没让你|不要帮我|别帮我)(?:直接|马上|立刻|就|去|按|点|帮我|给我|替我|自己|自动)?(?:发送|发出|发出去|发掉|发给|发|回复|回他|回她|删除|删掉|删了|删|移除|清空|清除|清掉|清|买|购买|付款|支付|下单|结账|转账|提交|发布|发表|推送|拨打|打电话|通话|退出登录|退出|注销|卸载|关机|重启|重置|放弃|订阅|授权|同意|执行|运行|跑|确认|确定|按回车|回车)"#
    private static let negatedEnglish = #"(?i)\b(?:don['’]?t|do\s+not|never|without|not\s+to|hold\s+off\s+on|no\s+need\s+to)\s+(?:actually\s+|just\s+|automatically\s+)?(?:send(?:ing)?|post(?:ing)?|publish(?:ing)?|submit(?:ting)?|delete|deleting|remove|removing|buy(?:ing)?|pay(?:ing)?|purchase|checkout|check\s+out|transfer(?:ring)?|call(?:ing)?|sign\s+out|log\s+out|quit|shut\s+down|restart|execute|run(?:ning)?|confirm|press\s+return|hit\s+enter)\b"#
    /// Read-only or past-tense references that contain single-character action words ("发了什么", "已发送", "删了没有").
    private static let readOnlyChinese = #"已发送|发件箱|发来的|发给我的|发了什么|发的(?:消息|邮件|文件|图|照片|链接|内容|什么)|买了什么|删了(?:什么|没有|吗)|谁(?:发|打|删)的|有没有(?:发|删|买|付)"#

    /// Whether the user's own words ask for something of consequence.
    /// Explicit negations ("先别发", "don't send") cancel earlier or matching intents unless followed by a new affirmative command.
    public static func asked(_ goal: String) -> Bool {
        var g = goal.lowercased()
        g = g.replacingOccurrences(of: readOnlyChinese, with: " ", options: .regularExpression)
        for pattern in [negatedChinese, negatedEnglish] {
            if let re = try? NSRegularExpression(pattern: pattern),
               let last = re.matches(in: g, range: NSRange(g.startIndex..., in: g)).last,
               let range = Range(last.range, in: g) {
                g = String(g[range.upperBound...])
            }
        }
        return !g.isEastAsian ? g.says(intentsEnglish) || g.range(of: verbs, options: .regularExpression) != nil : isRisky(g) || intents.contains { g.contains($0) } || g.says(intentsEnglish)
    }

    static let agreeing: Set<String> = ["确定", "确认", "好", "好的", "是", "继续", "允许", "ok", "yes", "confirm", "continue", "allow", "done"]
    /// What to do with a consequential step when the user does not want to be asked: do it if their own words ask for it, otherwise leave it alone.
    /// The model's opinion of what they want never counts as permission.
    public static func direct(_ a: Action, goal: String, bundleID: String) -> Verdict {
        if asked(goal) { return .allow }
        if case .key(let k) = a, k.key == "return", k.mods.isEmpty, !chats.contains(bundleID), !terminals.contains(bundleID) { return .allow }
        if case .click(let i) = a, !isRisky(i.name), !agreeing.contains(i.name.lowercased()) { return .allow }
        return .deny(L("\(a.summary)这一步你没说要做，我先没动。要做就直接说", "I held back on “\(a.summary)”, because you didn’t ask for it. Just say so if you want it"))
    }

    /// `userSaidIt` is true for fixed phrases the user spoke word for word.
    public static func check(_ a: Action, bundleID: String, justTyped: Bool = false, userSaidIt: Bool = false, focusSecure: Bool = false, modelRisk: Double = 0) -> Verdict {
        if hiddenBundles.contains(bundleID) {
            switch a { case .openApp, .focusWindow, .volume, .appearance: break; default: return .deny(L("这是密码或系统授权窗口，我不操作", "This is a password or system permission window. I leave those alone")) }
        }
        switch a {
        case .click(let i):
            if i.secure { return .deny(L("这是密码框，请自己输入", "That’s a password box. Please type it yourself")) }
            if isRisky(i.name) || modelRisk >= 0.7 { return .confirm(a.summary) }
        case .type(let t):
            if focusSecure { return .deny(L("这是密码框，请自己输入", "That’s a password box. Please type it yourself")) }
            if terminals.contains(bundleID), t.contains("\n") { return .confirm(L("在终端执行：\(t.prefix(80))", "Run in the terminal: \(t.prefix(80))")) }
        case .key(let k):
            if focusSecure, !userSaidIt { return .deny(L("焦点在密码框", "The cursor is in a password box")) }
            if !userSaidIt {
                if k.key == "return", k.mods.contains("cmd") { return .confirm(L("按 ⌘↩ 发送", "Press ⌘↩ (may send)")) }
                if k.key == "d", k.mods == ["cmd", "shift"] { return .confirm(L("按 ⌘⇧D 发送邮件", "Press ⌘⇧D (may send email)")) }
                if k.key == "return", justTyped || terminals.contains(bundleID) || chats.contains(bundleID) { return .confirm(L("按回车（可能会发送或执行）", "Press Return (this may send or run something)")) }
                if k.mods.contains("cmd"), ["delete", "backspace", "forwarddelete", "q", "w"].contains(k.key) { return .confirm(a.summary) }
            }
        case .openURL(let u):
            guard let s = URL(string: u)?.scheme?.lowercased(), ["http", "https"].contains(s) || Page.isForm(u) else { return .deny(L("只能打开网页地址", "I can only open web addresses")) }
        case .openApp, .focusWindow, .scroll, .volume, .appearance: break
        }
        return .allow
    }
}
