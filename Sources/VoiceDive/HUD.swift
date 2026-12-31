import AppKit
import SwiftUI
import DiveCore

/// The small window: a thin strip between sessions, and what was heard and done during one.
struct HUD: View {
    @ObservedObject var agent: Agent
    @ObservedObject var place: Place
    let start: () -> Void, setUp: () -> Void
    @State private var typed = ""
    @FocusState private var field: Bool

    /// Which side of the window stays where it is when the width changes, and the size the content asks for.
    final class Place: ObservableObject { @Published var right = true; @Published var typing = false; @Published var dark = false; var fit: (CGSize) -> Void = { _ in } }

    private var on: Bool { agent.mode != .off }
    private var busy: Bool { agent.mode == .thinking || agent.mode == .acting }
    private var motion: Wave.Motion { switch agent.mode { case .off: .still; case .starting: .run; case .listening: agent.muted ? .flat : .voice; case .thinking: .run; case .acting: .work; case .asking: .calm } }
    private var word: String { switch agent.mode { case .off: L("未开启", "Off"); case .starting: L("正在准备", "Getting ready"); case .listening: agent.muted ? L("已静音", "Muted") : agent.ear.voiceprinting ? L("在听 · 只认你", "Listening · You only") : L("在听", "Listening"); case .thinking: L("在想", "Thinking"); case .acting: L("在做", "Working"); case .asking: L("等你点头", "Waiting for your OK") } }

    var body: some View {
        Group { if on { session } else { strip } }
            .fixedSize(horizontal: !on, vertical: true)
            .onGeometryChange(for: CGSize.self) { $0.size } action: { place.fit($0) }
            .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: place.right ? .topTrailing : .topLeading)
            .glassEffect(.regular, in: .rect(cornerRadius: 22))
            .tint(Look.blue)
            .id(place.dark)
    }

    private var strip: some View {
        HStack(spacing: 9) {
            Wave(motion: .still).frame(width: 19, height: 20)
            HStack(spacing: 4) { Key(name: "Q"); Key(name: L("空格", "Space")); Text(L("说话", "Talk")).font(.system(size: 13)).foregroundStyle(.secondary).padding(.leading, 2) }
            if agent.used.sessions > 0 { Text(agent.used.tokens > 0 ? "\(agent.used.clock) · \(agent.used.money)" : agent.used.clock).font(.system(size: 11)).monospacedDigit().foregroundStyle(.secondary).help(L("上次会话：", "Last session: ") + agent.used.text) }
            if agent.silent { loudspeaker }
            Button(action: start) { Image(systemName: "play.fill").font(.system(size: 11)) }.buttonStyle(Dot(tint: Look.blue)).help(L("开始", "Start"))
        }.padding(.leading, 14).padding(.trailing, 8).frame(height: 44)
    }

    private var session: some View {
        VStack(alignment: .leading, spacing: 10) {
            VStack(alignment: .leading, spacing: 3) {
                HStack(alignment: .top, spacing: 12) {
                    Wave(motion: motion, loud: { [ear = agent.ear] in ear.loud }).frame(width: 25, height: 26).accessibilityElement().accessibilityLabel(word)
                    Text(agent.heard.isEmpty ? agent.reply.isEmpty || agent.reply == "…" ? word : agent.reply : agent.heard)
                        .font(.system(size: 15, weight: .medium)).lineLimit(agent.heard.isEmpty ? 5 : 3).truncationMode(.head).padding(.vertical, 4)
                        .fixedSize(horizontal: false, vertical: true).frame(maxWidth: .infinity, alignment: .leading)
                    HStack(spacing: 0) {
                        if busy { Button { agent.halt(); agent.reply = L("停了", "Stopped") } label: { Image(systemName: "stop.fill") }.buttonStyle(Dot(tint: Look.blue)).help(L("停止", "Stop")) }
                        else { Button { place.typing.toggle(); field = place.typing } label: { Image(systemName: "keyboard") }.buttonStyle(Dot(tint: place.typing ? Look.blue : nil)).help(L("打字", "Type")) }
                        if agent.silent { loudspeaker }
                        Button { agent.muted.toggle() } label: { Image(systemName: agent.muted ? "mic.slash.fill" : "mic.fill") }.buttonStyle(Dot(tint: agent.muted ? .red : nil)).help(agent.muted ? L("恢复收音", "Unmute") : L("静音", "Mute"))
                        Button { agent.end() } label: { Image(systemName: "xmark") }.buttonStyle(Dot()).help(L("结束会话", "End session"))
                    }
                }
                Group {
                    if let q = agent.question { asking(q) }
                    else if !agent.heard.isEmpty, !agent.reply.isEmpty { answer }
                    else if agent.hints, agent.heard.isEmpty, agent.mode == .listening, !agent.muted { Text(L("试着说：往下滑 · 打开备忘录 · \(agent.example)", "Try: Scroll down · Open Notes · \(agent.example)")).font(.system(size: 12)).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true) }
                }.padding(.leading, 37).padding(.trailing, 8).padding(.bottom, 2)
            }
            TimelineView(.periodic(from: .now, by: 1)) { _ in Text(agent.usedNow.text).font(.system(size: 11)).monospacedDigit().foregroundStyle(.secondary).frame(maxWidth: .infinity, alignment: .trailing).padding(.trailing, 8).padding(.top, -4).help(L("这次会话的时长、token 和花费。合计在菜单栏图标的“用量统计”里", "Time, tokens and money of this session. Totals are under Statistics in the menu bar icon")) }
            if !agent.missing.isEmpty || agent.keyless {
                HStack(spacing: 8) {
                    Image(systemName: "exclamationmark.circle.fill").foregroundStyle(.orange)
                    Text(agent.missing.isEmpty ? L("还没连接模型，只听得懂固定口令", "No model connected, so only fixed phrases work") : L("还差权限：", "Still needs: ") + agent.missing.map(\.pane).joined(separator: L("、", ", "))).font(.system(size: 12)); Spacer(minLength: 0)
                    Button(agent.missing.isEmpty ? L("去连接", "Connect") : L("去打开", "Turn on"), action: setUp).buttonStyle(Chip(strong: true))
                }
            }
            if place.typing || agent.deaf {
                TextField(L("打字也行，回车发送", "Type instead, Return to send"), text: $typed).textFieldStyle(.plain).font(.system(size: 13)).focused($field)
                    .padding(.horizontal, 11).frame(height: 30).background(.primary.opacity(0.07), in: .rect(cornerRadius: 10))
                    .onSubmit { let t = typed; typed = ""; if !t.isEmpty { agent.submit(t) } }.onAppear { field = true }
            }
        }.padding(.leading, 15).padding(.trailing, 9).padding(.vertical, 11).frame(width: Panel.wide)
    }

    /// Only there while spoken replies are off, so that silence is never a riddle.
    private var loudspeaker: some View { Button { agent.speak(true) } label: { Image(systemName: "speaker.slash.fill") }.buttonStyle(Dot(tint: .red)).help(L("语音回复关着，点一下打开", "Spoken replies are off. Click to turn them on")) }

    @ViewBuilder private var answer: some View {
        if agent.reply == "…" {
            Image(systemName: "ellipsis").font(.system(size: 17, weight: .bold)).foregroundStyle(Look.blue).symbolEffect(.variableColor.iterative.reversing).frame(height: 16).accessibilityLabel(L("在想", "Thinking"))
        } else {
            Text(agent.reply).font(.system(size: 13)).foregroundStyle(agent.mode == .acting ? AnyShapeStyle(Look.blue) : AnyShapeStyle(.secondary)).lineLimit(6).fixedSize(horizontal: false, vertical: true)
        }
    }
    private func asking(_ q: String) -> some View {
        VStack(alignment: .leading, spacing: 8) {
            Text(L("要\(q)吗？也可以直接说", "\(q)? You can also just say it")).font(.system(size: 13)).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            HStack { Button(L("确认", "Yes")) { agent.settle(true) }.buttonStyle(Chip(strong: true)); Button(L("取消", "No")) { agent.settle(false) }.buttonStyle(Chip()) }
        }
    }
}

final class Panel: NSPanel {
    static let wide: CGFloat = 380
    let place = HUD.Place()
    override var canBecomeKey: Bool { true }
    init(_ v: (HUD.Place) -> some View) {
        super.init(contentRect: NSRect(x: 0, y: 0, width: 200, height: 44), styleMask: [.nonactivatingPanel, .borderless], backing: .buffered, defer: false)
        isFloatingPanel = true; level = .statusBar; backgroundColor = .clear; isOpaque = false; hasShadow = true; becomesKeyOnlyIfNeeded = true
        isMovableByWindowBackground = true; hidesOnDeactivate = false; collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .stationary]
        spot = UserDefaults.standard.string(forKey: "panelAt").map(NSPointFromString)
        if let p = spot { place.right = UserDefaults.standard.object(forKey: "panelRight") as? Bool ?? (screen(of: p).map { p.x + Self.wide / 2 > $0.frame.midX } ?? true) }
        let h = NSHostingView(rootView: v(place)); h.sizingOptions = []; contentView = h
        place.fit = { [weak self] s in self?.fit(s) }
        // Glass keeps the light or dark look it first had when the Mac changes over during a session, so it is made anew then.
        look = NSApp.observe(\.effectiveAppearance, options: [.initial]) { [place] a, _ in MainActor.assumeIsolated { place.dark = a.effectiveAppearance.bestMatch(from: [.aqua, .darkAqua]) == .darkAqua } }
        let c = NotificationCenter.default
        c.addObserver(self, selector: #selector(moved), name: NSWindow.didMoveNotification, object: self)
        c.addObserver(self, selector: #selector(pin), name: NSApplication.didChangeScreenParametersNotification, object: nil)
    }

    /// Top left corner of the window at its full width, where the user last dragged it to; remembered across launches.
    /// The thin strip keeps to the side of that place which is nearer to the edge of the screen.
    private var spot: NSPoint?
    private var look: NSKeyValueObservation?
    private var placing = 0, size = NSSize(width: 200, height: 44)
    private func screen(of p: NSPoint) -> NSScreen? { NSScreen.screens.first { $0.frame.insetBy(dx: -1, dy: -1).contains(p) } }
    @objc private func moved() {
        guard placing == 0, frame.size == size else { return }   // growing text moves the window as well; that is not the user
        place.right = screen.map { frame.midX > $0.frame.midX } ?? true
        spot = NSPoint(x: place.right ? frame.maxX - Self.wide : frame.minX, y: frame.maxY)
        UserDefaults.standard.set(NSStringFromPoint(spot!), forKey: "panelAt"); UserDefaults.standard.set(place.right, forKey: "panelRight")
    }
    /// Its place on the screen for the present size, shifted only as far as needed to stay visible.
    private var target: NSRect? {
        let there = spot.flatMap { p in screen(of: p) ?? screen(of: NSPoint(x: p.x + Self.wide, y: p.y)) }
        guard let s = (there ?? NSScreen.screens.first)?.visibleFrame else { return nil }
        let p = there == nil ? NSPoint(x: s.maxX - Self.wide - 16, y: s.maxY - 14) : spot!, x = place.right ? p.x + Self.wide - size.width : p.x
        return NSRect(x: min(max(x, s.minX), s.maxX - size.width), y: min(max(p.y, s.minY + size.height), s.maxY) - size.height, width: size.width, height: size.height)
    }
    private func fit(_ s: CGSize) {
        guard s.width > 1, s.height > 1, s != size else { return }
        size = s
        if NSEvent.pressedMouseButtons & 1 == 1, frame.contains(NSEvent.mouseLocation) {   // not out from under the user's hand
            placing += 1; setFrame(NSRect(x: place.right ? frame.maxX - s.width : frame.minX, y: frame.maxY - s.height, width: s.width, height: s.height), display: true); placing -= 1; return
        }
        guard isVisible, !NSWorkspace.shared.accessibilityDisplayShouldReduceMotion, let t = target else { pin(); return }
        placing += 1
        NSAnimationContext.runAnimationGroup { c in
            c.duration = 0.26; c.timingFunction = CAMediaTimingFunction(controlPoints: 0.2, 0.9, 0.25, 1); c.allowsImplicitAnimation = true
            animator().setFrame(t, display: true)
        } completionHandler: { [weak self] in MainActor.assumeIsolated { guard let self else { return }; self.placing -= 1; if self.placing == 0 { self.pin(); self.invalidateShadow() } } }
    }
    @objc func pin() { guard let t = target else { return }; placing += 1; setFrame(t, display: true); placing -= 1 }
    func show() { pin(); orderFrontRegardless() }
}
