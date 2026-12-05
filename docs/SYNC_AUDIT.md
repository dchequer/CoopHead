# CoopHead Sync Audit, Timeline & Thin-Guest Coverage

> **Goal:** Achieve reliable Host–Guest parity across World 1–2 (`Veggies`, `Slime`, `Flower`, `Frogs`, `FlyingBlimp`, `Dragon`, `FlyingBird`, and World 1 Run & Gun) so `v0.2` can replace `v0.1.9` as the Stable ("Latest") release, while laying down a clean architecture that scales to World 3, Inkwell Hell, and the DLC.

---

## 1. Project Timeline & Architectural Pivot

| Stage | Branch / Release | Architecture | Status & Outcome |
|---|---|---|---|
| **Baseline** | `v0.1.9` (`adb28d2`, Stable) | Early player sync, no generic boss/entity replication | Stable release currently live while `v0.2` bakes in beta. |
| **Phases 0–5c + PatternSync** | `master` (`v0.2.0`–`v0.2.6`, Beta, `CoopProtocol.Version = 10`) | **Puppet Mode:** Both PCs ran full Cuphead boss AI; Host synced `NextPattern`, `BossTargetSelected`, `UnityEngine.Random` seeds, and body transforms (`PatternSync`, `BossPatternQueue`, `BossTargetQueue`). | **Retired.** Idle & live tests showed FPS jitter (`60` vs `59/61` fps) and `Time.deltaTime` coroutines permanently diverged RNG within a phase, requiring per-boss AI patches across ~35+ bosses and failing on `ObjectPool` entities. |
| **Thin-Guest Pivot** | `gameplay/thin-guest` (`CoopProtocol.Version = 11`, uncommitted local dev) | **Thin-Guest:** Host simulates all bosses, enemies, projectiles, `ObjectPool` entities, wind forces, camera, SFX, and VFX. Guest suppresses AI/spawners, destroys stray local spawns, renders Host mirrors, and detects Guest-screen hazard collisions via Host's `CanHurt` flag. | **Active implementation.** Generic across bosses/DLC without per-boss AI hooks. See §2 and §3 for verified results and remaining gaps. |

---

## 2. Verified Milestones on `gameplay/thin-guest` (`CoopProtocol.Version = 11`)

1. **Automated Unit Tests (`CoopHead.Tests`):** `64/64` passing (`CoopProtocol.Version = 11`, `EntityWire` +`Active`/`CanHurt`/`ColliderEnabled`, `WorldWire`, `SceneFraming`, `TransitionFence`, `SyncScope`, `RemotePlayerState`, `ScoreTally`).
2. **Tutorial & Elder Kettle House (Twin Test verified):**
   - Fixed `CupheadLevelCamera` tracking: Guest now applies `_position`, `zoom` (`AbstractCupheadGameCamera.set_zoom`), bounds, lock flags, and `Move()` inside `CupheadLevelCamera.Update` prefix so `CupheadLevelCamera.LateUpdate()` never snaps `transform.position` back to `(0, 0)`.
3. **Veggies / Botanic Panic (`scene_level_veggies`, Twin Test verified):**
   - `56/56` spawned entities matched in exact order (`0` diff); `340/341` hits resolved by `netId` (`0` fallbacks, `1` late post-death `CarrotHitbox` miss); clean transition to `scene_win` with shared results.
   - Eliminated duplicate Ghost Potato underneath Host's mirror by recycling/destroying non-player Guest spawns (`RemoveStrayGuestSpawn`) instead of keeping disabled ghosts alive.
   - Restored Guest hazard damage by patching `AbstractProjectile.checkCollision` (bypassing `lifetime < SafeTime` when `Update()` is silenced), resolving `CollisionChild` `netId`s via `NetIdOf`, and driving Guest hits from Host's `CanHurt` flag (`TryHandleGuestHazardCollision`).
4. **Forest Follies Run & Gun (`Platforming_Level_1_1`, Twin Test verified + post-test fix):**
   - `85` identical scene entity IDs (`397AD545`), `11/11` spawns (`5/5` live), `0` lookup misses/fallbacks, `16/16` World SFX, `7/7` World VFX, and `0 px` remote position error.
   - **Fix applied after test (pending next Twin Test):** Stopped `PlayerManagerPatches.DoesPlayerExist_Prefix` / `BothPlayersActive_Prefix` from forcing `true` once `Level.Current.PlayersCreated` is set, so `PlayerManager.GetFirst()` / `Center` skips dead `PlayerOne` and follows the surviving player instead of stalling the Run & Gun camera on Host's death spot. Also cleared `PlayerIsReviving` in `ForceCompletePlayerRevive` to prevent the 2 s stuck-revive warning.

---

## 3. World 1–2 Acceptance Test Matrix (`v0.2` Promotion Gate)

Before committing, building the release installer, and promoting `v0.2` from beta to Latest:

- [x] **House & Tutorial:** Transitions, loadouts, camera pan, parries, door exits.
- [x] **Mausoleum I:** Ghosts orientation, parryability, non-damaging collision, and urn win verified cleanly in Steam P2P (`v12`).
- [x] **World 1 — Botanic Panic (`Veggies`):** Potato/Onion/Carrot phases (including Onion tear streams), Guest damage taken & dealt, `scene_win`.
- [ ] **World 1 — Forest Follies (`Platforming_Level_1_1`):** Fixed `EntityKind.Scene` mid-level destroy propagation (`EntityTracker.CanBroadcastDestroy`), silenced `AbstractLevelEntity` parry detection (`ParryEffectSyncPatches`), and `Parryable` hazard-damage deferral during `ParryState.Parrying`; pending Steam P2P re-verify.
- [ ] **World 1 — Ruse of an Ooze (`Slime`):** Phase 1->2 (`bigSlime` `Scene` `Active` flag & `CanBroadcastDestroy` fix on `Explode()`), Phase 3 (`tombStone`), Animator `Bool` transition stability, bouncing velocity extrapolation; pending Steam P2P re-verify.
- [ ] **World 1 — Floral Fury (`Flower`):** Phase 1->2 visual transition, boomerang/seed projectiles, `AudioManager.FadeSFXVolume` sync (`WorldSfxOp.FadeSfxVolume`), pollen parryables, platform spawns; pending Steam P2P re-verify.
- [ ] **World 1 — Clip Joint Calamity (`Frogs`):** Both frogs, fan wind (`PlayerForces`), slot machine / coin / tiger / bull / snake platforms & hazards (`ObjectPool`, `AbstractFrogsLevelSlotBullet` `"Damage Shit!"` mirror hitbox, `ExtraAnimLayers` + child `Collider2D` for `BisonBullet` `"Big"` flame); pending Steam P2P re-verify (`v15`).
- [ ] **World 1 — Threatenin' Zeppelin (`FlyingBlimp` / `ShmupTutorial`):** Plane boss (`Level.Mode` + `PlanePlayerController`), `PlayerEffectScopePatches` for `AbstractPlaneWeapon.fireProjectile` VFX/shots, `RemotePlayerState.SuperEnded()` for Plane Super, UFOs, `moonLady` morph, camera `zoom` changes (`CameraState`); pending Steam P2P re-verify.
- [ ] **World 2 — Fiery Frolic (`Dragon`):** Cloud platforms (`_deferredInactive` non-`ObjectPool` spawns + `LevelPlatform.enabled = true`), phase 2/3 (`LeftSideDragon`), stormy phase-3 visuals.
- [ ] **World 2 — Aviary Action (`FlyingBird`):** Plane fight, pooled feathers (`ObjectPool.Spawn`/`Recycle`), mini-bird Wally Jr. phase.
- [ ] **Online Steam P2P Playtest:** Verify non-Twin-Test latency behavior (~40–100 ms RTT), Guest hazard hit feel, revive/steal-HP flows, and zero memory/pool leaks across retries.

---

## 4. Known Thin-Guest Edge Cases & Potential Next Walls (World 1–4 & DLC)

Categories from the original 46-`Level`-subclass / ~850-script audit mapped to how **Thin-Guest** handles each one (and where remaining edge cases may appear):

| Category | Examples | Thin-Guest Coverage & What to Watch |
|---|---|---|
| **A. Player Forces & Wind (`LevelPlayerMotor.AddForce`)** | `FrogsLevelTall` fan, `BaronessLevelCastle` scroll, `DicePalaceDominoLevelFloor` conveyor, `FlyingMermaidLevelSeahorseSpray`, `RobotLevelRobotChest` magnet, `FlyingCowboyLevelCowboy` vacuum | Covered by `WorldSyncController` streaming `PlayerForces` (`52`) from Host `PlayerTwo` motor (`GroundForce`, `AirForce`, active `Force`s). **Watch:** verify `Frogs` fan & directional `Force.yAxisForce` push Guest smoothly at 20 Hz. |
| **B. Camera Locks, Zoom & Scrolling (`CupheadLevelCamera`)** | Run & Gun (`PlatformingLevelBigEnemy`, `FunhousePlatformingLevelWall`, `HarbourPlatformingLevelOctopus`), `FlyingBlimp` zoom, DLC camera bosses | Covered by `CameraState` (`53`) applying `_position`, `zoom`, `cameraLocked`, `autoScrolling`, and bounds inside `CupheadLevelCamera.Update` prefix. **Watch:** `Level` death/win `MoveRightCollider` & screen-edge wall colliders in Run & Gun. |
| **C. Pooled & Inactive-Awoken Objects (`ObjectPool` / Non-Pooled Pools)** | `DragonLevelCloudPlatform`, `FlyingBirdLevelBirdFeather`, `RobotLevelGemProjectile`, `AirplaneLevelDropBullet`, `ChessQueenLevelLightning`, Saltbaker/Mortimer/Glumstone projectiles | `ObjectPool.Spawn`/`Recycle`/`RecycleAll` mapped to `EntitySpawnDestroy`; non-pooled inactive spawns (`DragonLevelCloudPlatform`) tracked via `_deferredInactive` + `Active` bit (`FlagActive`). **Watch:** `Dragon` cloud jump-on `AddChild` smoothness under interpolation. |
| **D. Phase-Transition Background / Non-Collidable Effects** | `Dragon` phase-3 stormy sky tint, `Slime`/`Flower`/`Blimp` non-collidable background animations triggered inside `<Boss>.OnStateChanged()` | Because Guest skips `<Boss>.OnLevelStart()` / `OnStateChanged()` to avoid spawning duplicate attacks, pure visual background scripts inside `OnStateChanged()` do not auto-run on Guest. **Watch:** if a boss looks visually static/bright in Phase 2/3, forward targeted visual triggers or `WorldVfx`. |
| **E. `Animator` Parameters (`Bool` / `Int`) & Sharp Direction Flips** | `SlimeLevelSlime`, `FlowerLevelFlower` (`SetBool` transitions), bouncy bosses at 20 Hz | Currently `EntityReplicator` syncs `AnimHash` + `AnimTime` + `anim.Update(0f)`. **Watch:** if a `Bool`-driven outgoing transition causes a 1-frame flicker or 20 Hz linear extrapolation wobbles on bounces, consider syncing active `Bool`/`Int` params or bumping `EntityStateBatch` to 30 Hz. |
| **F. `OnTriggerEnter2D` Overrides & Special Damage Mechanics** | `PirateLevelSquidProjectile`, `FlyingMermaidLevelSplashManager` (override `OnTriggerEnter2D` directly, skipping `checkCollision`), `BeeLevelSecurityGuard.OnTakeDamage`, `ChessPawnLevel`, `Funhouse` gravity flip switches | Pre-scan verified those two as the only direct gameplay `OnTriggerEnter2D` overrides (`GuestAiSuppressionPatches`: `MermaidSplashSuppressionPatches`, `PirateSquidInkIsolationPatches`). Gravity flips and `AbstractSwitch` (`ParrySwitch`) remain enabled on Guest (`SilenceComponentTree` exempts `AbstractSwitch` and `LevelPlatform`). |
| **G. Missing Guest `Effect` Prefabs & `Effect.Create` Null Safety (`WorldVfx`)** | `WorldSyncController.FindEffectPrefab`, `WorldVfxSyncPatches` | `WorldVfxSyncPatches.Create_Postfix` silences suppressed Guest `Effect` renderers/colliders/particles/audio instead of returning `null` (preventing `.transform`/`.Play()` NREs across boss/enemy animation events). Prefabs use `Resources.FindObjectsOfTypeAll<Effect>()`; watch logs for `"No Effect prefab for world VFX ..."`. |

---

## 5. Dead Code & Cleanup Status

- **Why `[HarmonyPatch]` classes show `0` C# references:** All `[HarmonyPatch]` classes under `src/CoopHead.Plugin/Patches/` are discovered and applied at runtime by `CoopPlugin.Awake()` via `_harmony.CreateClassProcessor(type).Patch()` — `0` direct callers in IDE reference counts does **not** mean a patch class is dead.
- **Removed in `CoopProtocol.Version = 12` (`gameplay/thin-guest`):**
  - `GameAccess` (`src/CoopHead.Plugin/Reflection/GameAccess.cs`): removed the 17 unused reflection fields/methods (`MapOnPlayerJoined`, `SlotCanJoin`, `PlayerDataInventories`, `InvWeapons`, `InvSupers`, `InvCharms`, `ShopCurrentItem`, `MapDialogueStartSpeechBubble`, `MapUIPauseUI`, `SceneLoaderOut`, `ParryEffectParryAttack`, `StatsOnPreRevive`, `StatsOnRevive`, `StatsOnPartnerStealHealth`, `LevelDeathEffect`, `PlaneDeathEffect`, `CameraBounds`).
  - `PacketIO` (`src/CoopHead.Core/Net/PacketIO.cs`): removed unused `WriteInt16` and `ReadInt16`.
  - `EntityReplicator` (`src/CoopHead.Plugin/Sync/EntityReplicator.cs`): removed unused `IsMirror(AbstractCollidableObject)` and `_mirrorObjects`.
  - Obsolete Puppet-Mode mid-level RNG seed reseeding (`UnityEngine.Random.InitState` in `LevelSyncController` `BossPhaseSync`, `SceneCoordinator.ReleaseLevelBarrier`, and `LevelSyncPatches.Awake_Prefix`), retaining `CurrentLevelSeed` only for deterministic `CreatePlayers` Astral Cookie tie-breaking.
- **Intentional fallbacks kept:**
  - `GuestHazardHitPatches` (`EntityTrackerPatches.cs`): fallback when a collidable triggers `PlayerDamageReceiver.TakeDamage` without going through `TryHandleGuestHazardCollision`.

---

## 6. Next Steps for Future Turns / Developers

1. Run Twin Test on **World 1 Run & Gun (`Platforming_Level_1_1`)** first to confirm the `PlayerManagerPatches.DoesPlayerExist` fix lets the camera keep following Guest after Host dies.
2. Sweep the remaining World 1–2 checklist (§3) and fix only concrete issues observed in logs/visuals.
3. Update `CHANGELOG.md` for `v0.2` and run full CI/installer validation (`CoopHead.Tests` + `CoopHead.Installer`) before merging `gameplay/thin-guest` -> `master` and tagging release.
