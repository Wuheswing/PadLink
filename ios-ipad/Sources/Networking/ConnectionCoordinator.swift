import Foundation
import UIKit
import Combine

@MainActor
final class ConnectionCoordinator: ObservableObject {
    @Published var discoveredHosts: [DiscoveredHost] = []
    @Published var savedHosts: [SavedHostCredential] = []
    @Published var bleStatusText: String = "蓝牙初始化中..."

    @Published var isConnected: Bool = false
    @Published var isConnecting: Bool = false
    @Published var activeHostName: String = ""
    @Published var activeDeviceId: String = ""
    @Published var activeTransport: TransportKind = .lanWiFi
    @Published var activeWorkspaceMode: ControlWorkspaceMode = .remoteDesktop
    @Published var monitors: [MonitorInfo] = []
    @Published var activeMonitorIndex: Int = 0
    @Published var streamPreset: StreamQualityPreset = .balanced
    @Published var rttMs: Int = 0
    @Published var fps: Int = 0
    @Published var statusBanner: String?
    @Published var lastError: String?

    @Published var latestFrameImage: CGImage?
    @Published var latestCursorNorm: CGPoint = CGPoint(x: 0.5, y: 0.5)
    @Published var latestCursorVisible: Bool = false
    @Published var canUpgradeToNetworkVideo: Bool = false

    let clientId: String
    let clientName: String

    private let discovery = BonjourAndUDPDiscovery()
    private let ble = BLEClientService()
    private let ws = WebSocketTransport()
    private let savedStoreKey = "padlink_saved_hosts_v1"
    private let clientIdKey = "padlink_client_id_v1"
    private var currentUpgradeIps: [String] = []
    private var currentUpgradePort: Int = PadLinkConstants.defaultTcpPort
    private var currentUpgradeSecret: (mode: String, secret: String)?

    init() {
        let ud = UserDefaults.standard
        if let cid = ud.string(forKey: clientIdKey), !cid.isEmpty {
            self.clientId = cid
        } else {
            let cid = UUID().uuidString.lowercased()
            ud.set(cid, forKey: clientIdKey)
            self.clientId = cid
        }
        self.clientName = UIDevice.current.name
        loadSavedHosts()
        wireCallbacks()
    }

    func startDiscovery() {
        discovery.start()
        ble.startScanning()
    }

    func stopDiscovery() {
        discovery.stop()
        ble.stopScanning()
    }

    func refreshDiscovery() {
        discovery.triggerImmediateProbe()
        ble.startScanning()
    }

    private func wireCallbacks() {
        discovery.onHostDiscovered = { [weak self] dto in
            Task { @MainActor in
                self?.mergeDiscoveredDTO(dto, bleId: nil)
            }
        }

        ble.onStateText = { [weak self] txt in
            Task { @MainActor in
                self?.bleStatusText = txt
            }
        }

        ble.onHostInfo = { [weak self] uuid, dto in
            Task { @MainActor in
                self?.mergeDiscoveredDTO(dto, bleId: uuid)
            }
        }

        ble.onDisconnected = { [weak self] in
            Task { @MainActor in
                guard let self else { return }
                if self.isConnected && self.activeTransport == .ble {
                    self.isConnected = false
                    self.statusBanner = "蓝牙连接已断开"
                }
            }
        }

        ws.onVideoFrame = { [weak self] cgImage, pkt in
            Task { @MainActor [weak self] in
                guard let self else { return }
                self.latestFrameImage = cgImage
                self.latestCursorNorm = CGPoint(x: pkt.cursorNormX, y: pkt.cursorNormY)
                self.latestCursorVisible = pkt.cursorVisible
            }
        }

        ws.onMonitorsUpdated = { [weak self] mons, active in
            Task { @MainActor [weak self] in
                guard let self else { return }
                self.monitors = mons
                self.activeMonitorIndex = active
            }
        }

        ws.onStatsUpdated = { [weak self] rtt, fps in
            Task { @MainActor [weak self] in
                guard let self else { return }
                self.rttMs = rtt
                self.fps = fps
            }
        }

        ws.onDisconnected = { [weak self] reason in
            Task { @MainActor [weak self] in
                guard let self else { return }
                if self.isConnected && self.activeTransport.supportsVideo {
                    // Seamless fallback to BLE if already paired and ready
                    if self.ble.isReadyForInput {
                        self.activeTransport = .ble
                        if self.activeWorkspaceMode == .remoteDesktop {
                            self.activeWorkspaceMode = .trackpad
                        }
                        self.fps = 0
                        self.statusBanner = "网络中断，已无缝切换至蓝牙触控板/数位板模式"
                        self.canUpgradeToNetworkVideo = !self.currentUpgradeIps.isEmpty
                    } else {
                        self.isConnected = false
                        self.fps = 0
                        self.lastError = reason ?? "连接已断开"
                    }
                }
            }
        }
    }

    private func mergeDiscoveredDTO(_ dto: HostInfoDTO, bleId: UUID?) {
        let eps = dto.endpoints ?? []
        var ips = dto.ips ?? []
        for e in eps where !ips.contains(e.ip) { ips.append(e.ip) }

        var transports = Set<TransportKind>()
        for e in eps { transports.insert(e.transportKind) }
        for ip in ips {
            if ip.hasPrefix("172.20.10.") || ip.hasPrefix("192.168.137.") {
                transports.insert(.usbOrHotspot)
            } else if ip.hasPrefix("100.") {
                transports.insert(.tailscaleOrWan)
            } else {
                transports.insert(.lanWiFi)
            }
        }
        if bleId != nil { transports.insert(.ble) }
        if dto.relayEnabled == true { transports.insert(.relay) }

        // Avoid duplicate placeholder BLE-* entry when real HostInfo returns same hostName
        if let realIdx = discoveredHosts.firstIndex(where: { $0.deviceId == dto.deviceId }) {
            discoveredHosts[realIdx].hostName = dto.hostName
            discoveredHosts[realIdx].port = dto.port
            for ip in ips where !discoveredHosts[realIdx].ips.contains(ip) {
                discoveredHosts[realIdx].ips.append(ip)
            }
            if !eps.isEmpty { discoveredHosts[realIdx].endpoints = eps }
            discoveredHosts[realIdx].availableTransports.formUnion(transports)
            if let bleId { discoveredHosts[realIdx].blePeripheralId = bleId }
            discoveredHosts[realIdx].lastSeen = Date()
        } else {
            if !dto.deviceId.hasPrefix("BLE-"), let bleId {
                discoveredHosts.removeAll { $0.deviceId.hasPrefix("BLE-") && $0.blePeripheralId == bleId }
            }
            let h = DiscoveredHost(
                deviceId: dto.deviceId,
                hostName: dto.hostName,
                port: dto.port,
                ips: ips,
                endpoints: eps,
                availableTransports: transports,
                relayEnabled: dto.relayEnabled ?? false,
                blePeripheralId: bleId,
                lastSeen: Date()
            )
            discoveredHosts.append(h)
        }
    }

    func connect(with payload: PairingPayload) {
        let host = DiscoveredHost(
            deviceId: payload.deviceId,
            hostName: payload.hostName,
            port: payload.port,
            ips: payload.ips,
            availableTransports: [],
            relayEnabled: payload.relayUrl != nil,
            relayUrl: payload.relayUrl
        )
        connect(host: host, pin: payload.pin, preferBleOnly: false)
    }

    func connect(saved: SavedHostCredential) {
        let host = discoveredHosts.first(where: { $0.deviceId == saved.deviceId }) ?? DiscoveredHost(
            deviceId: saved.deviceId,
            hostName: saved.hostName,
            port: saved.port,
            ips: saved.lastKnownIps,
            availableTransports: [],
            relayEnabled: saved.relayUrl != nil,
            relayUrl: saved.relayUrl,
            relayKey: saved.relayKey
        )
        connectWithSecret(host: host, mode: "token", secret: saved.pairToken, preferBleOnly: false)
    }

    func connect(host: DiscoveredHost, pin: String, preferBleOnly: Bool) {
        connectWithSecret(host: host, mode: "pin", secret: pin, preferBleOnly: preferBleOnly)
    }

    func connectManualDirect(ipOrHost: String, port: Int, pin: String, token: String?) {
        let trimmed = ipOrHost.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else {
            lastError = "请输入电脑 IP 或域名"
            return
        }
        let host = DiscoveredHost(deviceId: "MANUAL-\(trimmed)", hostName: trimmed, port: port, ips: [trimmed])
        if let tok = token, !tok.isEmpty {
            connectWithSecret(host: host, mode: "token", secret: tok, preferBleOnly: false)
        } else {
            connectWithSecret(host: host, mode: "pin", secret: pin, preferBleOnly: false)
        }
    }

    func connectManualRelay(relayUrl: String, room: String, relayKey: String?, pin: String) {
        let cleanRoom = room.trimmingCharacters(in: .whitespacesAndNewlines).uppercased()
        guard let url = PadLinkBinaryCodec.buildRelayClientURL(base: relayUrl, room: cleanRoom, key: relayKey) else {
            lastError = "中继服务器地址格式无效"
            return
        }
        isConnecting = true
        lastError = nil
        statusBanner = "正在通过跨网中继连接 \(cleanRoom)..."
        ws.connectAndAuthenticate(
            url: url,
            transport: .relay,
            clientId: clientId,
            clientName: clientName,
            mode: "pin",
            secret: pin
        ) { [weak self] result in
            self?.finishNetworkConnect(result: result, relayUrl: relayUrl, relayKey: relayKey)
        }
    }

    func upgradeToNetworkVideo() {
        guard !currentUpgradeIps.isEmpty, let sec = currentUpgradeSecret else { return }
        let host = DiscoveredHost(deviceId: activeDeviceId, hostName: activeHostName, port: currentUpgradePort, ips: currentUpgradeIps)
        connectWithSecret(host: host, mode: sec.mode, secret: sec.secret, preferBleOnly: false)
    }

    private func connectWithSecret(host: DiscoveredHost, mode: String, secret: String, preferBleOnly: Bool) {
        isConnecting = true
        lastError = nil
        currentUpgradeIps = host.ips
        currentUpgradePort = host.port
        currentUpgradeSecret = (mode, secret)

        if preferBleOnly, let bleId = host.blePeripheralId {
            connectBLE(peripheralId: bleId, mode: mode, secret: secret)
            return
        }

        // Build prioritized candidates: USB/Hotspot -> Wi-Fi -> Tailscale/WAN -> Relay
        var candidates: [(URL, TransportKind)] = []
        let sortedIps = host.ips.sorted { classifyIp($0).priority < classifyIp($1).priority }
        for ip in sortedIps {
            if let u = URL(string: "ws://\(ip):\(host.port)/ws") {
                candidates.append((u, classifyIp(ip)))
            }
        }
        if let relayUrl = host.relayUrl, !relayUrl.isEmpty,
           let ru = PadLinkBinaryCodec.buildRelayClientURL(base: relayUrl, room: host.deviceId, key: host.relayKey) {
            candidates.append((ru, .relay))
        }

        guard !candidates.isEmpty else {
            if let bleId = host.blePeripheralId {
                connectBLE(peripheralId: bleId, mode: mode, secret: secret)
            } else {
                isConnecting = false
                lastError = "未找到可用的网络或蓝牙连接路径"
            }
            return
        }

        tryCandidatesSequentially(candidates, index: 0, host: host, mode: mode, secret: secret)
    }

    private func tryCandidatesSequentially(_ list: [(URL, TransportKind)], index: Int, host: DiscoveredHost, mode: String, secret: String) {
        guard index < list.count else {
            // Fall back to Bluetooth automatically if reachable!
            if let bleId = host.blePeripheralId {
                statusBanner = "高速网络不可达，正在自动回退至蓝牙通道..."
                connectBLE(peripheralId: bleId, mode: mode, secret: secret)
            } else {
                isConnecting = false
                lastError = "无法连接到 \(host.hostName)，请确认同一 Wi-Fi / 热点或检查防火墙"
            }
            return
        }

        let (url, kind) = list[index]
        statusBanner = "正在尝试 \(kind.displayName) (\(url.host ?? ""))..."
        ws.connectAndAuthenticate(
            url: url,
            transport: kind,
            clientId: clientId,
            clientName: clientName,
            mode: mode,
            secret: secret
        ) { [weak self] result in
            guard let self else { return }
            switch result {
            case .success:
                self.finishNetworkConnect(result: result, relayUrl: host.relayUrl, relayKey: host.relayKey)
            case .failure(let err):
                let nsErr = err as NSError
                // Don't retry other IPs if server explicitly rejected PIN/token
                if nsErr.code == -11 {
                    self.isConnecting = false
                    self.lastError = err.localizedDescription
                    return
                }
                self.tryCandidatesSequentially(list, index: index + 1, host: host, mode: mode, secret: secret)
            }
        }
    }

    private func finishNetworkConnect(result: Result<WebSocketTransport.ConnectedInfo, Error>, relayUrl: String?, relayKey: String?) {
        isConnecting = false
        switch result {
        case .success(let info):
            activeDeviceId = info.deviceId
            activeHostName = info.hostName
            activeTransport = info.transport
            monitors = info.monitors
            activeMonitorIndex = 0
            activeWorkspaceMode = .remoteDesktop
            canUpgradeToNetworkVideo = false
            isConnected = true
            statusBanner = nil
            lastError = nil
            currentUpgradeIps = info.ips
            currentUpgradePort = info.port

            saveCredential(SavedHostCredential(
                deviceId: info.deviceId,
                hostName: info.hostName,
                port: info.port,
                lastKnownIps: info.ips,
                pairToken: info.pairToken,
                relayUrl: relayUrl,
                relayKey: relayKey,
                lastConnected: Date()
            ))
            ws.sendStreamConfig(enabled: true, monitor: activeMonitorIndex, preset: streamPreset)

        case .failure(let err):
            isConnected = false
            lastError = err.localizedDescription
        }
    }

    private func connectBLE(peripheralId: UUID, mode: String, secret: String) {
        statusBanner = "正在通过蓝牙 BLE 连接..."
        ble.onAuthResult = { [weak self] result in
            Task { @MainActor in
                guard let self else { return }
                self.isConnecting = false
                switch result {
                case .success(let info):
                    self.activeDeviceId = info.deviceId
                    self.activeHostName = info.hostName
                    self.activeTransport = .ble
                    self.activeWorkspaceMode = .trackpad
                    self.isConnected = true
                    self.fps = 0
                    self.currentUpgradeIps = info.ips
                    self.currentUpgradePort = info.port
                    self.canUpgradeToNetworkVideo = !info.ips.isEmpty
                    self.statusBanner = "已通过蓝牙连接（触控板 / 数位板 / 键盘模式）"
                    self.saveCredential(SavedHostCredential(
                        deviceId: info.deviceId,
                        hostName: info.hostName,
                        port: info.port,
                        lastKnownIps: info.ips,
                        pairToken: info.pairToken,
                        lastConnected: Date()
                    ))
                case .failure(let err):
                    self.lastError = err.localizedDescription
                }
            }
        }
        ble.connectAndAuth(peripheralId: peripheralId, clientId: clientId, clientName: clientName, mode: mode, secret: secret)
    }

    func switchWorkspaceMode(_ mode: ControlWorkspaceMode) {
        if mode == .remoteDesktop && !activeTransport.supportsVideo {
            statusBanner = "当前为纯蓝牙通道，仅支持触控板 / 数位板 / 键盘；可点击上方切换到 Wi-Fi/热点开启画面"
            return
        }
        activeWorkspaceMode = mode
        if activeTransport.supportsVideo {
            let needStream = (mode == .remoteDesktop)
            ws.sendStreamConfig(enabled: needStream, monitor: activeMonitorIndex, preset: streamPreset)
        }
    }

    func switchMonitor(_ index: Int) {
        activeMonitorIndex = index
        if activeTransport.supportsVideo {
            ws.sendStreamConfig(enabled: activeWorkspaceMode == .remoteDesktop, monitor: index, preset: streamPreset)
        }
    }

    func setStreamPreset(_ preset: StreamQualityPreset) {
        streamPreset = preset
        if activeTransport.supportsVideo && activeWorkspaceMode == .remoteDesktop {
            ws.sendStreamConfig(enabled: true, monitor: activeMonitorIndex, preset: preset)
        }
    }

    func sendInput(_ data: Data) {
        if activeTransport == .ble {
            ble.sendInput(data)
        } else {
            ws.sendBinary(data)
        }
    }

    func disconnect() {
        ws.disconnect(notify: false)
        ble.disconnect()
        isConnected = false
        isConnecting = false
        latestFrameImage = nil
        fps = 0
        rttMs = 0
        canUpgradeToNetworkVideo = false
        statusBanner = nil
    }

    func removeSavedHost(_ id: String) {
        savedHosts.removeAll { $0.deviceId == id }
        persistSavedHosts()
    }

    private func classifyIp(_ ip: String) -> TransportKind {
        if ip.hasPrefix("172.20.10.") || ip.hasPrefix("192.168.137.") { return .usbOrHotspot }
        if ip.hasPrefix("100.") { return .tailscaleOrWan }
        return .lanWiFi
    }

    private func saveCredential(_ cred: SavedHostCredential) {
        if let idx = savedHosts.firstIndex(where: { $0.deviceId == cred.deviceId }) {
            savedHosts[idx] = cred
        } else {
            savedHosts.insert(cred, at: 0)
        }
        persistSavedHosts()
    }

    private func loadSavedHosts() {
        guard let data = UserDefaults.standard.data(forKey: savedStoreKey),
              let list = try? JSONDecoder().decode([SavedHostCredential].self, from: data) else { return }
        savedHosts = list
    }

    private func persistSavedHosts() {
        if let data = try? JSONEncoder().encode(savedHosts) {
            UserDefaults.standard.set(data, forKey: savedStoreKey)
        }
    }
}
