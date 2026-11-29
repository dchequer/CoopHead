import AppKit
import CoopHeadLauncherCore
import SwiftUI

struct ContentView: View {
    @ObservedObject var viewModel: LauncherViewModel
    @Binding var appearance: LauncherAppearance
    @State private var titlebarHeight: CGFloat = 32

    var body: some View {
        ZStack(alignment: .top) {
            VisualEffectBackground()
                .frame(maxWidth: .infinity, maxHeight: .infinity)
                .ignoresSafeArea()

            Theme.canvasBase
                .frame(maxWidth: .infinity, maxHeight: .infinity)
                .ignoresSafeArea()

            VStack(spacing: 0) {
                Rectangle()
                    .fill(Theme.hairlineBorder)
                    .frame(height: 1)

                ScrollViewReader { scrollProxy in
                    ScrollView(.vertical) {
                        VStack(spacing: 14) {
                            brandHeader
                            bannerSection
                            installationCard
                            VerticalStepTimelineView()
                            primaryActionSection
                            secondaryActionRow

                            if viewModel.showOptions {
                                optionsDrawer
                                    .id("optionsDrawer")
                                    .transition(.opacity.combined(with: .move(edge: .top)))
                            }

                            footerRow
                        }
                        .padding(.horizontal, 22)
                        .padding(.top, 14)
                        .padding(.bottom, 16)
                        .frame(maxWidth: 720)
                        .frame(maxWidth: .infinity)
                    }
                    .scrollContentBackground(.hidden)
                    .onChange(of: viewModel.showOptions) { expanded in
                        guard expanded else { return }
                        DispatchQueue.main.asyncAfter(deadline: .now() + 0.05) {
                            withAnimation(.easeInOut(duration: 0.2)) {
                                scrollProxy.scrollTo("optionsDrawer", anchor: .bottom)
                            }
                        }
                    }
                }
            }

            titlebarOverlay
                .ignoresSafeArea(.container, edges: .top)
        }
        .frame(
            minWidth: 480,
            idealWidth: 540,
            maxWidth: .infinity,
            minHeight: 560,
            idealHeight: 650,
            maxHeight: .infinity
        )
        .background(
            WindowConfigurator { measuredHeight in
                if abs(titlebarHeight - measuredHeight) > 0.5 {
                    titlebarHeight = measuredHeight
                }
            }
        )
        .task {
            await viewModel.bootstrap()
        }
        .alert("CoopHead", isPresented: $viewModel.showErrorAlert) {
            Button("OK", role: .cancel) {}
        } message: {
            Text(viewModel.activeErrorMessage ?? "An unexpected error occurred.")
        }
        .alert("Launch Installed Version?", isPresented: $viewModel.showOfflineLaunchPrompt) {
            Button("Launch Anyway") {
                viewModel.launchGameIgnoringUpdates()
            }
            Button("Cancel", role: .cancel) {}
        } message: {
            Text("Could not update CoopHead:\n\(viewModel.offlineLaunchPromptReason)\n\nLaunch Cuphead with the currently installed version anyway?")
        }
        .confirmationDialog("Uninstall CoopHead?", isPresented: $viewModel.showUninstallConfirm, titleVisibility: .visible) {
            Button(viewModel.removeBepInExOnUninstall ? "Uninstall CoopHead & BepInEx" : "Uninstall CoopHead Plugin", role: .destructive) {
                Task { await viewModel.uninstall() }
            }
            Button("Cancel", role: .cancel) {}
        } message: {
            Text(viewModel.removeBepInExOnUninstall
                 ? "Removes the CoopHead plugin and all BepInEx loader files from your Cuphead folder."
                 : "Removes the CoopHead plugin from BepInEx/plugins/CoopHead while keeping BepInEx intact.")
        }
    }

    // MARK: - Sections

    private var titlebarOverlay: some View {
        ZStack {
            LinearGradient(
                colors: [Theme.titlebarSheenTop, Theme.titlebarSheenBottom],
                startPoint: .top,
                endPoint: .bottom
            )

            HStack {
                Spacer()
                Text("CoopHead Launcher")
                    .font(.system(size: 12, weight: .medium))
                    .foregroundStyle(Theme.inkSecondary)
                    .lineLimit(1)
                Spacer()
            }
            .padding(.horizontal, 84)

            HStack {
                Spacer()
                HStack(spacing: 4) {
                    Button {
                        Task { await viewModel.checkForUpdates(refreshVersions: true) }
                    } label: {
                        Image(systemName: "arrow.clockwise")
                            .font(.system(size: 12.5, weight: .medium))
                            .foregroundStyle(Theme.inkSecondary)
                    }
                    .buttonStyle(TitlebarIconButtonStyle())
                    .disabled(viewModel.isBusy || viewModel.isCheckingUpdates)
                    .help("Check for CoopHead updates (⌘⇧R)")

                    Menu {
                        Button("Repair Installation") {
                            Task { await viewModel.installOrRepair(forceBepInEx: viewModel.forceReinstallBepInEx) }
                        }
                        .disabled(!viewModel.canModifyInstall || !viewModel.installStatus.isCoopHeadInstalled)

                        Button("Copy Steam Launch Option") {
                            viewModel.copySteamLaunchOption()
                        }
                        .disabled(!viewModel.installStatus.isValidGameDirectory)

                        Button("Open BepInEx Logs") {
                            viewModel.openBepInExLogs()
                        }
                        .disabled(!viewModel.installStatus.isValidGameDirectory)

                        Divider()

                        Picker("Appearance", selection: $appearance) {
                            ForEach(LauncherAppearance.allCases) { mode in
                                Text(mode.label).tag(mode)
                            }
                        }

                        Divider()

                        Button("Uninstall CoopHead…", role: .destructive) {
                            viewModel.showUninstallConfirm = true
                        }
                        .disabled(!viewModel.canModifyInstall || (!viewModel.installStatus.isCoopHeadInstalled && !viewModel.installStatus.isBepInExInstalled))
                    } label: {
                        Image(systemName: "ellipsis")
                            .font(.system(size: 13, weight: .semibold))
                            .foregroundStyle(Theme.inkSecondary)
                    }
                    .menuStyle(.button)
                    .buttonStyle(TitlebarIconButtonStyle())
                    .menuIndicator(.hidden)
                    .fixedSize()
                    .help("More actions & settings")
                }
                .padding(.trailing, 10)
            }
        }
        .frame(height: titlebarHeight)
        .overlay(alignment: .top) {
            Rectangle()
                .fill(Theme.titlebarTopSpecular)
                .frame(height: 1)
        }
    }

    private var brandHeader: some View {
        // Brand header row
        HStack(spacing: 14) {
            ClinkingMugsLogo(size: 50)

            VStack(alignment: .leading, spacing: 3) {
                HStack(spacing: 8) {
                    Text("CoopHead")
                        .font(CoopTypography.wordmark(size: 27))
                        .foregroundStyle(Theme.inkPrimary)

                    Text(viewModel.versionBadgeText)
                        .font(CoopTypography.marquee(size: 13))
                        .foregroundStyle(Theme.marqueeGold)
                        .padding(.horizontal, 7)
                        .padding(.vertical, 2)
                        .background(
                            RoundedRectangle(cornerRadius: 6, style: .continuous)
                                .fill(Theme.marqueeGoldAccent.opacity(0.14))
                        )
                        .overlay(
                            RoundedRectangle(cornerRadius: 6, style: .continuous)
                                .stroke(Theme.marqueeGoldAccent.opacity(0.45), lineWidth: 1)
                        )
                        .help(viewModel.versionBadgeHelp)

                    Text("macOS")
                        .font(.system(size: 11, weight: .medium))
                        .foregroundStyle(Theme.inkSecondary)
                        .padding(.horizontal, 7)
                        .padding(.vertical, 2)
                        .background(
                            RoundedRectangle(cornerRadius: 6, style: .continuous)
                                .fill(Theme.secondarySurface)
                        )
                }

                Text("Online co-op for Cuphead · Steam P2P")
                    .font(.system(size: 12.5))
                    .foregroundStyle(Theme.inkSecondary)
            }

            Spacer()
        }
    }

    private var bannerSection: some View {
        let b = viewModel.bannerPresentation
        return StatusBannerView(
            kind: b.kind,
            symbolName: b.icon,
            title: b.title,
            subtitle: b.subtitle,
            isBusy: viewModel.isBusy,
            progressPercent: viewModel.progressPercent,
            inlineActionTitle: b.showLocate ? "Locate…" : nil,
            onInlineAction: b.showLocate ? { viewModel.locateCuphead() } : nil
        )
    }

    private var installationCard: some View {
        VStack(alignment: .leading, spacing: 11) {
            HStack {
                Text("CUPHEAD INSTALLATION")
                    .font(CoopTypography.marquee(size: 13))
                    .tracking(0.6)
                    .foregroundStyle(Theme.inkSecondary)
                Spacer()
                Text("Apple Silicon & Intel Universal")
                    .font(.system(size: 11.5))
                    .foregroundStyle(Theme.inkMuted)
            }

            HStack(spacing: 10) {
                Image(systemName: "folder")
                    .font(.system(size: 13.5, weight: .medium))
                    .foregroundStyle(Theme.marqueeGoldAccent)

                Text(viewModel.formattedDisplayPath)
                    .font(.system(size: 12, design: .monospaced))
                    .foregroundStyle(viewModel.installStatus.isValidGameDirectory ? Theme.inkPrimary : Theme.inkMuted)
                    .lineLimit(1)
                    .truncationMode(.middle)
                    .help(viewModel.cupheadDirURL?.path ?? "")

                Spacer(minLength: 6)

                Button("Locate…") {
                    viewModel.locateCuphead()
                }
                .buttonStyle(.plain)
                .font(.system(size: 12, weight: .semibold))
                .foregroundStyle(Theme.marqueeGold)
                .disabled(viewModel.isBusy)
            }
            .padding(.horizontal, 11)
            .padding(.vertical, 8)
            .background(
                RoundedRectangle(cornerRadius: 8, style: .continuous)
                    .fill(Theme.recessedWell)
            )
            .overlay(
                RoundedRectangle(cornerRadius: 8, style: .continuous)
                    .stroke(Theme.wellBorder, lineWidth: 1)
            )

            HStack(spacing: 0) {
                componentBadge(
                    title: "BepInEx 5",
                    detail: viewModel.bepInExStatus.text,
                    tint: viewModel.bepInExStatus.color
                )

                Rectangle()
                    .fill(Theme.hairlineBorder)
                    .frame(width: 1, height: 28)
                    .padding(.horizontal, 10)

                componentBadge(
                    title: "CoopHead Plugin",
                    detail: viewModel.pluginStatus.text,
                    tint: viewModel.pluginStatus.color
                )
            }
            .padding(.top, 2)
        }
        .padding(14)
        .background(
            RoundedRectangle(cornerRadius: 12, style: .continuous)
                .fill(Theme.cardPlate)
        )
        .overlay(
            RoundedRectangle(cornerRadius: 12, style: .continuous)
                .stroke(Theme.hairlineBorder, lineWidth: 1)
        )
    }

    private func componentBadge(title: String, detail: String, tint: Color) -> some View {
        HStack(spacing: 9) {
            Circle()
                .fill(tint)
                .frame(width: 8, height: 8)
            VStack(alignment: .leading, spacing: 1) {
                Text(title)
                    .font(.system(size: 12.5, weight: .semibold))
                    .foregroundStyle(Theme.inkPrimary)
                Text(detail)
                    .font(.system(size: 11.5))
                    .foregroundStyle(tint)
                    .lineLimit(1)
                    .truncationMode(.tail)
            }
            Spacer(minLength: 0)
        }
        .frame(maxWidth: .infinity)
    }

    private var primaryActionSection: some View {
        Button {
            Task { await viewModel.performPrimaryAction() }
        } label: {
            HStack(spacing: 10) {
                Image(systemName: viewModel.primaryInstalls ? "arrow.down.to.line" : "play.fill")
                    .font(.system(size: 16, weight: .bold))
                Text(viewModel.primaryInstalls ? "INSTALL COOPHEAD" : "LAUNCH CUPHEAD")
            }
        }
        .buttonStyle(EnamelPrimaryButtonStyle())
        .disabled(!viewModel.canLaunch)
    }

    private var secondaryActionRow: some View {
        HStack(spacing: 8) {
            if viewModel.isUpdateAvailable {
                Button {
                    Task { await viewModel.updateNow() }
                } label: {
                    HStack(spacing: 6) {
                        Image(systemName: "arrow.down.circle")
                            .font(.system(size: 12, weight: .semibold))
                        Text(viewModel.selectedReleaseTag.isEmpty ? "UPDATE NOW" : "SWITCH VERSION")
                            .font(CoopTypography.marquee(size: 14))
                    }
                    .foregroundStyle(Theme.marqueeGold)
                }
                .buttonStyle(SecondaryPillButtonStyle(accentedGold: true))
                .disabled(!viewModel.canModifyInstall || viewModel.isCheckingUpdates)
            }

            Button {
                viewModel.launchTwinTest()
            } label: {
                HStack(spacing: 6) {
                    Image(systemName: "rectangle.split.2x1")
                        .font(.system(size: 12))
                    Text("Twin Test")
                        .font(.system(size: 12.5, weight: .medium))
                }
                .foregroundStyle(Theme.inkPrimary)
            }
            .buttonStyle(SecondaryPillButtonStyle())
            .disabled(!viewModel.canTwinTest)
            .help("Launch two local UDP Cuphead instances (Gamepad + Keyboard)")

            Spacer()

            Button {
                withAnimation(.easeInOut(duration: 0.16)) {
                    viewModel.showOptions.toggle()
                }
            } label: {
                HStack(spacing: 4) {
                    Text("Options")
                    Image(systemName: viewModel.showOptions ? "chevron.down" : "chevron.right")
                        .font(.system(size: 10, weight: .semibold))
                }
                .font(.system(size: 12.5))
                .foregroundStyle(Theme.inkSecondary)
            }
            .buttonStyle(.plain)
        }
    }

    private var optionsDrawer: some View {
        VStack(alignment: .leading, spacing: 10) {
            Picker("Plugin version", selection: Binding(
                get: { viewModel.selectedReleaseTag },
                set: { viewModel.chooseReleaseTag($0) }
            )) {
                Text("Latest (automatic)").tag("")
                ForEach(viewModel.versionChoices, id: \.self) { tag in
                    Text(tag).tag(tag)
                }
            }
            .disabled(viewModel.isBusy || viewModel.isCheckingUpdates)
            .font(.system(size: 12.5))

            Text("Latest updates on launch. A chosen version stays pinned until you change it.")
                .font(.system(size: 11.5))
                .foregroundStyle(Theme.inkMuted)

            Divider()
                .overlay(Theme.hairlineBorder)

            Toggle("Swap Twin Test roles (Gamepad ↔ Keyboard)", isOn: $viewModel.swapTwinRoles)
                .toggleStyle(.checkbox)
                .font(.system(size: 12.5))
                .foregroundStyle(Theme.inkSecondary)

            Toggle("Reinstall BepInEx 5 Universal on Repair (keeps config)", isOn: $viewModel.forceReinstallBepInEx)
                .toggleStyle(.checkbox)
                .font(.system(size: 12.5))
                .foregroundStyle(Theme.inkSecondary)

            Toggle("Also remove BepInEx when uninstalling", isOn: $viewModel.removeBepInExOnUninstall)
                .toggleStyle(.checkbox)
                .font(.system(size: 12.5))
                .foregroundStyle(Theme.inkSecondary)

            Divider()
                .overlay(Theme.hairlineBorder)

            HStack {
                Text(viewModel.latestReleaseMetaLine)
                    .font(.system(size: 11.5))
                    .foregroundStyle(Theme.inkMuted)
                    .lineLimit(2)
                Spacer()
            }
        }
        .padding(13)
        .background(
            RoundedRectangle(cornerRadius: 12, style: .continuous)
                .fill(Theme.cardPlate)
        )
        .overlay(
            RoundedRectangle(cornerRadius: 12, style: .continuous)
                .stroke(Theme.hairlineBorder, lineWidth: 1)
        )
    }

    private var footerRow: some View {
        HStack {
            Text("Fan project · not affiliated with Studio MDHR")
                .font(.system(size: 11.5))
                .foregroundStyle(Theme.inkMuted)

            Spacer()

            if let toast = viewModel.toastMessage {
                Text(toast)
                    .font(.system(size: 11.5, weight: .medium))
                    .foregroundStyle(Theme.marqueeGold)
                    .lineLimit(1)
                    .transition(.opacity)
            } else {
                Button("GitHub") {
                    viewModel.openGitHub()
                }
                .buttonStyle(.plain)
                .font(.system(size: 11.5))
                .foregroundStyle(Theme.inkMuted)
            }
        }
        .padding(.top, 4)
        .overlay(alignment: .top) {
            Rectangle()
                .fill(Theme.hairlineBorder)
                .frame(height: 1)
        }
        .animation(.easeInOut(duration: 0.2), value: viewModel.toastMessage)
    }
}
