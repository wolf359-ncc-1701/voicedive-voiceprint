import AppKit
import ScreenCaptureKit

/// A soft blue light along the inside edge of the front window while the app is at work in it.
/// Clicks pass through it, it never takes the focus, and the screen capture leaves it out, so the app does not see its own light.
@MainActor final class Glow {
    nonisolated static let level = NSWindow.Level.floating   // under our own panel, which sits at .statusBar
    private static let depth: CGFloat = 58, usual = 18   // points; most windows have corners of about this radius
    let window: NSPanel
    private let front: () -> (id: CGWindowID, frame: CGRect)?
    private let light = CALayer(), colours = CAGradientLayer(), edge = CALayer()
    private var follow: Timer?, since = 0.0, turn = 0
    private var target: CGWindowID = 0, radius = -1, corners: [CGWindowID: Int] = [:], masks: [Int: CGImage] = [:]

    /// `front` gives the front window and its frame, measured from the top left of the main display.
    init(_ front: @escaping () -> (id: CGWindowID, frame: CGRect)?) {
        self.front = front
        window = NSPanel(contentRect: .zero, styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: true)
        window.level = Self.level; window.isOpaque = false; window.backgroundColor = .clear; window.hasShadow = false; window.ignoresMouseEvents = true
        window.hidesOnDeactivate = false; window.isReleasedWhenClosed = false; window.animationBehavior = .none; window.alphaValue = 0
        window.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .stationary, .ignoresCycle]
        let v = NSView(); v.wantsLayer = true; window.contentView = v; v.layer?.addSublayer(light)
        func c(_ r: CGFloat, _ g: CGFloat, _ b: CGFloat) -> CGColor { CGColor(srgbRed: r, green: g, blue: b, alpha: 1) }
        let blue = c(0.208, 0.400, 0.941), deep = c(0.102, 0.169, 0.447), sky = c(0.655, 0.769, 1), ice = c(0.851, 0.925, 1)
        colours.type = .conic; colours.startPoint = CGPoint(x: 0.5, y: 0.5); colours.endPoint = CGPoint(x: 0.5, y: 0)
        colours.colors = [blue, sky, ice, sky, blue, deep, blue, sky, blue, deep, blue]
        light.addSublayer(colours); light.mask = edge; edge.contentsScale = 2
    }

    func show() {
        turn += 1
        guard follow == nil else { return }
        guard place() else { return }
        since = CACurrentMediaTime(); window.orderFrontRegardless(); fade(1, 0.22); animate()
        let t = Timer(timeInterval: 0.08, repeats: true) { [weak self] _ in MainActor.assumeIsolated { _ = self?.place() } }
        RunLoop.main.add(t, forMode: .common); follow = t
    }
    /// A quick action still shows long enough to be noticed.
    func hide() {
        guard follow != nil else { return }
        turn += 1; let mine = turn
        DispatchQueue.main.asyncAfter(deadline: .now() + max(0.15, since + 0.9 - CACurrentMediaTime())) { [weak self] in
            guard let self, self.turn == mine else { return }
            self.fade(0, 0.45)
            DispatchQueue.main.asyncAfter(deadline: .now() + 0.5) {
                guard self.turn == mine else { return }
                self.follow?.invalidate(); self.follow = nil; self.window.orderOut(nil); self.colours.removeAllAnimations(); self.light.removeAllAnimations()
            }
        }
    }

    private func place() -> Bool {
        guard let (id, r) = front(), let main = NSScreen.screens.first else { window.setFrame(.zero, display: false); return false }
        if id != target || radius < 0 {
            target = id; round(corners[id] ?? Self.usual)
            if corners[id] == nil { Task {
                var n = await Self.corner(of: id)
                if n == nil { try? await Task.sleep(for: .milliseconds(200)); n = await Self.corner(of: id) }   // a window that has just opened may not be listed yet
                corners[id] = n ?? Self.usual; if id == target { round(corners[id]!) }
            } }
        }
        let f = NSRect(x: r.minX, y: main.frame.maxY - r.maxY, width: r.width, height: r.height)
        guard f != window.frame else { return true }
        window.setFrame(f, display: false)
        let side = hypot(f.width, f.height)
        CATransaction.begin(); CATransaction.setDisableActions(true)
        light.frame = CGRect(origin: .zero, size: f.size); edge.frame = light.bounds
        colours.bounds = CGRect(x: 0, y: 0, width: side, height: side); colours.position = CGPoint(x: f.width / 2, y: f.height / 2)
        CATransaction.commit(); return true
    }
    private func fade(_ to: CGFloat, _ d: Double) { NSAnimationContext.runAnimationGroup { $0.duration = d; $0.timingFunction = CAMediaTimingFunction(name: .easeInEaseOut); window.animator().alphaValue = to } }
    /// The light drifts around the window and breathes a little. The window server does the work, at a low frame rate.
    private func animate() {
        guard !NSWorkspace.shared.accessibilityDisplayShouldReduceMotion else { return }
        func run(_ l: CALayer, _ key: String, _ from: Double, _ to: Double, _ d: Double, back: Bool) {
            let a = CABasicAnimation(keyPath: key); a.fromValue = from; a.toValue = to; a.duration = d; a.autoreverses = back; a.repeatCount = .infinity
            a.timingFunction = CAMediaTimingFunction(name: back ? .easeInEaseOut : .linear); a.preferredFrameRateRange = CAFrameRateRange(minimum: 15, maximum: 30, preferred: 30); l.add(a, forKey: key)
        }
        run(colours, "transform.rotation.z", 0, -2 * .pi, 7, back: false)
        run(light, "opacity", 1, 0.78, 1.5, back: true)
    }

    private func round(_ r: Int) {
        guard r != radius else { return }
        radius = r
        let m = masks[r] ?? Self.falloff(CGFloat(r)); masks[r] = m
        let half = CGFloat(m.width) / 4 - 0.5, c = half / (2 * half + 1)
        CATransaction.begin(); CATransaction.setDisableActions(true)
        edge.contents = m; edge.contentsCenter = CGRect(x: c, y: c, width: 1 - 2 * c, height: 1 - 2 * c)   // corners keep their shape, sides stretch
        CATransaction.commit()
    }
    /// Windows have corners of different sizes, and macOS does not tell which. The empty bit outside the top left corner does.
    private static func corner(of id: CGWindowID) async -> Int? {
        guard let w = try? await SCShareableContent.excludingDesktopWindows(false, onScreenWindowsOnly: true).windows.first(where: { $0.windowID == id }) else { return nil }
        let n = 48, c = SCStreamConfiguration()
        c.sourceRect = CGRect(x: 0, y: 0, width: n, height: n); c.width = n * 2; c.height = n * 2; c.showsCursor = false; c.ignoreShadowsSingleWindow = true
        guard let i = try? await SCScreenshotManager.captureImage(contentFilter: SCContentFilter(desktopIndependentWindow: w), configuration: c),
              let g = CGContext(data: nil, width: n * 2, height: n * 2, bitsPerComponent: 8, bytesPerRow: n * 8, space: CGColorSpaceCreateDeviceRGB(), bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue) else { return nil }
        g.draw(i, in: CGRect(x: 0, y: 0, width: n * 2, height: n * 2))
        guard let d = g.data?.assumingMemoryBound(to: UInt8.self) else { return nil }
        let m = n * 2
        func alpha(_ x: Int, _ y: Int) -> Double { Double(d[(y * m + x) * 4 + 3]) / 255 }
        // The picture can start with an empty hair's breadth along the sides, which is not part of the corner. A see-through window tells nothing.
        guard alpha(m - 1, m - 1) > 0.94, let x0 = (0..<4).first(where: { alpha($0, m - 1) > 0.5 }), let y0 = (0..<4).first(where: { alpha(m - 1, $0) > 0.5 }) else { return nil }
        var empty = 0.0
        for y in y0..<m { for x in x0..<max(x0, m - y) { empty += 1 - alpha(x, y) } }
        return min(40, Int((0.945 * (empty / 4 / (1 - .pi / 4)).squareRoot()).rounded()))   // Apple's corners ease into the sides, which cuts off a little more than a plain arc
    }
    /// How strong the light is, by distance from the edge: a fine bright line, then a long soft fade.
    private static func falloff(_ radius: CGFloat) -> CGImage {
        let half = depth + 8, n = Int(half * 2 + 1) * 2
        var px = [UInt8](repeating: 0, count: n * n * 4)
        func soft(_ d: CGFloat) -> CGFloat { pow(1 - min(max(d / depth, 0), 1), 2.6) }
        for y in 0..<n { for x in 0..<n {
            let ex = half + 0.5 - abs((CGFloat(x) + 0.5) / 2 - half - 0.5), ey = half + 0.5 - abs((CGFloat(y) + 0.5) / 2 - half - 0.5)   // from the nearest side and the nearest top or bottom
            let d = ex < radius && ey < radius ? radius - hypot(radius - ex, radius - ey) : min(ex, ey)   // from the rounded edge
            let glow = 0.62 * (1 - (1 - soft(ex)) * (1 - soft(ey))), line = 0.38 * exp(-pow(max(d, 0) / 1.6, 2))
            px[(y * n + x) * 4 + 3] = UInt8(255 * min(1, glow + line) * min(max(d + 0.5, 0), 1))
        } }
        return CGImage(width: n, height: n, bitsPerComponent: 8, bitsPerPixel: 32, bytesPerRow: n * 4, space: CGColorSpaceCreateDeviceRGB(), bitmapInfo: CGBitmapInfo(rawValue: CGImageAlphaInfo.premultipliedLast.rawValue), provider: CGDataProvider(data: Data(px) as CFData)!, decode: nil, shouldInterpolate: true, intent: .defaultIntent)!
    }
}
