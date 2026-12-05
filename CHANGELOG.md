# Changelog

All notable changes, architecture decisions, and live co-op bug root cause analyses for **CoopHead** are documented in this file.

---

## [Unreleased] - Thin-Guest (`CoopProtocol.Version = 15`, `gameplay/thin-guest`)

### Playtest Fixes: Revive Visibility, Frogs & Plane Shrink (`CoopProtocol.Version = 15`)
- **Death / Revive Visibility & Ghost Float Recovery (`PlayerSyncController.cs`, `PlayerSyncPatches.cs`, `GameAccess.cs`):**
  - Fixed revived partners becoming invisible (`activeSelf == false`) when `WatchRemoteReviveFlag` cleared `_isReviving` or when `OnRemoteHealthEvent`/`ApplyRemoteSnapshot` ran after `OnPreRevive` already cleared `IsDead` before `reviveDelay_cr` completed; `ForceCompletePlayerRevive` now calls `ForceCompletePlayerRevive` on timeout and checks `!player.gameObject.activeInHierarchy` (`SetActive(true)`).
  - Hooked `PlayerDeathEffect.OnAnimationComplete`/`OnAnimationCompletePlane` and added `WatchDeathEffects()` so stalled `PlayerDeathEffect` intro/exit animations recover cleanly instead of leaving a ghost frozen without `float_cr()` or stuck exiting.
- **Plane Shrink Loop Fix (`PlayerSyncPatches.cs`, `PlayerSyncController.cs`):**
  - Added `PlanePlayerAnimSyncPatches` skipping `PlanePlayerAnimationController.HandleShrunk()` on `RemotePlayerId` so local empty inputs don't repeatedly revert `ShrinkState` to `Shrink_Out` and spam `"player_plane_expand"` every snapshot tick.
  - Updated `ApplyAnimationState` on `PlanePlayerController` to drive Animator Layer 1 weight (`snap.Shrunk ? 1f : 0f`) and play `"player_plane_shrink"` / `"player_plane_expand"` once per transition.
- **Frogs Slot Platforms, Multi-Layer Flame & Child Colliders (`PacketType.cs`, `EntityWire.cs`, `EntityReplicator.cs`):**
  - Bumped `CoopProtocol.Version` to `15`; extended `EntityState` with `ExtraAnimLayers` (syncing Animator layers `1..7` when `layerCount > 1`, fixing `FrogsLevelBisonBullet` `"Small"`/`"Big"` fire layer visibility) and `EntityChildState` with per-child `Collider2D.enabled` (`ChildFlagHasCollider`/`ChildFlagColliderEnabled`) so conditional child hitboxes (`BisonBullet.flame`) stay off until Host enables them.
  - Added `"Damage Shit!"` trigger `CollisionChild` (`240x40`) on mirrored `AbstractFrogsLevelSlotBullet` entities in `EntityReplicator.CreateMirror` (skipped on Guest when `Start()` is silenced), and invalidated `_colliders` cache when `transform.childCount` changes so late `Start()` child colliders are tracked on Host.

### Pre-Scan Unity API Coverage (`CoopProtocol.Version = 14`)
- **Full `AudioManager` Sync & Local Audio Scoping (`PacketType.cs`, `WorldWire.cs`, `WorldSyncController.cs`, `WorldSyncPatches.cs`):**
  - Bumped `CoopProtocol.Version` to `14`; extended `WorldSfxOp` and `WorldWire` to sync `FadeBGMVolume`, `PlayBGM`, `StopBGM`, `PlayBGMPlaylistManually`, `ChangeBGMPitch`, `ChangeSFXPitch`, `Attenuation`, and `Pan`, plus added `plane_shmup_` (`plane_shmup_bomb_fire` / `plane_shmup_bomb_explosion`) to `IsLocalPlayerOrUiSfx`.
  - Split `WorldSyncController.IsInLocalAudioScope()` from keyed `IsLocalPlayerOrUiSfx(key)` so unkeyed/global operations (`StopAll`, `StartBGMAlternate`, BGM fade/play/stop/pitch) actually replicate instead of short-circuiting on empty keys; gated global audio on `!SceneLoader.CurrentlyLoading` and added `PlayerAudioScopePatches` around player Super and `LevelGameOverGUI` `ChangeBGMPitch` callers.
- **Non-Null `Effect.Create` Suppression & Player Scopes (`WorldSyncPatches.cs`):**
  - Replaced `WorldVfxSyncPatches.Create_Prefix` null-return suppression with `Create_Postfix` visual/collider/particle/audio silencing on Guest (`SuppressGuestEffect`) so boss/enemy `Effect.Create(...)` callers that dereference `.transform`, `.Play()`, or `.GetComponent()` never throw `NullReferenceException`.
  - Added `ArcadePlayerWeaponManager.CreateExDust` and `PlayerLevelSpreadExChild/<trail_cr>c__Iterator0.MoveNext` to `PlayerEffectScopePatches`.
- **Direct `OnTriggerEnter2D` Exceptions (`GuestAiSuppressionPatches.cs`):**
  - Patched the only two gameplay subclasses overriding `OnTriggerEnter2D` directly (bypassing `AbstractCollidableObject`): suppressed `FlyingMermaidLevelSplashManager.OnTriggerEnter2D` on Guest so disabled trigger callbacks don't spawn duplicate splashes, and isolated `PirateLevelSquidProjectile.OnTriggerEnter2D` so each peer inks only on its own local player hit (`RemotePlayerId` ignored) and `"Level_Ground"` destruction remains Host-authoritative.

### World 1 Playtest Fixes (`CoopProtocol.Version = 13`)
- **Plane Weapons & Player Effect Scope (`WorldSyncPatches.cs`, `WorldSyncController.cs`):**
  - Added `PlayerEffectScopePatches` around `AbstractPlaneWeapon.fireProjectile`, `AbstractLevelWeapon.fireProjectile`, `LevelPlayerWeaponManager.CreateExDust`, `PlanePlayerAnimationController.Breakout`, and `PlayerSuperBeam.OnDealDamage` plus `PlaneLevelEffect`/`PlayerSuper`/`PlaneSuper` recognition in `IsLocalPlayerOrUiEffect`, preventing `WorldVfxSyncPatches.Create_Prefix` from returning `null` to callers that immediately dereference `.transform` (which crashed `AbstractPlaneWeapon.fireWeapon_cr` with `NullReferenceException` on Guest).
- **Plane Super Override Cleanup (`RemotePlayerState.cs`, `PlayerSyncController.cs`):**
  - Added `RemotePlayerState.SuperEnded()` and cleared `RemoteOverride.Super` when a remote `PlanePlayerController` leaves `Super` (`PlanePlayerWeaponManager` has no `EndSuper()` method), so snapshot animation sync resumes after a remote Plane Super.
- **Audio Fade Sync (`PacketType.cs`, `WorldWire.cs`, `WorldSyncPatches.cs`, `WorldSyncController.cs`):**
  - Bumped `CoopProtocol.Version` to `13`; added `WorldSfxOp.FadeSfxVolume` and `WorldSfxOp.FadeSfxVolumeLinear` forwarding `AudioManager.FadeSFXVolume` / `FadeSFXVolumeLinear` to Guest, fixing looped SFX like `flower_boomerang_1` / `flower_boomerang_2` playing indefinitely on Guest.
- **Overworld Djimmi Spin Guard (`PlayerSyncPatches.cs`):**
  - Blocked `MapPlayerAnimationController.UpdateDjimmiCode(int)` for `RemotePlayerId`, preventing un-decayed remote map directions from `ApplyMapAnimation` (`SetDirectionRotation`) from triggering phantom Game Djimmi activations.
- **Death Effect / Super Guards & Diagnostics (`PlayerSyncController.cs`, `PlayerSyncPatches.cs`, `GameAccess.cs`):**
  - Guarded `PlayerSyncController.OnRemoteHealthEvent` to accept only `RemotePlayerId`, enforced mutually-exclusive active sprite (`cuphead`/`mugman`/`chalice`) in `PlayerDeathEffectSyncPatches.Init_Postfix`, and added concise event logging on `StartSuper` and `PlayerDeathEffect.Init`.

### Generic Thin-Guest Fixes & Cleanup (`CoopProtocol.Version = 12`)
- **Non-Collidable `AbstractMonoBehaviour` Spawns & Guest Coroutine Suppression (`EntityTracker.cs`, `EntityTrackerPatches.cs`, `GuestAiSuppressionPatches.cs`, `EntityReplicator.cs`):**
  - Widened spawned entity tracking from `AbstractCollidableObject` to gameplay `AbstractMonoBehaviour` prefabs (`VeggiesLevelOnionTearsStream`, `AbstractFrogsLevelSlotBullet` / `FrogsLevelTigerBullet`, etc.) while keeping deterministic scene-entity registration scoped to `AbstractCollidableObject`.
  - Blocked `MonoBehaviour.StartCoroutine(IEnumerator)` on suppressed Guest enemy/entity components (`GuestCoroutineSuppressionPatches`) so replicated Animator events (e.g., `FrogsLevelTall.OnMorphAnimationComplete`, `VeggiesLevelOnion.StartCrying`) cannot start local AI loops or spawn duplicate attack waves on Guest.
  - Added dirty child transform/sprite replication (`EntityChildState` in `EntityWire.cs`) for sub-parts animated in code rather than via root `Animator` (e.g., `FrogsLevelTigerBullet.bullet`, `FrogsLevelBisonBullet.flame`), and re-scanned colliders when an entity initially had `0` colliders at `Awake`.
- **Dynamic `SpriteRenderer` & `Parryable` Sync + No-Op `OnCollisionPlayer` Filtering (`EntityWire.cs`, `EntityReplicator.cs`, `PacketType.cs`):**
  - Bumped `CoopProtocol.Version` to `12`; expanded `EntitySpawnFlags` (`FlipX`, `FlipY`, `SpriteHidden`) and `EntityState` (`ushort` flags + dynamic `Parryable`, `FlipX`, `FlipY`, `SpriteHidden`). Fixes projectiles/enemies that call `SetParryable(true)` or set `SpriteRenderer.flipY` / `enabled = false` in `Start()` or `Die()` (e.g., `MausoleumLevelGhostBase`).
  - Excluded `AbstractProjectile` subclasses with a 1-byte `ret` `OnCollisionPlayer` override (`HasNoOpOnCollisionPlayer`) and no `CollisionChild` from setting `CanHurt`, preventing non-damaging parryable projectiles (`Mausoleum` ghosts) from dealing false hazard hits on Guest.
- **Scene Entity Destruction & Guest Parry Fixes (`EntityTracker.cs`, `EntityReplicator.cs`, `PlayerSyncPatches.cs`, `LevelSyncController.cs`, `GameAccess.cs`):**
  - Broadcast `EntityReplicator.HostDestroyed` for **both `EntityKind.Spawned` and `EntityKind.Scene`** entities destroyed mid-level when `!SceneLoader.CurrentlyLoading`, fixing killed scene-placed Run & Gun enemies (`Lobber`, `FlowerGrunt`, etc.) remaining alive and damaging Guest (`LogOutput.log` verified).
  - Allowed Guest local parries against silenced parryable `AbstractLevelEntity` components (`!entity.enabled && entity.canParry`) inside `ParryEffectSyncPatches.OnCollision_Prefix` without re-enabling their AI scripts, and preferred exact name matching in `LevelSyncController.OnObjectParried`.
  - Deferred `TryHandleGuestHazardCollision` damage against `Parryable` hazards while Guest's local player is actively in `ParryState.Parrying`, preventing physics trigger dispatch order from cancelling a parry against pink projectiles/entities.
- **Dead & Obsolete Code Removal (`GameAccess.cs`, `PacketIO.cs`, `EntityReplicator.cs`, `LevelSyncController.cs`, `SceneCoordinator.cs`, `LevelSyncPatches.cs`):**
  - Removed 17 unused reflection members from `GameAccess.cs`, unused `WriteInt16`/`ReadInt16` from `PacketIO.cs`, unused `_mirrorObjects`/`IsMirror` from `EntityReplicator.cs`, and obsolete Puppet-Mode mid-level `UnityEngine.Random.InitState` reseeding (`BossPhaseSync`, `ReleaseLevelBarrier`, `LevelLifecycleSyncPatches.Awake_Prefix`).

### Architectural Pivot (Puppet Mode -> Thin-Guest)
- Replaced Puppet Mode (`v0.2.0`–`v0.2.6` on `master`, `CoopProtocol.Version = 10`) with the **Thin-Guest** architecture (`CoopProtocol.Version = 11`):
  - **Root Cause:** Even idle `60` vs `59/61` FPS frame jitter shifted `CupheadTime.WaitForSeconds` coroutines and `UnityEngine.Random` consumption mid-phase, permanently diverging bosses and `ObjectPool` entities across peers.
  - **Host Authority:** Host simulates boss AI, spawners, `ObjectPool` lifetimes, non-player SFX/VFX, external `VelocityManager` forces, and `CupheadLevelCamera` state.
  - **Guest Role:** Guest suppresses boss/level AI and spawners (`OnLevelStart`, `OnStateChanged`, `PlatformingLevelEnemySpawner`, `DragonLevelPlatformManager`), destroys or recycles stray local non-player spawns cleanly, renders Host mirrors, and evaluates local player dodging/hits against Host's `CanHurt` flag.

### Protocol, Replication & World Streams
- **Wire Protocol (`PacketType.cs`, `SceneFraming.cs`, `EntityWire.cs`, `WorldWire.cs`, `SyncScope.cs`):**
  - Bumped `CoopProtocol.Version` from `10` to `11`, renamed wire IDs `22`/`29` to `SceneReady`/`SceneGo`, and retired `BossPattern` (`38`) / `BossTargetSelected` (`44`).
  - Added `WorldSfx` (`50`, Ch 0), `WorldVfx` (`51`, Ch 1), `PlayerForces` (`52`, Ch 1), and `CameraState` (`53`, Ch 1); expanded `SceneFraming.IsSceneScoped` to `20–53` and added `SyncDomain.WorldAudioVfx`.
  - Extended `EntityWire` with `Active`, `CanHurt`, and `ColliderEnabled` flags for phase-activated scene bodies, pooled platforms, and Guest mirror hazard detection.
- **Entity, Pool & Hazard Sync (`EntityTracker.cs`, `EntityReplicator.cs`, `EntityTrackerPatches.cs`, `GuestAiSuppressionPatches.cs`):**
  - Removed Puppet Mode `PatternSync`, `BossPatternQueue`, `BossTargetQueue`, and `MirrorDeathPatches`.
  - Hooked `ObjectPool.Spawn`, `Recycle`, and `RecycleAll`; deferred inactive non-pooled Host spawns (`_deferredInactive`, e.g., Dragon clouds) until activated.
  - Eagerly suppressed stray Guest spawns (`Awake` / `PoolGet`, hiding renderers, colliders, and animators) and destroyed/recycled non-player local spawns in `LateUpdate` (eliminating duplicate boss bodies like `Veggies_Potato`).
  - Kept `AbstractSwitch` (`ParrySwitch`) and `LevelPlatform` active under `SilenceComponentTree`; patched `AbstractProjectile.checkCollision` (bypassing `lifetime < SafeTime` when `Update()` is silenced) and used `NetIdOf` so projectiles and `CollisionChild` hitboxes deal Guest hazard damage cleanly.
- **World Audio/VFX, Forces, Camera & Survivor Follow (`WorldSyncController.cs`, `WorldSyncPatches.cs`, `PlayerManagerPatches.cs`, `PlayerSyncController.cs`):**
  - Forwarded non-player `AudioManager` SFX and `Effect` VFX (`SyncDomain.WorldAudioVfx` prevents Guest local/forwarded double-play), `PlayerTwo` external `VelocityManager` forces, and `CupheadLevelCamera` state (`_position`, `zoom`, bounds, lock applied in `CupheadLevelCamera.Update` prefix before `LateUpdate` `Move()`).
  - Restored vanilla `PlayerManager.DoesPlayerExist` (`!IsDead`) and `BothPlayersActive` inside levels once `Level.Current.PlayersCreated` is set, keeping Run & Gun cameras following the surviving player after Host death, and cleared `PlayerIsReviving` in `ForceCompletePlayerRevive`.
- **Docs & Verification:** Updated [SYNC_CONTRACT.md](docs/SYNC_CONTRACT.md) and [SYNC_AUDIT.md](docs/SYNC_AUDIT.md); `CoopHead.Tests` (`71/71` passing) and Twin Tests on `House`, `Tutorial`, `Veggies`, and `Platforming_Level_1_1` (pending online Steam P2P + World 1–2 sweep).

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
