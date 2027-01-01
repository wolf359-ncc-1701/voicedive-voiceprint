import AppKit
import ScreenCaptureKit
import Vision
import DiveCore

/// One display's live frames. Works out which part changed; all state is touched on the shared queue.
final class Feed: NSObject, SCStreamOutput, SCStreamDelegate, @unchecked Sendable {
    let frame: CGRect
    fileprivate(set) var last: CVPixelBuffer?
    /// Share of the tile rows inside `area` with a change since the last mark. Scrolling touches most rows even on a sparse page; a hover or a caret touches one or two.
    fileprivate func share(_ area: CGRect) -> Double {
        let tw = frame.width / CGFloat(Self.cols), th = frame.height / CGFloat(Self.rows)
        let inside = (0..<(Self.cols * Self.rows)).filter { area.contains(CGPoint(x: frame.minX + (CGFloat($0 % Self.cols) + 0.5) * tw, y: frame.minY + (CGFloat($0 / Self.cols) + 0.5) * th)) }
        let rows = Set(inside.map { $0 / Self.cols })
        return rows.isEmpty ? 0 : Double(Set(inside.filter(touched.contains).map { $0 / Self.cols }).count) / Double(rows.count)
    }
    fileprivate var dirty = CGRect.null
    fileprivate var touched: Set<Int> = []   // tiles that changed since the last mark
    private var prints: [UInt64] = []
    private var stream: SCStream?
    private let changed: (Feed) -> Void
    private static let cols = 32, rows = 20

    init(frame: CGRect, changed: @escaping (Feed) -> Void) { self.frame = frame; self.changed = changed }

    func start(_ d: SCDisplay, hiding: [SCRunningApplication], on q: DispatchQueue) async throws {
        let c = SCStreamConfiguration()
        let scale = CGFloat(CGDisplayCopyDisplayMode(d.displayID)?.pixelWidth ?? d.width) / CGFloat(max(1, d.width))
        let rawW = frame.width * scale, rawH = frame.height * scale
        let cap = min(1, 2560 / max(1, max(rawW, rawH)))
        c.width = max(1, Int((rawW * cap).rounded())); c.height = max(1, Int((rawH * cap).rounded()))
        c.pixelFormat = kCVPixelFormatType_32BGRA; c.showsCursor = false
        c.minimumFrameInterval = CMTime(value: 1, timescale: 10); c.queueDepth = 4
        let s = SCStream(filter: SCContentFilter(display: d, excludingApplications: hiding, exceptingWindows: []), configuration: c, delegate: self)
        try s.addStreamOutput(self, type: .screen, sampleHandlerQueue: q)
        try await s.startCapture(); stream = s
    }
    func stop() { let s = stream; stream = nil; Task { try? await s?.stopCapture() } }
    func stream(_ s: SCStream, didStopWithError e: Error) { Log.note("screen stream stopped: \((e as NSError).code)") }

    func stream(_ s: SCStream, didOutputSampleBuffer b: CMSampleBuffer, of t: SCStreamOutputType) {
        guard t == .screen, let px = b.imageBuffer else { return }
        let w = CVPixelBufferGetWidth(px), h = CVPixelBufferGetHeight(px), cols = Self.cols, rows = Self.rows
        CVPixelBufferLockBaseAddress(px, .readOnly)
        let base = CVPixelBufferGetBaseAddress(px)!, stride = CVPixelBufferGetBytesPerRow(px)
        var now = [UInt64](repeating: 1469598103934665603, count: cols * rows)
        for y in Swift.stride(from: 0, to: h, by: 8) {
            let row = base.advanced(by: y * stride).assumingMemoryBound(to: UInt32.self), r = y * rows / h * cols
            for x in Swift.stride(from: 0, to: w, by: 8) { let i = r + x * cols / w; now[i] = (now[i] ^ UInt64(row[x] & 0x00F8F8F8)) &* 1099511628211 }
        }
        CVPixelBufferUnlockBaseAddress(px, .readOnly)
        last = px
        var box = CGRect.null
        let tw = frame.width / CGFloat(cols), th = frame.height / CGFloat(rows)
        for i in now.indices where prints.isEmpty || prints[i] != now[i] {
            touched.insert(i)
            box = box.union(CGRect(x: frame.minX + CGFloat(i % cols) * tw, y: frame.minY + CGFloat(i / cols) * th, width: tw, height: th))
        }
        prints = now
        guard !box.isNull else { return }
        dirty = dirty.union(box); changed(self)
    }
}

/// Keeps a live, local picture of every display: windows, controls and text. Nothing leaves this Mac from here.
final class Eyes: @unchecked Sendable {
    private let q = DispatchQueue(label: "eyes", qos: .userInitiated)
    private let work = DispatchQueue(label: "eyes.read", qos: .userInitiated)
    private let ciContext = CIContext(options: [.cacheIntermediates: false])
    private let lock = NSLock()
    private var _state = ScreenState()
    private var feeds: [Feed] = []
    private var active: Feed?
    private var firstChange = 0.0
    private var pending: DispatchWorkItem?
    private var text: [ScreenItem] = []
    private var textWindow = ""
    private var reading = false, again = false
    private var primed: Set<pid_t> = []
    private var observers: [(NotificationCenter, NSObjectProtocol)] = []

    var state: ScreenState { lock.withLock { _state } }

    func start() async throws {
        guard observers.isEmpty else { return }
        let ws = NSWorkspace.shared.notificationCenter
        observers.append((ws, ws.addObserver(forName: NSWorkspace.didActivateApplicationNotification, object: nil, queue: nil) { [weak self] _ in self?.refresh(after: 0.05) }))
        observers.append((.default, NotificationCenter.default.addObserver(forName: NSApplication.didChangeScreenParametersNotification, object: nil, queue: nil) { [weak self] _ in Task { try? await self?.watchDisplays() } }))
        refresh(after: 0)
        try await watchDisplays()
    }

    private func watchDisplays() async throws {
        let content = try await SCShareableContent.excludingDesktopWindows(false, onScreenWindowsOnly: true)
        let hidden = content.applications.filter { $0.processID == getpid() || Gate.hiddenBundles.contains($0.bundleIdentifier) }
        let old = q.sync { let o = feeds; feeds = []; active = nil; return o }
        old.forEach { $0.stop() }
        var fresh: [Feed] = []
        for d in content.displays {
            let f = Feed(frame: CGDisplayBounds(d.displayID)) { [weak self] f in guard let self else { return }; if self.active == nil || self.active === f { self.schedule(0.1) } }
            try await f.start(d, hiding: hidden, on: q); fresh.append(f)
        }
        q.sync { feeds = fresh }
        Log.note("watching \(fresh.count) display(s)"); refresh(after: 0.2)
    }

    var watching: Bool { !observers.isEmpty || q.sync { !feeds.isEmpty } }

    func stop() {
        for (c, o) in observers { c.removeObserver(o) }; observers = []
        q.async { self.pending?.cancel(); self.pending = nil; self.feeds.forEach { $0.stop(); $0.last = nil }; self.feeds = []; self.active = nil }
    }

    /// Replaces the live screen with a made-up one, for rehearsals.
    func pretend(_ s: ScreenState) { lock.withLock { var s = s; s.version = _state.version + 1; _state = s } }
    /// Starts watching for movement; `moved` then tells how much of an area, from top to bottom, has changed since.
    func mark() { q.sync { feeds.forEach { $0.touched = [] } } }
    func moved(_ area: CGRect) -> Double { q.sync { feeds.map { $0.share(area) }.max() ?? 0 } }
    func refresh(after d: Double) { q.async { self.schedule(d) } }
    /// Waits for quiet, but never longer than half a second while something keeps moving.
    private func schedule(_ delay: Double) {
        let now = CACurrentMediaTime()
        if pending == nil { firstChange = now }
        pending?.cancel()
        let w = DispatchWorkItem { [weak self] in self?.settle() }
        pending = w
        q.asyncAfter(deadline: .now() + min(delay, max(0, firstChange + 0.5 - now)), execute: w)
    }
    private func settle() {
        pending = nil
        if reading { again = true; return }
        reading = true
        work.async {
            self.read()
            self.q.async { self.reading = false; if self.again { self.again = false; self.schedule(0) } }
        }
    }
    /// The display showing most of the window, its latest frame, and what changed there since the last call.
    private func look(at win: CGRect) -> (px: CVPixelBuffer?, display: CGRect, changed: CGRect) {
        q.sync {
            func share(_ f: Feed) -> CGFloat { let i = f.frame.intersection(win); return i.isNull ? 0 : i.width * i.height }
            guard let f = feeds.max(by: { share($0) < share($1) }) else { return (nil, .null, .null) }
            active = f; let d = f.dirty; f.dirty = .null
            return (f.last, f.frame, d)
        }
    }

    // MARK: reading

    private func read() {
        let t0 = CACurrentMediaTime()
        guard let app = NSWorkspace.shared.frontmostApplication, app.processIdentifier != getpid() else { return }
        var s = ScreenState()
        s.app = Self.name(app.localizedName ?? "", app.processIdentifier); s.bundleID = app.bundleIdentifier ?? ""
        s.windows = Self.windows(front: app.processIdentifier)
        s.windowTitle = s.windows.first?.title ?? ""
        if !Gate.hiddenBundles.contains(s.bundleID) {
            s.items = controls(app.processIdentifier)
            let labelled = s.items.lazy.filter { $0.kind != "文字" }.count
            if let front = s.windows.first?.frame {
                let (px, display, changed) = look(at: front)
                let win = front.intersection(display)
                if labelled < 25, let px, !win.isEmpty {
                    let id = "\(app.processIdentifier)|\(s.windowTitle)|\(win)"
                    var area = changed.isNull ? .null : changed.insetBy(dx: -12, dy: -12).intersection(win)
                    if id != textWindow || area.width * area.height > 0.5 * win.width * win.height { area = win; text = []; textWindow = id }
                    if !area.isEmpty { text.removeAll { $0.frame.intersects(area) }; text += Self.recognise(px, area, display) }
                    let known = s.items
                    s.items += text.filter { t in !known.contains { $0.frame.contains(t.center) && ($0.name.contains(t.name) || t.name.contains($0.name)) && $0.frame.height < 80 } }
                }
            }
        }
        s.updated = Date()
        lock.withLock { s.version = _state.version + 1; _state = s }
        Log.note("eyes \(Int((CACurrentMediaTime() - t0) * 1000)) ms, \(s.items.count) items, \(s.items.filter { $0.source == .text }.count) from text")
    }

    /// Just which window is in front and where, cheap enough to ask for many times a second.
    static func frontFrame() -> (id: CGWindowID, frame: CGRect)? {
        guard let pid = NSWorkspace.shared.frontmostApplication?.processIdentifier, pid != getpid() else { return nil }
        for d in CGWindowListCopyWindowInfo([.optionOnScreenOnly, .excludeDesktopElements], kCGNullWindowID) as? [[CFString: Any]] ?? [] where d[kCGWindowOwnerPID] as? Int32 == pid && d[kCGWindowLayer] as? Int == 0 {
            if let n = d[kCGWindowNumber] as? CGWindowID, let b = d[kCGWindowBounds], let r = CGRect(dictionaryRepresentation: b as! CFDictionary), r.width > 80, r.height > 60 { return (n, r) }
        }
        return nil
    }

    /// Probe runs look at the front window only, so nothing else on screen is read or sent.
    static let scopeFront = CommandLine.arguments.contains("--probe-do")
    static func windows(front: pid_t) -> [WindowInfo] {
        let l = CGWindowListCopyWindowInfo([.optionOnScreenOnly, .excludeDesktopElements], kCGNullWindowID) as? [[CFString: Any]] ?? []
        let all = l.compactMap { d -> WindowInfo? in
            guard d[kCGWindowLayer] as? Int == 0, let pid = d[kCGWindowOwnerPID] as? Int32, pid != getpid(), let b = d[kCGWindowBounds], let r = CGRect(dictionaryRepresentation: b as! CFDictionary), r.width > 80, r.height > 60 else { return nil }
            // Password managers and system prompts: not even the window title is kept.
            let hidden = Gate.hiddenBundles.contains(NSRunningApplication(processIdentifier: pid)?.bundleIdentifier ?? "")
            return WindowInfo(app: name(d[kCGWindowOwnerName] as? String ?? "", pid), title: hidden ? "" : d[kCGWindowName] as? String ?? "", pid: pid, frame: r)
        }
        guard let i = all.firstIndex(where: { $0.pid == front }) else { return all }
        if scopeFront { return [all[i]] }
        return [all[i]] + all.enumerated().filter { $0.offset != i }.map(\.element)
    }

    private static let roles: [String: String] = [
        "AXButton": "按钮", "AXLink": "链接", "AXTextField": "输入框", "AXTextArea": "输入框", "AXSearchField": "搜索框", "AXComboBox": "输入框", "AXCheckBox": "开关", "AXSwitch": "开关", "AXRadioButton": "选项", "AXPopUpButton": "下拉菜单",
        "AXMenuButton": "菜单按钮", "AXMenuItem": "菜单项", "AXMenuBarItem": "菜单", "AXTabButton": "标签", "AXTab": "标签", "AXDisclosureTriangle": "展开箭头", "AXSlider": "滑块", "AXStaticText": "文字", "AXImage": "图片", "AXHeading": "文字",
    ]
    private static let attrs = [kAXRoleAttribute, kAXTitleAttribute, kAXDescriptionAttribute, kAXValueAttribute, kAXPositionAttribute, kAXSizeAttribute, kAXChildrenAttribute, "AXPlaceholderValue", kAXSubroleAttribute, kAXHelpAttribute, kAXEnabledAttribute] as CFArray

    private func controls(_ pid: pid_t) -> [ScreenItem] {
        let app = AXUIElementCreateApplication(pid); AXUIElementSetMessagingTimeout(app, 0.2)
        if primed.insert(pid).inserted { AXUIElementSetAttributeValue(app, "AXManualAccessibility" as CFString, kCFBooleanTrue) }   // makes Electron apps expose their controls
        var v: CFTypeRef?
        guard AXUIElementCopyAttributeValue(app, kAXFocusedWindowAttribute as CFString, &v) == .success || AXUIElementCopyAttributeValue(app, kAXMainWindowAttribute as CFString, &v) == .success, let win = v else { return [] }
        let end = CACurrentMediaTime() + 0.3
        var queue: [(AXUIElement, String)] = [(win as! AXUIElement, "")], head = 0, out: [ScreenItem] = [], bounds = CGRect.infinite
        while head < queue.count, head < 4000, CACurrentMediaTime() < end {
            let (e, parent) = queue[head]; head += 1
            var vals: CFArray?
            guard AXUIElementCopyMultipleAttributeValues(e, Self.attrs, [], &vals) == .success, let a = vals as? [Any], a.count == 11 else { continue }
            let role = a[0] as? String ?? ""
            var r = CGRect.zero
            if CFGetTypeID(a[4] as CFTypeRef) == AXValueGetTypeID() { AXValueGetValue(a[4] as! AXValue, .cgPoint, &r.origin) }
            if CFGetTypeID(a[5] as CFTypeRef) == AXValueGetTypeID() { AXValueGetValue(a[5] as! AXValue, .cgSize, &r.size) }
            if role == "AXWindow", bounds.isInfinite { bounds = r }
            if r.width > 0, r.height > 0, !r.intersects(bounds) { continue }
            func s(_ i: Int) -> String { ((a[i] as? String) ?? "").trimmingCharacters(in: .whitespacesAndNewlines) }
            let kind = Self.roles[role], secure = s(8) == "AXSecureTextField"
            var name = [s(1), s(2), s(9)].first { !$0.isEmpty } ?? ""
            if let kind {
                if name.isEmpty { name = s(7) }
                if name.isEmpty, !secure { name = s(3) }
                if kind == "开关", let n = a[3] as? NSNumber { name += ScreenItem.state(n.intValue != 0) }
                if name.isEmpty, kind.hasSuffix("框") { name = secure ? L("密码", "password") : L("未命名", "unnamed") }
                let enabled = (a[10] as? NSNumber)?.boolValue ?? true
                if !name.isEmpty, enabled, r.width >= 4, r.height >= 4, bounds.contains(CGPoint(x: r.midX, y: r.midY)), !(kind == "文字" && name == parent) {
                    out.append(ScreenItem(kind: kind, name: String(name.replacingOccurrences(of: "\n", with: " ").prefix(80)), frame: r, secure: secure))
                }
            }
            if let kids = a[6] as? [AXUIElement] { for k in kids { queue.append((k, name)) } }
        }
        return out
    }

    /// Where to put the pointer so that a scroll moves the content the user is looking at, best place first, with the area that should move.
    /// `keep` is the pointer position when the user put it there; it wins if it is over the front window.
    static func scrollSpots(in w: WindowInfo, keep: CGPoint?) -> [(at: CGPoint, area: CGRect)] {
        let l = CGWindowListCopyWindowInfo([.optionOnScreenOnly, .excludeDesktopElements], kCGNullWindowID) as? [[CFString: Any]] ?? []
        // Our own panel floats above everything, so the pointer must not land on it. The glow lets everything through.
        let covers = l.filter { $0[kCGWindowOwnerPID] as? Int32 == getpid() && $0[kCGWindowLayer] as? Int != Glow.level.rawValue }.compactMap { d in d[kCGWindowBounds].flatMap { CGRect(dictionaryRepresentation: $0 as! CFDictionary) } }
        let win = w.frame
        var areas: [CGRect] = []
        let ax = AXUIElementCreateApplication(w.pid); AXUIElementSetMessagingTimeout(ax, 0.2)
        var v: CFTypeRef?
        if AXUIElementCopyAttributeValue(ax, kAXFocusedWindowAttribute as CFString, &v) == .success, let w = v {
            let end = CACurrentMediaTime() + 0.12
            var queue = [w as! AXUIElement], head = 0
            while head < queue.count, head < 1500, CACurrentMediaTime() < end {
                let e = queue[head]; head += 1
                var vals: CFArray?
                guard AXUIElementCopyMultipleAttributeValues(e, [kAXRoleAttribute, kAXPositionAttribute, kAXSizeAttribute, kAXChildrenAttribute] as CFArray, [], &vals) == .success, let a = vals as? [Any], a.count == 4 else { continue }
                let role = a[0] as? String ?? ""; var r = CGRect.zero
                if CFGetTypeID(a[1] as CFTypeRef) == AXValueGetTypeID() { AXValueGetValue(a[1] as! AXValue, .cgPoint, &r.origin) }
                if CFGetTypeID(a[2] as CFTypeRef) == AXValueGetTypeID() { AXValueGetValue(a[2] as! AXValue, .cgSize, &r.size) }
                if ["AXScrollArea", "AXWebArea"].contains(role) { let s = r.intersection(win); if !s.isNull, s.width > 60, s.height > 60 { areas.append(s) } }
                if role != "AXWebArea", let kids = a[3] as? [AXUIElement] { queue += kids }
            }
        }
        areas.sort { $0.width * $0.height > $1.width * $1.height }
        var out: [(at: CGPoint, area: CGRect)] = []
        func add(_ p: CGPoint, _ h: CGRect) { if win.contains(p), !covers.contains(where: { $0.contains(p) }), !out.contains(where: { hypot($0.at.x - p.x, $0.at.y - p.y) < 20 }) { out.append((p, h)) } }
        if let keep { add(keep, areas.last { $0.contains(keep) } ?? win) }
        for a in areas.prefix(3) { for x in [0.5, 0.25] { let n = out.count; add(CGPoint(x: a.minX + a.width * x, y: a.midY), a); if out.count > n { break } } }
        add(CGPoint(x: win.minX + win.width * 0.6, y: win.midY), win)
        add(CGPoint(x: win.minX + win.width * 0.3, y: win.midY), win)
        return Array(out.prefix(4))
    }

    static func recognise(_ px: CVPixelBuffer, _ area: CGRect, _ display: CGRect) -> [ScreenItem] {
        let r = VNRecognizeTextRequest(); r.recognitionLevel = .accurate; r.recognitionLanguages = Lang.current == .zh ? ["zh-Hans", "en-US"] : ["en-US", "zh-Hans"]; r.usesLanguageCorrection = false
        let roi = CGRect(x: (area.minX - display.minX) / display.width, y: 1 - (area.maxY - display.minY) / display.height, width: area.width / display.width, height: area.height / display.height).intersection(CGRect(x: 0, y: 0, width: 1, height: 1))
        guard !roi.isEmpty else { return [] }
        r.regionOfInterest = roi
        try? VNImageRequestHandler(cvPixelBuffer: px).perform([r])
        return (r.results ?? []).compactMap { o in
            guard let t = o.topCandidates(1).first, t.confidence > 0.3 else { return nil }
            let b = o.boundingBox
            return ScreenItem(kind: "文字", name: String(t.string.prefix(80)), frame: CGRect(x: area.minX + b.minX * area.width, y: area.minY + (1 - b.maxY) * area.height, width: b.width * area.width, height: b.height * area.height), source: .text)
        }
    }

    /// The front window as a small JPEG, for questions that need the actual picture.
    func picture(maxSide: CGFloat = 1280) -> (jpeg: Data, area: CGRect)? {
        guard !Gate.hiddenBundles.contains(state.bundleID), let win = state.windows.first?.frame else { return nil }
        let now = q.sync { () -> (CVPixelBuffer?, CGRect) in (active?.last, active?.frame ?? .null) }
        guard let px = now.0 else { return nil }
        let display = now.1, area = win.intersection(display)
        guard !area.isEmpty else { return nil }
        let k = CGFloat(CVPixelBufferGetWidth(px)) / display.width, H = CGFloat(CVPixelBufferGetHeight(px))
        let crop = CGRect(x: (area.minX - display.minX) * k, y: H - (area.maxY - display.minY) * k, width: area.width * k, height: area.height * k)
        let s = min(1, maxSide / max(crop.width, crop.height))
        let img = CIImage(cvPixelBuffer: px).cropped(to: crop).transformed(by: .init(translationX: -crop.minX, y: -crop.minY)).transformed(by: .init(scaleX: s, y: s))
        guard let d = ciContext.jpegRepresentation(of: img, colorSpace: CGColorSpace(name: CGColorSpace.sRGB)!, options: [kCGImageDestinationLossyCompressionQuality as CIImageRepresentationOption: 0.7]) else { return nil }
        return (d, area)
    }
    /// A file open in a code editor, or a browser's address bar, takes text too, but it is no place for a message.
    static func isCode(_ name: String) -> Bool { let n = name.lowercased(); return ["editor", "编辑器", "address", "地址", "网址"].contains { n.contains($0) } }
    /// An app's name for the reader: someone using the app in English on a Mac set to Chinese gets TextEdit, not 文本编辑.
    static func name(_ s: String, _ pid: pid_t) -> String {
        Lang.current == .en && s.isEastAsian ? NSRunningApplication(processIdentifier: pid)?.bundleURL?.deletingPathExtension().lastPathComponent ?? s : s
    }
    /// The text in the box that has the cursor, or nil when the cursor is in no box for messages.
    static func focusedText() -> String? {
        var v: CFTypeRef?, r: CFTypeRef?, t: CFTypeRef?
        let sys = AXUIElementCreateSystemWide(); AXUIElementSetMessagingTimeout(sys, 0.3)
        guard AXUIElementCopyAttributeValue(sys, kAXFocusedUIElementAttribute as CFString, &v) == .success, let v, CFGetTypeID(v) == AXUIElementGetTypeID() else { return nil }
        let e = v as! AXUIElement; AXUIElementCopyAttributeValue(e, kAXRoleAttribute as CFString, &r)
        guard ["AXTextArea", "AXTextField"].contains(r as? String ?? "") else { return nil }
        for a in [kAXTitleAttribute, kAXDescriptionAttribute] { var n: CFTypeRef?; AXUIElementCopyAttributeValue(e, a as CFString, &n); if let n = n as? String, isCode(n) { return nil } }
        AXUIElementCopyAttributeValue(e, kAXValueAttribute as CFString, &t); return t as? String ?? ""
    }
    /// How much of the text at the cursor is selected, and whether it is a box of several lines; nil when the app does not tell.
    static func selection() -> (chosen: Int, total: Int, area: Bool)? {
        var v: CFTypeRef?, r: CFTypeRef?, c: CFTypeRef?, t: CFTypeRef?, range = CFRange()
        let sys = AXUIElementCreateSystemWide(); AXUIElementSetMessagingTimeout(sys, 0.3)
        guard AXUIElementCopyAttributeValue(sys, kAXFocusedUIElementAttribute as CFString, &v) == .success, let v, CFGetTypeID(v) == AXUIElementGetTypeID() else { return nil }
        let e = v as! AXUIElement; AXUIElementCopyAttributeValue(e, kAXRoleAttribute as CFString, &r)
        guard AXUIElementCopyAttributeValue(e, kAXSelectedTextRangeAttribute as CFString, &c) == .success, let c, CFGetTypeID(c) == AXValueGetTypeID(), AXValueGetValue(c as! AXValue, .cfRange, &range) else { return nil }
        AXUIElementCopyAttributeValue(e, kAXNumberOfCharactersAttribute as CFString, &t)
        return (range.length, t as? Int ?? range.length, r as? String == "AXTextArea")
    }
    enum Cursor { case line, area, none, unknown }   // in a box of one line, of several, not in a text box, or the app does not tell
    static func cursor() -> Cursor {
        var v: CFTypeRef?, r: CFTypeRef?, t: CFTypeRef?
        let sys = AXUIElementCreateSystemWide(); AXUIElementSetMessagingTimeout(sys, 0.3)
        guard AXUIElementCopyAttributeValue(sys, kAXFocusedUIElementAttribute as CFString, &v) == .success, let v, CFGetTypeID(v) == AXUIElementGetTypeID() else { return .unknown }
        let e = v as! AXUIElement; AXUIElementCopyAttributeValue(e, kAXRoleAttribute as CFString, &r)
        switch r as? String ?? "" {
        case "AXTextArea": return .area
        case "AXTextField", "AXComboBox", "AXSearchField": return .line
        case "AXWebArea", "AXButton", "AXLink", "AXCheckBox", "AXRadioButton", "AXPopUpButton", "AXImage", "AXTabGroup":
            var ok: DarwinBoolean = false   // some pages are one big text box
            if AXUIElementIsAttributeSettable(e, kAXValueAttribute as CFString, &ok) == .success, ok.boolValue, AXUIElementCopyAttributeValue(e, kAXSelectedTextRangeAttribute as CFString, &t) == .success, r as? String != "AXWebArea" { return .area }
            return .none
        default: return .unknown   // a search box may name the highlighted result instead of itself
        }
    }
    /// Where the thing with the cursor is on the screen; nil when the app does not tell.
    static func focusedFrame() -> CGRect? {
        var v: CFTypeRef?, p: CFTypeRef?, s: CFTypeRef?, at = CGPoint.zero, size = CGSize.zero
        let sys = AXUIElementCreateSystemWide(); AXUIElementSetMessagingTimeout(sys, 0.3)
        guard AXUIElementCopyAttributeValue(sys, kAXFocusedUIElementAttribute as CFString, &v) == .success, let v, CFGetTypeID(v) == AXUIElementGetTypeID() else { return nil }
        let e = v as! AXUIElement
        guard AXUIElementCopyAttributeValue(e, kAXPositionAttribute as CFString, &p) == .success, AXUIElementCopyAttributeValue(e, kAXSizeAttribute as CFString, &s) == .success, let p, let s,
              AXValueGetValue(p as! AXValue, .cgPoint, &at), AXValueGetValue(s as! AXValue, .cgSize, &size), size.width > 0, size.height > 0 else { return nil }
        return CGRect(origin: at, size: size)
    }
    static func focusIsSecure() -> Bool {
        var v: CFTypeRef?, s: CFTypeRef?
        guard AXUIElementCopyAttributeValue(AXUIElementCreateSystemWide(), kAXFocusedUIElementAttribute as CFString, &v) == .success, let e = v else { return false }
        return AXUIElementCopyAttributeValue(e as! AXUIElement, kAXSubroleAttribute as CFString, &s) == .success && s as? String == "AXSecureTextField"
    }
}
