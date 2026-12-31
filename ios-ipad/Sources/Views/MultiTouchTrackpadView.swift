import SwiftUI
import UIKit

struct MultiTouchTrackpadView: View {
    let onSendInput: (Data) -> Void
    @State private var isDraggingLocked = false

    var body: some View {
        VStack(spacing: 12) {
            ZStack {
                RoundedRectangle(cornerRadius: 24)
                    .fill(
                        LinearGradient(
                            colors: [Color(red: 0.09, green: 0.13, blue: 0.22), Color(red: 0.06, green: 0.09, blue: 0.16)],
                            startPoint: .top,
                            endPoint: .bottom
                        )
                    )
                    .overlay(
                        RoundedRectangle(cornerRadius: 24)
                            .stroke(Color.white.opacity(0.12), lineWidth: 1.5)
                    )

                TrackpadGestureSurface(onSendInput: onSendInput)
                    .clipShape(RoundedRectangle(cornerRadius: 24))

                VStack(spacing: 6) {
                    Image(systemName: "hand.draw.fill")
                        .font(.system(size: 30))
                        .foregroundStyle(.white.opacity(0.14))
                    Text("单指移动/点击 · 双指滚动/右键 · 双指捏合缩放 · 三指切换桌面/任务视图")
                        .font(.caption)
                        .foregroundStyle(.white.opacity(0.28))
                        .multilineTextAlignment(.center)
                }
                .allowsHitTesting(false)
                .padding(.horizontal, 24)
            }

            // Dedicated tactile mouse buttons strip
            HStack(spacing: 12) {
                tactileButton(title: isDraggingLocked ? "左键 (锁定拖动中)" : "左键", active: isDraggingLocked) {
                    if isDraggingLocked {
                        isDraggingLocked = false
                        onSendInput(PadLinkBinaryCodec.encodeMouseButton(button: 1, action: 2))
                    } else {
                        onSendInput(PadLinkBinaryCodec.encodeMouseButton(button: 1, action: 3))
                    }
                } longPress: {
                    isDraggingLocked.toggle()
                    onSendInput(PadLinkBinaryCodec.encodeMouseButton(button: 1, action: isDraggingLocked ? 1 : 2))
                }

                tactileButton(title: "中键", active: false) {
                    onSendInput(PadLinkBinaryCodec.encodeMouseButton(button: 4, action: 3))
                }

                tactileButton(title: "右键", active: false) {
                    onSendInput(PadLinkBinaryCodec.encodeMouseButton(button: 2, action: 3))
                }
            }
            .frame(height: 58)
        }
        .padding(16)
    }

    private func tactileButton(title: String, active: Bool, tap: @escaping () -> Void, longPress: (() -> Void)? = nil) -> some View {
        Button(action: tap) {
            Text(title)
                .font(.subheadline.weight(.semibold))
                .frame(maxWidth: .infinity, maxHeight: .infinity)
                .background(active ? Color.cyan.opacity(0.32) : Color.white.opacity(0.08), in: RoundedRectangle(cornerRadius: 16))
                .overlay(RoundedRectangle(cornerRadius: 16).stroke(active ? Color.cyan : Color.white.opacity(0.12), lineWidth: 1))
                .foregroundStyle(.white)
        }
        .simultaneousGesture(
            LongPressGesture(minimumDuration: 0.45).onEnded { _ in
                longPress?()
            }
        )
    }
}

private struct TrackpadGestureSurface: UIViewRepresentable {
    let onSendInput: (Data) -> Void

    func makeUIView(context: Context) -> TrackpadUIView {
        let v = TrackpadUIView()
        v.onSendInput = onSendInput
        return v
    }

    func updateUIView(_ uiView: TrackpadUIView, context: Context) {
        uiView.onSendInput = onSendInput
    }
}

private final class TrackpadUIView: UIView {
    var onSendInput: ((Data) -> Void)?

    private var activeTouches: [UITouch: CGPoint] = [:]
    private var maxTouchCountInGesture = 0
    private var gestureStartTime: TimeInterval = 0
    private var totalDistance: CGFloat = 0
    private var lastPinchScale: CGFloat = 1.0
    private var threeFingerAnchor: CGPoint?
    private var threeFingerFired = false
    private var isLeftDragging = false

    override init(frame: CGRect) {
        super.init(frame: frame)
        backgroundColor = .clear
        isMultipleTouchEnabled = true

        let pinch = UIPinchGestureRecognizer(target: self, action: #selector(handlePinch(_:)))
        addGestureRecognizer(pinch)
    }

    required init?(coder: NSCoder) {
        fatalError("init(coder:) has not been implemented")
    }

    @objc private func handlePinch(_ g: UIPinchGestureRecognizer) {
        if g.state == .began {
            lastPinchScale = g.scale
        } else if g.state == .changed {
            let delta = g.scale - lastPinchScale
            if abs(delta) > 0.04 {
                let wheel = Int16(clamping: Int(delta * 420))
                onSendInput?(PadLinkBinaryCodec.encodeScroll(wheelY: wheel, wheelX: 0, zoomCtrl: true))
                lastPinchScale = g.scale
            }
        }
    }

    override func touchesBegan(_ touches: Set<UITouch>, with event: UIEvent?) {
        let all = event?.allTouches?.filter { $0.phase != .ended && $0.phase != .cancelled } ?? touches
        if activeTouches.isEmpty {
            maxTouchCountInGesture = 0
            totalDistance = 0
            gestureStartTime = CACurrentMediaTime()
            threeFingerFired = false
            threeFingerAnchor = nil
        }
        for t in touches {
            activeTouches[t] = t.location(in: self)
        }
        maxTouchCountInGesture = max(maxTouchCountInGesture, all.count)

        if all.count == 3 {
            threeFingerAnchor = averagePoint(of: all)
        } else if all.count == 1, let first = touches.first, first.tapCount == 2 {
            // Double-tap-and-hold initiates left mouse drag
            isLeftDragging = true
            onSendInput?(PadLinkBinaryCodec.encodeMouseButton(button: 1, action: 1))
        }
    }

    override func touchesMoved(_ touches: Set<UITouch>, with event: UIEvent?) {
        var sumDx: CGFloat = 0
        var sumDy: CGFloat = 0
        var movedCount = 0

        for t in touches {
            let cur = t.location(in: self)
            if let prev = activeTouches[t] {
                sumDx += cur.x - prev.x
                sumDy += cur.y - prev.y
                movedCount += 1
            }
            activeTouches[t] = cur
        }
        guard movedCount > 0 else { return }
        let dx = sumDx / CGFloat(movedCount)
        let dy = sumDy / CGFloat(movedCount)
        totalDistance += hypot(dx, dy)

        let count = activeTouches.count
        if count == 1 {
            // Velocity-accelerated cursor response
            let speed = hypot(dx, dy)
            let gain: CGFloat = speed > 10 ? 2.4 : (speed > 4 ? 1.85 : 1.35)
            let outDx = Int16(clamping: Int((dx * gain).rounded()))
            let outDy = Int16(clamping: Int((dy * gain).rounded()))
            if outDx != 0 || outDy != 0 {
                onSendInput?(PadLinkBinaryCodec.encodeMouseMoveRel(dx: outDx, dy: outDy))
            }
        } else if count == 2 {
            let wy = Int16(clamping: Int((dy * 4.5).rounded()))
            let wx = Int16(clamping: Int((dx * 3.8).rounded()))
            if wy != 0 || wx != 0 {
                onSendInput?(PadLinkBinaryCodec.encodeScroll(wheelY: wy, wheelX: wx))
            }
        } else if count >= 3, !threeFingerFired, let anchor = threeFingerAnchor {
            let curAvg = averagePoint(of: Set(activeTouches.keys))
            let sdx = curAvg.x - anchor.x
            let sdy = curAvg.y - anchor.y
            if abs(sdy) > 55 && abs(sdy) > abs(sdx) {
                threeFingerFired = true
                onSendInput?(PadLinkBinaryCodec.encodeSystemAction(sdy < 0 ? .taskView : .showDesktop))
            } else if abs(sdx) > 65 && abs(sdx) > abs(sdy) {
                threeFingerFired = true
                onSendInput?(PadLinkBinaryCodec.encodeSystemAction(sdx > 0 ? .desktopLeft : .desktopRight))
            }
        }
    }

    override func touchesEnded(_ touches: Set<UITouch>, with event: UIEvent?) {
        for t in touches {
            activeTouches.removeValue(forKey: t)
        }
        if isLeftDragging && activeTouches.isEmpty {
            isLeftDragging = false
            onSendInput?(PadLinkBinaryCodec.encodeMouseButton(button: 1, action: 2))
            return
        }
        let elapsed = CACurrentMediaTime() - gestureStartTime
        if activeTouches.isEmpty && elapsed < 0.24 && totalDistance < 12 && !threeFingerFired {
            if maxTouchCountInGesture == 1 {
                onSendInput?(PadLinkBinaryCodec.encodeMouseButton(button: 1, action: 3))
            } else if maxTouchCountInGesture == 2 {
                onSendInput?(PadLinkBinaryCodec.encodeMouseButton(button: 2, action: 3))
            }
        }
    }

    override func touchesCancelled(_ touches: Set<UITouch>, with event: UIEvent?) {
        for t in touches {
            activeTouches.removeValue(forKey: t)
        }
        if isLeftDragging {
            isLeftDragging = false
            onSendInput?(PadLinkBinaryCodec.encodeMouseButton(button: 1, action: 2))
        }
    }

    private func averagePoint(of touches: Set<UITouch>) -> CGPoint {
        guard !touches.isEmpty else { return .zero }
        var sx: CGFloat = 0
        var sy: CGFloat = 0
        for t in touches {
            let p = t.location(in: self)
            sx += p.x
            sy += p.y
        }
        return CGPoint(x: sx / CGFloat(touches.count), y: sy / CGFloat(touches.count))
    }
}
