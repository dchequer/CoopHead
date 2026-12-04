# CoopHead v0.2 — Thin-Guest Sync Contract & Architecture (`CoopProtocol.Version = 12`)

> **Status:** Active implementation contract for `v0.2` promotion (`CoopProtocol.Version = 12`, built on `gameplay/thin-guest`).
> **Evolution:** Started from `v0.1.9` (`adb28d2`), delivered Phases 0–5c + `PatternSync` across `v0.2.0`–`v0.2.6`, and pivoted from Puppet Mode (`D4`) to **Thin-Guest** before promoting `v0.2` to **Latest** (`v0.1.9` remains Stable until World 1–2 verification completes).

---

## 0. Locked Architectural Decisions

| # | Topic | Decision |
|---|---|---|
| D1 | **Promotion bar** | Keep `v0.2.x` in the beta pre-release channel until **Thin-Guest + `ObjectPool` replication** passes World 1–2 (`Veggies`, `Slime`, `Flower`, `Frogs`, `FlyingBlimp`, `Dragon`, `FlyingBird`, World 1 Run & Gun) and [SYNC_AUDIT.md](./SYNC_AUDIT.md) checks. Build locally on `gameplay/thin-guest` during development while keeping `v0.2.6` intact on `master`. |
| D2 | **Boss & level model (Thin-Guest)** | **No Guest boss/enemy AI scripts.** Guest suppresses `Level.OnLevelStart`, `Level.OnStateChanged`, `PlatformingLevelEnemySpawner`, and AI `Update`/`FixedUpdate`/coroutines on scene Boss bodies and Host mirrors (keeping only `Animator`, `Renderer`, `Collider2D`, `DamageReceiver`, and contact/parry hooks). Deletes `PatternSync`, `BossPatternQueue`, `BossTargetQueue`, `_inert` per-frame loops, `MirrorDeathPatches`, and `MirrorLifetimePatches`. |
| D3 | **Zero local input delay** | `Host = PlayerOne`, `Guest = PlayerTwo`. Each peer maps `Rewired` Player 0 to `LocalPlayerId` and simulates its own movement, shooting, hits taken, and parries at frame 0. |
| D4 | **Pooled & mid-fight objects (`ObjectPool` + Boss bodies)** | Hook `ObjectPool.Spawn` / `Recycle` as logical `Spawn` / `Destroy` over `EntitySpawnDestroy` (`47`) + `EntityStateBatch` (`48`). Mid-fight instantiated Boss bodies (`VeggiesLevelOnion`, `Carrot`, etc.) replicate via `EntitySpawnDestroy`; scene-placed bodies carry an `Active` flag in `EntityStateBatch` (`SlimeLevel.bigSlime`, `tombStone`, etc.). |
| D5 | **Zero 1-frame phantom window** | Eagerly suppress Guest non-player spawns and pool acquires at `Awake` / `PoolGet` (and block unclassified collisions), unhiding in `LateUpdate` only if player-owned (`IsIgnored`). |
| D6 | **World SFX & VFX** | Host forwards non-player `AudioManager` events (`WorldSfx`, `50`) and `Effect.Create` spawns (`WorldVfx`, `51`). Guest mutes local non-player Animator/script SFX & VFX so nothing double-plays while keeping local/remote player and UI audio/VFX local. |
| D7 | **Forces & camera** | Host replicates `PlayerTwo`'s external `VelocityManager` forces (`PlayerForces`, `52`) and `CupheadLevelCamera` state (`CameraState`, `53`) generically — covering wind, magnets, conveyors, and Run & Gun camera locks without per-boss patches. |
| D8 | **Replicated hazard motion & Guest hit/parry** | Mirrors extrapolate up to `0.25 s` (bodies `0.1 s`) using `Time.unscaledDeltaTime` (unaffected by Guest-local parry hit-stop). Guest takes hits instantly from local overlaps and reports `GuestHazardHit(netId)` (`49`); Guest parries pink mirrors optimistically and reports `ParryHit`/`ObjectParried(netId)`. |
| D9 | **Joining & saves** | Guests only join while Host is on `scene_title` or `scene_slot_select` (`HandshakeRejectReason.HostInGame`). Guest writes to `coophead_mirror_<hostSteamId>.sav`. Shop wallets are per-player (vanilla co-op rules). |
| D10 | **Protocol & docs cleanup** | Bundle Thin-Guest + `ObjectPool` + eager suppression + sprite/child/non-collidable replication into `CoopProtocol.Version = 12`, rename `PacketType` `22`/`29` to `SceneReady`/`SceneGo` (preserving wire IDs), and refresh [CHANGELOG.md](../CHANGELOG.md) + this contract for `v0.2` promotion. |

---

## 1. Architecture Overview (2-Channel Thin-Guest Contract)

```mermaid
flowchart LR
    subgraph Host["Host Machine (PlayerOne = Local, PlayerTwo = Remote)"]
        HInput["Rewired P0 -> PlayerOne"]
        HRemote["RemotePlayerState Proxy -> PlayerTwo"]
        HWorld["Authoritative Boss AI / Spawns / ObjectPool / SFX / VFX / Forces / Camera"]
        HSave["Host Save Slot (.sav) + Per-Player Wallets"]
    end

    subgraph Transport["ITransport (SteamP2P / LocalUdp, transitionId-fenced)"]
        Ch0["Ch 0: Reliable (Lifecycle, Save, UI, Actions, EntitySpawn, WorldSfx, Damage, Outcome)"]
        Ch1["Ch 1: Unreliable (PlayerSnapshot, GhostPos, EntityStateBatch, WorldVfx, Forces, Camera, Ping, Debug)"]
    end

    subgraph Guest["Guest Machine (PlayerTwo = Local, PlayerOne = Remote)"]
        GInput["Rewired P0 -> PlayerTwo"]
        GRemote["RemotePlayerState Proxy -> PlayerOne"]
        GWorld["Boss AI Stopped; Renders Host Entities/VFX/SFX + Applies Forces/Camera + Local Hazard Collision"]
        GSave["Mirrored Co-op Save (coophead_mirror_*.sav) + Per-Player Wallets"]
    end

    HInput -->|Ch1 Snapshots + Ch0 Player/UI Events| Transport
    Transport --> GRemote
    GInput -->|Ch1 Snapshots + Ch0 Player/UI Events| Transport
    Transport --> HRemote
    HWorld -->|Ch0 Lifecycle/Sfx/Outcome + Ch1 EntityState/Vfx/Forces/Camera| Transport
    Transport --> GWorld
    GInput -->|Ch0 DealDamage + GuestHazardHit + WorldTriggerRequest| Transport
    Transport --> HWorld
    HSave <-->|Ch0 Save Snapshot + Per-Player Shop/Coin/Loadout| GSave
```

---

## 2. Domain Authority Matrix

| Domain | Authoritative Owner | Non-Owner Role | Sync Mechanism (Ch) | Invariant |
|---|---|---|---|---|
| **Session & Version** | Host (lobby), Both (version match) | Handshake & version gate | Ch 0 (`Handshake`, `HandshakeAck`, `Disconnect`) | Mismatched versions or `HostInGame` never enter gameplay. |
| **Save & Progression** | Host (`PlayerData` active slot) | Isolated mirror (`coophead_mirror_<hostSteamId>.sav`) | Ch 0 (`SaveSnapshotChunk/Complete`, `CoinCollected`, `WorldTriggerRequest`) | Guest never touches solo `.sav` slots; `SaveSnapshotComplete` never loads scenes. |
| **Shop & Loadouts** | Owner per `PlayerId` (`P1` Host, `P2` Guest) | Mirror partner inventory, cursor, & card | Ch 0 (`ShopSelection`, `ShopPurchase`, `LoadoutChanged`) | Only buyer pays and unlocks; loadouts stay independent. |
| **Scene Flow & `Level.Mode`** | Host | Request transitions in-game; obey `SceneTransitionExecute` | Ch 0 (`SceneTransitionRequest`, `SceneTransitionExecute`, `SceneReady`, `SceneGo`) | Every scene transition increments `transitionId`; one `Level.Start` barrier holds until `SceneGo`. |
| **Local Player Simulation** | Owner (`LocalPlayerId`) | Remote proxy (`RemotePlayerState`) | Ch 1 (`PlayerSnapshot`, `GhostPosition`) + Ch 0 (`PlayerActionEvent`, `PlayerHealthEvent`, `ParryHit`, `PlayerRevived`) | Owner simulates movement, hits taken, death, steal-revive; partner parries live ghost. |
| **Boss, Enemies, & Hazards** | Host (AI, `Awake`, `ObjectPool`, `DamageReceiver`, `LevelOutcome`) | Suppress Guest AI/spawners; render Host mirrors (`Animator`/`Renderer`/`Collider2D`/`DamageReceiver`); collide locally (`GuestHazardHit`) & forward shots by `netId` | Ch 0 (`EntitySpawnDestroy`, `DealDamageToTarget`, `AuthoritativeReceiverHit`, `GuestHazardHit`, `ObjectParried`, `BossHealthSync`, `BossPhaseSync`, `LevelOutcome`) + Ch 1 (`EntityStateBatch`) | Single simulation source of truth; Guest never triggers `zHack_OnWin`/`_OnLose` or un-authorized enemy damage. |
| **World SFX, VFX, Forces, & Camera** | Host | Mute non-player Animator/script SFX & VFX; play `WorldSfx`/`WorldVfx`; apply `PlayerForces` & `CameraState` | Ch 0 (`WorldSfx`) + Ch 1 (`WorldVfx`, `PlayerForces`, `CameraState`) | Player & UI audio/VFX stay local on both PCs without double-playing boss SFX/VFX. |
| **Shared UI & Score** | Symmetric / Intent-based | Execute shared intents; sum per-player `ScoreContribution` | Ch 0 (`PauseStateChanged`, `EquipStateChanged`, `EquipCardInput`, `MapInteractiveActivated`, `MapStartUIAction`, `DialogueAction`, `SharedConfirm`, `ScoreContribution`) | Neither player's `AnyPlayerInput` or menu cursor is locked out. |

---

## 3. Unified Scene Lifecycle & `TransitionFence`

```mermaid
stateDiagram-v2
    [*] --> FrontendMenu : scene_title / scene_slot_select

    FrontendMenu --> Transitioning : Host picks save / starts game\n[transitionId++]

    state InGame {
        Active --> TransitionRequested : Guest triggers exit/retry/level\n(sent to Host)
        TransitionRequested --> Transitioning : Host stamps transitionId + seed\n(broadcast SceneTransitionExecute)
        Active --> Transitioning : Host triggers transition\n[transitionId++]
        Transitioning --> BarrierWaiting : Level.Start freezes Time.timeScale = 0\n(send SceneReady(transitionId))
        BarrierWaiting --> Active : Host receives both Ready -> SceneGo(transitionId)\n(re-seed Random & unfreeze)
        Active --> OutcomePending : Host hits Win/Lose\n(broadcast LevelOutcome(transitionId, won))
        OutcomePending --> Transitioning : Win/Retry/Exit transition
    }

    InGame --> FrontendMenu : ExitToTitle or Partner Disconnect\n(ResetCoopState + RestoreSinglePlayerInput)
```

- **Router-level fencing (`TransitionFence`):** `CoopSessionManager` prepends `transitionId` to every packet in `20–53` and drops mismatched packets before handlers run.
- **Single teardown (`SceneCoordinator.OnSessionEnded`):** Resets `SyncScope`, closes pause/equip UIs, unfreezes `Time.timeScale = 1f`, restores `vSyncCount`, clears registries, and sends Guest back to `scene_title` if `PlayerData.inGame`.

---

## 4. Entity Lifecycle, `ObjectPool`, & Guest Suppression

1. **Host Tracking (`EntityTracker` + `EntityReplicator`):**
   - **Scene entities (`Scene` bit):** `AbstractCollidableObject`s present in the scene at `Level.Start` get deterministic path keys (`Root[0]/Child[3]:Type`). `AbstractLevelEntity` and `DamageReceiver` scene objects stream `Active`, transform, and `Animator` state in `EntityStateBatch` (`20 Hz`, `<= 1100 B` per packet).
   - **Dynamic & Boss-body spawns (`Spawned` ids):** Any non-player `AbstractCollidableObject` created after `Level.Start` (including mid-fight `LevelProperties.<Boss>.Entity` spawns such as Onion/Carrot/Tombstone, and non-pooled entities that awake inactive such as Dragon clouds once activated) receives a Host `netId` and is announced via `EntitySpawnDestroy` (`Spawn` / `Destroy`), with `Active` streamed for non-projectile entities.
   - **Pooled objects (`ObjectPool`):** Harmony patches on `ObjectPool.Spawn` and `ObjectPool.Recycle` trigger logical `Spawn` on acquire and logical `Destroy` on recycle/return, using the same `EntitySpawnDestroy` + `EntityStateBatch` pipeline.
2. **Guest Suppression (No Puppet Scripts):**
   - **Level & Spawner suppression:** `Level` subclass `OnLevelStart()` / `OnStateChanged()` overrides and `PlatformingLevelEnemySpawner.StartSpawning()` / `Spawn()` / `loop_cr()` are skipped on Guest.
   - **Scene & Mirror AI shutdown:** On scene-placed `AbstractLevelEntity`s (after `Level.Start`) and on Host mirrors instantiated in `CreateMirror`, AI scripts are silenced (`enabled = false` + `StopAllCoroutines()`), while `Animator`, `Renderer`, `Collider2D`, `DamageReceiver`, `AbstractSwitch` (`ParrySwitch`), `LevelPlatform` (`enabled` kept `true`, coroutines stopped), and collision/parry methods remain active. Host streams `CanHurt` (`FlagCanHurt`) and `ColliderEnabled` (`FlagCollider`) in `EntityStateBatch`/`EntitySpawn`, so Guest handles hazard hits directly on overlap and updates Animator poses via `Update(0f)` without relying on disabled enemy/projectile `Update()` or `DamageDealer` loops.
   - **Eager suppression & removal for stray Guest spawns/pools:** Any `AbstractCollidableObject` awoken or acquired from `ObjectPool` on Guest after `Level.Start` (outside `CreatingMirror`) has its renderers/colliders/animators hidden immediately and unclassified collisions blocked until `LateUpdate` verifies whether it is player/effect-owned (`IsIgnored`). Non-player local spawns are recycled (`ObjectPool.Recycle`) or deactivated and destroyed immediately in `LateUpdate`.
3. **Damage & Parry Resolution:**
   - `DealDamageToTarget`, `AuthoritativeReceiverHit`, `GuestHazardHit`, `ParryHit`, and `ObjectParried` carry `netId` directly (keeping `LevelSyncController` key/position fallback only as a safety net for unindexed sub-colliders). On Host, P2 proxy collisions with `Spawned` or `Scene` hazard entities (`AbstractProjectile` / `AbstractLevelEntity` excluding platforms and switches) are gated on `ReplayingGuestHit` so Guest's screen stays authoritative for Guest hazard hits.
   - Host keeps `DamageReceiver.TakeDamage`, `AbstractLevelProperties` `CurrentHealth`/`stateIndex`, and `zHack_OnWin`/`_OnLose` authoritative.

---

## 5. World SFX, VFX, Forces, & Camera Contract

1. **World SFX (`WorldSfx`, `50`, Ch 0):**
   - Scope guard (`SyncDomain.WorldAudioVfx`) marks forwarded world audio playback; local player, remote player replay, pause/UI, and HUD audio bypass suppression.
   - On Host (during an active level after `Level.Start`), `AudioManager` calls (`Play`, `PlayLoop`, `Stop`, `Pause`, `Unpaused`, `StopAll`, `StartBGMAlternate`) outside `SyncDomain.WorldAudioVfx` and player/UI keys emit `WorldSfx` reliably (`Play(Sfx)`/`Stop(Sfx)` funnel through `string` overloads).
   - On Guest, non-player/non-UI `AudioManager` calls outside `SyncDomain.WorldAudioVfx` are suppressed locally so only Host-forwarded `WorldSfx` + local/remote player + UI audio play.
2. **World VFX (`WorldVfx`, `51`, Ch 1):**
   - On Host, `Effect.Initialize(Vector3 pos, Vector3 scale, bool randomR)` outside `SyncDomain.WorldAudioVfx` and player/UI effects sends `WorldVfx` (`prefabKey`, `pos`, `scale`, `rotZ`).
   - On Guest, non-player `Effect.Create` outside `SyncDomain.WorldAudioVfx` is suppressed locally, and incoming `WorldVfx` packets instantiate/play the matching `Effect` prefab inside `SyncDomain.WorldAudioVfx`.
3. **External Forces (`PlayerForces`, `52`, Ch 1):**
   - Host samples `PlayerTwo`'s `LevelPlayerMotor.velocityManager` external forces (`GroundForce`, `AirForce`, active `Force` entries) and streams them to Guest's `PlayerTwo` motor (`ApplyGuestExternalForces`), driving boss winds, magnets, and conveyors automatically.
4. **Camera Sync (`CameraState`, `53`, Ch 1):**
   - Host streams `CupheadLevelCamera.Current`'s unshaken `_position` (`posX`, `posY`), `cam.zoom` (carried in the `OrthoSize` float slot, since `CupheadLevelCamera.OrthographicSize` is constant `360`), `cameraLocked`, `autoScrolling`, `Left`, `Right`, `Bottom`, and `Top` when `LevelStarted`.
   - Guest applies bounds, lock flags, `_position`, `zoom`, and `Move()` inside `CupheadLevelCamera.Update` prefix (returning `false` once `HasGuestCamera` is active) so `CupheadLevelCamera.LateUpdate()` preserves both Host tracking and local camera shake without reverting `transform.position`.

---

## 6. Remote Player State & UI Isolation

- **`RemotePlayerState` (`src/CoopHead.Core/Sync/RemotePlayerState.cs`):** Separates Ch 1 locomotion (`PlayerSnapshot`) from Ch 0 `ActiveOverride` edges (`Parry`, `ParryHit`, `Ex`, `Super`, `Dead`, `Dash`) using `LastAppliedActionSeq` + single-claim repairs (`TryClaimRepair`).
- **UI & Input (`InputPatches.cs`, `SavePatches.cs`):**
  - `PlayerInput` isolates `LocalPlayerId` (`Rewired` 0) vs. `RemotePlayerId` (`Rewired` 1). Once `Level.Current.PlayersCreated` is true, vanilla `PlayerManager.DoesPlayerExist` (`!IsDead`) and `BothPlayersActive` run untouched so camera `Center`/`GetFirst` follows the surviving player when either player dies.
  - `AnyPlayerInput` and `SlotSelectScreen.Update` are never locked out.
  - Typed packets handle Shop (`ShopSelection.Exit`), World doors (`WorldTriggerRequest`), and Equip cards (`EquipCardInput` wrapping `EquipInputReplay` inside `SyncScope`).

---

## 7. Wire Protocol (`CoopProtocol.Version = 12`)

Packets `20–53` are automatically fenced by `uint transitionId` in `CoopSessionManager`. Existing wire IDs (`1–5`, `10–16`, `20–37`, `40–43`, `45–49`, `60`) remain intact; `38` (`BossPattern`) and `44` (`BossTargetSelected`) are retired.

| ID | Packet | Ch | Direction | Purpose |
|---|---|---|---|---|
| `1–5` | `Handshake`, `HandshakeAck`, `Ping`, `Pong`, `Disconnect` | Ch 0 / Ch 1 | Both | Session setup, version + `HostInGame` check, RTT ping |
| `10–16` | `SaveSnapshotChunk`, `SaveSnapshotComplete`, `LoadoutChanged`, `ShopPurchase`, `CoinCollected`, `ShopSelection`, `WorldTriggerRequest` | Ch 0 | H→G / Both | Co-op mirror save, per-player shop, independent loadouts, coins, triggers |
| `20–29` | `SceneTransitionRequest`, `SceneTransitionExecute`, `SceneReady`, `PauseStateChanged`, `EquipStateChanged`, `MapInteractiveActivated`, `MapStartUIAction`, `DialogueAction`, `SharedConfirm`, `SceneGo` | Ch 0 | Both / H→G | Unified `transitionId`-fenced scene flow, single `Level.Start` barrier, symmetric UI intents |
| `30–37` | `PlayerSnapshot` (Ch 1), `PlayerActionEvent`, `PlayerHealthEvent`, `PlayerRevived`, `GhostPosition` (Ch 1), `ParryHit`, `EquipCardInput`, `ScoreContribution` | Ch 1 / Ch 0 | Both | `RemotePlayerState` movement/actions, health/revive, parries, equip input, shared score |
| `40–43` | `DealDamageToTarget`, `AuthoritativeReceiverHit`, `BossHealthSync`, `BossPhaseSync` | Ch 0 | G→H / H→G | `netId`-based enemy damage & authoritative HP/phase |
| `45–49` | `ObjectParried`, `LevelOutcome`, `EntitySpawnDestroy`, `EntityStateBatch` (Ch 1, v12: `ushort` flags + `Parryable`, `FlipX`/`FlipY`/`SpriteHidden`, dirty `EntityChildState` list), `GuestHazardHit` | Ch 0 / Ch 1 | Both / H→G / G→H | Generic entity/non-collidable/pool/boss replication, Guest hazard hits & parries, win/lose |
| `50` | `WorldSfx` | Ch 0 | H → G | **v11:** Non-player `AudioManager` play/loop/stop/pause/BGM-alt |
| `51` | `WorldVfx` | Ch 1 | H → G | **v11:** Non-player `Effect` spawn (`prefabKey`, pos, scale, rotZ) |
| `52` | `PlayerForces` | Ch 1 | H → G | **v11:** `PlayerTwo` `VelocityManager` external forces |
| `53` | `CameraState` | Ch 1 | H → G | **v11:** `CupheadLevelCamera` position, zoom, lock, and bounds |
| `60` | `DebugStats` | Ch 1 | Both | F10 `DevDebugOverlay` telemetry |

---

## 8. Acceptance Gates for `v0.2` Promotion

- **Automated (`CoopHead.Tests`):** All `CoopProtocol.Version = 12` wire round-trips (`EntityWire` +`Active`/`Parryable`/`FlipX`/`FlipY`/`SpriteHidden`/child states, `WorldWire` for `WorldSfx`/`WorldVfx`/`PlayerForces`/`CameraState`), `TransitionFence`, `SyncScope`, `RemotePlayerState`, and `ScoreTally` tests pass.
- **In-Game (Twin Test + Online Playtest on World 1–2):**
  - World 1 (`Veggies`, `Slime`, `Flower`, `Frogs`, `FlyingBlimp`, Run & Gun) + World 2 (`Dragon` cloud platforms & phase 3, `FlyingBird` feathers) match on both screens: bosses, pooled platforms/feathers, hazards, wind/camera locks, SFX/VFX, results scores, and Guest deaths/parries.
  - Zero double-played boss SFX/VFX on Guest and zero 1-frame phantom spawns/collisions.
