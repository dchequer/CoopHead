import AppKit
import CoopHeadLauncherCore
import Foundation
import SwiftUI
import UniformTypeIdentifiers

/// Drives launcher state, GitHub release checks, BepInEx/plugin installation, and macOS game launch.
@MainActor
final class LauncherViewModel: ObservableObject {
    @Published var cupheadDirURL: URL?
    @Published var installStatus: InstallStatus = InstallStatus()
    @Published var latestRelease: UpdateManifest?
    @Published var updateCheckError: String?
    @Published var isCheckingUpdates: Bool = false

    @Published var isBusy: Bool = false
    @Published var busyTitle: String = "WORKING..."
    @Published var progressPercent: Int = 0
    @Published var progressMessage: String = ""

    @Published var forceReinstallBepInEx: Bool = false
    @Published var removeBepInExOnUninstall: Bool = false
    @Published var swapTwinRoles: Bool = false
    @Published var showOptions: Bool = false

    @Published var toastMessage: String?
    @Published var activeErrorMessage: String?
    @Published var showErrorAlert: Bool = false
    @Published var showUninstallConfirm: Bool = false
    @Published var showOfflineLaunchPrompt: Bool = false
    @Published var offlineLaunchPromptReason: String = ""

    private let updater: PluginUpdater
    private var workspaceObservers: [NSObjectProtocol] = []
    private let launcherVersion: String

    init(updater: PluginUpdater = PluginUpdater()) {
        self.updater = updater
        self.launcherVersion = Bundle.main.infoDictionary?["CFBundleShortVersionString"] as? String ?? "0.1.0"
        observeWorkspaceApps()
    }

    deinit {
        for observer in workspaceObservers {
            NSWorkspace.shared.notificationCenter.removeObserver(observer)
        }
    }

    // MARK: - Lifecycle

    func bootstrap() async {
        autoDetectCuphead()
        await checkForUpdates()
    }

    func autoDetectCuphead() {
        cupheadDirURL = SteamLibraryLocator.findCupheadDirectory()
        refreshStatus()
    }

    func refreshStatus() {
        let running = GameLauncher.isCupheadRunning(in: cupheadDirURL)
        installStatus = ModInstaller.inspect(directory: cupheadDirURL, isGameRunning: running)
    }

    // MARK: - Derived UI State

    var formattedDisplayPath: String {
        guard let url = cupheadDirURL else {
            return "Cuphead.app not found automatically"
        }
        return SteamLibraryLocator.displayPath(url)
    }

    var isUpdateAvailable: Bool {
        guard let latestRelease, let cupheadDirURL, installStatus.isValidGameDirectory, installStatus.isCoopHeadInstalled else {
            return false
        }
        return !PluginUpdater.isInstalledUpToDate(in: cupheadDirURL, manifest: latestRelease)
    }

    var primaryInstalls: Bool {
        installStatus.isValidGameDirectory && !installStatus.isCoopHeadInstalled
    }

    var versionBadgeText: String {
        if installStatus.isCoopHeadInstalled, let installed = installStatus.installedManifest {
            return "v" + PluginUpdater.formatBuildLabel(installed)
        }
        if installStatus.isCoopHeadInstalled, !installStatus.installedPluginVersion.isEmpty {
            let trimmed = PluginUpdater.trimBuildMetadata(installStatus.installedPluginVersion)
            return trimmed == "Local build" ? "local" : "v" + trimmed
        }
        return "v" + launcherVersion
    }

    var versionBadgeHelp: String {
        if installStatus.isCoopHeadInstalled, let installed = installStatus.installedManifest {
            return "Installed plugin\n\(describe(installed))\n\nLauncher v\(launcherVersion)"
        }
        if installStatus.isCoopHeadInstalled {
            return "Installed plugin (\(installStatus.installedPluginVersion))\nLauncher v\(launcherVersion)"
        }
        return "CoopHead macOS Launcher v\(launcherVersion)\nPlugin not installed yet."
    }

    var latestReleaseMetaLine: String {
        if let latest = latestRelease {
            return "Latest release: \(describe(latest).replacingOccurrences(of: "\n", with: " · ")) · Launcher v\(launcherVersion)"
        }
        return "Update check: \(updateCheckError ?? "checking...") · Launcher v\(launcherVersion)"
    }

    var bannerPresentation: (kind: Theme.BannerKind, icon: String, title: String, subtitle: String, showLocate: Bool) {
        if isBusy {
            return (.busy, "ellipsis", busyTitle, progressMessage, false)
        }
        if !installStatus.isValidGameDirectory {
            return (.bad, "xmark", "CUPHEAD NOT FOUND", "Select Cuphead.app inside your Steam library folder.", true)
        }
        if installStatus.isGameRunning {
            let sub = installStatus.isCoopHeadInstalled
                ? "Have fun! Close the game before repairing or uninstalling."
                : "Close Cuphead before installing CoopHead."
            return (.warn, "exclamationmark", "CUPHEAD IS RUNNING", sub, false)
        }
        let latestLabel = latestRelease.map { "v" + PluginUpdater.formatBuildLabel($0) }
        if !installStatus.isCoopHeadInstalled {
            let what = installStatus.isBepInExInstalled ? "" : "BepInEx Universal and "
            let sub = latestLabel.map { "Downloads & installs \(what)CoopHead \($0)." }
                ?? "Connect to the internet to fetch BepInEx and the latest CoopHead build."
            return (.warn, "arrow.down.to.line", "READY TO INSTALL", sub, false)
        }
        if isCheckingUpdates {
            return (.busy, "ellipsis", "CHECKING FOR UPDATES", "Looking for the latest CoopHead release...", false)
        }
        if isUpdateAvailable, let latestLabel {
            return (.warn, "arrow.down.to.line", "UPDATE AVAILABLE",
                    "CoopHead \(latestLabel) installs when you launch, or click Update Now.", false)
        }
        if latestRelease == nil {
            return (.good, "checkmark", "READY TO PLAY",
                    "Could not reach GitHub; launching with your installed version.", false)
        }
        return (.good, "checkmark", "READY TO PLAY", "BepInEx Universal and CoopHead are up to date.", false)
    }

    var bepInExStatus: (text: String, color: SwiftUI.Color) {
        guard installStatus.isValidGameDirectory else {
            return ("—", Theme.inkMuted)
        }
        return installStatus.isBepInExInstalled
            ? ("Installed · Universal", Theme.mugGreen)
            : ("Downloads on install", Theme.marqueeGold)
    }

    var pluginStatus: (text: String, color: SwiftUI.Color) {
        guard installStatus.isValidGameDirectory else {
            return ("—", Theme.inkMuted)
        }
        let latestLabel = latestRelease.map { "v" + PluginUpdater.formatBuildLabel($0) }
        if !installStatus.isCoopHeadInstalled {
            return (latestLabel.map { "Not installed · \($0)" } ?? "Not installed", Theme.marqueeGold)
        }
        let installedLabel: String = {
            if let manifest = installStatus.installedManifest {
                return "v" + PluginUpdater.formatBuildLabel(manifest)
            }
            let trimmed = PluginUpdater.trimBuildMetadata(installStatus.installedPluginVersion)
            return trimmed == "Local build" ? "Local build" : "v" + trimmed
        }()
        if isUpdateAvailable, let latestLabel {
            return ("\(installedLabel) → \(latestLabel)", Theme.marqueeGold)
        }
        if latestRelease != nil {
            return ("\(installedLabel) · Latest", Theme.mugGreen)
        }
        return (installedLabel, Theme.mugGreen)
    }

    var canModifyInstall: Bool {
        !isBusy && installStatus.isValidGameDirectory && !installStatus.isGameRunning
    }

    var canLaunch: Bool {
        !isBusy && installStatus.isValidGameDirectory && (!primaryInstalls || !installStatus.isGameRunning)
    }

    var canTwinTest: Bool {
        !isBusy && installStatus.isValidGameDirectory && installStatus.isCoopHeadInstalled && installStatus.isBepInExInstalled && !installStatus.isGameRunning
    }

    // MARK: - Actions

    @discardableResult
    func checkForUpdates() async -> UpdateManifest? {
        isCheckingUpdates = true
        refreshStatus()
        defer {
            isCheckingUpdates = false
            refreshStatus()
        }

        do {
            latestRelease = try await updater.fetchLatestManifest()
            updateCheckError = nil
        } catch {
            latestRelease = nil
            updateCheckError = error.localizedDescription
        }
        return latestRelease
    }

    func performPrimaryAction() async {
        if primaryInstalls {
            await installOrRepair(forceBepInEx: forceReinstallBepInEx)
        } else {
            await launchCupheadFlow()
        }
    }

    func installOrRepair(forceBepInEx: Bool) async {
        guard let dir = cupheadDirURL else { return }
        let title = installStatus.isCoopHeadInstalled ? "REPAIRING..." : "INSTALLING..."
        beginBusy(title: title, percent: 5, message: "Checking GitHub for the latest CoopHead release...")
        defer { endBusy() }

        do {
            try await performInstallPipeline(in: dir, forceBepInEx: forceBepInEx)
            showToast(installStatus.isCoopHeadInstalled ? "CoopHead repaired cleanly." : "CoopHead installed!")
        } catch {
            presentError(error.localizedDescription)
        }
    }

    func updateNow() async {
        guard let dir = cupheadDirURL else { return }
        beginBusy(title: "CHECKING FOR UPDATES...", percent: 5, message: "Asking GitHub for the latest CoopHead release...")
        defer { endBusy() }

        do {
            let latest = await checkForUpdates()
            guard let latest else {
                throw LauncherError.networkFailure(
                    "Could not reach GitHub: \(updateCheckError ?? "offline").\nYour current installation was left untouched."
                )
            }
            if PluginUpdater.isInstalledUpToDate(in: dir, manifest: latest) {
                showToast("CoopHead v\(PluginUpdater.formatBuildLabel(latest)) is already up to date.")
                return
            }
            busyTitle = "UPDATING..."
            try await performInstallPipeline(in: dir, forceBepInEx: false)
            showToast("Updated to CoopHead v\(PluginUpdater.formatBuildLabel(latest)).")
        } catch {
            presentError(error.localizedDescription)
        }
    }

    func uninstall() async {
        guard let dir = cupheadDirURL else { return }
        let removeBep = removeBepInExOnUninstall
        let running = GameLauncher.isCupheadRunning(in: dir)
        beginBusy(title: "UNINSTALLING...", percent: 15, message: "Removing CoopHead...")
        defer { endBusy() }

        do {
            try await Task.detached(priority: .userInitiated) {
                try ModInstaller.uninstall(in: dir, removeBepInEx: removeBep, isGameRunning: running) { pct, msg in
                    Task { @MainActor in
                        self.setProgress(pct, msg)
                    }
                }
            }.value
            showToast("CoopHead removed.")
        } catch {
            presentError(error.localizedDescription)
        }
    }

    func launchCupheadFlow() async {
        guard let dir = cupheadDirURL else { return }
        refreshStatus()

        if installStatus.isCoopHeadInstalled && !installStatus.isGameRunning {
            beginBusy(title: "GETTING READY...", percent: 5, message: "Checking for CoopHead updates...")
            var abortedForPrompt = false
            do {
                let latest = await checkForUpdates()
                if let latest, !PluginUpdater.isInstalledUpToDate(in: dir, manifest: latest) {
                    busyTitle = "UPDATING..."
                    try await performInstallPipeline(in: dir, forceBepInEx: false)
                }
                setProgress(100, "Launching Cuphead...")
            } catch {
                abortedForPrompt = true
                offlineLaunchPromptReason = error.localizedDescription
                showOfflineLaunchPrompt = true
            }
            endBusy()
            if abortedForPrompt {
                return
            }
        }

        launchGameIgnoringUpdates()
    }

    func launchGameIgnoringUpdates() {
        guard let dir = cupheadDirURL else { return }
        do {
            try GameLauncher.launchCuphead(in: dir)
            showToast(GameLauncher.isSteamRunning()
                      ? "Launching Cuphead with CoopHead..."
                      : "Launching Cuphead (open Steam for Steam P2P invites).")
            refreshStatus()
        } catch {
            presentError(error.localizedDescription)
        }
    }

    func launchTwinTest() {
        guard let dir = cupheadDirURL else { return }
        do {
            try GameLauncher.launchTwinTest(in: dir, swapRoles: swapTwinRoles)
            showToast("Launched 2 local Cuphead windows (Gamepad + Keyboard).")
            refreshStatus()
        } catch {
            presentError(error.localizedDescription)
        }
    }

    func locateCuphead() {
        let panel = NSOpenPanel()
        panel.title = "Locate Cuphead"
        panel.message = "Select Cuphead.app or its containing Cuphead folder."
        panel.canChooseFiles = true
        panel.canChooseDirectories = true
        panel.allowsMultipleSelection = false
        panel.allowedContentTypes = [.applicationBundle, .folder]

        if let current = cupheadDirURL, FileManager.default.fileExists(atPath: current.path) {
            panel.directoryURL = current
        } else {
            let steamCommon = SteamLibraryLocator.defaultSteamRoot()
                .appendingPathComponent("steamapps/common", isDirectory: true)
            if FileManager.default.fileExists(atPath: steamCommon.path) {
                panel.directoryURL = steamCommon
            }
        }

        if panel.runModal() == .OK, let selected = panel.url {
            cupheadDirURL = SteamLibraryLocator.normalizeSelection(selected)
            refreshStatus()
        }
    }

    func copySteamLaunchOption() {
        guard let dir = cupheadDirURL else { return }
        let option = GameLauncher.steamLaunchOption(for: dir)
        NSPasteboard.general.clearContents()
        NSPasteboard.general.setString(option, forType: .string)
        showToast("Copied Steam launch option to clipboard.")
    }

    func openBepInExLogs() {
        guard let dir = cupheadDirURL else { return }
        let logURL = ModInstaller.bepInExLogURL(in: dir)
        if FileManager.default.fileExists(atPath: logURL.path) {
            NSWorkspace.shared.open(logURL)
        } else {
            NSWorkspace.shared.open(dir)
            showToast("LogOutput.log not created yet — opened Cuphead folder.")
        }
    }

    func openGitHub() {
        NSWorkspace.shared.open(GameLauncher.githubURL)
    }

    // MARK: - Internal Helpers

    private func performInstallPipeline(in dir: URL, forceBepInEx: Bool) async throws {
        setProgress(8, "Fetching latest CoopHead manifest...")
        guard let manifest = await checkForUpdates() else {
            throw LauncherError.networkFailure(
                "Could not reach GitHub to download CoopHead: \(updateCheckError ?? "offline")."
            )
        }

        let currentStatus = ModInstaller.inspect(directory: dir, isGameRunning: GameLauncher.isCupheadRunning(in: dir))
        var bepZipData: Data?
        if !currentStatus.isBepInExInstalled || forceBepInEx {
            setProgress(16, "Downloading BepInEx \(PluginUpdater.bepInExVersion) (macOS Universal)...")
            bepZipData = try await updater.downloadAndVerifyBepInEx()
        }

        let total = max(1, manifest.files.count)
        let files = try await updater.downloadPluginFiles(for: manifest) { idx, msg in
            Task { @MainActor in
                let base = bepZipData == nil ? 25 : 42
                self.setProgress(base + (25 * idx / total), msg)
            }
        }

        let running = GameLauncher.isCupheadRunning(in: dir)
        try await Task.detached(priority: .userInitiated) { [bepZipData] in
            try ModInstaller.install(
                in: dir,
                bepInExZipData: bepZipData,
                pluginFiles: files,
                manifest: manifest,
                forceReinstallBepInEx: forceBepInEx,
                isGameRunning: running
            ) { pct, msg in
                Task { @MainActor in
                    self.setProgress(pct, msg)
                }
            }
        }.value
    }

    private func beginBusy(title: String, percent: Int, message: String) {
        isBusy = true
        busyTitle = title
        setProgress(percent, message)
        refreshStatus()
    }

    private func endBusy() {
        isBusy = false
        refreshStatus()
    }

    private func setProgress(_ percent: Int, _ message: String) {
        progressPercent = percent
        progressMessage = message
    }

    private func showToast(_ message: String) {
        toastMessage = message
        Task {
            try? await Task.sleep(nanoseconds: 3_000_000_000)
            if self.toastMessage == message {
                self.toastMessage = nil
            }
        }
    }

    private func presentError(_ message: String) {
        activeErrorMessage = message
        showErrorAlert = true
    }

    private func describe(_ manifest: UpdateManifest) -> String {
        var parts = ["CoopHead \(PluginUpdater.formatBuildLabel(manifest))"]
        if !manifest.commit.isEmpty {
            parts.append("Commit \(manifest.commit)")
        }
        if let published = manifest.publishedUtc {
            let fmt = DateFormatter()
            fmt.dateFormat = "MMM d, yyyy"
            fmt.locale = Locale(identifier: "en_US_POSIX")
            parts.append("Published \(fmt.string(from: published))")
        }
        return parts.joined(separator: "\n")
    }

    private func observeWorkspaceApps() {
        let nc = NSWorkspace.shared.notificationCenter
        for name in [NSWorkspace.didLaunchApplicationNotification, NSWorkspace.didTerminateApplicationNotification] {
            let token = nc.addObserver(forName: name, object: nil, queue: .main) { [weak self] _ in
                Task { @MainActor in
                    self?.refreshStatus()
                }
            }
            workspaceObservers.append(token)
        }
    }
}
