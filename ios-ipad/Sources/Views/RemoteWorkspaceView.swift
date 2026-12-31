import SwiftUI

struct RemoteWorkspaceView: View {
    @EnvironmentObject var coordinator: ConnectionCoordinator
    @State private var showKeyboardBar = false
    @State private var hudExpanded = true
    @State private var desktopSubMode: DesktopTouchSubMode = .directTouch

    var body: some View {
        ZStack {
            Color(red: 0.04, green: 0.06, blue: 0.11).ignoresSafeArea()

            VStack(spacing: 0) {
                if hudExpanded {
                    topHUD
                        .padding(.horizontal, 12)
                        .padding(.top, 8)
                        .padding(.bottom, 6)
                }

                if let banner = coordinator.statusBanner {
                    HStack(spacing: 10) {
                        Image(systemName: "info.circle.fill").foregroundStyle(.cyan)
                        Text(banner).font(.caption).foregroundStyle(.white)
                        Spacer()
                        if coordinator.canUpgradeToNetworkVideo {
                            Button("切换到高速画面") {
                                coordinator.upgradeToNetworkVideo()
                            }
                            .font(.caption.weight(.semibold))
                            .padding(.horizontal, 10)
                            .padding(.vertical, 4)
                            .background(Color.cyan, in: Capsule())
                            .foregroundStyle(.black)
                        }
                        Button { coordinator.statusBanner = nil } label: {
                            Image(systemName: "xmark").font(.caption).foregroundStyle(.secondary)
                        }
                    }
                    .padding(.horizontal, 14)
                    .padding(.vertical, 7)
                    .background(.white.opacity(0.08))
                }

                Group {
                    switch coordinator.activeWorkspaceMode {
                    case .remoteDesktop:
                        DesktopCanvasView(
                            image: coordinator.latestFrameImage,
                            cursorNorm: coordinator.latestCursorNorm,
                            cursorVisible: coordinator.latestCursorVisible,
                            touchSubMode: desktopSubMode,
                            onSendInput: { coordinator.sendInput($0) }
                        )
                    case .trackpad:
                        MultiTouchTrackpadView(onSendInput: { coordinator.sendInput($0) })
                    case .pencilTablet:
                        let mon = coordinator.monitors.first(where: { $0.index == coordinator.activeMonitorIndex })
                        PencilTabletView(activeMonitor: mon, onSendInput: { coordinator.sendInput($0) })
                    }
                }
                .frame(maxWidth: .infinity, maxHeight: .infinity)

                if showKeyboardBar {
                    FullKeyboardAndMacroBar(onSendInput: { coordinator.sendInput($0) })
                        .padding(.horizontal, 10)
                        .padding(.bottom, 8)
                        .transition(.move(edge: .bottom).combined(with: .opacity))
                } else {
                    HardwareKeyboardCaptureView(mapCmdToCtrl: true, onSendInput: { coordinator.sendInput($0) })
                        .frame(width: 0, height: 0)
                }
            }

            if !hudExpanded {
                VStack {
                    HStack {
                        Spacer()
                        Button {
                            withAnimation { hudExpanded = true }
                        } label: {
                            HStack(spacing: 6) {
                                Image(systemName: coordinator.activeTransport.systemImage)
                                Text(coordinator.activeTransport.supportsVideo ? "\(coordinator.fps) FPS" : "BLE")
                                Image(systemName: "chevron.down")
                            }
                            .font(.caption.weight(.semibold))
                            .padding(.horizontal, 12)
                            .padding(.vertical, 7)
                            .background(.ultraThinMaterial, in: Capsule())
                            .foregroundStyle(.white)
                        }
                        .padding(10)
                    }
                    Spacer()
                }
            }
        }
        .statusBarHidden(true)
    }

    private var topHUD: some View {
        HStack(spacing: 10) {
            // Host & transport badge
            HStack(spacing: 6) {
                Circle()
                    .fill(coordinator.activeTransport == .ble ? Color.purple : Color.green)
                    .frame(width: 8, height: 8)
                Text(coordinator.activeHostName)
                    .font(.caption.bold())
                    .lineLimit(1)
                Text("·")
                Image(systemName: coordinator.activeTransport.systemImage)
                    .font(.caption2)
                Text(coordinator.activeTransport.displayName)
                    .font(.caption2)
                if coordinator.activeTransport.supportsVideo {
                    Text("\(coordinator.fps)fps \(coordinator.rttMs)ms")
                        .font(.caption2.monospacedDigit())
                        .foregroundStyle(.cyan)
                }
            }
            .padding(.horizontal, 12)
            .padding(.vertical, 7)
            .background(.ultraThinMaterial, in: Capsule())
            .foregroundStyle(.white)

            Spacer()

            // Workspace mode switcher
            HStack(spacing: 4) {
                ForEach(ControlWorkspaceMode.allCases) { mode in
                    let active = coordinator.activeWorkspaceMode == mode
                    let disabled = (mode == .remoteDesktop && !coordinator.activeTransport.supportsVideo)
                    Button {
                        coordinator.switchWorkspaceMode(mode)
                    } label: {
                        Label(mode.title, systemImage: mode.iconName)
                            .font(.caption.weight(.semibold))
                            .padding(.horizontal, 10)
                            .padding(.vertical, 6)
                            .background(active ? Color.cyan : Color.clear, in: Capsule())
                            .foregroundStyle(active ? .black : (disabled ? .secondary : .white))
                    }
                }
            }
            .padding(3)
            .background(.ultraThinMaterial, in: Capsule())

            // Sub-mode toggle for Remote Desktop
            if coordinator.activeWorkspaceMode == .remoteDesktop {
                Picker("", selection: $desktopSubMode) {
                    ForEach(DesktopTouchSubMode.allCases) { m in
                        Text(m.title).tag(m)
                    }
                }
                .pickerStyle(.segmented)
                .frame(width: 112)
            }

            // Monitor & quality menu
            if coordinator.activeTransport.supportsVideo {
                Menu {
                    if coordinator.monitors.count > 1 {
                        Section("选择显示器") {
                            ForEach(coordinator.monitors) { m in
                                Button {
                                    coordinator.switchMonitor(m.index)
                                } label: {
                                    Label(m.name, systemImage: m.index == coordinator.activeMonitorIndex ? "checkmark" : "display")
                                }
                            }
                        }
                    }
                    Section("画质预设") {
                        ForEach(StreamQualityPreset.allCases) { p in
                            Button {
                                coordinator.setStreamPreset(p)
                            } label: {
                                Label(p.title, systemImage: p == coordinator.streamPreset ? "checkmark" : "slider.horizontal.3")
                            }
                        }
                    }
                    Section("快捷系统操作") {
                        Button("任务视图 (Win+Tab)") { coordinator.sendInput(PadLinkBinaryCodec.encodeSystemAction(.taskView)) }
                        Button("显示桌面 (Win+D)") { coordinator.sendInput(PadLinkBinaryCodec.encodeSystemAction(.showDesktop)) }
                        Button("截屏 (Win+Shift+S)") { coordinator.sendInput(PadLinkBinaryCodec.encodeSystemAction(.screenshot)) }
                        Button("锁定电脑") { coordinator.sendInput(PadLinkBinaryCodec.encodeSystemAction(.lockScreen)) }
                    }
                } label: {
                    Image(systemName: "slider.horizontal.3")
                        .font(.subheadline)
                        .padding(8)
                        .background(.ultraThinMaterial, in: Circle())
                        .foregroundStyle(.white)
                }
            }

            Button {
                withAnimation(.easeInOut(duration: 0.18)) {
                    showKeyboardBar.toggle()
                }
            } label: {
                Image(systemName: "keyboard")
                    .font(.subheadline)
                    .padding(8)
                    .background(showKeyboardBar ? Color.cyan : Color.white.opacity(0.14), in: Circle())
                    .foregroundStyle(showKeyboardBar ? .black : .white)
            }

            Button {
                withAnimation { hudExpanded = false }
            } label: {
                Image(systemName: "chevron.up")
                    .font(.caption.bold())
                    .padding(8)
                    .background(.ultraThinMaterial, in: Circle())
                    .foregroundStyle(.white)
            }

            Button {
                coordinator.disconnect()
            } label: {
                Image(systemName: "power")
                    .font(.subheadline)
                    .padding(8)
                    .background(Color.red.opacity(0.32), in: Circle())
                    .foregroundStyle(.white)
            }
        }
    }
}
