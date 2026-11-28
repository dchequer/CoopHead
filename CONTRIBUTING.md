# Contributing to CoopHead

## Branches

`master` is always releasable: it is what `scripts/windows/publish-update.ps1` ships to every installer. Nobody commits to it directly; everything lands through a pull request.

Work happens on **short-lived branches named after the area they touch**. One branch is one change (a fix, a feature, a polish pass). It is merged by PR and then deleted.

```
<area>/<short-description>
```

| Area prefix | Use it for | Main paths |
|---|---|---|
| `launcher/` | Installer/launcher window, install and auto-update logic, build and release scripts | `src/CoopHead.Installer/`, `src/CoopHead.Core/Installer/`, `scripts/` |
| `overlay/` | In-game CoopHead UI: status pill, F9 panel, title-menu MULTIPLAYER entry | `src/CoopHead.Plugin/UI/`, `src/CoopHead.Plugin/Patches/TitleMenuPatches.cs` |
| `gameplay/` | Playability and co-op sync: shop, bosses, levels, map, input, saves, parries | `src/CoopHead.Plugin/Patches/`, `Sync/`, `Save/`, `Reflection/` |
| `netcode/` | Wire protocol, transports, session/handshake, packet codecs | `src/CoopHead.Core/Net/`, `src/CoopHead.Plugin/Net/`, `Session/` |
| `hotfix/` | Something broken in the **published** release that must ship now | anywhere |
| `docs/` | README, CHANGELOG, contributor docs | `*.md` |

Examples: `gameplay/shop-cursor-sync`, `overlay/compact-hud`, `launcher/version-badge`, `hotfix/patchall-abort`.

### Which area is it?

Pick the area of the **player-visible problem**, not of every file touched:

- "The guest's shop cursor doesn't move" is `gameplay/`, even if it adds a packet type.
- "Add a new packet framing or change the transport" is `netcode/`.
- "The window can't be dragged" is `launcher/`. "The in-game HUD is too big" is `overlay/`.
- If a change really spans two areas, split it into two PRs when possible. Otherwise use the area of the main goal.

### Working on a branch

```powershell
git switch master
git pull
git switch -c gameplay/short-description
# ...commit...
git push -u origin gameplay/short-description
gh pr create --base master
```

- Keep branches small and merge them quickly. A branch older than a few days should be rebased on, or merged with, `master`.
- Two people should not work on the same area branch at once. Coordinate in chat before starting work in an area someone else has open.
- After the PR is merged, delete the branch, locally too: `git branch -d gameplay/short-description`.

## Pull requests

- Title: what changes for the player or developer, in plain words.
- Body: **why**, **what changed**, **how it was tested** (`dotnet test`, in-game, two-player session or not), and anything the reviewer must do after merging.
- Call out a **protocol version bump** (`CoopProtocol.Version`): host and guest must then run the same plugin build.

## Releasing

1. Merge the PRs that should ship into `master`.
2. From an up-to-date `master`, run `.\scripts\windows\publish-update.ps1 -Notes "..."` (Windows only).
   - The version bumps by itself from the latest `vX.Y.Z` release: `0.1.0` → `0.1.1` → `0.1.2`. Use `-Version 0.2.0` for bigger jumps.
   - It publishes **CoopHead X.Y.Z** (tag `vX.Y.Z`) with the plugin DLLs, `coophead-manifest.json` (what installers auto-download on Update or Launch), **`CoopHeadInstaller.exe`** on its own, and **`CoopHead-X.Y.Z.zip`**: `CoopHeadInstaller.exe` plus the double-click two-window test, ready to share with testers.
   - `-DryRun` builds everything into `dist\update\` without publishing.
3. Testers download `CoopHead-X.Y.Z.zip` from the Releases page. People who already have the installer get plugin updates automatically. A new installer exe only matters for `launcher/` changes, and it ships inside the zip anyway.

## Build & test

```sh
dotnet build CoopHead.Dev.slnf -c Release
dotnet test tests/CoopHead.Tests/CoopHead.Tests.csproj -c Release
```

On macOS, use `./scripts/macos/dev.sh install-bepinex`, `./scripts/macos/dev.sh build`, and `./scripts/macos/dev.sh twin` for local in-game testing. The Cuphead folder is detected automatically from Steam. See README for overrides. Building the Windows installer or publishing a release still uses the Windows PowerShell workflow in `scripts/windows/` above.
