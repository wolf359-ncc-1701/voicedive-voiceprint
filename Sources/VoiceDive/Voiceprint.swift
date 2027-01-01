import AVFoundation
import Combine
import DiveCore
import FluidAudio
import Foundation

/// A local speaker template. Only the embedding is stored; enrollment audio is never written to disk.
struct VoiceprintProfile: Codable, Sendable {
    let model: String
    let embedding: [Float]
    let createdAt: Date
    let activeSeconds: Double

    static let modelName = "campplus-v2"
    static let dimension = 192

    var isValid: Bool {
        model == Self.modelName && embedding.count == Self.dimension && embedding.allSatisfy(\.isFinite)
    }
}

struct VoiceprintConfiguration: Sendable {
    let embedding: [Float]
    let threshold: Float
}

enum VoiceprintStore {
    static var file: URL {
        URL.applicationSupportDirectory.appending(path: "VoiceDive/voiceprint.json")
    }

    static func load() -> VoiceprintProfile? {
        guard let data = try? Data(contentsOf: file),
              let profile = try? JSONDecoder().decode(VoiceprintProfile.self, from: data),
              profile.isValid else { return nil }
        return profile
    }

    static func save(_ profile: VoiceprintProfile) throws {
        let url = file
        try FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
        let data = try JSONEncoder().encode(profile)
        try data.write(to: url, options: .atomic)
        try FileManager.default.setAttributes([.posixPermissions: 0o600], ofItemAtPath: url.path)
    }

    static func remove() {
        try? FileManager.default.removeItem(at: file)
    }
}

enum VoiceprintError: LocalizedError {
    case noMicrophone
    case noSpeech
    case badEmbedding

    var errorDescription: String? {
        switch self {
        case .noMicrophone: return L("没有麦克风权限，无法录入声纹", "Microphone access is needed to enroll your voice")
        case .noSpeech: return L("有效说话不到 2 秒，请自然地多说几句再试", "Less than two seconds of speech was found. Please try again and speak naturally")
        case .badEmbedding: return L("声纹模板不可用，请重新录入", "The voice template could not be used. Please enroll again")
        }
    }
}

/// FluidAudio's CAM++ model is shared by enrollment and live utterance verification.
actor VoiceprintEngine {
    static let shared = VoiceprintEngine()
    private var embedder: CampPlusEmbedder?
    /// CAM++'s feature extractor needs at least 32 frames (~0.36 s at 16 kHz).
    private static let minEmbedSamples = Int(16_000 * 0.36)
    /// Short commands ("停", "好", "发吧") can have ~0.16–0.35 s of voiced core.
    private static let minShortSpeechSamples = Int(16_000 * 0.16)

    func prepare() async throws {
        guard embedder == nil else { return }
        embedder = try await CampPlusEmbedder.load()
    }

    private func embedding(_ samples: [Float]) async throws -> [Float] {
        try await prepare()
        guard let embedder else { throw VoiceprintError.badEmbedding }
        let raw = try await embedder.embed(audio: samples)
        guard raw.count == VoiceprintProfile.dimension, raw.allSatisfy(\.isFinite) else { throw VoiceprintError.badEmbedding }
        return Self.normalized(raw)
    }

    /// `samples` are 16 kHz mono Float32. Quiet gaps are removed before making the template.
    func enroll(samples: [Float]) async throws -> (embedding: [Float], activeSeconds: Double) {
        let voiced = Self.voiced(samples, minimumGate: 0.00045)
        guard voiced.count >= 16_000 * 2 else { throw VoiceprintError.noSpeech }
        let embedding = try await embedding(voiced)
        return (embedding, Double(voiced.count) / 16_000)
    }

    /// Returns how similar an utterance (or block) is to the enrolled speaker.
    /// Short commands with at least 0.16 s of active speech use a padded speech window so they are not dropped as quiet.
    func similarity(samples: [Float], profile: [Float]) async throws -> Float? {
        let span = Self.voicedSpan(samples, minimumGate: 0.0008, hangoverFrames: 3)
        guard span.activeCount >= Self.minShortSpeechSamples else { return nil }
        let candidate: [Float]
        if span.voiced.count >= Self.minEmbedSamples {
            candidate = span.voiced
        } else {
            // Preserve acoustic context around a crisp short command ("停", "好", "下滑") so CAM++ has enough frames.
            let need = Int(16_000 * 0.42)
            let mid = (span.firstSample + span.lastSample) / 2
            let lo = max(0, min(samples.count - need, mid - need / 2))
            let hi = min(samples.count, lo + max(need, span.lastSample - span.firstSample))
            guard hi - lo >= Self.minEmbedSamples else { return nil }
            candidate = Array(samples[lo..<hi])
        }
        let current = try await embedding(candidate)
        return Self.cosine(current, profile)
    }

    static func normalized(_ vector: [Float]) -> [Float] {
        let norm = sqrt(vector.reduce(Float.zero) { $0 + $1 * $1 })
        return norm > 1e-8 ? vector.map { $0 / norm } : vector
    }

    static func cosine(_ a: [Float], _ b: [Float]) -> Float {
        guard a.count == b.count, !a.isEmpty else { return 0 }
        return zip(a, b).reduce(Float.zero) { $0 + $1.0 * $1.1 }
    }

    /// Keep 20 ms frames above both a minimum level and the recording's own noise floor,
    /// with optional hangover dilation so soft consonant onsets and endings stay intact.
    nonisolated static func voiced(_ samples: [Float], minimumGate: Float = 0.0012, hangoverFrames: Int = 3) -> [Float] {
        voicedSpan(samples, minimumGate: minimumGate, hangoverFrames: hangoverFrames).voiced
    }

    private struct VoicedSpan {
        let voiced: [Float]
        let activeCount: Int
        let firstSample: Int
        let lastSample: Int
    }

    private nonisolated static func voicedSpan(_ samples: [Float], minimumGate: Float, hangoverFrames: Int) -> VoicedSpan {
        let frame = 320
        guard samples.count >= frame else { return VoicedSpan(voiced: [], activeCount: 0, firstSample: 0, lastSample: 0) }
        var energies: [Float] = []
        energies.reserveCapacity(samples.count / frame)
        var offset = 0
        while offset + frame <= samples.count {
            var sum: Float = 0
            for i in offset..<(offset + frame) { sum += samples[i] * samples[i] }
            energies.append(sqrt(sum / Float(frame)))
            offset += frame
        }
        guard let peak = energies.max(), peak >= minimumGate else {
            return VoicedSpan(voiced: [], activeCount: 0, firstSample: 0, lastSample: 0)
        }
        let sorted = energies.sorted()
        let noise = sorted[min(sorted.count - 1, sorted.count / 10)]
        guard peak >= noise * 1.6 else {
            return VoicedSpan(voiced: [], activeCount: 0, firstSample: 0, lastSample: 0)
        }
        let gate = min(peak * 0.5, max(minimumGate, peak * 0.055, noise * 2.3))
        var active = energies.map { $0 >= gate }
        let rawActiveCount = active.filter { $0 }.count * frame
        guard rawActiveCount > 0 else {
            return VoicedSpan(voiced: [], activeCount: 0, firstSample: 0, lastSample: 0)
        }
        if hangoverFrames > 0 {
            var dilated = active
            for i in active.indices where active[i] {
                let lo = max(0, i - hangoverFrames)
                let hi = min(active.count - 1, i + hangoverFrames)
                for j in lo...hi { dilated[j] = true }
            }
            active = dilated
        }
        var out: [Float] = []
        out.reserveCapacity(samples.count / 2)
        var first = samples.count, last = 0
        for (index, keep) in active.enumerated() where keep {
            let start = index * frame
            let end = start + frame
            first = min(first, start)
            last = max(last, end)
            out.append(contentsOf: samples[start..<end])
        }
        return VoicedSpan(voiced: out, activeCount: rawActiveCount, firstSample: first, lastSample: last)
    }
}

/// Parallel 16 kHz ring buffer + utterance-level speaker verifier used by `Ear`.
/// Audio streams straight into the speech recogniser with zero added latency; verification runs
/// once per committed utterance over its exact time span, reusing a single audio converter.
final class VoiceGate: @unchecked Sendable {
    enum Verdict: Sendable, Equatable {
        case allow(score: Float?)
        case reject(score: Float)
    }

    private let lock = NSLock()
    private let sampleRate = 16_000.0
    private let capacity: Int
    private var ring: [Float]
    private var writePos = 0
    private var totalWritten = 0
    private var lastTimestamp = 0.0
    private var lastMatchedAt = -Double.infinity
    private var inputRate = 0.0
    private var converter: AVAudioConverter?
    private let targetFormat = AVAudioFormat(commonFormat: .pcmFormatFloat32, sampleRate: 16_000, channels: 1, interleaved: false)!

    init(seconds: Int = 12) {
        capacity = 16_000 * max(4, seconds)
        ring = [Float](repeating: 0, count: capacity)
    }

    /// Appends a live mono Float32 buffer to the ring buffer without blocking on ML inference.
    func append(_ buffer: AVAudioPCMBuffer, at timestamp: Double = CACurrentMediaTime()) {
        let rate = buffer.format.sampleRate
        guard rate > 0, buffer.frameLength > 0, let src = buffer.floatChannelData?[0] else { return }
        let count = Int(buffer.frameLength)
        lock.withLock {
            if abs(rate - sampleRate) < 1 {
                writeLocked(UnsafeBufferPointer(start: src, count: count), at: timestamp)
                return
            }
            if converter == nil || abs(inputRate - rate) >= 1 {
                inputRate = rate
                if let inFormat = AVAudioFormat(commonFormat: .pcmFormatFloat32, sampleRate: rate, channels: 1, interleaved: false) {
                    converter = AVAudioConverter(from: inFormat, to: targetFormat)
                } else {
                    converter = nil
                }
            }
            guard let converter else { return }
            let outCap = AVAudioFrameCount((Double(count) * sampleRate / rate).rounded(.up)) + 32
            guard let out = AVAudioPCMBuffer(pcmFormat: targetFormat, frameCapacity: outCap) else { return }
            var supplied = false
            var error: NSError?
            converter.convert(to: out, error: &error) { _, status in
                if supplied { status.pointee = .noDataNow; return nil }
                supplied = true
                status.pointee = .haveData
                return buffer
            }
            guard error == nil, out.frameLength > 0, let dst = out.floatChannelData?[0] else { return }
            writeLocked(UnsafeBufferPointer(start: dst, count: Int(out.frameLength)), at: timestamp)
        }
    }

    private func writeLocked(_ samples: UnsafeBufferPointer<Float>, at timestamp: Double) {
        let n = samples.count
        guard n > 0 else { return }
        if n >= capacity {
            let start = n - capacity
            for i in 0..<capacity { ring[i] = samples[start + i] }
            writePos = 0
        } else {
            let first = min(n, capacity - writePos)
            for i in 0..<first { ring[writePos + i] = samples[i] }
            let rest = n - first
            if rest > 0 {
                for i in 0..<rest { ring[i] = samples[first + i] }
            }
            writePos = (writePos + n) % capacity
        }
        totalWritten += n
        lastTimestamp = timestamp
    }

    /// Extracts audio covering `[start, end]` with modest pre/post padding for clean boundary capture.
    func slice(from start: Double, to end: Double) -> [Float] {
        lock.withLock {
            let available = min(totalWritten, capacity)
            guard available > 0, lastTimestamp > 0 else { return [] }
            let paddedEnd = min(lastTimestamp, end + 0.08)
            let spanStart = start > 0 ? start - 0.20 : paddedEnd - 1.2
            let endAge = max(0, lastTimestamp - paddedEnd)
            let startAge = max(endAge + 0.45, lastTimestamp - spanStart)
            let endOffset = min(available, Int((endAge * sampleRate).rounded()))
            let startOffset = min(available, Int((startAge * sampleRate).rounded()))
            let count = startOffset - endOffset
            guard count > 0 else { return [] }
            var out = [Float](repeating: 0, count: count)
            var idx = (writePos - startOffset + capacity) % capacity
            let first = min(count, capacity - idx)
            for i in 0..<first { out[i] = ring[idx + i] }
            let rest = count - first
            if rest > 0 {
                idx = 0
                for i in 0..<rest { out[first + i] = ring[idx + i] }
            }
            return out
        }
    }

    func reset() {
        lock.withLock {
            writePos = 0
            totalWritten = 0
            lastTimestamp = 0
            lastMatchedAt = -Double.infinity
            converter = nil
            inputRate = 0
        }
    }

    /// Verifies a single committed utterance against the enrolled template.
    /// Applies a short speaker-continuity hangover so rapid follow-ups never drop out.
    func verify(from start: Double, to end: Double, configuration: VoiceprintConfiguration, allowShortFallback: Bool = false) async -> Verdict {
        let samples = slice(from: start, to: end)
        guard !samples.isEmpty else { return allowShortFallback ? .allow(score: nil) : .reject(score: 0) }
        let now = CACurrentMediaTime()
        let recentOwner = lock.withLock { now - lastMatchedAt < 6.0 }
        let effectiveThreshold = recentOwner ? max(0.30, configuration.threshold - 0.04) : configuration.threshold
        do {
            if let score = try await VoiceprintEngine.shared.similarity(samples: samples, profile: configuration.embedding) {
                let keep = score >= effectiveThreshold
                if keep { lock.withLock { lastMatchedAt = now } }
                Log.note(String(format: "voiceprint utterance %@, similarity %.2f, threshold %.2f (%.2fs audio)", keep ? "match" : "reject", score, effectiveThreshold, Double(samples.count) / sampleRate))
                return keep ? .allow(score: score) : .reject(score: score)
            }
            if allowShortFallback || recentOwner {
                Log.note("voiceprint utterance short, allowed via continuity/fallback")
                return .allow(score: nil)
            }
            Log.note("voiceprint utterance quiet/too short, rejected")
            return .reject(score: 0)
        } catch {
            Log.note("voiceprint unavailable, passing utterance through: \(error.localizedDescription)")
            return .allow(score: nil)
        }
    }

    static func resample(_ samples: [Float], from: Double, to: Double) -> [Float] {
        guard !samples.isEmpty, from != to,
              let inputFormat = AVAudioFormat(commonFormat: .pcmFormatFloat32, sampleRate: from, channels: 1, interleaved: false),
              let outputFormat = AVAudioFormat(commonFormat: .pcmFormatFloat32, sampleRate: to, channels: 1, interleaved: false),
              let converter = AVAudioConverter(from: inputFormat, to: outputFormat),
              let input = AVAudioPCMBuffer(pcmFormat: inputFormat, frameCapacity: AVAudioFrameCount(samples.count))
        else { return samples }
        input.frameLength = AVAudioFrameCount(samples.count)
        samples.withUnsafeBufferPointer { source in
            input.floatChannelData![0].update(from: source.baseAddress!, count: samples.count)
        }
        let capacity = AVAudioFrameCount((Double(samples.count) * to / from).rounded(.up)) + 32
        guard let output = AVAudioPCMBuffer(pcmFormat: outputFormat, frameCapacity: capacity) else { return samples }
        var supplied = false
        var error: NSError?
        converter.convert(to: output, error: &error) { _, status in
            if supplied { status.pointee = .endOfStream; return nil }
            supplied = true
            status.pointee = .haveData
            return input
        }
        guard error == nil, let pcm = output.floatChannelData?[0] else { return samples }
        return Array(UnsafeBufferPointer(start: pcm, count: Int(output.frameLength)))
    }
}

/// Captures enrollment and test speech as 16 kHz mono Float32 using the same voice-processing chain as `Ear`.
/// The samples live only in memory until embedded.
final class VoiceprintRecorder: @unchecked Sendable {
    private let engine = AVAudioEngine()
    private let lock = NSLock()
    private var samples: [Float] = []
    private var _level: Float = 0
    private var converter: AVAudioConverter?
    private var target: AVAudioFormat?
    private(set) var running = false

    /// Live smoothed microphone level (0...1) for the recording waveform.
    var level: Float { lock.withLock { running ? _level : 0 } }

    func start() throws {
        guard !running else { return }
        let input = engine.inputNode
        do {
            // Match `Ear.start()` so enrollment and live verification share the same AEC/AGC spectral profile.
            try input.setVoiceProcessingEnabled(true)
            input.voiceProcessingOtherAudioDuckingConfiguration = .init(enableAdvancedDucking: false, duckingLevel: .min)
        } catch {
            Log.note("voiceprint recorder: voice processing unavailable")
        }
        let native = input.outputFormat(forBus: 0)
        guard native.sampleRate > 0,
              let mono = AVAudioFormat(commonFormat: .pcmFormatFloat32, sampleRate: native.sampleRate, channels: 1, interleaved: false),
              let target = AVAudioFormat(commonFormat: .pcmFormatFloat32, sampleRate: 16_000, channels: 1, interleaved: false),
              let converter = AVAudioConverter(from: mono, to: target)
        else { throw VoiceprintError.noMicrophone }
        self.target = target
        self.converter = converter
        lock.withLock {
            samples.removeAll(keepingCapacity: true)
            _level = 0
        }
        input.installTap(onBus: 0, bufferSize: AVAudioFrameCount(native.sampleRate * 0.02), format: native) { [weak self] buffer, _ in
            guard let self, let src = buffer.floatChannelData,
                  let monoBuf = AVAudioPCMBuffer(pcmFormat: mono, frameCapacity: buffer.frameLength),
                  let target = self.target, let converter = self.converter else { return }
            monoBuf.frameLength = buffer.frameLength
            memcpy(monoBuf.floatChannelData![0], src[0], Int(buffer.frameLength) * MemoryLayout<Float>.size)

            let n = Int(monoBuf.frameLength), p = monoBuf.floatChannelData![0]
            var e: Float = 0
            for i in 0..<n { e += p[i] * p[i] }
            let rms = sqrt(e / Float(max(1, n)))
            let now01 = min(1, max(0, (20 * log10(max(rms, 1e-6)) + 52) / 34))

            let capacity = AVAudioFrameCount(Double(monoBuf.frameLength) * target.sampleRate / monoBuf.format.sampleRate) + 32
            guard let converted = AVAudioPCMBuffer(pcmFormat: target, frameCapacity: capacity) else { return }
            var supplied = false
            var error: NSError?
            converter.convert(to: converted, error: &error) { _, status in
                if supplied { status.pointee = .noDataNow; return nil }
                supplied = true
                status.pointee = .haveData
                return monoBuf
            }
            guard error == nil, let channel = converted.floatChannelData?[0] else { return }
            let chunk = Array(UnsafeBufferPointer(start: channel, count: Int(converted.frameLength)))
            self.lock.withLock {
                self._level += (now01 - self._level) * (now01 > self._level ? 0.6 : 0.2)
                self.samples.append(contentsOf: chunk)
            }
        }
        engine.prepare()
        try engine.start()
        running = true
    }

    func stop() -> [Float] {
        guard running else { return [] }
        engine.inputNode.removeTap(onBus: 0)
        engine.stop()
        running = false
        converter = nil
        target = nil
        return lock.withLock {
            _level = 0
            defer { samples.removeAll(keepingCapacity: false) }
            return samples
        }
    }

    func cancel() { _ = stop() }
}

@MainActor
final class Voiceprint: ObservableObject {
    static let shared = Voiceprint()
    enum Phase: Equatable {
        case idle, preparing, recording, processing, done, failed(String)
    }
    enum SelfTest: Equatable {
        case idle, recording(Double), checking, result(score: Float, passed: Bool), failed(String)
    }

    @Published private(set) var profile: VoiceprintProfile?
    @Published private(set) var phase: Phase = .idle
    @Published private(set) var progress = 0.0
    @Published private(set) var secondsLeft = 15
    @Published private(set) var enabled = false
    @Published private(set) var threshold = 0.55
    @Published private(set) var selfTest: SelfTest = .idle

    private static let seconds = 15.0
    private static let testSeconds = 3.2
    private var recorder: VoiceprintRecorder?
    private var task: Task<Void, Never>?
    private var testTask: Task<Void, Never>?
    private var timer: Timer?
    private var testTimer: Timer?

    /// Thread-safe snapshot so `Ear` and `Agent` apply toggle and threshold changes immediately mid-session.
    private let configLock = NSLock()
    private nonisolated(unsafe) var _liveConfig: VoiceprintConfiguration?

    nonisolated var liveConfiguration: VoiceprintConfiguration? {
        configLock.withLock { _liveConfig }
    }

    /// Live mic loudness (0...1) while enrolling or running the self-test.
    var inputLevel: Float { recorder?.level ?? 0 }

    private init() {
        profile = VoiceprintStore.load()
        enabled = profile != nil && UserDefaults.standard.bool(forKey: "voiceprintEnabled")
        if UserDefaults.standard.object(forKey: "voiceprintThreshold") != nil {
            threshold = min(0.8, max(0.3, UserDefaults.standard.double(forKey: "voiceprintThreshold")))
        }
        syncLiveConfig()
    }

    private func syncLiveConfig() {
        let next: VoiceprintConfiguration? = (enabled && profile?.isValid == true)
            ? profile.map { VoiceprintConfiguration(embedding: $0.embedding, threshold: Float(threshold)) }
            : nil
        configLock.withLock { _liveConfig = next }
    }

    var configuration: VoiceprintConfiguration? { liveConfiguration }

    func prepareIfNeeded() {
        guard profile != nil else { return }
        Task {
            do {
                try await VoiceprintEngine.shared.prepare()
                Log.note("voiceprint model ready")
            } catch {
                Log.note("voiceprint model failed: \(error.localizedDescription)")
            }
        }
    }

    func setEnabled(_ on: Bool) {
        guard on ? profile != nil : true else { return }
        enabled = on
        UserDefaults.standard.set(on, forKey: "voiceprintEnabled")
        syncLiveConfig()
        if on {
            Task {
                do {
                    try await VoiceprintEngine.shared.prepare()
                } catch {
                    enabled = false
                    UserDefaults.standard.set(false, forKey: "voiceprintEnabled")
                    syncLiveConfig()
                    phase = .failed(error.localizedDescription)
                }
            }
        }
    }

    func setThreshold(_ value: Double) {
        threshold = min(0.8, max(0.3, value))
        UserDefaults.standard.set(threshold, forKey: "voiceprintThreshold")
        syncLiveConfig()
        if case .result(let score, _) = selfTest {
            selfTest = .result(score: score, passed: score >= Float(threshold))
        }
    }

    func resetPhase() {
        if phase == .done || isFailed { phase = .idle }
        if case .failed = selfTest { selfTest = .idle }
    }

    private var isFailed: Bool {
        if case .failed = phase { return true }
        return false
    }

    func startEnrollment() {
        guard phase != .preparing, phase != .recording, phase != .processing else { return }
        cancelSelfTest()
        task?.cancel()
        phase = .preparing
        progress = 0
        secondsLeft = Int(Self.seconds)
        task = Task { [weak self] in
            guard let self else { return }
            do {
                try await ensureMicrophonePermission()
                try Task.checkCancellation()
                try await VoiceprintEngine.shared.prepare()
                try Task.checkCancellation()
                let recorder = VoiceprintRecorder()
                try recorder.start()
                self.recorder = recorder
                phase = .recording
                let started = Date()
                timer?.invalidate()
                let timer = Timer(timeInterval: 0.05, repeats: true) { [weak self] _ in
                    Task { @MainActor in
                        guard let self, self.phase == .recording else { return }
                        let elapsed = Date().timeIntervalSince(started)
                        self.progress = min(1, elapsed / Self.seconds)
                        self.secondsLeft = max(0, Int(ceil(Self.seconds - elapsed)))
                    }
                }
                RunLoop.main.add(timer, forMode: .common)
                self.timer = timer
                try await Task.sleep(for: .seconds(Self.seconds))
                try Task.checkCancellation()
                await finishEnrollment()
            } catch is CancellationError {
                discardRecording()
            } catch {
                fail(error)
            }
        }
    }

    /// Runs a quick 3-second local verification test so the user can see their real match score and calibrate threshold.
    func startSelfTest() {
        guard let profile, profile.isValid, phase == .idle else { return }
        if case .recording = selfTest { return }
        if case .checking = selfTest { return }
        testTask?.cancel()
        selfTest = .recording(0)
        testTask = Task { [weak self] in
            guard let self else { return }
            do {
                try await ensureMicrophonePermission()
                try Task.checkCancellation()
                try await VoiceprintEngine.shared.prepare()
                try Task.checkCancellation()
                let recorder = VoiceprintRecorder()
                try recorder.start()
                self.recorder = recorder
                let started = Date()
                testTimer?.invalidate()
                let t = Timer(timeInterval: 0.05, repeats: true) { [weak self] _ in
                    Task { @MainActor in
                        guard let self, case .recording = self.selfTest else { return }
                        let elapsed = Date().timeIntervalSince(started)
                        self.selfTest = .recording(min(1, elapsed / Self.testSeconds))
                    }
                }
                RunLoop.main.add(t, forMode: .common)
                self.testTimer = t
                try await Task.sleep(for: .seconds(Self.testSeconds))
                try Task.checkCancellation()
                testTimer?.invalidate(); testTimer = nil
                let samples = recorder.stop()
                self.recorder = nil
                selfTest = .checking
                if let score = try await VoiceprintEngine.shared.similarity(samples: samples, profile: profile.embedding) {
                    selfTest = .result(score: score, passed: score >= Float(threshold))
                    Log.note(String(format: "voiceprint self-test similarity %.2f vs %.2f", score, threshold))
                } else {
                    selfTest = .failed(L("没有听到清晰语音，请对着麦克风说一句再试", "No clear speech detected. Speak a sentence and try again"))
                }
            } catch is CancellationError {
                cancelSelfTest()
            } catch {
                testTimer?.invalidate(); testTimer = nil
                recorder?.cancel(); recorder = nil
                selfTest = .failed(error.localizedDescription)
            }
        }
    }

    func cancelSelfTest() {
        testTask?.cancel(); testTask = nil
        testTimer?.invalidate(); testTimer = nil
        if case .recording = selfTest {
            recorder?.cancel(); recorder = nil
        }
        selfTest = .idle
    }

    private func ensureMicrophonePermission() async throws {
        switch AVCaptureDevice.authorizationStatus(for: .audio) {
        case .authorized: return
        case .notDetermined:
            let allowed = await AVCaptureDevice.requestAccess(for: .audio)
            guard allowed else { throw VoiceprintError.noMicrophone }
        default: throw VoiceprintError.noMicrophone
        }
    }

    private func finishEnrollment() async {
        timer?.invalidate(); timer = nil
        let samples = recorder?.stop() ?? []
        recorder = nil
        phase = .processing
        progress = 1
        guard samples.count >= 16_000 * 5 else {
            fail(VoiceprintError.noSpeech)
            return
        }
        do {
            let result = try await VoiceprintEngine.shared.enroll(samples: samples)
            let profile = VoiceprintProfile(model: VoiceprintProfile.modelName, embedding: result.embedding, createdAt: Date(), activeSeconds: result.activeSeconds)
            guard profile.isValid else { throw VoiceprintError.badEmbedding }
            try VoiceprintStore.save(profile)
            self.profile = profile
            enabled = true
            UserDefaults.standard.set(true, forKey: "voiceprintEnabled")
            syncLiveConfig()
            selfTest = .idle
            phase = .done
            Log.note(String(format: "voiceprint enrolled, %.1f active seconds", result.activeSeconds))
        } catch {
            fail(error)
        }
    }

    func cancelEnrollment() {
        task?.cancel(); task = nil
        timer?.invalidate(); timer = nil
        cancelSelfTest()
        recorder?.cancel(); recorder = nil
        progress = 0
        phase = .idle
    }

    func removeProfile() {
        cancelEnrollment()
        VoiceprintStore.remove()
        profile = nil
        enabled = false
        UserDefaults.standard.set(false, forKey: "voiceprintEnabled")
        syncLiveConfig()
        phase = .idle
        selfTest = .idle
        Log.note("voiceprint removed")
    }

    private func discardRecording() {
        timer?.invalidate(); timer = nil
        recorder?.cancel(); recorder = nil
        progress = 0
        phase = .idle
    }

    private func fail(_ error: Error) {
        timer?.invalidate(); timer = nil
        recorder?.cancel(); recorder = nil
        phase = .failed(error.localizedDescription)
        Log.note("voiceprint failed: \(error.localizedDescription)")
    }
}

extension Voiceprint {
    nonisolated static func read16k(_ path: String) throws -> [Float] {
        let file = try AVAudioFile(forReading: URL(fileURLWithPath: path))
        let format = file.processingFormat
        guard file.length > 0, format.channelCount > 0,
              let buffer = AVAudioPCMBuffer(pcmFormat: format, frameCapacity: AVAudioFrameCount(file.length))
        else { throw VoiceprintError.badEmbedding }
        try file.read(into: buffer)
        guard let channels = buffer.floatChannelData else { throw VoiceprintError.badEmbedding }
        var mono = [Float](repeating: 0, count: Int(buffer.frameLength))
        let count = Float(format.channelCount)
        for channel in 0..<Int(format.channelCount) {
            for i in 0..<Int(buffer.frameLength) { mono[i] += channels[channel][i] / count }
        }
        return VoiceGate.resample(mono, from: format.sampleRate, to: 16_000)
    }

    /// `--probe-voiceprint label=file ...`: local model diagnostics without opening the microphone.
    nonisolated static func probe(_ specifications: [String]) async {
        do {
            try await VoiceprintEngine.shared.prepare()
            if let reference = specifications.first, reference.hasPrefix("@") {
                let referenceSamples = try read16k(String(reference.dropFirst()))
                let template = try await VoiceprintEngine.shared.enroll(samples: referenceSamples).embedding
                let blockSeconds = ProcessInfo.processInfo.environment["VOICEPRINT_BLOCK_SECONDS"].flatMap(Double.init) ?? 1.0
                let block = Int(16_000 * blockSeconds)
                for path in specifications.dropFirst() {
                    let samples = try read16k(path)
                    var scores: [String] = []
                    for start in stride(from: 0, to: samples.count, by: block) {
                        let end = min(samples.count, start + block)
                        guard end - start >= 2_000 else { continue }
                        if let score = try await VoiceprintEngine.shared.similarity(samples: Array(samples[start..<end]), profile: template) {
                            scores.append(String(format: "%.2f", score))
                        } else {
                            scores.append("quiet")
                        }
                    }
                    print("\(URL(fileURLWithPath: path).lastPathComponent): \(scores.joined(separator: " "))")
                }
                return
            }
            var rows: [(String, [Float])] = []
            for spec in specifications {
                let parts = spec.split(separator: "=", maxSplits: 1).map(String.init)
                guard parts.count == 2 else { continue }
                let samples = try read16k(parts[1])
                let result = try await VoiceprintEngine.shared.enroll(samples: samples)
                rows.append((parts[0], result.embedding))
                print(String(format: "%@: %d dims, %.2f s voiced", parts[0], result.embedding.count, result.activeSeconds))
            }
            for i in rows.indices {
                for j in rows.indices where j > i {
                    print(String(format: "%@ ↔ %@: cosine %.3f", rows[i].0, rows[j].0, VoiceprintEngine.cosine(rows[i].1, rows[j].1)))
                }
            }
        } catch {
            print("voiceprint probe failed: \(error)")
            exit(1)
        }
    }
}
