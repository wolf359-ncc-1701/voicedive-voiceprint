import Testing
import Foundation
@testable import DiveCore

private func item(_ kind: String, _ name: String, secure: Bool = false) -> ScreenItem {
    ScreenItem(kind: kind, name: name, frame: CGRect(x: 10, y: 10, width: 50, height: 20), secure: secure)
}

@Suite struct ReflexTests {
    @Test func wholePhraseOnly() {
        #expect(Reflex.match("往下翻。")?.command == .act(.scroll(6)))
        #expect(Reflex.match("请帮我刷新一下")?.command == .act(.key(KeyCombo("r", ["cmd"]))))
        #expect(Reflex.match("我刚才说往下翻的时候它没动") == nil)
        #expect(Reflex.match("停")?.command == .stop)
        #expect(Reflex.match("退下")?.command == .endSession)
        #expect(Reflex.match("") == nil)
    }
    @Test func opensKnownAppsAndWaitsForLongerSentences() {
        let r = { (n: String) -> String? in n == "设置" ? "系统设置" : nil }
        #expect(Reflex.match("打开设置", resolveApp: r)?.command == .act(.openApp("系统设置")))
        #expect(Reflex.match("打开设置", resolveApp: r)!.settle > Reflex.match("刷新")!.settle)
        #expect(Reflex.match("打开设置里的蓝牙", resolveApp: r) == nil)
    }
    @Test func switchesToOpenWindows() {
        let w = WindowInfo(app: "备忘录", title: "", pid: 1, frame: .zero)
        #expect(Reflex.match("切到备忘录", windows: [w])?.command == .act(.focusWindow(w)))
    }
    @Test(arguments: [("深色模式", true), ("天黑了，帮我换成深色模式。", true), ("切换到深色模式吧", true), ("Switch to dark mode, please.", true), ("Please turn on dark mode", true), ("换回来，用浅色模式", false), ("switch to light mode", false), ("关掉深色模式", false), ("Switch back to light mode.", false)])
    func appearance(_ s: String, _ dark: Bool) { #expect(Reflex.match(s)?.command == .act(.appearance(dark: dark))) }
    @Test func otherSentencesAboutDarkModeAreNotCommands() {
        for s in ["深色模式是什么", "不要打开深色模式", "Don't turn on dark mode", "写一段话介绍深色模式", "What is dark mode"] { #expect(Reflex.match(s) == nil) }
    }
    @Test func ambiguousWordsAreNotCommands() {
        for s in ["关掉", "删了", "发出去"] { #expect(Reflex.match(s) == nil) }
    }
}

@Suite struct SurfaceIntentTests {
    @Test func ordinaryActionsStayQuiet() {
        for s in ["打开微信", "往下滑", "把音量调大", "给李娜发消息说我晚点到", "Open Notes", "scroll down"] {
            #expect(SurfaceIntent.classify(s) == .action, "\(s)")
        }
    }

    @Test func questionsNeedTextOnScreen() {
        for s in ["他刚才说了什么？", "现在几点了", "为什么打不开", "What did she say?", "Can you hear me?"] {
            #expect(SurfaceIntent.classify(s) == .answer, "\(s)")
        }
        // A polite action request is still an action, not a question.
        for s in ["能不能帮我打开微信", "可以帮我写首诗吗？", "Can you open Notes?"] {
            #expect(SurfaceIntent.classify(s) == .action, "\(s)")
        }
    }

    @Test func annotationAndDrawingAreExplicitTextModes() {
        for s in ["把这句标出来", "圈一下第三行", "帮我画一个箭头", "给这张图加批注", "draw a diagram", "highlight this paragraph", "circle that button"] {
            #expect(SurfaceIntent.classify(s) == .annotation, "\(s)")
        }
        for s in ["打开绘图软件", "下载一个画图应用", "Open Preview"] {
            #expect(SurfaceIntent.classify(s) != .annotation, "\(s)")
        }
    }

    @Test func unclearReferencesAskOnScreen() {
        for s in ["弄一下这个", "那个怎么办", "改一下它", "fix it", "do that"] {
            #expect(SurfaceIntent.classify(s) == .clarification, "\(s)")
        }
        // Follow-up reflexes are resolved by the agent before being called ambiguous.
        for s in ["继续", "再来一次", "取消"] {
            #expect(SurfaceIntent.classify(s) == .action, "\(s)")
        }
    }
}

@Suite struct GateTests {
    @Test(arguments: ["发送", "删除", "立即购买", "确认付款", "移到废纸篓", "提交订单", "Send", "Delete", "Place Order", "Pay now", "放弃所有更改", "视频通话", "Log out", "Discard changes"])
    func riskyButtonsAsk(_ n: String) {
        #expect(Gate.check(.click(item("按钮", n)), bundleID: "x") == .confirm("点按钮 \(n)"))
    }
    @Test(arguments: ["取消", "设置", "下一页", "Posts", "Information", "搜索", "撤销", "Cancel", "发送文件"])
    func ordinaryButtonsDoNot(_ n: String) { #expect(Gate.check(.click(item("按钮", n)), bundleID: "x") == .allow) }
    @Test func secretsAreOffLimits() {
        guard case .deny = Gate.check(.click(item("输入框", "密码", secure: true)), bundleID: "x") else { Issue.record("secure field clicked"); return }
        guard case .deny = Gate.check(.type("hi"), bundleID: "x", focusSecure: true) else { Issue.record("typed into secure field"); return }
        guard case .deny = Gate.check(.scroll(1), bundleID: "com.apple.keychainaccess") else { Issue.record("keychain touched"); return }
    }
    @Test func returnAfterTypingAsks() {
        guard case .confirm = Gate.check(.key(KeyCombo("return")), bundleID: "x", justTyped: true) else { Issue.record("no confirmation"); return }
        #expect(Gate.check(.key(KeyCombo("return")), bundleID: "x", justTyped: true, userSaidIt: true) == .allow)
    }
    @Test func directModeDoesWhatWasSaidAndNothingMore() {
        let del = Action.click(item("按钮", "删除")), ret = Action.key(KeyCombo("return"))
        #expect(Gate.direct(del, goal: "把它删了", bundleID: "x") == .allow)
        #expect(Gate.direct(.click(item("按钮", "发送")), goal: "跟李娜说我到了，发出去", bundleID: "x") == .allow)
        guard case .deny = Gate.direct(del, goal: "看看这封邮件", bundleID: "x") else { Issue.record("deleted without being told"); return }
        #expect(Gate.direct(ret, goal: "搜一下天气", bundleID: "com.apple.Safari") == .allow)
        for vague in ["可以", "继续", "快点", "这个东西真难用"] {
            guard case .deny = Gate.direct(.click(item("按钮", "发送")), goal: vague, bundleID: "x") else { Issue.record("sent on “\(vague)”"); return }
            guard case .deny = Gate.direct(.click(item("按钮", "确定")), goal: vague, bundleID: "x") else { Issue.record("agreed on “\(vague)”"); return }
        }
        #expect(Gate.direct(.click(item("会话", "张伟")), goal: "打开张伟的聊天", bundleID: "x") == .allow)
        guard case .deny = Gate.direct(ret, goal: "写一句我晚点到", bundleID: "com.tencent.xinWeChat") else { Issue.record("sent without being told"); return }
    }
    @Test func sendShortcutsRequireConfirmation() {
        let cmdReturn = Action.key(KeyCombo("return", ["cmd"]))
        let cmdShiftD = Action.key(KeyCombo("d", ["cmd", "shift"]))
        guard case .confirm = Gate.check(cmdReturn, bundleID: "com.google.Chrome") else { Issue.record("cmd+return not gated"); return }
        guard case .confirm = Gate.check(cmdShiftD, bundleID: "com.apple.mail") else { Issue.record("cmd+shift+d not gated"); return }
        #expect(Gate.check(cmdReturn, bundleID: "com.google.Chrome", userSaidIt: true) == .allow)
        #expect(Gate.check(cmdShiftD, bundleID: "com.apple.mail", userSaidIt: true) == .allow)
        guard case .deny = Gate.direct(cmdReturn, goal: "写一封邮件给老板", bundleID: "com.google.Chrome") else { Issue.record("cmd+return bypassed direct"); return }
        guard case .deny = Gate.direct(cmdShiftD, goal: "起草一封邮件，先别发", bundleID: "com.apple.mail") else { Issue.record("cmd+shift+d bypassed direct"); return }
        #expect(Gate.direct(cmdReturn, goal: "把这封邮件发出去", bundleID: "com.google.Chrome") == .allow)
        #expect(Gate.direct(cmdShiftD, goal: "发送这封邮件", bundleID: "com.apple.mail") == .allow)
    }
    @Test func negationsAndReadOnlyQueriesDoNotAuthorizeActions() {
        let sendBtn = Action.click(item("按钮", "发送"))
        let delBtn = Action.click(item("按钮", "删除"))
        for denied in [
            "帮我起草一封邮件，先别发",
            "写一封邮件给张伟，不要发送",
            "帮我给张伟发消息，先别发出去",
            "写好了先不发，我看看",
            "看看张伟刚才发了什么",
            "看看已发送的邮件",
            "Draft an email to Sam, don't send it",
            "Write a reply without sending",
            "Do not delete that file",
        ] {
            guard case .deny = Gate.direct(sendBtn, goal: denied, bundleID: "x") else { Issue.record("should deny send on: \(denied)"); return }
        }
        guard case .deny = Gate.direct(delBtn, goal: "别删这个文件", bundleID: "x") else { Issue.record("should deny delete on negation"); return }
        #expect(Gate.direct(sendBtn, goal: "不要改标题，直接发送", bundleID: "x") == .allow)
        #expect(Gate.direct(sendBtn, goal: "不要删除，直接发送", bundleID: "x") == .allow)
    }
    @Test func onlyWebAddresses() {
        #expect(Gate.check(.openURL("https://example.com"), bundleID: "x") == .allow)
        for u in ["mailto:a@b.example?subject=s", "lark://applink.feishu.cn/client/calendar/event/create?startTime=1", Page.calendarFile.absoluteString] { #expect(Gate.check(.openURL(u), bundleID: "x") == .allow) }
        for u in ["lark://applink.feishu.cn/client/chat/open?openId=x", "ssh://host", "x-apple.systempreferences:x"] { guard case .deny = Gate.check(.openURL(u), bundleID: "x") else { Issue.record("\(u)"); continue } }
        guard case .deny = Gate.check(.openURL("file:///etc/passwd"), bundleID: "x") else { Issue.record("file url"); return }
    }
}

@Suite struct DecisionTests {
    var state: ScreenState {
        var s = ScreenState(); s.app = "微信"
        s.items = [item("按钮", "发送"), item("标签", "通讯录")] + (0..<100).map { ScreenItem(kind: "文字", name: "行\($0)", frame: CGRect(x: 0, y: $0 * 20, width: 50, height: 18), source: .text) }
        return s
    }
    @Test func candidatesKeepTheRelevantOnes() {
        let c = Candidates.build(goal: "看看通讯录", state: state, apps: ["日历"], limit: 20)
        #expect(c.contains { $0.summary == "点标签 通讯录" })
        #expect(c.count < 40)
    }
    @Test func repeatedNamesGetNumbers() {
        var s = ScreenState(); s.items = (0..<3).map { ScreenItem(kind: "链接", name: "详情", frame: CGRect(x: 0, y: $0 * 40, width: 40, height: 20)) }
        #expect(Candidates.build(goal: "打开第三个详情", state: s).contains { $0.summary == "点链接 详情（第3个）" })
    }
    @Test func switchesSayWhatTheyWillDo() {
        #expect(Action.click(item("开关", "蓝牙（开）")).summary == "关掉蓝牙（现在开着）")
        #expect(Action.click(item("开关", "蓝牙（关）")).summary == "打开蓝牙（现在关着）")
    }
    @Test func controlsBeatTheirLabels() {
        var s = ScreenState()
        s.items = [ScreenItem(kind: "文字", name: "蓝牙", frame: CGRect(x: 0, y: 0, width: 30, height: 16)), ScreenItem(kind: "开关", name: "蓝牙（开）", frame: CGRect(x: 40, y: 0, width: 38, height: 20)),
                   ScreenItem(kind: "文字", name: "蓝牙", frame: CGRect(x: 0, y: 300, width: 30, height: 16))]
        let names = Candidates.build(goal: "把蓝牙关了", state: s).map(\.summary)
        #expect(names.contains("关掉蓝牙（现在开着）"))
        #expect(names.filter { $0 == "点文字 蓝牙" }.count == 1)
    }
    @Test func everySentenceIsTakenAsMeantForTheApp() throws {
        let r = DecisionRequest(heard: "哎你中午吃的什么呀", state: state, actions: [], before: ["用户说“打开微信”，已经做了：打开微信"])
        let sent = try #require(JSONSerialization.jsonObject(with: r.body(model: "a/b")) as? [String: Any])
        let q = try #require(sent["questions"] as? [String: [String: Any]])
        #expect(q["to_me"] == nil && !DecisionRequest.exits.contains { $0.id == "none" })
        #expect((sent["state"] as? String)?.contains("打开微信") == true)
    }
    @Test(arguments: [("往下滑", 6), ("往下滑一下", 6), ("网页往下滑", 6), ("再往下滑一点", 2), ("向下滑动", 6), ("继续往下滑", 6), ("鼠标往上滚", -6), ("往上划一点", -2), ("往下翻两页", 14), ("滑到底", 200), ("回到顶部", -200)])
    func scrolling(_ s: String, _ n: Int) { #expect(Reflex.match(s)?.command == .act(.scroll(n))) }
    @Test(arguments: ["下一页", "往下看看有没有价格", "上海往下", "把第二张往下拉到相册里"]) func notScrolling(_ s: String) { if case .act(.scroll)? = Reflex.match(s)?.command { Issue.record("scrolled on \(s)") } }
    @Test func spokenRepliesByVoice() {
        for t in ["语音回复我", "用语音回复我", "你要用语音回复我", "打开语音回复", "语音回复要说话", "你怎么不说话", "你怎么没有语音回复我", "怎么没声音", "你说话", "Turn on spoken replies", "Talk to me.", "Why don't you speak?", "Why don’t you talk to me?"] { #expect(Reflex.match(t)?.command == .voice(true), "\(t)") }
        for t in ["关闭语音回复", "把语音回复关掉", "不要语音回复", "只显示文字", "turn off spoken replies"] { #expect(Reflex.match(t)?.command == .voice(false), "\(t)") }
        for t in ["用语音回复张伟", "别说话", "闭嘴", "他怎么不说话", "声音大一点", "打开声音设置", "talk to me about the weather", "tell Sam to speak to me"] { if case .voice? = Reflex.match(t)?.command { Issue.record("\(t)") } }
    }
    @Test func politeRequestsAreNotQuestions() {
        for t in ["能不能帮我打开微信", "你能帮我把音量调大吗", "可以帮我写首诗吗？", "帮我打开微信好吗", "把那几张图发给他", "帮我看看他说了什么", "打开第几集都行", "麻烦你搜一下附近有哪些咖啡店", "给张伟发消息说我几点到", "Can you open it?"] { #expect(!Reflex.isQuestion(t), "\(t)") }
        for t in ["他说了什么？", "现在几点了", "你能听到我说话吗", "这个多少钱", "为什么打不开", "帮我发了吗", "写什么好呢", "打开了没有", "What did he say?", "你是谁"] { #expect(Reflex.isQuestion(t), "\(t)") }
    }
    @Test func outcomes() {
        #expect(Action.openApp("微信").outcome == "微信打开了" && Action.type("诗").outcome == "写好了" && Action.appearance(dark: true).outcome == "换成深色了" && Action.scroll(6).outcome == nil && Action.key(KeyCombo("c", ["cmd"])).outcome == nil)
        Lang.$forced.withValue(.en) { #expect(Action.openApp("Notes").outcome == "Notes is open") }
    }
    @Test func fillers() { #expect(Reflex.isFiller("嗯。") && Reflex.isFiller("呃") && !Reflex.isFiller("嗯打开微信") && !Reflex.isFiller("好的")) }
    @Test func roundTrip() throws {
        let acts = Candidates.build(goal: "通讯录", state: state)
        let r = DecisionRequest(heard: "通讯录", state: state, actions: acts)
        let sent = try #require(JSONSerialization.jsonObject(with: r.body(model: "a/b-1")) as? [String: Any])
        #expect(sent["model"] as? String == "a/b-1" && sent["questions"] != nil && sent["state"] != nil)
        let id = try #require(r.actions.first { $0.value.summary == "点标签 通讯录" }?.key)
        let reply = #"{"answers":{"next":{"choice":"\#(id)","probabilities":{"\#(id)":0.97}},"risky":{"noul":0.02},"finished":{"noul":0.9},"single":{"noul":1}},"usage":{"input_tokens":310,"output_tokens":12,"cost":0.00002}}"#
        let d = try #require(Decision(data: Data(reply.utf8), actions: r.actions))
        #expect(d.confidence == 0.97 && d.single == 1)
        guard case .act(.click(let i)) = d.choice else { Issue.record("wrong choice"); return }
        #expect(i.name == "通讯录")
        #expect(Decision(data: Data("{}".utf8), actions: [:]) == nil)
    }
}

@Suite struct StreamTests {
    @Test func lines() {
        var s = Splitter(.lines); var got: [ScriptLine] = []
        for chunk in ["SAY 好", "的\nOPEN 备忘录\nTYPE 你好\\n世界\nKEY cmd", "+s\n随便说说\nDONE"] { got += s.feed(chunk).compactMap(ScriptLine.init) }
        got += s.finish().compactMap(ScriptLine.init)
        #expect(got == [.say("好的"), .open("备忘录"), .type("你好\n世界"), .key(KeyCombo("s", ["cmd"])), .done])
    }
    @Test func sentences() {
        var s = Splitter(.sentences)
        #expect(s.feed("今天有雨。记得带") == ["今天有雨。"])
        #expect(s.finish() == ["记得带"])
    }
}

@Suite struct EndpointerTests {
    let e = Endpointer()
    @Test func aBreathDoesNotEndASentence() {
        for f in [nil, 0.5, 0.99] { #expect(e.judge("打开张伟的聊天", stable: 0.7, silence: 0.7, finished: f) != .commit) }
    }
    @Test func completeSentencesEndFirst() {
        #expect(e.judge("打开张伟的聊天", stable: 0.8, silence: 0.8, finished: 0.9) == .commit)
        #expect(e.judge("打开张伟的聊天", stable: 1.1, silence: 1.1) == .commit)
    }
    @Test func cutOffSentencesGetMoreTime() {
        #expect(e.judge("给李娜发消息说我想要", stable: 1.7, silence: 1.7) != .commit)
        #expect(e.judge("打开张伟的聊天", stable: 1.7, silence: 1.7, finished: 0.1) != .commit)
        #expect(e.judge("给李娜发消息说我想要", stable: 1.8, silence: 1.8, finished: 0.1) == .commit)
    }
    @Test func theModelOverrulesTheLastWord() {
        #expect(e.judge("就说我晚点到", stable: 0.9, silence: 0.9, finished: 0.95) != .commit)
        #expect(e.judge("就说我晚点到", stable: 1.1, silence: 1.1, finished: 0.95) == .commit)
    }
    @Test func fixedPhrasesAreQuickButNotMidSentence() {
        #expect(e.judge("往下翻", stable: 0.3, silence: 0.05, phrase: true) == .wait)
        #expect(e.judge("往下翻", stable: 0.45, silence: 0.45, phrase: true) == .commit)
    }
    @Test func speakingOnIsNeverCutByASlowRecogniser() { #expect(e.judge("打开张伟的聊天", stable: 1.5, silence: 0.05) != .commit) }
    @Test func backgroundNoiseCannotHoldASentenceForever() { #expect(e.judge("打开张伟的聊天", stable: 2.6, silence: 0) == .commit) }
    @Test func patienceStretchesEverything() { var p = e; p.pause = 1.5; #expect(p.judge("打开张伟的聊天", stable: 1.15, silence: 1.15, finished: 0.9) != .commit) }
    @Test func speculatesEarly() { #expect(e.judge("打开", stable: 0.13, silence: 0.05) == .speculate) }
    @Test func localGuess() {
        for s in ["打开张伟的聊天", "你看得到现在的屏幕吗？", "刷新一下", "open the second link"] { #expect(Endpointer.looksFinished(s)) }
        for s in ["帮我把", "打开设置然后", "给李娜发消息说我想要", "我想", "把它移到", "打开"] { #expect(!Endpointer.looksFinished(s)) }
    }
}

@Suite struct NotebookTests {
    var book: Notebook { var b = Notebook(); b.learn(.init("古罗伯", "Grok Bot")); b.learn(.init("奥卡", "Orca")); return b }
    @Test(arguments: [("打开奥卡", "打开Orca"), ("打开古罗伯", "打开Grok Bot"), ("打开古萝卜。", "打开Grok Bot。"), ("用古罗博搜一下", "用Grok Bot搜一下"), ("切到奥咖看看", "切到Orca看看"),
                      ("帮我熬咖啡", "帮我熬咖啡"), ("买两根胡萝卜", "买两根胡萝卜"), ("打开微信", "打开微信"), ("", "")])
    func corrects(_ heard: String, _ want: String) { #expect(book.correct(heard) == want) }
    @Test func teaching() {
        #expect(Notebook.taught("记住，古罗伯就是 Grok Bot。") == .init("古罗伯", "Grok Bot"))
        #expect(Notebook.taught("奥卡 = Orca") == .init("奥卡", "Orca"))
        #expect(Notebook.taught("你记住我说的奥卡是Orca") == .init("奥卡", "Orca"))
        for s in ["记住明天下午是开会", "这个是 Orca", "打开微信", "记住我喜欢用 Safari"] { #expect(Notebook.taught(s) == nil) }
    }
    @Test(arguments: ["请记住，我语音让你打开欧卡时是 Orca", "请记住，我语音让你打开欧卡时，是 Orca。", "记住，我说欧卡的时候是 Orca", "记住我说打开欧卡，就打开 Orca", "请记住我让你打开欧卡，指的是 Orca", "以后我说欧卡就是 Orca", "记住，打开欧卡是打开 Orca", "记住，欧卡是 Orca", "记住我语音说的“欧卡”是 Orca", "以后欧卡 = Orca"])
    func theWordIsFoundInsideTheSentence(_ s: String) {
        #expect(Notebook.taught(s) == .init("欧卡", "Orca"), "\(String(describing: Notebook.taught(s)))")
        var b = Notebook(); if let w = Notebook.taught(s) { b.learn(w) }; #expect(b.correct("打开欧卡") == "打开Orca")
    }
    @Test(arguments: ["记住我老板是 Tom", "记住我的名字是 Kin", "记住我用的是 Safari", "以后我用 Safari", "打开微信，然后打开 Safari", "我说的是 Orca", "记住打开微信之后打开 Safari"])
    func factsAreNotWords(_ s: String) { #expect(Notebook.taught(s) == nil, "\(String(describing: Notebook.taught(s)))") }
    @Test func keepsHandWrittenLinesAndReplacesWords() {
        var b = Notebook("# 我的\n随手写的一行\n## 常用词\n- 奥卡 = 奥卡斯\n## 记住的事\n- 用户喜欢深色模式\n")
        #expect(b.learn(.init("奥卡", "Orca")) && b.remember("用户周五下午不开会") && b.remember("用户周五下午不开会"))
        #expect(b.words == [.init("奥卡", "Orca")] && b.facts == ["用户喜欢深色模式", "用户周五下午不开会"] && b.text.contains("随手写的一行"))
        #expect(b.forget("深色模式") == "用户喜欢深色模式" && b.facts.count == 1 && b.forget("天气") == nil)
        #expect(Notebook(b.text) == b)
    }
    @Test func aWordWrittenAsAFactIsStillAWord() { var b = book; #expect(b.remember("古罗伯=Grok Bot") && b.facts.isEmpty && b.words.count == 2) }
    @Test func forgettingAWordByName() {
        #expect(book.namedToForget("忘掉古罗伯。") == .init("古罗伯", "Grok Bot") && book.namedToForget("把Orca忘掉") == .init("奥卡", "Orca") && book.namedToForget("忘掉昨天的事") == nil)
        var b = book; #expect(b.forget("古罗伯 = Grok Bot") != nil && b.words == [.init("奥卡", "Orca")])
    }
    @Test func acknowledgement() {
        for t in ["把好改成奴才遵旨", "语音回复好改成奴才遵旨。", "以后应声说“奴才遵旨”", "别说好，改说奴才遵旨"] { #expect(Notebook.ackTaught(t) == "奴才遵旨", "\(t)") }
        #expect(Notebook.usualAck == "奴才遵旨" && Notebook.acks.allSatisfy { var b = Notebook(); return b.answer(with: $0) && b.ack == $0 })
        for t in ["把奴才遵旨改成好的老板", "以后应声说好的老板", "语音回复改成好的老板。", "别说奴才遵旨，改说好的老板"] { #expect(Notebook.ackTaught(t) == "好的老板", "\(t)") }
        #expect(Notebook.ackTaught("以后应声说遵命，董事长") == "遵命，董事长" && Notebook.ackTaught("把遵命改成好的老板", now: "遵命") == "好的老板" && Notebook.ackTaught("把遵命改成好的老板") == nil)
        for t in ["把标题改成奴才遵旨", "把好友备注改成小王", "回复张伟说好", "打开微信"] { #expect(Notebook.ackTaught(t) == nil, "\(t)") }
        var b = book; #expect(b.ack == nil && b.answer(with: "奴才遵旨") && b.answer(with: "嗻") && b.ack == "嗻" && b.facts.isEmpty && b.words.count == 2)
        #expect(Notebook(b.text) == b)
    }
    /// "语音回复要说话" once made "话" the acknowledgement.
    @Test func askingForAVoiceIsNotAnAcknowledgement() {
        for t in ["语音回复要说话", "你语音回复说话", "回应我要说一声", "应声说一下", "回话的时候说话"] { #expect(Notebook.ackTaught(t) == nil, "\(t): \(Notebook.ackTaught(t) ?? "")") }
        var b = Notebook("## 记住的事\n- 喜欢深色\n— 收到用户指令后，立即语音回复「奴才遵旨」\n## 说话方式\n- 应声：话\n")
        #expect(b.ack == "奴才遵旨" && b.facts == ["喜欢深色"])
        #expect(b.answer(with: "嗻") && b.ack == "嗻" && !b.text.contains("应声：话") && !b.text.contains("奴才遵旨") && Notebook(b.text) == b)
        #expect(Notebook.ackTaught("收到指令后立即回复「好的老板」") == "好的老板" && Notebook("- 应声：话").ack == nil && Notebook("- 应声：话").facts.isEmpty)
        for t in ["收到张伟的消息就回复他“我在路上”", "听到什么就说什么"] { #expect(Notebook.ackTaught(t) == nil, "\(t)") }
        #expect(Notebook("— 手写的一条\n–另一条\n• 第三条\n---\n").facts == ["手写的一条", "另一条", "第三条"])
    }
    @Test func patience() {
        #expect(Notebook.patience("别抢话") == 1 && Notebook.patience("等我说完再回") == 1 && Notebook.patience("反应快一点") == -1 && Notebook.patience("打开微信") == 0)
        var b = book; b.wait(1.4); b.wait(1.8); #expect(b.pause == 1.8 && b.facts.isEmpty && b.text.contains("停顿：1.8 秒") && Notebook("- 停顿：99 秒").pause == 3)
    }
    @Test func secretsAreNotKept() { var b = Notebook(); #expect(!b.remember("用户的开机密码是 123") && !b.learn(.init("口令", "abc")) && b.text == Notebook.blank) }
    @Test func nothingIsRememberedUnasked() {
        for s in ["看看张伟说了什么", "打开朋友圈"] { #expect(!Notebook.isAsked(s)) }
        #expect(Notebook.isAsked("记住我不吃辣") && Notebook.isDirect("记住我不吃辣") && !Notebook.isDirect("在备忘录里记一下明天开会"))
        #expect(Notebook.isDirect("把不吃辣那条忘掉") && Notebook.isDirect("我不吃辣，你要记住") && !Notebook.isDirect("勾上记住密码"))
    }
}

@Suite struct RelayTests {
    @Test(arguments: [
        ("让 Claude 把测试跑一下", "Claude", "把测试跑一下"), ("让Claude把测试跑一下。", "Claude", "把测试跑一下。"), ("跟 Claude Code 说，先别提交", "Claude Code", "先别提交"),
        ("告诉 Codex 改用中文回复", "Codex", "改用中文回复"), ("问一下 ChatGPT 明天适合跑步吗？", "ChatGPT", "明天适合跑步吗？"), ("帮我问问豆包今天吃什么", "豆包", "今天吃什么"),
        ("对 Grok Bot 说继续", "Grok Bot", "继续"), ("让 chat gpt 写个标题", "ChatGPT", "写个标题"), ("跟克劳德说一声我到了", "Claude", "我到了"), ("叫 Cursor 说：你好", "Cursor", "你好"),
        ("tell Claude to run the tests", "Claude", "run the tests"), ("Ask Codex: what changed?", "Codex", "what changed?"), ("让千问翻译这一段", "通义千问", "翻译这一段"),
    ]) func passesTheWordsOn(_ s: String, _ who: String, _ what: String) { #expect(Relay.match(s, front: false) == .init(who, what)) }

    @Test func itMeansTheOneInFront() {
        for s in ["跟它说继续", "跟他说继续", "让它继续"] {
            #expect(Relay.match(s, front: true) == .init(nil, "继续")); #expect(Relay.match(s, front: false) == nil)
        }
    }
    @Test(arguments: ["打开 Claude", "跟 Claude 聊聊", "让 Claude", "跟张伟说我晚点到", "告诉李娜材料好了", "Claude 是什么", "让屏幕亮一点", "问一下明天的天气", "跟 Claude 说", "跟 Claude 说。", "往下滑"])
    func leavesTheRestAlone(_ s: String) { #expect(Relay.match(s, front: false) == nil) }

    /// All of these are what the recogniser really made of the names.
    @Test(arguments: [("让 Clock把测试跑一遍", "Claude"), ("问一下 Jaminie今天几号", "Gemini"), ("让 Jemminie继续", "Gemini"), ("让 Depsek翻译这一段", "DeepSeek"), ("叫 Kimmy总结一下", "Kimi"), ("告诉 Crsir改用中文回复", "Cursor"), ("跟 Grow说继续", "Grok"), ("跟 Todex说先别提交", "Codex"), ("让 Deep翻译这一段", "DeepSeek"), ("让 Cloth把测试跑一遍", "Claude")])
    func guessesMisheardNames(_ s: String, _ who: String) { #expect(Relay.match(s, front: false, reachable: { _ in true })?.agent == who) }
    @Test(arguments: ["让 Word保存一下", "让 Chrome打开新标签", "跟 Lark说一声", "告诉 Lisa我到了", "跟 Tom说晚点到", "让 Slack静音", "告诉 David材料好了", "让 Excel求和", "跟 Kevin说好的", "问 Jimmy来不来", "跟 Cindy说一下", "让 Notion新建一页", "告诉 Grace开会了", "跟 Claire说我晚点到", "告诉 Chris我到了", "跟 Carson说一声谢谢", "问 Kim来不来", "告诉 Cody材料好了"])
    func doesNotTakePeopleForAgents(_ s: String) { #expect(Relay.match(s, front: false, reachable: { _ in true }) == nil, "\(String(describing: Relay.match(s, front: false, reachable: { _ in true })))") }
    @Test func guessesOnlyWhatIsThere() {
        #expect(Relay.match("问一下 Jaminie今天几号", front: false) == nil); #expect(Relay.match("问一下 Jaminie今天几号", front: false, reachable: { _ in true }, taken: { _ in true }) == nil)
    }
    @Test func knowsAnAgentInFront() {
        #expect(Relay.isAgent(app: "Claude", title: "", bundleID: "x")); #expect(Relay.isAgent(app: "Codex 西雅图", title: "", bundleID: "x")); #expect(Relay.isAgent(app: "终端", title: "", bundleID: "com.apple.Terminal"))
        #expect(Relay.isAgent(app: "Safari浏览器", title: "ChatGPT", bundleID: "com.apple.Safari")); #expect(!Relay.isAgent(app: "Safari浏览器", title: "天气预报", bundleID: "com.apple.Safari"))
        #expect(!Relay.isAgent(app: "微信", title: "Claude 交流群", bundleID: "com.tencent.xinWeChat")); #expect(!Relay.isAgent(app: "备忘录", title: "", bundleID: "com.apple.Notes"))
    }
}

@Suite struct RedPacketTests {
    func at(_ name: String, _ y: Int, x: Int = 400) -> ScreenItem { ScreenItem(kind: "文字", name: name, frame: CGRect(x: x, y: y, width: 80, height: 16), source: .text) }
    @Test(arguments: ["抢红包", "快抢红包！", "帮我抢一下红包", "打开红包", "领一下红包", "把红包领了", "拆开这个红包", "抢群里的红包"]) func asked(_ s: String) { #expect(RedPacket.isAsked(s)) }
    @Test(arguments: ["发红包", "给张伟发个红包", "红包是谁发的", "打开微信", "有人发红包就告诉我", "不要抢红包"]) func notAsked(_ s: String) { #expect(!RedPacket.isAsked(s)) }
    @Test func takesTheNewestUnopenedOne() {
        let old = [at("恭喜发财，大吉大利", 100), at("微信红包", 140)], opened = [at("恭喜发财，大吉大利", 300), at("已领取", 320), at("微信红包", 344)]
        #expect(RedPacket.newest(old + opened)?.frame.minY == 140); #expect(RedPacket.newest(opened) == nil); #expect(RedPacket.newest(old + [at("微信红包", 500)])?.frame.minY == 500)
        #expect(RedPacket.newest([at("微信红包封面上线了", 100)]) == nil)
    }
    @Test func readsWhatHappened() {
        #expect(RedPacket.chat([at("[微信红包]恭喜发财", 200), at("张伟：[微信红包]恭喜发财", 90)])?.frame.minY == 90)
        #expect(RedPacket.amount([at("恭喜发财，大吉大利", 1), at("8.88元", 2)]) == "8.88" && RedPacket.amount([at("12:30", 1), at("3个红包共10.00元", 2)]) == nil)
        #expect(RedPacket.button([at("张伟的红包", 1), at("開", 2)])?.name == "開" && RedPacket.refusal([at("手慢了，红包派完了", 1)]) != nil)
    }
}

/// The same behaviour in English.
@Suite struct EnglishTests {
    func en<T>(_ f: () throws -> T) rethrows -> T { try Lang.$forced.withValue(.en, operation: f) }
    @Test func followsTheMac() {
        #expect(Lang.system(["zh-Hans-CN", "en-US"]) == .zh && Lang.system(["en-GB"]) == .en && Lang.system(["fr-FR", "zh-Hans"]) == .en && Lang.system([]) == .en)
        #expect(Lang.en.speech(["fr-FR", "en-GB"]) == "en-GB" && Lang.en.speech(["fr-FR"]) == "en-US" && Lang.en.speech(["en"]) == "en-US" && Lang.zh.speech(["en-GB"]) == "zh-CN")
    }
    @Test(arguments: [("Scroll down.", 6), ("Please scroll down a bit", 2), ("scroll the page up", -6), ("Keep scrolling down.", 6), ("Scroll down two pages", 14), ("scroll to the bottom", 200), ("Go to the top.", -200), ("Can you scroll down a little more?", 2), ("go up", -6)])
    func scrolling(_ s: String, _ n: Int) { #expect(Reflex.match(s)?.command == .act(.scroll(n))) }
    @Test(arguments: ["next page of results please open it", "scroll down to the comments", "move the file down", "go up to the office", "Is the market down?"]) func notScrolling(_ s: String) { #expect(Reflex.match(s) == nil) }
    @Test func phrases() {
        for (s, c) in [("Stop!", Reflex.Command.stop), ("Hold on.", .stop), ("Never mind.", .cancel), ("Don’t.", .cancel), ("That's all.", .endSession), ("Bye!", .endSession), ("Go ahead.", .confirm), ("Keep going", .resume), ("Do it again.", .again), ("Stop listening.", .mute)] { #expect(Reflex.match(s)?.command == c, "\(s)") }
        #expect(Reflex.match("Could you refresh the page, please?")?.command == .act(.key(KeyCombo("r", ["cmd"]))))
        #expect(Reflex.isFiller("Um,") && Reflex.isFiller("you know") && !Reflex.isFiller("open it"))
    }
    @Test func opensApps() {
        let r = { (n: String) -> String? in ["notes": "Notes", "grokbot": "Grok Bot", "systemsettings": "System Settings"][n] }, w = WindowInfo(app: "Safari", title: "", pid: 1, frame: .zero)
        for (s, a) in [("Open Notes.", "Notes"), ("open the notes app", "Notes"), ("Launch Grok Bot", "Grok Bot"), ("Can you open System Settings?", "System Settings")] { #expect(Reflex.match(s, resolveApp: r)?.command == .act(.openApp(a)), "\(s)") }
        for s in ["switch to Safari", "Go back to Safari.", "go to the Safari window"] { #expect(Reflex.match(s, windows: [w], resolveApp: r)?.command == .act(.focusWindow(w)), "\(s)") }
        for s in ["open the second link", "open notes and write milk", "start recording"] { #expect(Reflex.match(s, windows: [w], resolveApp: r) == nil, "\(s)") }
    }
    @Test func sentenceEnds() {
        for s in ["Open the chat with Sam.", "Zoom in", "Turn it on.", "What does this say?", "Log in"] { #expect(Endpointer.looksFinished(s), "\(s)") }
        for s in ["Open the", "Tell Sam that I am going to", "Search for flights and", "Ask", "Write an email to my", "Click the,"] { #expect(!Endpointer.looksFinished(s), "\(s)") }
    }
    @Test func showsAndAsksInEnglish() throws {
        try en {
            #expect(Action.click(item("开关", "Bluetooth (on)")).summary == "Turn off Bluetooth (now on)" && Action.click(item("按钮", "Send")).summary == "Click the Send button" && Action.scroll(6).summary == "Scroll down")
            var s = ScreenState(); s.app = "Mail"; s.windowTitle = "Inbox"; s.items = [item("按钮", "Reply"), item("开关", "Wi-Fi (off)")]
            let r = DecisionRequest(heard: "Reply to this", state: s, actions: Candidates.build(goal: "Reply to this", state: s), history: ["Open Mail"], before: ["x"], known: ["y"])
            let body = String(decoding: r.body(model: "a/b"), as: UTF8.self)
            #expect(!body.isEastAsian, "Chinese left in the question: \(body.unicodeScalars.filter { $0.value > 0x2E80 }.map(String.init).joined())")
            #expect(!Notebook.blank.isEastAsian && !Notebook.acks.joined().isEastAsian)
            guard case .deny(let why) = Gate.direct(.click(item("按钮", "Delete")), goal: "Show me this email", bundleID: "x") else { Issue.record("deleted without being told"); return }
            #expect(!why.isEastAsian)
        }
    }
    @Test func onlyWhatWasAskedFor() {
        let send = Action.click(item("按钮", "Send"))
        for g in ["Reply that I'm late and send it", "Text Sam I'm on my way", "Tell Sam I'm late", "Open Mail and email Sam the notes", "Can you call Sam?", "Let Sam know I'm late", "Please order it"] { #expect(Gate.direct(send, goal: g, bundleID: "x") == .allow, "\(g)") }
        for g in ["Open display settings", "Show the reordered list", "Read the postscript", "I recall this one", "Looks great", "Show me this email", "Read the last message", "Open the text file", "Tell me what the post says", "Let me see the order", "Go to the commit list"] { guard case .deny = Gate.direct(send, goal: g, bundleID: "x") else { Issue.record("sent on “\(g)”"); return } }
    }
    @Test(arguments: [("Tell Claude to run the tests.", "Claude", "run the tests."), ("Ask ChatGPT what changed today?", "ChatGPT", "what changed today?"), ("Please tell Claude Code not to commit yet", "Claude Code", "not to commit yet"), ("Let Codex know that the build is broken", "Codex", "the build is broken"),
                      ("Say continue to Grok Bot.", "Grok Bot", "continue"), ("Can you ask Cursor to rename this file", "Cursor", "rename this file"), ("tell cloud to summarize this", "Claude", "summarize this"), ("Ask Doubao for a recipe", "豆包", "for a recipe"), ("message chat GPT hello there", "ChatGPT", "hello there")])
    func passesTheWordsOn(_ s: String, _ who: String, _ what: String) { #expect(Relay.match(s, front: false, reachable: { _ in true }) == .init(who, what), "\(String(describing: Relay.match(s, front: false)))") }
    @Test func itMeansTheOneInFront() { #expect(Relay.match("Tell it to continue.", front: true) == .init(nil, "continue.") && Relay.match("Tell it to continue.", front: false) == nil) }
    @Test(arguments: ["Tell Sam I'm late", "Ask deep questions about this", "Tell Claudia to call me", "Tell Clyde to call me", "Open Claude", "Ask Claude", "What is Claude?", "Ask the cloud team to call", "Tell Grace to come", "clock in", "Let me know when it's done", "Say hello to everyone"])
    func leavesTheRestAlone(_ s: String) { #expect(Relay.match(s, front: false, reachable: { _ in true }) == nil, "\(String(describing: Relay.match(s, front: false, reachable: { _ in true })))") }
    @Test func namesTheRecogniserGetsWrongInEnglish() {
        #expect(Relay.match("Tell Grock Bob to continue.", front: false) == .init("Grok Bot", "continue."))
        #expect(Relay.match("Ask Jemmy and I what the weather is like.", front: false) == .init("Gemini", "what the weather is like."))
        #expect(Relay.match("Ask Jemini to summarize this page", front: false) == .init("Gemini", "summarize this page"))
        #expect(Relay.match("Code X to fix the failing test.", front: false) == .init("Codex", "fix the failing test."))
        for s in ["it to me", "Close to me", "Tell Bob to continue", "Ask Jimmy and I'll pay", "Tell Jimmy and Ann to come"] { #expect(Relay.match(s, front: false) == nil) }
    }
    @Test func anAppByAnotherName() {
        for t in ["Remember, when I say Notepad, open TextEdit.", "Remember when I say Notepad. Open TextEdit", "When I say open Notepad, open TextEdit", "Whenever I say Notepad, I mean TextEdit."] { #expect(Notebook.taught(t) == .init("Notepad", "TextEdit")) }
        for t in ["Open Notepad", "When I say go, open the door for me and then tell everyone outside to come in", "Say yes, boss", "When does it open"] { #expect(Notebook.taught(t) == nil) }
        for t in ["From now on, answer with yes, boss.", "From now on, answer with. Yes, boss.", "From now on say yes, boss"] { #expect(Notebook.ackTaught(t)?.lowercased() == "yes, boss") }
        #expect(Notebook.ackTaught("Say yes, boss") == nil)
    }
    @Test func aTextOfSeveralLinesIsTypedWhole() {
        func read(_ s: String, by n: Int) -> [ScriptLine] { var r = Script(), out: [ScriptLine] = [], c = Array(s)[...]; while !c.isEmpty { out += r.feed(String(c.prefix(n))); c = c.dropFirst(n) }; return out + r.finish() }
        let s = "SAY Here it is\nSTEP click the page\nTYPE In the abyss,\nOpen your eyes,\n\nthe light is gone.\nKEY cmd+s\nTYPE one\\ntwo\nDONE"
        for n in [1, 3, 50, 500] { #expect(read(s, by: n) == [.say("Here it is"), .step("click the page"), .type("In the abyss,\nOpen your eyes,\n\nthe light is gone."), .key(KeyCombo("s", ["cmd"])), .type("one\ntwo"), .done]) }
    }
    @Test func newTextGoesOverOldTextOnlyWhenAsked() {
        for s in ["把这段改成英文", "清空，重新写一首诗", "把全文翻译成英文", "Rewrite this in a friendlier tone", "Make it shorter", "Delete everything and start over"] { #expect(Script.replaces(s)) }
        for s in ["帮我写一首深海的诗", "写一封邀请信", "Write a short poem about the deep sea.", "Write an email to Tom", "Add milk to the list"] { #expect(!Script.replaces(s)) }
    }
    @Test func addressesAreOpenedNotTyped() {
        #expect(Page.isAddress("https://mail.google.com")); #expect(Page.isAddress(" https://a.example/x?y=1\n")); #expect(!Page.isAddress("see https://a.example")); #expect(!Page.isAddress("hello"))
        #expect(Page.isAddressBar("地址和搜索栏")); #expect(Page.isAddressBar("Address and search bar")); #expect(!Page.isAddressBar("收件地址")); #expect(!Page.isAddressBar("Subject"))
        #expect(Page.meansAddressBar("点一下地址栏")); #expect(!Page.meansAddressBar("打开我的邮箱"))
    }
    @Test func aMailIsOneAddress() {
        #expect(Page.url("https://a.example/?su=新年 好&body=你好%0A谢谢 100%")?.absoluteString == "https://a.example/?su=%E6%96%B0%E5%B9%B4%20%E5%A5%BD&body=%E4%BD%A0%E5%A5%BD%0A%E8%B0%A2%E8%B0%A2%20100%25")
        #expect(Page.url("https://a.example/x?y=%E4%BD%A0#z")?.absoluteString == "https://a.example/x?y=%E4%BD%A0#z")
        let m = Page.mail(to: "a@b.example", subject: "新年 & 好", body: "你好\n再见", gmail: true)
        #expect(m == "https://mail.google.com/mail/?view=cm&fs=1&to=a@b.example&su=%E6%96%B0%E5%B9%B4%20%26%20%E5%A5%BD&body=%E4%BD%A0%E5%A5%BD%0A%E5%86%8D%E8%A7%81")
        #expect(Page.shown(m).contains("“新年 & 好”")); #expect(Page.shown("https://a.example/x?y=1").hasSuffix(" a.example/x")); #expect(Page.mail(to: "a@b.example", subject: "s", body: "b", gmail: false) == "mailto:a@b.example?subject=s&body=b")
        var sp = Script(); let got = sp.feed("SAY 写好了\nMAIL a@b.example | 新年快乐 | 您好：\n\n谢谢您。\\n祝好\nDONE\n") + sp.finish()
        #expect(got == [.say("写好了"), .mail(to: "a@b.example", subject: "新年快乐", body: "您好：\n\n谢谢您。\n祝好"), .done])
        for s in ["给客户写一封新年邮件，谢谢他这一年的支持，标题你来定", "帮我写封邮件，约朋友这周六去潜水", "Write an email to Tom about Friday", "Draft a mail to the client"] { #expect(Page.writesMail(s)) }
        for s in ["打开我的邮箱", "写得很好，发出去吧", "点写邮件", "Open my mail", "Reply to this email", "帮我写一首深海的诗"] { #expect(!Page.writesMail(s)) }
    }
    @Test func aMeetingIsOneStep() throws {
        let from = try #require(Page.moment("2027-01-01 16:00")), to = try #require(Page.moment("2027-01-01 17:00")); #expect(to.timeIntervalSince(from) == 3600)
        #expect(ScriptLine("EVENT 飞书会议 | 2027-01-01 16:00 | 2027-01-01 17:00") == .event("飞书会议", from: "2027-01-01 16:00", to: "2027-01-01 17:00"))
        #expect(ScriptLine("EVENT 飞书会议 | 明天 | 后天") == nil); #expect(ScriptLine("EVENT 会 | 2027-01-01 17:00 | 2027-01-01 16:00") == nil)
        let u = Page.feishuEvent("周会 A&B", from: from, to: to); #expect(URL(string: u) != nil); #expect(Page.shown(u).contains("“周会 A&B”")); #expect(u.contains("startTime=\(Int(from.timeIntervalSince1970))&"))
        #expect(Page.calendarFile("a, b", from: from, to: to).contains("SUMMARY:a\\, b\r\n"))
        for s in ["帮我约一个飞书会议，明天下午四点到五点", "新建日程，周五 15:00 体检，开会", "Schedule a meeting tomorrow at 4 pm"] { #expect(Page.makesEvent(s)) }
        for s in ["播放最新的一期视频", "看看他最近发的文章", "Play the latest video", "Open her newest post"] { #expect(Page.wantsNewest(s)) }
        for s in ["播放第一个视频", "最近怎么样", "打开视频会议", "Play the video", "What is the latest news"] { #expect(!Page.wantsNewest(s)) }
        for s in ["告诉 Kin 明天十点开会", "打开飞书", "今天有什么会", "Open the meeting"] { #expect(!Page.makesEvent(s)) }
    }
    @Test func theSameTextOnceMore() {
        let poem = "In depths where sunlight fades to black,\nSilent giants wander back.\nBioluminescent sparks ignite,\nThe endless, cold, and dark delight."
        #expect(Script.repeats(poem, poem)); #expect(Script.repeats("In depths where sunlight fades to black,\nThe silent giants wander back.\nWith glowing eyes and ancient grace,\nThey rule the cold, forgotten space.", poem))
        #expect(Script.repeats("嘿，这周六一起去潜水吗？期待你的回复！", "嗨，这周六一起去潜水吗？期待你的回复。"))
        for (a, b) in [("Diving Trip This Saturday!", "Hey, want to go diving this Saturday? Let me know if you're in!"), ("milk", "eggs"), ("Buy milk tomorrow", "Call the dentist on Monday"), ("第一段讲海面的光和浪。", "第二段讲深海里的黑暗和安静。")] { #expect(!Script.repeats(b, a)) }
    }
    @Test func pausesLeaveNoRowsOfFullStops() {
        for (a, b) in [("Go diving on Saturday.. and give it a subject.", "Go diving on Saturday and give it a subject."), ("Open notes and write... Buy milk", "Open notes and write. Buy milk"), ("Ready?. Then go", "Ready? Then go"), ("Version 1.5 is out.", "Version 1.5 is out."), ("Wait...", "Wait."), ("what is this?", "What is this?"), ("往下滑", "往下滑")] { #expect(Punctuation.tidy(a) == b) }
    }
    /// What the recogniser really wrote for the two names, spoken by several voices.
    @Test func grokBotIsNotGrokBuild() {
        for t in ["打开 grockbop", "打开 grockbut", "打开 grockbo", "打开 Grok Bot", "打开grok bot", "打开格罗克波特", "打开古罗克 bot", "打开 grok but", "打开 growbot"] { #expect(Relay.tidy(t).filter { $0 != " " } == "打开GrokBot", "\(t): \(Relay.tidy(t))") }
        for t in ["打开 gropbild", "打开古罗克 bild", "打开 Grok build", "打开格罗克比尔德", "打开 grockbuilt", "打开 grok bill"] { #expect(Relay.tidy(t).filter { $0 != " " } == "打开GrokBuild", "\(t): \(Relay.tidy(t))") }
        #expect(Relay.tidy("让 grockbot做一个网页，再打开 gropbild看看") == "让 Grok Bot做一个网页，再打开 Grok Build看看")
        #expect(Relay.match(Relay.tidy("让 grockbop做一个网页"), front: false) == .init("Grok Bot", "做一个网页"))
        for t in ["打开微信", "打开 Google", "用 Grok 查一下", "格罗宁根在哪", "买两根胡萝卜", "ask Grok but not now", "打开 GitHub", "跟 Bob 说 grab a boat", "把 group bought 翻译一下"] { #expect(Relay.tidy(t) == t, "\(t): \(Relay.tidy(t))") }
        #expect(Relay.known("grock bob") == "Grok Bot" && Relay.known("grok built") == "Grok Build" && Relay.known("WeChat") == nil && Relay.known("the second link") == nil)
    }
    @Test func theNameThatWasSaidCounts() {
        let apps = ["Grok Bot", "Grok Build", "Google Chrome", "Google Drive", "WeChat"]
        func m(_ c: String, _ g: String) -> String { Relay.meant(c, goal: g, apps: apps) }
        #expect(m("Grok Build", "打开Grok Bot让它做个网页") == "Grok Bot" && m("Grok Bot", "打开 grok build") == "Grok Build" && m("Google Drive", "open Google Chrome") == "Google Chrome")
        #expect(m("Grok Build", "不是 Grok Build，是 Grok Bot") == "Grok Bot" && m("Grok Build", "别打开 Grok Build，打开 Grok Bot") == "Grok Bot" && m("Grok Bot", "不是 Grok Build，是 Grok Bot") == "Grok Bot")
        #expect(m("Grok Build", "打开 Grok Bot 和 Grok Build") == "Grok Build" && m("Grok Build", "打开 Cursor") == "Grok Build" && m("WeChat", "打开 Grok Bot") == "WeChat")
    }
    @Test func twoAppsAreKeptApart() {
        for t in ["Grok Bot 不等于 Grok Build", "Grok Bot 不是 Grok Build，别打开错了", "记住，Grok Bot 不等于 Grok Build。", "Remember that Grok Bot is not Grok Build."] { let d = Notebook.different(t); #expect(d?.0 == "Grok Bot" && d?.1 == "Grok Build", "\(t): \(String(describing: d))"); #expect(Notebook.taught(t) == nil, "\(t)") }
        for t in ["Grok Bot 就是 Grok Build", "这个不是 Orca", "Grok Bot 不是很好用"] { #expect(Notebook.different(t) == nil, "\(t)") }
        var b = Notebook("## 常用词\n- 古罗伯 = Grok Bot\n- Grok Bot = Grok Build\n## 记住的事\n"); #expect(b.keepApart("Grok Bot", "Grok Build") && b.words == [.init("古罗伯", "Grok Bot")] && b.facts.count == 1 && b.correct("打开Grok Bot") == "打开Grok Bot")
        let once = b.text; #expect(b.keepApart("Grok Build", "Grok Bot") && b.text == once)
    }
    @Test func noPersonIsTakenForClaudeInChineseEither() { for s in ["让 Claudia给我打电话", "跟 Clyde说我到了"] { #expect(Relay.match(s, front: false, reachable: { _ in true }) == nil) } }
    @Test func memory() {
        en {
            for s in ["When I say rock bot, I mean Grok Bot.", "Remember that rock bot means Grok Bot", "Please remember, when I say \"rock bot\" it means Grok Bot", "rock bot = Grok Bot"] { #expect(Notebook.taught(s) == .init("rock bot", "Grok Bot"), "\(s): \(String(describing: Notebook.taught(s)))") }
            for s in ["Remember that my meeting is at three", "Remember I don't eat meat", "What does this mean?"] { #expect(Notebook.taught(s) == nil, "\(s)") }
            var b = Notebook(); #expect(b.learn(.init("rock", "Grok")) && b.remember("The user does not eat meat") && b.answer(with: "Aye aye, captain")); b.wait(1.4)
            #expect(b.correct("open Rock, not the rocket") == "open Grok, not the rocket" && b.facts == ["The user does not eat meat"] && b.ack == "Aye aye, captain" && b.pause == 1.4 && !b.text.isEastAsian && Notebook(b.text) == b)
            #expect(b.namedToForget("Forget rock.") == .init("rock", "Grok") && b.forget("eat meat") != nil && b.facts.isEmpty)
            var old = Notebook("# 我的\n## 常用词\n- 奥卡 = Orca\n## 记住的事\n"); #expect(old.remember("Likes dark mode") && old.text.components(separatedBy: "##").count == 3)   // a document begun in Chinese is carried on
            for s in ["Say yes boss instead of OK", "From now on, say yes boss instead of okay.", "Change OK to yes boss", "Change as you wish to yes boss", "Instead of saying OK, say yes boss"] { #expect(Notebook.ackTaught(s) == "yes boss", "\(s)") }
            #expect(Notebook.ackTaught("Change the title to yes boss") == nil && Notebook.ackTaught("Reply okay to Sam") == nil)
            #expect(Notebook.patience("Let me finish!") == 1 && Notebook.patience("Respond faster") == -1 && Notebook.patience("Finish the report") == 0)
            #expect(Notebook.isAsked("Remember I don't eat meat") && Notebook.isDirect("Remember I don't eat meat") && !Notebook.isAsked("Open the calendar") && Notebook.claimsChange("OK, noted.") && !Notebook.claimsChange("There is a note"))
        }
    }
    @Test func itsOwnVoice() {
        #expect(Echo.matches("the review moved to three", said: "Sam says the review moved to three on Friday.") && Echo.matches("", said: "Done"))
        #expect(!Echo.matches("yes", said: "Send it, yes or no?") && !Echo.matches("scroll down", said: "I scrolled down the page for you") && !Echo.matches("open the settings and turn off bluetooth", said: "Sam says the review moved to three on Friday."))
        #expect(Echo.matches("评审改到下午三点", said: "张伟说周五的评审改到下午三点") && !Echo.matches("打开微信", said: "张伟说周五的评审改到下午三点"))
    }
}

@Suite struct ChordTests {
    /// Plays keys to the shortcut the way the app does, with its timer, and returns what reached the other apps and when it fired.
    private func play(_ keys: [(String, Double)]) -> (out: [String], fired: [Double]) {
        var c = Chord(), out: [String] = [], kept: [String] = [], fired: [Double] = []
        func follow(_ v: Chord.Verdict, _ e: String?, _ t: Double) {
            if v.release { out += kept }
            if v.release || v.fire { kept = [] }
            if v.fire { fired.append(t) }
            if let e { if v.fate == .pass { out.append(e) } else if v.fate == .keep { kept.append(e) } }
        }
        func wait(until t: Double) { while let d = c.due, d <= t { follow(c.tick(at: d), nil, d) } }
        for (e, t) in keys.sorted(by: { $0.1 < $1.1 }) {
            wait(until: t); let k: Chord.Key = e.hasSuffix("q") ? .q : e.hasSuffix("_") ? .space : .other
            // "+q" goes down, "-q" up, "=q" repeats, "+⌘q" goes down with a modifier
            follow(e.hasPrefix("-") ? c.lift(k, at: t) : c.press(k, plain: !e.contains("⌘"), again: e.hasPrefix("="), at: t), e, t)
        }
        wait(until: 1e6); return (out, fired)
    }
    @Test func together() {
        let r = play([("+q", 1), ("+_", 1.06), ("-q", 1.3), ("-_", 1.32)])
        #expect(r.out.isEmpty && r.fired.count == 1 && r.fired[0] < 1.19)
        #expect(play([("+q", 1), ("+_", 1.0), ("-_", 1.2), ("-q", 1.2)]).out.isEmpty)
    }
    @Test func spaceTappedWhileQIsHeld() {
        let r = play([("+q", 1), ("+_", 1.4), ("-_", 1.45), ("-q", 1.6)])
        #expect(r.out.isEmpty && r.fired == [1.45])
    }
    @Test func spaceAHairEarly() {   // Space was already handed on, and so must be its end
        let r = play([("+_", 1), ("+q", 1.02), ("-q", 1.2), ("-_", 1.25)])
        #expect(r.out == ["+_", "-_"] && r.fired.count == 1)
        #expect(play([("+_", 1), ("+q", 1.02), ("-q", 1.08), ("-_", 1.12)]).fired == [1.08])
    }
    @Test func onAndOffAgain() {
        let once = [("+q", 1.0), ("+_", 1.05), ("=_", 1.5), ("=_", 1.6), ("-_", 1.7), ("-q", 1.75)], r = play(once + once.map { ($0.0, $0.1 + 1) })
        #expect(r.out.isEmpty && r.fired.count == 2)
    }
    @Test func aLostKeyUpDoesNotBlockTheKeyboard() {
        #expect(play([("+q", 1), ("+_", 1.05), ("+_", 4), ("-_", 4.1), ("+q", 5), ("-q", 5.1)]).out == ["+_", "-_", "+q", "-q"])
        #expect(play([("+q", 1), ("+_", 1.05), ("+q", 1.6), ("+_", 1.65), ("-q", 1.9), ("-_", 1.9)]).fired.count == 2)
    }
    @Test(arguments: [
        [("+q", 1.0), ("-q", 1.08), ("+_", 1.15), ("-_", 1.2)],                    // one after the other
        [("+q", 1.0), ("+_", 1.09), ("-q", 1.14), ("-_", 1.18)],                   // rolling from one to the next
        [("+_", 1.0), ("+q", 1.03), ("-_", 1.07), ("-q", 1.12)],                   // and the other way round
        [("+a", 1.0), ("-a", 1.05), ("+q", 1.2), ("+_", 1.25), ("-_", 1.45), ("-q", 1.5)],   // in the middle of a word
        [("+q", 1.0), ("+u", 1.05), ("-q", 1.1), ("-u", 1.12)], [("+⌘q", 1.0), ("-q", 1.1)], [("+q", 1.0), ("+⌘_", 1.1), ("-_", 1.2), ("-q", 1.3)],
        [("+q", 1.0), ("=q", 1.9), ("=q", 1.95), ("+_", 2.0), ("-_", 2.1), ("-q", 2.2)],      // a Q held for long is just a Q
    ]) func typingIsLeftAlone(_ keys: [(String, Double)]) {
        let r = play(keys); #expect(r.out == keys.map(\.0) && r.fired.isEmpty)
    }
    /// Ten thousand made-up key presses with the overlaps of a fast typist: nothing lost, nothing out of order, nothing started.
    @Test func longTyping() {
        var g = SplitMix(state: 7), t = 1.0, keys: [(String, Double)] = []
        for _ in 0..<10_000 {
            let k = ["q", "q", "_", "_", "a", "u"][Int.random(in: 0..<6, using: &g)]
            t += Int.random(in: 0..<20, using: &g) == 0 ? 2 : .random(in: 0.13...0.3, using: &g)
            keys += [("+" + k, t), ("-" + k, t + .random(in: 0.05...0.12, using: &g))]   // let go at most 0.12 after going down, so the next key overlaps a little or not at all
        }
        var rolled: [(String, Double)] = []; t = 1
        for i in 0..<5_000 {   // a Q and a Space after every pause, always overlapping
            let a = i % 2 == 0 ? "q" : "_", b = a == "q" ? "_" : "q", gap = Double.random(in: 0.05...0.12, using: &g), over = Double.random(in: 0.005...0.09, using: &g)
            rolled += [("+" + a, t), ("+" + b, t + gap), ("-" + a, t + gap + over), ("-" + b, t + gap + over + 0.05)]; t += 1.5
        }
        for s in [keys, rolled] { let r = play(s); #expect(r.fired.isEmpty && r.out == s.sorted { $0.1 < $1.1 }.map(\.0)) }
    }
}

@Suite struct UsageTests {
    @Test func bothKindsOfModel() {
        #expect(Usage(answer: ["usage": ["prompt_tokens": 27, "completion_tokens": 5, "total_tokens": 32, "cost": 0.0000064]]) == Usage(tokens: 32, cost: 0.0000064))
        #expect(Usage(answer: ["usage": ["input_tokens": 310, "output_tokens": 12, "cost": 0.00002]]) == Usage(tokens: 322, cost: 0.00002))
        #expect(Usage(answer: ["choices": []]) == Usage())
    }
    @Test func words() {
        let long = Usage(tokens: 48_210, cost: 1.234, seconds: 3792.9, sessions: 3)
        Lang.$forced.withValue(.zh) {
            #expect(Usage(tokens: 3215, cost: 0.0004, seconds: 72).text == "01:12 · 3215 token · $0.0004" && Usage(seconds: 5).text == "00:05")
            #expect(long.text == "1:03:12 · 4.8 万 token · $1.23" && long.summary == "3 次 · 1 小时 3 分 · 4.8 万 token · $1.23" && Usage().summary == "还没用过" && Usage(seconds: 59.9, sessions: 1).summary.hasPrefix("1 次 · 59 秒"))
        }
        Lang.$forced.withValue(.en) {
            #expect(Usage(tokens: 950).amount == "950" && Usage(tokens: 48_210).amount == "48.2K" && Usage(tokens: 2_300_000).amount == "2.3M")
            #expect(long.summary == "3 sessions · 1 h 3 min · 48.2K tokens · $1.23" && Usage(tokens: 950, cost: 0.0001, seconds: 1500, sessions: 1).summary == "1 session · 25 min · 950 tokens · $0.0001")
        }
    }
    @Test func daysAndTotals() throws {
        let zone = try #require(TimeZone(identifier: "Asia/Shanghai")), f = ISO8601DateFormatter(); var l = Ledger()
        func add(_ u: Usage, _ t: String) throws { l.add(u, on: try #require(f.date(from: t)), zone: zone) }
        try add(Usage(tokens: 10, seconds: 30, sessions: 1), "2026-12-31T23:59:50+08:00"); try add(Usage(tokens: 5, seconds: 30), "2027-01-01T00:00:20+08:00")   // one session across midnight
        try add(Usage(tokens: 100, seconds: 60, sessions: 1), "2026-12-26T00:00:00+08:00"); try add(Usage(tokens: 1000, seconds: 60, sessions: 1), "2026-12-25T23:59:59+08:00")
        #expect(l.days.keys.sorted() == ["2026-12-25", "2026-12-26", "2026-12-31", "2027-01-01"])
        let now = try #require(f.date(from: "2027-01-01T09:00:00+08:00"))
        #expect(l.total(days: 1, until: now, zone: zone) == Usage(tokens: 5, seconds: 30))
        #expect(l.total(days: 7, until: now, zone: zone).tokens == 115)   // December 26 is the seventh day back
        #expect(l.total() == Usage(tokens: 1115, seconds: 180, sessions: 3))
    }
    @Test func file() throws {
        let dir = FileManager.default.temporaryDirectory.appending(path: UUID().uuidString), file = dir.appending(path: "VoiceDive/usage.json"); defer { try? FileManager.default.removeItem(at: dir) }
        #expect(Ledger(file: file) == Ledger())
        var l = Ledger(); l.add(Usage(tokens: 7, cost: 0.5, seconds: 1.5, sessions: 1)); l.add(Usage()); try l.write(to: file)
        #expect(Ledger(file: file) == l)
        try Data(#"{"2026-12-31":{"tokens":3,"later":true}}"#.utf8).write(to: file); #expect(Ledger(file: file).total() == Usage(tokens: 3))
        try Data("{ not json".utf8).write(to: file); #expect(Ledger(file: file) == Ledger())
        let left = try FileManager.default.contentsOfDirectory(atPath: file.deletingLastPathComponent().path)
        #expect(left.count == 1 && left[0].hasPrefix("usage.damaged-"))   // kept, not lost
    }
}
