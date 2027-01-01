import AppKit
import SwiftUI
import DiveCore

/// The compact surface: a living five-petal tide bloom, an optional one-line action label,
/// and a glass text card that only materializes for answers, annotation/drawing or clarification.
struct HUD: View {
    @ObservedObject var agent: Agent
    @ObservedObject var place: Place
    let start: () -> Void
    let setUp: () -> Void
    var openVoiceprint: () -> Void = {}

    @State private var typed = ""
    @State private var hovering = false
    @FocusState private var field: Bool

    /// Window placement and a snapshot switch used by `--gallery`.
    final class Place: ObservableObject {
        @Published var right = true
        @Published var typing = false
        @Published var dark = false
        @Published var instantText = false
        var fit: (CGSize) -> Void = { _ in }
        init(instantText: Bool = false) { self.instantText = instantText }
    }

    private var active: Bool { agent.mode != .off }
    private var busy: Bool { agent.mode == .thinking || agent.mode == .acting }
    private var blossomMode: BlossomMode {
        switch agent.mode {
        case .off: .dormant
        case .starting: .ready
        case .listening: .listening
        case .thinking: .thinking
        case .acting: .acting
        case .asking: .asking
        }
    }
    private var stateDescription: String {
        switch agent.mode {
        case .off: L("开始 VoiceDive", "Start VoiceDive")
        case .starting: L("正在准备", "Getting ready")
        case .listening: agent.muted ? L("恢复收音", "Unmute") : L("静音", "Mute")
        case .thinking: L("停止思考", "Stop thinking")
        case .acting: L("停止当前动作", "Stop the current action")
        case .asking: L("等待确认", "Waiting for confirmation")
        }
    }

    var body: some View {
        VStack(spacing: 9) {
            orb
            if place.typing || agent.deaf {
                composer.transition(surfaceTransition)
            }
            if let transcript = agent.transcript {
                TranscriptCard(
                    transcript: transcript,
                    instant: place.instantText,
                    confirms: agent.question != nil,
                    confirm: { agent.settle(true) },
                    cancel: { agent.settle(false) },
                    dismiss: { agent.dismissTranscript() }
                )
                .transition(surfaceTransition)
            } else if let label = agent.surfaceLabel {
                ActionLabel(label: label)
                    .transition(surfaceTransition)
            }
        }
        .padding(.horizontal, 10)
        .padding(.top, 8)
        .padding(.bottom, 10)
        .fixedSize(horizontal: false, vertical: true)
        .onGeometryChange(for: CGSize.self) { $0.size } action: { place.fit($0) }
        .environment(\.colorScheme, place.dark ? .dark : .light)
        .animation(.spring(response: 0.36, dampingFraction: 0.82), value: agent.surfaceLabel?.id)
        .animation(.spring(response: 0.4, dampingFraction: 0.84), value: agent.transcript?.id)
        .animation(.spring(response: 0.34, dampingFraction: 0.84), value: place.typing)
    }

    private var orb: some View {
        ZStack {
            Button(action: primaryAction) {
                Blossom(mode: blossomMode, muted: agent.muted, voiceprint: active && agent.voiceprintActive, size: active ? 92 : 68) { [ear = agent.ear] in ear.loud }
                    .scaleEffect(hovering ? 1.035 : 1)
                    .animation(.spring(response: 0.32, dampingFraction: 0.76), value: hovering)
                    .contentShape(Circle())
            }
            .buttonStyle(.plain)
            .allowsHitTesting(agent.mode != .starting && agent.mode != .asking)
            .help(stateDescription)
            .accessibilityLabel(stateDescription)

            if active {
                surfaceMenu
                    .offset(x: 32, y: 28)
            }
            if let badge = badge {
                Image(systemName: badge.symbol)
                    .font(.system(size: 9, weight: .bold))
                    .foregroundStyle(.white)
                    .frame(width: 20, height: 20)
                    .background(badge.colour, in: .circle)
                    .overlay { Circle().stroke(.white.opacity(0.5), lineWidth: 0.7) }
                    .shadow(color: badge.colour.opacity(0.35), radius: 4, y: 1.5)
                    .offset(x: -32, y: 28)
                    .help(badge.help)
                    .accessibilityLabel(badge.help)
            }
        }
        .frame(width: active ? 108 : 82, height: active ? 106 : 78)
        .onHover { value in
            hovering = value
            if !value, !place.typing, field { field = false }
        }
    }

    private func primaryAction() {
        switch agent.mode {
        case .off: start()
        case .listening: agent.muted.toggle()
        case .thinking, .acting: agent.halt()
        case .starting, .asking: break
        }
    }

    private var surfaceMenu: some View {
        Menu {
            if agent.used.sessions > 0 {
                Text(agent.usedNow.text)
                Divider()
            }
            if busy {
                Button(action: { agent.halt() }) {
                    Label(L("停止", "Stop"), systemImage: "stop.fill")
                }
            }
            Button { agent.muted.toggle() } label: {
                Label(agent.muted ? L("恢复收音", "Unmute") : L("静音", "Mute"), systemImage: agent.muted ? "mic.fill" : "mic.slash.fill")
            }
            Button { place.typing.toggle(); field = place.typing } label: {
                Label(place.typing ? L("收起键盘", "Hide Keyboard") : L("打字", "Type"), systemImage: "keyboard")
            }
            Button { agent.speak(agent.silent) } label: {
                Label(agent.silent ? L("打开语音回复", "Turn Spoken Replies On") : L("只用文字回复", "Text Replies Only"), systemImage: agent.silent ? "speaker.wave.2.fill" : "speaker.slash.fill")
            }
            Divider()
            if agent.voiceprint.profile != nil {
                Button { agent.voiceprint.setEnabled(!agent.voiceprint.enabled) } label: {
                    Label(agent.voiceprintActive ? L("关闭声纹过滤（只认你）", "Turn Off Voiceprint Filter") : L("开启只识别我的声音", "Only Recognize My Voice"), systemImage: agent.voiceprintActive ? "person.wave.2.fill" : "person.wave.2")
                }
            }
            Button { openVoiceprint() } label: {
                Label(agent.voiceprint.profile != nil ? L("声纹设置…", "Voiceprint Settings…") : L("录入我的声纹…", "Enroll My Voice…"), systemImage: "waveform.badge.mic")
            }
            Button { setUp() } label: {
                Label(agent.missing.isEmpty && !agent.keyless ? L("权限与连接…", "Permissions & Connection…") : L("补齐权限与连接…", "Resolve Permissions…"), systemImage: "gearshape")
            }
            Divider()
            Button(role: .destructive) { agent.end() } label: {
                Label(L("结束会话", "End Session"), systemImage: "xmark")
            }
        } label: {
            Image(systemName: "ellipsis")
                .font(.system(size: 10, weight: .bold))
                .foregroundStyle(.primary.opacity(0.8))
                .frame(width: 23, height: 23)
                .background(.ultraThinMaterial, in: .circle)
                .overlay { Circle().stroke(.white.opacity(0.45), lineWidth: 0.7) }
                .shadow(color: .black.opacity(0.18), radius: 5, y: 2)
        }
        .menuStyle(.borderlessButton)
        .menuIndicator(.hidden)
        .fixedSize()
        .help(L("更多控制", "More controls"))
        .accessibilityLabel(L("更多控制", "More controls"))
    }

    private var badge: (symbol: String, colour: Color, help: String)? {
        if agent.muted { return ("mic.slash.fill", Color(red: 0.88, green: 0.29, blue: 0.34), L("已静音", "Muted")) }
        if agent.silent { return ("speaker.slash.fill", Color(red: 0.33, green: 0.38, blue: 0.52), L("仅文字回复", "Text replies only")) }
        if !agent.missing.isEmpty || agent.keyless { return ("exclamationmark", Color(red: 0.94, green: 0.55, blue: 0.25), L("需要补齐权限或模型连接", "Permissions or model setup needed")) }
        if active && agent.voiceprintActive { return ("person.wave.2.fill", Color(red: 0.16, green: 0.68, blue: 0.56), L("只识别我的声音", "Only recognizing your voice")) }
        return nil
    }

    private var composer: some View {
        HStack(spacing: 8) {
            TextField(L("说，或者打字…", "Type a request…"), text: $typed)
                .textFieldStyle(.plain)
                .font(.system(size: 14, weight: .regular, design: .rounded))
                .focused($field)
                .onSubmit(sendTyped)
            Button(action: sendTyped) {
                Image(systemName: "arrow.up")
                    .font(.system(size: 11, weight: .bold))
                    .foregroundStyle(.white)
                    .frame(width: 26, height: 26)
                    .background(typed.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty ? AnyShapeStyle(Color.secondary.opacity(0.32)) : AnyShapeStyle(Look.blue), in: .circle)
            }
            .buttonStyle(.plain)
            .disabled(typed.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty)
            .accessibilityLabel(L("发送", "Send"))
        }
        .padding(.leading, 14)
        .padding(.trailing, 7)
        .frame(width: Panel.wide, height: 42)
        .glassSurface(cornerRadius: 21)
    }

    private func sendTyped() {
        let value = typed.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !value.isEmpty else { return }
        typed = ""
        agent.submit(value)
    }

    private var surfaceTransition: AnyTransition {
        .asymmetric(
            insertion: .opacity.combined(with: .scale(scale: 0.92, anchor: .top)).combined(with: .offset(y: -10)),
            removal: .opacity.combined(with: .scale(scale: 0.96, anchor: .top))
        )
    }
}

private struct ActionLabel: View {
    let label: Agent.SurfaceLabel

    private var tint: Color {
        switch label.tone {
        case .activity: Look.blue
        case .success: Color(red: 0.30, green: 0.72, blue: 0.58)
        case .warning: Color(red: 0.94, green: 0.55, blue: 0.30)
        case .muted: Color.secondary.opacity(0.75)
        }
    }

    var body: some View {
        HStack(spacing: 8) {
            Circle()
                .fill(tint)
                .frame(width: 6, height: 6)
                .shadow(color: tint.opacity(label.tone == .muted ? 0.2 : 0.65), radius: 4)
            Text(label.text)
                .font(.system(size: 12.5, weight: .medium, design: .rounded))
                .foregroundStyle(.primary.opacity(label.tone == .muted ? 0.72 : 0.92))
                .lineLimit(1)
        }
        .padding(.leading, 12)
        .padding(.trailing, 14)
        .frame(height: 32)
        .glassSurface(cornerRadius: 16)
        .accessibilityElement(children: .combine)
    }
}

private struct TranscriptCard: View {
    let transcript: Agent.Transcript
    let instant: Bool
    let confirms: Bool
    let confirm: () -> Void
    let cancel: () -> Void
    let dismiss: () -> Void

    @State private var hovering = false
    @State private var copied = false

    private var symbol: String {
        switch transcript.kind {
        case .answer: "quote.bubble.fill"
        case .annotation: "pencil.tip.crop.circle.fill"
        case .clarification: "questionmark.bubble.fill"
        }
    }

    private var tint: Color {
        switch transcript.kind {
        case .answer: Look.blue
        case .annotation: Color(red: 0.90, green: 0.53, blue: 0.46)
        case .clarification: Color(red: 0.95, green: 0.68, blue: 0.38)
        }
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 11) {
            HStack(alignment: .top, spacing: 11) {
                Image(systemName: symbol)
                    .font(.system(size: 11, weight: .semibold))
                    .foregroundStyle(.white)
                    .frame(width: 26, height: 26)
                    .background(tint, in: .circle)
                    .overlay { Circle().stroke(.white.opacity(0.34), lineWidth: 0.7) }
                    .shadow(color: tint.opacity(0.35), radius: 6, y: 2)
                    .accessibilityHidden(true)
                TypedText(transcript: transcript, instant: instant)
            }
            if confirms {
                HStack(spacing: 8) {
                    Spacer(minLength: 0)
                    Button(L("取消", "Cancel"), action: cancel)
                        .buttonStyle(Chip(strong: false))
                    Button(L("确认", "Confirm"), action: confirm)
                        .buttonStyle(Chip(strong: true))
                }
            }
        }
        .padding(.horizontal, 15)
        .padding(.vertical, 14)
        .frame(width: Panel.wide, alignment: .leading)
        .glassSurface(cornerRadius: 24)
        .overlay(alignment: .topTrailing) {
            if hovering, !confirms {
                HStack(spacing: 4) {
                    Button {
                        NSPasteboard.general.clearContents()
                        NSPasteboard.general.setString(transcript.text, forType: .string)
                        copied = true
                        Task {
                            try? await Task.sleep(for: .seconds(1.4))
                            copied = false
                        }
                    } label: {
                        Image(systemName: copied ? "checkmark" : "doc.on.doc")
                            .font(.system(size: 10, weight: .semibold))
                            .foregroundStyle(copied ? Color(red: 0.22, green: 0.72, blue: 0.54) : .secondary)
                            .frame(width: 22, height: 22)
                            .background(.ultraThinMaterial, in: .circle)
                    }
                    .buttonStyle(.plain)
                    .help(copied ? L("已复制", "Copied") : L("复制文字", "Copy text"))

                    Button(action: dismiss) {
                        Image(systemName: "xmark")
                            .font(.system(size: 10, weight: .semibold))
                            .foregroundStyle(.secondary)
                            .frame(width: 22, height: 22)
                            .background(.ultraThinMaterial, in: .circle)
                    }
                    .buttonStyle(.plain)
                    .help(L("收起", "Dismiss"))
                }
                .padding(.top, 9)
                .padding(.trailing, 10)
                .transition(.opacity.combined(with: .scale(scale: 0.9)))
            }
        }
        .onHover { hovering = $0 }
        .animation(.easeOut(duration: 0.16), value: hovering)
        .accessibilityElement(children: .contain)
    }
}

/// Reveals a transcript one grapheme at a time. Punctuation pauses are slightly longer,
/// while Chinese and Latin text use different cadences so both feel spoken rather than ticked.
private struct TypedText: View {
    let transcript: Agent.Transcript
    let instant: Bool
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @State private var visible = ""
    @State private var finished = false

    var body: some View {
        Text(rendered)
            .font(.system(size: 14.5, weight: .regular, design: .rounded))
            .foregroundStyle(.primary.opacity(0.94))
            .lineSpacing(3.5)
            .multilineTextAlignment(.leading)
            .fixedSize(horizontal: false, vertical: true)
            .frame(maxWidth: .infinity, alignment: .leading)
            .accessibilityLabel(transcript.text)
            .task(id: transcript.id) { await reveal() }
    }

    private var rendered: AttributedString {
        let complete = instant || reduceMotion
        var value = AttributedString(complete ? transcript.text : visible)
        if !finished, !instant, !reduceMotion {
            var cursor = AttributedString("▏")
            cursor.foregroundColor = Look.blue.opacity(0.9)
            value.append(cursor)
        }
        return value
    }

    @MainActor
    private func reveal() async {
        visible = ""
        finished = false
        guard !instant, !reduceMotion else {
            visible = transcript.text
            finished = true
            return
        }
        for character in transcript.text {
            if Task.isCancelled { return }
            visible.append(character)
            let delay: Int
            if character.isNewline { delay = 65 }
            else if "，。！？；：,.!?;:".contains(character) { delay = 95 }
            else if character.isASCII { delay = 18 }
            else { delay = 28 }
            try? await Task.sleep(for: .milliseconds(delay))
        }
        if !Task.isCancelled { finished = true }
    }
}

private extension View {
    @ViewBuilder
    func glassSurface(cornerRadius: CGFloat) -> some View {
        if NSWorkspace.shared.accessibilityDisplayShouldReduceTransparency {
            self.background(Color(nsColor: .windowBackgroundColor).opacity(0.96), in: .rect(cornerRadius: cornerRadius))
                .overlay { RoundedRectangle(cornerRadius: cornerRadius).strokeBorder(.primary.opacity(0.16), lineWidth: 0.8) }
                .shadow(color: .black.opacity(0.2), radius: 12, y: 5)
        } else {
            self
                .glassEffect(.regular, in: .rect(cornerRadius: cornerRadius))
                .overlay {
                    RoundedRectangle(cornerRadius: cornerRadius)
                        .strokeBorder(
                            LinearGradient(
                                colors: [.white.opacity(0.58), .white.opacity(0.12), Look.ice.opacity(0.24)],
                                startPoint: .topLeading,
                                endPoint: .bottomTrailing
                            ),
                            lineWidth: 0.8
                        )
                }
                .shadow(color: .black.opacity(0.2), radius: 14, y: 7)
        }
    }
}

/// Transparent, draggable panel. It stays exactly as large as the visible bloom/label/card and keeps
/// the side nearest the screen edge fixed while it materializes.
final class Panel: NSPanel {
    /// Outer width of an explicit text card, including the 10pt transparent breathing room on each side.
    static let wide: CGFloat = 360
    let place = HUD.Place()
    override var canBecomeKey: Bool { true }

    init(_ v: (HUD.Place) -> some View) {
        super.init(contentRect: NSRect(x: 0, y: 0, width: 108, height: 112), styleMask: [.nonactivatingPanel, .borderless], backing: .buffered, defer: false)
        isFloatingPanel = true
        level = .statusBar
        backgroundColor = .clear
        isOpaque = false
        hasShadow = false
        becomesKeyOnlyIfNeeded = true
        isMovableByWindowBackground = true
        hidesOnDeactivate = false
        collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .stationary]
        spot = UserDefaults.standard.string(forKey: "panelAt").map(NSPointFromString)
        if let p = spot { place.right = UserDefaults.standard.object(forKey: "panelRight") as? Bool ?? (screen(of: p).map { p.x + Self.wide / 2 > $0.frame.midX } ?? true) }
        let h = NSHostingView(rootView: v(place))
        h.sizingOptions = []
        contentView = h
        place.fit = { [weak self] s in self?.fit(s) }
        look = NSApp.observe(\.effectiveAppearance, options: [.initial]) { [place] a, _ in
            MainActor.assumeIsolated { place.dark = a.effectiveAppearance.bestMatch(from: [.aqua, .darkAqua]) == .darkAqua }
        }
        let c = NotificationCenter.default
        c.addObserver(self, selector: #selector(moved), name: NSWindow.didMoveNotification, object: self)
        c.addObserver(self, selector: #selector(pin), name: NSApplication.didChangeScreenParametersNotification, object: nil)
    }

    private var spot: NSPoint?
    private var look: NSKeyValueObservation?
    private var placing = 0
    private var size = NSSize(width: 108, height: 112)
    private func screen(of p: NSPoint) -> NSScreen? { NSScreen.screens.first { $0.frame.insetBy(dx: -1, dy: -1).contains(p) } }

    @objc private func moved() {
        guard placing == 0, frame.size == size else { return }
        place.right = screen.map { frame.midX > $0.frame.midX } ?? true
        spot = NSPoint(x: place.right ? frame.maxX : frame.minX, y: frame.maxY)
        UserDefaults.standard.set(NSStringFromPoint(spot!), forKey: "panelAt")
        UserDefaults.standard.set(place.right, forKey: "panelRight")
    }

    /// The anchor is the top-right corner on the right side and top-left on the left. Materialization
    /// grows inward and down from that anchor, so the object never jumps under the pointer.
    private var target: NSRect? {
        let there = spot.flatMap { p in screen(of: p) ?? screen(of: NSPoint(x: place.right ? p.x - 1 : p.x + 1, y: p.y - 1)) }
        guard let s = (there ?? NSScreen.screens.first)?.visibleFrame else { return nil }
        let fallback = NSPoint(x: s.maxX - 12, y: s.maxY - 10)
        let p = there == nil ? fallback : spot!
        let x = place.right ? p.x - size.width : p.x
        let x0 = min(max(x, s.minX), s.maxX - size.width)
        let y0 = min(max(p.y - size.height, s.minY), s.maxY - size.height)
        return NSRect(x: x0, y: y0, width: size.width, height: size.height)
    }

    private func fit(_ s: CGSize) {
        guard s.width > 1, s.height > 1, s != size else { return }
        size = s
        if NSEvent.pressedMouseButtons & 1 == 1, frame.contains(NSEvent.mouseLocation) {
            placing += 1
            setFrame(NSRect(x: place.right ? frame.maxX - s.width : frame.minX, y: frame.maxY - s.height, width: s.width, height: s.height), display: true)
            placing -= 1
            return
        }
        guard isVisible, !NSWorkspace.shared.accessibilityDisplayShouldReduceMotion, let t = target else { pin(); return }
        placing += 1
        NSAnimationContext.runAnimationGroup { c in
            c.duration = 0.32
            c.timingFunction = CAMediaTimingFunction(controlPoints: 0.16, 0.88, 0.22, 1)
            c.allowsImplicitAnimation = true
            animator().setFrame(t, display: true)
        } completionHandler: { [weak self] in
            MainActor.assumeIsolated {
                guard let self else { return }
                self.placing -= 1
                if self.placing == 0 { self.pin(); self.invalidateShadow() }
            }
        }
    }

    @objc func pin() {
        guard let t = target else { return }
        placing += 1
        setFrame(t, display: true)
        placing -= 1
    }

    func show() { pin(); orderFrontRegardless() }
}
