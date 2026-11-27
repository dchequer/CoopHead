# CoopHead

Online co-op mod for **Cuphead** (Unity 2017.4.9f1 Mono x64) over **Steamworks P2P** (`SteamMatchmaking` + `SteamNetworking`), with a secondary `LocalUdpTransport` for fast single-PC two-window testing.

## Architecture Highlights
- **Zero local input delay:** Both machines simulate `PlayerOne` (Host) and `PlayerTwo` (Guest), routing each player's primary local `Rewired` Player 0 input strictly to their own `PlayerId` (`PlayerOne` on Host, `PlayerTwo` on Guest).
- **Synced Save + Shared Unlocks:** Host pushes their active save slot (`PlayerData` JSON + `Dialoguer` state) to Guest on join. Guest persists saves to an isolated `%APPDATA%\Cuphead\coophead_mirror_<hostSteamId>.sav` file without overwriting personal solo saves. Shop purchases unlock for both players and deduct from a shared purse while preserving independent loadouts.
- **Hybrid Authoritative Boss & RNG Sync:** Host provides a shared RNG seed per level and re-seeds on phase transitions (`zHack_OnStateChanged`), owns authoritative Boss HP / `DamageReceiver` hits (preventing double-damage), target selection, and Win/Lose triggers, while each player runs local hit-detection against themselves and local parry evaluation.
- **Seamless Co-op Flow:** Either player can trigger level/shop entries, pauses sync across both games, and `SceneLoader.Out()` holds until both peers finish loading.

## Repository Layout
- `src/CoopHead.Core` — Pure `net35`/`net9.0` protocol codecs, `ITransport`, `LocalUdpTransport`, `SnapshotInterpolator`, and save chunking/wallet helpers.
- `src/CoopHead.Plugin` — BepInEx 5 (`net35`) Harmony plugin (`SteamP2PTransport`, `CoopLobbyOverlay`, input/save/scene/player/level sync).
- `tests/CoopHead.Tests` — Automated xUnit tests for protocol serialization, reliable UDP under packet loss, interpolation, chunking, and shared wallet rules.
- `scripts/` — `install-bepinex.ps1` and `launch-local-test.ps1`.

## Building & Testing
```powershell
dotnet build CoopHead.sln --configuration Release
dotnet test tests\CoopHead.Tests\CoopHead.Tests.csproj --configuration Release
```
Building `CoopHead.Plugin` automatically deploys `CoopHead.Plugin.dll` and `CoopHead.Core.dll` into `$(CupheadDir)\BepInEx\plugins\CoopHead\`.

### Building the Standalone Installer
```powershell
.\scripts\build-installer.ps1
```
Outputs a self-contained single-file `dist\CoopHeadInstaller.exe` with BepInEx `5.4.23.6` (x64) and the CoopHead plugin embedded inside. Your friend can just run `CoopHeadInstaller.exe` and click **Install CoopHead**.

## Playing
- **Steam P2P:** Launch Cuphead with BepInEx installed, press `F9` to toggle the CoopHead overlay, click **Host Steam P2P Lobby** -> **Invite Friend (Steam Overlay)** (or share the Lobby ID).
- **Single-PC Dev Test:** Run `.\scripts\launch-local-test.ps1` to launch Host and Guest windows connected over `127.0.0.1` UDP (`:27055` <-> `:27056`).
