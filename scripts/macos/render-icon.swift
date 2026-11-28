import AppKit
import Foundation

// Renders the CoopHead clinking-mugs app icon directly into a Retina-ready Apple .icns file (or .iconset folder).
guard CommandLine.arguments.count == 2 else {
    fputs("Usage: render-icon.swift <output.icns|output.iconset>\n", stderr)
    exit(2)
}

func drawIconPNG(pixelSize: Int) -> Data {
    let rep = NSBitmapImageRep(
        bitmapDataPlanes: nil,
        pixelsWide: pixelSize,
        pixelsHigh: pixelSize,
        bitsPerSample: 8,
        samplesPerPixel: 4,
        hasAlpha: true,
        isPlanar: false,
        colorSpaceName: .deviceRGB,
        bytesPerRow: 0,
        bitsPerPixel: 0
    )!
    rep.size = NSSize(width: pixelSize, height: pixelSize)

    NSGraphicsContext.saveGraphicsState()
    NSGraphicsContext.current = NSGraphicsContext(bitmapImageRep: rep)
    let ctx = NSGraphicsContext.current!.cgContext

    // Flip to top-down 256x256 artwork coordinates with macOS Dock squircle safe padding (~8.5%).
    let s = CGFloat(pixelSize)
    let pad = s * 0.085
    let innerScale = (s - pad * 2.0) / 240.0
    ctx.translateBy(x: pad - 8.0 * innerScale, y: s - pad + 8.0 * innerScale)
    ctx.scaleBy(x: innerScale, y: -innerScale)

    let cream = NSColor(srgbRed: 0.957, green: 0.918, blue: 0.835, alpha: 1.0).cgColor
    let creamSubtle = NSColor(srgbRed: 0.957, green: 0.918, blue: 0.835, alpha: 0.18).cgColor
    let creamShine = NSColor(srgbRed: 0.957, green: 0.918, blue: 0.835, alpha: 0.55).cgColor
    let espresso = NSColor(srgbRed: 0.090, green: 0.071, blue: 0.055, alpha: 1.0).cgColor
    let gold = NSColor(srgbRed: 0.886, green: 0.671, blue: 0.180, alpha: 1.0).cgColor
    let cupRed = NSColor(srgbRed: 0.784, green: 0.196, blue: 0.180, alpha: 1.0).cgColor
    let mugGreen = NSColor(srgbRed: 0.204, green: 0.608, blue: 0.384, alpha: 1.0).cgColor

    let bgPath = CGPath(roundedRect: CGRect(x: 8, y: 8, width: 240, height: 240), cornerWidth: 54, cornerHeight: 54, transform: nil)
    ctx.addPath(bgPath)
    ctx.setFillColor(espresso)
    ctx.fillPath()

    let borderPath = CGPath(roundedRect: CGRect(x: 16, y: 16, width: 224, height: 224), cornerWidth: 46, cornerHeight: 46, transform: nil)
    ctx.addPath(borderPath)
    ctx.setStrokeColor(creamSubtle)
    ctx.setLineWidth(3)
    ctx.strokePath()

    ctx.setStrokeColor(gold)
    ctx.setLineWidth(8)
    ctx.setLineCap(.round)
    ctx.move(to: CGPoint(x: 128, y: 34)); ctx.addLine(to: CGPoint(x: 128, y: 52))
    ctx.move(to: CGPoint(x: 104, y: 42)); ctx.addLine(to: CGPoint(x: 112, y: 57))
    ctx.move(to: CGPoint(x: 152, y: 42)); ctx.addLine(to: CGPoint(x: 144, y: 57))
    ctx.strokePath()

    func drawMug(fill: CGColor) {
        ctx.setStrokeColor(cream)
        ctx.setLineWidth(11)
        ctx.setLineCap(.round)
        ctx.move(to: CGPoint(x: -36, y: -30))
        ctx.addCurve(to: CGPoint(x: -34, y: 28), control1: CGPoint(x: -74, y: -30), control2: CGPoint(x: -74, y: 28))
        ctx.strokePath()

        let body = CGMutablePath()
        body.move(to: CGPoint(x: -38, y: -48))
        body.addLine(to: CGPoint(x: 38, y: -48))
        body.addLine(to: CGPoint(x: 32, y: 46))
        body.addQuadCurve(to: CGPoint(x: 20, y: 56), control: CGPoint(x: 30, y: 56))
        body.addLine(to: CGPoint(x: -20, y: 56))
        body.addQuadCurve(to: CGPoint(x: -32, y: 46), control: CGPoint(x: -30, y: 56))
        body.closeSubpath()

        ctx.addPath(body)
        ctx.setFillColor(fill)
        ctx.fillPath()
        ctx.addPath(body)
        ctx.setStrokeColor(cream)
        ctx.setLineWidth(8)
        ctx.setLineJoin(.round)
        ctx.strokePath()

        ctx.setFillColor(cream)
        ctx.addPath(CGPath(roundedRect: CGRect(x: -44, y: -62, width: 88, height: 20), cornerWidth: 9, cornerHeight: 9, transform: nil))
        ctx.fillPath()
        ctx.fillEllipse(in: CGRect(x: -32, y: -76, width: 20, height: 20))
        ctx.fillEllipse(in: CGRect(x: -10, y: -82, width: 24, height: 24))
        ctx.fillEllipse(in: CGRect(x: 15, y: -74, width: 18, height: 18))

        ctx.setStrokeColor(creamShine)
        ctx.setLineWidth(7)
        ctx.setLineCap(.round)
        ctx.move(to: CGPoint(x: -18, y: -26))
        ctx.addLine(to: CGPoint(x: -15, y: 34))
        ctx.strokePath()
    }

    ctx.saveGState()
    ctx.translateBy(x: 88, y: 152)
    ctx.rotate(by: -17.0 * .pi / 180.0)
    drawMug(fill: cupRed)
    ctx.restoreGState()

    ctx.saveGState()
    ctx.translateBy(x: 168, y: 152)
    ctx.scaleBy(x: -1, y: 1)
    ctx.rotate(by: -17.0 * .pi / 180.0)
    drawMug(fill: mugGreen)
    ctx.restoreGState()

    NSGraphicsContext.restoreGraphicsState()
    return rep.representation(using: .png, properties: [:])!
}

func appendUInt32BE(_ value: UInt32, to data: inout Data) {
    var big = value.bigEndian
    withUnsafeBytes(of: &big) { data.append(contentsOf: $0) }
}

let targetURL = URL(fileURLWithPath: CommandLine.arguments[1])
if targetURL.pathExtension.lowercased() == "icns" {
    let chunks: [(String, Int)] = [
        ("icp4", 16),
        ("ic11", 32),
        ("icp5", 32),
        ("ic12", 64),
        ("ic07", 128),
        ("ic13", 256),
        ("ic08", 256),
        ("ic14", 512),
        ("ic09", 512),
        ("ic10", 1024)
    ]

    var body = Data()
    for (tag, px) in chunks {
        let png = drawIconPNG(pixelSize: px)
        body.append(contentsOf: tag.utf8)
        appendUInt32BE(UInt32(8 + png.count), to: &body)
        body.append(png)
    }

    var icns = Data("icns".utf8)
    appendUInt32BE(UInt32(8 + body.count), to: &icns)
    icns.append(body)

    try FileManager.default.createDirectory(at: targetURL.deletingLastPathComponent(), withIntermediateDirectories: true)
    try icns.write(to: targetURL, options: .atomic)
} else {
    let specs: [(String, Int)] = [
        ("icon_16x16.png", 16),
        ("icon_16x16@2x.png", 32),
        ("icon_32x32.png", 32),
        ("icon_32x32@2x.png", 64),
        ("icon_128x128.png", 128),
        ("icon_128x128@2x.png", 256),
        ("icon_256x256.png", 256),
        ("icon_256x256@2x.png", 512),
        ("icon_512x512.png", 512),
        ("icon_512x512@2x.png", 1024)
    ]
    try FileManager.default.createDirectory(at: targetURL, withIntermediateDirectories: true)
    for (filename, px) in specs {
        try drawIconPNG(pixelSize: px).write(to: targetURL.appendingPathComponent(filename))
    }
}
