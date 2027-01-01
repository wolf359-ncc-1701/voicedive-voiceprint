import AppKit
import Combine
import SwiftUI
import DiveCore

@MainActor final class App: NSObject, NSApplicationDelegate, NSMenuDelegate {
    let agent = Agent()
    lazy var setup = Setup(agent.brain)
    var panel: Panel!, item: NSStatusItem!, welcome: WelcomeWindow?, voiceprintWindow: VoiceprintWindow?, hotkey: Hotkey!, watch: Any?
    private func entry(_ a: Selector?, _ key: String = "") -> NSMenuItem { let i = NSMenuItem(title: "", action: a, keyEquivalent: key); i.target = self; return i }
    private lazy var talk = entry(#selector(toggle))
    private lazy var window = entry(#selector(showOrHide))
    private lazy var voice = entry(#selector(speak))
    private lazy var ack = entry(nil)
    private lazy var ask = entry(#selector(askFirst))
    private lazy var voiceprint = entry(nil)
    private lazy var memory = entry(#selector(openMemory))
    private lazy var set = entry(#selector(openSetup))
    private lazy var language = entry(nil)
    private lazy var stats = entry(nil)
    private let quit = NSMenuItem(title: "", action: #selector(NSApplication.terminate(_:)), keyEquivalent: "q")

    func applicationDidFinishLaunching(_ n: Notification) {
        NSApp.mainMenu = Self.mainMenu()
        if Keychain.given == nil { agent.books = URL.applicationSupportDirectory.appending(path: "VoiceDive/usage.json") }
        agent.silent = !(UserDefaults.standard.object(forKey: "voice") as? Bool ?? true)
        #if DEBUG || FILM
        Film.watch(agent)
        #endif
        panel = Panel { HUD(agent: agent, place: $0, start: { [weak self] in self?.toggle() }, setUp: { [weak self] in self?.openSetup() }, openVoiceprint: { [weak self] in self?.openVoiceprint() }) }
        item = NSStatusBar.system.statusItem(withLength: NSStatusItem.squareLength); item.button?.image = Look.menuBar(on: false)
        let m = NSMenu(); m.delegate = self; m.autoenablesItems = false
        for i in [talk, .separator(), window, voice, ack, ask, voiceprint, .separator(), memory, set, language, .separator(), stats, quit] { m.addItem(i) }
        item.menu = m
        hotkey = Hotkey { [weak self] in MainActor.assumeIsolated { self?.toggle() } }
        watch = agent.$mode.map { $0 != .off }.removeDuplicates().sink { [weak self] on in self?.item.button?.image = Look.menuBar(on: on) }
        agent.voiceprint.prepareIfNeeded()
        if !Setup.finished, Permission.missing.isEmpty, agent.brain.key != nil { Setup.finished = true }   // set up by an earlier version
        guard Setup.finished else { openSetup(); return }
        panel.show()   // stays when a session ends; only the menu puts it away
        if !CommandLine.arguments.contains("--quiet") { toggle() }   // an update in the background must not switch the microphone on
    }
    func applicationWillTerminate(_ n: Notification) { agent.voiceprint.cancelEnrollment(); if agent.mode != .off { agent.end() } }   // the last minutes count as well
    /// Opening the app again brings back whatever window belongs on the screen.
    func applicationShouldHandleReopen(_ s: NSApplication, hasVisibleWindows: Bool) -> Bool { if let w = welcome { w.makeKeyAndOrderFront(nil) } else if Setup.finished { panel.show() } else { openSetup() }; return false }

    func menuNeedsUpdate(_ m: NSMenu) {
        talk.title = agent.mode == .off ? L("开始说话", "Start Talking") : L("结束会话", "End Session"); talk.badge = NSMenuItemBadge(string: L("Q + 空格", "Q + Space")); window.title = panel.isVisible ? L("隐藏 VoiceDive", "Hide VoiceDive") : L("显示 VoiceDive", "Show VoiceDive"); voice.title = L("语音回复", "Spoken Replies"); ask.title = L("发送、删除、付款前先问我", "Ask Before Sending, Deleting or Paying")
        memory.title = L("记忆文档…", "Memory Document…"); set.title = L("权限与连接…", "Permissions & Connection…"); quit.title = L("退出 VoiceDive", "Quit VoiceDive")
        agent.memory.reload(); let now = agent.memory.book.ack ?? Notebook.usualAck
        ack.title = L("应声：\(now)", "Answers With “\(now)”"); ack.submenu = list((Notebook.acks.contains(now) ? [] : [now]) + Notebook.acks, chosen: now, #selector(pickAck)); ack.submenu?.addItem(.separator())
        let other = entry(#selector(writeAck)); other.title = L("自己写一句…", "Something Else…"); ack.submenu?.addItem(other)
        language.title = L("语言 Language", "Language 语言"); language.submenu = list(Lang.allCases.map(\.name), chosen: Lang.current.name, #selector(pickLanguage))
        let hasVoice = agent.voiceprint.profile != nil
        voiceprint.title = L("我的声音", "My Voice")
        let vm = NSMenu(); vm.autoenablesItems = false
        let enroll = entry(#selector(openVoiceprint)); enroll.title = hasVoice ? L("声纹设置…", "Voiceprint Settings…") : L("录入我的声纹…", "Enroll My Voice…"); vm.addItem(enroll)
        let only = entry(#selector(toggleVoiceprint)); only.title = L("只识别我的声音", "Only Recognize My Voice"); only.state = hasVoice && agent.voiceprint.enabled ? .on : .off; only.isEnabled = hasVoice; vm.addItem(only)
        if hasVoice {
            vm.addItem(.separator())
            let remove = entry(#selector(removeVoiceprint)); remove.title = L("删除本机声纹…", "Delete Voiceprint…"); vm.addItem(remove)
        }
        voiceprint.submenu = vm
        window.state = panel.isVisible ? .on : .off; voice.state = agent.silent ? .off : .on; ask.state = agent.askFirst ? .on : .off
        let sums = [(L("今天", "Today"), agent.ledger.total(days: 1)), (L("最近 7 天", "Last 7 Days"), agent.ledger.total(days: 7)), (L("全部", "All Time"), agent.ledger.total())].map { ($0, $1.summary) }, on = agent.mode != .off
        let m = NSMenu(); m.autoenablesItems = false; stats.title = L("用量统计", "Statistics"); stats.submenu = m
        for (t, s) in (agent.used.sessions > 0 ? [(on ? L("这次", "This Session") : L("上次", "Last Session"), agent.usedNow.text)] : []) + sums { let i = NSMenuItem(title: t, action: nil, keyEquivalent: ""); i.subtitle = s; m.addItem(i) }
    }
    private func list(_ titles: [String], chosen: String, _ a: Selector) -> NSMenu {
        let m = NSMenu(); for t in titles { let i = entry(a); i.title = t; i.state = t == chosen ? .on : .off; m.addItem(i) }; return m
    }
    @objc func pickAck(_ i: NSMenuItem) { if agent.memory.edit({ $0.answer(with: i.title) }) { agent.mouth.say(i.title, interrupt: true) } }
    @objc func writeAck() {
        let a = NSAlert(), f = NSTextField(frame: NSRect(x: 0, y: 0, width: 240, height: 24)); f.stringValue = agent.memory.book.ack ?? Notebook.usualAck
        a.messageText = L("听到吩咐时说什么？", "What should it say when it hears you?"); a.informativeText = L("十二个字以内，例如“好的老板”。", "Up to 30 characters, for example “Yes, boss”."); a.accessoryView = f; a.window.initialFirstResponder = f
        a.addButton(withTitle: L("保存", "Save")); a.addButton(withTitle: L("取消", "Cancel")); NSApp.activate()
        guard a.runModal() == .alertFirstButtonReturn else { return }
        let s = f.stringValue.trimmingCharacters(in: .whitespacesAndNewlines)
        if agent.memory.edit({ $0.answer(with: s) }) { agent.mouth.say(s, interrupt: true) } else { NSSound.beep() }
    }
    @objc func pickLanguage(_ i: NSMenuItem) { if let l = Lang.allCases.first(where: { $0.name == i.title }) { use(l) } }
    /// Changes everything at once: what is shown, said and listened for.
    private func use(_ l: Lang) {
        guard l != Lang.current else { return }
        if agent.mode != .off { agent.end() }
        Lang.current = l; UserDefaults.standard.set(l.rawValue, forKey: "lang"); NSApp.mainMenu = Self.mainMenu()
        agent.objectWillChange.send(); setup.objectWillChange.send(); Task { await Ear.fetch() }
    }

    @objc func toggle() {
        guard Setup.finished else { openSetup(); return }
        if agent.mode == .off { panel.show() }
        agent.toggle()
    }
    @objc func openSetup() {
        if agent.mode != .off { agent.end() }
        if let w = welcome { NSApp.activate(); w.makeKeyAndOrderFront(nil); return }
        if Setup.finished { setup.page = Permission.missing.isEmpty ? .model : .permissions }
        let icons = WelcomeWindow.icons(agent)
        let w = WelcomeWindow(Welcome(setup: setup, link: setup.link, agents: icons, example: { [agent] in agent.example }, language: { [weak self] in self?.use($0) }, done: { [weak self] in Setup.finished = true; self?.welcome?.close(); self?.toggle() }))
        w.closed = { [weak self] in
            guard let self else { return }
            self.welcome = nil; self.setup.rest(); NSApp.setActivationPolicy(.accessory)
            if Setup.finished { self.setup.page = .hello; self.panel.show() }
        }
        welcome = w; setup.watch(); NSApp.setActivationPolicy(.regular); NSApp.activate(); w.makeKeyAndOrderFront(nil)
    }
    @objc func showOrHide() { if panel.isVisible { panel.orderOut(nil) } else { panel.show() } }
    @objc func askFirst() { agent.askFirst.toggle() }
    @objc func openMemory() { agent.memory.open() }
    @objc func speak() { agent.speak(agent.silent) }
    @objc func openVoiceprint() {
        if agent.mode != .off { agent.end() }
        if let w = voiceprintWindow { NSApp.activate(); w.makeKeyAndOrderFront(nil); return }
        agent.voiceprint.resetPhase()
        let w = VoiceprintWindow(agent.voiceprint)
        w.closed = { [weak self] in
            guard let self else { return }
            self.agent.voiceprint.cancelEnrollment()
            self.voiceprintWindow = nil
            NSApp.setActivationPolicy(.accessory)
            if Setup.finished { self.panel.show() }
        }
        voiceprintWindow = w
        NSApp.setActivationPolicy(.regular); NSApp.activate(); w.makeKeyAndOrderFront(nil)
    }
    @objc func toggleVoiceprint() {
        guard agent.voiceprint.profile != nil else { openVoiceprint(); return }
        agent.voiceprint.setEnabled(!agent.voiceprint.enabled)
    }
    @objc func removeVoiceprint() {
        guard agent.voiceprint.profile != nil else { return }
        let a = NSAlert()
        a.messageText = L("删除本机声纹？", "Delete the local voiceprint?")
        a.informativeText = L("删除后，“只识别我的声音”会关闭，可以随时重新录入。", "This turns off “Only Recognize My Voice”. You can enroll again at any time.")
        a.addButton(withTitle: L("删除", "Delete")); a.addButton(withTitle: L("取消", "Cancel"))
        NSApp.activate()
        guard a.runModal() == .alertFirstButtonReturn else { return }
        if agent.mode != .off { agent.end() }
        agent.voiceprint.removeProfile()
    }

    /// Without an Edit menu ⌘V does nothing, and a key has to be pasted.
    static func mainMenu() -> NSMenu {
        let m = NSMenu(), app = NSMenu(), edit = NSMenu(title: L("编辑", "Edit"))
        app.addItem(withTitle: L("退出 VoiceDive", "Quit VoiceDive"), action: #selector(NSApplication.terminate(_:)), keyEquivalent: "q")
        for (t, a, k) in [(L("剪切", "Cut"), #selector(NSText.cut(_:)), "x"), (L("拷贝", "Copy"), #selector(NSText.copy(_:)), "c"), (L("粘贴", "Paste"), #selector(NSText.paste(_:)), "v"), (L("全选", "Select All"), #selector(NSText.selectAll(_:)), "a")] { edit.addItem(withTitle: t, action: a, keyEquivalent: k) }
        for s in [app, edit] { let i = NSMenuItem(); i.submenu = s; m.addItem(i) }
        return m
    }
}
