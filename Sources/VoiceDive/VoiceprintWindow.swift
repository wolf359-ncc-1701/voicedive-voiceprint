import SwiftUI
import DiveCore

struct VoiceprintView: View {
    @ObservedObject var model: Voiceprint
    let close: () -> Void
    @State private var confirmRemove = false

    private var heroMode: BlossomMode {
        switch model.phase {
        case .preparing, .processing: return .thinking
        case .recording: return .listening
        case .failed: return .asking
        case .done, .idle:
            if case .recording = model.selfTest { return .listening }
            if case .checking = model.selfTest { return .thinking }
            return .ready
        }
    }

    var body: some View {
        ZStack {
            Ocean()
            VStack(spacing: 16) {
                VStack(spacing: 3) {
                    Blossom(mode: heroMode, voiceprint: model.enabled && model.profile != nil, size: 74) { [model] in model.inputLevel }
                    Text(L("我的声纹", "My Voice")).font(.system(size: 26, weight: .semibold, design: .rounded)).foregroundStyle(.white)
                    Text(L("人多的时候，只听你的声音", "In a crowd, hear only you")).font(.system(size: 13.5, weight: .medium, design: .rounded)).foregroundStyle(.white.opacity(0.72))
                }
                content.frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .top)
                Text(L("声纹只保存在这台 Mac 上，只保存数学特征，不保存录音，也不会上传。", "Your voiceprint stays on this Mac. Only a mathematical template is saved, never the recording."))
                    .font(.system(size: 11)).foregroundStyle(.white.opacity(0.58)).multilineTextAlignment(.center).fixedSize(horizontal: false, vertical: true).padding(.horizontal, 12)
            }.padding(.horizontal, 34).padding(.top, 22).padding(.bottom, 20)
        }.frame(width: 500, height: 610)
        .confirmationDialog(L("删除本机声纹？", "Delete the voiceprint?"), isPresented: $confirmRemove) {
            Button(L("删除声纹", "Delete Voiceprint"), role: .destructive) { model.removeProfile() }
            Button(L("取消", "Cancel"), role: .cancel) {}
        } message: {
            Text(L("删除后，“只识别我的声音”会自动关闭，可以随时重新录入。", "You can enroll again at any time."))
        }
    }

    @ViewBuilder private var content: some View {
        switch model.phase {
        case .preparing:
            busy(L("正在准备声纹模型…", "Preparing the voice model…"), detail: L("首次使用需要下载约 30 MB，之后完全离线。", "The first use downloads about 30 MB; later runs are fully offline."))
        case .recording:
            VStack(spacing: 14) {
                Text("\(model.secondsLeft)").font(.system(size: 52, weight: .bold, design: .rounded)).foregroundStyle(.white).contentTransition(.numericText())
                Wave(motion: .voice, white: true) { [model] in model.inputLevel }
                    .frame(width: 72, height: 34)
                Text(L("请用平常的语气自然说话 15 秒", "Speak naturally for 15 seconds")).font(.system(size: 16.5, weight: .semibold)).foregroundStyle(.white)
                ProgressView(value: model.progress).progressViewStyle(.linear).tint(.white).frame(width: 310)
                Text(L("例如说说今天做了什么，或者念一段正在看的文字。", "For example, describe your day or read a paragraph aloud.")).font(.system(size: 12.5)).foregroundStyle(.white.opacity(0.7)).multilineTextAlignment(.center)
                Button(L("取消", "Cancel")) { model.cancelEnrollment() }.buttonStyle(Pill(quiet: true)).padding(.top, 4)
            }
        case .processing:
            busy(L("正在生成声纹模板…", "Building your voiceprint…"), detail: L("录音只存在于内存里，这一步不会上传音频。", "The recording stays in memory and is discarded after this step."))
        case .done:
            VStack(spacing: 14) {
                Image(systemName: "checkmark.seal.fill").font(.system(size: 50)).foregroundStyle(.green)
                Text(L("声纹已保存并开启", "Voiceprint saved and enabled")).font(.system(size: 19, weight: .semibold)).foregroundStyle(.white)
                Text(L("已实时生效，采用并行句级验证，不会增加额外延迟。", "Active immediately with parallel utterance verification and zero added streaming delay.")).font(.system(size: 13)).foregroundStyle(.white.opacity(0.74)).multilineTextAlignment(.center).padding(.horizontal, 12)
                HStack(spacing: 12) {
                    Button(L("测一下匹配度", "Test Match")) { model.resetPhase(); model.startSelfTest() }.buttonStyle(Pill(quiet: true))
                    Button(L("完成", "Done")) { close() }.buttonStyle(Pill()).keyboardShortcut(.defaultAction)
                }.padding(.top, 6)
            }.padding(.top, 14)
        case .failed(let message):
            VStack(spacing: 14) {
                Image(systemName: "exclamationmark.triangle.fill").font(.system(size: 42)).foregroundStyle(.yellow)
                Text(message).font(.system(size: 14, weight: .medium)).foregroundStyle(.white).multilineTextAlignment(.center).fixedSize(horizontal: false, vertical: true)
                Button(L("再试一次", "Try Again")) { model.startEnrollment() }.buttonStyle(Pill()).keyboardShortcut(.defaultAction)
            }.padding(.horizontal, 20)
        case .idle:
            if let profile = model.profile { enrolled(profile) } else { enroll }
        }
    }

    private var enroll: some View {
        VStack(spacing: 16) {
            Image(systemName: "waveform.badge.mic").font(.system(size: 46, weight: .medium)).foregroundStyle(.white.opacity(0.92))
            Text(L("录入 15 秒声纹", "Enroll in 15 seconds")).font(.system(size: 20, weight: .semibold)).foregroundStyle(.white)
            Text(L("在安静或平时常待的环境里，用平常的音量和语速连续说话。录得越自然，之后在嘈杂环境里越稳。", "Use your normal voice and pace. More natural enrollment makes matching steadier in noisy places.")).font(.system(size: 13)).foregroundStyle(.white.opacity(0.76)).multilineTextAlignment(.center).fixedSize(horizontal: false, vertical: true).padding(.horizontal, 18)
            Button(L("开始录入", "Start Enrollment")) { model.startEnrollment() }.buttonStyle(Pill()).keyboardShortcut(.defaultAction).padding(.top, 5)
        }.padding(.top, 26)
    }

    private func enrolled(_ profile: VoiceprintProfile) -> some View {
        let when = profile.createdAt.formatted(date: .abbreviated, time: .shortened)
        let active = String(format: "%.1f", profile.activeSeconds)
        let presets: [(String, Double)] = [
            (L("宽松", "Lenient"), 0.45),
            (L("均衡", "Balanced"), 0.55),
            (L("严格", "Strict"), 0.65),
        ]
        return VStack(spacing: 12) {
            HStack(spacing: 12) {
                Image(systemName: "checkmark.circle.fill").font(.system(size: 32)).foregroundStyle(Color(red: 0.28, green: 0.84, blue: 0.64))
                VStack(alignment: .leading, spacing: 2) {
                    Text(L("本机声纹已就绪", "Voiceprint ready on this Mac")).font(.system(size: 16.5, weight: .semibold)).foregroundStyle(.white)
                    Text(L("\(when) · 有效语音 \(active) 秒", "\(when) · \(active) s of speech")).font(.system(size: 11.5)).foregroundStyle(.white.opacity(0.65))
                }
                Spacer()
                Toggle("", isOn: Binding(get: { model.enabled }, set: { model.setEnabled($0) }))
                    .labelsHidden()
                    .toggleStyle(.switch)
                    .tint(Color(red: 0.22, green: 0.78, blue: 0.62))
            }
            .padding(.horizontal, 14).padding(.vertical, 10)
            .background(.ultraThinMaterial, in: .rect(cornerRadius: 14))
            .overlay { RoundedRectangle(cornerRadius: 14).strokeBorder(.white.opacity(0.16), lineWidth: 0.8) }

            VStack(spacing: 8) {
                HStack {
                    Text(L("匹配门槛", "Match threshold")).font(.system(size: 13, weight: .semibold)).foregroundStyle(.white.opacity(0.88))
                    Spacer()
                    Text(String(format: "%.2f", model.threshold)).font(.system(size: 12.5, weight: .bold, design: .monospaced)).foregroundStyle(.white)
                }
                HStack(spacing: 6) {
                    ForEach(presets, id: \.1) { title, value in
                        let selected = abs(model.threshold - value) < 0.005
                        Button { model.setThreshold(value) } label: {
                            Text("\(title) \(String(format: "%.2f", value))")
                                .font(.system(size: 11.5, weight: selected ? .semibold : .medium, design: .rounded))
                                .foregroundStyle(selected ? Look.abyss : .white.opacity(0.84))
                                .frame(maxWidth: .infinity)
                                .frame(height: 26)
                                .background(selected ? AnyShapeStyle(.white) : AnyShapeStyle(.white.opacity(0.10)), in: .capsule)
                        }
                        .buttonStyle(.plain)
                    }
                }
                Slider(value: Binding(get: { model.threshold }, set: { model.setThreshold($0) }), in: 0.30...0.80, step: 0.05).tint(.white)
                Text(L("别人被误收调高，自己偶尔被过滤调低；调整后立即生效。", "Raise if other voices slip through; lower if yours is missed. Applies immediately.")).font(.system(size: 11)).foregroundStyle(.white.opacity(0.62)).multilineTextAlignment(.center)
            }
            .padding(13)
            .background(.ultraThinMaterial, in: .rect(cornerRadius: 14))
            .overlay { RoundedRectangle(cornerRadius: 14).strokeBorder(.white.opacity(0.16), lineWidth: 0.8) }

            selfTestCard

            HStack(spacing: 12) {
                Button(L("重新录入", "Enroll Again")) { model.startEnrollment() }.buttonStyle(Pill(quiet: true))
                Button(L("删除声纹", "Delete Voiceprint")) { confirmRemove = true }.buttonStyle(Pill(quiet: true))
            }.padding(.top, 2)
        }
    }

    @ViewBuilder private var selfTestCard: some View {
        VStack(spacing: 8) {
            switch model.selfTest {
            case .idle:
                HStack(spacing: 10) {
                    VStack(alignment: .leading, spacing: 2) {
                        Text(L("实时自测校准", "Quick voice check")).font(.system(size: 13, weight: .semibold)).foregroundStyle(.white.opacity(0.9))
                        Text(L("说一句日常指令，查看当前麦克风下的实际匹配分", "Say a short command to check your real match score")).font(.system(size: 11)).foregroundStyle(.white.opacity(0.62))
                    }
                    Spacer()
                    Button(L("试说一句", "Test")) { model.startSelfTest() }.buttonStyle(Pill(quiet: true))
                }
            case .recording(let p):
                VStack(spacing: 6) {
                    HStack(spacing: 10) {
                        Wave(motion: .voice, white: true) { [model] in model.inputLevel }.frame(width: 44, height: 22)
                        Text(L("请自然说一句，例如「打开微信」…", "Say a short command, e.g. “Open Notes”…")).font(.system(size: 12.5, weight: .medium)).foregroundStyle(.white)
                        Spacer()
                        Button(L("取消", "Cancel")) { model.cancelSelfTest() }.font(.system(size: 11.5)).foregroundStyle(.white.opacity(0.7)).buttonStyle(.plain)
                    }
                    ProgressView(value: p).progressViewStyle(.linear).tint(.white)
                }
            case .checking:
                HStack(spacing: 10) {
                    ProgressView().controlSize(.small).tint(.white)
                    Text(L("正在计算声纹相似度…", "Computing similarity…")).font(.system(size: 12.5)).foregroundStyle(.white.opacity(0.84))
                    Spacer()
                }
            case .result(let score, let passed):
                let clamped = Double(min(1, max(0, score)))
                let suggested = max(0.35, min(0.75, floor((Double(score) - 0.08) * 20) / 20))
                VStack(alignment: .leading, spacing: 7) {
                    HStack {
                        Image(systemName: passed ? "checkmark.circle.fill" : "exclamationmark.triangle.fill")
                            .foregroundStyle(passed ? Color(red: 0.28, green: 0.84, blue: 0.64) : .yellow)
                        Text(passed ? L("匹配通过", "Matched") : L("低于当前门槛", "Below threshold"))
                            .font(.system(size: 13, weight: .semibold)).foregroundStyle(.white)
                        Text(String(format: "%.2f", score))
                            .font(.system(size: 12.5, weight: .bold, design: .monospaced))
                            .foregroundStyle(passed ? Color(red: 0.62, green: 0.96, blue: 0.82) : .yellow)
                        Spacer()
                        if !passed || Double(score) - model.threshold < 0.06, abs(suggested - model.threshold) >= 0.04 {
                            Button(L("设为 \(String(format: "%.2f", suggested))", "Use \(String(format: "%.2f", suggested))")) {
                                model.setThreshold(suggested)
                            }
                            .font(.system(size: 11, weight: .semibold))
                            .foregroundStyle(Look.abyss)
                            .padding(.horizontal, 9).frame(height: 22)
                            .background(.white, in: .capsule)
                            .buttonStyle(.plain)
                        }
                        Button(L("重测", "Retry")) { model.startSelfTest() }
                            .font(.system(size: 11.5, weight: .medium))
                            .foregroundStyle(.white.opacity(0.8))
                            .buttonStyle(.plain)
                    }
                    GeometryReader { geo in
                        ZStack(alignment: .leading) {
                            Capsule().fill(.white.opacity(0.14))
                            Capsule()
                                .fill(passed ? Color(red: 0.28, green: 0.84, blue: 0.64) : Color.yellow)
                                .frame(width: max(6, geo.size.width * clamped))
                            Rectangle()
                                .fill(.white)
                                .frame(width: 2, height: 11)
                                .offset(x: max(0, min(geo.size.width - 2, geo.size.width * model.threshold)))
                        }
                    }
                    .frame(height: 7)
                }
            case .failed(let msg):
                HStack(spacing: 8) {
                    Image(systemName: "exclamationmark.circle").foregroundStyle(.yellow)
                    Text(msg).font(.system(size: 11.5)).foregroundStyle(.white.opacity(0.85)).lineLimit(2)
                    Spacer()
                    Button(L("重试", "Retry")) { model.startSelfTest() }.buttonStyle(Pill(quiet: true))
                }
            }
        }
        .padding(13)
        .background(.ultraThinMaterial, in: .rect(cornerRadius: 14))
        .overlay { RoundedRectangle(cornerRadius: 14).strokeBorder(.white.opacity(0.16), lineWidth: 0.8) }
    }

    private func busy(_ title: String, detail: String) -> some View {
        VStack(spacing: 14) {
            ProgressView().controlSize(.large).tint(.white)
            Text(title).font(.system(size: 17, weight: .semibold)).foregroundStyle(.white)
            Text(detail).font(.system(size: 13)).foregroundStyle(.white.opacity(0.7)).multilineTextAlignment(.center).fixedSize(horizontal: false, vertical: true).padding(.horizontal, 16)
        }.padding(.top, 30)
    }
}

final class VoiceprintWindow: NSWindow, NSWindowDelegate {
    var closed: () -> Void = {}
    init(_ model: Voiceprint) {
        super.init(contentRect: NSRect(x: 0, y: 0, width: 500, height: 610), styleMask: [.titled, .closable, .fullSizeContentView], backing: .buffered, defer: false)
        titlebarAppearsTransparent = true; titleVisibility = .hidden; title = "VoiceDive"
        isMovableByWindowBackground = true; isReleasedWhenClosed = false; appearance = NSAppearance(named: .darkAqua)
        standardWindowButton(.miniaturizeButton)?.isHidden = true
        standardWindowButton(.zoomButton)?.isHidden = true
        contentView = NSHostingView(rootView: VoiceprintView(model: model) { [weak self] in self?.close() })
        delegate = self
        center()
    }
    func windowWillClose(_ notification: Notification) { closed() }
}
