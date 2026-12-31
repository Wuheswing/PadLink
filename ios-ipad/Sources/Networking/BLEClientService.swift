import Foundation
import CoreBluetooth

final class BLEClientService: NSObject {
    private let serviceUUID = CBUUID(string: PadLinkConstants.bleServiceUUIDString)
    private let infoCharUUID = CBUUID(string: PadLinkConstants.bleHostInfoCharUUIDString)
    private let authCharUUID = CBUUID(string: PadLinkConstants.bleAuthCharUUIDString)
    private let inputCharUUID = CBUUID(string: PadLinkConstants.bleFastInputCharUUIDString)

    private var central: CBCentralManager!
    private var discoveredPeripherals: [UUID: CBPeripheral] = [:]
    private var connectedPeripheral: CBPeripheral?
    private var infoChar: CBCharacteristic?
    private var authChar: CBCharacteristic?
    private var inputChar: CBCharacteristic?

    private var pendingAuthSecret: String?
    private var pendingAuthMode: String = "pin"
    private var pendingClientId: String = ""
    private var pendingClientName: String = "iPad"
    private var isAuthenticated = false

    // Coalescing buffer for backpressured BLE WriteWithoutResponse
    private var queuedMoveDx: Int32 = 0
    private var queuedMoveDy: Int32 = 0
    private var queuedStylus: Data?
    private var queuedOther: [Data] = []

    var onStateText: ((String) -> Void)?
    var onHostInfo: ((UUID, HostInfoDTO) -> Void)?
    var onAuthResult: ((Result<(pairToken: String, hostName: String, deviceId: String, port: Int, ips: [String]), Error>) -> Void)?
    var onDisconnected: (() -> Void)?

    var isReadyForInput: Bool {
        connectedPeripheral != nil && inputChar != nil && isAuthenticated
    }

    override init() {
        super.init()
        central = CBCentralManager(delegate: self, queue: .main)
    }

    func startScanning() {
        guard central.state == .poweredOn else { return }
        central.scanForPeripherals(withServices: [serviceUUID], options: [CBCentralManagerScanOptionAllowDuplicatesKey: false])
    }

    func stopScanning() {
        if central.state == .poweredOn {
            central.stopScan()
        }
    }

    func connectAndAuth(peripheralId: UUID, clientId: String, clientName: String, mode: String, secret: String) {
        guard let peripheral = discoveredPeripherals[peripheralId] else {
            onAuthResult?(.failure(NSError(domain: "PadLinkBLE", code: -1, userInfo: [NSLocalizedDescriptionKey: "未找到对应蓝牙设备"])))
            return
        }
        pendingClientId = clientId
        pendingClientName = clientName
        pendingAuthMode = mode
        pendingAuthSecret = secret
        isAuthenticated = false
        connectedPeripheral = peripheral
        peripheral.delegate = self
        central.connect(peripheral, options: nil)
    }

    func disconnect() {
        if let p = connectedPeripheral {
            central.cancelPeripheralConnection(p)
        }
        connectedPeripheral = nil
        infoChar = nil
        authChar = nil
        inputChar = nil
        isAuthenticated = false
        queuedOther.removeAll()
        queuedMoveDx = 0
        queuedMoveDy = 0
        queuedStylus = nil
    }

    func sendInput(_ data: Data) {
        guard let p = connectedPeripheral, let ch = inputChar, isAuthenticated, !data.isEmpty else { return }

        if p.canSendWriteWithoutResponse {
            p.writeValue(data, for: ch, type: .withoutResponse)
            return
        }

        // Coalesce high-frequency mouse move and stylus packets to prevent BLE latency buildup
        let op = data[data.startIndex]
        if op == PadLinkConstants.opMouseMoveRel, data.count >= 6 {
            let dx = Int16(bitPattern: UInt16(data[data.startIndex + 1]) | (UInt16(data[data.startIndex + 2]) << 8))
            let dy = Int16(bitPattern: UInt16(data[data.startIndex + 3]) | (UInt16(data[data.startIndex + 4]) << 8))
            queuedMoveDx = max(-32767, min(32767, queuedMoveDx + Int32(dx)))
            queuedMoveDy = max(-32767, min(32767, queuedMoveDy + Int32(dy)))
        } else if op == PadLinkConstants.opStylusAbs, data.count >= 11 {
            let phase = data[data.startIndex + 9] & 0x03
            if phase == 1 || phase == 3 {
                // Never drop pen down/up transitions
                queuedOther.append(data)
            } else {
                queuedStylus = data
            }
        } else {
            if queuedOther.count < 32 {
                queuedOther.append(data)
            }
        }
    }

    private func flushQueuedPackets() {
        guard let p = connectedPeripheral, let ch = inputChar, isAuthenticated else { return }
        while p.canSendWriteWithoutResponse {
            if !queuedOther.isEmpty {
                let pkt = queuedOther.removeFirst()
                p.writeValue(pkt, for: ch, type: .withoutResponse)
            } else if queuedMoveDx != 0 || queuedMoveDy != 0 {
                let pkt = PadLinkBinaryCodec.encodeMouseMoveRel(dx: Int16(queuedMoveDx), dy: Int16(queuedMoveDy))
                queuedMoveDx = 0
                queuedMoveDy = 0
                p.writeValue(pkt, for: ch, type: .withoutResponse)
            } else if let stylus = queuedStylus {
                queuedStylus = nil
                p.writeValue(stylus, for: ch, type: .withoutResponse)
            } else {
                break
            }
        }
    }
}

extension BLEClientService: CBCentralManagerDelegate {
    func centralManagerDidUpdateState(_ central: CBCentralManager) {
        switch central.state {
        case .poweredOn:
            onStateText?("蓝牙已就绪")
            startScanning()
        case .poweredOff:
            onStateText?("蓝牙已关闭")
        case .unauthorized:
            onStateText?("请在设置中授予蓝牙权限")
        case .unsupported:
            onStateText?("当前设备不支持 BLE")
        default:
            onStateText?("蓝牙初始化中...")
        }
    }

    func centralManager(_ central: CBCentralManager, didDiscover peripheral: CBPeripheral, advertisementData: [String: Any], rssi RSSI: NSNumber) {
        discoveredPeripherals[peripheral.identifier] = peripheral
        // Automatically connect briefly to read HostInfo if we haven't connected yet
        if connectedPeripheral == nil {
            let name = (advertisementData[CBAdvertisementDataLocalNameKey] as? String) ?? peripheral.name ?? "PadLink PC"
            let dto = HostInfoDTO(deviceId: "BLE-\(peripheral.identifier.uuidString.prefix(6))", hostName: name, port: PadLinkConstants.defaultTcpPort, udpPort: nil, version: 1, ips: nil, endpoints: nil, relayEnabled: false, relayRoom: nil)
            onHostInfo?(peripheral.identifier, dto)
        }
    }

    func centralManager(_ central: CBCentralManager, didConnect peripheral: CBPeripheral) {
        peripheral.discoverServices([serviceUUID])
    }

    func centralManager(_ central: CBCentralManager, didFailToConnect peripheral: CBPeripheral, error: Error?) {
        onAuthResult?(.failure(error ?? NSError(domain: "PadLinkBLE", code: -2, userInfo: [NSLocalizedDescriptionKey: "蓝牙连接失败"])))
    }

    func centralManager(_ central: CBCentralManager, didDisconnectPeripheral peripheral: CBPeripheral, error: Error?) {
        let wasConnected = (peripheral.identifier == connectedPeripheral?.identifier)
        connectedPeripheral = nil
        infoChar = nil
        authChar = nil
        inputChar = nil
        isAuthenticated = false
        if wasConnected {
            onDisconnected?()
        }
    }
}

extension BLEClientService: CBPeripheralDelegate {
    func peripheral(_ peripheral: CBPeripheral, didDiscoverServices error: Error?) {
        guard let services = peripheral.services else { return }
        for svc in services where svc.uuid == serviceUUID {
            peripheral.discoverCharacteristics([infoCharUUID, authCharUUID, inputCharUUID], for: svc)
        }
    }

    func peripheral(_ peripheral: CBPeripheral, didDiscoverCharacteristicsFor service: CBService, error: Error?) {
        guard let chars = service.characteristics else { return }
        for ch in chars {
            switch ch.uuid {
            case infoCharUUID:
                infoChar = ch
                peripheral.readValue(for: ch)
            case authCharUUID:
                authChar = ch
                peripheral.setNotifyValue(true, for: ch)
                peripheral.readValue(for: ch)
            case inputCharUUID:
                inputChar = ch
            default:
                break
            }
        }
    }

    func peripheral(_ peripheral: CBPeripheral, didUpdateValueFor characteristic: CBCharacteristic, error: Error?) {
        guard error == nil, let data = characteristic.value, !data.isEmpty else { return }

        if characteristic.uuid == infoCharUUID {
            if let dto = try? JSONDecoder().decode(HostInfoDTO.self, from: data) {
                onHostInfo?(peripheral.identifier, dto)
            }
            return
        }

        if characteristic.uuid == authCharUUID {
            guard let obj = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
                  let type = obj["type"] as? String else { return }

            if type == "hello",
               let nonce = obj["nonce"] as? String,
               let secret = pendingAuthSecret {
                let proof = PadLinkBinaryCodec.authProof(nonce: nonce, clientId: pendingClientId, secret: secret)
                let req: [String: Any] = [
                    "type": "auth",
                    "clientId": pendingClientId,
                    "clientName": pendingClientName,
                    "mode": pendingAuthMode,
                    "proof": proof
                ]
                if let body = try? JSONSerialization.data(withJSONObject: req) {
                    peripheral.writeValue(body, for: characteristic, type: .withResponse)
                }
            } else if type == "auth_ok",
                      let token = obj["pairToken"] as? String,
                      let devId = obj["deviceId"] as? String,
                      let hName = obj["hostName"] as? String {
                let port = obj["port"] as? Int ?? PadLinkConstants.defaultTcpPort
                let ips = obj["ips"] as? [String] ?? []
                isAuthenticated = true
                onAuthResult?(.success((token, hName, devId, port, ips)))
            } else if type == "auth_err" {
                let reason = obj["reason"] as? String ?? "蓝牙配对失败"
                isAuthenticated = false
                onAuthResult?(.failure(NSError(domain: "PadLinkBLE", code: -3, userInfo: [NSLocalizedDescriptionKey: reason])))
            }
        }
    }

    func peripheral(_ peripheral: CBPeripheral, didWriteValueFor characteristic: CBCharacteristic, error: Error?) {
        // Fallback read in case BLE notification raced with auth processing
        if characteristic.uuid == authCharUUID && !isAuthenticated && error == nil {
            DispatchQueue.main.asyncAfter(deadline: .now() + 0.15) { [weak self] in
                guard let self, !self.isAuthenticated, let ch = self.authChar else { return }
                peripheral.readValue(for: ch)
            }
        }
    }

    func peripheralIsReady(toSendWriteWithoutResponse peripheral: CBPeripheral) {
        flushQueuedPackets()
    }
}
