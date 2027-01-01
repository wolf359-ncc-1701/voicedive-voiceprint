import AppKit
import ScreenCaptureKit
import SwiftUI
import DiveCore

/// Draws every state of the interface with made-up content and saves pictures, for `--gallery <folder>`. Used to check the design and for the README.
/// The windows sit underneath the desktop picture, so nothing shows on the screen and nothing of the screen gets into the pictures.
@MainActor enum Gallery {
    static func run(_ dir: String, only: String?) async {
        let agent = Agent(), out = URL(fileURLWithPath: dir); try? FileManager.default.createDirectory(at: out, withIntermediateDirectories: true)
        agent.mouth.enabled = false; agent.hands.rehearse = { _ in }
        func hud(_ name: String, dark: Bool = false, typing: Bool = false, mode: Agent.Mode = .listening,
                 label: String? = nil, tone: Agent.SurfaceLabel.Tone = .activity,
                 transcript: String? = nil, kind: Agent.Transcript.Kind = .answer,
                 _ set: () -> Void = {}) async {
            guard only == nil || name.contains(only!) else { return }
            agent.heard = ""; agent.reply = ""; agent.question = nil; agent.missing = []; agent.muted = false
            agent.hints = false; agent.keyless = false; agent.deaf = false; agent.silent = false; agent.used = Usage()
            agent.mouth.enabled = false; set()
            agent.preview(mode: mode, label: label, labelTone: tone, transcript: transcript, kind: kind)
            let place = HUD.Place(); place.typing = typing; place.dark = dark; place.instantText = true
            var size = CGSize(width: 108, height: 112); place.fit = { size = $0 }
            // The first pass finds the size, the second is the picture.
            let v = { HUD(agent: agent, place: place, start: {}, setUp: {}) }
            let probe = NSHostingView(rootView: v()); probe.frame = CGRect(x: 0, y: 0, width: 380, height: 400); let w = under(probe, dark); try? await Task.sleep(for: .milliseconds(250)); w.orderOut(nil)
            await shoot(name, out, dark, v().frame(width: size.width, height: size.height).padding(36).background { Backdrop(dark: dark) })
        }
        let answer = L("张伟说周五的评审改到下午三点，还问你材料准备好了没有。", "Emma moved Friday's review to 3 pm and asks if your slides are ready.")
        await hud("hud-idle", mode: .off)
        await hud("hud-used-idle", mode: .off) { agent.used = Usage(tokens: 48_210, cost: 0.0063, seconds: 754, sessions: 1) }
        await hud("hud-listening")
        await hud("hud-listening-dark", dark: true)
        await hud("hud-start", mode: .starting)
        await hud("hud-think", mode: .thinking)
        await hud("hud-act", mode: .acting, label: L("点会话 张伟", "Click chat Emma"))
        await hud("hud-act-dark", dark: true, mode: .acting, label: L("跟 Claude 说", "Tell Claude"))
        await hud("hud-success", label: L("微信打开了", "WhatsApp is open"), tone: .success)
        await hud("hud-used", transcript: answer)
        await hud("hud-used-dark", dark: true, transcript: answer)
        await hud("hud-annotation", transcript: L("可以把“提交订单”圈出来，再在左边标一句：先核对地址。", "Circle “Place Order”, then add “Check the address first” on the left."), kind: .annotation)
        await hud("hud-ask", mode: .asking, transcript: L("要发送这条消息吗？", "Send this message?"), kind: .clarification) { agent.question = L("发送", "Send") }
        await hud("hud-muted") { agent.muted = true }
        await hud("hud-silent", label: L("跟 Claude 说了", "Told Claude"), tone: .success) { agent.silent = true }
        await hud("hud-silent-idle", mode: .off) { agent.silent = true }
        await hud("hud-missing", typing: true) { agent.missing = [.screen, .control] }
        let setup = Setup(agent.brain), icons = WelcomeWindow.icons(agent), was = UserDefaults.standard.integer(forKey: "setupPage")
        for (i, p) in Setup.Page.allCases.enumerated() where only == nil || "welcome-\(i)".contains(only!) {
            setup.page = p; setup.missing = p == .permissions ? [.screen, .control] : []; setup.asked = [.screen]
            await shoot("welcome-\(i)", out, WelcomeWindow(Welcome(setup: setup, link: setup.link, agents: icons, example: { agent.example }, done: {})))
        }
        UserDefaults.standard.set(was, forKey: "setupPage")
        guard only == nil || "poster".contains(only!) else { return }
        let agents = (0..<3).map { _ in let a = Agent(); a.mouth.enabled = false; a.hands.rehearse = { _ in }; return a }
        agents[0].preview(mode: .acting, label: L("往下滚动", "Scroll down"))
        agents[1].preview(mode: .listening)
        agents[2].preview(mode: .listening, transcript: L("张伟说周五的评审改到下午三点，还问你材料准备好了没有。", "Emma moved Friday's review to 3 pm and asks if your slides are ready."))
        await shoot("poster", out, false, Poster(agents: agents))
    }
    /// Something with light, dark and detail in it, to see what the glass does.
    private struct Backdrop: View {
        let dark: Bool
        var body: some View {
            LinearGradient(
                colors: dark
                    ? [Color(red: 0.035, green: 0.055, blue: 0.13), Color(red: 0.10, green: 0.13, blue: 0.32), Color(red: 0.42, green: 0.29, blue: 0.44)]
                    : [Color(red: 0.87, green: 0.91, blue: 0.99), Color(red: 0.63, green: 0.72, blue: 0.94), Color(red: 0.93, green: 0.72, blue: 0.69)],
                startPoint: .topLeading,
                endPoint: .bottomTrailing
            )
        }
    }
    /// The picture at the top of the README.
    private struct Poster: View {
        let agents: [Agent]
        var body: some View {
            HStack(spacing: 64) {
                VStack(alignment: .leading, spacing: 18) {
                    Blossom(mode: .ready, size: 116).padding(.leading, -8).padding(.bottom, 14)
                    Text("VoiceDive").font(.system(size: 60, weight: .bold, design: .rounded))
                    Text(L("说句话，Mac 就动起来", "Say it. Your Mac does it.")).font(.system(size: 26, weight: .medium, design: .rounded))
                    HStack(spacing: 8) { Key(name: "Q"); Key(name: L("空格", "Space")); Text(L("按一次，之后不用再碰键盘", "Press once, then just talk")).font(.system(size: 15)).opacity(0.8) }.padding(.top, 6)
                }.foregroundStyle(.white).environment(\.colorScheme, .dark)
                VStack(alignment: .leading, spacing: 26) { ForEach(agents.indices, id: \.self) { i in Row(agent: agents[i]) } }
            }.frame(width: 1160, height: 600).background { Ocean() }
        }
        private struct Row: View {
            let agent: Agent; @State private var h: CGFloat = 80; @StateObject private var place = HUD.Place(instantText: true)
            var body: some View {
                let _ = place.fit = { h = $0.height }
                HUD(agent: agent, place: place, start: {}, setUp: {})
                    .frame(width: Panel.wide + 20, height: h)
                    .scaleEffect(1.12)
                    .frame(width: (Panel.wide + 20) * 1.12, height: h * 1.12)
            }
        }
    }
    private static func under(_ v: NSView, _ dark: Bool) -> NSWindow {
        let w = NSWindow(contentRect: v.frame, styleMask: .borderless, backing: .buffered, defer: false)
        w.isReleasedWhenClosed = false; w.appearance = NSAppearance(named: dark ? .darkAqua : .aqua); w.contentView = v; sink(w); return w
    }
    static func sink(_ w: NSWindow) {
        w.level = NSWindow.Level(Int(CGWindowLevelForKey(.desktopWindow)) - 1); w.ignoresMouseEvents = true; w.setFrameOrigin(NSScreen.screens[0].frame.origin); w.orderFrontRegardless()
    }
    private static func shoot(_ name: String, _ dir: URL, _ dark: Bool, _ v: some View) async {
        let h = NSHostingView(rootView: v); h.frame = CGRect(origin: .zero, size: h.fittingSize)
        await shoot(name, dir, under(h, dark))
    }
    private static func shoot(_ name: String, _ dir: URL, _ w: NSWindow) async {
        sink(w); defer { w.orderOut(nil) }
        try? await Task.sleep(for: .milliseconds(1100))
        guard let s = try? await SCShareableContent.excludingDesktopWindows(false, onScreenWindowsOnly: false).windows.first(where: { $0.windowID == CGWindowID(w.windowNumber) }) else { print("\(name): window not found"); return }
        let c = SCStreamConfiguration(); c.width = Int(w.frame.width * 2); c.height = Int(w.frame.height * 2); c.showsCursor = false; c.ignoreShadowsSingleWindow = true; c.captureResolution = .best
        guard let i = try? await SCScreenshotManager.captureImage(contentFilter: SCContentFilter(desktopIndependentWindow: s), configuration: c), let d = NSBitmapImageRep(cgImage: i).representation(using: .png, properties: [:]) else { print("\(name): no picture"); return }
        try? d.write(to: dir.appending(path: "\(name).png")); print("\(name)  \(Int(w.frame.width))×\(Int(w.frame.height))")
    }
}
