import AppKit
import SwiftUI

/// User-selectable appearance override; defaults to following macOS System Appearance.
public enum LauncherAppearance: String, CaseIterable, Identifiable {
    case system
    case dark
    case light

    public var id: String { rawValue }

    public var label: String {
        switch self {
        case .system: return "Match macOS"
        case .dark: return "Projection Booth (Dark)"
        case .light: return "Celluloid Cream (Light)"
        }
    }

    public var nsAppearance: NSAppearance? {
        switch self {
        case .system: return nil
        case .dark: return NSAppearance(named: .darkAqua)
        case .light: return NSAppearance(named: .aqua)
        }
    }

    public var colorScheme: ColorScheme? {
        switch self {
        case .system: return nil
        case .dark: return .dark
        case .light: return .light
        }
    }
}

/// Adaptive "Inkwell & Frosted Glass" color tokens calibrated for Dark & Light macOS appearances.
enum Theme {
    static let canvasBase = adaptive(dark: NSColor(srgbRed: 0.086, green: 0.071, blue: 0.055, alpha: 0.74),
                                     light: NSColor(srgbRed: 0.957, green: 0.925, blue: 0.863, alpha: 0.80))

    static let titlebarSheenTop = adaptive(
        dark: NSColor(srgbRed: 1.0, green: 0.97, blue: 0.92, alpha: 0.06),
        light: NSColor(srgbRed: 1.0, green: 1.0, blue: 1.0, alpha: 0.34)
    )
    static let titlebarSheenBottom = adaptive(
        dark: NSColor(srgbRed: 1.0, green: 0.97, blue: 0.92, alpha: 0.015),
        light: NSColor(srgbRed: 1.0, green: 1.0, blue: 1.0, alpha: 0.10)
    )
    static let titlebarTopSpecular = adaptive(
        dark: NSColor(srgbRed: 1.0, green: 0.97, blue: 0.92, alpha: 0.13),
        light: NSColor(srgbRed: 1.0, green: 1.0, blue: 1.0, alpha: 0.55)
    )

    static let cardPlate = adaptive(darkHex: 0x211B16, lightHex: 0xFCF8EE)
    static let recessedWell = adaptive(darkHex: 0x120E0B, lightHex: 0xEAE0CA)

    static let hairlineBorder = adaptive(
        dark: NSColor(srgbRed: 0.957, green: 0.918, blue: 0.835, alpha: 0.11),
        light: NSColor(srgbRed: 0.122, green: 0.094, blue: 0.071, alpha: 0.12)
    )
    static let wellBorder = adaptive(
        dark: NSColor(srgbRed: 0.957, green: 0.918, blue: 0.835, alpha: 0.09),
        light: NSColor(srgbRed: 0.122, green: 0.094, blue: 0.071, alpha: 0.11)
    )
    static let secondarySurface = adaptive(
        dark: NSColor(srgbRed: 0.957, green: 0.918, blue: 0.835, alpha: 0.06),
        light: NSColor(srgbRed: 0.122, green: 0.094, blue: 0.071, alpha: 0.05)
    )

    static let inkPrimary = adaptive(darkHex: 0xF4EAD5, lightHex: 0x1F1812)
    static let inkSecondary = adaptive(darkHex: 0xB3A389, lightHex: 0x685947)
    static let inkMuted = adaptive(darkHex: 0x7E705D, lightHex: 0x8B7B67)

    static let cupRed = adaptive(darkHex: 0xC8322E, lightHex: 0xC42A2A)
    static let cupRedHover = adaptive(darkHex: 0xD93D38, lightHex: 0xD43636)
    static let cupRedPress = adaptive(darkHex: 0xA82420, lightHex: 0xA31F1F)
    static let cupRedLip = adaptive(darkHex: 0x7B1816, lightHex: 0x781616)
    static let ctaCreamRim = Color(red: 0.957, green: 0.918, blue: 0.835)
    static let ctaText = Color(red: 0.957, green: 0.918, blue: 0.835)

    static let mugGreen = adaptive(darkHex: 0x349B62, lightHex: 0x237D4B)
    static let marqueeGold = adaptive(darkHex: 0xE2AB2E, lightHex: 0x9E6A08)
    static let marqueeGoldAccent = adaptive(darkHex: 0xE2AB2E, lightHex: 0xB98012)
    static let alertCrimson = adaptive(darkHex: 0xDF5A50, lightHex: 0xC53930)

    static let keycapFace = Color(red: 0.957, green: 0.918, blue: 0.835)
    static let keycapInk = Color(red: 0.086, green: 0.071, blue: 0.055)
    static let keycapEdge = Color(red: 0.647, green: 0.588, blue: 0.482)

    enum BannerKind {
        case good, warn, bad, busy

        var gradientColors: [Color] {
            switch self {
            case .good:
                return [adaptive(darkHex: 0x1E3E2C, lightHex: 0xE2F3E8), adaptive(darkHex: 0x162B1F, lightHex: 0xD5EBDD)]
            case .warn:
                return [adaptive(darkHex: 0x3D2E16, lightHex: 0xFBF0D6), adaptive(darkHex: 0x281E10, lightHex: 0xF4E4BE)]
            case .bad:
                return [adaptive(darkHex: 0x431E1C, lightHex: 0xFCE7E5), adaptive(darkHex: 0x2A1413, lightHex: 0xF5D7D4)]
            case .busy:
                return [adaptive(darkHex: 0x2D251E, lightHex: 0xEDE3CF), adaptive(darkHex: 0x211B16, lightHex: 0xE4D8BF)]
            }
        }

        var borderColor: Color {
            switch self {
            case .good: return adaptive(darkHex: 0x397B55, lightHex: 0x76BA91)
            case .warn: return adaptive(darkHex: 0x8E6B23, lightHex: 0xD7B05A)
            case .bad:  return adaptive(darkHex: 0x8C3B35, lightHex: 0xDF8F89)
            case .busy: return adaptive(darkHex: 0x4F4236, lightHex: 0xB7A68B)
            }
        }

        var badgeFill: Color {
            switch self {
            case .good: return Theme.mugGreen
            case .warn: return Theme.marqueeGoldAccent
            case .bad:  return Theme.alertCrimson
            case .busy: return Theme.inkMuted
            }
        }
    }

    private static func adaptive(darkHex: UInt32, lightHex: UInt32) -> Color {
        adaptive(dark: nsColor(hex: darkHex), light: nsColor(hex: lightHex))
    }

    private static func adaptive(dark: NSColor, light: NSColor) -> Color {
        Color(nsColor: NSColor(name: nil) { appearance in
            let best = appearance.bestMatch(from: [.darkAqua, .aqua])
            return best == .aqua ? light : dark
        })
    }

    private static func nsColor(hex: UInt32, alpha: CGFloat = 1.0) -> NSColor {
        NSColor(
            srgbRed: CGFloat((hex >> 16) & 0xFF) / 255.0,
            green: CGFloat((hex >> 8) & 0xFF) / 255.0,
            blue: CGFloat(hex & 0xFF) / 255.0,
            alpha: alpha
        )
    }
}

/// Built-in macOS fonts honoring CoopHead's 1930s marquee + Apple HIG body pairing.
enum CoopTypography {
    static func wordmark(size: CGFloat = 26) -> Font {
        for candidate in ["Rockwell-Bold", "Rockwell"] {
            if NSFont(name: candidate, size: size) != nil {
                return .custom(candidate, size: size)
            }
        }
        return .system(size: size, weight: .heavy, design: .serif)
    }

    static func marquee(size: CGFloat) -> Font {
        for candidate in ["DINCondensed-Bold", "AvenirNextCondensed-Bold"] {
            if NSFont(name: candidate, size: size) != nil {
                return .custom(candidate, size: size)
            }
        }
        return .system(size: size, weight: .bold)
    }
}
