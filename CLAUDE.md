# CoopHead: notes for Claude

Online co-op mod for Cuphead (BepInEx 5 + Harmony plugin, Steam P2P) plus a WPF installer/launcher that self-updates the plugin from GitHub Releases. See README.md for architecture and CONTRIBUTING.md for the full workflow.

## Branching (required)

- Never commit to `master`. Before the first edit, look at which **area** the request belongs to and create a branch from an up-to-date `master` named `<area>/<short-description>`:
  - `launcher/`: `src/CoopHead.Installer/`, `src/CoopHead.Core/Installer/`, `scripts/`
  - `overlay/`: in-game UI (`src/CoopHead.Plugin/UI/`, title-menu MULTIPLAYER entry)
  - `gameplay/`: co-op sync and playability (shop, bosses, map, input, saves; `Patches/`, `Sync/`, `Save/`)
  - `netcode/`: protocol, transports, session (`src/CoopHead.Core/Net/`, `src/CoopHead.Plugin/Net/`, `Session/`)
  - `hotfix/`: urgent fix for the published release
  - `docs/`: markdown only
- Pick the area of the player-visible problem. When unsure between two areas, ask.
- If the current branch already belongs to the same area and is not merged yet, continue on it. If it was merged, or belongs to another area, start a new branch from `master`.
- One branch is one PR. Open PRs against `master` with `gh pr create --base master`.

## Gotchas

- Harmony binds patch arguments **by parameter name**; check the decompiled game signature. Patches are applied class by class in `CoopPlugin.Awake`, so a broken patch logs `CoopHead patch class ... failed` in `BepInEx\LogOutput.log` instead of aborting.
- Changing a packet layout requires bumping `CoopProtocol.Version`; mention it in the PR.
- In co-op, each machine's real input device is Rewired player 0. Rewired player 1 is intentionally empty (see `PlayerManagerPatches.GetPlayerInput_Prefix`).s
- Build/test: `dotnet build CoopHead.Dev.slnf -c Release` and `dotnet test tests/CoopHead.Tests/CoopHead.Tests.csproj -c Release`. The plugin build auto-detects Cuphead and copies DLLs into the game unless `-p:CopyToCupheadPlugins=false`. On macOS, `scripts/macos/dev.sh` installs BepInEx and launches the local twin test; the WPF installer and `scripts/windows/` scripts remain Windows-only.
- PowerShell 5.1: write commit messages to a file and use `git commit -F` (inline quotes break native args).
