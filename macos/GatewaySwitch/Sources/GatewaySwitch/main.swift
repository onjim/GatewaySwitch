import Cocoa
import CoreImage
import CoreWLAN
import Foundation
import SwiftUI
import UserNotifications

private let defaultGatewayIpv4 = "192.168.30.153"
private let defaultGatewayIpv6 = "fe80::20c:29ff:fe2b:cd7d"

// MARK: - Models & Persistent Config

struct RememberedNetworkProfile: Codable, Identifiable, Equatable {
    var ssid: String
    var gatewayIpv4: String
    var gatewayIpv6: String
    var autoEnable: Bool

    var id: String { ssid }

    var displaySummary: String {
        let gw = gatewayIpv6.isEmpty ? gatewayIpv4 : "\(gatewayIpv4) + IPv6"
        return "Wi-Fi: \(ssid)  →  \(gw)\(autoEnable ? "" : " [手动]")"
    }

    enum CodingKeys: String, CodingKey {
        case ssid
        case gatewayIpv4 = "gateway_ipv4"
        case gatewayIpv6 = "gateway_ipv6"
        case autoEnable = "auto_enable"
    }
}

struct AppConfig: Codable {
    var gatewayIpv4: String
    var gatewayIpv6: String
    var ssid: String
    var autoEnable: Bool
    var profiles: [RememberedNetworkProfile]

    enum CodingKeys: String, CodingKey {
        case gatewayIpv4 = "gateway_ipv4"
        case gatewayIpv6 = "gateway_ipv6"
        case ssid
        case autoEnable = "auto_enable"
        case profiles
    }

    init(
        gatewayIpv4: String = defaultGatewayIpv4,
        gatewayIpv6: String = defaultGatewayIpv6,
        ssid: String = "",
        autoEnable: Bool = true,
        profiles: [RememberedNetworkProfile] = []
    ) {
        self.gatewayIpv4 = gatewayIpv4
        self.gatewayIpv6 = gatewayIpv6
        self.ssid = ssid
        self.autoEnable = autoEnable
        self.profiles = profiles
    }

    init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        gatewayIpv4 = (try? c.decode(String.self, forKey: .gatewayIpv4)) ?? defaultGatewayIpv4
        gatewayIpv6 = (try? c.decode(String.self, forKey: .gatewayIpv6)) ?? defaultGatewayIpv6
        ssid = (try? c.decode(String.self, forKey: .ssid)) ?? ""
        autoEnable = (try? c.decode(Bool.self, forKey: .autoEnable)) ?? true
        profiles = (try? c.decode([RememberedNetworkProfile].self, forKey: .profiles)) ?? []
    }
}

struct NetworkStatusSnapshot: Decodable {
    let service: String
    let device: String
    let ssid: String
    let ip: String
    let gateway: String
    let dns: [String]
}

final class ConfigStore {
    static let shared = ConfigStore()

    private let configDirURL: URL
    private let configFileURL: URL

    private init() {
        let home = FileManager.default.homeDirectoryForCurrentUser
        configDirURL = home
            .appendingPathComponent("Library")
            .appendingPathComponent("Application Support")
            .appendingPathComponent("GatewaySwitch")
        configFileURL = configDirURL.appendingPathComponent("config.json")
    }

    func load() -> AppConfig {
        try? FileManager.default.createDirectory(at: configDirURL, withIntermediateDirectories: true)
        guard let data = try? Data(contentsOf: configFileURL),
              var config = try? JSONDecoder().decode(AppConfig.self, from: data) else {
            let defaults = AppConfig()
            save(defaults)
            return defaults
        }

        // Migrate legacy single-SSID configuration into profiles on first upgrade.
        if config.profiles.isEmpty && !config.ssid.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
            let trimmedSsid = config.ssid.trimmingCharacters(in: .whitespacesAndNewlines)
            if !config.gatewayIpv4.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
                config.profiles.append(
                    RememberedNetworkProfile(
                        ssid: trimmedSsid,
                        gatewayIpv4: config.gatewayIpv4.trimmingCharacters(in: .whitespacesAndNewlines),
                        gatewayIpv6: config.gatewayIpv6.trimmingCharacters(in: .whitespacesAndNewlines),
                        autoEnable: true
                    )
                )
            }
        }
        return config
    }

    func save(_ config: AppConfig) {
        try? FileManager.default.createDirectory(at: configDirURL, withIntermediateDirectories: true)
        let encoder = JSONEncoder()
        encoder.outputFormatting = [.prettyPrinted, .sortedKeys]
        if let data = try? encoder.encode(config) {
            try? data.write(to: configFileURL, options: .atomic)
        }
    }

    static func upsertProfile(_ incoming: RememberedNetworkProfile, into profiles: inout [RememberedNetworkProfile]) {
        let trimmedSsid = incoming.ssid.trimmingCharacters(in: .whitespacesAndNewlines)
        let trimmedIpv4 = incoming.gatewayIpv4.trimmingCharacters(in: .whitespacesAndNewlines)
        let trimmedIpv6 = incoming.gatewayIpv6.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmedSsid.isEmpty, !trimmedIpv4.isEmpty else { return }

        if let index = profiles.firstIndex(where: { $0.ssid == trimmedSsid }) {
            profiles[index].gatewayIpv4 = trimmedIpv4
            profiles[index].gatewayIpv6 = trimmedIpv6
            profiles[index].autoEnable = incoming.autoEnable
        } else {
            profiles.append(
                RememberedNetworkProfile(
                    ssid: trimmedSsid,
                    gatewayIpv4: trimmedIpv4,
                    gatewayIpv6: trimmedIpv6,
                    autoEnable: incoming.autoEnable
                )
            )
        }
    }
}

// MARK: - Observable App State

final class GatewayAppState: ObservableObject {
    @Published var isEnabled: Bool = false
    @Published var isProcessing: Bool = false
    @Published var isWaitingStabilize: Bool = false
    @Published var currentSsid: String = ""
    @Published var currentIp: String = ""
    @Published var currentGateway: String = ""
    @Published var targetGatewayIpv4: String = defaultGatewayIpv4
    @Published var targetGatewayIpv6: String = defaultGatewayIpv6
    @Published var matchedProfile: RememberedNetworkProfile?
    @Published var rememberedCount: Int = 0
    @Published var statusDetail: String = "正在检测网络状态..."

    @Published var isTestingLatency: Bool = false
    @Published var latencyDisplay: String = "--s"
    @Published var latencyBadge: String = "未测试"
    @Published var latencyDetail: String = "点击测试 ChatGPT 连通性。"
    @Published var latencyProgress: Double = 0.0
    @Published var latencyColorKind: LatencyColorKind = .muted

    enum LatencyColorKind {
        case muted
        case success
        case warning
        case danger
    }
}

// MARK: - Theme Palette (matches Windows Dark Material UI)

private enum Theme {
    static let background = Color(red: 16.0 / 255.0, green: 19.0 / 255.0, blue: 26.0 / 255.0)
    static let card = Color(red: 29.0 / 255.0, green: 32.0 / 255.0, blue: 39.0 / 255.0)
    static let cardBorder = Color(red: 66.0 / 255.0, green: 71.0 / 255.0, blue: 84.0 / 255.0)
    static let primary = Color(red: 173.0 / 255.0, green: 198.0 / 255.0, blue: 255.0 / 255.0)
    static let primaryText = Color(red: 0.0 / 255.0, green: 46.0 / 255.0, blue: 106.0 / 255.0)
    static let text = Color(red: 225.0 / 255.0, green: 226.0 / 255.0, blue: 236.0 / 255.0)
    static let muted = Color(red: 168.0 / 255.0, green: 174.0 / 255.0, blue: 192.0 / 255.0)
    static let inactiveButton = Color(red: 50.0 / 255.0, green: 53.0 / 255.0, blue: 60.0 / 255.0)
    static let success = Color(red: 118.0 / 255.0, green: 215.0 / 255.0, blue: 164.0 / 255.0)
    static let warning = Color(red: 245.0 / 255.0, green: 196.0 / 255.0, blue: 105.0 / 255.0)
    static let danger = Color(red: 242.0 / 255.0, green: 139.0 / 255.0, blue: 130.0 / 255.0)
}

// MARK: - Popover UI (SwiftUI, macOS 11+ compatible)

struct PopoverContentView: View {
    @ObservedObject var state: GatewayAppState
    let onToggle: () -> Void
    let onTestLatency: () -> Void
    let onOpenSettings: () -> Void
    let onQuit: () -> Void

    private var latencyColor: Color {
        switch state.latencyColorKind {
        case .muted: return Theme.muted
        case .success: return Theme.success
        case .warning: return Theme.warning
        case .danger: return Theme.danger
        }
    }

    private var networkTitle: String {
        if state.currentSsid.isEmpty {
            return "未连接 Wi-Fi"
        }
        return "Wi-Fi: \(state.currentSsid)"
    }

    private var routeHeadline: String {
        if state.isProcessing {
            return state.statusDetail
        }
        if state.isEnabled {
            return "已切到旁路由"
        }
        if state.isWaitingStabilize {
            return "等待网络稳定后自动切换…"
        }
        return "未启用旁路由"
    }

    var body: some View {
        VStack(spacing: 14) {
            // Header
            HStack {
                Text("元信旁路由")
                    .font(.system(size: 16, weight: .bold))
                    .foregroundColor(Theme.text)
                Spacer()
                Button(action: onOpenSettings) {
                    Image(systemName: "gearshape")
                        .font(.system(size: 14, weight: .medium))
                        .foregroundColor(Theme.muted)
                        .frame(width: 28, height: 28)
                        .background(Theme.card)
                        .cornerRadius(8)
                }
                .buttonStyle(PlainButtonStyle())
                .help("设置")

                Button(action: onQuit) {
                    Image(systemName: "power")
                        .font(.system(size: 13, weight: .medium))
                        .foregroundColor(Theme.muted)
                        .frame(width: 28, height: 28)
                        .background(Theme.card)
                        .cornerRadius(8)
                }
                .buttonStyle(PlainButtonStyle())
                .help("退出")
            }

            // Hero Power Card
            VStack(spacing: 12) {
                Button(action: onToggle) {
                    ZStack {
                        Circle()
                            .fill(state.isEnabled ? Theme.primary : Theme.inactiveButton)
                            .frame(width: 82, height: 82)
                            .overlay(
                                Circle()
                                    .stroke(state.isEnabled ? Theme.primary : Theme.cardBorder, lineWidth: 1.5)
                            )

                        if state.isProcessing {
                            ProgressView()
                                .progressViewStyle(CircularProgressViewStyle())
                                .scaleEffect(0.9)
                        } else {
                            Image(systemName: "power")
                                .font(.system(size: 32, weight: .semibold))
                                .foregroundColor(state.isEnabled ? Theme.primaryText : Theme.text)
                        }
                    }
                }
                .buttonStyle(PlainButtonStyle())
                .disabled(state.isProcessing)

                VStack(spacing: 4) {
                    Text(routeHeadline)
                        .font(.system(size: 14, weight: .semibold))
                        .foregroundColor(state.isEnabled || state.isWaitingStabilize ? Theme.primary : Theme.text)
                        .lineLimit(1)

                    Text(networkTitle)
                        .font(.system(size: 12))
                        .foregroundColor(Theme.muted)
                        .lineLimit(1)

                    HStack(spacing: 6) {
                        Text("目标旁路由: \(state.targetGatewayIpv4)")
                            .font(.system(size: 11))
                            .foregroundColor(Theme.muted)
                        if state.matchedProfile != nil {
                            Text("已记住")
                                .font(.system(size: 10, weight: .medium))
                                .foregroundColor(Theme.primaryText)
                                .padding(.horizontal, 6)
                                .padding(.vertical, 2)
                                .background(Theme.primary)
                                .cornerRadius(4)
                        }
                    }
                }
            }
            .frame(maxWidth: .infinity)
            .padding(.vertical, 16)
            .padding(.horizontal, 12)
            .background(Theme.card)
            .overlay(
                RoundedRectangle(cornerRadius: 14)
                    .stroke(Theme.cardBorder, lineWidth: 1)
            )
            .cornerRadius(14)

            // Latency Test Card
            VStack(alignment: .leading, spacing: 10) {
                HStack {
                    Text("ChatGPT 连通性")
                        .font(.system(size: 12, weight: .medium))
                        .foregroundColor(Theme.muted)
                    Spacer()
                    Text(state.latencyBadge)
                        .font(.system(size: 11, weight: .semibold))
                        .foregroundColor(latencyColor)
                }

                HStack(alignment: .firstTextBaseline) {
                    Text(state.latencyDisplay)
                        .font(.system(size: 24, weight: .bold))
                        .foregroundColor(Theme.text)
                    Spacer()
                    Button(action: onTestLatency) {
                        Text(state.isTestingLatency ? "测试中..." : "测试延迟")
                            .font(.system(size: 12, weight: .medium))
                            .foregroundColor(Theme.primary)
                            .padding(.horizontal, 12)
                            .padding(.vertical, 5)
                            .background(Theme.inactiveButton)
                            .cornerRadius(7)
                    }
                    .buttonStyle(PlainButtonStyle())
                    .disabled(state.isTestingLatency || state.isProcessing)
                }

                GeometryReader { geo in
                    ZStack(alignment: .leading) {
                        RoundedRectangle(cornerRadius: 3)
                            .fill(Theme.inactiveButton)
                            .frame(height: 6)
                        RoundedRectangle(cornerRadius: 3)
                            .fill(latencyColor)
                            .frame(width: max(0, geo.size.width * CGFloat(state.latencyProgress)), height: 6)
                    }
                }
                .frame(height: 6)

                Text(state.latencyDetail)
                    .font(.system(size: 11))
                    .foregroundColor(Theme.muted)
                    .lineLimit(1)
            }
            .padding(14)
            .background(Theme.card)
            .overlay(
                RoundedRectangle(cornerRadius: 14)
                    .stroke(Theme.cardBorder, lineWidth: 1)
            )
            .cornerRadius(14)

            // Footer: Remembered Networks Summary
            Button(action: onOpenSettings) {
                HStack {
                    Image(systemName: "wifi")
                        .font(.system(size: 12))
                        .foregroundColor(Theme.primary)
                    Text("已记住 \(state.rememberedCount) 个网络配置")
                        .font(.system(size: 12))
                        .foregroundColor(Theme.text)
                    Spacer()
                    Text("管理 ›")
                        .font(.system(size: 12))
                        .foregroundColor(Theme.muted)
                }
                .padding(.horizontal, 12)
                .padding(.vertical, 9)
                .background(Theme.card)
                .overlay(
                    RoundedRectangle(cornerRadius: 10)
                        .stroke(Theme.cardBorder, lineWidth: 1)
                )
                .cornerRadius(10)
            }
            .buttonStyle(PlainButtonStyle())
        }
        .padding(16)
        .frame(width: 316)
        .background(Theme.background)
    }
}

// MARK: - Settings UI (SwiftUI, macOS 11+ compatible)

struct SettingsContentView: View {
    @State private var gatewayIpv4: String
    @State private var gatewayIpv6: String
    @State private var ssid: String
    @State private var autoEnable: Bool
    @State private var profiles: [RememberedNetworkProfile]
    @State private var selectedProfileSsid: String?
    @State private var errorMessage: String?

    let fetchCurrentSsid: () -> String
    let onSave: (AppConfig) -> Void
    let onCancel: () -> Void

    init(
        config: AppConfig,
        fetchCurrentSsid: @escaping () -> String,
        onSave: @escaping (AppConfig) -> Void,
        onCancel: @escaping () -> Void
    ) {
        _gatewayIpv4 = State(initialValue: config.gatewayIpv4)
        _gatewayIpv6 = State(initialValue: config.gatewayIpv6)
        _ssid = State(initialValue: config.ssid)
        _autoEnable = State(initialValue: config.autoEnable)
        _profiles = State(initialValue: config.profiles)
        self.fetchCurrentSsid = fetchCurrentSsid
        self.onSave = onSave
        self.onCancel = onCancel
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            Group {
                Text("旁路由 IPv4 地址:")
                    .font(.system(size: 12, weight: .medium))
                    .foregroundColor(.secondary)
                TextField("例如 192.168.30.153", text: $gatewayIpv4)
                    .textFieldStyle(RoundedBorderTextFieldStyle())

                Text("旁路由 IPv6 地址 (可选):")
                    .font(.system(size: 12, weight: .medium))
                    .foregroundColor(.secondary)
                TextField("例如 fe80::20c:29ff:fe2b:cd7d", text: $gatewayIpv6)
                    .textFieldStyle(RoundedBorderTextFieldStyle())

                Text("Wi-Fi SSID (单个 SSID 独立对应一套旁路由配置):")
                    .font(.system(size: 12, weight: .medium))
                    .foregroundColor(.secondary)
                HStack(spacing: 8) {
                    TextField("输入或获取当前 Wi-Fi 名称", text: $ssid)
                        .textFieldStyle(RoundedBorderTextFieldStyle())
                    Button("获取当前") {
                        let detected = fetchCurrentSsid()
                        if detected.isEmpty {
                            errorMessage = "未能检测到已连接的 Wi-Fi，请确认已开启 Wi-Fi。"
                        } else {
                            ssid = detected
                            errorMessage = nil
                        }
                    }
                }
            }

            Divider()

            Text("已记住的网络（启用旁路由成功后会自动记住）:")
                .font(.system(size: 12, weight: .medium))
                .foregroundColor(.secondary)

            ScrollView {
                VStack(alignment: .leading, spacing: 4) {
                    if profiles.isEmpty {
                        Text("暂无已记住的网络，可点击「记住/更新」或在对应 Wi-Fi 上启用一次自动记住。")
                            .font(.system(size: 11))
                            .foregroundColor(.secondary)
                            .padding(8)
                    } else {
                        ForEach(profiles) { profile in
                            HStack {
                                Text(profile.displaySummary)
                                    .font(.system(size: 12))
                                    .lineLimit(1)
                                Spacer()
                            }
                            .padding(.horizontal, 8)
                            .padding(.vertical, 6)
                            .background(selectedProfileSsid == profile.ssid ? Color.accentColor.opacity(0.22) : Color.clear)
                            .cornerRadius(6)
                            .contentShape(Rectangle())
                            .onTapGesture {
                                selectedProfileSsid = profile.ssid
                                ssid = profile.ssid
                                gatewayIpv4 = profile.gatewayIpv4
                                gatewayIpv6 = profile.gatewayIpv6
                                errorMessage = nil
                            }
                        }
                    }
                }
                .padding(4)
            }
            .frame(height: 120)
            .background(Color(NSColor.controlBackgroundColor))
            .overlay(RoundedRectangle(cornerRadius: 6).stroke(Color.gray.opacity(0.3), lineWidth: 1))
            .cornerRadius(6)

            HStack(spacing: 8) {
                Button("记住/更新") {
                    rememberCurrentInput()
                }
                Button("切换自动启用") {
                    toggleSelectedProfileAuto()
                }
                .disabled(selectedProfileSsid == nil)
                Button("删除选中") {
                    deleteSelectedProfile()
                }
                .disabled(selectedProfileSsid == nil)
                Spacer()
            }

            Toggle("连接已记住的网络时自动启用旁路由", isOn: $autoEnable)
                .padding(.top, 4)

            if let errorMessage = errorMessage {
                Text(errorMessage)
                    .font(.system(size: 11))
                    .foregroundColor(.red)
            }

            Spacer()

            HStack {
                Spacer()
                Button("取消") {
                    onCancel()
                }
                Button("保存") {
                    saveAll()
                }
                .keyboardShortcut(.defaultAction)
            }
        }
        .padding(18)
        .frame(width: 440, height: 500)
    }

    private func isValidIPv4(_ ip: String) -> Bool {
        let parts = ip.split(separator: ".")
        guard parts.count == 4 else { return false }
        for part in parts {
            guard let num = Int(part), num >= 0 && num <= 255 else { return false }
        }
        return true
    }

    private func rememberCurrentInput() {
        let ip = gatewayIpv4.trimmingCharacters(in: .whitespacesAndNewlines)
        let ip6 = gatewayIpv6.trimmingCharacters(in: .whitespacesAndNewlines)
        let targetSsid = ssid.trimmingCharacters(in: .whitespacesAndNewlines)

        guard isValidIPv4(ip) else {
            errorMessage = "请输入有效的旁路由 IPv4 地址。"
            return
        }
        guard !targetSsid.isEmpty else {
            errorMessage = "请输入或获取要记住的 Wi-Fi SSID。"
            return
        }

        let existingAuto = profiles.first(where: { $0.ssid == targetSsid })?.autoEnable ?? true
        ConfigStore.upsertProfile(
            RememberedNetworkProfile(ssid: targetSsid, gatewayIpv4: ip, gatewayIpv6: ip6, autoEnable: existingAuto),
            into: &profiles
        )
        selectedProfileSsid = targetSsid
        errorMessage = nil
    }

    private func toggleSelectedProfileAuto() {
        guard let target = selectedProfileSsid,
              let index = profiles.firstIndex(where: { $0.ssid == target }) else { return }
        profiles[index].autoEnable.toggle()
    }

    private func deleteSelectedProfile() {
        guard let target = selectedProfileSsid,
              let index = profiles.firstIndex(where: { $0.ssid == target }) else { return }
        profiles.remove(at: index)
        if ssid.trimmingCharacters(in: .whitespacesAndNewlines) == target {
            ssid = ""
        }
        selectedProfileSsid = nil
    }

    private func saveAll() {
        let ip = gatewayIpv4.trimmingCharacters(in: .whitespacesAndNewlines)
        let ip6 = gatewayIpv6.trimmingCharacters(in: .whitespacesAndNewlines)
        let targetSsid = ssid.trimmingCharacters(in: .whitespacesAndNewlines)

        guard isValidIPv4(ip) else {
            errorMessage = "请输入有效的旁路由 IPv4 地址。"
            return
        }

        if !targetSsid.isEmpty {
            let existingAuto = profiles.first(where: { $0.ssid == targetSsid })?.autoEnable ?? true
            ConfigStore.upsertProfile(
                RememberedNetworkProfile(ssid: targetSsid, gatewayIpv4: ip, gatewayIpv6: ip6, autoEnable: existingAuto),
                into: &profiles
            )
        }

        let updated = AppConfig(
            gatewayIpv4: ip,
            gatewayIpv6: ip6,
            ssid: targetSsid,
            autoEnable: autoEnable,
            profiles: profiles
        )
        onSave(updated)
    }
}

// MARK: - AppDelegate

class AppDelegate: NSObject, NSApplicationDelegate {
    private var statusItem: NSStatusItem!
    private var popover: NSPopover!
    private var contextMenu: NSMenu!
    private var toggleMenuItem: NSMenuItem!
    private var settingsWindow: NSWindow?
    private var timer: Timer?

    private let state = GatewayAppState()
    private var config: AppConfig = ConfigStore.shared.load()

    // Track state for multi-SSID auto-switching & debounce
    private var managedSsid: String?
    private var managedGatewayIpv4: String?
    private var lastObservedSsid: String?
    private var pendingNetworkKey: String?
    private var pendingSince: Date = Date()
    private var userManuallyDisabled: Bool = false
    private var isRefreshing: Bool = false

    private lazy var activeStatusImage: NSImage = makeStatusBarIcon(active: true)
    private lazy var inactiveStatusImage: NSImage = makeStatusBarIcon(active: false)

    private let scriptPath: String = {
        if let resourcePath = Bundle.main.resourcePath {
            let scriptInBundle = "\(resourcePath)/Scripts/gateway-manager.sh"
            if FileManager.default.fileExists(atPath: scriptInBundle) {
                return scriptInBundle
            }
        }
        let currentDir = FileManager.default.currentDirectoryPath
        let devScript = "\(currentDir)/Sources/GatewaySwitch/Scripts/gateway-manager.sh"
        if FileManager.default.fileExists(atPath: devScript) {
            return devScript
        }
        return "\(currentDir)/Scripts/gateway-manager.sh"
    }()

    func applicationDidFinishLaunching(_ notification: Notification) {
        NSApp.setActivationPolicy(.accessory)
        config = ConfigStore.shared.load()
        state.rememberedCount = config.profiles.count

        setupStatusItem()
        setupPopover()
        setupContextMenu()
        updateStatusBarIcon()

        refreshNetworkState(allowAutoSwitch: false)

        timer = Timer.scheduledTimer(withTimeInterval: 3.0, repeats: true) { [weak self] _ in
            self?.refreshNetworkState(allowAutoSwitch: true)
        }
    }

    func applicationWillTerminate(_ notification: Notification) {
        timer?.invalidate()
    }

    // MARK: - Status Bar, Popover & Context Menu

    private func setupStatusItem() {
        statusItem = NSStatusBar.system.statusItem(withLength: NSStatusItem.squareLength)
        if let button = statusItem.button {
            button.target = self
            button.action = #selector(handleStatusItemClick(_:))
            button.sendAction(on: [.leftMouseUp, .rightMouseUp])
            button.toolTip = "元信旁路由 - 未启用"
        }
    }

    private func setupPopover() {
        popover = NSPopover()
        popover.behavior = .transient
        popover.contentSize = NSSize(width: 316, height: 420)
        let rootView = PopoverContentView(
            state: state,
            onToggle: { [weak self] in self?.toggleGatewayManual() },
            onTestLatency: { [weak self] in self?.testLatency() },
            onOpenSettings: { [weak self] in self?.openSettings() },
            onQuit: { [weak self] in self?.quitApp() }
        )
        popover.contentViewController = NSHostingController(rootView: rootView)
    }

    private func setupContextMenu() {
        contextMenu = NSMenu()

        let titleItem = NSMenuItem(title: "元信旁路由", action: nil, keyEquivalent: "")
        titleItem.isEnabled = false
        contextMenu.addItem(titleItem)
        contextMenu.addItem(NSMenuItem.separator())

        toggleMenuItem = NSMenuItem(title: "启用旁路由", action: #selector(toggleGatewayManual), keyEquivalent: "t")
        toggleMenuItem.target = self
        contextMenu.addItem(toggleMenuItem)

        let testItem = NSMenuItem(title: "测试延迟", action: #selector(testLatency), keyEquivalent: "l")
        testItem.target = self
        contextMenu.addItem(testItem)

        contextMenu.addItem(NSMenuItem.separator())

        let settingsItem = NSMenuItem(title: "设置...", action: #selector(openSettings), keyEquivalent: ",")
        settingsItem.target = self
        contextMenu.addItem(settingsItem)

        contextMenu.addItem(NSMenuItem.separator())

        let quitItem = NSMenuItem(title: "退出", action: #selector(quitApp), keyEquivalent: "q")
        quitItem.target = self
        contextMenu.addItem(quitItem)
    }

    @objc private func handleStatusItemClick(_ sender: AnyObject?) {
        guard let event = NSApp.currentEvent else {
            togglePopover()
            return
        }
        let isRightClick = event.type == .rightMouseUp ||
            (event.type == .leftMouseUp && event.modifierFlags.contains(.control))

        if isRightClick {
            if popover.isShown {
                popover.performClose(sender)
            }
            updateContextMenuState()
            statusItem.menu = contextMenu
            statusItem.button?.performClick(nil)
            statusItem.menu = nil
        } else {
            togglePopover()
        }
    }

    private func togglePopover() {
        guard let button = statusItem.button else { return }
        if popover.isShown {
            popover.performClose(nil)
        } else {
            refreshNetworkState(allowAutoSwitch: false)
            popover.show(relativeTo: button.bounds, of: button, preferredEdge: .minY)
            NSApp.activate(ignoringOtherApps: true)
        }
    }

    private func loadAppLogoImage() -> NSImage? {
        if let icnsPath = Bundle.main.path(forResource: "app", ofType: "icns"),
           let image = NSImage(contentsOfFile: icnsPath) {
            return image
        }
        if let appIcon = NSApp.applicationIconImage {
            return appIcon
        }
        return nil
    }

    private func createGrayscaleImage(from source: NSImage, pixelSize: Int = 64) -> NSImage? {
        var rect = NSRect(x: 0, y: 0, width: pixelSize, height: pixelSize)
        guard let cgImage = source.cgImage(forProposedRect: &rect, context: nil, hints: nil) else {
            return nil
        }
        let ciImage = CIImage(cgImage: cgImage)
        guard let filter = CIFilter(name: "CIColorControls") else { return nil }
        filter.setValue(ciImage, forKey: kCIInputImageKey)
        filter.setValue(0.0, forKey: kCIInputSaturationKey)
        guard let output = filter.outputImage else { return nil }
        let context = CIContext(options: nil)
        guard let grayCG = context.createCGImage(output, from: output.extent) else { return nil }
        return NSImage(cgImage: grayCG, size: NSSize(width: 18, height: 18))
    }

    private func makeStatusBarIcon(active: Bool) -> NSImage {
        let size = NSSize(width: 18, height: 18)

        if let logo = loadAppLogoImage() {
            if active {
                let colored = NSImage(size: size, flipped: false) { rect in
                    NSGraphicsContext.current?.imageInterpolation = .high
                    logo.draw(in: rect, from: .zero, operation: .sourceOver, fraction: 1.0)
                    return true
                }
                colored.isTemplate = false
                return colored
            } else if let grayLogo = createGrayscaleImage(from: logo) {
                let muted = NSImage(size: size, flipped: false) { rect in
                    NSGraphicsContext.current?.imageInterpolation = .high
                    grayLogo.draw(in: rect, from: .zero, operation: .sourceOver, fraction: 0.78)
                    return true
                }
                muted.isTemplate = false
                return muted
            }
        }

        // Fallback to SF Symbol if app icon is unavailable in unbundled dev runs.
        if let symbol = NSImage(systemSymbolName: "network", accessibilityDescription: "元信旁路由") {
            let fallback = symbol.copy() as! NSImage
            fallback.size = size
            fallback.isTemplate = true
            return fallback
        }
        return NSImage(size: size)
    }

    private func updateStatusBarIcon() {
        guard let button = statusItem.button else { return }
        button.image = state.isEnabled ? activeStatusImage : inactiveStatusImage
        if state.isProcessing {
            button.toolTip = "元信旁路由 - 正在切换中..."
        } else if state.isEnabled {
            button.toolTip = state.currentSsid.isEmpty
                ? "元信旁路由 - 已启用"
                : "元信旁路由 - 已启用 (\(state.currentSsid))"
        } else if state.isWaitingStabilize {
            button.toolTip = "元信旁路由 - 等待网络稳定..."
        } else {
            button.toolTip = "元信旁路由 - 未启用"
        }
        updateContextMenuState()
    }

    private func updateContextMenuState() {
        toggleMenuItem.isEnabled = !state.isProcessing
        if state.isProcessing {
            toggleMenuItem.title = "正在切换中..."
        } else if state.isEnabled {
            toggleMenuItem.title = "关闭旁路由（恢复原网络）"
        } else {
            toggleMenuItem.title = "启用旁路由"
        }
    }

    // MARK: - Network Observation & Multi-SSID Auto-Switching

    private func detectCurrentSsidFast() -> String {
        if let cwSsid = CWWiFiClient.shared().interface()?.ssid(), !cwSsid.isEmpty {
            return cwSsid
        }
        return runScript(args: ["get-ssid"]).output.trimmingCharacters(in: .whitespacesAndNewlines)
    }

    private func readNetworkStatus() -> NetworkStatusSnapshot {
        let result = runScript(args: ["status"])
        if result.success,
           let data = result.output.data(using: .utf8),
           let parsed = try? JSONDecoder().decode(NetworkStatusSnapshot.self, from: data) {
            if parsed.ssid.isEmpty, let cwSsid = CWWiFiClient.shared().interface()?.ssid(), !cwSsid.isEmpty {
                return NetworkStatusSnapshot(
                    service: parsed.service,
                    device: parsed.device,
                    ssid: cwSsid,
                    ip: parsed.ip,
                    gateway: parsed.gateway,
                    dns: parsed.dns
                )
            }
            return parsed
        }
        let fallbackSsid = detectCurrentSsidFast()
        return NetworkStatusSnapshot(service: "Wi-Fi", device: "", ssid: fallbackSsid, ip: "", gateway: "", dns: [])
    }

    private func matchingProfile(for ssid: String) -> RememberedNetworkProfile? {
        guard !ssid.isEmpty else { return nil }
        return config.profiles.first(where: { $0.ssid == ssid })
    }

    private func refreshNetworkState(allowAutoSwitch: Bool) {
        guard !state.isProcessing, !isRefreshing else { return }
        isRefreshing = true

        DispatchQueue.global(qos: .utility).async { [weak self] in
            guard let self = self else { return }
            let snapshot = self.readNetworkStatus()

            DispatchQueue.main.async {
                self.isRefreshing = false
                guard !self.state.isProcessing else { return }

                let matched = self.matchingProfile(for: snapshot.ssid)
                let desiredIpv4 = matched?.gatewayIpv4 ?? self.config.gatewayIpv4
                let desiredIpv6 = matched?.gatewayIpv6 ?? self.config.gatewayIpv6
                let activeCheckGateway = self.managedGatewayIpv4 ?? desiredIpv4
                let activeNow = !activeCheckGateway.isEmpty &&
                    snapshot.gateway == activeCheckGateway &&
                    snapshot.dns.contains(activeCheckGateway)

                self.state.currentSsid = snapshot.ssid
                self.state.currentIp = snapshot.ip
                self.state.currentGateway = snapshot.gateway
                self.state.matchedProfile = matched
                self.state.targetGatewayIpv4 = desiredIpv4
                self.state.targetGatewayIpv6 = desiredIpv6
                self.state.rememberedCount = self.config.profiles.count
                self.state.isEnabled = activeNow

                if activeNow && self.managedSsid == nil && !snapshot.ssid.isEmpty {
                    self.managedSsid = snapshot.ssid
                    self.managedGatewayIpv4 = activeCheckGateway
                }

                if !allowAutoSwitch {
                    self.updateStatusBarIcon()
                    return
                }

                self.evaluateAutoSwitch(snapshot: snapshot, matched: matched, activeNow: activeNow)
                self.updateStatusBarIcon()
            }
        }
    }

    private func evaluateAutoSwitch(snapshot: NetworkStatusSnapshot, matched: RememberedNetworkProfile?, activeNow: Bool) {
        let networkKey = "\(snapshot.ssid)|\(snapshot.ip.isEmpty ? "noip" : "ip")"
        let needsSwitchFromOldSsid = managedSsid != nil && !snapshot.ssid.isEmpty && snapshot.ssid != managedSsid
        let needsRestoreDisconnected = managedSsid != nil && snapshot.ssid.isEmpty
        let willAutoEnableNew = !activeNow && config.autoEnable && matched != nil && (matched?.autoEnable ?? false)

        if networkKey != pendingNetworkKey {
            pendingNetworkKey = networkKey
            pendingSince = Date()
            state.isWaitingStabilize = needsSwitchFromOldSsid || needsRestoreDisconnected || (willAutoEnableNew && !userManuallyDisabled)
            return
        }

        let connectedWithIp = !snapshot.ssid.isEmpty && !snapshot.ip.isEmpty && !snapshot.gateway.isEmpty
        let debounceSeconds: TimeInterval = connectedWithIp ? 2.5 : 10.0
        if Date().timeIntervalSince(pendingSince) < debounceSeconds {
            state.isWaitingStabilize = needsSwitchFromOldSsid || needsRestoreDisconnected || (willAutoEnableNew && !userManuallyDisabled)
            return
        }

        state.isWaitingStabilize = false

        // Reset manual disable flag when switching to a different Wi-Fi SSID.
        if !snapshot.ssid.isEmpty && snapshot.ssid != lastObservedSsid {
            if lastObservedSsid != nil {
                userManuallyDisabled = false
            }
            lastObservedSsid = snapshot.ssid
        }

        // Case 1: Switched away from the previously managed SSID.
        if let prevSsid = managedSsid, snapshot.ssid != prevSsid {
            if !snapshot.ssid.isEmpty, config.autoEnable, let newProfile = matched, newProfile.autoEnable, !userManuallyDisabled {
                // Seamless switch in a single admin authorization!
                performGatewayOperation(
                    mode: .switchTo(newProfile.gatewayIpv4, newProfile.gatewayIpv6, newProfile.ssid),
                    automatic: true
                )
            } else {
                // Disconnected or switched to an unremembered Wi-Fi: restore DHCP safely.
                performGatewayOperation(mode: .restore, automatic: true)
            }
            return
        }

        // Case 2: Not enabled yet, connected to a remembered Wi-Fi with auto-enable on.
        if !activeNow && config.autoEnable, let profile = matched, profile.autoEnable, !userManuallyDisabled {
            performGatewayOperation(
                mode: .enable(profile.gatewayIpv4, profile.gatewayIpv6, profile.ssid),
                automatic: true
            )
        }
    }

    // MARK: - Actions

    private enum GatewayActionMode {
        case enable(String, String, String)
        case switchTo(String, String, String)
        case restore
    }

    @objc private func toggleGatewayManual() {
        guard !state.isProcessing else { return }
        if state.isEnabled || managedSsid != nil {
            userManuallyDisabled = true
            if !state.currentSsid.isEmpty {
                lastObservedSsid = state.currentSsid
            }
            performGatewayOperation(mode: .restore, automatic: false)
        } else {
            userManuallyDisabled = false
            let ssid = state.currentSsid.isEmpty ? detectCurrentSsidFast() : state.currentSsid
            let matched = matchingProfile(for: ssid)
            let ipv4 = matched?.gatewayIpv4 ?? config.gatewayIpv4
            let ipv6 = matched?.gatewayIpv6 ?? config.gatewayIpv6
            performGatewayOperation(mode: .enable(ipv4, ipv6, ssid), automatic: false)
        }
    }

    private func performGatewayOperation(mode: GatewayActionMode, automatic: Bool) {
        guard !state.isProcessing else { return }
        state.isProcessing = true
        state.isWaitingStabilize = false

        let args: [String]
        let loadingText: String
        switch mode {
        case .enable(let ipv4, let ipv6, _):
            args = ipv6.isEmpty ? ["enable", ipv4] : ["enable", ipv4, ipv6]
            loadingText = "正在配置旁路由..."
        case .switchTo(let ipv4, let ipv6, let ssid):
            args = ipv6.isEmpty ? ["switch", ipv4] : ["switch", ipv4, ipv6]
            loadingText = "正在切换到 \(ssid)..."
        case .restore:
            args = ["restore"]
            loadingText = "正在恢复原始网络..."
        }
        state.statusDetail = loadingText
        updateStatusBarIcon()

        DispatchQueue.global(qos: .userInitiated).async { [weak self] in
            guard let self = self else { return }
            let result = self.runScriptWithSudo(args: args)

            DispatchQueue.main.async {
                self.state.isProcessing = false
                if result.success {
                    switch mode {
                    case .enable(let ipv4, let ipv6, let ssid):
                        self.managedSsid = ssid.isEmpty ? nil : ssid
                        self.managedGatewayIpv4 = ipv4
                        self.state.isEnabled = true
                        self.rememberNetworkIfNeeded(ssid: ssid, ipv4: ipv4, ipv6: ipv6)
                        self.showNotification(
                            title: "旁路由已启用",
                            body: ssid.isEmpty ? "已切换到 \(ipv4)" : "已为 \(ssid) 启用旁路由 (\(ipv4))"
                        )
                        DispatchQueue.main.asyncAfter(deadline: .now() + 0.8) { [weak self] in
                            self?.testLatency()
                        }

                    case .switchTo(let ipv4, let ipv6, let ssid):
                        self.managedSsid = ssid
                        self.managedGatewayIpv4 = ipv4
                        self.state.isEnabled = true
                        self.rememberNetworkIfNeeded(ssid: ssid, ipv4: ipv4, ipv6: ipv6)
                        self.showNotification(
                            title: "已切换网络并自动启用旁路由",
                            body: "\(ssid) → \(ipv4)"
                        )
                        DispatchQueue.main.asyncAfter(deadline: .now() + 0.8) { [weak self] in
                            self?.testLatency()
                        }

                    case .restore:
                        self.managedSsid = nil
                        self.managedGatewayIpv4 = nil
                        self.state.isEnabled = false
                        self.showNotification(
                            title: "已恢复原始网络",
                            body: automatic ? "检测到网络变化，已自动恢复 DHCP 配置" : "网关和 DNS 已还原"
                        )
                    }
                } else {
                    if automatic {
                        // Avoid repeated sudo password popups if the user cancelled an automatic switch.
                        self.userManuallyDisabled = true
                    } else {
                        self.showAlert(title: "操作失败", message: result.output)
                    }
                }

                self.updateStatusBarIcon()
                self.refreshNetworkState(allowAutoSwitch: false)
            }
        }
    }

    private func rememberNetworkIfNeeded(ssid: String, ipv4: String, ipv6: String) {
        let trimmedSsid = ssid.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmedSsid.isEmpty else { return }
        let existingAuto = config.profiles.first(where: { $0.ssid == trimmedSsid })?.autoEnable ?? true
        ConfigStore.upsertProfile(
            RememberedNetworkProfile(ssid: trimmedSsid, gatewayIpv4: ipv4, gatewayIpv6: ipv6, autoEnable: existingAuto),
            into: &config.profiles
        )
        ConfigStore.shared.save(config)
        state.rememberedCount = config.profiles.count
    }

    @objc private func testLatency() {
        guard !state.isTestingLatency else { return }
        state.isTestingLatency = true
        state.latencyBadge = "测试中..."
        state.latencyDetail = "正在连接 chatgpt.com..."
        state.latencyColorKind = .muted

        DispatchQueue.global(qos: .userInitiated).async { [weak self] in
            guard let self = self else { return }
            let result = self.runScript(args: ["test-latency"])
            let ms = Int(result.output.trimmingCharacters(in: .whitespacesAndNewlines)) ?? -1

            DispatchQueue.main.async {
                self.state.isTestingLatency = false
                if ms >= 0 {
                    let seconds = Double(ms) / 1000.0
                    if seconds < 1.0 {
                        self.state.latencyDisplay = String(format: "%.2fs", seconds)
                        self.state.latencyBadge = "连接稳定"
                        self.state.latencyDetail = "ChatGPT 可达。"
                        self.state.latencyProgress = 1.0
                        self.state.latencyColorKind = .success
                    } else if seconds <= 3.0 {
                        self.state.latencyDisplay = String(format: "%.2fs", seconds)
                        self.state.latencyBadge = "连接较慢"
                        self.state.latencyDetail = "ChatGPT 可达，但响应偏慢。"
                        self.state.latencyProgress = 0.6
                        self.state.latencyColorKind = .warning
                    } else {
                        self.state.latencyDisplay = "--s"
                        self.state.latencyBadge = "已超时"
                        self.state.latencyDetail = "连接超时，请检查旁路由状态。"
                        self.state.latencyProgress = 0.15
                        self.state.latencyColorKind = .danger
                    }
                } else {
                    self.state.latencyDisplay = "--s"
                    self.state.latencyBadge = "连接失败"
                    self.state.latencyDetail = "无法连接到 ChatGPT。"
                    self.state.latencyProgress = 0.15
                    self.state.latencyColorKind = .danger
                }
            }
        }
    }

    @objc private func openSettings() {
        if popover.isShown {
            popover.performClose(nil)
        }

        if let existing = settingsWindow {
            existing.makeKeyAndOrderFront(nil)
            NSApp.activate(ignoringOtherApps: true)
            return
        }

        let window = NSWindow(
            contentRect: NSRect(x: 0, y: 0, width: 440, height: 500),
            styleMask: [.titled, .closable],
            backing: .buffered,
            defer: false
        )
        window.title = "设置"
        window.center()
        window.isReleasedWhenClosed = false

        let view = SettingsContentView(
            config: config,
            fetchCurrentSsid: { [weak self] in self?.detectCurrentSsidFast() ?? "" },
            onSave: { [weak self] updated in
                guard let self = self else { return }
                self.config = updated
                ConfigStore.shared.save(updated)
                self.state.rememberedCount = updated.profiles.count
                self.userManuallyDisabled = false
                self.pendingNetworkKey = nil
                self.settingsWindow?.close()
                self.settingsWindow = nil
                self.showNotification(title: "设置已保存", body: "已记住 \(updated.profiles.count) 个网络配置")
                self.refreshNetworkState(allowAutoSwitch: false)
            },
            onCancel: { [weak self] in
                self?.settingsWindow?.close()
                self?.settingsWindow = nil
            }
        )
        window.contentViewController = NSHostingController(rootView: view)
        NotificationCenter.default.addObserver(
            forName: NSWindow.willCloseNotification,
            object: window,
            queue: .main
        ) { [weak self] _ in
            self?.settingsWindow = nil
        }

        settingsWindow = window
        window.makeKeyAndOrderFront(nil)
        NSApp.activate(ignoringOtherApps: true)
    }

    @objc private func quitApp() {
        NSApplication.shared.terminate(self)
    }

    // MARK: - Shell Execution & Notifications

    private func shellQuote(_ value: String) -> String {
        let escaped = value.replacingOccurrences(of: "'", with: "'\\''")
        return "'\(escaped)'"
    }

    private func appleScriptEscape(_ value: String) -> String {
        return value
            .replacingOccurrences(of: "\\", with: "\\\\")
            .replacingOccurrences(of: "\"", with: "\\\"")
    }

    private func runScript(args: [String]) -> (success: Bool, output: String) {
        guard !scriptPath.isEmpty, FileManager.default.fileExists(atPath: scriptPath) else {
            return (false, "Script not found")
        }

        let process = Process()
        process.executableURL = URL(fileURLWithPath: "/bin/bash")
        process.arguments = [scriptPath] + args

        let pipe = Pipe()
        process.standardOutput = pipe
        process.standardError = pipe

        do {
            try process.run()
            process.waitUntilExit()
            let data = pipe.fileHandleForReading.readDataToEndOfFile()
            let output = String(data: data, encoding: .utf8) ?? ""
            return (process.terminationStatus == 0, output)
        } catch {
            return (false, error.localizedDescription)
        }
    }

    private func runScriptWithSudo(args: [String]) -> (success: Bool, output: String) {
        guard !scriptPath.isEmpty, FileManager.default.fileExists(atPath: scriptPath) else {
            return (false, "Script not found")
        }

        let quotedArgs = ([scriptPath] + args).map(shellQuote).joined(separator: " ")
        let shellCommand = "/bin/bash \(quotedArgs)"
        let script = "do shell script \"\(appleScriptEscape(shellCommand))\" with administrator privileges"

        var error: NSDictionary?
        if let scriptObject = NSAppleScript(source: script) {
            let output = scriptObject.executeAndReturnError(&error)
            if error != nil {
                return (false, error?["NSAppleScriptErrorMessage"] as? String ?? "Unknown error")
            }
            return (true, output.stringValue ?? "")
        }
        return (false, "Failed to create AppleScript")
    }

    private func showNotification(title: String, body: String) {
        let content = UNMutableNotificationContent()
        content.title = title
        content.body = body
        content.sound = UNNotificationSound.default
        let request = UNNotificationRequest(identifier: UUID().uuidString, content: content, trigger: nil)
        UNUserNotificationCenter.current().add(request)
    }

    private func showAlert(title: String, message: String) {
        let alert = NSAlert()
        alert.messageText = title
        alert.informativeText = message
        alert.alertStyle = .warning
        alert.addButton(withTitle: "确定")
        alert.runModal()
    }
}

// MARK: - Entry Point

let app = NSApplication.shared
let delegate = AppDelegate()
app.delegate = delegate
app.run()
