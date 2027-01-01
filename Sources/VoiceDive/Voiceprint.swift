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

/// FluidAudio's CAM++ model is shared by enrollment and live verification.
actor VoiceprintEngine {
    static let shared = VoiceprintEngine()
    private var embedder: CampPlusEmbedder?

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

    /// Returns how similar a live block is to the enrolled speaker.
    func similarity(samples: [Float], profile: [Float]) async throws -> Float? {
        let voiced = Self.voiced(samples)
        // CAM++'s feature extractor needs at least 32 frames; anything shorter is treated as silence.
        guard voiced.count >= Int(16_000 * 0.36) else { return nil }
        let current = try await embedding(voiced)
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

    /// Keep 20 ms frames above both a minimum level and the recording's own noise floor.
    nonisolated static func voiced(_ samples: [Float], minimumGate: Float = 0.0012) -> [Float] {
        let frame = 320
        guard samples.count >= frame else { return [] }
        var energies: [Float] = []
        energies.reserveCapacity(samples.count / frame)
        var offset = 0
        while offset + frame <= samples.count {
            var sum: Float = 0
            for i in offset..<(offset + frame) { sum += samples[i] * samples[i] }
            energies.append(sqrt(sum / Float(frame)))
            offset += frame
        }
        guard let peak = energies.max(), peak >= minimumGate else { return [] }
        let sorted = energies.sorted()
        let noise = sorted[min(sorted.count - 1, sorted.count / 10)]
        guard peak >= noise * 1.8 else { return [] }
        let gate = min(peak * 0.5, max(minimumGate, peak * 0.06, noise * 2.5))
        var out: [Float] = []
        out.reserveCapacity(samples.count / 2)
        for (index, energy) in energies.enumerated() where energy >= gate {
            let start = index * frame
            out.append(contentsOf: samples[start..<(start + frame)])
        }
        return out
    }
}

/// Optional microphone gate used by `Ear`. Every block is classified locally. A rejected block is
/// replaced by the same amount of digital silence so endpoint timing in the recogniser stays intact.
final class VoiceGate: @unchecked Sendable {
    private let continuation: AsyncStream<AVAudioPCMBuffer>.Continuation
    private let worker: Task<Void, Never>

    init(configuration: VoiceprintConfiguration, output: @escaping @Sendable (AVAudioPCMBuffer) -> Void) {
        let (stream, continuation) = AsyncStream<AVAudioPCMBuffer>.makeStream()
        self.continuation = continuation
        worker = Task.detached(priority: .userInitiated) {
            await Self.run(stream, configuration: configuration, output: output)
        }
    }

    func submit(_ buffer: AVAudioPCMBuffer) { continuation.yield(buffer) }

    func finish() {
        continuation.finish()
        worker.cancel()
    }

    deinit {
        continuation.finish()
        worker.cancel()
    }

    private static func run(
        _ stream: AsyncStream<AVAudioPCMBuffer>, configuration: VoiceprintConfiguration,
        output: @escaping @Sendable (AVAudioPCMBuffer) -> Void
    ) async {
        var pending: [AVAudioPCMBuffer] = []
        var pendingSamples = 0
        var blockIndex = 0
        var lastState = ""
        Log.note("voiceprint gate ready")
        for await buffer in stream {
            if Task.isCancelled { return }
            let sampleRate = buffer.format.sampleRate
            guard sampleRate > 0 else { continue }
            pending.append(buffer)
            pendingSamples += Int(buffer.frameLength)
            let target = Int(sampleRate)
            guard pendingSamples >= target else { continue }
            let block = pending
            pending = []
            pendingSamples = 0
            blockIndex += 1

            let samples = collect(block, sampleRate: sampleRate)
            var keep = true
            var state = "fail-open"
            var similarity: Float = 0
            do {
                if let score = try await VoiceprintEngine.shared.similarity(samples: samples, profile: configuration.embedding) {
                    similarity = score
                    keep = score >= configuration.threshold
                    state = keep ? "match" : "other"
                } else {
                    keep = false
                    state = "quiet"
                }
            } catch {
                Log.note("voiceprint unavailable, passing audio through: \(error.localizedDescription)")
            }
            if Task.isCancelled { return }
            if state != lastState || blockIndex % 8 == 0 {
                Log.note(String(format: "voiceprint %@, similarity %.2f, threshold %.2f", state, similarity, configuration.threshold))
                lastState = state
            }
            if keep {
                for buffer in block { output(buffer) }
            } else {
                for buffer in block {
                    if let channels = buffer.floatChannelData {
                        for channel in 0..<Int(buffer.format.channelCount) {
                            memset(channels[channel], 0, Int(buffer.frameLength) * MemoryLayout<Float>.size)
                        }
                    }
                    output(buffer)
                }
            }
        }
    }

    private static func collect(_ block: [AVAudioPCMBuffer], sampleRate: Double) -> [Float] {
        let total = block.reduce(0) { $0 + Int($1.frameLength) }
        var joined = [Float]()
        joined.reserveCapacity(total)
        for buffer in block {
            guard let channel = buffer.floatChannelData?[0] else { continue }
            joined.append(contentsOf: UnsafeBufferPointer(start: channel, count: Int(buffer.frameLength)))
        }
        guard sampleRate != 16_000 else { return joined }
        return resample(joined, from: sampleRate, to: 16_000)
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

/// Captures enrollment speech as 16 kHz mono Float32. The samples live only in memory until embedded.
final class VoiceprintRecorder {
    private let engine = AVAudioEngine()
    private let lock = NSLock()
    private var samples: [Float] = []
    private var converter: AVAudioConverter?
    private var target: AVAudioFormat?
    private(set) var running = false

    func start() throws {
        guard !running else { return }
        let input = engine.inputNode
        let native = input.outputFormat(forBus: 0)
        guard native.sampleRate > 0,
              let target = AVAudioFormat(commonFormat: .pcmFormatFloat32, sampleRate: 16_000, channels: 1, interleaved: false),
              let converter = AVAudioConverter(from: native, to: target)
        else { throw VoiceprintError.noMicrophone }
        self.target = target
        self.converter = converter
        lock.withLock { samples.removeAll(keepingCapacity: true) }
        input.installTap(onBus: 0, bufferSize: 2048, format: native) { [weak self] buffer, _ in
            guard let self, let target = self.target, let converter = self.converter else { return }
            let capacity = AVAudioFrameCount(Double(buffer.frameLength) * target.sampleRate / buffer.format.sampleRate) + 32
            guard let converted = AVAudioPCMBuffer(pcmFormat: target, frameCapacity: capacity) else { return }
            var supplied = false
            var error: NSError?
            converter.convert(to: converted, error: &error) { _, status in
                if supplied { status.pointee = .noDataNow; return nil }
                supplied = true
                status.pointee = .haveData
                return buffer
            }
            guard error == nil, let channel = converted.floatChannelData?[0] else { return }
            let chunk = Array(UnsafeBufferPointer(start: channel, count: Int(converted.frameLength)))
            self.lock.withLock { self.samples.append(contentsOf: chunk) }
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

    @Published private(set) var profile: VoiceprintProfile?
    @Published private(set) var phase: Phase = .idle
    @Published private(set) var progress = 0.0
    @Published private(set) var secondsLeft = 15
    @Published private(set) var enabled = false
    @Published private(set) var threshold = 0.55

    private static let seconds = 15.0
    private var recorder: VoiceprintRecorder?
    private var task: Task<Void, Never>?
    private var timer: Timer?

    private init() {
        profile = VoiceprintStore.load()
        enabled = profile != nil && UserDefaults.standard.bool(forKey: "voiceprintEnabled")
        if UserDefaults.standard.object(forKey: "voiceprintThreshold") != nil {
            threshold = min(0.8, max(0.3, UserDefaults.standard.double(forKey: "voiceprintThreshold")))
        }
    }

    var configuration: VoiceprintConfiguration? {
        guard enabled, let profile, profile.isValid else { return nil }
        return VoiceprintConfiguration(embedding: profile.embedding, threshold: Float(threshold))
    }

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
        if on {
            Task {
                do {
                    try await VoiceprintEngine.shared.prepare()
                } catch {
                    enabled = false
                    UserDefaults.standard.set(false, forKey: "voiceprintEnabled")
                    phase = .failed(error.localizedDescription)
                }
            }
        }
    }

    func setThreshold(_ value: Double) {
        threshold = min(0.8, max(0.3, value))
        UserDefaults.standard.set(threshold, forKey: "voiceprintThreshold")
    }

    func resetPhase() {
        if phase == .done || isFailed { phase = .idle }
    }

    private var isFailed: Bool {
        if case .failed = phase { return true }
        return false
    }

    func startEnrollment() {
        guard phase != .preparing, phase != .recording, phase != .processing else { return }
        task?.cancel()
        phase = .preparing
        progress = 0
        secondsLeft = Int(Self.seconds)
        task = Task { [weak self] in
            guard let self else { return }
            do {
                switch AVCaptureDevice.authorizationStatus(for: .audio) {
                case .authorized: break
                case .notDetermined:
                    let allowed = await AVCaptureDevice.requestAccess(for: .audio)
                    guard allowed else { throw VoiceprintError.noMicrophone }
                default: throw VoiceprintError.noMicrophone
                }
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
            phase = .done
            Log.note(String(format: "voiceprint enrolled, %.1f active seconds", result.activeSeconds))
        } catch {
            fail(error)
        }
    }

    func cancelEnrollment() {
        task?.cancel(); task = nil
        timer?.invalidate(); timer = nil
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
        phase = .idle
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
