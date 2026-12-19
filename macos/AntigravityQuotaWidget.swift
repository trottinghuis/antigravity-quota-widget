import Cocoa

// MARK: - Models

struct BucketData {
    let fraction: Double
    let resetTime: String
}

struct QuotaSnapshot {
    let buckets: [String: BucketData]
    let groupDescriptions: [String: String]
}

struct WidgetState: Codable {
    var x: Double?
    var y: Double?
    var width: Double?
    var height: Double?
    var intervalSeconds: Int?
    var topmost: Bool?
}

// MARK: - Helpers

extension NSColor {
    convenience init(hex: String) {
        let cleaned = hex.trimmingCharacters(in: CharacterSet.alphanumerics.inverted)
        var intVal: UInt64 = 0
        Scanner(string: cleaned).scanHexInt64(&intVal)
        let r = CGFloat((intVal >> 16) & 0xFF) / 255.0
        let g = CGFloat((intVal >> 8) & 0xFF) / 255.0
        let b = CGFloat(intVal & 0xFF) / 255.0
        self.init(srgbRed: r, green: g, blue: b, alpha: 1.0)
    }
}

enum QuotaLogic {
    static let appVersion = "1.1.1"
    static let intervals: [Int] = [0, 300, 900, 1800] // Manual, 5m, 15m, 30m
    static let defaultIntervalIndex = 3               // 30m

    static func startupIntervalIndex(savedIntervalSeconds: Int?) -> Int {
        if let saved = savedIntervalSeconds, saved == 0 {
            return 0 // Preserve Manual only
        }
        return defaultIntervalIndex
    }

    static func formatIntervalLabel(_ seconds: Int) -> String {
        if seconds <= 0 { return "Manual" }
        return seconds < 60 ? "\(seconds)s" : "\(seconds / 60)m"
    }

    static func formatCountdown(_ seconds: Int) -> String {
        if seconds <= 0 { return "Manual" }
        if seconds >= 60 {
            return String(format: "Refreshes in %dm %02ds", seconds / 60, seconds % 60)
        }
        return "Refreshes in \(seconds)s"
    }

    static func barHexColor(pct: Double) -> String {
        if pct >= 50.0 { return "#22C55E" }
        if pct >= 20.0 { return "#F59E0B" }
        return "#EF4444"
    }

    static func parseISO8601(_ str: String) -> Date? {
        let f1 = ISO8601DateFormatter()
        f1.formatOptions = [.withInternetDateTime, .withFractionalSeconds]
        if let d = f1.date(from: str) { return d }

        let f2 = ISO8601DateFormatter()
        f2.formatOptions = [.withInternetDateTime]
        return f2.date(from: str)
    }

    static func formatResetText(_ resetTimeStr: String, now: Date = Date()) -> String {
        let trimmed = resetTimeStr.trimmingCharacters(in: .whitespacesAndNewlines)
        if trimmed.isEmpty { return "Quota available" }
        guard let date = parseISO8601(trimmed) else { return "Quota available" }

        let year = Calendar.current.component(.year, from: date)
        if year <= 1971 { return "Quota available" }

        let diff = date.timeIntervalSince(now)
        if diff <= 0 { return "Refreshing soon..." }

        let totalMinutes = Int(diff / 60.0)
        if diff >= 86400.0 {
            let days = Int(diff / 86400.0)
            let hours = Int((diff.truncatingRemainder(dividingBy: 86400.0)) / 3600.0)
            let df = DateFormatter()
            df.dateFormat = "EEE dd MMM HH:mm"
            return "Resets \(df.string(from: date)) (\(days)d \(hours)h)"
        } else {
            let hours = totalMinutes / 60
            let mins = totalMinutes % 60
            let df = DateFormatter()
            df.dateFormat = "HH:mm"
            if hours > 0 {
                return "Resets \(df.string(from: date)) (in \(hours)h \(mins)m)"
            }
            return "Resets \(df.string(from: date)) (in \(mins)m)"
        }
    }

    static func formatModelSubtitle(_ description: String, maxChars: Int) -> (subtitle: String, tooltip: String)? {
        var cleaned = description.trimmingCharacters(in: .whitespacesAndNewlines)
        if cleaned.isEmpty { return nil }

        if let colonIdx = cleaned.firstIndex(of: ":"),
           cleaned.distance(from: cleaned.startIndex, to: colonIdx) < 40 {
            cleaned = String(cleaned[cleaned.index(after: colonIdx)...]).trimmingCharacters(in: .whitespacesAndNewlines)
        }
        if cleaned.isEmpty { return nil }

        let tooltip = cleaned
        var names: [String] = []
        var seen: Set<String> = []
        for raw in cleaned.split(separator: ",") {
            var item = raw.trimmingCharacters(in: .whitespacesAndNewlines)
            if item.isEmpty { continue }
            let lower = item.lowercased()
            if lower.hasPrefix("gemini ") {
                item = String(item.dropFirst(7)).trimmingCharacters(in: .whitespacesAndNewlines)
            } else if lower.hasPrefix("claude ") {
                item = String(item.dropFirst(7)).trimmingCharacters(in: .whitespacesAndNewlines)
            }
            if item.isEmpty { continue }
            let key = item.lowercased()
            if !seen.contains(key) {
                seen.insert(key)
                names.append(item)
            }
        }

        if names.isEmpty { return nil }

        var parts: [String] = []
        var current = ""
        for (idx, name) in names.enumerated() {
            let candidate = parts.isEmpty ? name : "\(current) / \(name)"
            let remainingAfter = names.count - (idx + 1)
            let reserve = remainingAfter > 0 ? " +\(remainingAfter)".count : 0
            if !parts.isEmpty && candidate.count + reserve > maxChars {
                break
            }
            parts.append(name)
            current = candidate
        }

        let omitted = names.count - parts.count
        if omitted > 0 {
            current += " +\(omitted)"
        }
        return (current, tooltip)
    }

    static func parseQuotaJSON(_ raw: String) -> Result<QuotaSnapshot, NSError> {
        guard let data = raw.data(using: .utf8),
              let root = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
              let cmd = root["command"] as? [String: Any],
              let cmdData = cmd["data"] as? [String: Any],
              let groups = cmdData["groups"] as? [[String: Any]] else {
            return .failure(NSError(domain: "QuotaWidget", code: 1, userInfo: [NSLocalizedDescriptionKey: "Unexpected JSON"]))
        }

        var parsed: [String: BucketData] = [:]
        var groupDescriptions: [String: String] = [:]
        for g in groups {
            guard let buckets = g["buckets"] as? [[String: Any]] else { continue }
            var groupKey: String? = nil
            for b in buckets {
                guard let id = b["id"] as? String else { continue }
                if groupKey == nil {
                    let low = id.lowercased()
                    if low.hasPrefix("gemini-") { groupKey = "gemini" }
                    else if low.hasPrefix("3p-") { groupKey = "3p" }
                }
                let frac: Double
                if let d = b["remaining_fraction"] as? Double {
                    frac = d
                } else if let n = b["remaining_fraction"] as? NSNumber {
                    frac = n.doubleValue
                } else {
                    frac = 0.0
                }
                let rt = (b["reset_time"] as? String) ?? ""
                parsed[id] = BucketData(fraction: frac, resetTime: rt)
            }
            if let gk = groupKey, let desc = g["description"] as? String,
               !desc.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
                groupDescriptions[gk] = desc
            }
        }
        return .success(QuotaSnapshot(buckets: parsed, groupDescriptions: groupDescriptions))
    }

    static func resolveAgyPath() -> String? {
        let home = FileManager.default.homeDirectoryForCurrentUser.path
        let candidates = [
            "\(home)/Library/Application Support/agy/bin/agy",
            "\(home)/.local/bin/agy",
            "\(home)/.agy/bin/agy",
            "/opt/homebrew/bin/agy",
            "/usr/local/bin/agy",
            "/usr/bin/agy"
        ]
        for path in candidates {
            if FileManager.default.isExecutableFile(atPath: path) {
                return path
            }
        }

        // Check PATH environment directly
        if let pathEnv = ProcessInfo.processInfo.environment["PATH"] {
            for dir in pathEnv.split(separator: ":") {
                let candidate = "\(dir)/agy"
                if FileManager.default.isExecutableFile(atPath: candidate) {
                    return candidate
                }
            }
        }

        // Fallback: ask login zsh (GUI .app bundles don't inherit ~/.zshrc PATH)
        let proc = Process()
        proc.executableURL = URL(fileURLWithPath: "/bin/zsh")
        proc.arguments = ["-lc", "command -v agy"]
        let outPipe = Pipe()
        proc.standardOutput = outPipe
        proc.standardError = FileHandle.nullDevice
        proc.standardInput = FileHandle.nullDevice
        do {
            try proc.run()
            let deadline = Date().addingTimeInterval(3.0)
            while proc.isRunning && Date() < deadline {
                Thread.sleep(forTimeInterval: 0.05)
            }
            if proc.isRunning { proc.terminate() }
            let outData = outPipe.fileHandleForReading.readDataToEndOfFile()
            if let resolved = String(data: outData, encoding: .utf8)?
                .trimmingCharacters(in: .whitespacesAndNewlines),
               !resolved.isEmpty,
               FileManager.default.isExecutableFile(atPath: resolved) {
                return resolved
            }
        } catch {}

        return nil
    }

    static func fetchQuotaSync(agyPath: String?, timeoutSeconds: TimeInterval = 25.0) -> Result<QuotaSnapshot, NSError> {
        guard let exe = agyPath, FileManager.default.isExecutableFile(atPath: exe) else {
            return .failure(NSError(domain: "QuotaWidget", code: 2, userInfo: [NSLocalizedDescriptionKey: "agy CLI not found"]))
        }

        let proc = Process()
        proc.executableURL = URL(fileURLWithPath: exe)
        proc.arguments = ["usage", "--json"]
        let outPipe = Pipe()
        proc.standardOutput = outPipe
        proc.standardError = FileHandle.nullDevice
        proc.standardInput = FileHandle.nullDevice

        var stdoutData = Data()
        let readGroup = DispatchGroup()
        readGroup.enter()
        DispatchQueue.global(qos: .utility).async {
            stdoutData = outPipe.fileHandleForReading.readDataToEndOfFile()
            readGroup.leave()
        }

        do {
            try proc.run()
        } catch {
            return .failure(NSError(domain: "QuotaWidget", code: 3, userInfo: [NSLocalizedDescriptionKey: error.localizedDescription]))
        }

        let deadline = Date().addingTimeInterval(timeoutSeconds)
        while proc.isRunning && Date() < deadline {
            Thread.sleep(forTimeInterval: 0.05)
        }

        if proc.isRunning {
            proc.terminate()
            return .failure(NSError(domain: "QuotaWidget", code: 4, userInfo: [NSLocalizedDescriptionKey: "Timeout fetching quota"]))
        }

        _ = readGroup.wait(timeout: .now() + 2.0)

        guard proc.terminationStatus == 0,
              let stdout = String(data: stdoutData, encoding: .utf8),
              !stdout.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else {
            return .failure(NSError(domain: "QuotaWidget", code: 5, userInfo: [NSLocalizedDescriptionKey: "Error (exit \(proc.terminationStatus))"]))
        }

        return parseQuotaJSON(stdout)
    }

    static func runSelfTest() -> Int32 {
        let sample = """
        {
          "command": {
            "data": {
              "groups": [
                {
                  "description": "Models within this group: Gemini Neon, Gemini Carbon, Gemini Helium, Gemini Hydrogen, Orchestrator (Neon), Orchestrator (Carbon)",
                  "buckets": [
                    { "id": "gemini-5h", "remaining_fraction": 0.915, "reset_time": "2026-12-15T18:00:00Z" },
                    { "id": "gemini-weekly", "remaining_fraction": 0.62, "reset_time": "2026-12-20T01:07:29Z" }
                  ]
                },
                {
                  "description": "Models within this group: Claude Opus 5.5, Claude Sonnet 5.5",
                  "buckets": [
                    { "id": "3p-5h", "remaining_fraction": 1.0, "reset_time": "1970-01-01T00:00:00Z" },
                    { "id": "3p-weekly", "remaining_fraction": 0.993, "reset_time": "2026-12-22T14:41:00Z" }
                  ]
                }
              ]
            }
          }
        }
        """

        switch parseQuotaJSON(sample) {
        case .failure(let err):
            fputs("SELF_TEST_FAIL: \(err.localizedDescription)\n", stderr)
            return 1
        case .success(let snapshot):
            guard snapshot.buckets.count == 4 else {
                fputs("SELF_TEST_FAIL: expected 4 buckets, got \(snapshot.buckets.count)\n", stderr)
                return 2
            }
            guard let gDesc = snapshot.groupDescriptions["gemini"],
                  let gFmt = formatModelSubtitle(gDesc, maxChars: 38),
                  gFmt.subtitle == "Neon / Carbon / Helium / Hydrogen +2",
                  let oDesc = snapshot.groupDescriptions["3p"],
                  let oFmt = formatModelSubtitle(oDesc, maxChars: 30),
                  oFmt.subtitle == "Opus 5.5 / Sonnet 5.5" else {
                fputs("SELF_TEST_FAIL: dynamic subtitle formatting mismatch\n", stderr)
                return 6
            }
            guard startupIntervalIndex(savedIntervalSeconds: nil) == 3,
                  startupIntervalIndex(savedIntervalSeconds: 300) == 3,
                  startupIntervalIndex(savedIntervalSeconds: 900) == 3,
                  startupIntervalIndex(savedIntervalSeconds: 0) == 0 else {
                fputs("SELF_TEST_FAIL: startup interval rule mismatch\n", stderr)
                return 3
            }
            guard formatCountdown(1785) == "Refreshes in 29m 45s",
                  formatCountdown(42) == "Refreshes in 42s",
                  formatCountdown(0) == "Manual" else {
                fputs("SELF_TEST_FAIL: countdown formatting mismatch\n", stderr)
                return 4
            }
            guard formatResetText("1970-01-01T00:00:00Z") == "Quota available" else {
                fputs("SELF_TEST_FAIL: epoch reset text mismatch\n", stderr)
                return 5
            }
            print("SELF_TEST_OK buckets=\(snapshot.buckets.count) groups=\(snapshot.groupDescriptions.count) defaultInterval=30m manualPreserved=YES")
            return 0
        }
    }
}

// MARK: - Custom Views

final class ProgressBarView: NSView {
    var percentage: Double = 0.0 {
        didSet { needsDisplay = true }
    }
    var fillColor: NSColor = NSColor(hex: "#22C55E") {
        didSet { needsDisplay = true }
    }
    private let trackColor = NSColor(hex: "#2A2F3D")

    override func draw(_ dirtyRect: NSRect) {
        super.draw(dirtyRect)
        let radius = bounds.height / 2.0
        trackColor.setFill()
        NSBezierPath(roundedRect: bounds, xRadius: radius, yRadius: radius).fill()

        let clamped = max(0.0, min(100.0, percentage))
        if clamped > 0 {
            let fillWidth = max(bounds.height, bounds.width * CGFloat(clamped / 100.0))
            let fillRect = NSRect(x: 0, y: 0, width: min(bounds.width, fillWidth), height: bounds.height)
            fillColor.setFill()
            NSBezierPath(roundedRect: fillRect, xRadius: radius, yRadius: radius).fill()
        }
    }
}

final class StatusDotView: NSView {
    var dotColor: NSColor = NSColor(hex: "#22C55E") {
        didSet { needsDisplay = true }
    }

    override func draw(_ dirtyRect: NSRect) {
        super.draw(dirtyRect)
        dotColor.setFill()
        NSBezierPath(ovalIn: bounds).fill()
    }
}

final class BucketUI {
    let pctLabel: NSTextField
    let bar: ProgressBarView
    let resetLabel: NSTextField

    init(pctLabel: NSTextField, bar: ProgressBarView, resetLabel: NSTextField) {
        self.pctLabel = pctLabel
        self.bar = bar
        self.resetLabel = resetLabel
    }
}

// MARK: - AppDelegate

final class AppDelegate: NSObject, NSApplicationDelegate, NSWindowDelegate {
    private var window: NSWindow!
    private var statusDot: StatusDotView!
    private var intervalBtn: NSButton!
    private var refreshBtn: NSButton!
    private var pinBtn: NSButton!
    private var updatedLabel: NSTextField!
    private var nextRefreshLabel: NSTextField!
    private var rightStatusLabel: NSTextField!
    private var subtitleLabels: [String: NSTextField] = [:]
    private var controls: [String: BucketUI] = [:]

    private var intervalIndex: Int = QuotaLogic.defaultIntervalIndex
    private var isTopmost: Bool = false
    private var nextRefreshAt: Date = Date().addingTimeInterval(1800)
    private var lastBuckets: [String: BucketData] = [:]
    private var agyPath: String?

    private let fetchLock = NSLock()
    private var isFetching: Bool = false

    private var tickTimer: Timer?
    private var countdownTimer: Timer?

    private var stateFileURL: URL {
        let appSupport = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask).first!
        let dir = appSupport.appendingPathComponent("AntigravityQuotaWidget", isDirectory: true)
        try? FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        return dir.appendingPathComponent("widget-state.json")
    }

    func applicationDidFinishLaunching(_ notification: Notification) {
        agyPath = QuotaLogic.resolveAgyPath()
        setupMainMenu()
        buildWindow()
        restoreState()
        updatePinVisual()
        applyInterval()

        window.makeKeyAndOrderFront(nil)
        NSApp.activate(ignoringOtherApps: true)

        let secs = QuotaLogic.intervals[intervalIndex]
        if secs > 0 {
            nextRefreshAt = Date().addingTimeInterval(TimeInterval(secs))
        }

        tickTimer = Timer.scheduledTimer(withTimeInterval: 1.0, repeats: true) { [weak self] _ in
            self?.handleTick()
        }
        countdownTimer = Timer.scheduledTimer(withTimeInterval: 30.0, repeats: true) { [weak self] _ in
            self?.refreshCountdownsOnly()
        }

        startQuotaFetchAsync()
    }

    func applicationWillTerminate(_ notification: Notification) {
        tickTimer?.invalidate()
        countdownTimer?.invalidate()
        saveState()
    }

    func applicationShouldTerminateAfterLastWindowClosed(_ sender: NSApplication) -> Bool {
        return true
    }

    func windowDidMove(_ notification: Notification) {
        saveState()
    }

    func windowDidResize(_ notification: Notification) {
        saveState()
    }

    // MARK: - Menu

    private func setupMainMenu() {
        let mainMenu = NSMenu()
        let appMenuItem = NSMenuItem()
        mainMenu.addItem(appMenuItem)

        let appMenu = NSMenu()
        appMenu.addItem(withTitle: "Refresh Quota Now", action: #selector(refreshClicked), keyEquivalent: "r")
        appMenu.addItem(withTitle: "Toggle Always on Top", action: #selector(pinClicked), keyEquivalent: "t")
        appMenu.addItem(NSMenuItem.separator())
        appMenu.addItem(withTitle: "Quit Antigravity Quota", action: #selector(NSApplication.terminate(_:)), keyEquivalent: "q")
        appMenuItem.submenu = appMenu

        NSApp.mainMenu = mainMenu
    }

    // MARK: - UI Construction

    private func makeLabel(_ text: String, size: CGFloat, weight: NSFont.Weight = .regular, color: NSColor, align: NSTextAlignment = .left) -> NSTextField {
        let tf = NSTextField(labelWithString: text)
        tf.font = NSFont.systemFont(ofSize: size, weight: weight)
        tf.textColor = color
        tf.alignment = align
        tf.lineBreakMode = .byTruncatingTail
        tf.translatesAutoresizingMaskIntoConstraints = false
        return tf
    }

    private func makeHeaderButton(title: String, toolTip: String, action: Selector) -> NSButton {
        let btn = NSButton(title: title, target: self, action: action)
        btn.isBordered = false
        btn.wantsLayer = true
        btn.layer?.cornerRadius = 4
        btn.layer?.backgroundColor = NSColor(hex: "#222634").cgColor
        btn.contentTintColor = NSColor(hex: "#CBD5E1")
        btn.font = NSFont.systemFont(ofSize: 11, weight: .semibold)
        btn.toolTip = toolTip
        btn.translatesAutoresizingMaskIntoConstraints = false
        return btn
    }

    private func makeCard(groupKey: String, title: String, subtitle: String, id5h: String, idWk: String) -> NSView {
        let card = NSView()
        card.wantsLayer = true
        card.layer?.backgroundColor = NSColor(hex: "#1B1E28").cgColor
        card.layer?.borderColor = NSColor(hex: "#2A2F3D").cgColor
        card.layer?.borderWidth = 1
        card.layer?.cornerRadius = 8
        card.translatesAutoresizingMaskIntoConstraints = false

        let stack = NSStackView()
        stack.orientation = .vertical
        stack.alignment = .leading
        stack.spacing = 4
        stack.translatesAutoresizingMaskIntoConstraints = false
        card.addSubview(stack)

        NSLayoutConstraint.activate([
            stack.topAnchor.constraint(equalTo: card.topAnchor, constant: 10),
            stack.bottomAnchor.constraint(equalTo: card.bottomAnchor, constant: -10),
            stack.leadingAnchor.constraint(equalTo: card.leadingAnchor, constant: 12),
            stack.trailingAnchor.constraint(equalTo: card.trailingAnchor, constant: -12)
        ])

        // Card header
        let headerRow = NSStackView()
        headerRow.orientation = .horizontal
        headerRow.alignment = .lastBaseline
        headerRow.translatesAutoresizingMaskIntoConstraints = false
        let titleLbl = makeLabel(title, size: 13, weight: .semibold, color: NSColor(hex: "#F3F4F6"))
        titleLbl.setContentCompressionResistancePriority(.required, for: .horizontal)
        let subLbl = makeLabel(subtitle, size: 10, weight: .regular, color: NSColor(hex: "#6B7280"), align: .right)
        subLbl.setContentCompressionResistancePriority(.defaultLow, for: .horizontal)
        subtitleLabels[groupKey] = subLbl
        let spacer = NSView()
        spacer.setContentHuggingPriority(.defaultLow, for: .horizontal)
        headerRow.addArrangedSubview(titleLbl)
        headerRow.addArrangedSubview(spacer)
        headerRow.addArrangedSubview(subLbl)
        stack.addArrangedSubview(headerRow)
        headerRow.widthAnchor.constraint(equalTo: stack.widthAnchor).isActive = true
        stack.setCustomSpacing(8, after: headerRow)

        func addBucketRow(label: String, bucketId: String, extraBottom: CGFloat) {
            let row = NSStackView()
            row.orientation = .horizontal
            row.translatesAutoresizingMaskIntoConstraints = false
            let nameLbl = makeLabel(label, size: 11, color: NSColor(hex: "#CBD5E1"))
            let pctLbl = makeLabel("--%", size: 12, weight: .bold, color: NSColor(hex: "#F9FAFB"), align: .right)
            let sp = NSView()
            sp.setContentHuggingPriority(.defaultLow, for: .horizontal)
            row.addArrangedSubview(nameLbl)
            row.addArrangedSubview(sp)
            row.addArrangedSubview(pctLbl)
            stack.addArrangedSubview(row)
            row.widthAnchor.constraint(equalTo: stack.widthAnchor).isActive = true

            let bar = ProgressBarView()
            bar.translatesAutoresizingMaskIntoConstraints = false
            stack.addArrangedSubview(bar)
            bar.widthAnchor.constraint(equalTo: stack.widthAnchor).isActive = true
            bar.heightAnchor.constraint(equalToConstant: 7).isActive = true

            let resetLbl = makeLabel("Checking...", size: 10, color: NSColor(hex: "#8B93A7"))
            stack.addArrangedSubview(resetLbl)
            if extraBottom > 0 {
                stack.setCustomSpacing(extraBottom, after: resetLbl)
            }

            controls[bucketId] = BucketUI(pctLabel: pctLbl, bar: bar, resetLabel: resetLbl)
        }

        addBucketRow(label: "5-Hour Limit", bucketId: id5h, extraBottom: 8)
        addBucketRow(label: "Weekly Limit", bucketId: idWk, extraBottom: 0)

        return card
    }

    private func buildWindow() {
        let rect = NSRect(x: 120, y: 120, width: 360, height: 342)
        window = NSWindow(
            contentRect: rect,
            styleMask: [.titled, .closable, .miniaturizable, .resizable, .fullSizeContentView],
            backing: .buffered,
            defer: false
        )
        window.title = "Antigravity Quota"
        window.titleVisibility = .hidden
        window.titlebarAppearsTransparent = true
        window.isMovableByWindowBackground = true
        window.appearance = NSAppearance(named: .darkAqua)
        window.backgroundColor = NSColor(hex: "#12141A")
        window.minSize = NSSize(width: 280, height: 326)
        window.delegate = self

        let root = NSView()
        root.wantsLayer = true
        root.layer?.backgroundColor = NSColor(hex: "#12141A").cgColor
        window.contentView = root

        // Header bar (clears macOS traffic lights on the left)
        let header = NSView()
        header.wantsLayer = true
        header.layer?.backgroundColor = NSColor(hex: "#181B23").cgColor
        header.translatesAutoresizingMaskIntoConstraints = false
        root.addSubview(header)

        let headerDivider = NSView()
        headerDivider.wantsLayer = true
        headerDivider.layer?.backgroundColor = NSColor(hex: "#262B38").cgColor
        headerDivider.translatesAutoresizingMaskIntoConstraints = false
        root.addSubview(headerDivider)

        statusDot = StatusDotView()
        statusDot.dotColor = NSColor(hex: "#22C55E")
        statusDot.translatesAutoresizingMaskIntoConstraints = false
        header.addSubview(statusDot)

        let titleLbl = makeLabel("Antigravity Quota", size: 12, weight: .semibold, color: NSColor(hex: "#E5E7EB"))
        titleLbl.setContentCompressionResistancePriority(.required, for: .horizontal)
        header.addSubview(titleLbl)

        let versionLbl = makeLabel("v\(QuotaLogic.appVersion)", size: 10, weight: .regular, color: NSColor(hex: "#6B7280"))
        versionLbl.setContentCompressionResistancePriority(.defaultLow, for: .horizontal)
        header.addSubview(versionLbl)

        intervalBtn = makeHeaderButton(
            title: "30m",
            toolTip: "Click to change auto-refresh interval (Manual / 5m / 15m / 30m)",
            action: #selector(intervalClicked)
        )
        refreshBtn = makeHeaderButton(
            title: "↻",
            toolTip: "Refresh now (0 credits)",
            action: #selector(refreshClicked)
        )
        pinBtn = makeHeaderButton(
            title: "Pin",
            toolTip: "Toggle Always on Top (Cmd+T)",
            action: #selector(pinClicked)
        )
        header.addSubview(intervalBtn)
        header.addSubview(refreshBtn)
        header.addSubview(pinBtn)

        // Cards container
        let cardsStack = NSStackView()
        cardsStack.orientation = .vertical
        cardsStack.spacing = 10
        cardsStack.translatesAutoresizingMaskIntoConstraints = false
        root.addSubview(cardsStack)

        let geminiCard = makeCard(
            groupKey: "gemini",
            title: "Gemini Models",
            subtitle: "Neon / Carbon / Helium / Hydrogen",
            id5h: "gemini-5h",
            idWk: "gemini-weekly"
        )
        let otherCard = makeCard(
            groupKey: "3p",
            title: "Claude & GPT Models",
            subtitle: "Opus / Sonnet",
            id5h: "3p-5h",
            idWk: "3p-weekly"
        )
        cardsStack.addArrangedSubview(geminiCard)
        cardsStack.addArrangedSubview(otherCard)

        // Footer bar
        let footerDivider = NSView()
        footerDivider.wantsLayer = true
        footerDivider.layer?.backgroundColor = NSColor(hex: "#232836").cgColor
        footerDivider.translatesAutoresizingMaskIntoConstraints = false
        root.addSubview(footerDivider)

        let footer = NSView()
        footer.wantsLayer = true
        footer.layer?.backgroundColor = NSColor(hex: "#161922").cgColor
        footer.translatesAutoresizingMaskIntoConstraints = false
        root.addSubview(footer)

        updatedLabel = makeLabel("Loading...", size: 10, color: NSColor(hex: "#8B93A7"), align: .left)
        nextRefreshLabel = makeLabel("", size: 10, color: NSColor(hex: "#9CA3AF"), align: .center)
        rightStatusLabel = makeLabel("Auto 30m | 0 credits", size: 10, color: NSColor(hex: "#6B7280"), align: .right)
        footer.addSubview(updatedLabel)
        footer.addSubview(nextRefreshLabel)
        footer.addSubview(rightStatusLabel)

        NSLayoutConstraint.activate([
            header.topAnchor.constraint(equalTo: root.topAnchor),
            header.leadingAnchor.constraint(equalTo: root.leadingAnchor),
            header.trailingAnchor.constraint(equalTo: root.trailingAnchor),
            header.heightAnchor.constraint(equalToConstant: 34),

            headerDivider.topAnchor.constraint(equalTo: header.bottomAnchor),
            headerDivider.leadingAnchor.constraint(equalTo: root.leadingAnchor),
            headerDivider.trailingAnchor.constraint(equalTo: root.trailingAnchor),
            headerDivider.heightAnchor.constraint(equalToConstant: 1),

            // Leave 74pt on left for macOS red/yellow/green traffic lights
            statusDot.leadingAnchor.constraint(equalTo: header.leadingAnchor, constant: 74),
            statusDot.centerYAnchor.constraint(equalTo: header.centerYAnchor),
            statusDot.widthAnchor.constraint(equalToConstant: 8),
            statusDot.heightAnchor.constraint(equalToConstant: 8),

            titleLbl.leadingAnchor.constraint(equalTo: statusDot.trailingAnchor, constant: 7),
            titleLbl.centerYAnchor.constraint(equalTo: header.centerYAnchor),

            versionLbl.leadingAnchor.constraint(equalTo: titleLbl.trailingAnchor, constant: 6),
            versionLbl.lastBaselineAnchor.constraint(equalTo: titleLbl.lastBaselineAnchor),
            versionLbl.trailingAnchor.constraint(lessThanOrEqualTo: intervalBtn.leadingAnchor, constant: -6),

            pinBtn.trailingAnchor.constraint(equalTo: header.trailingAnchor, constant: -10),
            pinBtn.centerYAnchor.constraint(equalTo: header.centerYAnchor),
            pinBtn.widthAnchor.constraint(equalToConstant: 32),
            pinBtn.heightAnchor.constraint(equalToConstant: 20),

            refreshBtn.trailingAnchor.constraint(equalTo: pinBtn.leadingAnchor, constant: -5),
            refreshBtn.centerYAnchor.constraint(equalTo: header.centerYAnchor),
            refreshBtn.widthAnchor.constraint(equalToConstant: 24),
            refreshBtn.heightAnchor.constraint(equalToConstant: 20),

            intervalBtn.trailingAnchor.constraint(equalTo: refreshBtn.leadingAnchor, constant: -5),
            intervalBtn.centerYAnchor.constraint(equalTo: header.centerYAnchor),
            intervalBtn.widthAnchor.constraint(greaterThanOrEqualToConstant: 44),
            intervalBtn.heightAnchor.constraint(equalToConstant: 20),

            cardsStack.topAnchor.constraint(equalTo: headerDivider.bottomAnchor, constant: 10),
            cardsStack.leadingAnchor.constraint(equalTo: root.leadingAnchor, constant: 12),
            cardsStack.trailingAnchor.constraint(equalTo: root.trailingAnchor, constant: -12),
            cardsStack.bottomAnchor.constraint(lessThanOrEqualTo: footerDivider.topAnchor, constant: -10),

            geminiCard.widthAnchor.constraint(equalTo: cardsStack.widthAnchor),
            otherCard.widthAnchor.constraint(equalTo: cardsStack.widthAnchor),

            footerDivider.bottomAnchor.constraint(equalTo: footer.topAnchor),
            footerDivider.leadingAnchor.constraint(equalTo: root.leadingAnchor),
            footerDivider.trailingAnchor.constraint(equalTo: root.trailingAnchor),
            footerDivider.heightAnchor.constraint(equalToConstant: 1),

            footer.bottomAnchor.constraint(equalTo: root.bottomAnchor),
            footer.leadingAnchor.constraint(equalTo: root.leadingAnchor),
            footer.trailingAnchor.constraint(equalTo: root.trailingAnchor),
            footer.heightAnchor.constraint(equalToConstant: 24),

            updatedLabel.leadingAnchor.constraint(equalTo: footer.leadingAnchor, constant: 10),
            updatedLabel.centerYAnchor.constraint(equalTo: footer.centerYAnchor),

            nextRefreshLabel.centerXAnchor.constraint(equalTo: footer.centerXAnchor),
            nextRefreshLabel.centerYAnchor.constraint(equalTo: footer.centerYAnchor),

            rightStatusLabel.trailingAnchor.constraint(equalTo: footer.trailingAnchor, constant: -10),
            rightStatusLabel.centerYAnchor.constraint(equalTo: footer.centerYAnchor)
        ])
    }

    // MARK: - Actions

    @objc private func intervalClicked() {
        intervalIndex = (intervalIndex + 1) % QuotaLogic.intervals.count
        applyInterval()
        saveState()
    }

    @objc private func refreshClicked() {
        startQuotaFetchAsync()
    }

    @objc private func pinClicked() {
        isTopmost.toggle()
        window.level = isTopmost ? .floating : .normal
        updatePinVisual()
        saveState()
    }

    // MARK: - UI State

    private func updatePinVisual() {
        pinBtn.contentTintColor = isTopmost ? NSColor(hex: "#FB923C") : NSColor(hex: "#9CA3AF")
        pinBtn.layer?.backgroundColor = isTopmost
            ? NSColor(hex: "#3A281A").cgColor
            : NSColor(hex: "#222634").cgColor
    }

    private func applyInterval() {
        let secs = QuotaLogic.intervals[intervalIndex]
        let label = QuotaLogic.formatIntervalLabel(secs)
        intervalBtn.title = label
        if secs > 0 {
            nextRefreshAt = Date().addingTimeInterval(TimeInterval(secs))
            if !currentlyFetching() {
                nextRefreshLabel.stringValue = QuotaLogic.formatCountdown(secs)
            }
            rightStatusLabel.stringValue = "Auto \(label) | 0 credits"
        } else {
            if !currentlyFetching() {
                nextRefreshLabel.stringValue = "Manual"
            }
            rightStatusLabel.stringValue = "Manual | 0 credits"
        }
    }

    private func currentlyFetching() -> Bool {
        fetchLock.lock()
        defer { fetchLock.unlock() }
        return isFetching
    }

    private func handleTick() {
        if currentlyFetching() {
            nextRefreshLabel.stringValue = "Refreshing..."
            return
        }
        let secs = QuotaLogic.intervals[intervalIndex]
        if secs <= 0 {
            nextRefreshLabel.stringValue = "Manual"
            return
        }
        let rem = Int(ceil(nextRefreshAt.timeIntervalSinceNow))
        if rem <= 0 {
            startQuotaFetchAsync()
        } else {
            nextRefreshLabel.stringValue = QuotaLogic.formatCountdown(rem)
        }
    }

    private func refreshCountdownsOnly() {
        for (id, bucket) in lastBuckets {
            if let ui = controls[id] {
                ui.resetLabel.stringValue = QuotaLogic.formatResetText(bucket.resetTime)
            }
        }
    }

    private func applyGroupSubtitles(_ descriptions: [String: String]) {
        if let desc = descriptions["gemini"],
           let lbl = subtitleLabels["gemini"],
           let fmt = QuotaLogic.formatModelSubtitle(desc, maxChars: 38) {
            lbl.stringValue = fmt.subtitle
            lbl.toolTip = fmt.tooltip
        }
        if let desc = descriptions["3p"],
           let lbl = subtitleLabels["3p"],
           let fmt = QuotaLogic.formatModelSubtitle(desc, maxChars: 30) {
            lbl.stringValue = fmt.subtitle
            lbl.toolTip = fmt.tooltip
        }
    }

    private func applyBucketUI(id: String, data: BucketData) {
        guard let ui = controls[id] else { return }
        let pct = max(0.0, min(100.0, data.fraction * 100.0))
        if pct == 100.0 || pct == 0.0 {
            ui.pctLabel.stringValue = String(format: "%.0f%%", pct)
        } else {
            ui.pctLabel.stringValue = String(format: "%.1f%%", pct)
        }
        ui.bar.percentage = pct
        ui.bar.fillColor = NSColor(hex: QuotaLogic.barHexColor(pct: pct))
        ui.resetLabel.stringValue = QuotaLogic.formatResetText(data.resetTime)
    }

    private func startQuotaFetchAsync() {
        fetchLock.lock()
        if isFetching {
            fetchLock.unlock()
            return
        }
        isFetching = true
        fetchLock.unlock()

        statusDot.dotColor = NSColor(hex: "#F59E0B")
        nextRefreshLabel.stringValue = "Refreshing..."

        let pathToUse = agyPath ?? QuotaLogic.resolveAgyPath()
        agyPath = pathToUse

        DispatchQueue.global(qos: .utility).async { [weak self] in
            let res = QuotaLogic.fetchQuotaSync(agyPath: pathToUse)
            DispatchQueue.main.async {
                guard let self = self else { return }
                self.fetchLock.lock()
                self.isFetching = false
                self.fetchLock.unlock()

                let secs = QuotaLogic.intervals[self.intervalIndex]
                if secs > 0 {
                    self.nextRefreshAt = Date().addingTimeInterval(TimeInterval(secs))
                    self.nextRefreshLabel.stringValue = QuotaLogic.formatCountdown(secs)
                } else {
                    self.nextRefreshLabel.stringValue = "Manual"
                }

                switch res {
                case .failure(let err):
                    self.statusDot.dotColor = NSColor(hex: "#EF4444")
                    self.updatedLabel.stringValue = err.localizedDescription
                case .success(let snapshot):
                    self.lastBuckets = snapshot.buckets
                    self.applyGroupSubtitles(snapshot.groupDescriptions)
                    for (id, data) in snapshot.buckets {
                        self.applyBucketUI(id: id, data: data)
                    }
                    self.statusDot.dotColor = NSColor(hex: "#22C55E")
                    let df = DateFormatter()
                    df.dateFormat = "HH:mm:ss"
                    self.updatedLabel.stringValue = "Updated \(df.string(from: Date()))"
                }
            }
        }
    }

    // MARK: - Persistence

    private func restoreState() {
        guard let data = try? Data(contentsOf: stateFileURL),
              let state = try? JSONDecoder().decode(WidgetState.self, from: data) else {
            return
        }

        if let w = state.width, let h = state.height,
           w >= Double(window.minSize.width), h >= Double(window.minSize.height) {
            var frame = window.frame
            frame.size = NSSize(width: w, height: h)
            window.setFrame(frame, display: false)
        }

        if let x = state.x, let y = state.y {
            let pt = NSPoint(x: x, y: y)
            let onSomeScreen = NSScreen.screens.contains { $0.visibleFrame.insetBy(dx: -80, dy: -80).contains(pt) }
            if onSomeScreen {
                window.setFrameOrigin(pt)
            }
        }

        intervalIndex = QuotaLogic.startupIntervalIndex(savedIntervalSeconds: state.intervalSeconds)

        if let top = state.topmost {
            isTopmost = top
            window.level = top ? .floating : .normal
        }
    }

    private func saveState() {
        guard window != nil else { return }
        let frame = window.frame
        let state = WidgetState(
            x: round(Double(frame.origin.x)),
            y: round(Double(frame.origin.y)),
            width: round(Double(frame.size.width)),
            height: round(Double(frame.size.height)),
            intervalSeconds: QuotaLogic.intervals[intervalIndex],
            topmost: isTopmost
        )
        if let data = try? JSONEncoder().encode(state) {
            try? data.write(to: stateFileURL)
        }
    }
}

// MARK: - Entry Point

let args = CommandLine.arguments
if args.contains("--version") {
    print("AntigravityQuotaWidget \(QuotaLogic.appVersion)-macos")
    exit(0)
}
if args.contains("--self-test") {
    exit(QuotaLogic.runSelfTest())
}

let app = NSApplication.shared
app.setActivationPolicy(.regular)
let delegate = AppDelegate()
app.delegate = delegate
app.run()
