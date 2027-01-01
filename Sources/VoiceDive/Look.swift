import AppKit
import SwiftUI

/// The shapes and colours shared by the small window, the welcome window and the menu bar.
enum Look {
    static let abyss = Color(red: 0.030, green: 0.048, blue: 0.112)
    static let indigo = Color(red: 0.105, green: 0.145, blue: 0.345)
    static let blue = Color(red: 0.208, green: 0.400, blue: 0.941)
    static let sky = Color(red: 0.655, green: 0.769, blue: 1.000)
    static let deep = Color(red: 0.102, green: 0.169, blue: 0.447)
    static let ice = Color(red: 0.851, green: 0.925, blue: 1.000)
    static let horizon = Color(red: 0.941, green: 0.682, blue: 0.588)
    /// The five bars of the app icon: how far each one reaches above and below the water line, as a share of the whole height.
    static let bars: [(up: CGFloat, down: CGFloat)] = [(58, 62), (128, 140), (196, 372), (128, 140), (58, 62)].map { ($0.0 / 568, $0.1 / 568) }
    static let water: CGFloat = 196 / 568, gap: CGFloat = 120 / 568, thick: CGFloat = 66 / 568

    static func bar(_ i: Int, _ size: CGFloat, _ h: CGFloat, midX: CGFloat, top: CGFloat = 0) -> CGRect {
        let w = thick * size, up = max(w / 2, bars[i].up * size * h), down = max(w / 2, bars[i].down * size * h)
        return CGRect(x: midX + (CGFloat(i) - 2) * gap * size - w / 2, y: top + water * size - up, width: w, height: up + down)
    }
    /// The same five bars for the menu bar; quiet ones when no session is open.
    static func menuBar(on: Bool) -> NSImage {
        let i = NSImage(size: NSSize(width: 18, height: 18), flipped: false) { _ in
            let bloom = NSBezierPath()
            for n in 0...144 {
                let a = Double(n) / 144 * .pi * 2
                let radius = 5.55 + 1.35 * cos(5 * a) + 0.42 * cos(2 * a + 0.4)
                let point = NSPoint(x: 9 + CGFloat(cos(a) * radius), y: 9 + CGFloat(sin(a) * radius))
                if n == 0 { bloom.move(to: point) } else { bloom.line(to: point) }
            }
            bloom.close()
            bloom.append(NSBezierPath(ovalIn: NSRect(x: 7.15, y: 7.15, width: 3.7, height: 3.7)))
            bloom.windingRule = .evenOdd
            NSColor.black.setFill()
            if on { bloom.fill() }
            NSColor.black.setStroke()
            bloom.lineWidth = on ? 0.6 : 1.45
            bloom.lineJoinStyle = .round
            if !on { bloom.stroke() }
            return true
        }
        i.isTemplate = true; i.accessibilityDescription = "VoiceDive"; return i
    }
}

/// The app icon's sound wave, alive: it follows the voice while listening and runs along while thinking.
/// Drawn with plain layers: redrawing it in SwiftUI thirty times a second took a tenth of a processor core.
struct Wave: NSViewRepresentable {
    enum Motion: Equatable { case still, calm, voice, run, work, flat }
    var motion: Motion
    var white = false
    var loud: () -> Float = { 0 }
    func makeNSView(context: Context) -> Bars { Bars() }
    func updateNSView(_ v: Bars, context: Context) { v.loud = loud; v.white = white; v.motion = motion }

    final class Bars: NSView {
        var loud: () -> Float = { 0 }
        var white = false { didSet { if white != oldValue || paint.colors == nil { colour() } } }
        var motion = Motion.still { didSet { if motion != oldValue { colour(); go() } } }
        private let paint = CAGradientLayer(), mask = CALayer(), bars = (0..<5).map { _ in CALayer() }
        private var now = [CGFloat](repeating: 0.4, count: 5), link: CADisplayLink?, settled = 0
        override var isFlipped: Bool { true }
        override init(frame: NSRect) {
            super.init(frame: frame); wantsLayer = true; layer?.addSublayer(paint); paint.mask = mask
            for b in bars { b.backgroundColor = .black; mask.addSublayer(b) }
            setAccessibilityElement(false)
        }
        required init?(coder: NSCoder) { fatalError() }
        override func mouseDown(with e: NSEvent) { window?.performDrag(with: e) }   // the window can be dragged by it like by the rest
        override func viewDidMoveToWindow() { go() }
        override func viewDidChangeEffectiveAppearance() { colour() }
        override func layout() { super.layout(); place() }

        private func colour() {
            func c(_ x: Color) -> CGColor { NSColor(x).cgColor }
            effectiveAppearance.performAsCurrentDrawingAppearance {
                CATransaction.begin(); CATransaction.setDisableActions(true)
                paint.colors = white ? [CGColor(gray: 1, alpha: 0.7), CGColor(gray: 1, alpha: 1)] : motion == .flat ? [NSColor.secondaryLabelColor.cgColor, NSColor.secondaryLabelColor.cgColor] : [c(Look.sky), c(Look.blue), c(Look.deep)]
                CATransaction.commit()
            }
        }
        private var steady: Bool { motion == .still || NSWorkspace.shared.accessibilityDisplayShouldReduceMotion }
        private func go() {
            settled = 0
            if window == nil || steady {
                link?.invalidate(); link = nil; now = now.map { _ in motion == .flat ? 0.12 : 1 }; place()
            } else if link == nil {
                link = displayLink(target: self, selector: #selector(step)); link?.preferredFrameRateRange = CAFrameRateRange(minimum: 15, maximum: 30, preferred: 30); link?.add(to: .main, forMode: .common)
            } else { link?.isPaused = false }
        }
        @objc private func step() {
            let t = CACurrentMediaTime(), v = CGFloat(loud()); var far: CGFloat = 0
            for i in 0..<5 { let goal = Self.height(motion, i, t, v); now[i] += (goal - now[i]) * (goal > now[i] ? 0.45 : 0.2); far = max(far, abs(goal - now[i])) }
            place()
            if motion == .flat { settled = far < 0.004 ? settled + 1 : 0; if settled > 3 { link?.isPaused = true } }   // nothing left to move
        }
        private func place() {
            let s = min(bounds.height, bounds.width / 0.96); guard s > 0 else { return }
            CATransaction.begin(); CATransaction.setDisableActions(true)
            paint.frame = bounds; mask.frame = bounds
            // Short bars sit in the middle; only at full height does the wave hang from the water line as in the icon.
            for i in 0..<5 { let r = Look.bar(i, s, now[i], midX: bounds.midX, top: (bounds.height - s) / 2 + (0.5 - Look.water) * s * (1 - now[2])); bars[i].frame = r; bars[i].cornerRadius = r.width / 2 }
            CATransaction.commit()
        }
        private static func height(_ m: Motion, _ i: Int, _ t: Double, _ v: CGFloat) -> CGFloat {
            let k = Double(i)
            switch m {
            case .still: return 1
            case .flat: return 0.12
            case .calm: return 0.72 + 0.2 * sin(t * 1.5 - k * 0.75)
            case .voice: return 0.36 + 0.06 * sin(t * 2.2 - k * 0.8) + v * (0.62 + 0.28 * sin(t * 13 + k * 2.1))
            case .run: return 0.3 + 0.62 * pow(max(0, sin(t * 5.2 - k * 0.85)), 2)
            case .work: return 0.78 + 0.22 * sin(t * 7 - k * 1.1)
            }
        }
    }
}

/// Deep water with a slow swell, behind the welcome window.
struct Ocean: View {
    @Environment(\.accessibilityReduceMotion) private var steady
    private static func c(_ h: Int) -> Color { Color(red: Double(h >> 16 & 255) / 255, green: Double(h >> 8 & 255) / 255, blue: Double(h & 255) / 255) }
    private static let colours = [0x071022, 0x10183A, 0x1B2458, 0x161C45, 0x2D2C67, 0x584176, 0x7E557F, 0xD29389, 0xF0B39A].map(c)
    var body: some View {
        TimelineView(.animation(minimumInterval: 1 / 20, paused: steady)) { t in
            let x = t.date.timeIntervalSinceReferenceDate, w = { (a: Double, s: Double, p: Double) in Float(a * sin(x * s + p)) }
            MeshGradient(width: 3, height: 3, points: [
                [0, 0], [0.5 + w(0.12, 0.31, 0), 0], [1, 0],
                [0, 0.46 + w(0.07, 0.27, 1)], [0.5 + w(0.16, 0.23, 2), 0.44 + w(0.09, 0.37, 0.5)], [1, 0.5 + w(0.08, 0.29, 3)],
                [0, 1], [0.5 + w(0.1, 0.21, 4), 1], [1, 1],
            ], colors: Self.colours)
        }.ignoresSafeArea()
    }
}

/// A round button without a frame until the pointer is on it.
struct Dot: ButtonStyle {
    var tint: Color? = nil
    struct Face: View {
        let c: Configuration, tint: Color?; @State private var over = false
        var body: some View {
            c.label.font(.system(size: 12, weight: .semibold)).foregroundStyle(tint.map(AnyShapeStyle.init) ?? AnyShapeStyle(over ? .primary : .secondary))
                .frame(width: 26, height: 26).background(.primary.opacity(c.isPressed ? 0.16 : over ? 0.09 : 0), in: .circle).contentShape(.circle)
                .onHover { over = $0 }.animation(.easeOut(duration: 0.12), value: over)
        }
    }
    func makeBody(configuration c: Configuration) -> some View { Face(c: c, tint: tint) }
}

/// The main button of the welcome window.
struct Pill: ButtonStyle {
    var quiet = false
    @Environment(\.isEnabled) private var on
    func makeBody(configuration c: Configuration) -> some View {
        c.label.font(.system(size: quiet ? 13 : 15, weight: .semibold, design: .rounded)).foregroundStyle(quiet ? AnyShapeStyle(.white) : AnyShapeStyle(Look.abyss))
            .padding(.horizontal, quiet ? 14 : 26).frame(height: quiet ? 30 : 42)
            .background(quiet ? AnyShapeStyle(.ultraThinMaterial) : AnyShapeStyle(.white), in: .capsule)
            .overlay { Capsule().strokeBorder(.white.opacity(quiet ? 0.3 : 0.72), lineWidth: 0.8) }
            .shadow(color: quiet ? .black.opacity(0.12) : Look.blue.opacity(0.22), radius: quiet ? 7 : 16, y: quiet ? 3 : 7)
            .contentShape(.capsule)
            .opacity(on ? c.isPressed ? 0.75 : 1 : 0.4).scaleEffect(c.isPressed ? 0.98 : 1).animation(.easeOut(duration: 0.12), value: c.isPressed)
    }
}

/// Buttons in the small window. The system styles turn grey there, because the window hardly ever has the keyboard.
struct Chip: ButtonStyle {
    var strong = false
    func makeBody(configuration c: Configuration) -> some View {
        c.label.font(.system(size: 12, weight: .semibold)).foregroundStyle(strong ? AnyShapeStyle(.white) : AnyShapeStyle(.primary)).padding(.horizontal, 13).frame(height: 26)
            .background(strong ? AnyShapeStyle(Look.blue) : AnyShapeStyle(.primary.opacity(0.1)), in: .capsule)
            .overlay { Capsule().strokeBorder(.white.opacity(strong ? 0.24 : 0.08), lineWidth: 0.7) }
            .contentShape(.capsule).opacity(c.isPressed ? 0.7 : 1)
    }
}

/// A key as it looks on the keyboard.
struct Key: View {
    let name: String; var big = false
    var body: some View {
        Text(name).font(.system(size: big ? 19 : 11, weight: .medium)).fixedSize().padding(.horizontal, big ? 16 : 6).frame(minWidth: big ? 54 : 20, minHeight: big ? 48 : 19)
            .background(.primary.opacity(big ? 0.14 : 0.08), in: .rect(cornerRadius: big ? 12 : 5.5))
            .overlay { RoundedRectangle(cornerRadius: big ? 12 : 5.5).strokeBorder(.primary.opacity(big ? 0.25 : 0.1)) }
    }
}
