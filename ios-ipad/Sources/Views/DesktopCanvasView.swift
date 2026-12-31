import SwiftUI
import UIKit

struct DesktopCanvasView: UIViewRepresentable {
    let image: CGImage?
    let cursorNorm: CGPoint
    let cursorVisible: Bool
    let touchSubMode: DesktopTouchSubMode
    let onSendInput: (Data) -> Void

    func makeUIView(context: Context) -> DesktopCanvasUIView {
        let view = DesktopCanvasUIView()
        view.onSendInput = onSendInput
        return view
    }

    func updateUIView(_ uiView: DesktopCanvasUIView, context: Context) {
        uiView.onSendInput = onSendInput
        uiView.touchSubMode = touchSubMode
        uiView.updateFrame(image: image, cursorNorm: cursorNorm, cursorVisible: cursorVisible)
    }
}

final class DesktopCanvasUIView: UIView, UIGestureRecognizerDelegate {
    var onSendInput: ((Data) -> Void)?
    var touchSubMode: DesktopTouchSubMode = .directTouch

    private let imageLayer = CALayer()
    private let cursorDot = CAShapeLayer()
    private var lastImageSize: CGSize = CGSize(width: 1920, height: 1080)
    private var zoomScale: CGFloat = 1.0
    private var panOffset: CGPoint = .zero
    private var lastTrackpadPoint: CGPoint?
    private var lastPinchScale: CGFloat = 1.0
    private var lastPanLocation: CGPoint?
    private var activePencilTouch: UITouch?

    override init(frame: CGRect) {
        super.init(frame: frame)
        backgroundColor = UIColor(red: 0.04, green: 0.06, blue: 0.11, alpha: 1)
        isMultipleTouchEnabled = true
        clipsToBounds = true

        imageLayer.contentsGravity = .resizeAspect
        imageLayer.magnificationFilter = .linear
        imageLayer.minificationFilter = .trilinear
        layer.addSublayer(imageLayer)

        let path = UIBezierPath(ovalIn: CGRect(x: -5, y: -5, width: 10, height: 10))
        cursorDot.path = path.cgPath
        cursorDot.fillColor = UIColor.systemCyan.cgColor
        cursorDot.strokeColor = UIColor.white.cgColor
        cursorDot.lineWidth = 1.5
        cursorDot.isHidden = true
        layer.addSublayer(cursorDot)

        let pinch = UIPinchGestureRecognizer(target: self, action: #selector(handlePinch(_:)))
        pinch.delegate = self
        addGestureRecognizer(pinch)

        let twoPan = UIPanGestureRecognizer(target: self, action: #selector(handleTwoFingerPan(_:)))
        twoPan.minimumNumberOfTouches = 2
        twoPan.maximumNumberOfTouches = 2
        twoPan.delegate = self
        addGestureRecognizer(twoPan)

        let twoTap = UITapGestureRecognizer(target: self, action: #selector(handleTwoFingerTap(_:)))
        twoTap.numberOfTouchesRequired = 2
        addGestureRecognizer(twoTap)
    }

    required init?(coder: NSCoder) {
        fatalError("init(coder:) has not been implemented")
    }

    override func layoutSubviews() {
        super.layoutSubviews()
        CATransaction.begin()
        CATransaction.setDisableActions(true)
        applyLayerTransform()
        CATransaction.commit()
    }

    func updateFrame(image: CGImage?, cursorNorm: CGPoint, cursorVisible: Bool) {
        CATransaction.begin()
        CATransaction.setDisableActions(true)
        if let img = image {
            imageLayer.contents = img
            lastImageSize = CGSize(width: img.width, height: img.height)
        }
        applyLayerTransform()
        if cursorVisible {
            let contentRect = computeVideoRect()
            cursorDot.isHidden = false
            cursorDot.position = CGPoint(
                x: contentRect.minX + contentRect.width * cursorNorm.x,
                y: contentRect.minY + contentRect.height * cursorNorm.y
            )
        } else {
            cursorDot.isHidden = true
        }
        CATransaction.commit()
    }

    private func computeVideoRect() -> CGRect {
        guard bounds.width > 0, bounds.height > 0, lastImageSize.width > 0, lastImageSize.height > 0 else {
            return bounds
        }
        let viewAspect = bounds.width / bounds.height
        let imgAspect = lastImageSize.width / lastImageSize.height
        var w: CGFloat
        var h: CGFloat
        if viewAspect > imgAspect {
            h = bounds.height * zoomScale
            w = h * imgAspect
        } else {
            w = bounds.width * zoomScale
            h = w / imgAspect
        }
        let cx = bounds.midX + panOffset.x
        let cy = bounds.midY + panOffset.y
        return CGRect(x: cx - w / 2, y: cy - h / 2, width: w, height: h)
    }

    private func applyLayerTransform() {
        imageLayer.frame = computeVideoRect()
    }

    private func normalizedPoint(for location: CGPoint) -> (Double, Double)? {
        let rect = computeVideoRect()
        guard rect.width > 1, rect.height > 1 else { return nil }
        let nx = Double((location.x - rect.minX) / rect.width)
        let ny = Double((location.y - rect.minY) / rect.height)
        return (max(0, min(1, nx)), max(0, min(1, ny)))
    }

    @objc private func handlePinch(_ g: UIPinchGestureRecognizer) {
        if g.state == .began {
            lastPinchScale = zoomScale
        } else if g.state == .changed {
            zoomScale = max(1.0, min(5.0, lastPinchScale * g.scale))
            if zoomScale <= 1.02 { panOffset = .zero }
            CATransaction.begin()
            CATransaction.setDisableActions(true)
            applyLayerTransform()
            CATransaction.commit()
        }
    }

    @objc private func handleTwoFingerPan(_ g: UIPanGestureRecognizer) {
        let pt = g.location(in: self)
        if g.state == .began {
            lastPanLocation = pt
        } else if g.state == .changed, let prev = lastPanLocation {
            let dx = pt.x - prev.x
            let dy = pt.y - prev.y
            lastPanLocation = pt
            if zoomScale > 1.05 {
                panOffset.x += dx
                panOffset.y += dy
                CATransaction.begin()
                CATransaction.setDisableActions(true)
                applyLayerTransform()
                CATransaction.commit()
            } else {
                // Smooth scroll on PC when not zoomed in
                let wy = Int16(clamping: Int(dy * 3.5))
                let wx = Int16(clamping: Int(dx * 3.0))
                if wy != 0 || wx != 0 {
                    onSendInput?(PadLinkBinaryCodec.encodeScroll(wheelY: wy, wheelX: wx))
                }
            }
        } else {
            lastPanLocation = nil
        }
    }

    @objc private func handleTwoFingerTap(_ g: UITapGestureRecognizer) {
        if g.state == .ended {
            onSendInput?(PadLinkBinaryCodec.encodeMouseButton(button: 2, action: 3))
        }
    }

    func gestureRecognizer(_ gestureRecognizer: UIGestureRecognizer, shouldRecognizeSimultaneouslyWith otherGestureRecognizer: UIGestureRecognizer) -> Bool {
        true
    }

    override func touchesBegan(_ touches: Set<UITouch>, with event: UIEvent?) {
        // Automatic Apple Pencil Windows Ink passthrough over live remote desktop!
        if let pencil = touches.first(where: { $0.type == .pencil }) {
            activePencilTouch = pencil
            emitPencilTouch(pencil, phase: 1)
            return
        }
        guard activePencilTouch == nil, touches.count == 1, let t = touches.first else { return }
        let pt = t.location(in: self)
        if touchSubMode == .directTouch {
            if let (nx, ny) = normalizedPoint(for: pt) {
                onSendInput?(PadLinkBinaryCodec.encodeStylus(normX: nx, normY: ny, pressure: 0, tiltX: 0, tiltY: 0, phase: 1, isEraser: false, isBarrel: false, useWindowsInk: false))
            }
        } else {
            lastTrackpadPoint = pt
        }
    }

    override func touchesMoved(_ touches: Set<UITouch>, with event: UIEvent?) {
        if let pencil = activePencilTouch, touches.contains(pencil) {
            let list = event?.coalescedTouches(for: pencil) ?? [pencil]
            for c in list {
                emitPencilTouch(c, phase: 2)
            }
            return
        }
        guard activePencilTouch == nil, touches.count == 1, let t = touches.first else { return }
        let pt = t.location(in: self)
        if touchSubMode == .directTouch {
            if let (nx, ny) = normalizedPoint(for: pt) {
                onSendInput?(PadLinkBinaryCodec.encodeStylus(normX: nx, normY: ny, pressure: 0, tiltX: 0, tiltY: 0, phase: 2, isEraser: false, isBarrel: false, useWindowsInk: false))
            }
        } else if let prev = lastTrackpadPoint {
            let dx = Int16(clamping: Int((pt.x - prev.x) * 1.9))
            let dy = Int16(clamping: Int((pt.y - prev.y) * 1.9))
            lastTrackpadPoint = pt
            if dx != 0 || dy != 0 {
                onSendInput?(PadLinkBinaryCodec.encodeMouseMoveRel(dx: dx, dy: dy))
            }
        }
    }

    override func touchesEnded(_ touches: Set<UITouch>, with event: UIEvent?) {
        if let pencil = activePencilTouch, touches.contains(pencil) {
            emitPencilTouch(pencil, phase: 3)
            activePencilTouch = nil
            return
        }
        guard activePencilTouch == nil, let t = touches.first else { return }
        if touchSubMode == .directTouch {
            if let (nx, ny) = normalizedPoint(for: t.location(in: self)) {
                onSendInput?(PadLinkBinaryCodec.encodeStylus(normX: nx, normY: ny, pressure: 0, tiltX: 0, tiltY: 0, phase: 3, isEraser: false, isBarrel: false, useWindowsInk: false))
            }
        } else {
            if t.tapCount >= 1 && lastTrackpadPoint != nil {
                onSendInput?(PadLinkBinaryCodec.encodeMouseButton(button: 1, action: 3))
            }
            lastTrackpadPoint = nil
        }
    }

    override func touchesCancelled(_ touches: Set<UITouch>, with event: UIEvent?) {
        if let pencil = activePencilTouch, touches.contains(pencil) {
            emitPencilTouch(pencil, phase: 3)
            activePencilTouch = nil
        }
        lastTrackpadPoint = nil
    }

    private func emitPencilTouch(_ t: UITouch, phase: UInt8) {
        guard let (nx, ny) = normalizedPoint(for: t.location(in: self)) else { return }
        let maxF = max(t.maximumPossibleForce, 0.01)
        let normP = max(0.0, min(1.0, Double(t.force / maxF)))
        let pressure = UInt16((normP * 1024.0).rounded())
        let (tx, ty) = Self.tiltDegrees(for: t, in: self)
        onSendInput?(PadLinkBinaryCodec.encodeStylus(
            normX: nx,
            normY: ny,
            pressure: pressure,
            tiltX: tx,
            tiltY: ty,
            phase: phase,
            isEraser: false,
            isBarrel: false,
            useWindowsInk: true
        ))
    }

    static func tiltDegrees(for touch: UITouch, in view: UIView) -> (Int8, Int8) {
        let alt = max(0.0, min(Double.pi / 2.0, Double(touch.altitudeAngle)))
        let tiltMag = (Double.pi / 2.0 - alt) * (180.0 / Double.pi)
        let az = touch.azimuthUnitVector(in: view)
        let tx = Int8(clamping: Int((Double(az.dx) * tiltMag).rounded()))
        let ty = Int8(clamping: Int((Double(az.dy) * tiltMag).rounded()))
        return (max(-90, min(90, tx)), max(-90, min(90, ty)))
    }
}
