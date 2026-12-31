import SwiftUI
import UIKit

struct PencilTabletView: View {
    let activeMonitor: MonitorInfo?
    let onSendInput: (Data) -> Void

    @State private var isEraser = false
    @State private var isBarrelRight = false
    @State private var useWindowsInk = true
    @State private var palmRejection = true
    @State private var pressureReadout: Int = 0
    @State private var tiltReadout: (Int8, Int8) = (0, 0)

    var body: some View {
        HStack(spacing: 12) {
            // Left-hand artist quick shortcut column
            VStack(spacing: 10) {
                artistButton(label: "笔尖", icon: "pencil.tip", active: !isEraser && !isBarrelRight) {
                    isEraser = false; isBarrelRight = false
                }
                artistButton(label: "橡皮", icon: "eraser.fill", active: isEraser) {
                    isEraser.toggle(); if isEraser { isBarrelRight = false }
                }
                artistButton(label: "侧键", icon: "cursorarrow.click.2", active: isBarrelRight) {
                    isBarrelRight.toggle(); if isBarrelRight { isEraser = false }
                }
                Divider().background(.white.opacity(0.15))
                artistButton(label: "撤销", icon: "arrow.uturn.backward", active: false) {
                    onSendInput(PadLinkBinaryCodec.encodeKeyVk(vkCode: 0x5A, action: 3, modifiers: 0x01)) // Ctrl+Z
                }
                artistButton(label: "重做", icon: "arrow.uturn.forward", active: false) {
                    onSendInput(PadLinkBinaryCodec.encodeKeyVk(vkCode: 0x59, action: 3, modifiers: 0x01)) // Ctrl+Y
                }
                artistButton(label: "笔刷 -", icon: "minus.circle", active: false) {
                    onSendInput(PadLinkBinaryCodec.encodeKeyVk(vkCode: 0xDB, action: 3)) // [
                }
                artistButton(label: "笔刷 +", icon: "plus.circle", active: false) {
                    onSendInput(PadLinkBinaryCodec.encodeKeyVk(vkCode: 0xDD, action: 3)) // ]
                }
                artistButton(label: "取色", icon: "eyedropper", active: false) {
                    onSendInput(PadLinkBinaryCodec.encodeKeyVk(vkCode: 0x12, action: 3)) // Alt
                }
                Spacer()
            }
            .frame(width: 72)

            // Main active graphics tablet area locked to monitor aspect ratio
            VStack(spacing: 10) {
                HStack(spacing: 14) {
                    Toggle("防误触", isOn: $palmRejection)
                        .toggleStyle(.button)
                        .tint(.cyan)
                        .font(.caption.weight(.semibold))

                    Toggle(useWindowsInk ? "Windows Ink 压感" : "绝对鼠标模式", isOn: $useWindowsInk)
                        .toggleStyle(.button)
                        .tint(.mint)
                        .font(.caption.weight(.semibold))

                    Spacer()

                    HStack(spacing: 12) {
                        Text("压感 \(pressureReadout)/1024")
                        Text("倾角 (\(tiltReadout.0)°, \(tiltReadout.1)°)")
                    }
                    .font(.caption.monospacedDigit())
                    .foregroundStyle(.cyan)
                }

                GeometryReader { geo in
                    let aspect = activeMonitor?.aspectRatio ?? (16.0 / 9.0)
                    let targetSize = Self.fitSize(container: geo.size, aspect: aspect)

                    ZStack {
                        RoundedRectangle(cornerRadius: 18)
                            .fill(Color(red: 0.08, green: 0.11, blue: 0.19))
                            .overlay(
                                RoundedRectangle(cornerRadius: 18)
                                    .stroke(isEraser ? Color.pink.opacity(0.6) : Color.cyan.opacity(0.5), lineWidth: 2)
                            )

                        PencilCanvasSurface(
                            isEraser: isEraser,
                            isBarrel: isBarrelRight,
                            useWindowsInk: useWindowsInk,
                            palmRejection: palmRejection,
                            onSendInput: onSendInput,
                            onTelemetry: { p, tx, ty in
                                pressureReadout = Int(p)
                                tiltReadout = (tx, ty)
                            },
                            onDoubleTapPencil: {
                                isEraser.toggle()
                                if isEraser { isBarrelRight = false }
                            }
                        )
                        .clipShape(RoundedRectangle(cornerRadius: 18))

                        VStack(spacing: 6) {
                            Image(systemName: isEraser ? "eraser" : "applepencil.gen2")
                                .font(.system(size: 32))
                                .foregroundStyle(.white.opacity(0.14))
                            Text(activeMonitor.map { "映射区域：\($0.name) (\($0.width)×\($0.height))" } ?? "映射区域：主显示器")
                                .font(.caption)
                                .foregroundStyle(.white.opacity(0.28))
                            Text("支持悬停预览 · 压感 0~1024 · 倾斜角 X/Y · 轻点两下笔身切换橡皮")
                                .font(.caption2)
                                .foregroundStyle(.white.opacity(0.22))
                        }
                        .allowsHitTesting(false)
                    }
                    .frame(width: targetSize.width, height: targetSize.height)
                    .position(x: geo.size.width / 2, y: geo.size.height / 2)
                }
            }
        }
        .padding(14)
    }

    private func artistButton(label: String, icon: String, active: Bool, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            VStack(spacing: 4) {
                Image(systemName: icon).font(.callout)
                Text(label).font(.caption2.weight(.medium))
            }
            .frame(maxWidth: .infinity)
            .padding(.vertical, 8)
            .background(active ? Color.cyan.opacity(0.32) : Color.white.opacity(0.08), in: RoundedRectangle(cornerRadius: 12))
            .overlay(RoundedRectangle(cornerRadius: 12).stroke(active ? Color.cyan : Color.white.opacity(0.1), lineWidth: 1))
            .foregroundStyle(.white)
        }
    }

    private static func fitSize(container: CGSize, aspect: Double) -> CGSize {
        guard container.width > 0, container.height > 0, aspect > 0 else { return container }
        let cAspect = Double(container.width / container.height)
        if cAspect > aspect {
            return CGSize(width: container.height * CGFloat(aspect), height: container.height)
        } else {
            return CGSize(width: container.width, height: container.width / CGFloat(aspect))
        }
    }
}

private struct PencilCanvasSurface: UIViewRepresentable {
    let isEraser: Bool
    let isBarrel: Bool
    let useWindowsInk: Bool
    let palmRejection: Bool
    let onSendInput: (Data) -> Void
    let onTelemetry: (UInt16, Int8, Int8) -> Void
    let onDoubleTapPencil: () -> Void

    func makeUIView(context: Context) -> PencilSurfaceUIView {
        let v = PencilSurfaceUIView()
        v.onSendInput = onSendInput
        v.onTelemetry = onTelemetry
        v.onDoubleTapPencil = onDoubleTapPencil
        return v
    }

    func updateUIView(_ uiView: PencilSurfaceUIView, context: Context) {
        uiView.isEraser = isEraser
        uiView.isBarrel = isBarrel
        uiView.useWindowsInk = useWindowsInk
        uiView.palmRejection = palmRejection
        uiView.onSendInput = onSendInput
        uiView.onTelemetry = onTelemetry
        uiView.onDoubleTapPencil = onDoubleTapPencil
    }
}

private final class PencilSurfaceUIView: UIView, UIPencilInteractionDelegate {
    var isEraser = false
    var isBarrel = false
    var useWindowsInk = true
    var palmRejection = true
    var onSendInput: ((Data) -> Void)?
    var onTelemetry: ((UInt16, Int8, Int8) -> Void)?
    var onDoubleTapPencil: (() -> Void)?

    private var activeTouch: UITouch?
    private let trailLayer = CAShapeLayer()
    private let trailPath = UIBezierPath()

    override init(frame: CGRect) {
        super.init(frame: frame)
        backgroundColor = .clear
        isMultipleTouchEnabled = false

        trailLayer.strokeColor = UIColor.systemCyan.withAlphaComponent(0.35).cgColor
        trailLayer.fillColor = UIColor.clear.cgColor
        trailLayer.lineWidth = 2.5
        trailLayer.lineCap = .round
        trailLayer.lineJoin = .round
        layer.addSublayer(trailLayer)

        let hover = UIHoverGestureRecognizer(target: self, action: #selector(handleHover(_:)))
        addGestureRecognizer(hover)

        let pencilInteraction = UIPencilInteraction()
        pencilInteraction.delegate = self
        addInteraction(pencilInteraction)
    }

    required init?(coder: NSCoder) {
        fatalError("init(coder:) has not been implemented")
    }

    func pencilInteractionDidTap(_ interaction: UIPencilInteraction) {
        onDoubleTapPencil?()
    }

    @objc private func handleHover(_ g: UIHoverGestureRecognizer) {
        guard g.state == .began || g.state == .changed else { return }
        let pt = g.location(in: self)
        guard bounds.width > 1, bounds.height > 1 else { return }
        let nx = max(0, min(1, Double(pt.x / bounds.width)))
        let ny = max(0, min(1, Double(pt.y / bounds.height)))
        onSendInput?(PadLinkBinaryCodec.encodeStylus(
            normX: nx,
            normY: ny,
            pressure: 0,
            tiltX: 0,
            tiltY: 0,
            phase: 0,
            isEraser: isEraser,
            isBarrel: isBarrel,
            useWindowsInk: useWindowsInk
        ))
    }

    override func touchesBegan(_ touches: Set<UITouch>, with event: UIEvent?) {
        guard let t = pickTouch(from: touches) else { return }
        activeTouch = t
        trailPath.removeAllPoints()
        trailPath.move(to: t.location(in: self))
        trailLayer.path = trailPath.cgPath
        emit(t, phase: 1)
    }

    override func touchesMoved(_ touches: Set<UITouch>, with event: UIEvent?) {
        guard let active = activeTouch, touches.contains(active) else { return }
        let samples = event?.coalescedTouches(for: active) ?? [active]
        for s in samples {
            trailPath.addLine(to: s.location(in: self))
            emit(s, phase: 2)
        }
        trailLayer.path = trailPath.cgPath
    }

    override func touchesEnded(_ touches: Set<UITouch>, with event: UIEvent?) {
        guard let active = activeTouch, touches.contains(active) else { return }
        emit(active, phase: 3)
        activeTouch = nil
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.15) { [weak self] in
            guard let self, self.activeTouch == nil else { return }
            self.trailPath.removeAllPoints()
            self.trailLayer.path = nil
        }
    }

    override func touchesCancelled(_ touches: Set<UITouch>, with event: UIEvent?) {
        guard let active = activeTouch, touches.contains(active) else { return }
        emit(active, phase: 3)
        activeTouch = nil
        trailPath.removeAllPoints()
        trailLayer.path = nil
    }

    private func pickTouch(from touches: Set<UITouch>) -> UITouch? {
        if let p = touches.first(where: { $0.type == .pencil }) { return p }
        if palmRejection { return nil }
        return touches.first
    }

    private func emit(_ t: UITouch, phase: UInt8) {
        guard bounds.width > 1, bounds.height > 1 else { return }
        let pt = t.location(in: self)
        let nx = max(0, min(1, Double(pt.x / bounds.width)))
        let ny = max(0, min(1, Double(pt.y / bounds.height)))

        let pressure: UInt16
        let tiltX: Int8
        let tiltY: Int8
        if t.type == .pencil {
            let maxF = max(t.maximumPossibleForce, 0.01)
            let pNorm = max(0.0, min(1.0, Double(t.force / maxF)))
            pressure = UInt16((pNorm * 1024.0).rounded())
            (tiltX, tiltY) = DesktopCanvasUIView.tiltDegrees(for: t, in: self)
        } else {
            pressure = (phase == 1 || phase == 2) ? 512 : 0
            tiltX = 0
            tiltY = 0
        }

        onTelemetry?(pressure, tiltX, tiltY)
        onSendInput?(PadLinkBinaryCodec.encodeStylus(
            normX: nx,
            normY: ny,
            pressure: pressure,
            tiltX: tiltX,
            tiltY: tiltY,
            phase: phase,
            isEraser: isEraser,
            isBarrel: isBarrel,
            useWindowsInk: useWindowsInk
        ))
    }
}
