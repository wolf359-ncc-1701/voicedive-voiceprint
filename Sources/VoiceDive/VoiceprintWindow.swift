import SwiftUI
import DiveCore

struct VoiceprintView: View {
    @ObservedObject var model: Voiceprint
    let close: () -> Void
    @State private var confirmRemove = false

    private var heroMode: BlossomMode {
        switch model.phase {
        case .preparing, .processing: .thinking
        case .recording: .listening
        case .failed: .asking
        case .done, .idle: .ready
        }
    }

    var body: some View {
        ZStack {
            Ocean()
            VStack(spacing: 18) {
                VStack(spacing: 3) {
                    Blossom(mode: heroMode, size: 76)
                    Text(L("我的声纹", "My Voice")).font(.system(size: 27, weight: .semibold, design: .rounded)).foregroundStyle(.white)
                    Text(L("人多的时候，只听你的声音", "In a crowd, hear only you")).font(.system(size: 14, weight: .medium, design: .rounded)).foregroundStyle(.white.opacity(0.7))
                }
                content.frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .top)
                Text(L("声纹只保存在这台 Mac 上，只保存数学特征，不保存录音，也不会上传。", "Your voiceprint stays on this Mac. Only a mathematical template is saved, never the recording."))
                    .font(.system(size: 11)).foregroundStyle(.white.opacity(0.58)).multilineTextAlignment(.center).fixedSize(horizontal: false, vertical: true).padding(.horizontal, 12)
            }.padding(.horizontal, 38).padding(.top, 24).padding(.bottom, 22)
        }.frame(width: 500, height: 560)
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
            VStack(spacing: 15) {
                Text("\(model.secondsLeft)").font(.system(size: 54, weight: .bold, design: .rounded)).foregroundStyle(.white).contentTransition(.numericText())
                Text(L("请用平常的语气自然说话 15 秒", "Speak naturally for 15 seconds")).font(.system(size: 17, weight: .semibold)).foregroundStyle(.white)
                ProgressView(value: model.progress).progressViewStyle(.linear).tint(.white).frame(width: 310)
                Text(L("例如说说今天做了什么，或者念一段正在看的文字。", "For example, describe your day or read a paragraph aloud.")).font(.system(size: 13)).foregroundStyle(.white.opacity(0.7)).multilineTextAlignment(.center)
                Button(L("取消", "Cancel")) { model.cancelEnrollment() }.buttonStyle(Pill(quiet: true)).padding(.top, 5)
            }
        case .processing:
            busy(L("正在生成声纹模板…", "Building your voiceprint…"), detail: L("录音只存在于内存里，这一步不会上传音频。", "The recording stays in memory and is discarded after this step."))
        case .done:
            VStack(spacing: 14) {
                Image(systemName: "checkmark.seal.fill").font(.system(size: 50)).foregroundStyle(.green)
                Text(L("声纹已保存并开启", "Voiceprint saved and enabled")).font(.system(size: 19, weight: .semibold)).foregroundStyle(.white)
                Text(L("下次开始会话时，麦克风里其他人的声音会被过滤。", "From your next session, other voices will be filtered out.")).font(.system(size: 13)).foregroundStyle(.white.opacity(0.72))
                Button(L("完成", "Done")) { close() }.buttonStyle(Pill()).keyboardShortcut(.defaultAction).padding(.top, 5)
            }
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
        }.padding(.top, 22)
    }

    private func enrolled(_ profile: VoiceprintProfile) -> some View {
        let when = profile.createdAt.formatted(date: .abbreviated, time: .shortened)
        let active = String(format: "%.1f", profile.activeSeconds)
        return VStack(spacing: 15) {
            HStack(spacing: 12) {
                Image(systemName: "checkmark.circle.fill").font(.system(size: 34)).foregroundStyle(.green)
                VStack(alignment: .leading, spacing: 2) {
                    Text(L("本机声纹已就绪", "Voiceprint ready on this Mac")).font(.system(size: 17, weight: .semibold)).foregroundStyle(.white)
                    Text(L("\(when) · 有效语音 \(active) 秒", "\(when) · \(active) s of speech")).font(.system(size: 12)).foregroundStyle(.white.opacity(0.65))
                }
                Spacer()
            }
            Toggle(L("只识别我的声音", "Only recognize my voice"), isOn: Binding(get: { model.enabled }, set: { model.setEnabled($0) }))
                .toggleStyle(.switch).tint(.white).font(.system(size: 16, weight: .semibold)).foregroundStyle(.white)
            VStack(spacing: 6) {
                HStack {
                    Text(L("匹配严格度", "Match strictness")).font(.system(size: 13, weight: .medium)).foregroundStyle(.white.opacity(0.82))
                    Spacer()
                    Text(String(format: "%.2f", model.threshold)).font(.system(size: 12, weight: .semibold, design: .monospaced)).foregroundStyle(.white.opacity(0.72))
                }
                Slider(value: Binding(get: { model.threshold }, set: { model.setThreshold($0) }), in: 0.30...0.80, step: 0.05).tint(.white)
                HStack {
                    Text(L("宽松", "Lenient")); Spacer(); Text(L("严格", "Strict"))
                }.font(.system(size: 11)).foregroundStyle(.white.opacity(0.55))
                Text(L("别人被误收时调高；自己偶尔被过滤时调低。下一次开始会话生效。", "Raise it if other voices get through; lower it if your own voice is missed. Applies to the next session.")).font(.system(size: 11)).foregroundStyle(.white.opacity(0.6)).multilineTextAlignment(.center).padding(.top, 3)
            }.padding(14).background(.ultraThinMaterial, in: .rect(cornerRadius: 14)).overlay { RoundedRectangle(cornerRadius: 14).strokeBorder(.white.opacity(0.16), lineWidth: 0.8) }
            HStack(spacing: 12) {
                Button(L("重新录入", "Enroll Again")) { model.startEnrollment() }.buttonStyle(Pill(quiet: true))
                Button(L("删除声纹", "Delete Voiceprint")) { confirmRemove = true }.buttonStyle(Pill(quiet: true))
            }
        }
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
        super.init(contentRect: NSRect(x: 0, y: 0, width: 500, height: 560), styleMask: [.titled, .closable, .fullSizeContentView], backing: .buffered, defer: false)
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
