import SwiftUI

/// Vector rendering of the CoopHead clinking-mugs logo (`Assets/CoopHead.svg`, 256×256 canvas).
struct ClinkingMugsLogo: View {
    var size: CGFloat = 48

    var body: some View {
        Canvas { context, canvasSize in
            let scale = min(canvasSize.width, canvasSize.height) / 256.0
            context.scaleBy(x: scale, y: scale)

            let cream = Color(red: 0.957, green: 0.918, blue: 0.835)
            let espresso = Color(red: 0.090, green: 0.071, blue: 0.055)
            let gold = Color(red: 0.886, green: 0.671, blue: 0.180)
            let cupRed = Color(red: 0.784, green: 0.196, blue: 0.180)
            let mugGreen = Color(red: 0.204, green: 0.608, blue: 0.384)

            // Outer squircle & subtle inner cream trim
            let outer = Path(roundedRect: CGRect(x: 8, y: 8, width: 240, height: 240), cornerRadius: 54)
            context.fill(outer, with: .color(espresso))

            let inner = Path(roundedRect: CGRect(x: 16, y: 16, width: 224, height: 224), cornerRadius: 46)
            context.stroke(inner, with: .color(cream.opacity(0.18)), lineWidth: 3)

            // Celebration spark rays
            var rays = Path()
            rays.move(to: CGPoint(x: 128, y: 34))
            rays.addLine(to: CGPoint(x: 128, y: 52))
            rays.move(to: CGPoint(x: 104, y: 42))
            rays.addLine(to: CGPoint(x: 112, y: 57))
            rays.move(to: CGPoint(x: 152, y: 42))
            rays.addLine(to: CGPoint(x: 144, y: 57))
            context.stroke(rays, with: .color(gold), style: StrokeStyle(lineWidth: 8, lineCap: .round))

            // Left Cuphead red mug: translate(88, 152) rotate(-17deg)
            context.drawLayer { layer in
                layer.translateBy(x: 88, y: 152)
                layer.rotate(by: .degrees(-17))
                drawMug(in: &layer, fill: cupRed, cream: cream)
            }

            // Right Mugman green mug: translate(168, 152) scale(-1, 1) rotate(-17deg)
            context.drawLayer { layer in
                layer.translateBy(x: 168, y: 152)
                layer.scaleBy(x: -1, y: 1)
                layer.rotate(by: .degrees(-17))
                drawMug(in: &layer, fill: mugGreen, cream: cream)
            }
        }
        .frame(width: size, height: size)
        .shadow(color: .black.opacity(0.28), radius: 5, y: 2)
    }

    private func drawMug(in context: inout GraphicsContext, fill: Color, cream: Color) {
        var handle = Path()
        handle.move(to: CGPoint(x: -36, y: -30))
        handle.addCurve(to: CGPoint(x: -34, y: 28),
                        control1: CGPoint(x: -74, y: -30),
                        control2: CGPoint(x: -74, y: 28))
        context.stroke(handle, with: .color(cream), style: StrokeStyle(lineWidth: 11, lineCap: .round))

        var body = Path()
        body.move(to: CGPoint(x: -38, y: -48))
        body.addLine(to: CGPoint(x: 38, y: -48))
        body.addLine(to: CGPoint(x: 32, y: 46))
        body.addQuadCurve(to: CGPoint(x: 20, y: 56), control: CGPoint(x: 30, y: 56))
        body.addLine(to: CGPoint(x: -20, y: 56))
        body.addQuadCurve(to: CGPoint(x: -32, y: 46), control: CGPoint(x: -30, y: 56))
        body.closeSubpath()
        context.fill(body, with: .color(fill))
        context.stroke(body, with: .color(cream), style: StrokeStyle(lineWidth: 8, lineJoin: .round))

        let rim = Path(roundedRect: CGRect(x: -44, y: -62, width: 88, height: 20), cornerRadius: 9)
        context.fill(rim, with: .color(cream))

        context.fill(Path(ellipseIn: CGRect(x: -32, y: -76, width: 20, height: 20)), with: .color(cream))
        context.fill(Path(ellipseIn: CGRect(x: -10, y: -82, width: 24, height: 24)), with: .color(cream))
        context.fill(Path(ellipseIn: CGRect(x: 15, y: -74, width: 18, height: 18)), with: .color(cream))

        var shine = Path()
        shine.move(to: CGPoint(x: -18, y: -26))
        shine.addLine(to: CGPoint(x: -15, y: 34))
        context.stroke(shine, with: .color(cream.opacity(0.55)), style: StrokeStyle(lineWidth: 7, lineCap: .round))
    }
}
