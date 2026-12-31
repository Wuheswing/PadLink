import SwiftUI
import UIKit

struct FullKeyboardAndMacroBar: View {
    let onSendInput: (Data) -> Void
    @State private var modMask: UInt8 = 0
    @State private var modLockedMask: UInt8 = 0
    @State private var textInput = ""
    @State private var showFKeys = false
    @State private var mapCmdToCtrl = true

    var body: some View {
        VStack(spacing: 8) {
            // Chinese IME / text injection bar
            HStack(spacing: 8) {
                TextField("输入中文或长文本并发送至电脑…", text: $textInput)
                    .padding(.horizontal, 12)
                    .padding(.vertical, 8)
                    .background(Color.white.opacity(0.09), in: RoundedRectangle(cornerRadius: 10))
                    .foregroundStyle(.white)
                    .submitLabel(.send)
                    .onSubmit { sendText() }

                Button("发送", action: sendText)
                    .font(.subheadline.weight(.semibold))
                    .padding(.horizontal, 14)
                    .padding(.vertical, 8)
                    .background(Color.cyan, in: RoundedRectangle(cornerRadius: 10))
                    .foregroundStyle(.black)

                Button {
                    showFKeys.toggle()
                } label: {
                    Text(showFKeys ? "隐藏 F 键" : "F1-F12")
                        .font(.caption.weight(.semibold))
                        .padding(.horizontal, 10)
                        .padding(.vertical, 8)
                        .background(showFKeys ? Color.cyan.opacity(0.28) : Color.white.opacity(0.08), in: RoundedRectangle(cornerRadius: 10))
                        .foregroundStyle(.white)
                }

                Toggle("Cmd→Ctrl", isOn: $mapCmdToCtrl)
                    .toggleStyle(.button)
                    .font(.caption2.weight(.semibold))
                    .tint(.cyan)
            }

            // Primary modifiers + common shortcuts
            ScrollView(.horizontal, showsIndicators: false) {
                HStack(spacing: 6) {
                    keyBtn("Esc", vk: 0x1B)
                    keyBtn("Tab", vk: 0x09)
                    modBtn("Ctrl", bit: 0x01)
                    modBtn("Alt", bit: 0x02)
                    modBtn("Shift", bit: 0x04)
                    modBtn("Win", bit: 0x08)

                    Divider().frame(height: 24).background(.white.opacity(0.2))

                    comboBtn("复制", vk: 0x43, mod: 0x01)
                    comboBtn("粘贴", vk: 0x56, mod: 0x01)
                    comboBtn("剪切", vk: 0x58, mod: 0x01)
                    comboBtn("撤销", vk: 0x5A, mod: 0x01)
                    comboBtn("全选", vk: 0x41, mod: 0x01)
                    comboBtn("保存", vk: 0x53, mod: 0x01)
                    comboBtn("Alt+Tab", vk: 0x09, mod: 0x02)
                    comboBtn("Alt+F4", vk: 0x73, mod: 0x02)

                    Divider().frame(height: 24).background(.white.opacity(0.2))

                    keyBtn("←", vk: 0x25)
                    keyBtn("↑", vk: 0x26)
                    keyBtn("↓", vk: 0x28)
                    keyBtn("→", vk: 0x27)
                    keyBtn("Bksp", vk: 0x08)
                    keyBtn("Del", vk: 0x2E)
                    keyBtn("Enter", vk: 0x0D)
                    keyBtn("Home", vk: 0x24)
                    keyBtn("End", vk: 0x23)
                    keyBtn("PgUp", vk: 0x21)
                    keyBtn("PgDn", vk: 0x22)
                }
            }

            if showFKeys {
                ScrollView(.horizontal, showsIndicators: false) {
                    HStack(spacing: 6) {
                        ForEach(1...12, id: \.self) { i in
                            keyBtn("F\(i)", vk: UInt16(0x6F + i))
                        }
                        Divider().frame(height: 24).background(.white.opacity(0.2))
                        sysBtn("静音", action: .volumeMute)
                        sysBtn("音量-", action: .volumeDown)
                        sysBtn("音量+", action: .volumeUp)
                        sysBtn("播放/暂停", action: .mediaPlayPause)
                        sysBtn("截图", action: .screenshot)
                        sysBtn("锁屏", action: .lockScreen)
                    }
                }
            }

            // Invisible hardware Magic Keyboard / Bluetooth keyboard listener
            HardwareKeyboardCaptureView(mapCmdToCtrl: mapCmdToCtrl, onSendInput: onSendInput)
                .frame(width: 0, height: 0)
        }
        .padding(.horizontal, 12)
        .padding(.vertical, 10)
        .background(.ultraThinMaterial, in: RoundedRectangle(cornerRadius: 16))
        .overlay(RoundedRectangle(cornerRadius: 16).stroke(.white.opacity(0.12), lineWidth: 1))
    }

    private func sendText() {
        guard !textInput.isEmpty else { return }
        onSendInput(PadLinkBinaryCodec.encodeUnicodeText(textInput))
        textInput = ""
    }

    private func keyBtn(_ title: String, vk: UInt16) -> some View {
        Button {
            onSendInput(PadLinkBinaryCodec.encodeKeyVk(vkCode: vk, action: 3, modifiers: modMask))
            // Clear non-locked latched modifiers
            modMask &= modLockedMask
        } label: {
            Text(title)
                .font(.caption.weight(.semibold))
                .padding(.horizontal, 10)
                .padding(.vertical, 7)
                .background(Color.white.opacity(0.1), in: RoundedRectangle(cornerRadius: 8))
                .foregroundStyle(.white)
        }
    }

    private func modBtn(_ title: String, bit: UInt8) -> some View {
        let latched = (modMask & bit) != 0
        let locked = (modLockedMask & bit) != 0
        return Button {
            if locked {
                modLockedMask &= ~bit
                modMask &= ~bit
            } else if latched {
                modLockedMask |= bit
            } else {
                modMask |= bit
            }
        } label: {
            Text(locked ? "\(title)●" : title)
                .font(.caption.weight(.semibold))
                .padding(.horizontal, 10)
                .padding(.vertical, 7)
                .background(locked ? Color.cyan : (latched ? Color.cyan.opacity(0.35) : Color.white.opacity(0.1)), in: RoundedRectangle(cornerRadius: 8))
                .foregroundStyle(locked ? .black : .white)
        }
    }

    private func comboBtn(_ title: String, vk: UInt16, mod: UInt8) -> some View {
        Button {
            onSendInput(PadLinkBinaryCodec.encodeKeyVk(vkCode: vk, action: 3, modifiers: mod))
        } label: {
            Text(title)
                .font(.caption.weight(.medium))
                .padding(.horizontal, 9)
                .padding(.vertical, 7)
                .background(Color.blue.opacity(0.24), in: RoundedRectangle(cornerRadius: 8))
                .foregroundStyle(.cyan)
        }
    }

    private func sysBtn(_ title: String, action: SystemActionId) -> some View {
        Button {
            onSendInput(PadLinkBinaryCodec.encodeSystemAction(action))
        } label: {
            Text(title)
                .font(.caption.weight(.medium))
                .padding(.horizontal, 9)
                .padding(.vertical, 7)
                .background(Color.mint.opacity(0.2), in: RoundedRectangle(cornerRadius: 8))
                .foregroundStyle(.mint)
        }
    }
}

/// Captures external iPad Magic Keyboard / Bluetooth keyboard events directly as Windows Virtual-Key codes.
struct HardwareKeyboardCaptureView: UIViewControllerRepresentable {
    let mapCmdToCtrl: Bool
    let onSendInput: (Data) -> Void

    func makeUIViewController(context: Context) -> HardwareKeyboardVC {
        let vc = HardwareKeyboardVC()
        vc.mapCmdToCtrl = mapCmdToCtrl
        vc.onSendInput = onSendInput
        return vc
    }

    func updateUIViewController(_ uiViewController: HardwareKeyboardVC, context: Context) {
        uiViewController.mapCmdToCtrl = mapCmdToCtrl
        uiViewController.onSendInput = onSendInput
    }
}

final class HardwareKeyboardVC: UIViewController {
    var mapCmdToCtrl = true
    var onSendInput: ((Data) -> Void)?

    override var canBecomeFirstResponder: Bool { true }

    override func viewDidAppear(_ animated: Bool) {
        super.viewDidAppear(animated)
        becomeFirstResponder()
    }

    override func pressesBegan(_ presses: Set<UIPress>, with event: UIPressesEvent?) {
        var handled = false
        for p in presses {
            if let key = p.key, let vk = Self.hidToWinVk(key.keyCode, mapCmdToCtrl: mapCmdToCtrl) {
                onSendInput?(PadLinkBinaryCodec.encodeKeyVk(vkCode: vk, action: 1))
                handled = true
            }
        }
        if !handled { super.pressesBegan(presses, with: event) }
    }

    override func pressesEnded(_ presses: Set<UIPress>, with event: UIPressesEvent?) {
        var handled = false
        for p in presses {
            if let key = p.key, let vk = Self.hidToWinVk(key.keyCode, mapCmdToCtrl: mapCmdToCtrl) {
                onSendInput?(PadLinkBinaryCodec.encodeKeyVk(vkCode: vk, action: 2))
                handled = true
            }
        }
        if !handled { super.pressesEnded(presses, with: event) }
    }

    private static func hidToWinVk(_ code: UIKeyboardHIDUsage, mapCmdToCtrl: Bool) -> UInt16? {
        switch code {
        case .keyboardA: return 0x41
        case .keyboardB: return 0x42
        case .keyboardC: return 0x43
        case .keyboardD: return 0x44
        case .keyboardE: return 0x45
        case .keyboardF: return 0x46
        case .keyboardG: return 0x47
        case .keyboardH: return 0x48
        case .keyboardI: return 0x49
        case .keyboardJ: return 0x4A
        case .keyboardK: return 0x4B
        case .keyboardL: return 0x4C
        case .keyboardM: return 0x4D
        case .keyboardN: return 0x4E
        case .keyboardO: return 0x4F
        case .keyboardP: return 0x50
        case .keyboardQ: return 0x51
        case .keyboardR: return 0x52
        case .keyboardS: return 0x53
        case .keyboardT: return 0x54
        case .keyboardU: return 0x55
        case .keyboardV: return 0x56
        case .keyboardW: return 0x57
        case .keyboardX: return 0x58
        case .keyboardY: return 0x59
        case .keyboardZ: return 0x5A
        case .keyboard1: return 0x31
        case .keyboard2: return 0x32
        case .keyboard3: return 0x33
        case .keyboard4: return 0x34
        case .keyboard5: return 0x35
        case .keyboard6: return 0x36
        case .keyboard7: return 0x37
        case .keyboard8: return 0x38
        case .keyboard9: return 0x39
        case .keyboard0: return 0x30
        case .keyboardReturnOrEnter: return 0x0D
        case .keyboardEscape: return 0x1B
        case .keyboardDeleteOrBackspace: return 0x08
        case .keyboardDeleteForward: return 0x2E
        case .keyboardTab: return 0x09
        case .keyboardSpacebar: return 0x20
        case .keyboardHyphen: return 0xBD
        case .keyboardEqualSign: return 0xBB
        case .keyboardOpenBracket: return 0xDB
        case .keyboardCloseBracket: return 0xDD
        case .keyboardBackslash: return 0xDC
        case .keyboardSemicolon: return 0xBA
        case .keyboardQuote: return 0xDE
        case .keyboardGraveAccentAndTilde: return 0xC0
        case .keyboardComma: return 0xBC
        case .keyboardPeriod: return 0xBE
        case .keyboardSlash: return 0xBF
        case .keyboardUpArrow: return 0x26
        case .keyboardDownArrow: return 0x28
        case .keyboardLeftArrow: return 0x25
        case .keyboardRightArrow: return 0x27
        case .keyboardHome: return 0x24
        case .keyboardEnd: return 0x23
        case .keyboardPageUp: return 0x21
        case .keyboardPageDown: return 0x22
        case .keyboardLeftControl: return 0x11
        case .keyboardRightControl: return 0xA3
        case .keyboardLeftAlt: return 0x12
        case .keyboardRightAlt: return 0xA5
        case .keyboardLeftShift: return 0x10
        case .keyboardRightShift: return 0xA1
        case .keyboardLeftGUI: return mapCmdToCtrl ? 0x11 : 0x5B
        case .keyboardRightGUI: return mapCmdToCtrl ? 0xA3 : 0x5C
        case .keyboardF1: return 0x70
        case .keyboardF2: return 0x71
        case .keyboardF3: return 0x72
        case .keyboardF4: return 0x73
        case .keyboardF5: return 0x74
        case .keyboardF6: return 0x75
        case .keyboardF7: return 0x76
        case .keyboardF8: return 0x77
        case .keyboardF9: return 0x78
        case .keyboardF10: return 0x79
        case .keyboardF11: return 0x7A
        case .keyboardF12: return 0x7B
        default: return nil
        }
    }
}
