import SwiftUI

struct ConnectionHubView: View {
    @EnvironmentObject var coordinator: ConnectionCoordinator
    @State private var showQRScanner = false
    @State private var showManualSheet = false
    @State private var manualTab = 0
    @State private var selectedHostForPin: DiscoveredHost?
    @State private var pinInput = ""
    @State private var preferBleOnly = false

    var body: some View {
        NavigationStack {
            ZStack {
                LinearGradient(
                    colors: [Color(red: 0.04, green: 0.06, blue: 0.12), Color(red: 0.07, green: 0.11, blue: 0.20)],
                    startPoint: .topLeading,
                    endPoint: .bottomTrailing
                )
                .ignoresSafeArea()

                ScrollView {
                    VStack(alignment: .leading, spacing: 24) {
                        headerSection
                        quickActionRow
                        if let banner = coordinator.statusBanner, coordinator.isConnecting {
                            HStack(spacing: 10) {
                                ProgressView().tint(.cyan)
                                Text(banner).font(.subheadline).foregroundStyle(.white)
                            }
                            .padding()
                            .frame(maxWidth: .infinity, alignment: .leading)
                            .background(.white.opacity(0.08), in: RoundedRectangle(cornerRadius: 14))
                        }
                        if let err = coordinator.lastError {
                            HStack(spacing: 10) {
                                Image(systemName: "exclamationmark.triangle.fill").foregroundStyle(.orange)
                                Text(err).font(.subheadline).foregroundStyle(.white)
                                Spacer()
                                Button("关闭") { coordinator.lastError = nil }.font(.caption).foregroundStyle(.cyan)
                            }
                            .padding()
                            .background(Color.orange.opacity(0.16), in: RoundedRectangle(cornerRadius: 14))
                        }
                        savedHostsSection
                        nearbyHostsSection
                        channelHintsSection
                    }
                    .padding(24)
                    .frame(maxWidth: 1040)
                    .frame(maxWidth: .infinity)
                }
            }
            .onAppear { coordinator.startDiscovery() }
            .onDisappear { coordinator.stopDiscovery() }
            .sheet(isPresented: $showQRScanner) {
                QRScannerSheet { raw in
                    showQRScanner = false
                    if let payload = PadLinkBinaryCodec.parsePairingURI(raw) {
                        coordinator.connect(with: payload)
                    } else {
                        coordinator.lastError = "未能识别有效的 PadLink 配对二维码"
                    }
                }
            }
            .sheet(isPresented: $showManualSheet) {
                ManualConnectSheet(initialTab: manualTab)
                    .environmentObject(coordinator)
            }
            .sheet(item: $selectedHostForPin) { host in
                pinPromptSheet(host: host)
            }
        }
    }

    private var headerSection: some View {
        HStack(alignment: .center) {
            VStack(alignment: .leading, spacing: 6) {
                Text("PadLink 灵控")
                    .font(.system(size: 32, weight: .bold))
                    .foregroundStyle(.white)
                HStack(spacing: 12) {
                    Label(coordinator.bleStatusText, systemImage: "dot.radiowaves.left.and.right")
                        .font(.caption)
                        .foregroundStyle(.cyan)
                    Text("·").foregroundStyle(.secondary)
                    Text("支持蓝牙 / Wi-Fi / USB / 热点 / Tailscale / 跨网中继")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                }
            }
            Spacer()
            Button {
                coordinator.refreshDiscovery()
            } label: {
                Label("刷新扫描", systemImage: "arrow.clockwise")
                    .font(.subheadline.weight(.medium))
                    .padding(.horizontal, 14)
                    .padding(.vertical, 9)
                    .background(.white.opacity(0.1), in: Capsule())
                    .foregroundStyle(.white)
            }
        }
    }

    private var quickActionRow: some View {
        LazyVGrid(columns: [GridItem(.adaptive(minimum: 220), spacing: 14)], spacing: 14) {
            actionCard(title: "扫码一键秒连", subtitle: "扫描电脑托盘二维码自动配对", icon: "qrcode.viewfinder", accent: .cyan) {
                showQRScanner = true
            }
            actionCard(title: "IP / Tailscale 直连", subtitle: "热点、USB 共享或虚拟局域网", icon: "network", accent: .blue) {
                manualTab = 0
                showManualSheet = true
            }
            actionCard(title: "异地跨网中继", subtitle: "无公网 IP 也可通过 Relay 控屏", icon: "cloud.fill", accent: .mint) {
                manualTab = 1
                showManualSheet = true
            }
        }
    }

    private func actionCard(title: String, subtitle: String, icon: String, accent: Color, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            HStack(spacing: 14) {
                Image(systemName: icon)
                    .font(.title2)
                    .foregroundStyle(accent)
                    .frame(width: 46, height: 46)
                    .background(accent.opacity(0.15), in: RoundedRectangle(cornerRadius: 12))
                VStack(alignment: .leading, spacing: 4) {
                    Text(title).font(.headline).foregroundStyle(.white)
                    Text(subtitle).font(.caption).foregroundStyle(.secondary).lineLimit(2)
                }
                Spacer()
            }
            .padding(16)
            .background(.white.opacity(0.06), in: RoundedRectangle(cornerRadius: 16))
            .overlay(RoundedRectangle(cornerRadius: 16).stroke(.white.opacity(0.09), lineWidth: 1))
        }
        .buttonStyle(.plain)
    }

    @ViewBuilder
    private var savedHostsSection: some View {
        if !coordinator.savedHosts.isEmpty {
            VStack(alignment: .leading, spacing: 12) {
                Text("已配对电脑").font(.title3.bold()).foregroundStyle(.white)
                LazyVGrid(columns: [GridItem(.adaptive(minimum: 280), spacing: 14)], spacing: 14) {
                    ForEach(coordinator.savedHosts) { saved in
                        VStack(alignment: .leading, spacing: 10) {
                            HStack {
                                Image(systemName: "desktopcomputer").foregroundStyle(.cyan).font(.title3)
                                VStack(alignment: .leading, spacing: 2) {
                                    Text(saved.hostName).font(.headline).foregroundStyle(.white)
                                    Text(saved.deviceId).font(.caption.monospaced()).foregroundStyle(.secondary)
                                }
                                Spacer()
                                Menu {
                                    Button(role: .destructive) {
                                        coordinator.removeSavedHost(saved.deviceId)
                                    } label: {
                                        Label("删除配对记录", systemImage: "trash")
                                    }
                                } label: {
                                    Image(systemName: "ellipsis.circle").foregroundStyle(.secondary)
                                }
                            }
                            Text(saved.lastKnownIps.joined(separator: "  ·  "))
                                .font(.caption2.monospaced())
                                .foregroundStyle(.secondary)
                                .lineLimit(1)
                            Button {
                                coordinator.connect(saved: saved)
                            } label: {
                                Text("免密快速重连")
                                    .font(.subheadline.weight(.semibold))
                                    .frame(maxWidth: .infinity)
                                    .padding(.vertical, 9)
                                    .background(Color.cyan, in: RoundedRectangle(cornerRadius: 10))
                                    .foregroundStyle(Color(red: 0.04, green: 0.06, blue: 0.12))
                            }
                        }
                        .padding(16)
                        .background(.white.opacity(0.06), in: RoundedRectangle(cornerRadius: 16))
                        .overlay(RoundedRectangle(cornerRadius: 16).stroke(.white.opacity(0.1), lineWidth: 1))
                    }
                }
            }
        }
    }

    private var nearbyHostsSection: some View {
        VStack(alignment: .leading, spacing: 12) {
            HStack {
                Text("附近的电脑 (局域网 / 热点 / USB / 蓝牙)")
                    .font(.title3.bold())
                    .foregroundStyle(.white)
                Spacer()
                if coordinator.discoveredHosts.isEmpty {
                    ProgressView().scaleEffect(0.8).tint(.secondary)
                }
            }

            if coordinator.discoveredHosts.isEmpty {
                VStack(spacing: 10) {
                    Image(systemName: "wave.3.right.circle")
                        .font(.system(size: 36))
                        .foregroundStyle(.secondary)
                    Text("正在搜索运行 PadLinkHost.exe 的电脑…")
                        .font(.subheadline)
                        .foregroundStyle(.secondary)
                    Text("也可直接点击上方「扫码一键秒连」或检查 iPad 与电脑是否处于同一网络/热点或开启蓝牙")
                        .font(.caption)
                        .foregroundStyle(.secondary.opacity(0.8))
                        .multilineTextAlignment(.center)
                }
                .frame(maxWidth: .infinity)
                .padding(32)
                .background(.white.opacity(0.04), in: RoundedRectangle(cornerRadius: 16))
            } else {
                LazyVGrid(columns: [GridItem(.adaptive(minimum: 300), spacing: 14)], spacing: 14) {
                    ForEach(coordinator.discoveredHosts) { host in
                        hostCard(host)
                    }
                }
            }
        }
    }

    private func hostCard(_ host: DiscoveredHost) -> some View {
        VStack(alignment: .leading, spacing: 12) {
            HStack {
                Image(systemName: "laptopcomputer")
                    .font(.title2)
                    .foregroundStyle(.cyan)
                VStack(alignment: .leading, spacing: 2) {
                    Text(host.hostName).font(.headline).foregroundStyle(.white)
                    Text("ID: \(host.deviceId)").font(.caption.monospaced()).foregroundStyle(.secondary)
                }
                Spacer()
            }

            // Channel pills
            ScrollView(.horizontal, showsIndicators: false) {
                HStack(spacing: 6) {
                    ForEach(Array(host.availableTransports).sorted { $0.priority < $1.priority }) { kind in
                        Label(kind.displayName, systemImage: kind.systemImage)
                            .font(.caption2.weight(.medium))
                            .padding(.horizontal, 8)
                            .padding(.vertical, 4)
                            .background(kind == .ble ? Color.purple.opacity(0.25) : Color.cyan.opacity(0.18), in: Capsule())
                            .foregroundStyle(kind == .ble ? .purple : .cyan)
                    }
                }
            }

            HStack(spacing: 10) {
                if !host.ips.isEmpty {
                    Button {
                        preferBleOnly = false
                        pinInput = ""
                        selectedHostForPin = host
                    } label: {
                        Text("高速连接 (画面+控制)")
                            .font(.subheadline.weight(.semibold))
                            .frame(maxWidth: .infinity)
                            .padding(.vertical, 9)
                            .background(Color.cyan, in: RoundedRectangle(cornerRadius: 10))
                            .foregroundStyle(Color(red: 0.04, green: 0.06, blue: 0.12))
                    }
                }
                if host.blePeripheralId != nil {
                    Button {
                        preferBleOnly = true
                        pinInput = ""
                        selectedHostForPin = host
                    } label: {
                        Label("纯蓝牙", systemImage: "dot.radiowaves.left.and.right")
                            .font(.subheadline.weight(.medium))
                            .padding(.horizontal, 12)
                            .padding(.vertical, 9)
                            .background(Color.purple.opacity(0.28), in: RoundedRectangle(cornerRadius: 10))
                            .foregroundStyle(.white)
                    }
                }
            }
        }
        .padding(16)
        .background(.white.opacity(0.06), in: RoundedRectangle(cornerRadius: 16))
        .overlay(RoundedRectangle(cornerRadius: 16).stroke(.white.opacity(0.1), lineWidth: 1))
    }

    private var channelHintsSection: some View {
        VStack(alignment: .leading, spacing: 8) {
            Text("多通道切换说明").font(.subheadline.bold()).foregroundStyle(.secondary)
            Text("• 同一 Wi-Fi / 热点 / USB 有线共享：自动优先低延迟通道，支持实时画面同屏 + 触控板 + Apple Pencil Windows Ink 压感数位板。\n• 纯蓝牙 BLE：无路由器/无热点时自动接管，提供无线触控板、全键盘、快捷键及 60Hz+ 压感数位板控制。\n• 异地跨网：填写 Tailscale 虚拟 IP 或自建 padlink-relay 中继地址，即可随时随地远程控屏。")
                .font(.caption)
                .foregroundStyle(.secondary.opacity(0.85))
                .lineSpacing(4)
        }
        .padding(16)
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(.white.opacity(0.03), in: RoundedRectangle(cornerRadius: 14))
    }

    private func pinPromptSheet(host: DiscoveredHost) -> some View {
        NavigationStack {
            VStack(spacing: 20) {
                Text("连接到 \(host.hostName)")
                    .font(.title3.bold())
                Text(preferBleOnly ? "纯蓝牙模式：无线触控板、键盘与压感数位板" : "请输入电脑端显示的 6 位安全配对码 (PIN)")
                    .font(.subheadline)
                    .foregroundStyle(.secondary)
                TextField("例如 482910", text: $pinInput)
                    .keyboardType(.numberPad)
                    .multilineTextAlignment(.center)
                    .font(.system(size: 32, weight: .bold, design: .monospaced))
                    .padding()
                    .background(.white.opacity(0.08), in: RoundedRectangle(cornerRadius: 14))
                    .frame(maxWidth: 260)
                Button {
                    let clean = pinInput.trimmingCharacters(in: .whitespacesAndNewlines)
                    selectedHostForPin = nil
                    coordinator.connect(host: host, pin: clean, preferBleOnly: preferBleOnly)
                } label: {
                    Text("确认配对")
                        .font(.headline)
                        .frame(maxWidth: 260)
                        .padding(.vertical, 12)
                        .background(pinInput.count == 6 ? Color.cyan : Color.gray.opacity(0.4), in: RoundedRectangle(cornerRadius: 12))
                        .foregroundStyle(.black)
                }
                .disabled(pinInput.count != 6)
                Spacer()
            }
            .padding(28)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) {
                    Button("取消") { selectedHostForPin = nil }
                }
            }
        }
        .presentationDetents([.medium])
    }
}
