# CoopHead

Online co-op mod for **Cuphead** (Unity 2017.4.9f1 Mono x64) over **Steamworks P2P** (`SteamMatchmaking` + `SteamNetworking`), with a secondary `LocalUdpTransport` for fast single-PC two-window testing.

## Architecture Highlights
- **Zero local input delay:** Both machines simulate `PlayerOne` (Host) and `PlayerTwo` (Guest), routing each player's primary local `Rewired` Player 0 input strictly to their own `PlayerId` (`PlayerOne` on Host, `PlayerTwo` on Guest).
- **Synced Save + Shared Unlocks:** Host pushes their active save slot (`PlayerData` JSON + `Dialoguer` state) to Guest on join. Guest persists saves to an isolated `%APPDATA%\Cuphead\coophead_mirror_<hostSteamId>.sav` file without overwriting personal solo saves. Shops follow vanilla co-op rules: each player has their own coins, and only the buyer pays for and unlocks an item. Both shop cursors, "can't afford" shakes and purchase animations are mirrored to the partner.
- **Hybrid Authoritative Boss & RNG Sync:** Host provides a shared RNG seed per level and re-seeds on phase transitions (`zHack_OnStateChanged`), owns authoritative Boss HP / `DamageReceiver` hits (preventing double-damage), target selection, and Win/Lose triggers, while each player runs local hit-detection against themselves and local parry evaluation.
- **Seamless Co-op Flow:** Either player can trigger level/shop entries, pauses sync across both games, and `SceneLoader.Out()` holds until both peers finish loading.

## Repository Layout
- `src/CoopHead.Core` — Pure `net35`/`net9.0` protocol codecs, `ITransport`, `LocalUdpTransport`, `SnapshotInterpolator`, and save chunking/wallet helpers.
- `src/CoopHead.Plugin` — BepInEx 5 (`net35`) Harmony plugin (`SteamP2PTransport`, `CoopLobbyOverlay`, input/save/scene/player/level sync).
- `src/CoopHead.Launcher` — Cross-platform Avalonia 11 (`.NET 9`) launcher/installer for Windows, macOS, and Linux / Steam Deck (adaptive Dark/Light themes, on-demand SHA-256-verified BepInEx install, release channel + version picker, auto-update, Proton launch option helper, and Twin Test launch).
- `tests/CoopHead.Tests` — Automated xUnit tests for protocol serialization, reliable UDP under packet loss, interpolation, chunking, shared wallet rules, and multi-platform installer/Steam discovery.
- `scripts/` — platform subdirectories with symmetric `dev`, `build-launcher`, and `attach-release` workflows: `scripts/windows/` (`dev.ps1`, `build-launcher.ps1`, `attach-release.ps1`, `install-bepinex.ps1`, `twin-test.ps1`, `Twin Test.cmd`), `scripts/macos/` (`dev.sh`, `build-launcher.sh`, `attach-release.sh`, `Twin Test.command`), and `scripts/linux/` (`dev.sh`, `build-launcher.sh`).

## Building & Testing
```sh
dotnet build CoopHead.Dev.slnf --configuration Release
dotnet test tests/CoopHead.Tests/CoopHead.Tests.csproj --configuration Release
```
`CoopHead.Dev.slnf` builds the plugin, core, launcher, and tests on Windows, macOS, and Linux. The full `CoopHead.sln` matches the same cross-platform solution. The tests and launcher build without Cuphead; building `CoopHead.Plugin` needs the game assemblies and BepInEx 5.

The Cuphead folder is detected automatically from Steam (the Windows registry or macOS Steam folder, plus `libraryfolders.vdf`). To override it, set `CupheadDir` to the Steam game folder (env var or `-p:CupheadDir=...`) or create a git-ignored `Directory.Build.user.props` containing `<Project><PropertyGroup><CupheadDir>/path/to/Cuphead</CupheadDir></PropertyGroup></Project>`.

Building `CoopHead.Plugin` automatically deploys `CoopHead.Plugin.dll` and `CoopHead.Core.dll` into `$(CupheadDir)/BepInEx/plugins/CoopHead/`.

### macOS development and local testing

Install the .NET 9 SDK and the macOS Steam edition of Cuphead first. From the repository root:

```powershell
# Windows
.\scripts\windows\dev.ps1 test             # xUnit tests; Cuphead is not needed
.\scripts\windows\dev.ps1 install-bepinex  # BepInEx 5.4.23.6 (x64), verified by SHA-256
.\scripts\windows\dev.ps1 build            # plugin build and deployment into Cuphead
.\scripts\windows\dev.ps1 twin             # starts two local UDP game instances
.\scripts\windows\dev.ps1 launcher         # builds dist\CoopHeadInstaller.exe
```
```sh
# macOS
./scripts/macos/dev.sh test                # xUnit tests; Cuphead is not needed
./scripts/macos/dev.sh launcher            # builds dist/CoopHead.app (pass --dmg / --zip)
./scripts/macos/dev.sh install-bepinex     # BepInEx 5.4.23.6 macOS universal, verified by SHA-256
./scripts/macos/dev.sh build               # plugin build and deployment into Cuphead
./scripts/macos/dev.sh twin                # starts two local UDP game instances through BepInEx

# Linux / Steam Deck (Proton)
./scripts/linux/dev.sh test                # xUnit tests; Cuphead is not needed
./scripts/linux/dev.sh install-bepinex     # BepInEx 5.4.23.6 (win-x64 for Proton), verified by SHA-256
./scripts/linux/dev.sh build               # builds solution and deploys plugin into Cuphead when found
./scripts/linux/dev.sh launcher --appimage # builds dist/CoopHead-linux-x64.AppImage
```

The macOS game folder contains `Cuphead.app`; `CupheadDir` points to its **parent folder**, not to the app bundle. For a nonstandard Steam library, use `export CupheadDir='/path/to/steamapps/common/Cuphead'` before running the commands. The twin test starts one gamepad instance and one keyboard instance; arrange their windows manually. `./scripts/macos/dev.sh twin --swap-roles` swaps host and guest. You can also double-click `scripts/macos/Twin Test.command` in Finder. The macOS launcher leaves your game display preferences alone.

The Windows `scripts/windows/Twin Test.cmd` offers automatic window placement and settings backup. To complete an existing GitHub release with locally built plugin files (while preserving CI-built launcher assets by default), run `.\scripts\windows\attach-release.ps1 -Version X.Y.Z` on Windows or `./scripts/macos/attach-release.sh --version X.Y.Z` on macOS. Both only rebuild their platform launcher if missing, or when passed `-WithLauncher` / `--with-launcher` or `-LauncherOnly` / `--launcher-only`. Building plugin files requires Cuphead and BepInEx 5.

In the launcher, open **Options** and choose a **Plugin version**. The list contains published releases with complete plugin assets. **Latest (auto-update)** keeps the existing update-on-launch behavior. Choosing a specific version pins Install, Repair, Update, and Launch to that release, including when a newer release appears. The launcher saves your choice and warns when the pinned version is behind Latest. Select Latest again to resume automatic updates. To try beta pre-releases or PR/feature-branch test builds, tick **Include beta releases** or **Include alpha / branch builds** in **Options**; `alpha-*` builds aren't followed by **Latest**, so pick the matching `alpha-<branch>` tag directly and launch via the CoopHead launcher so updated commits download automatically (see [CONTRIBUTING.md](CONTRIBUTING.md#alpha--feature-branch-test-releases) to publish them).

### Building the Launcher (Windows, macOS & Linux)
```powershell
# Windows
.\scripts\windows\build-launcher.ps1             # builds plugin + tests + CoopHeadInstaller.exe
.\scripts\windows\build-launcher.ps1 -SkipPlugin # builds standalone CoopHeadInstaller.exe (no Cuphead DLLs needed)
```
```sh
# macOS
./scripts/macos/build-launcher.sh --dmg --zip    # tests + dist/CoopHead.app + DMG + ZIP

# Linux / Steam Deck (Proton)
./scripts/linux/build-launcher.sh --appimage     # tests + AppDir + dist/CoopHead-linux-x64.AppImage
```
Outputs trimmed, self-contained launchers (`dist\CoopHeadInstaller.exe` on Windows, `dist/CoopHead.app` / `.dmg` / `.app.zip` on macOS, and `dist/CoopHead-linux-x64.AppImage` on Linux) with zero `.NET` runtime prerequisite for players. On Linux/Steam Deck, Cuphead runs through Steam Play / Proton using `WINEDLLOVERRIDES="winhttp=n,b" %command%` (one-click Copy in the launcher). On **Install CoopHead**, the launcher downloads BepInEx `5.4.23.6` (`win_x64` for Windows/Proton, `macos_universal` for macOS) and the chosen CoopHead release on demand with SHA-256 verification, caching the BepInEx archive locally for offline repairs/reinstalls.

### Attaching Plugin Updates to Releases (Windows & macOS)
```powershell
# Windows
.\scripts\windows\attach-release.ps1 -Version X.Y.Z
```
```sh
# macOS
./scripts/macos/attach-release.sh --version X.Y.Z
```
Builds the plugin, runs the tests, and attaches `CoopHead.Plugin.dll`, `CoopHead.Core.dll`, `coophead-manifest.json`, and `CoopHead-X.Y.Z.zip` to the existing GitHub release `vX.Y.Z` (requires GitHub CLI `gh`). When only launcher files change on `master`, GitHub Actions publishes a dedicated `launcher-vX.Y.Z` release (`--latest=false`) without bumping the plugin version.

In Latest mode, the launcher checks `releases/latest` (and `launcher-v*` / pre-releases when enabled) on startup, and both **Install/Update** and **Launch Cuphead** download and apply the newest build (hash-verified) before the game starts. A pinned version uses that release's manifest and keeps it installed until you change the selection. An internet connection is required for a fresh install or version change; if GitHub is unreachable, an existing installation is left untouched.

## Playing
- **Steam P2P:** Launch Cuphead with BepInEx installed, press `F9` to toggle the CoopHead overlay, click **Host Steam P2P Lobby** -> **Invite Friend (Steam Overlay)** (or share the Lobby ID).
- **Single-PC Dev Test:**
  - **Windows:** double-click **`scripts\windows\Twin Test.cmd`** (or run `.\scripts\windows\twin-test.ps1`). It opens two borderless Cuphead windows side by side, connected over `127.0.0.1` UDP (`:27055` <-> `:27056`):
    - **Left = Host**, controlled only with the **gamepad**. **Right = Guest**, controlled only with the **keyboard** (keep it focused).
    - Both windows keep running while unfocused (run-in-background + background controller input).
    - Your Cuphead display/input settings (`HKCU\Software\Studio MDHR\Cuphead`) are backed up and restored when both windows close.
    - `-SwapRoles` puts the Guest on the left. `-CupheadDir` overrides the auto-detected folder.
  - **macOS:** double-click **`scripts/macos/Twin Test.command`** in Finder (or run `./scripts/macos/dev.sh twin`).
