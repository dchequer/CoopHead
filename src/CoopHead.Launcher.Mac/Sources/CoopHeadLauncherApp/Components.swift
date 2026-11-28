import AppKit
import SwiftUI

/// Translucent macOS window vibrancy backdrop tinted by our adaptive theme canvas.
struct VisualEffectBackground: NSViewRepresentable {
    var material: NSVisualEffectView.Material = .hudWindow

    func makeNSView(context: Context) -> NSVisualEffectView {
        let view = NSVisualEffectView()
        view.material = material
        view.blendingMode = .behindWindow
        view.state = .active
        return view
    }

    func updateNSView(_ nsView: NSVisualEffectView, context: Context) {
        if nsView.material != material {
            nsView.material = material
        }
        nsView.blendingMode = .behindWindow
        nsView.state = .active
    }
}

/// Configures the hosting `NSWindow` for seamless macOS titlebar integration, resizing, and background dragging.
struct WindowConfigurator: NSViewRepresentable {
    var onTitlebarHeightChange: (CGFloat) -> Void = { _ in }

    func makeNSView(context: Context) -> NSView {
        let view = ConfiguratorNSView()
        view.onTitlebarHeightChange = onTitlebarHeightChange
        return view
    }

    func updateNSView(_ nsView: NSView, context: Context) {
        if let view = nsView as? ConfiguratorNSView {
            view.onTitlebarHeightChange = onTitlebarHeightChange
            view.configureIfNeeded()
        }
    }

    private final class ConfiguratorNSView: NSView {
        var onTitlebarHeightChange: (CGFloat) -> Void = { _ in }
        private weak var configuredWindow: NSWindow?

        override func hitTest(_ point: NSPoint) -> NSView? {
            // Never intercept clicks or window-background drags.
            nil
        }

        override func viewDidMoveToWindow() {
            super.viewDidMoveToWindow()
            configureIfNeeded()
            DispatchQueue.main.async { [weak self] in
                self?.configureIfNeeded()
            }
        }

        override func layout() {
            super.layout()
            reportTitlebarHeight()
        }

        func configureIfNeeded() {
            guard let window else { return }
            if configuredWindow !== window {
                configuredWindow = window
                window.titlebarAppearsTransparent = true
                window.titleVisibility = .hidden
                window.isMovableByWindowBackground = true
                window.isOpaque = false
                window.backgroundColor = .clear
                window.styleMask.insert(.fullSizeContentView)
                window.styleMask.insert(.resizable)
            }
            reportTitlebarHeight()
        }

        private func reportTitlebarHeight() {
            guard let window else { return }
            let measured = window.frame.height - window.contentLayoutRect.height
            if measured >= 24 {
                onTitlebarHeightChange(measured)
            }
        }
    }
}

/// Compact hover-highlighted button style for titlebar icon controls (`↻`, `⋯`).
struct TitlebarIconButtonStyle: ButtonStyle {
    @Environment(\.isEnabled) private var isEnabled
    @State private var isHovered = false

    func makeBody(configuration: Configuration) -> some View {
        configuration.label
            .frame(width: 26, height: 24)
            .background(
                RoundedRectangle(cornerRadius: 6, style: .continuous)
                    .fill(Theme.secondarySurface.opacity(configuration.isPressed ? 2.2 : (isHovered && isEnabled ? 1.5 : 0.0)))
            )
            .contentShape(RoundedRectangle(cornerRadius: 6, style: .continuous))
            .opacity(isEnabled ? 1.0 : 0.45)
            .onHover { hovering in
                isHovered = hovering
            }
    }
}

/// Tactile 1930s Cuphead enamel button with cream rim and physical press-down lip.
struct EnamelPrimaryButtonStyle: ButtonStyle {
    @Environment(\.isEnabled) private var isEnabled
    @State private var isHovered = false

    func makeBody(configuration: Configuration) -> some View {
        let pressed = configuration.isPressed && isEnabled
        let fill: Color = {
            if pressed { return Theme.cupRedPress }
            if isHovered && isEnabled { return Theme.cupRedHover }
            return Theme.cupRed
        }()

        ZStack(alignment: .top) {
            RoundedRectangle(cornerRadius: 12, style: .continuous)
                .fill(Theme.cupRedLip)
                .padding(.top, 5)

            configuration.label
                .font(CoopTypography.marquee(size: 22))
                .tracking(1.1)
                .foregroundStyle(Theme.ctaText)
                .frame(maxWidth: .infinity)
                .frame(height: 52)
                .background(
                    RoundedRectangle(cornerRadius: 12, style: .continuous)
                        .fill(fill)
                )
                .overlay(
                    RoundedRectangle(cornerRadius: 12, style: .continuous)
                        .stroke(Theme.ctaCreamRim, lineWidth: 2.2)
                )
                .offset(y: pressed ? 4 : 0)
        }
        .frame(height: 57)
        .opacity(isEnabled ? 1.0 : 0.45)
        .animation(.easeOut(duration: 0.08), value: pressed)
        .onHover { hovering in
            isHovered = hovering
        }
    }
}

/// Subtle ghost/pill button style for secondary controls (`Twin Test`, `Update Now`).
struct SecondaryPillButtonStyle: ButtonStyle {
    var accentedGold: Bool = false
    @Environment(\.isEnabled) private var isEnabled
    @State private var isHovered = false

    func makeBody(configuration: Configuration) -> some View {
        configuration.label
            .padding(.horizontal, 12)
            .padding(.vertical, 7)
            .background(
                RoundedRectangle(cornerRadius: 8, style: .continuous)
                    .fill(accentedGold
                          ? Theme.marqueeGoldAccent.opacity(configuration.isPressed ? 0.24 : (isHovered ? 0.18 : 0.12))
                          : Theme.secondarySurface.opacity(configuration.isPressed ? 1.8 : (isHovered ? 1.4 : 1.0)))
            )
            .overlay(
                RoundedRectangle(cornerRadius: 8, style: .continuous)
                    .stroke(accentedGold ? Theme.marqueeGoldAccent.opacity(0.55) : Theme.hairlineBorder, lineWidth: 1)
            )
            .opacity(isEnabled ? 1.0 : 0.45)
            .onHover { hovering in
                isHovered = hovering
            }
    }
}

/// Top status banner showing current installation/update readiness and inline progress.
struct StatusBannerView: View {
    let kind: Theme.BannerKind
    let symbolName: String
    let title: String
    let subtitle: String
    let isBusy: Bool
    let progressPercent: Int
    var inlineActionTitle: String? = nil
    var onInlineAction: (() -> Void)? = nil

    var body: some View {
        VStack(alignment: .leading, spacing: 11) {
            HStack(spacing: 14) {
                ZStack {
                    Circle()
                        .fill(kind.badgeFill.opacity(0.24))
                        .frame(width: 46, height: 46)
                    Circle()
                        .fill(kind.badgeFill)
                        .frame(width: 36, height: 36)
                    Image(systemName: symbolName)
                        .font(.system(size: 16, weight: .bold))
                        .foregroundStyle(.white)
                }

                VStack(alignment: .leading, spacing: 2) {
                    Text(title)
                        .font(CoopTypography.marquee(size: 21))
                        .foregroundStyle(Theme.inkPrimary)
                    Text(subtitle)
                        .font(.system(size: 12.5))
                        .foregroundStyle(Theme.inkSecondary)
                        .fixedSize(horizontal: false, vertical: true)
                }

                Spacer(minLength: 4)

                if let inlineActionTitle, let onInlineAction {
                    Button(inlineActionTitle, action: onInlineAction)
                        .buttonStyle(.plain)
                        .font(.system(size: 12, weight: .semibold))
                        .foregroundStyle(.white)
                        .padding(.horizontal, 11)
                        .padding(.vertical, 6)
                        .background(
                            RoundedRectangle(cornerRadius: 8, style: .continuous)
                                .fill(Theme.alertCrimson)
                        )
                }
            }

            if isBusy {
                HStack(spacing: 10) {
                    GeometryReader { geo in
                        ZStack(alignment: .leading) {
                            Capsule()
                                .fill(Theme.recessedWell.opacity(0.75))
                            Capsule()
                                .fill(Theme.marqueeGoldAccent)
                                .frame(width: max(6, geo.size.width * CGFloat(min(max(progressPercent, 0), 100)) / 100.0))
                                .animation(.easeInOut(duration: 0.2), value: progressPercent)
                        }
                    }
                    .frame(height: 7)

                    Text("\(progressPercent)%")
                        .font(.system(size: 11.5, weight: .medium).monospacedDigit())
                        .foregroundStyle(Theme.inkSecondary)
                        .frame(width: 34, alignment: .trailing)
                }
            }
        }
        .padding(14)
        .background(
            RoundedRectangle(cornerRadius: 14, style: .continuous)
                .fill(LinearGradient(colors: kind.gradientColors, startPoint: .leading, endPoint: .trailing))
        )
        .overlay(
            RoundedRectangle(cornerRadius: 14, style: .continuous)
                .stroke(kind.borderColor, lineWidth: 1.2)
        )
    }
}

/// Centered vertical 3-step instructions connected down the horizontal middle.
struct VerticalStepTimelineView: View {
    var body: some View {
        VStack(spacing: 0) {
            stepRow(number: "1") {
                Text("Launch Cuphead here")
            }

            verticalConnector

            stepRow(number: "2") {
                HStack(spacing: 5) {
                    Text("Pick")
                    Text("MULTIPLAYER")
                        .font(CoopTypography.marquee(size: 14))
                        .foregroundStyle(Theme.marqueeGold)
                    Text("or press")
                        .foregroundStyle(Theme.inkSecondary)
                    Text("Fn+F9")
                        .font(.system(size: 11, weight: .bold, design: .monospaced))
                        .foregroundStyle(Theme.keycapInk)
                        .padding(.horizontal, 6)
                        .padding(.vertical, 2)
                        .background(
                            RoundedRectangle(cornerRadius: 5, style: .continuous)
                                .fill(Theme.keycapFace)
                                .shadow(color: Theme.keycapEdge, radius: 0, y: 2)
                        )
                }
            }

            verticalConnector

            stepRow(number: "3") {
                Text("Invite a friend on Steam")
            }
        }
        .frame(maxWidth: .infinity)
        .padding(.vertical, 12)
        .padding(.horizontal, 14)
        .background(
            RoundedRectangle(cornerRadius: 12, style: .continuous)
                .fill(Theme.cardPlate)
        )
        .overlay(
            RoundedRectangle(cornerRadius: 12, style: .continuous)
                .stroke(Theme.hairlineBorder, lineWidth: 1)
        )
    }

    private var verticalConnector: some View {
        Rectangle()
            .fill(Theme.marqueeGoldAccent.opacity(0.45))
            .frame(width: 1.5, height: 12)
            .padding(.vertical, 4)
            .frame(maxWidth: .infinity, alignment: .center)
    }

    private func stepRow<Content: View>(number: String, @ViewBuilder label: () -> Content) -> some View {
        HStack(spacing: 8) {
            Text(number)
                .font(CoopTypography.marquee(size: 13))
                .foregroundStyle(Theme.marqueeGold)
                .frame(width: 21, height: 21)
                .overlay(
                    Circle()
                        .stroke(Theme.marqueeGoldAccent, lineWidth: 1.3)
                )

            label()
                .font(.system(size: 13))
                .foregroundStyle(Theme.inkPrimary)
        }
        .frame(maxWidth: .infinity, alignment: .center)
    }
}
