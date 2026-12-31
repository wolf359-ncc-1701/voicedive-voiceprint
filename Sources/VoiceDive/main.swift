import AppKit
import DiveCore

let args = CommandLine.arguments
Lang.current = UserDefaults.standard.string(forKey: "lang").flatMap(Lang.init) ?? Lang.system()   // "-lang en" in front of other arguments chooses it for one run
if args.contains(where: { ["--gallery", "--probe-panel", "--probe-link", "--probe-keys", "--fresh"].contains($0) }) { Keychain.given = "" }
#if DEBUG || FILM
if args.contains("--rehearse") || args.contains("--probe-do") || Film.folder != nil { Keychain.given = readLine() ?? "" }
#endif
if args.contains("--set-key") {
    print(Keychain.write(readLine() ?? "") ? "saved" : "failed")
} else if let i = args.firstIndex(of: "--probe-asr"), args.count > i + 1 {
    Task { do { try await Ear.probe(args[i + 1], expecting: Array(args[(i + 2)...])) } catch { print("failed: \(error)") }; exit(0) }
    RunLoop.main.run()
} else if let i = args.firstIndex(of: "--probe-voiceprint"), args.count > i + 1 {
    Task { await Voiceprint.probe(Array(args[(i + 1)...])); exit(0) }
    RunLoop.main.run()
} else if args.contains("--probe-spots") {   // geometry only: where a scroll would go in each open app
    MainActor.assumeIsolated {
        let app = NSApplication.shared; app.setActivationPolicy(.prohibited); let eyes = Eyes()
        Task {
            try? await eyes.start(); try? await Task.sleep(for: .seconds(1))
            for a in NSWorkspace.shared.runningApplications where a.activationPolicy == .regular && !Gate.hiddenBundles.contains(a.bundleIdentifier ?? "") {
                guard let w = Eyes.windows(front: a.processIdentifier).first, w.pid == a.processIdentifier else { continue }
                let t = CACurrentMediaTime(), s = Eyes.scrollSpots(in: w, keep: nil)
                print("\(a.localizedName ?? "?")  window \(w.frame.integral)  " + s.map { "(\(Int($0.at.x)),\(Int($0.at.y)) h\(Int($0.area.height)))" }.joined(separator: " ") + "  \(Int((CACurrentMediaTime() - t) * 1000)) ms")
            }
            print("front: \(eyes.state.app), \(eyes.state.windows.first.map { Eyes.scrollSpots(in: $0, keep: nil).count } ?? 0) spots"); exit(0)
        }
        app.run()
    }
} else if let i = args.firstIndex(of: "--gallery"), args.count > i + 1 {
    MainActor.assumeIsolated {
        let app = NSApplication.shared; app.setActivationPolicy(.prohibited)
        Task { await Gallery.run(args[i + 1], only: args.count > i + 2 ? args[i + 2] : nil); exit(0) }
        app.run()
    }
} else if args.contains("--probe-panel") || args.contains("--probe-link") || args.contains("--probe-keys") {
    MainActor.assumeIsolated {
        let app = NSApplication.shared; app.setActivationPolicy(.prohibited)
        Task { let ok = args.contains("--probe-panel") ? await Probe.panel() : args.contains("--probe-keys") ? await Probe.keys() : await Probe.link(); exit(ok ? 0 : 1) }
        app.run()
    }
} else if args.contains("--probe-open") {
    MainActor.assumeIsolated {
        let app = NSApplication.shared; app.setActivationPolicy(.prohibited); let a = Agent()
        Task { exit(await a.probeOpen() ? 0 : 1) }
        app.run()
    }
} else {
    #if DEBUG || FILM   // these act on what they are told, so they are no part of the app that people get
    if let i = args.firstIndex(of: "--rehearse") {
        MainActor.assumeIsolated {
            let app = NSApplication.shared; app.setActivationPolicy(.prohibited); let a = Agent()
            Task { await a.rehearse(Array(args[(i + 1)...])); exit(0) }
            app.run()
        }
    } else if let i = args.firstIndex(of: "--probe-do") {
        MainActor.assumeIsolated {
            let app = NSApplication.shared; app.setActivationPolicy(.prohibited); let a = Agent()
            Task { await a.probe(Array(args[(i + 1)...]), onlyApp: ProcessInfo.processInfo.environment["VOICEDIVE_PROBE_APP"] ?? "DiveFixture"); exit(0) }
            app.run()
        }
    }
    #endif
    MainActor.assumeIsolated {
        let app = NSApplication.shared, d = App()
        app.setActivationPolicy(.accessory); app.delegate = d
        withExtendedLifetime(d) { app.run() }
    }
}
