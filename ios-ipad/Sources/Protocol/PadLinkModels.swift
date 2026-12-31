import Foundation

public enum TransportKind: String, Codable, CaseIterable, Identifiable {
    case usbOrHotspot
    case lanWiFi
    case tailscaleOrWan
    case relay
    case ble

    public var id: String { rawValue }

    public var displayName: String {
        switch self {
        case .usbOrHotspot: return "USB / 热点直连"
        case .lanWiFi: return "同一 Wi-Fi"
        case .tailscaleOrWan: return "Tailscale / 公网"
        case .relay: return "跨网中继"
        case .ble: return "蓝牙 BLE"
        }
    }

    public var supportsVideo: Bool {
        self != .ble
    }

    public var systemImage: String {
        switch self {
        case .usbOrHotspot: return "cable.connector"
        case .lanWiFi: return "wifi"
        case .tailscaleOrWan: return "network"
        case .relay: return "cloud.fill"
        case .ble: return "dot.radiowaves.left.and.right"
        }
    }

    public var priority: Int {
        switch self {
        case .usbOrHotspot: return 0
        case .lanWiFi: return 1
        case .tailscaleOrWan: return 2
        case .relay: return 3
        case .ble: return 4
        }
    }
}

public enum ControlWorkspaceMode: String, CaseIterable, Identifiable {
    case remoteDesktop
    case trackpad
    case pencilTablet

    public var id: String { rawValue }

    public var title: String {
        switch self {
        case .remoteDesktop: return "远程桌面"
        case .trackpad: return "触控板"
        case .pencilTablet: return "数位板"
        }
    }

    public var iconName: String {
        switch self {
        case .remoteDesktop: return "display"
        case .trackpad: return "rectangle.and.hand.point.up.left.filled"
        case .pencilTablet: return "applepencil.gen2"
        }
    }
}

public enum DesktopTouchSubMode: String, CaseIterable, Identifiable {
    case directTouch
    case virtualTrackpad

    public var id: String { rawValue }

    public var title: String {
        switch self {
        case .directTouch: return "直触"
        case .virtualTrackpad: return "指针"
        }
    }
}

public struct MonitorInfo: Codable, Equatable, Identifiable {
    public let index: Int
    public let name: String
    public let width: Int
    public let height: Int
    public let primary: Bool

    public var id: Int { index }

    public init(index: Int, name: String, width: Int, height: Int, primary: Bool) {
        self.index = index
        self.name = name
        self.width = width
        self.height = height
        self.primary = primary
    }

    public var aspectRatio: Double {
        guard height > 0 else { return 16.0 / 9.0 }
        return Double(width) / Double(height)
    }
}

public struct EndpointEntry: Codable, Equatable, Hashable {
    public let ip: String
    public let category: String
    public let label: String

    public init(ip: String, category: String, label: String) {
        self.ip = ip
        self.category = category
        self.label = label
    }

    public var transportKind: TransportKind {
        if category == "usbOrHotspot" || ip.hasPrefix("172.20.10.") || ip.hasPrefix("192.168.137.") {
            return .usbOrHotspot
        }
        if category == "tailscaleOrWan" || ip.hasPrefix("100.") {
            return .tailscaleOrWan
        }
        return .lanWiFi
    }
}

public struct DiscoveredHost: Identifiable, Equatable {
    public let deviceId: String
    public var hostName: String
    public var port: Int
    public var ips: [String]
    public var endpoints: [EndpointEntry]
    public var availableTransports: Set<TransportKind>
    public var relayEnabled: Bool
    public var relayUrl: String?
    public var relayKey: String?
    public var blePeripheralId: UUID?
    public var lastSeen: Date

    public var id: String { deviceId }

    public init(
        deviceId: String,
        hostName: String,
        port: Int = 9870,
        ips: [String] = [],
        endpoints: [EndpointEntry] = [],
        availableTransports: Set<TransportKind> = [],
        relayEnabled: Bool = false,
        relayUrl: String? = nil,
        relayKey: String? = nil,
        blePeripheralId: UUID? = nil,
        lastSeen: Date = Date()
    ) {
        self.deviceId = deviceId
        self.hostName = hostName
        self.port = port
        self.ips = ips
        self.endpoints = endpoints
        self.availableTransports = availableTransports
        self.relayEnabled = relayEnabled
        self.relayUrl = relayUrl
        self.relayKey = relayKey
        self.blePeripheralId = blePeripheralId
        self.lastSeen = lastSeen
    }
}

public struct SavedHostCredential: Codable, Identifiable, Equatable {
    public let deviceId: String
    public var hostName: String
    public var port: Int
    public var lastKnownIps: [String]
    public var pairToken: String
    public var relayUrl: String?
    public var relayKey: String?
    public var lastConnected: Date

    public var id: String { deviceId }

    public init(
        deviceId: String,
        hostName: String,
        port: Int,
        lastKnownIps: [String],
        pairToken: String,
        relayUrl: String? = nil,
        relayKey: String? = nil,
        lastConnected: Date = Date()
    ) {
        self.deviceId = deviceId
        self.hostName = hostName
        self.port = port
        self.lastKnownIps = lastKnownIps
        self.pairToken = pairToken
        self.relayUrl = relayUrl
        self.relayKey = relayKey
        self.lastConnected = lastConnected
    }
}

public struct PairingPayload: Equatable {
    public let deviceId: String
    public let hostName: String
    public let port: Int
    public let pin: String
    public let ips: [String]
    public let relayUrl: String?
    public let room: String?

    public init(deviceId: String, hostName: String, port: Int, pin: String, ips: [String], relayUrl: String?, room: String?) {
        self.deviceId = deviceId
        self.hostName = hostName
        self.port = port
        self.pin = pin
        self.ips = ips
        self.relayUrl = relayUrl
        self.room = room
    }
}

public struct HostInfoDTO: Codable {
    public let deviceId: String
    public let hostName: String
    public let port: Int
    public let udpPort: Int?
    public let version: Int?
    public let ips: [String]?
    public let endpoints: [EndpointEntry]?
    public let relayEnabled: Bool?
    public let relayRoom: String?
}

public enum StreamQualityPreset: String, CaseIterable, Identifiable {
    case lowLatency
    case balanced
    case sharp

    public var id: String { rawValue }

    public var title: String {
        switch self {
        case .lowLatency: return "极速流畅"
        case .balanced: return "均衡"
        case .sharp: return "高清文字"
        }
    }

    public var fps: Int {
        switch self {
        case .lowLatency: return 45
        case .balanced: return 30
        case .sharp: return 24
        }
    }

    public var quality: Int {
        switch self {
        case .lowLatency: return 45
        case .balanced: return 65
        case .sharp: return 85
        }
    }

    public var maxWidth: Int {
        switch self {
        case .lowLatency: return 1280
        case .balanced: return 1600
        case .sharp: return 2048
        }
    }
}
