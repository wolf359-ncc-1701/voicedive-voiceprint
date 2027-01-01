import AVFoundation
import Speech
import DiveCore

/// Open microphone plus on-device streaming recognition. Audio never leaves this Mac.
final class Ear: @unchecked Sendable {
    struct Heard: Sendable { var text = ""; var changedAt = 0.0; var voiceAt = 0.0; var speechStart = 0.0; var settled = false }
    private let engine = AVAudioEngine()
    private var analyzer: SpeechAnalyzer?
    private var transcriber: SpeechTranscriber?
    private var feed: AsyncStream<AnalyzerInput>.Continuation?
    private var results: Task<Void, Never>?
    private let lock = NSLock()
    private var finals = "", volatile = "", volatileEnd = 0.0, changedAt = 0.0, voiceAt = 0.0, speechStart = 0.0, floor: Float = 0.002, peak: Float = 0
    private var samples = 0.0, rate = 16000.0, cutoff = 0.0, flushedFor = 0.0
    private(set) var running = false
    private let gate = VoiceGate()
    private var voiceprintProvider: (@Sendable () -> VoiceprintConfiguration?)?
    /// Live state of speaker verification — reflects toggles immediately mid-session.
    var voiceprinting: Bool { lock.withLock { voiceprintProvider }?() != nil }
    private static let pause = ProcessInfo.processInfo.environment["VOICEDIVE_PAUSE"].flatMap(Double.init) ?? 0.18
    var muted = false
    private(set) var echoCancelling = false
    /// The user's own words, which the recogniser should expect.
    var expected: [String] = [] { didSet { if expected != oldValue, let a = analyzer { Task { await self.hint(a) } } } }
    private func hint(_ a: SpeechAnalyzer) async {
        let c = AnalysisContext(); c.contextualStrings[.general] = (Lang.current == .zh ? ["往下翻", "往上翻", "退下", "访达", "备忘录", "系统设置", "飞书", "微信", "抢红包", "让 Claude", "豆包"] : ["scroll down", "scroll up", "Ask Claude", "Tell Claude", "Tell Codex", "Claude Code", "Tell Grok Bot", "Grok Bot", "Ask Gemini", "Tell Gemini", "Write an email", "Write a reply", "Write a"]) + ["Codex", "ChatGPT", "Cursor", "Gemini", "Grok", "Kimi", "DeepSeek"] + expected
        try? await a.setContext(c)
    }

    var heard: Heard { lock.withLock { Heard(text: Punctuation.tidy(String((finals + volatile).drop { $0.isPunctuation || $0.isWhitespace })), changedAt: changedAt, voiceAt: voiceAt, speechStart: speechStart, settled: volatile.isEmpty && !finals.isEmpty) } }

    enum Failure: LocalizedError {
        case mic, language, format
        var errorDescription: String? { switch self { case .mic: L("没有麦克风权限", "no microphone permission"); case .language: L("这台 Mac 不支持中文本机识别", "this Mac cannot recognise English by itself"); case .format: L("音频格式不可用", "unusable audio format") } }
    }

    /// Downloads the speech model ahead of time.
    static func fetch() async {
        guard let loc = await SpeechTranscriber.supportedLocale(equivalentTo: Locale(identifier: Lang.current.speech())) else { return }
        let t = SpeechTranscriber(locale: loc, transcriptionOptions: [], reportingOptions: [.volatileResults, .fastResults], attributeOptions: [])
        do { if let r = try await AssetInventory.assetInstallationRequest(supporting: [t]) { Log.note("speech model: downloading"); try await r.downloadAndInstall(); Log.note("speech model: ready") } } catch { Log.note("speech model failed \(error.localizedDescription)") }
    }

    func prepare(status: @escaping @Sendable (String) -> Void) async throws -> AVAudioFormat {
        guard let loc = await SpeechTranscriber.supportedLocale(equivalentTo: Locale(identifier: Lang.current.speech())) else { throw Failure.language }
        let t = SpeechTranscriber(locale: loc, transcriptionOptions: [], reportingOptions: [.volatileResults, .fastResults], attributeOptions: [])
        if let r = try await AssetInventory.assetInstallationRequest(supporting: [t]) {
            let late = Task { try await Task.sleep(for: .seconds(1.5)); status(L("正在下载中文识别模型…", "Downloading the English speech model…")) }   // usually it is there already and this takes no time
            defer { late.cancel() }
            try await r.downloadAndInstall()
        }
        guard let f = await SpeechAnalyzer.bestAvailableAudioFormat(compatibleWith: [t]) else { throw Failure.format }
        let a = SpeechAnalyzer(modules: [t], options: .init(priority: .userInitiated, modelRetention: .processLifetime))
        await hint(a)
        try await a.prepareToAnalyze(in: f)
        transcriber = t; analyzer = a; rate = f.sampleRate
        let (s, k) = AsyncStream<AnalyzerInput>.makeStream(); feed = k
        results = Task { [weak self] in
            do { for try await r in t.results { self?.take(String(r.text.characters), final: r.isFinal, end: r.range.end.seconds) } }
            catch { Log.note("recogniser stopped: \(error.localizedDescription)") }
        }
        try await a.start(inputSequence: s)
        return f
    }

    private func take(_ s: String, final: Bool, end: Double) {
        lock.withLock {
            guard end > cutoff + 0.02 else { return }   // belongs to an utterance already handled
            let before = finals + volatile
            // At a forced end the recogniser sometimes answers "..." for words it had already reported: then those words stand.
            var s = final && !s.contains(where: { $0.isLetter || $0.isNumber }) && end >= volatileEnd - 0.1 && volatile.contains(where: \.isLetter) ? volatile : s
            if let a = finals.last, let b = s.first, a.isASCII, b.isASCII, !a.isWhitespace, b.isLetter || b.isNumber { s = " " + s }
            if final { finals += s; volatile = "" } else { volatile = s; volatileEnd = end }
            let nowText = finals + volatile
            if nowText != before {
                let now = CACurrentMediaTime()
                changedAt = now
                if speechStart == 0, !nowText.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty { speechStart = max(0, now - 0.7) }
            }
        }
    }
    private var _loud: Float = 0
    /// How loud it is right now, from 0 to 1, for the moving bars.
    var loud: Float { lock.withLock { running && !muted ? _loud : 0 } }
    /// Loudest input since the last utterance and the noise floor, for the log.
    var level: (peak: Float, floor: Float) { lock.withLock { (peak, floor) } }
    /// Forget the current utterance; later results for the same audio are ignored.
    func consume() {
        lock.withLock { finals = ""; volatile = ""; speechStart = 0; cutoff = samples / rate; changedAt = CACurrentMediaTime(); peak = 0 }
        let a = analyzer; Task { try? await a?.finalize(through: nil) }
    }

    /// Verifies a committed utterance against the enrolled speaker template over the parallel ring buffer.
    func verifyUtterance(from start: Double, to end: Double, allowShortFallback: Bool = false) async -> VoiceGate.Verdict {
        guard let config = lock.withLock({ voiceprintProvider })?() else { return .allow(score: nil) }
        return await gate.verify(from: start, to: end, configuration: config, allowShortFallback: allowShortFallback)
    }

    func start(voiceprint: (@Sendable () -> VoiceprintConfiguration?)? = nil, status: @escaping @Sendable (String) -> Void) async throws {
        guard !running else { return }
        #if DEBUG || FILM
        if Film.folder != nil { let f = try await prepare(status: status); running = true; Film.play(into: self, f) { [weak self] in self?.running == true }; return }
        #endif
        guard await AVCaptureDevice.requestAccess(for: .audio) else { throw Failure.mic }
        let f = try await prepare(status: status)
        try Task.checkCancellation()   // closed meanwhile: do not switch the microphone on at all
        let input = engine.inputNode
        do {
            try input.setVoiceProcessingEnabled(true); echoCancelling = true
            input.voiceProcessingOtherAudioDuckingConfiguration = .init(enableAdvancedDucking: false, duckingLevel: .min)
        } catch { Log.note("voice processing unavailable") }
        let native = input.outputFormat(forBus: 0)
        guard native.sampleRate > 0, let mono = AVAudioFormat(commonFormat: .pcmFormatFloat32, sampleRate: native.sampleRate, channels: 1, interleaved: false), let conv = AVAudioConverter(from: mono, to: f) else { throw Failure.format }
        gate.reset()
        lock.withLock { voiceprintProvider = voiceprint }
        input.installTap(onBus: 0, bufferSize: AVAudioFrameCount(native.sampleRate * 0.02), format: native) { [weak self] b, _ in
            guard let self, !self.muted, let src = b.floatChannelData, let m = AVAudioPCMBuffer(pcmFormat: mono, frameCapacity: b.frameLength) else { return }
            m.frameLength = b.frameLength; memcpy(m.floatChannelData![0], src[0], Int(b.frameLength) * 4)
            if self.voiceprinting { self.gate.append(m, at: CACurrentMediaTime()) }
            self.push(m, conv, f)
        }
        engine.prepare()
        do { try engine.start() } catch { gate.reset(); lock.withLock { voiceprintProvider = nil }; throw error }
        running = true
        Log.note("mic on, echo cancelling \(echoCancelling)\(voiceprinting ? ", voiceprint parallel ring on" : "")")
    }

    func push(_ m: AVAudioPCMBuffer, _ conv: AVAudioConverter, _ f: AVAudioFormat) {
        let n = Int(m.frameLength), p = m.floatChannelData![0]; var e: Float = 0
        for i in 0..<n { e += p[i] * p[i] }
        let rms = sqrt(e / Float(max(1, n)))
        guard let out = AVAudioPCMBuffer(pcmFormat: f, frameCapacity: AVAudioFrameCount(Double(n) * f.sampleRate / m.format.sampleRate) + 32) else { return }
        var given = false
        conv.convert(to: out, error: nil) { _, st in if given { st.pointee = .noDataNow; return nil }; given = true; st.pointee = .haveData; return m }
        // The recogniser reports about once a second; asking it to finalise at a pause gets the words out sooner.
        let flush = lock.withLock { () -> Bool in
            floor = rms < floor ? floor * 0.9 + rms * 0.1 : floor * 0.9998 + rms * 0.0002   // slow, so long speech does not raise its own bar
            let now = CACurrentMediaTime()
            peak = max(peak, rms)
            let now01 = min(1, max(0, (20 * log10(max(rms, 1e-6)) + 52) / 34))   // quiet room to clear speech
            _loud += (now01 - _loud) * (now01 > _loud ? 0.6 : 0.18)
            if rms > max(0.0025, floor * 3) {
                voiceAt = now
                if speechStart == 0 { speechStart = now }
            }
            samples += Double(out.frameLength)
            // Words can arrive from speech too quiet for the level check; then their arrival marks the voice.
            let last = !volatile.isEmpty && changedAt > voiceAt + 1 ? changedAt : voiceAt
            guard last > flushedFor, now - last > Self.pause else { return false }
            flushedFor = last; return true
        }
        if out.frameLength > 0 { feed?.yield(AnalyzerInput(buffer: out)) }
        if flush { let a = analyzer; Task { try? await a?.finalize(through: nil) } }
    }

    func stop() {
        guard running || analyzer != nil else { return }
        if running { if engine.isRunning { engine.inputNode.removeTap(onBus: 0); engine.stop() }; running = false }
        gate.reset(); lock.withLock { voiceprintProvider = nil }
        feed?.finish(); feed = nil; results?.cancel(); results = nil
        let a = analyzer; analyzer = nil; transcriber = nil
        Task { await a?.cancelAndFinishNow() }
        lock.withLock { finals = ""; volatile = ""; volatileEnd = 0; speechStart = 0; samples = 0; cutoff = 0 }
        Log.note("mic off")
    }

    /// Plays a recording through the recogniser in real time and reports when each text arrived. Used by `--probe-asr`.
    static func probe(_ path: String, expecting: [String] = []) async throws {
        let ear = Ear(); ear.expected = expecting; let f = try await ear.prepare { print($0) }
        let file = try AVAudioFile(forReading: URL(fileURLWithPath: path)), mono = AVAudioFormat(commonFormat: .pcmFormatFloat32, sampleRate: file.fileFormat.sampleRate, channels: 1, interleaved: false)!
        guard let conv = AVAudioConverter(from: mono, to: f) else { throw Failure.format }
        let step = AVAudioFrameCount(mono.sampleRate * 0.02), t0 = CACurrentMediaTime(); var seen = "", n = 0, voiceEnd = 0.0
        let ends = Endpointer(); var over: [Double?: Double] = [:]   // when the sentence would be taken as finished, by the model's opinion
        let total = Int(Double(file.length) / Double(step)) + 100
        while n < total {
            let b = AVAudioPCMBuffer(pcmFormat: mono, frameCapacity: step)!
            if file.framePosition < file.length { try file.read(into: b, frameCount: step) } else { b.frameLength = step }
            ear.push(b, conv, f); n += 1
            let h = ear.heard
            if h.voiceAt > 0 { voiceEnd = h.voiceAt - t0 }
            for f in [nil, 0.95] as [Double?] where over[f] == nil && !h.text.isEmpty {
                let now = CACurrentMediaTime(), quiet = now - h.voiceAt
                if ends.judge(h.text, stable: now - h.changedAt + (h.settled && quiet > 0.15 ? 0.12 : 0), silence: quiet, finished: f) == .commit { over[f] = now - t0; print(String(format: "%.2fs  taken as finished (model says %@): %@", now - t0, f == nil ? "nothing" : "finished", h.text)) }
            }
            if h.text != seen { seen = h.text; print(String(format: "%.2fs  %@", CACurrentMediaTime() - t0, seen)) }
            try await Task.sleep(for: .seconds(max(0, t0 + Double(n) * 0.02 - CACurrentMediaTime())))
        }
        print(String(format: "voice ended %.2fs, last text %.2fs, lag %.0f ms", voiceEnd, ear.heard.changedAt - t0, (ear.heard.changedAt - t0 - voiceEnd) * 1000)); ear.stop()
    }
}
