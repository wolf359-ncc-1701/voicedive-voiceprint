import AppKit
import SwiftUI
import DiveCore

/// Said wherever a permission or the key is asked for. Keep in step with the privacy section of the README.
var notice: String { L("你说的话、屏幕上的文字和记忆文档，有时还有截图，会发给 OpenRouter 上的模型。录音不上传。", "What you say, the text on your screen and your memory document, and sometimes a screenshot, go to models on OpenRouter. Recordings are never uploaded.") }

/// What has to be in place before the first session, and how far the user has got.
@MainActor final class Setup: ObservableObject {
    enum Page: Int, CaseIterable { case hello, permissions, model, ready }
    @Published var page: Page { didSet { UserDefaults.standard.set(page.rawValue, forKey: "setupPage") } }   // granting screen access restarts the app
    @Published var missing = Permission.missing
    @Published var asked: Set<Permission> = []
    let link: Link
    private var timer: Timer?
    static var finished: Bool { get { UserDefaults.standard.bool(forKey: "setupDone") } set { UserDefaults.standard.set(newValue, forKey: "setupDone") } }
    init(_ b: Brain) { link = Link(b); page = Page(rawValue: UserDefaults.standard.integer(forKey: "setupPage")) ?? .hello }

    func watch() {
        guard timer == nil else { return }
        timer = Timer.scheduledTimer(withTimeInterval: 0.7, repeats: true) { [weak self] _ in MainActor.assumeIsolated { guard let self else { return }; let m = Permission.missing; if m != self.missing { self.missing = m } } }
        Task { await Ear.fetch() }   // the speech model, so the first session does not have to wait for it
    }
    func rest() { timer?.invalidate(); timer = nil; link.cancel() }
}

struct Welcome: View {
    @ObservedObject var setup: Setup
    @ObservedObject var link: Link
    let agents: [(name: String, icon: NSImage)], example: () -> String, done: () -> Void, language: (Lang) -> Void
    @State private var pasting = false
    @State private var key = ""
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    init(setup: Setup, link: Link, agents: [(name: String, icon: NSImage)], example: @escaping () -> String, language: @escaping (Lang) -> Void = { _ in }, done: @escaping () -> Void) { self.setup = setup; self.link = link; self.agents = agents; self.example = example; self.language = language; self.done = done }

    var body: some View {
        ZStack {
            Ocean()
            Group {
                switch setup.page {
                case .hello: hello
                case .permissions: permissions
                case .model: model
                case .ready: ready
                }
            }.padding(.horizontal, 56).padding(.top, 50).padding(.bottom, 58)
                .transition(.asymmetric(
                    insertion: .opacity.combined(with: .scale(scale: 0.965, anchor: .top)).combined(with: .offset(y: 12)),
                    removal: .opacity.combined(with: .scale(scale: 0.98, anchor: .top)).combined(with: .offset(y: -8))
                ))
                .id(setup.page)
            HStack(spacing: 7) {
                ForEach(Setup.Page.allCases, id: \.self) { p in
                    Button { go(p) } label: { Capsule().fill(p == setup.page ? Look.ice : .white.opacity(0.32)).frame(width: p == setup.page ? 22 : 7, height: 7).padding(.vertical, 8).contentShape(.rect) }
                        .buttonStyle(.plain).disabled(p.rawValue > setup.page.rawValue).accessibilityLabel(L("第 \(p.rawValue + 1) 步", "Step \(p.rawValue + 1)"))
                }
            }.frame(maxHeight: .infinity, alignment: .bottom).padding(.bottom, 18)
            VStack {
                HStack {
                    HStack(spacing: 7) {
                        Circle().fill(Look.blue).frame(width: 7, height: 7).shadow(color: Look.ice.opacity(0.7), radius: 4)
                        Text("VoiceDive").font(.system(size: 12, weight: .semibold, design: .rounded))
                    }
                    .padding(.horizontal, 12).frame(height: 28)
                    .glassEffect(.regular, in: .capsule)
                    Spacer()
                }
                Spacer()
            }.padding(.leading, 22).padding(.top, 18).allowsHitTesting(false)
            if setup.page == .hello {
                let other = Lang.current == .zh ? Lang.en : .zh
                Button(other.name) { language(other) }.buttonStyle(.plain).font(.system(size: 13, weight: .medium)).foregroundStyle(.white.opacity(0.75)).padding(.horizontal, 18).padding(.vertical, 12).contentShape(.rect).frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topTrailing)
            }
        }
        .frame(width: 640, height: 560).foregroundStyle(.white).environment(\.colorScheme, .dark).tint(.white)
    }
    private func go(_ p: Setup.Page) {
        withAnimation(reduceMotion ? .easeOut(duration: 0.2) : .spring(response: 0.48, dampingFraction: 0.84)) { setup.page = p }
    }
    private func title(_ s: String, _ sub: String) -> some View {
        VStack(spacing: 10) {
            Text(s).font(.system(size: 34, weight: .semibold, design: .rounded)).accessibilityAddTraits(.isHeader)
            Text(sub).font(.system(size: 15, weight: .regular, design: .rounded)).foregroundStyle(.white.opacity(0.76)).multilineTextAlignment(.center).lineSpacing(3).fixedSize(horizontal: false, vertical: true)
        }
    }

    private var hello: some View {
        VStack(spacing: 0) {
            Spacer()
            Blossom(mode: reduceMotion ? .dormant : .ready, size: 158).padding(.top, 8)
            Spacer().frame(height: 38)
            title(L("说句话，Mac 就动起来", "Say it. Your Mac does it."), L("按一次 Q + 空格，之后不用再碰键盘。\n它看着屏幕，听你说，替你点。", "Press Q + Space once, then leave the keyboard alone.\nIt sees your screen, hears you, and clicks for you."))
            Spacer()
            Button(L("开始设置", "Set Up")) { go(.permissions) }.buttonStyle(Pill()).keyboardShortcut(.defaultAction)
        }
    }

    private var permissions: some View {
        VStack(spacing: 0) {
            title(L("让它听见、看见、动手", "Let it hear, see and act"), L("三项权限都在这台 Mac 上由你掌管，随时可以关掉。", "Three permissions, all yours to give. Turn them off any time."))
            Spacer()
            VStack(spacing: 10) { ForEach(Permission.allCases) { row($0) } }
            if setup.missing.contains(.screen), setup.asked.contains(.screen) {
                HStack(spacing: 10) { Text(L("录屏勾好以后，要重新打开一次才生效", "Screen recording takes effect after a restart of the app")).font(.system(size: 13)).foregroundStyle(.white.opacity(0.8)); Button(L("重新打开", "Reopen")) { Permission.relaunch() }.buttonStyle(Pill(quiet: true)) }.padding(.top, 14)
            }
            Spacer()
            privacy(notice)
            next(ready: setup.missing.isEmpty) { go(.model) }
        }
    }
    private func row(_ p: Permission) -> some View {
        let ok = !setup.missing.contains(p)
        return HStack(spacing: 16) {
            Image(systemName: p.symbol).font(.system(size: 19, weight: .medium)).frame(width: 42, height: 42).background(.white.opacity(0.16), in: .rect(cornerRadius: 12))
            VStack(alignment: .leading, spacing: 3) { Text(p.pane).font(.system(size: 15, weight: .semibold)); Text(p.why).font(.system(size: 13)).foregroundStyle(.white.opacity(0.72)) }
            Spacer()
            if ok { Image(systemName: "checkmark.circle.fill").font(.system(size: 24)).foregroundStyle(.white).transition(.scale(scale: 0.4).combined(with: .opacity)).accessibilityLabel(L("已允许", "Allowed")) }
            else { Button(L("允许", "Allow")) { p.ask(); setup.asked.insert(p) }.buttonStyle(Pill(quiet: true)).accessibilityLabel(L("允许\(p.pane)", "Allow \(p.pane)")) }
        }
        .padding(.horizontal, 16).frame(height: 66).background(.ultraThinMaterial, in: .rect(cornerRadius: 18)).overlay { RoundedRectangle(cornerRadius: 18).strokeBorder(LinearGradient(colors: [.white.opacity(0.36), .white.opacity(0.08)], startPoint: .topLeading, endPoint: .bottomTrailing)) }
        .animation(.spring(duration: 0.4, bounce: 0.35), value: ok)
    }

    private var model: some View {
        VStack(spacing: 0) {
            title(L("接上大脑", "Give it a brain"), L("听和看都在本机完成，想下一步怎么做要请教模型。\n用你自己的 OpenRouter 账号，按用量付费。", "Hearing and seeing happen on this Mac. Deciding what to do takes a model.\nUse your own OpenRouter account and pay for what you use."))
            Spacer()
            Blossom(mode: link.step == .waiting || link.step == .checking ? .thinking : .ready, size: 112)
            Spacer()
            VStack(spacing: 14) {
                switch link.step {
                case .done: Label(L("已连接 OpenRouter", "OpenRouter connected"), systemImage: "checkmark.circle.fill").font(.system(size: 18, weight: .semibold)).frame(height: 42); Button(L("换一个账号", "Use another account")) { link.start() }.buttonStyle(.plain).font(.system(size: 13)).foregroundStyle(.white.opacity(0.7))
                case .checking: Text(L("正在核对…", "Checking…")).font(.system(size: 15, weight: .medium)).frame(height: 42)
                case .waiting: Text(L("请在浏览器里登录并授权，完成后会自动回来", "Sign in and approve in the browser. You’ll come back here by itself")).font(.system(size: 15, weight: .medium)).frame(height: 42); Button(L("取消", "Cancel")) { link.cancel() }.buttonStyle(Pill(quiet: true))
                default:
                    if case .failed(let why) = link.step { Text(why).font(.system(size: 13, weight: .medium)).padding(.horizontal, 14).padding(.vertical, 8).background(.black.opacity(0.25), in: .capsule) }
                    Button { link.start() } label: { Label(L("在浏览器里连接", "Connect in the Browser"), systemImage: "link") }.buttonStyle(Pill())
                    if pasting {
                        HStack(spacing: 8) {
                            SecureField(L("粘贴密钥，sk-or-…", "Paste a key, sk-or-…"), text: $key).textFieldStyle(.plain).font(.system(size: 14)).padding(.horizontal, 14).frame(height: 36).background(.black.opacity(0.22), in: .capsule).onSubmit(keep)
                            Button(L("保存", "Save"), action: keep).buttonStyle(Pill(quiet: true)).disabled(key.isEmpty)
                        }.frame(width: 380)
                    } else { Button(L("我已经有密钥", "I already have a key")) { withAnimation(.smooth(duration: 0.25)) { pasting = true } }.buttonStyle(.plain).font(.system(size: 13)).foregroundStyle(.white.opacity(0.75)) }
                }
            }.frame(height: 128, alignment: .top)
            Spacer()
            privacy(notice + L("密钥只存进这台 Mac 的钥匙串。", " Your key stays in this Mac’s keychain."))
            next(ready: link.step == .done) { go(.ready) }
        }
    }
    private func privacy(_ s: String) -> some View {
        Label { Text(s).fixedSize(horizontal: false, vertical: true) } icon: { Image(systemName: "lock.fill") }.font(.system(size: 12)).foregroundStyle(.white.opacity(0.72)).lineSpacing(2).multilineTextAlignment(.leading).padding(.bottom, 16)
    }
    private func keep() { link.paste(key); key = "" }

    private var ready: some View {
        VStack(spacing: 0) {
            title(L("可以开口了", "Just talk"), L("按住 Q，点一下空格，就开始听。再按一次结束。", "Hold Q and tap Space to start. Do it again to stop."))
            Spacer()
            HStack(spacing: 14) { Key(name: "Q", big: true); Text("+").font(.system(size: 20)).foregroundStyle(.white.opacity(0.6)); Key(name: L("空格", "Space"), big: true) }
            Spacer()
            VStack(spacing: 9) { ForEach([L("往下滑", "Scroll down"), L("打开备忘录，写上明天要买牛奶", "Open Notes and write: buy milk tomorrow"), L("他刚才说了什么？", "What did they just say?"), example()], id: \.self) { Text("“\($0)”").font(.system(size: 15, weight: .medium, design: .rounded)).padding(.horizontal, 18).frame(height: 34).glassEffect(.regular, in: .capsule) } }
            Spacer()
            if !agents.isEmpty {
                HStack(spacing: 10) {
                    HStack(spacing: 4) { ForEach(agents.prefix(7), id: \.name) { Image(nsImage: $0.icon).resizable().frame(width: 28, height: 28).help(Relay.shown($0.name)).accessibilityLabel(Relay.shown($0.name)) } }
                    Text(L("也能替你跟它们说话", "It talks to these for you, too")).font(.system(size: 13)).foregroundStyle(.white.opacity(0.75))
                }.padding(.bottom, 22)
            }
            Button(L("开始说话", "Start Talking"), action: done).buttonStyle(Pill()).keyboardShortcut(.defaultAction)
        }
    }

    /// The way on; without the step it leads past a smaller link, so nobody is stuck.
    private func next(ready: Bool, _ f: @escaping () -> Void) -> some View {
        ZStack {
            if ready { Button(L("继续", "Continue"), action: f).buttonStyle(Pill()).keyboardShortcut(.defaultAction) }
            else { Button(L("以后再说", "Later"), action: f).buttonStyle(.plain).font(.system(size: 13)).foregroundStyle(.white.opacity(0.65)) }
        }.frame(height: 42)
    }
}

/// While this window is open the app has an icon in the Dock, so it can be found again after a trip to System Settings.
final class WelcomeWindow: NSWindow, NSWindowDelegate {
    var closed: () -> Void = {}
    init(_ v: some View) {
        super.init(contentRect: NSRect(x: 0, y: 0, width: 640, height: 560), styleMask: [.titled, .closable, .fullSizeContentView], backing: .buffered, defer: false)
        titlebarAppearsTransparent = true; titleVisibility = .hidden; title = "VoiceDive"; isMovableByWindowBackground = true; isReleasedWhenClosed = false; appearance = NSAppearance(named: .darkAqua)
        standardWindowButton(.miniaturizeButton)?.isHidden = true; standardWindowButton(.zoomButton)?.isHidden = true
        let h = NSHostingView(rootView: v); h.sizingOptions = []; h.safeAreaRegions = []; contentView = h; delegate = self; center()
    }
    /// The AI apps on this Mac, each once: two agents can share an app. The best known come first.
    static func icons(_ a: Agent) -> [(name: String, icon: NSImage)] {
        let first = ["Claude", "ChatGPT", "Cursor", "Gemini", "豆包", "Kimi"]; var seen = Set<String>()
        return a.agents.sorted { (first.firstIndex(of: $0.name) ?? 99) < (first.firstIndex(of: $1.name) ?? 99) }.filter { seen.insert($0.url.path).inserted }.map { ($0.name, NSWorkspace.shared.icon(forFile: $0.url.path)) }
    }
    func windowWillClose(_ n: Notification) { closed() }
}
