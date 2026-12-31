import Foundation

@main
struct ProtocolSelfTest {
    static func main() {
        // 1. Must match Windows PadLinkHost.exe --self-test HMAC_VECTOR byte-for-byte
        let expectedHmac = "8f47e47ea33a9fc3b9d8e77bf47d8c6de9cfa9edacc9f5a67f19f2c46e5199c8"
        let actualHmac = PadLinkBinaryCodec.authProof(
            nonce: "0102030405060708090a0b0c0d0e0f10",
            clientId: "ipad-test-01",
            secret: "123456"
        )
        assertEqual(actualHmac, expectedHmac, "HMAC-SHA256 vector mismatch")

        // 2. 11-byte Apple Pencil / Stylus packet layout (fits inside single BLE ATT write)
        let stylus = PadLinkBinaryCodec.encodeStylus(
            normX: 0.5,
            normY: 0.25,
            pressure: 820,
            tiltX: 15,
            tiltY: -22,
            phase: 2,
            isEraser: false,
            isBarrel: false,
            useWindowsInk: true
        )
        assertEqual(stylus.count, 11, "Stylus packet must be 11 bytes")
        assertEqual(stylus[0], 0x06, "Stylus opcode must be 0x06")
        assertEqual(stylus[5], UInt8(820 & 0xFF), "Pressure low byte")
        assertEqual(stylus[6], UInt8((820 >> 8) & 0xFF), "Pressure high byte")
        assertEqual(Int8(bitPattern: stylus[7]), 15, "TiltX")
        assertEqual(Int8(bitPattern: stylus[8]), -22, "TiltY")
        assertEqual(stylus[9], 0x12, "Stylus flags (ContactMove + UseWindowsInk)")

        // 3. Unicode UTF-8 packet encoding
        let uni = PadLinkBinaryCodec.encodeUnicodeText("你好PadLink")
        let expectedUtf8 = Data("你好PadLink".utf8)
        assertEqual(uni.count, 3 + expectedUtf8.count, "Unicode packet size")
        assertEqual(uni[0], 0x05, "Unicode opcode")

        // 4. Pairing URI parser
        let uri = "padlink://pair?id=PL-TEST01&name=Work%20PC&port=9870&pin=123456&ips=192.168.1.10,172.20.10.2&relay=wss%3A%2F%2Frelay.example.com&room=PL-TEST01"
        guard let parsed = PadLinkBinaryCodec.parsePairingURI(uri) else {
            fatalError("Failed to parse pairing URI")
        }
        assertEqual(parsed.deviceId, "PL-TEST01", "deviceId")
        assertEqual(parsed.hostName, "Work PC", "hostName")
        assertEqual(parsed.port, 9870, "port")
        assertEqual(parsed.pin, "123456", "pin")
        assertEqual(parsed.ips.count, 2, "ips count")
        assertEqual(parsed.relayUrl ?? "", "wss://relay.example.com", "relayUrl")

        // 5. Video frame decoder (header 16 bytes + JPEG marker)
        var raw = Data(repeating: 0, count: 20)
        raw[0] = 0x10
        raw[1] = 7 // seq=7 LE
        raw[5] = 1 // monitorIdx=1
        raw[10] = 0x80; raw[11] = 0x07 // width 1920
        raw[12] = 0x38; raw[13] = 0x04 // height 1080
        raw[14] = 1 // cursorVisible
        raw[16] = 0xFF; raw[17] = 0xD8; raw[18] = 0xFF; raw[19] = 0xD9
        guard let frame = PadLinkBinaryCodec.decodeVideoFrame(raw) else {
            fatalError("Failed to decode video frame")
        }
        assertEqual(frame.frameSeq, 7, "frameSeq")
        assertEqual(frame.monitorIdx, 1, "monitorIdx")
        assertEqual(frame.width, 1920, "width")
        assertEqual(frame.height, 1080, "height")
        assertEqual(frame.cursorVisible, true, "cursorVisible")
        assertEqual(frame.jpegData.count, 4, "jpegData size")

        // 6. Relay URL builder
        guard let rUrl = PadLinkBinaryCodec.buildRelayClientURL(base: "https://relay.example.com", room: "PL-ABC123", key: "sec") else {
            fatalError("Relay URL build failed")
        }
        assertEqual(rUrl.scheme ?? "", "wss", "relay scheme")
        print("SWIFT_PROTOCOL_SELFTEST_PASS")
    }

    private static func assertEqual<T: Equatable>(_ actual: T, _ expected: T, _ msg: String) {
        if actual != expected {
            fatalError("\(msg): expected=\(expected) actual=\(actual)")
        }
    }
}
