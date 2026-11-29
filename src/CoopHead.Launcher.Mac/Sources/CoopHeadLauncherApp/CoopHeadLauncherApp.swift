import AppKit
import CoopHeadLauncherCore
import SwiftUI

@main
struct CoopHeadLauncherApp: App {
    @StateObject private var viewModel = LauncherViewModel()
    @AppStorage("coophead.appearance") private var appearanceRaw: String = LauncherAppearance.system.rawValue

    private var appearanceBinding: Binding<LauncherAppearance> {
        Binding(
            get: { LauncherAppearance(rawValue: appearanceRaw) ?? .system },
            set: { newValue in
                appearanceRaw = newValue.rawValue
                NSApp.appearance = newValue.nsAppearance
            }
        )
    }

    private var currentAppearance: LauncherAppearance {
        LauncherAppearance(rawValue: appearanceRaw) ?? .system
    }

    var body: some Scene {
        Window("CoopHead", id: "main") {
            ContentView(viewModel: viewModel, appearance: appearanceBinding)
                .preferredColorScheme(currentAppearance.colorScheme)
                .onAppear {
                    NSApp.setActivationPolicy(.regular)
                    NSApp.appearance = currentAppearance.nsAppearance
                    NSApp.activate(ignoringOtherApps: true)
                }
        }
        .windowStyle(.hiddenTitleBar)
        .windowResizability(.contentMinSize)
        .defaultSize(width: 540, height: 650)
        .commands {
            CommandGroup(after: .appInfo) {
                Button("Check for Updates…") {
                    Task { await viewModel.checkForUpdates(refreshVersions: true) }
                }
                .keyboardShortcut("r", modifiers: [.command, .shift])
                .disabled(viewModel.isBusy || viewModel.isCheckingUpdates)

                Menu("Appearance") {
                    Picker("Appearance", selection: appearanceBinding) {
                        ForEach(LauncherAppearance.allCases) { mode in
                            Text(mode.label).tag(mode)
                        }
                    }
                }
            }

            CommandGroup(replacing: .newItem) {
                Button("Locate Cuphead…") {
                    viewModel.locateCuphead()
                }
                .keyboardShortcut("o", modifiers: [.command])
                .disabled(viewModel.isBusy)

                Divider()

                Button(viewModel.primaryInstalls ? "Install CoopHead" : "Launch Cuphead") {
                    Task { await viewModel.performPrimaryAction() }
                }
                .keyboardShortcut("l", modifiers: [.command])
                .disabled(!viewModel.canLaunch)

                Button("Launch Twin Test") {
                    viewModel.launchTwinTest()
                }
                .keyboardShortcut("t", modifiers: [.command])
                .disabled(!viewModel.canTwinTest)
            }

            CommandMenu("CoopHead") {
                Button("Repair Installation") {
                    Task { await viewModel.installOrRepair(forceBepInEx: viewModel.forceReinstallBepInEx) }
                }
                .keyboardShortcut("r", modifiers: [.command, .option])
                .disabled(!viewModel.canModifyInstall || !viewModel.installStatus.isCoopHeadInstalled)

                Button("Copy Steam Launch Option") {
                    viewModel.copySteamLaunchOption()
                }
                .keyboardShortcut("c", modifiers: [.command, .shift])
                .disabled(!viewModel.installStatus.isValidGameDirectory)

                Button("Open BepInEx Logs") {
                    viewModel.openBepInExLogs()
                }
                .keyboardShortcut("l", modifiers: [.command, .shift])
                .disabled(!viewModel.installStatus.isValidGameDirectory)
            }

            CommandGroup(replacing: .help) {
                Button("CoopHead on GitHub") {
                    viewModel.openGitHub()
                }
            }
        }
    }
}
