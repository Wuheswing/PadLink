import Foundation
import UIKit

final class WebSocketTransport {
    struct ConnectedInfo {
        let transport: TransportKind
        let endpointURL: URL
        let pairToken: String
        let deviceId: String
        let hostName: String
        let port: Int
        let ips: [String]
        let monitors: [MonitorInfo]
    }

    private let session: URLSession
    private var task: URLSessionWebSocketTask?
    private var pingTimer: Timer?
    private let decodeQueue = DispatchQueue(label: "com.padlink.frameDecode", qos: .userInteractive)
    private var isClosed = false
    private var frameCounter = 0
    private var fpsWindowStart = CACurrentMediaTime()

    private(set) var activeTransport: TransportKind = .lanWiFi
    private(set) var isAuthenticated = false

    var onVideoFrame: ((CGImage, VideoFramePacket) -> Void)?
    var onMonitorsUpdated: (([MonitorInfo], Int) -> Void)?
    var onStatsUpdated: ((Int, Int) -> Void)? // (rttMs, fps)
    var onDisconnected: ((String?) -> Void)?

    private var lastRttMs = 0
    private var lastFps = 0

    init() {
        let cfg = URLSessionConfiguration.default
        cfg.timeoutIntervalForRequest = 8
        cfg.waitsForConnectivity = false
        self.session = URLSession(configuration: cfg)
    }

    func connectAndAuthenticate(
        url: URL,
        transport: TransportKind,
        clientId: String,
        clientName: String,
        mode: String,
        secret: String,
        completion: @escaping (Result<ConnectedInfo, Error>) -> Void
    ) {
        disconnect(notify: false)
        isClosed = false
        isAuthenticated = false
        activeTransport = transport

        let wsTask = session.webSocketTask(with: url)
        self.task = wsTask
        wsTask.resume()

        var finished = false
        let finishOnce: (Result<ConnectedInfo, Error>) -> Void = { result in
            guard !finished else { return }
            finished = true
            DispatchQueue.main.async {
                completion(result)
            }
        }

        // Handshake timeout
        DispatchQueue.global().asyncAfter(deadline: .now() + 7.5) { [weak self] in
            guard !finished else { return }
            self?.disconnect(notify: false)
            finishOnce(.failure(NSError(domain: "PadLinkWS", code: -10, userInfo: [NSLocalizedDescriptionKey: "连接超时 (\(transport.displayName))"])))
        }

        receiveLoop(
            wsTask: wsTask,
            clientId: clientId,
            clientName: clientName,
            mode: mode,
            secret: secret,
            transport: transport,
            url: url,
            onAuthFinished: finishOnce
        )
    }

    private func receiveLoop(
        wsTask: URLSessionWebSocketTask,
        clientId: String,
        clientName: String,
        mode: String,
        secret: String,
        transport: TransportKind,
        url: URL,
        onAuthFinished: @escaping (Result<ConnectedInfo, Error>) -> Void
    ) {
        wsTask.receive { [weak self] result in
            guard let self, !self.isClosed, self.task === wsTask else { return }

            switch result {
            case .failure(let err):
                if !self.isAuthenticated {
                    onAuthFinished(.failure(err))
                } else {
                    self.handleDrop(reason: err.localizedDescription)
                }
                return

            case .success(let message):
                switch message {
                case .string(let text):
                    self.handleText(
                        text,
                        wsTask: wsTask,
                        clientId: clientId,
                        clientName: clientName,
                        mode: mode,
                        secret: secret,
                        transport: transport,
                        url: url,
                        onAuthFinished: onAuthFinished
                    )
                case .data(let data):
                    self.handleBinary(data)
                @unknown default:
                    break
                }

                self.receiveLoop(
                    wsTask: wsTask,
                    clientId: clientId,
                    clientName: clientName,
                    mode: mode,
                    secret: secret,
                    transport: transport,
                    url: url,
                    onAuthFinished: onAuthFinished
                )
            }
        }
    }

    private func handleText(
        _ text: String,
        wsTask: URLSessionWebSocketTask,
        clientId: String,
        clientName: String,
        mode: String,
        secret: String,
        transport: TransportKind,
        url: URL,
        onAuthFinished: @escaping (Result<ConnectedInfo, Error>) -> Void
    ) {
        guard let data = text.data(using: .utf8),
              let obj = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
              let type = obj["type"] as? String else {
            return
        }

        if type == "hello", let nonce = obj["nonce"] as? String {
            let proof = PadLinkBinaryCodec.authProof(nonce: nonce, clientId: clientId, secret: secret)
            let req: [String: Any] = [
                "type": "auth",
                "clientId": clientId,
                "clientName": clientName,
                "mode": mode,
                "proof": proof
            ]
            if let body = try? JSONSerialization.data(withJSONObject: req),
               let jsonStr = String(data: body, encoding: .utf8) {
                wsTask.send(.string(jsonStr)) { _ in }
            }
        } else if type == "auth_ok",
                  let token = obj["pairToken"] as? String,
                  let devId = obj["deviceId"] as? String,
                  let hName = obj["hostName"] as? String {
            let port = obj["port"] as? Int ?? PadLinkConstants.defaultTcpPort
            let ips = obj["ips"] as? [String] ?? []
            let mons = Self.parseMonitors(obj["monitors"])
            isAuthenticated = true
            startPingTimer()
            onAuthFinished(.success(ConnectedInfo(
                transport: transport,
                endpointURL: url,
                pairToken: token,
                deviceId: devId,
                hostName: hName,
                port: port,
                ips: ips,
                monitors: mons
            )))
        } else if type == "auth_err" {
            let reason = obj["reason"] as? String ?? "认证失败"
            onAuthFinished(.failure(NSError(domain: "PadLinkWS", code: -11, userInfo: [NSLocalizedDescriptionKey: reason])))
        } else if type == "monitors" {
            let mons = Self.parseMonitors(obj["monitors"])
            let active = obj["activeMonitor"] as? Int ?? 0
            DispatchQueue.main.async { [weak self] in
                self?.onMonitorsUpdated?(mons, active)
            }
        }
    }

    private func handleBinary(_ data: Data) {
        guard !data.isEmpty else { return }
        let op = data[data.startIndex]
        if op == PadLinkConstants.opPong, let ts = PadLinkBinaryCodec.decodePong(data) {
            let now = UInt64(Date().timeIntervalSince1970 * 1000.0)
            let rtt = now >= ts ? Int(min(9999, now - ts)) : 0
            lastRttMs = rtt
            DispatchQueue.main.async { [weak self] in
                guard let self else { return }
                self.onStatsUpdated?(self.lastRttMs, self.lastFps)
            }
            return
        }

        if op == PadLinkConstants.opVideoFrame, let pkt = PadLinkBinaryCodec.decodeVideoFrame(data) {
            // Immediate ACK to release host 2-frame window
            sendBinary(PadLinkBinaryCodec.encodeFrameAck(frameSeq: pkt.frameSeq))

            decodeQueue.async { [weak self] in
                guard let self, let image = UIImage(data: pkt.jpegData)?.cgImage else { return }
                self.frameCounter += 1
                let now = CACurrentMediaTime()
                if now - self.fpsWindowStart >= 1.0 {
                    self.lastFps = self.frameCounter
                    self.frameCounter = 0
                    self.fpsWindowStart = now
                    let rtt = self.lastRttMs
                    let fps = self.lastFps
                    DispatchQueue.main.async {
                        self.onStatsUpdated?(rtt, fps)
                    }
                }
                DispatchQueue.main.async {
                    self.onVideoFrame?(image, pkt)
                }
            }
        }
    }

    func sendStreamConfig(enabled: Bool, monitor: Int, preset: StreamQualityPreset) {
        let obj: [String: Any] = [
            "type": "stream_cfg",
            "enabled": enabled,
            "monitor": monitor,
            "fps": preset.fps,
            "quality": preset.quality,
            "maxWidth": preset.maxWidth
        ]
        if let body = try? JSONSerialization.data(withJSONObject: obj),
           let s = String(data: body, encoding: .utf8) {
            task?.send(.string(s)) { _ in }
        }
    }

    func sendBinary(_ data: Data) {
        guard !isClosed, let t = task else { return }
        t.send(.data(data)) { _ in }
    }

    private func startPingTimer() {
        DispatchQueue.main.async { [weak self] in
            self?.pingTimer?.invalidate()
            self?.pingTimer = Timer.scheduledTimer(withTimeInterval: 1.5, repeats: true) { [weak self] _ in
                guard let self, !self.isClosed else { return }
                let ts = UInt64(Date().timeIntervalSince1970 * 1000.0)
                self.sendBinary(PadLinkBinaryCodec.encodePing(clientTsMs: ts))
            }
        }
    }

    private func handleDrop(reason: String?) {
        guard !isClosed else { return }
        isClosed = true
        isAuthenticated = false
        DispatchQueue.main.async { [weak self] in
            self?.pingTimer?.invalidate()
            self?.pingTimer = nil
            self?.task = nil
            self?.onDisconnected?(reason)
        }
    }

    func disconnect(notify: Bool = true) {
        if isClosed && task == nil { return }
        isClosed = true
        isAuthenticated = false
        DispatchQueue.main.async { [weak self] in
            self?.pingTimer?.invalidate()
            self?.pingTimer = nil
        }
        task?.cancel(with: .normalClosure, reason: nil)
        task = nil
        if notify {
            DispatchQueue.main.async { [weak self] in
                self?.onDisconnected?(nil)
            }
        }
    }

    private static func parseMonitors(_ raw: Any?) -> [MonitorInfo] {
        guard let arr = raw as? [[String: Any]] else { return [] }
        return arr.compactMap { d in
            guard let idx = d["index"] as? Int,
                  let w = d["width"] as? Int,
                  let h = d["height"] as? Int else { return nil }
            let name = d["name"] as? String ?? "Display \(idx + 1)"
            let primary = d["primary"] as? Bool ?? (idx == 0)
            return MonitorInfo(index: idx, name: name, width: w, height: h, primary: primary)
        }
    }
}
