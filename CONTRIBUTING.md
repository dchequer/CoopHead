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

### Release line and beta channel

`Directory.Build.props` defines the release line (`docs/SYNC_CONTRACT.md` D2):

- `CoopHeadBaseVersion` is the minimum next version. Automatic bumps never go below it, so `0.1.9` + 1 becomes `0.2.0`.
- `CoopHeadChannel` decides how releases are published:
  - `beta`: the Draft Release workflow creates drafts as **GitHub pre-releases**, and `publish-update.ps1` (new or `-AttachToRelease`) keeps them as pre-releases. Pre-releases never become "Latest", so the stable `v0.1.9` stays the default.
  - `stable`: releases become "Latest". Switch back with a PR when v0.2 is promoted.
- `<Version>` stays `0.1.0` on purpose: an unstamped `0.1.0` plugin counts as a dev build.

To install betas, turn on **Advanced options → Include beta releases** in the Windows launcher. The setting lives in `%LOCALAPPDATA%\CoopHead\channel.txt`. With it on, Launch, UPDATE (plugin and launcher), the version picker and the in-game update window follow the newest release, pre-releases included. The macOS launcher stays on stable until the first non-beta release.

### With the Draft Release workflow (default)

Every merge to `master` (or Actions → Draft Release → Run workflow) creates or refreshes the draft `vX.Y.Z`:

- **Launchers are only rebuilt when their code changed** since the last published release (`src/CoopHead.Installer/`, `src/CoopHead.Core/Installer/`, `src/CoopHead.Launcher.Mac/`, their build scripts, `Directory.Build.props`, `global.json`). Otherwise the previous release's `CoopHeadInstaller.exe` / macOS files are attached again unchanged, so `releases/latest/download/...` links keep working. Tick **rebuild_launchers** to force new ones.
- **The plugin DLLs can't be built on GitHub**, because the runners don't have Cuphead and its DLLs can't go in the repo, not even encrypted. The draft carries a "Draft Note" until they are added.

Before publishing the draft, use either platform with Cuphead and an up-to-date `master`:

```powershell
.\scripts\windows\publish-update.ps1 -AttachToRelease -Version X.Y.Z
```

On macOS, install BepInEx 5 in the Cuphead folder first, then run:

```sh
./scripts/macos/dev.sh install-bepinex
./scripts/macos/attach-release.sh --version X.Y.Z
```

Both commands build the plugin at the draft's commit, upload `coophead-manifest.json` and the DLLs, and remove the Draft Note. The macOS command keeps existing `CoopHead-macOS.dmg` and `CoopHead.app.zip` unchanged, building them only when missing. Pass `--with-launcher` to replace them or `--launcher-only` to update only the macOS assets without changing the plugin or Draft Note. It requires `CoopHeadInstaller.exe` on the release and uses it to make `CoopHead-X.Y.Z.zip` if that ZIP is missing. If the installer is missing, attach it from Windows first. Then publish the draft on GitHub. **Never publish without plugin files**: launchers read `coophead-manifest.json` from the latest release and report "Update check failed" without it.

### Alpha / feature-branch test releases

Use `.github/workflows/alpha-release.yml` when you want friends or testers to playtest an open PR / feature branch through the launcher without manually pulling and building locally:

1. Push your commits to the feature branch (not `master`/`main`).
2. On GitHub, go to **Actions → Alpha Branch Release → Run workflow**, pick your feature branch under **Use workflow from**, and click **Run workflow** (leave `slug` blank to derive `alpha-<slug>` from the branch name, e.g. `gameplay/thin-guest` → `alpha-gameplay-thin-guest`).
3. **Re-running after new commits:** run **Alpha Branch Release** on the same branch again. It runs the .NET tests, builds the plugin (`0.2.0-alpha.<slug>.<short_sha>`), force-moves the `alpha-<slug>` tag to the new commit, and replaces the GitHub pre-release assets (`--clobber`).
4. **How testers install & update:** in the CoopHead launcher, click **Options**, check **Include alpha / branch builds (manual WIP test builds)**, and select `alpha-<slug>` under **Plugin version** (**Latest** does not follow `alpha-*` builds). Once pinned, the launcher checks the file SHA-256 hashes in `coophead-manifest.json` against local DLLs, shows **`VERSION CHANGE AVAILABLE`** / **`SWITCH VERSION`** whenever you publish a new commit, and updates automatically when they click **Launch Cuphead**.
   - Both players must run the same commit.
   - Alpha builds intentionally skip the in-game startup update check, so testers should start Cuphead from the launcher (not directly via Steam) when picking up a refreshed branch build.
5. **Cleanup:** `.github/workflows/alpha-cleanup.yml` (**Alpha Release Cleanup**) automatically deletes the matching `alpha-*` release and tag when the PR closes or the branch is deleted (or can be run manually via `workflow_dispatch`).

### Fully local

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

On macOS, use `./scripts/macos/dev.sh install-bepinex`, `./scripts/macos/dev.sh build`, and `./scripts/macos/dev.sh twin` for local in-game testing. The Cuphead folder is detected automatically from Steam. See README for overrides. Building the Windows installer or creating a new release uses the Windows PowerShell workflow above; macOS can attach assets to an existing release.

## Dev sync debug view

A developer-only in-game table that compares both PCs side by side. It is not in the launcher or the F9 panel.

- Turn it on by setting `DevOverlay = true` under `[Debug]` in `Cuphead\BepInEx\config\com.coophead.mod.cfg` (the file appears after the first run), or start the twin test with `.\scripts\windows\twin-test.ps1 -DevDebug`.
- In game, **F10** shows or hides it and **Ctrl+F10** writes the current table to `BepInEx\LogOutput.log`.
- Only one of the two players needs it on: the partner's plugin always answers.
- Rows in red differ between the PCs: level clock (ms ahead or behind after ping), frames, FPS, boss phase and HP, `Random` state, projectile and enemy-hitbox counts, and how far each PC draws the other player from where they really are.
- The first time the boss phase differs, a `[DevDebug] Boss phase differs` warning is logged with the level time.
