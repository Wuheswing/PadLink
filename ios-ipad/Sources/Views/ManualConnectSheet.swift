import SwiftUI

struct ManualConnectSheet: View {
    @EnvironmentObject var coordinator: ConnectionCoordinator
    @Environment(\.dismiss) private var dismiss

    @State private var tab: Int
    @State private var hostIp = ""
    @State private var portText = "9870"
    @State private var pinText = ""

    @State private var relayUrl = ""
    @State private var relayRoom = ""
    @State private var relayKey = ""
    @State private var relayPin = ""

    init(initialTab: Int = 0) {
        _tab = State(initialValue: initialTab)
    }

    var body: some View {
        NavigationStack {
            Form {
                Picker("连接方式", selection: $tab) {
                    Text("IP / 热点 / Tailscale").tag(0)
                    Text("跨网中继 Relay").tag(1)
                }
                .pickerStyle(.segmented)

                if tab == 0 {
                    Section("直连地址") {
                        TextField("例如 192.168.1.20 或 100.64.x.x", text: $hostIp)
                            .textInputAutocapitalization(.never)
                            .autocorrectionDisabled()
                        TextField("端口 (默认 9870)", text: $portText)
                            .keyboardType(.numberPad)
                        TextField("6 位 PIN 配对码", text: $pinText)
                            .keyboardType(.numberPad)
                    }
                    Section {
                        Text("提示：iPad 开热点连电脑或插 USB 线共享网络后，电脑端 PadLinkHost 会列出 172.20.10.x / 192.168.137.x 地址；使用 Tailscale 异地组网可直接填写 100.x.y.z。")
                            .font(.caption)
                            .foregroundStyle(.secondary)
                    }
                    Button {
                        let port = Int(portText) ?? PadLinkConstants.defaultTcpPort
                        coordinator.connectManualDirect(ipOrHost: hostIp, port: port, pin: pinText, token: nil)
                        dismiss()
                    } label: {
                        Text("立即直连").frame(maxWidth: .infinity).fontWeight(.semibold)
                    }
                    .disabled(hostIp.trimmingCharacters(in: .whitespaces).isEmpty || pinText.count != 6)
                } else {
                    Section("自建中继参数") {
                        TextField("Relay 地址 (如 wss://relay.example.com)", text: $relayUrl)
                            .textInputAutocapitalization(.never)
                            .autocorrectionDisabled()
                        TextField("电脑设备 ID (如 PL-A1B2C3)", text: $relayRoom)
                            .textInputAutocapitalization(.characters)
                            .autocorrectionDisabled()
                        TextField("访问密钥 (可选)", text: $relayKey)
                            .textInputAutocapitalization(.never)
                            .autocorrectionDisabled()
                        TextField("6 位 PIN 配对码", text: $relayPin)
                            .keyboardType(.numberPad)
                    }
                    Button {
                        coordinator.connectManualRelay(relayUrl: relayUrl, room: relayRoom, relayKey: relayKey.isEmpty ? nil : relayKey, pin: relayPin)
                        dismiss()
                    } label: {
                        Text("通过中继连接").frame(maxWidth: .infinity).fontWeight(.semibold)
                    }
                    .disabled(relayUrl.trimmingCharacters(in: .whitespaces).isEmpty || relayRoom.isEmpty || relayPin.count != 6)
                }
            }
            .navigationTitle("手动连接电脑")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) {
                    Button("取消") { dismiss() }
                }
            }
        }
    }
}
