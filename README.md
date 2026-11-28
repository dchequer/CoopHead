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
- `tests/CoopHead.Tests` — Automated xUnit tests for protocol serialization, reliable UDP under packet loss, interpolation, chunking, and shared wallet rules.
- `scripts/` — `install-bepinex.ps1`, `twin-test.ps1` (single-PC two-window test), `build-installer.ps1`, `publish-update.ps1`.

## Building & Testing
```powershell
dotnet build CoopHead.sln --configuration Release
dotnet test tests\CoopHead.Tests\CoopHead.Tests.csproj --configuration Release
```
The Cuphead folder is detected automatically from Steam (registry + `libraryfolders.vdf`, any drive). To override it, set `CupheadDir` (env var or `-p:CupheadDir=...`) or create a git-ignored `Directory.Build.user.props` containing `<Project><PropertyGroup><CupheadDir>E:\...\Cuphead</CupheadDir></PropertyGroup></Project>`.

Building `CoopHead.Plugin` automatically deploys `CoopHead.Plugin.dll` and `CoopHead.Core.dll` into `$(CupheadDir)\BepInEx\plugins\CoopHead\`.

### Building the Standalone Installer
```powershell
.\scripts\build-installer.ps1
```
Outputs a self-contained single-file `dist\CoopHeadInstaller.exe` with BepInEx `5.4.23.6` (x64) and the CoopHead plugin embedded inside. Your friend can just run `CoopHeadInstaller.exe` and click **Install CoopHead**.

### Shipping Plugin Updates (no new installer needed)
```powershell
git push
.\scripts\publish-update.ps1 -Notes "What changed"
```
Builds the plugin, runs the tests and publishes a GitHub Release (marked *latest*) containing `CoopHead.Plugin.dll`, `CoopHead.Core.dll` and `coophead-manifest.json` (version, tag, SHA-256 per file). Requires the GitHub CLI (`winget install GitHub.cli`, then `gh auth login`). Use `-DryRun` to only build the files into `dist\update\`.

The installer checks `releases/latest` on startup, and both **Install/Update** and **Launch Cuphead** download and apply the newest build (hash-verified) before the game starts. If GitHub is unreachable, a fresh install falls back to the plugin bundled in the exe; an existing installation is never downgraded. A new installer exe is only needed when the installer itself (UI / BepInEx version) changes.

## Playing
- **Steam P2P:** Launch Cuphead with BepInEx installed, press `F9` to toggle the CoopHead overlay, click **Host Steam P2P Lobby** -> **Invite Friend (Steam Overlay)** (or share the Lobby ID).
- **Single-PC Dev Test:** double-click **`Twin Test.cmd`** in the repo root (or run `.\scripts\twin-test.ps1`). It opens two borderless Cuphead windows side by side, connected over `127.0.0.1` UDP (`:27055` <-> `:27056`):
  - **Left = Host**, controlled only with the **gamepad**. **Right = Guest**, controlled only with the **keyboard** (keep it focused).
  - Both windows keep running while unfocused (run-in-background + background controller input).
  - Your Cuphead display/input settings (`HKCU\Software\Studio MDHR\Cuphead`) are backed up and restored when both windows close.
  - `-SwapRoles` puts the Guest on the left. `-CupheadDir` overrides the auto-detected folder.
