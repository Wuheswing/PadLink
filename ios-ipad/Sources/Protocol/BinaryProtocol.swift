import Foundation
import CryptoKit

public enum PadLinkConstants {
    public static let defaultTcpPort = 9870
    public static let defaultUdpPort = 9871
    public static let discoveryProbe = "PADLINK_DISCOVER_V1"
    public static let bonjourServiceType = "_padlink._tcp"
    public static let bleServiceUUIDString = "D8F10001-4A7C-4E9B-9C12-8F3A2B1C0001"
    public static let bleHostInfoCharUUIDString = "D8F10002-4A7C-4E9B-9C12-8F3A2B1C0001"
    public static let bleAuthCharUUIDString = "D8F10003-4A7C-4E9B-9C12-8F3A2B1C0001"
    public static let bleFastInputCharUUIDString = "D8F10004-4A7C-4E9B-9C12-8F3A2B1C0001"

    public static let opMouseMoveRel: UInt8 = 0x01
    public static let opMouseButton: UInt8 = 0x02
    public static let opScroll: UInt8 = 0x03
    public static let opKeyVk: UInt8 = 0x04
    public static let opUnicodeText: UInt8 = 0x05
    public static let opStylusAbs: UInt8 = 0x06
    public static let opSystemAction: UInt8 = 0x07
    public static let opPing: UInt8 = 0x08
    public static let opPong: UInt8 = 0x09
    public static let opFrameAck: UInt8 = 0x0A
    public static let opVideoFrame: UInt8 = 0x10
}

public enum SystemActionId: UInt8 {
    case lockScreen = 1
    case volumeMute = 2
    case volumeDown = 3
    case volumeUp = 4
    case mediaPlayPause = 5
    case mediaPrev = 6
    case mediaNext = 7
    case taskView = 8
    case showDesktop = 9
    case desktopLeft = 10
    case desktopRight = 11
    case screenshot = 12
    case cycleMonitor = 13
}

public struct VideoFramePacket {
    public let frameSeq: UInt32
    public let monitorIdx: UInt8
    public let cursorNormX: Double
    public let cursorNormY: Double
    public let width: Int
    public let height: Int
    public let cursorVisible: Bool
    public let jpegData: Data
}

public enum PadLinkBinaryCodec {
    public static func computeHmacHex(secret: String, message: String) -> String {
        let key = SymmetricKey(data: Data(secret.utf8))
        let mac = HMAC<SHA256>.authenticationCode(for: Data(message.utf8), using: key)
        return mac.map { String(format: "%02x", $0) }.joined()
    }

    public static func authProof(nonce: String, clientId: String, secret: String) -> String {
        computeHmacHex(secret: secret, message: "\(nonce):\(clientId)")
    }

    public static func encodeMouseMoveRel(dx: Int16, dy: Int16, buttonsMask: UInt8 = 0) -> Data {
        var d = Data(capacity: 6)
        d.append(PadLinkConstants.opMouseMoveRel)
        appendInt16LE(&d, dx)
        appendInt16LE(&d, dy)
        d.append(buttonsMask)
        return d
    }

    public static func encodeMouseButton(button: UInt8, action: UInt8, modifiers: UInt8 = 0) -> Data {
        Data([PadLinkConstants.opMouseButton, button, action, modifiers])
    }

    public static func encodeScroll(wheelY: Int16, wheelX: Int16, zoomCtrl: Bool = false) -> Data {
        var d = Data(capacity: 6)
        d.append(PadLinkConstants.opScroll)
        appendInt16LE(&d, wheelY)
        appendInt16LE(&d, wheelX)
        d.append(zoomCtrl ? 0x01 : 0x00)
        return d
    }

    public static func encodeKeyVk(vkCode: UInt16, action: UInt8, modifiers: UInt8 = 0) -> Data {
        var d = Data(capacity: 5)
        d.append(PadLinkConstants.opKeyVk)
        appendUInt16LE(&d, vkCode)
        d.append(action)
        d.append(modifiers)
        return d
    }

    public static func encodeUnicodeText(_ text: String) -> Data {
        let utf8 = Data(text.utf8)
        let cappedLen = min(utf8.count, 65000)
        var d = Data(capacity: 3 + cappedLen)
        d.append(PadLinkConstants.opUnicodeText)
        appendUInt16LE(&d, UInt16(cappedLen))
        d.append(utf8.prefix(cappedLen))
        return d
    }

    /// 11-byte compact Apple Pencil / direct absolute pointer packet (fits single BLE write!)
    public static func encodeStylus(
        normX: Double,
        normY: Double,
        pressure: UInt16,
        tiltX: Int8,
        tiltY: Int8,
        phase: UInt8,
        isEraser: Bool,
        isBarrel: Bool,
        useWindowsInk: Bool
    ) -> Data {
        let clampedX = max(0.0, min(1.0, normX))
        let clampedY = max(0.0, min(1.0, normY))
        let ux = UInt16((clampedX * 65535.0).rounded())
        let uy = UInt16((clampedY * 65535.0).rounded())
        let p = min(pressure, 1024)
        var flags: UInt8 = (phase & 0x03)
        if isEraser { flags |= 0x04 }
        if isBarrel { flags |= 0x08 }
        if useWindowsInk { flags |= 0x10 }

        var d = Data(capacity: 11)
        d.append(PadLinkConstants.opStylusAbs)
        appendUInt16LE(&d, ux)
        appendUInt16LE(&d, uy)
        appendUInt16LE(&d, p)
        d.append(UInt8(bitPattern: max(-90, min(90, tiltX))))
        d.append(UInt8(bitPattern: max(-90, min(90, tiltY))))
        d.append(flags)
        d.append(0x00) // reserved
        return d
    }

    public static func encodeSystemAction(_ action: SystemActionId) -> Data {
        Data([PadLinkConstants.opSystemAction, action.rawValue])
    }

    public static func encodePing(clientTsMs: UInt64) -> Data {
        var d = Data(capacity: 9)
        d.append(PadLinkConstants.opPing)
        appendUInt64LE(&d, clientTsMs)
        return d
    }

    public static func decodePong(_ data: Data) -> UInt64? {
        guard data.count >= 9, data[data.startIndex] == PadLinkConstants.opPong else { return nil }
        return readUInt64LE(data, offset: 1)
    }

    public static func encodeFrameAck(frameSeq: UInt32) -> Data {
        var d = Data(capacity: 5)
        d.append(PadLinkConstants.opFrameAck)
        appendUInt32LE(&d, frameSeq)
        return d
    }

    public static func decodeVideoFrame(_ data: Data) -> VideoFramePacket? {
        guard data.count > 16, data[data.startIndex] == PadLinkConstants.opVideoFrame else { return nil }
        let seq = readUInt32LE(data, offset: 1)
        let mon = data[data.startIndex + 5]
        let cx = Double(readUInt16LE(data, offset: 6)) / 65535.0
        let cy = Double(readUInt16LE(data, offset: 8)) / 65535.0
        let w = Int(readUInt16LE(data, offset: 10))
        let h = Int(readUInt16LE(data, offset: 12))
        let vis = (data[data.startIndex + 14] & 0x01) != 0
        let jpeg = data.subdata(in: (data.startIndex + 16)..<data.endIndex)
        guard w > 0, h > 0, !jpeg.isEmpty else { return nil }
        return VideoFramePacket(
            frameSeq: seq,
            monitorIdx: mon,
            cursorNormX: cx,
            cursorNormY: cy,
            width: w,
            height: h,
            cursorVisible: vis,
            jpegData: jpeg
        )
    }

    public static func parsePairingURI(_ raw: String) -> PairingPayload? {
        let trimmed = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        guard let comps = URLComponents(string: trimmed),
              comps.scheme?.lowercased() == "padlink",
              comps.host?.lowercased() == "pair" else {
            return nil
        }
        var map: [String: String] = [:]
        for item in comps.queryItems ?? [] {
            if let v = item.value {
                map[item.name] = v
            }
        }
        guard let id = map["id"], !id.isEmpty,
              let pin = map["pin"], pin.count == 6 else {
            return nil
        }
        let name = map["name"] ?? id
        let port = Int(map["port"] ?? "") ?? PadLinkConstants.defaultTcpPort
        let ips = (map["ips"] ?? "")
            .split(separator: ",")
            .map { $0.trimmingCharacters(in: .whitespaces) }
            .filter { !$0.isEmpty }
        let relay = map["relay"].flatMap { $0.isEmpty ? nil : $0 }
        let room = map["room"].flatMap { $0.isEmpty ? nil : $0 }
        return PairingPayload(deviceId: id, hostName: name, port: port, pin: pin, ips: ips, relayUrl: relay, room: room)
    }

    public static func buildRelayClientURL(base: String, room: String, key: String?) -> URL? {
        var s = base.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !s.isEmpty else { return nil }
        if s.lowercased().hasPrefix("http://") {
            s = "ws://" + s.dropFirst(7)
        } else if s.lowercased().hasPrefix("https://") {
            s = "wss://" + s.dropFirst(8)
        } else if !s.lowercased().hasPrefix("ws://") && !s.lowercased().hasPrefix("wss://") {
            s = "ws://" + s
        }
        while s.hasSuffix("/") { s.removeLast() }
        if !s.lowercased().hasSuffix("/ws") { s += "/ws" }
        guard var comps = URLComponents(string: s) else { return nil }
        var items = comps.queryItems ?? []
        items.append(URLQueryItem(name: "role", value: "client"))
        items.append(URLQueryItem(name: "room", value: room))
        if let key = key?.trimmingCharacters(in: .whitespacesAndNewlines), !key.isEmpty {
            items.append(URLQueryItem(name: "key", value: key))
        }
        comps.queryItems = items
        return comps.url
    }

    private static func appendUInt16LE(_ data: inout Data, _ value: UInt16) {
        data.append(UInt8(value & 0xFF))
        data.append(UInt8((value >> 8) & 0xFF))
    }

    private static func appendInt16LE(_ data: inout Data, _ value: Int16) {
        appendUInt16LE(&data, UInt16(bitPattern: value))
    }

    private static func appendUInt32LE(_ data: inout Data, _ value: UInt32) {
        data.append(UInt8(value & 0xFF))
        data.append(UInt8((value >> 8) & 0xFF))
        data.append(UInt8((value >> 16) & 0xFF))
        data.append(UInt8((value >> 24) & 0xFF))
    }

    private static func appendUInt64LE(_ data: inout Data, _ value: UInt64) {
        appendUInt32LE(&data, UInt32(value & 0xFFFF_FFFF))
        appendUInt32LE(&data, UInt32((value >> 32) & 0xFFFF_FFFF))
    }

    private static func readUInt16LE(_ data: Data, offset: Int) -> UInt16 {
        let i = data.startIndex + offset
        return UInt16(data[i]) | (UInt16(data[i + 1]) << 8)
    }

    private static func readUInt32LE(_ data: Data, offset: Int) -> UInt32 {
        let i = data.startIndex + offset
        return UInt32(data[i])
            | (UInt32(data[i + 1]) << 8)
            | (UInt32(data[i + 2]) << 16)
            | (UInt32(data[i + 3]) << 24)
    }

    private static func readUInt64LE(_ data: Data, offset: Int) -> UInt64 {
        let lo = UInt64(readUInt32LE(data, offset: offset))
        let hi = UInt64(readUInt32LE(data, offset: offset + 4))
        return lo | (hi << 32)
    }
}
