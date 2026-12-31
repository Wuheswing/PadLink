import Foundation
import Network
import Darwin

final class BonjourAndUDPDiscovery {
    private var browser: NWBrowser?
    private let queue = DispatchQueue(label: "com.padlink.discovery")
    private var udpTimer: DispatchSourceTimer?
    private var udpSocket: Int32 = -1
    private var isRunning = false

    var onHostDiscovered: ((HostInfoDTO) -> Void)?

    func start() {
        guard !isRunning else { return }
        isRunning = true
        startBonjour()
        startUDPProbe()
    }

    func stop() {
        isRunning = false
        browser?.cancel()
        browser = nil
        udpTimer?.cancel()
        udpTimer = nil
        if udpSocket >= 0 {
            close(udpSocket)
            udpSocket = -1
        }
    }

    func triggerImmediateProbe() {
        queue.async { [weak self] in
            self?.sendBroadcastProbes()
        }
    }

    private func startBonjour() {
        let params = NWParameters()
        params.includePeerToPeer = true
        let desc = NWBrowser.Descriptor.bonjour(type: PadLinkConstants.bonjourServiceType, domain: nil)
        let nwBrowser = NWBrowser(for: desc, using: params)
        nwBrowser.browseResultsChangedHandler = { [weak self] results, _ in
            guard let self else { return }
            for res in results {
                self.resolveBonjourEndpoint(res.endpoint)
            }
        }
        nwBrowser.start(queue: queue)
        self.browser = nwBrowser
    }

    private func resolveBonjourEndpoint(_ endpoint: NWEndpoint) {
        let conn = NWConnection(to: endpoint, using: .tcp)
        conn.stateUpdateHandler = { [weak self] state in
            switch state {
            case .ready:
                if let inner = conn.currentPath?.remoteEndpoint,
                   case let .hostPort(host, port) = inner {
                    let ipStr = Self.cleanHostString("\(host)")
                    let p = Int(port.rawValue)
                    self?.fetchHostInfo(ip: ipStr, port: p)
                }
                conn.cancel()
            case .failed, .cancelled:
                conn.cancel()
            default:
                break
            }
        }
        conn.start(queue: queue)
    }

    private func fetchHostInfo(ip: String, port: Int) {
        guard let url = URL(string: "http://\(ip):\(port)/api/info") else { return }
        var req = URLRequest(url: url, timeoutInterval: 2.0)
        req.httpMethod = "GET"
        URLSession.shared.dataTask(with: req) { [weak self] data, _, _ in
            guard let data, let dto = try? JSONDecoder().decode(HostInfoDTO.self, from: data) else { return }
            self?.onHostDiscovered?(dto)
        }.resume()
    }

    private func startUDPProbe() {
        let fd = socket(AF_INET, SOCK_DGRAM, IPPROTO_UDP)
        guard fd >= 0 else { return }
        var reuse: Int32 = 1
        setsockopt(fd, SOL_SOCKET, SO_REUSEADDR, &reuse, socklen_t(MemoryLayout<Int32>.size))
        var broadcast: Int32 = 1
        setsockopt(fd, SOL_SOCKET, SO_BROADCAST, &broadcast, socklen_t(MemoryLayout<Int32>.size))

        var bindAddr = sockaddr_in()
        bindAddr.sin_len = UInt8(MemoryLayout<sockaddr_in>.size)
        bindAddr.sin_family = sa_family_t(AF_INET)
        bindAddr.sin_port = UInt16(PadLinkConstants.defaultUdpPort).bigEndian
        bindAddr.sin_addr = in_addr(s_addr: INADDR_ANY)
        let bindRes = withUnsafePointer(to: &bindAddr) {
            $0.withMemoryRebound(to: sockaddr.self, capacity: 1) {
                bind(fd, $0, socklen_t(MemoryLayout<sockaddr_in>.size))
            }
        }
        if bindRes < 0 {
            // Fall back to ephemeral port if 9871 is unavailable
            bindAddr.sin_port = 0
            _ = withUnsafePointer(to: &bindAddr) {
                $0.withMemoryRebound(to: sockaddr.self, capacity: 1) {
                    bind(fd, $0, socklen_t(MemoryLayout<sockaddr_in>.size))
                }
            }
        }

        self.udpSocket = fd

        // Background receive loop
        DispatchQueue.global(qos: .utility).async { [weak self] in
            var buf = [UInt8](repeating: 0, count: 4096)
            while let self, self.isRunning, self.udpSocket >= 0 {
                var from = sockaddr_in()
                var fromLen = socklen_t(MemoryLayout<sockaddr_in>.size)
                let n = withUnsafeMutablePointer(to: &from) {
                    $0.withMemoryRebound(to: sockaddr.self, capacity: 1) {
                        recvfrom(self.udpSocket, &buf, buf.count, 0, $0, &fromLen)
                    }
                }
                if n > 0 {
                    let data = Data(buf.prefix(n))
                    if let dto = try? JSONDecoder().decode(HostInfoDTO.self, from: data) {
                        self.onHostDiscovered?(dto)
                    }
                } else {
                    break
                }
            }
        }

        // Periodic probe timer
        let timer = DispatchSource.makeTimerSource(queue: queue)
        timer.schedule(deadline: .now(), repeating: 3.0)
        timer.setEventHandler { [weak self] in
            self?.sendBroadcastProbes()
        }
        timer.resume()
        self.udpTimer = timer
    }

    private func sendBroadcastProbes() {
        guard udpSocket >= 0 else { return }
        let payload = Array(PadLinkConstants.discoveryProbe.utf8)
        var targets = Set<String>(["255.255.255.255"])

        // Add directed subnet broadcasts for Wi-Fi / Personal Hotspot / USB tethering interfaces
        var ifaddr: UnsafeMutablePointer<ifaddrs>?
        if getifaddrs(&ifaddr) == 0, let first = ifaddr {
            defer { freeifaddrs(ifaddr) }
            var ptr: UnsafeMutablePointer<ifaddrs>? = first
            while let cur = ptr {
                defer { ptr = cur.pointee.ifa_next }
                guard let addrPtr = cur.pointee.ifa_addr, addrPtr.pointee.sa_family == UInt8(AF_INET) else { continue }
                guard let maskPtr = cur.pointee.ifa_netmask else { continue }
                let flags = Int32(cur.pointee.ifa_flags)
                if (flags & IFF_UP) == 0 || (flags & IFF_LOOPBACK) != 0 { continue }

                let ip = addrPtr.withMemoryRebound(to: sockaddr_in.self, capacity: 1) { $0.pointee.sin_addr.s_addr }
                let mask = maskPtr.withMemoryRebound(to: sockaddr_in.self, capacity: 1) { $0.pointee.sin_addr.s_addr }
                let bcast = ip | (~mask)
                var inAddr = in_addr(s_addr: bcast)
                var cstr = [CChar](repeating: 0, count: Int(INET_ADDRSTRLEN))
                if inet_ntop(AF_INET, &inAddr, &cstr, socklen_t(INET_ADDRSTRLEN)) != nil {
                    let s = String(cString: cstr)
                    if !s.isEmpty { targets.insert(s) }
                }
            }
        }

        for ipStr in targets {
            var addr = sockaddr_in()
            addr.sin_len = UInt8(MemoryLayout<sockaddr_in>.size)
            addr.sin_family = sa_family_t(AF_INET)
            addr.sin_port = UInt16(PadLinkConstants.defaultUdpPort).bigEndian
            guard inet_pton(AF_INET, ipStr, &addr.sin_addr) == 1 else { continue }
            _ = withUnsafePointer(to: &addr) {
                $0.withMemoryRebound(to: sockaddr.self, capacity: 1) {
                    sendto(udpSocket, payload, payload.count, 0, $0, socklen_t(MemoryLayout<sockaddr_in>.size))
                }
            }
        }
    }

    private static func cleanHostString(_ raw: String) -> String {
        if let pct = raw.firstIndex(of: "%") {
            return String(raw[..<pct])
        }
        return raw
    }
}
