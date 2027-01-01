import SwiftUI

/// The shared motion vocabulary of the compact surface and the onboarding hero.
enum BlossomMode: Equatable {
    case dormant
    case ready
    case listening
    case thinking
    case acting
    case asking
}

/// VoiceDive's five-petal tide bloom: the app icon's five sound columns became a soft glass body.
/// Geometry follows state; colour follows voice; the silver rim stays stable so growth never reads as layout jitter.
struct Blossom: View {
    var mode: BlossomMode
    var muted = false
    var voiceprint = false
    var size: CGFloat = 96
    var loud: () -> Float = { 0 }

    @Environment(\.colorScheme) private var scheme
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @Environment(\.accessibilityReduceTransparency) private var reduceTransparency

    var body: some View {
        TimelineView(.animation(minimumInterval: 1 / 30, paused: reduceMotion || mode == .dormant)) { timeline in
            let t = reduceMotion ? 0 : timeline.date.timeIntervalSinceReferenceDate
            let voice = mode == .listening && !muted ? min(1, max(0, Double(loud()))) : 0
            let energy = energy(t, voice)
            let phase = phase(t)
            let shape = TideBloomShape(
                phase: phase,
                energy: energy,
                pinch: mode == .acting ? 1 : 0,
                definition: mode == .asking ? 1 : 0
            )
            art(t, voice: voice, energy: energy, phase: phase, shape: shape)
                .frame(width: size, height: size)
                .scaleEffect(x: scaleX(energy), y: scaleY(energy))
                .animation(.spring(response: 0.42, dampingFraction: 0.78), value: mode)
                .accessibilityHidden(true)
        }
    }

    private func phase(_ t: Double) -> Double {
        switch mode {
        case .dormant: 0
        case .ready: t * 0.35
        case .listening: t * 0.72
        case .thinking: t * 1.65
        case .acting: t * 2.15
        case .asking: t * 0.9
        }
    }

    private func energy(_ t: Double, _ voice: Double) -> Double {
        let breath = 0.5 + 0.5 * sin(t * 1.32)
        switch mode {
        case .dormant: return 0.05 + 0.035 * breath
        case .ready: return 0.28 + 0.08 * breath
        case .listening: return muted ? 0.08 : max(0.17 + 0.06 * breath, voice)
        case .thinking: return 0.48 + 0.22 * (0.5 + 0.5 * sin(t * 3.4))
        case .acting: return 0.62 + 0.3 * pow(max(0, sin(t * 4.8)), 2)
        case .asking: return 0.46 + 0.3 * (0.5 + 0.5 * sin(t * 2.3))
        }
    }

    private func scaleX(_ energy: Double) -> CGFloat {
        let acting = mode == .acting ? 1.0 : 0
        return CGFloat(1 + acting * 0.055 + energy * 0.018)
    }

    private func scaleY(_ energy: Double) -> CGFloat {
        let acting = mode == .acting ? 1.0 : 0
        return CGFloat(1 - acting * 0.045 + energy * 0.016)
    }

    @ViewBuilder
    private func art(_ t: Double, voice: Double, energy: Double, phase: Double, shape: TideBloomShape) -> some View {
        let quiet = mode == .dormant || mode == .ready
        let accentOpacity = quiet ? 0.16 + energy * 0.35 : 0.36 + energy * 0.64
        let neutral: [Color] = scheme == .dark
            ? [Color(red: 0.32, green: 0.36, blue: 0.49), Color(red: 0.16, green: 0.19, blue: 0.31), Color(red: 0.43, green: 0.48, blue: 0.64), Color(red: 0.19, green: 0.23, blue: 0.37), Color(red: 0.32, green: 0.36, blue: 0.49)]
            : [Color(red: 0.88, green: 0.91, blue: 0.98), Color(red: 0.66, green: 0.73, blue: 0.91), Color(red: 0.98, green: 0.99, blue: 1), Color(red: 0.70, green: 0.76, blue: 0.92), Color(red: 0.88, green: 0.91, blue: 0.98)]
        let coloured = mode == .asking
            ? [Look.ice, Look.blue, Color(red: 0.96, green: 0.72, blue: 0.53), Look.blue, Look.ice]
            : [Look.deep, Look.blue, Look.ice, Look.blue, Look.deep]

        ZStack {
            shape.fill(AngularGradient(colors: neutral, center: .center, angle: .degrees(phase * 22)))
            shape.fill(AngularGradient(colors: coloured, center: .center, angle: .degrees(-phase * 26)))
                .opacity(accentOpacity)

            pigment(t, phase: phase, energy: energy, voice: voice)
                .clipShape(shape)
                .blendMode(reduceTransparency ? .normal : .plusLighter)

            if mode == .acting || mode == .thinking {
                Circle()
                    .trim(from: 0.08, to: 0.24)
                    .stroke(
                        AngularGradient(colors: [.clear, .white.opacity(0.9), Look.ice, .clear], center: .center),
                        style: StrokeStyle(lineWidth: max(1.2, size * 0.018), lineCap: .round)
                    )
                    .rotationEffect(.degrees(phase * 92))
                    .padding(size * 0.09)
                    .blur(radius: reduceMotion ? 0 : 0.5)
                    .opacity(0.78)
            }

            TideGlyph(phase: phase, energy: energy, mode: mode)
                .frame(width: size * 0.31, height: size * 0.25)
                .opacity(mode == .dormant ? 0.42 : 0.72 + energy * 0.2)

            shape
                .stroke(
                    LinearGradient(
                        colors: [
                            Color.white.opacity(reduceTransparency ? 0.9 : 0.72),
                            (voiceprint && mode == .listening ? Color(red: 0.34, green: 0.86, blue: 0.72) : Look.ice).opacity(mode == .asking ? 0.72 : voiceprint && mode == .listening ? 0.68 : 0.46),
                            Color.white.opacity(0.20),
                        ],
                        startPoint: .topLeading,
                        endPoint: .bottomTrailing
                    ),
                    style: StrokeStyle(lineWidth: max(1.2, size * 0.016), lineCap: .round, lineJoin: .round)
                )

            Ellipse()
                .fill(
                    LinearGradient(
                        colors: [.white.opacity(0.72), .white.opacity(0.06), .clear],
                        startPoint: .topLeading,
                        endPoint: .bottomTrailing
                    )
                )
                .frame(width: size * 0.36, height: size * 0.2)
                .rotationEffect(.degrees(-28))
                .blur(radius: 0.8)
                .offset(x: -size * 0.18, y: -size * 0.22)
                .blendMode(.screen)
        }
        .clipShape(shape)
        .glassEffect(.regular, in: shape)
        .overlay {
            if !reduceTransparency {
                shape
                    .stroke(Color.white.opacity(0.26), lineWidth: 0.8)
                    .blur(radius: 0.7)
                    .offset(y: 1)
                    .mask(shape)
            }
        }
        .shadow(color: shadowColour(energy), radius: size * 0.2, y: size * 0.085)
        .shadow(color: .black.opacity(scheme == .dark ? 0.28 : 0.14), radius: size * 0.11, y: size * 0.04)
    }

    private func shadowColour(_ energy: Double) -> Color {
        switch mode {
        case .dormant: return .black.opacity(0.12)
        case .asking: return Color(red: 0.95, green: 0.68, blue: 0.47).opacity(0.2 + energy * 0.16)
        case .acting, .thinking: return Look.blue.opacity(0.25 + energy * 0.25)
        case .listening: return Look.blue.opacity(muted ? 0.08 : 0.18 + energy * 0.3)
        case .ready: return Look.blue.opacity(0.14)
        }
    }

    private func pigment(_ t: Double, phase: Double, energy: Double, voice: Double) -> some View {
        let pool = size * (0.44 + energy * 0.1)
        let x = CGFloat(cos(phase * 0.96)) * size * 0.12
        let y = CGFloat(sin(phase * 0.72)) * size * 0.1
        let x2 = CGFloat(cos(phase * 0.53 + 2.2)) * size * 0.11
        let y2 = CGFloat(sin(phase * 0.88 + 1.1)) * size * 0.13
        return ZStack {
            Circle()
                .fill(
                    RadialGradient(
                        colors: [Look.ice.opacity(0.52 + voice * 0.32), Look.blue.opacity(0.34), .clear],
                        center: .center,
                        startRadius: 0,
                        endRadius: pool * 0.55
                    )
                )
                .frame(width: pool, height: pool * 0.8)
                .offset(x: -size * 0.09 + x, y: -size * 0.12 + y)
                .blur(radius: reduceMotion ? 6 : 3.5)

            Circle()
                .fill(
                    RadialGradient(
                        colors: [Look.deep.opacity(0.38 + voice * 0.24), Look.blue.opacity(0.2), .clear],
                        center: .center,
                        startRadius: 0,
                        endRadius: pool * 0.5
                    )
                )
                .frame(width: pool * 0.86, height: pool)
                .offset(x: size * 0.13 + x2, y: size * 0.13 + y2)
                .blur(radius: reduceMotion ? 7 : 4)
        }
    }
}

/// A rounded five-lobed glass contour. The closed form is intentionally close to a circle at rest;
/// work pinches it into a wider capsule and questions make the petals a little more legible.
struct TideBloomShape: Shape {
    var phase: Double
    var energy: Double
    var pinch: Double
    var definition: Double

    func path(in rect: CGRect) -> Path {
        let centre = CGPoint(x: rect.midX, y: rect.midY)
        let base = Double(min(rect.width, rect.height)) * (0.435 + energy * 0.012)
        var path = Path()
        let count = 144
        for i in 0...count {
            let a = Double(i) / Double(count) * .pi * 2
            let lobe = cos(5 * a - phase * 0.16)
            let secondary = cos(2 * a + phase * 0.31)
            let edge = 1
                + (0.055 + definition * 0.014) * lobe
                + (0.025 + pinch * 0.008) * secondary
                + 0.016 * energy * cos(a * 3 - phase * 0.7)
            let x = centre.x + CGFloat(cos(a) * base * edge * (1 + pinch * 0.055))
            let y = centre.y + CGFloat(sin(a) * base * edge * (1 - pinch * 0.065))
            if i == 0 { path.move(to: CGPoint(x: x, y: y)) }
            else { path.addLine(to: CGPoint(x: x, y: y)) }
        }
        path.closeSubpath()
        return path
    }
}

/// The five sound columns from the VoiceDive app icon, kept dark like the opening in Skydive's Blossom.
private struct TideGlyph: View {
    var phase: Double
    var energy: Double
    var mode: BlossomMode

    var body: some View {
        Canvas { context, size in
            let gap = size.width * 0.055
            let width = (size.width - gap * 4) / 5
            let floor: Double = mode == .acting ? 0.42 : 0.28
            for i in 0..<5 {
                let k = Double(i)
                let motion = 0.5 + 0.5 * sin(phase * (mode == .thinking ? 2.6 : 1.9) + k * 1.18)
                let height = size.height * CGFloat(floor + (0.5 + energy * 0.25) * motion)
                let x = CGFloat(i) * (width + gap)
                let rect = CGRect(x: x, y: (size.height - height) / 2, width: width, height: height)
                let path = Path(roundedRect: rect, cornerRadius: width / 2)
                context.fill(path, with: .color(Color(red: 0.05, green: 0.08, blue: 0.17).opacity(0.78)))
            }
        }
    }
}
