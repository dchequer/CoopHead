# Changelog

All notable changes, architecture decisions, and live co-op bug root cause analyses for **CoopHead** (`0.1.0`) are documented in this file.

---

## [0.1.0] - 2026-11-27

### Core Architecture & Project Setup
- **Solution & Multi-Target Build** (`CoopHead.sln`, `Directory.Build.props`):
  - Configured `CoopHead.Core` to multi-target `net35;net9.0` so shared binary packet codecs, transport interfaces, interpolation, and save-transfer helpers run identically under Cuphead's Unity 2017.4.9f1 Mono runtime (`net35`) and modern `.NET 9` unit tests/installer tools.
  - Configured `CoopHead.Plugin` (`net35`, `NoStdLib=true`) referencing Cuphead's Mono/Unity/Steamworks/Rewired assemblies and BepInEx `5.4.23.6` + HarmonyX (`0Harmony.dll`), with automatic deployment to `$(CupheadDir)\BepInEx\plugins\CoopHead\`.
  - Added helper scripts in `scripts/` for BepInEx installation (`install-bepinex.ps1`), single-PC dual-instance local UDP testing (`launch-local-test.ps1`), and standalone installer publishing (`build-installer.ps1`).

---

### Networking, Steam P2P Transport & Session Lifecycle
- **Dual Transport Abstraction** (`ITransport`, `PacketType`, `PacketIO`, `LocalUdpTransport`, `SteamP2PTransport`, `CoopSessionManager`):
  - Implemented `LocalUdpTransport` (`127.0.0.1`) with sequence-numbered reliable ACK/retransmission for local two-window development tests.
  - Implemented `SteamP2PTransport` backed by `SteamMatchmaking` (`FriendsOnly`, max 2 members) and `SteamNetworking` (channel `0` reliable, channel `1` unreliable-no-delay, relay enabled).

#### Root Cause Analysis & Fixes: Steam P2P Lobby & Overlay Invite Flow
1. **Premature `SteamManager` access & missed `CallResult<T>` dispatch on Unity Mono x64:**
   - *Symptom:* Hosting stalled indefinitely on `"Status: Creating Steam lobby..."` or `"Steam Idle"` with no lobby creation callback firing.
   - *Root Cause:* Calling `SteamManager.Initialized` / `Instance` early can interfere with `OnlineInterfaceSteam.Init()`, and `Steamworks.NET` `CallResult<T>` native vtable callbacks can fail to fire on Cuphead's Unity `2017.4.9f1` Mono x64 runtime. Additionally, `CoopLobbyOverlay` gated lobby controls on `IsTransportConnected` instead of open/pending lobby state.
   - *Changes:*
     - Added `GameAccess.IsSteamInitialized()` reading `SteamManager.s_instance` and `m_bInitialized` via cached reflection without forcing singleton creation (`GameAccess.cs`).
     - Added `PollPendingSteamCalls()` using `SteamUtils.IsAPICallCompleted` / `SteamUtils.GetAPICallResult`, `PollLobbyMemberFallback()`, and `LogP2PStateIfWaiting()` in `SteamP2PTransport.cs`.
     - Exposed `HasOpenSession`, Lobby ID clipboard copy, and Steam Overlay invite trigger (`SteamFriends.ActivateGameOverlayInviteDialog`) in `CoopLobbyOverlay.cs`.
2. **Guest Steam overlay invite leaving Guest session `"Offline"`:**
   - *Symptom:* Host's overlay showed partner connected after Steam invite, while Guest's overlay remained `"Status: Offline"`.
   - *Root Cause:* Accepting a Steam lobby invite outside the overlay left `CoopSessionManager._transport` null (or stuck before handshake completion) because `SteamP2PTransport.OnGameLobbyJoinRequested` did not notify `CoopSessionManager` to switch transports, `+connect_lobby` startup args were unhandled, and a single lost `Handshake` packet during scene transitions never retried.
   - *Changes:* Added `SteamP2PTransport.OnJoinInitiated` wired to switch `CoopSessionManager` onto `SteamP2PTransport`, parsed `+connect_lobby <lobbyId>` CLI arguments, and added a `0.75s` `Handshake` retry loop until `HandshakeAck` completes (`CoopSessionManager.cs`).

---

### Input Routing, Save Mirroring & Scene Flow
- **Zero-Delay Local Input Routing** (`PlayerManagerPatches.cs`, `InputPatches.cs`):
  - Enforced `PlayerManager.Multiplayer = true`, `DoesPlayerExist`, `BothPlayersActive`, and slot `Joined` states when active while isolating hardware controllers (`ReInput.players.GetPlayer(0)`) strictly to `LocalPlayerId` (`PlayerOne` on Host, `PlayerTwo` on Guest) and zeroing remote `PlayerInput` axes/buttons.
- **Host Save Mirroring & Shared Purse** (`SaveSyncManager.cs`, `SavePatches.cs`, `ChunkTransfer.cs`):
  - Serialized Host `PlayerData` JSON + `Dialoguer` global state over chunked reliable transfers (`ChunkTransferBuilder` / `ChunkAssembler`) into `%APPDATA%\Cuphead\coophead_mirror_<hostSteamId>.sav` on Guest without overwriting Guest's solo save slots.
  - Shared shop purchases across both inventories while deducting from a synchronized shared coin purse (`ApplySharedUnlockAndCost`, `EnsureSharedInventories`), while keeping equipped loadouts (`LoadoutChanged`) independent.
- **Synchronized Scene Transitions & Pause** (`SceneSyncManager.cs`, `SceneSyncPatches.cs`):
  - Intercepted `SceneLoader` transitions on Guest as requests forwarded to Host, mirrored pause state transitions (`AbstractPauseGUI`), and held `SceneLoader.Out()` via `SceneLoadedReady` barriers (with `8.0s` timeout fallback) so both machines open the iris together.

---

### Player & Overworld Sync Fixes
#### 1. Overworld Map Walking Animation Missing (Remote Character Sliding)
- *Root Cause:* `MapPlayerAnimationController.Update()` / `SetProperties()` reads local `player.input` axes directly every frame to set the Animator `"X"`, `"Y"`, and `"Speed"` (`0 = Idle`, `1 = Walk`) parameters and sprite facing. Because remote input axes are zeroed on the receiving client, `MapPlayerAnimationController.Update()` immediately overwrote any replicated state back to `Idle`.
- *Changes:*
  - Added `MapPlayerAnimSyncPatches` in `PlayerSyncPatches.cs` prefixing `MapPlayerAnimationController.Update` to skip execution for `RemotePlayerId`.
  - Cached `MapAnimAxis`, `MapAnimState`, and `MapAnimSetDirRotation` in `GameAccess.cs`.
  - Updated `SendLocalMapSnapshot()` and added `ApplyMapAnimation()` in `PlayerSyncController.cs` to derive and replicate movement axes, `State.Walk`/`State.Idle`, sprite `localScale.x`, Animator integers (`"X"`, `"Y"`, `"Speed"`), and direction rotation.

#### 2. Invisible Upward Spread Projectiles & Remote Weapon Desync
- *Root Cause:* `ApplyRemoteSnapshot()` assigned `LevelPlayerMotor.TrueLookDirection` using `snap.LookX`. When aiming straight up, `LookX == 0`, which caused `LevelPlayerWeaponManager.GetBulletScale()` and `GetBulletPosition()` (both driven by `TrueLookDirection.x`) to evaluate to zero-scale bullets. In addition, skipping `HandleWeaponFiring` on remote players prevented `UpdateAim()` and sustained `Basic` firing (`WeaponState.firing`) from reconciling cleanly.
- *Changes:*
  - Added `TrueLookX` (guaranteed non-zero sign from `TrueLookDirection.x` or `localScale.x`) and `Locked` flags to `PlayerSnapshotData` (`PlayerSnapshotData.cs`, `CoreProtocolTests.cs`).
  - Cached `LevelMotorLocked`, `LevelWeaponBasic`, `WeaponStateFiring`, and `LevelWeaponUpdateAim` in `GameAccess.cs`.
  - Added `ReconcileLevelWeaponAndAim()` and `ReconcilePlaneWeapon()` in `PlayerSyncController.cs` to keep `currentWeapon`, `UpdateAim()`, and `StartBasic`/`EndBasic` states synchronized on snapshots and action events.

#### 3. Missing Death Ghost, Broken Parry Revive, Invincibility & Double-KO Soft-Lock
- *Root Cause (Part A — Missing Ghost):* `PlayerSyncController.OnRemoteHealthEvent()` called `remote.stats.SetHealth(0)` *before* evaluating `if (dead && !remote.IsDead)`. Because `AbstractPlayerController.IsDead` returns `!_isReviving && stats.Health <= 0`, `remote.IsDead` had already flipped to `true`, so `OnStatsDeath` / `OnDeath` never ran and no floating ghost spawned. `SendLocalGhostPositionIfDead` was also missing from `Update()`.
- *Root Cause (Part B — Broken Revive & Soft-Lock):* `LevelPlayerController.deathEffect` and `PlanePlayerController.deathEffect` store the `PlayerDeathEffect` **prefab asset** passed to `PlayerDeathEffect.Create(...)`, not the spawned scene ghost clone. `GetDeathEffect()` returned that prefab, so `SendLocalGhostPositionIfDead()`, `ApplyRemoteGhostPosition()`, and `OnRemotePlayerRevived()` inspected and mutated the prefab instead of the live ghost. When Host parried Guest's live ghost, Guest stayed dead & untouchable on Guest's screen while Host marked Guest alive; if Host subsequently died, Host's `Level.Update()` saw `players[1].IsDead == false` (`_OnLose` never ran), while Guest's `_OnLose` prefix blocked local defeat waiting for Host (`LevelOutcome`), causing a full soft-lock. Additionally, `ReviveOutOfFrame()` was un-gated on the living partner and `PlayerStatsManager` revive hooks did not emit health state updates.
- *Changes:*
  - Replaced prefab lookup in `PlayerSyncController.GetDeathEffect()` with an active clone registry `_activeDeathEffects` populated by `PlayerDeathEffect.Init` and cleaned by `PlayerDeathEffect.OnDestroy` (`PlayerSyncPatches.cs`, `PlayerSyncController.cs`).
  - Added continuous `SendLocalGhostPositionIfDead()` (`0.035s` cadence) and `ApplyRemoteGhostPosition()` against the live ghost instance.
  - Added `isSteal` flag to `PlayerRevived` packets, gated `PlayerDeathEffect.ReviveOutOfFrame()` via prefix so only the dead player's owner initiates steal-revives, and executed steal/parry revives cleanly on live ghosts in `OnRemotePlayerRevived()`.
  - Broadcast `SendLocalHealthState` across `PlayerStatsManager` `OnStatsDeath`, `OnPreRevive`, `OnRevive`, and `OnPartnerStealHealth` postfixes, and added `ForceCompletePlayerRevive()` fallback in `OnRemoteHealthEvent` whenever `!dead && wasDead`.

---

### Boss Difficulty, Damage & Phase Sync Fixes
#### Root Cause Analysis
1. **Level Difficulty Desync (`Level.CurrentMode`):** `SceneTransitionRequest` and `SceneTransitionExecute` did not serialize `(byte)Level.CurrentMode` (`Simple`, `Regular`, `Expert`). Entering a boss when peers had different local difficulty selections caused completely different boss HP pools and skipped phases (e.g. `Simple` skipping Phase 2 in multi-phase fights).
2. **Guest `DamageDealer` Cooldown Bypass & Missing `PlayerId` Ownership:** `DamageDealerSyncPatches.DealDamage_Prefix` intercepted Guest hits before Cuphead's `DamageDealer.timers` / `damageRate` cooldown check and skipped `DamageDealt` + `OnDealDamage` (`PlayerStatsManager` Super meter gain). Furthermore, base Cuphead leaves `PlayerId == PlayerId.Any` (`2147483647`) on several player-spawned effects (`PlayerLevelSpreadEx`'s first child due to mutating `childPrefab` after `Create`, `WeaponExploderProjectileExplosion`, `PlaneWeaponBombExplosion`, and `PlayerSuperChaliceBounceBall`), which caused `DealDamage_Prefix` on Guest to miss or double-apply enemy hits locally alongside `AuthoritativeReceiverHit`.
3. **Unconstrained Boss Phase Progression on Guest:** `BossPhaseSync` (`Level.zHack_OnStateChanged`) previously only synced `UnityEngine.Random` seeds without replicating `AbstractLevelProperties` `CurrentHealth` or `stateIndex`, leaving `PacketType.BossHealthSync` unused. Any transient collider difference or `DamageReceiver.TakeDamage` mismatch allowed `stateIndex` and `CurrentHealth` to drift between peers.

#### Changes Implemented
- **Difficulty Mode Sync (`SceneSyncManager.cs`):** Serialized `(byte)Level.CurrentMode` in both `SceneTransitionRequest` and `SceneTransitionExecute`, invoking `Level.SetCurrentMode(...)` before scene loading.
- **Authoritative `DamageDealer` & `DamageReceiver` Gating (`LevelSyncPatches.cs`, `GameAccess.cs`):**
  - Replicated Cuphead's exact `DamageDealer` `timers` / `damageRate` gate (including single-hit `damageRate == 0f` behavior), incremented `DamageDealt`, and invoked `OnDealDamage` locally on Guest before forwarding `DealDamageToTarget` to Host.
  - Added `SpreadExOwnerPatches` (`PlayerLevelSpreadEx.Init`), `ExploderExplosionOwnerPatches`, `PlaneBombProjectileOwnerPatches` / `PlaneBombExplosionOwnerPatches`, and `ChaliceBounceOwnerPatches` to stamp owner `PlayerId`.
  - Added `DamageReceiverSyncPatches.TakeDamage_Prefix` on Guest blocking all non-player `DamageReceiver.TakeDamage` calls unless `LevelSyncController.IsApplyingAuthoritativeDamage` is active.
- **Boss Health & Sequential Phase Lockstep (`LevelSyncController.cs`):**
  - Reflected `AbstractLevelProperties` `<CurrentHealth>k__BackingField`, `stateIndex`, and `OnStateChange` dynamically per `Level` subclass.
  - Included `(hasBossProps, stateIndex, currentHealth)` in `AuthoritativeReceiverHit` and `BossPhaseSync`, and added throttled (`0.15s`) Host-to-Guest `BossHealthSync` updates in `LevelSyncController.Update()`.
  - Added `ApplyAuthoritativeBossHealthAndPhase()` on Guest to pre-align `CurrentHealth` around authoritative hits, prevent premature Guest-side `WinInstantly()` before Host `LevelOutcome(true)`, and step `stateIndex` / `OnStateChange` sequentially through any missed intermediate boss phases.

---

### Overworld Interactions, Parry VFX, Equip UI & Exit/Disconnect Lock Fixes
#### Root Cause Analysis
1. **Missing Remote Parry Flash, SFX, & Hit-Freeze:**
   - Snapshot animation updates (`SyncAnimator`) overwrote remote `"OnParry"` / Plane `"Parry"` triggers before the parry frame settled, while remote puppets skipped/desynced `AbstractParryEffect.OnCollision` and never replicated `AbstractParryEffect.hit_cr` (`PauseManager.Pause()` hit-stop, `sprites` glow activation, `spark` prefab spawn, `"player_parry"` SFX, `OnPaused`/`OnSuccess`/`OnUnpaused`/`OnEnd` hooks, `AbstractProjectile.OnParry`, or `ParrySwitch.OnParryPrePause`/`OnParryPostPause`).
2. **Equip UI (`MapEquipUI`) Deadlock:**
   - `AbstractEquipUI` extends `AbstractPauseGUI`, and `PauseSyncPatches` / `SceneSyncManager.OnPauseStateChanged` explicitly excluded `AbstractEquipUI`. Opening the equip menu kept Player Two in the overworld, blocking `AbstractEquipUI.Close()` (`playerOne.ReadyAndWaiting && playerTwo.ReadyAndWaiting`) indefinitely. Updating card slots remotely via `SaveSyncManager` also did not refresh `MapEquipUICardFront`.
3. **Overworld Triggers, Mission Cards, Difficulty Selector & NPC Dialogues Unsynced:**
   - `AbstractMapInteractiveEntity` activation (`MapLevelLoader`, `MapDialogueInteraction`, `MapShopLoader`, portals/NPCs) only fired locally, `Interactor.Both` gates checked remote `Rewired.Player(1)` held `Accept` input (always `false`), `AbstractMapSceneStartUI.GetButtonDown` read only the activator's `Rewired.Player`, and neither `MapDifficultySelectStartUI.Next` / `AbstractMapSceneStartUI.Out` nor `Dialoguer` / `SpeechBubble` choices (`ContinueDialogue`, `EndDialogue`, `currentChoiceIndex`) were networked.
4. **Overworld Walking Animation Looping in Place:**
   - `MapPlayerAnimationController` retains the last non-zero `axis` direction after stopping (`<state>k__BackingField == Idle`), so checking non-zero movement input in `ApplyMapAnimation()` kept playing `"Speed = 1"` while stationary.
5. **Input Freeze on Exit to Title or Game Close:**
   - Exiting to `scene_title` reset players cleanly, but `PlayerManagerPatches.Update_Prefix()` immediately forced `playerSlots[0..1].joinState = Joined` on the next frame before `StartScreen.loop_cr()` registered `OnPlayerJoinedEvent` and called `SetPlayerCanJoin(PlayerOne, true)`. On Guest, `GetPlayerInput_Prefix(PlayerOne)` also returned the empty `ReInput.players.GetPlayer(1)` on `scene_title` and `scene_slot_select`.
   - Closing the game (`OnApplicationQuit`) dropped without sending `PacketType.Disconnect` or cleaning up active states on the surviving peer, leaving `SceneLoader` waiting behind an iris fadeout, `AbstractEquipUI` / remote pause / `AbstractMapSceneStartUI` bound or paused, or `PlayerManager.Update()` raising `ControllerDisconnectedPrompt`.

#### Changes Implemented
- **New Protocol Packets (`PacketType.cs`, `CoreProtocolTests.cs`):**
  - Added `EquipStateChanged = 24`, `MapInteractiveActivated = 25`, `MapStartUIAction = 26`, `DialogueAction = 27`, and `ParryHit = 35`, with unit tests verifying distinct wire IDs and payload round-trips.
- **Remote Parry Effects & Overworld Idle Fix (`PlayerSyncController.cs`, `PlayerSyncPatches.cs`, `GameAccess.cs`):**
  - Carried `(MapAnimState == Idle ? false : true)` (`MapAnimState == Walk`) over `PlayerSnapshotData.Grounded` in `SendLocalMapSnapshot()` and applied it in `ApplyMapAnimation()`.
  - Added `ParryEffectSyncPatches` (`OnCollision` prefix gating uncoordinated remote checks; `OnPaused` postfix emitting `SendParryHit`), `OnRemoteParryHit()`, `RemoteParryHitRoutine()`, `FindOrCreateParryEffect()`, `FindClosestComponent<T>()`, and `HoldRemoteAnimForParry()` (`0.24f` on `StartParry`, `pauseDuration + 0.12f` + `0.08f` around parry hit-freeze of `0.13875f` / `0.185f`).
- **Equip Screen, Map Popups & Dialogue Sync (`MapSyncController.cs`, `CoopPlugin.cs`, `SceneSyncManager.cs`, `SceneSyncPatches.cs`, `SaveSyncManager.cs`):**
  - Routed `AbstractEquipUI` pause/unpause events through `EquipStateChanged` (`BroadcastEquipState`, `OnEquipStateChanged`, `FindEquipUI`) and refreshed `MapEquipUICardFront` (`EquipCardFrontRefresh`) on `OnRemoteLoadoutChanged()`.
  - Registered `MapSyncController` (`MapInteractiveActivated`, `MapStartUIAction`, `DialogueAction`) plus Harmony patches `MapInteractiveSyncPatches` (including `Interactor.Both` activation when `PlayerWithinDistance(0)` and `PlayerWithinDistance(1)`), `MapStartUISyncPatches` (local `LocalPlayerId` input routing), `MapDifficultyStartUISyncPatches`, `DialogueSyncPatches`, and `SpeechBubbleSyncPatches`.
- **Clean Title Exit & Disconnect Recovery (`PlayerManagerPatches.cs`, `CoopSessionManager.cs`, `SceneSyncManager.cs`, `SceneSyncPatches.cs`, `MapSyncController.cs`):**
  - Gated `PlayerManagerPatches.IsCoopGameplayAllowed()` on `PlayerData.inGame && !IsFrontendScene()`, preserving local `ReInput.players.GetPlayer(0)` input across frontend scenes on both Host and Guest.
  - Added `ExitToTitleSyncHelper`, `LevelPauseExitSyncPatches`, and `MapDLCExitSyncPatches`, and cleared dialogue/popup/`inGame`/slot states on `"scene_title"` transitions in `SceneSyncManager.ExecuteTransitionLocally()`.
  - Added `CoopSessionManager.OnApplicationQuit()` / `EndSession()`, `SceneSyncManager.OnSessionEnded()` barrier release & pause/equip teardown, `MapSyncController.OnSessionEnded()` prompt input rebind, and `PlayerManagerPatches.RestoreSinglePlayerInput()`.

---

### Standalone WPF Installer & Test Suite
- **Installer Engine & WPF UI** (`SteamLibraryLocator.cs`, `ModInstaller.cs`, `App.xaml`, `App.xaml.cs`, `MainWindow.xaml`, `MainWindow.xaml.cs`, `CoopHead.Installer.csproj`):
  - Auto-locates Cuphead via Windows Steam registry entries, `libraryfolders.vdf`, and `appmanifest_268910.acf` with a **Browse...** fallback.
  - Embeds `BepInEx_win_x64_5.4.23.6.zip`, `CoopHead.Plugin.dll`, and `CoopHead.Core.dll` into a single-file self-contained `dist\CoopHeadInstaller.exe`.
  - Fixed bottom button/tip cropping using `SizeToContent="Height"`, `WindowChrome` resizing, dark `CheckBox`/`ProgressBar` templates, per-directory `IsCupheadRunning(cupheadDir)` guard, config-preserving upgrades, clean uninstall, and `--self-check` automated layout & payload verification.
- **Automated Unit Tests** (`CoreProtocolTests.cs`, `InstallerTests.cs`):
  - `9/9` xUnit tests covering binary protocol + snapshot + map/parry packet round-trips, reliable UDP retransmission under 25% simulated packet loss, snapshot interpolation, multi-chunk UTF-8 save reassembly, shared shop wallet rules, Steam VDF parsing, and config-preserving installer/uninstaller workflows.
