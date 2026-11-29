# CoopHead v0.2.0 — Clean Hybrid Sync Contract & Rewrite Plan

> **Status:** Proposed architecture & wire contract for `v0.2.0` (`CoopProtocol.Version = 5`).
> **Baseline reference:** `v0.1.9` (`adb28d2`, PR #26 merged: partner parry spin/unfreeze, shared map popups, guest menu unlock), evolving the 2-channel architecture toward **full Host–Guest screen parity (Option A)**.

---

## 1. Why `v0.2.0` Is Needed (and What Playtests Proved)

The initial architecture established the right foundation:
- Both peers run Cuphead locally with **zero local input delay** (`Host = PlayerOne`, `Guest = PlayerTwo`, local `Rewired` Player 0 mapped to `LocalPlayerId`).
- Networking sits behind `ITransport` with **2 channels**: **Ch 0 (`Reliable`)** and **Ch 1 (`Unreliable`)**.

Over `v0.1.0`–`v0.1.9`, point fixes bypassed clean architectural boundaries and surfaced two structural problems:

### A. Empirical F10 Verification (`v0.1.9` Tutorial & `scene_level_slime` Tests)
1. **Tutorial idle vs. input test:** Standing still in the tutorial kept `UnityEngine.Random.state` mostly aligned (with occasional 1-off `59`/`61` FPS ticks self-correcting), whereas shooting, moving, and jumping consumed `Random` draws asymmetrically between `LocalPlayer` and `RemotePlayer` and diverged permanently.
2. **Boss idle test (`scene_level_slime`, zero player movement/shooting/parrying):** Even with **zero inputs**, normal `59`/`61` FPS jitter shifted `Level clock` and `Random.state` immediately, causing the boss's `IEnumerator` state machine to enter completely different attack states on Host vs. Guest and never recover — even across leaving and re-entering the level/overworld.
3. **Log diagnostics (`LogOutput.log`):**
   - `LevelStartSync` held `Time.timeScale = 0f` for `0.1–0.2 s` *after* `Level.Awake` / `CreatePlayers` without re-seeding `Random` on `SceneGo`.
   - Every `PlayerData.Save()` triggered `SendFullSaveToGuest` redundantly (5–6× back-to-back on transitions), and Guest's `OnSaveSnapshotComplete` called `ExecuteRemoteSceneName` with a locally generated random seed outside `SceneSyncManager`.

**Conclusion:** Dual-simulation RNG alignment cannot achieve Host–Guest boss parity. `v0.2.0` drops `RngCheckpoint`-based boss alignment and adopts **Option A: Host-Authoritative Bosses & Hazards** paired with zero-delay local player control.

### B. Accumulated Structural Debt in `v0.1.9`
1. **Overlapping scene barriers:** `SceneSyncManager` maintains both a `SceneLoadedReady` barrier on `SceneLoader.Out()` (8 s timeout; rarely reached on normal loads) and a `LevelStartSync` `Time.timeScale = 0` barrier on `Level.Start()` (30 s timeout), plus `_pendingExecute` and `_returnGuestToTitle` flags.
2. **Channel 0 vs. Channel 1 state races:** `PlayerActionEvent` (Ch 0, immediate) and `PlayerSnapshot` (Ch 1, 45–80 ms `SnapshotInterpolator` delay) mutate the same weapon firing and `Animator` state, papered over by `0.3s` `SnapshotRepairDelay`, `HoldRemoteAnimForParry` timers, and a `1.0s` `WatchForStuckPlayers` watchdog.
3. **Ad-hoc packet overloading:** `PlayerActionEvent` carries sub-opcodes `200` (shop exit), `201` (equip ready), `202` (equip raw button mask), and `203` (tutorial door activation).
4. **Fragile receiver resolution:** `ReadAndResolveReceiver` guesses targets across 4 fallback heuristics (`id` → `parent/name` → live key → `FindObjectsOfType` name + proximity) when Guest spawns/reparents parts out of step with Host.
5. **12+ scattered static re-entrancy booleans:** `IsApplyingRemoteSceneCommand`, `IsApplyingRemotePauseCommand`, `AllowLocalOutExecution`, `IsApplyingRemoteMapEvent`, `IsApplyingRemoteDialogue`, `IsApplyingRemoteAction`, `IsApplyingAuthoritativeDamage`, `IsApplyingAuthoritativeOutcome`, `IsApplyingRemoteSaveMutation`, `EquipInputReplay.Replaying`, `EquipInputReplay.InLocalHandleInput`, and `LevelDoorSyncPatches._hostApplying`.

---

## 2. Core Principles & Hybrid Parity Boundary

### Principles
1. **Single Owner per Domain:** Every mutable state has one authoritative owner. Non-owners send *intents/requests* or render *replicated state* — never both.
2. **Zero Local Input Delay:** `LocalPlayerId` (`PlayerOne` on Host, `PlayerTwo` on Guest) always moves, jumps, shoots, and parries locally at frame 0.
3. **Host-Authoritative World & Boss Parity (Generic, Not Per-Boss):** Host runs boss AI, enemy spawners, and boss/enemy projectiles, replicating active entity lifecycle & state via Cuphead's generic base types (`Level`, `AbstractLevelEntity`, `AbstractProjectile`, `DamageReceiver`, `Animator`, `SpriteRenderer`). Guest suppresses boss AI/spawners and collides locally (`PlayerDamageReceiver`) against Host-synced hazards.
4. **Epoch/Transition Fencing:** Every scene-scoped packet carries `transitionId`. Stale packets from previous scenes or disconnected sessions are dropped at the router.
5. **Strict 2-Channel Separation:**
   - **Ch 0 (`Reliable`, ordered):** Lifecycle, save snapshots, UI intents, player edge actions, entity spawn/destroy, damage, targets, outcomes.
   - **Ch 1 (`Unreliable`, latest-wins):** Continuous telemetry (`PlayerSnapshot`, `GhostPosition`, `EntityStateBatch`, `Ping/Pong`, `DebugStats`).
   - Ch 1 **never** overrides an active Ch 0 player action transition.
6. **Input Isolation Without UI Lockouts:** `PlayerInput` isolates character simulation (`PlayerOne` vs. `PlayerTwo`); `AnyPlayerInput` and `SlotSelectScreen` are **never** disabled to force sync.
7. **Scoped Re-entrancy:** One `SyncScope` utility replaces all 12+ static booleans.

### Architecture Overview (2-Channel Host-Authoritative Hybrid)

```mermaid
flowchart LR
    subgraph Host["Host Machine (PlayerOne = Local, PlayerTwo = Remote)"]
        HInput["Rewired P0 -> PlayerOne"]
        HRemote["RemotePlayerState Proxy -> PlayerTwo"]
        HBoss["Authoritative Boss AI / Spawns / Projectiles / HP / Outcome"]
        HSave["Host Save Slot (.sav) + Per-Player Wallets"]
    end

    subgraph Transport["ITransport (SteamP2P / LocalUdp, transitionId-fenced)"]
        Ch0["Ch 0: Reliable (Lifecycle, Save, UI, Actions, EntitySpawn, Damage, Outcome)"]
        Ch1["Ch 1: Unreliable (PlayerSnapshot, GhostPos, EntityStateBatch, Ping, Debug)"]
    end

    subgraph Guest["Guest Machine (PlayerTwo = Local, PlayerOne = Remote)"]
        GInput["Rewired P0 -> PlayerTwo"]
        GRemote["RemotePlayerState Proxy -> PlayerOne"]
        GBoss["Boss AI Suppressed; Renders Host Entities + Local Hazard Collision"]
        GSave["Mirrored Co-op Save (coophead_mirror_*.sav) + Per-Player Wallets"]
    end

    HInput -->|Ch1 Snapshots + Ch0 Player/UI Events| Transport
    Transport --> GRemote
    GInput -->|Ch1 Snapshots + Ch0 Player/UI Events| Transport
    Transport --> HRemote
    HBoss -->|Ch0 Spawn/Destroy/HP/Phase/Outcome + Ch1 EntityStateBatch| Transport
    Transport --> GBoss
    GInput -->|Ch0 DealDamage + WorldTriggerRequest| Transport
    Transport --> HBoss
    HSave <-->|Ch0 Save Snapshot + Per-Player Shop/Coin/Loadout| GSave
```

---

## 3. Domain Authority Matrix

| Domain | Authoritative Owner | Non-Owner Role | Sync Mechanism (Ch) | Invariant |
|---|---|---|---|---|
| **Session & Version** | Host (lobby), Both (version match) | Handshake & version gate | Ch 0 (`Handshake`, `HandshakeAck`, `Disconnect`) | Mismatched mod versions or `CoopProtocol.Version` never enter gameplay. |
| **Save File & Progression** | Host (`PlayerData` active slot) | Isolated mirror (`coophead_mirror_<hostSteamId>.sav`) | Ch 0 (`SaveSnapshotChunk/Complete`, `CoinCollected`, `WorldTriggerRequest`) | Guest never overwrites solo `.sav` slots; `SaveSnapshotComplete` never calls `SceneLoader` directly outside `SceneCoordinator`. |
| **Shop Wallets & Unlocks** | Owner per player slot (vanilla co-op rules) | Mirror partner's inventory & shop UI | Ch 0 (`ShopSelection`, `ShopPurchase`) | Only the buyer pays coins and unlocks the item; cursor/cant-afford/exit mirror cleanly. |
| **Loadouts** | Owner per `PlayerId` (`P1` = Host, `P2` = Guest) | Mirror partner loadout & card visual | Ch 0 (`LoadoutChanged`) | Each player equips independently. |
| **Scene Flow & `Level.Mode`** | Host | Request transitions (in-game only); obey `SceneTransitionExecute` | Ch 0 (`SceneTransitionRequest`, `SceneTransitionExecute`, `SceneReady`, `SceneGo`) | Only Host starts from Title/Slot Select; every scene transition increments `transitionId`. |
| **Local Player Simulation** | Owner (`LocalPlayerId`) | Remote proxy driven by snapshots + actions | Ch 1 (`PlayerSnapshot`, `GhostPosition`) + Ch 0 (`PlayerAction`, `PlayerHealth`, `ParryHit`, `PlayerRevived`) | Owner simulates movement, hits taken (`PlayerDamageReceiver`), death, and steal-revive; partner simulates parry-revive on live ghost. |
| **Boss / Enemy Simulation & Hazards** | Host (`Level.Current`, AI, spawners, boss projectiles) | Suppress boss AI/spawners; render replicated Host entities; collide locally against synced hazards; forward hits by `netId` | Ch 0 (`EntitySpawnDestroy`, `DealDamageToTarget`, `AuthoritativeReceiverHit`, `BossPhaseSync`, `BossHealthSync`, `LevelOutcome`) + Ch 1 (`EntityStateBatch`) | Both screens show the exact same boss state, attacks, and projectiles; Guest never triggers `zHack_OnWin()` / `_OnLose()`. |
| **Boss Targets** | Host (`PlayerManager.GetRandom`) | Consume fenced target queue | Ch 0 (`BossTargetSelected`) | Sequence/epoch fenced; underflows/skips logged and flushed on phase/transition changes. |
| **Shared UI (Pause, Equip, Map, Dialogue, Popups, Win)** | Symmetric / Intent-based | Execute shared UI intents locally | Ch 0 (`PauseStateChanged`, `EquipStateChanged`, `EquipCardInput`, `MapInteractiveActivated`, `MapStartUIAction`, `DialogueAction`, `SharedConfirm`) | Neither player's `AnyPlayerInput` or menu navigation is ever locked out. |

---

## 4. Unified Scene & Session Lifecycle State Machine

Replaces the dual `SceneLoadedReady` (8 s) + `LevelStartSync` (30 s) barriers, `_pendingExecute`, `_returnGuestToTitle`, and `SaveSyncManager.OnSaveSnapshotComplete`'s direct `ExecuteRemoteSceneName` call with **one** explicit state machine owned by `SceneCoordinator` (replacing `SceneSyncManager`).

```mermaid
stateDiagram-v2
    [*] --> FrontendMenu : Title / SlotSelect (Session idle or connected)

    FrontendMenu --> Transitioning : Host picks save / starts game\n[transitionId++]

    state InGame {
        Active --> TransitionRequested : Guest triggers exit/retry/level\n(sent to Host)
        TransitionRequested --> Transitioning : Host stamps transitionId + seed\n(broadcast SceneTransitionExecute)
        Active --> Transitioning : Host triggers transition\n[transitionId++]
        Transitioning --> BarrierWaiting : SceneLoader finishes load & Awake\n(send SceneReady(transitionId))
        BarrierWaiting --> Active : Host receives both Ready -> SceneGo(transitionId)\n(or BarrierTimeout -> force release)
        Active --> OutcomePending : Host hits Win/Lose\n(broadcast LevelOutcome(transitionId, won))
        OutcomePending --> Transitioning : Win/Retry/Exit transition
    }

    InGame --> FrontendMenu : ExitToTitle or Partner Disconnect\n(ResetCoopState + RestoreSinglePlayerInput)
```

### Lifecycle Rules
1. **Single `transitionId` (`uint`):** Incremented by Host on every `SceneTransitionExecute` (including join-in-progress sync from `SaveSyncManager`, which delegates scene entry to `SceneCoordinator`).
2. **One Barrier (`BarrierWaiting`):**
   - `SceneLoader.Out()` is **not** gated by a separate barrier (normal Cuphead loads go directly through `loop_cr` → `out_cr()`).
   - Upon `Level.Start()`, `Time.timeScale` is held at `0f` and `SceneReady(transitionId)` is sent reliably.
   - Host broadcasts `SceneGo(transitionId)` once both peers report `SceneReady(transitionId)`, and both sides apply `UnityEngine.Random.InitState(levelSeed)` cleanly on `SceneGo`.
   - If a newer `SceneTransitionExecute(transitionId + 1)` arrives while in `Transitioning` or `BarrierWaiting`, the previous state is cancelled immediately and the latest `transitionId` wins (no `_pendingExecute` race).
3. **Deduplicated Save Sync:**
   - Coalesce `PlayerData.Save()` broadcasts (one snapshot per frame / dirty-checked) and decouple save mirroring from scene loading (`SaveSnapshotComplete` only triggers a `SceneCoordinator` transition on initial join-in-progress).
4. **Clean Teardown (`ResetCoopState()`):**
   - Single teardown path on disconnect or exit to title: restores `Time.timeScale = 1f`, ends `Dialoguer` if active, closes `AbstractEquipUI` / `AbstractPauseGUI`, restores `QualitySettings.vSyncCount`, restores `PlayerManager` single-player slots, clears entity registries, and returns Guest to `scene_title` if `PlayerData.inGame`.

---

## 5. Host-Authoritative Bosses & Hazards Contract (Option A)

Rather than patching Cuphead's 5,642+ individual types or relying on fragile dual-sim RNG alignment, `v0.2.0` targets **Cuphead's generic engine base layers**:

### 5.1 Entity Addressing (`netId`)
- Host maintains a scene-scoped `EntityRegistry` assigning monotonic `uint netId` values per `transitionId`:
  - **Pre-placed scene entities:** Matched deterministically at scene load (`Level.Awake` / `SceneReady`) by deterministic hierarchy/ordinal key (`parentPath/name#ordinal`).
  - **Dynamically spawned entities (boss phases, minions, `AbstractProjectile`s):** Assigned a `netId` by Host at spawn/pool-activation and replicated via `EntitySpawnDestroy` (Ch 0).
- `DealDamageToTarget` and `AuthoritativeReceiverHit` reference exact `netId` (retaining ordinal key fallback only as diagnostics), eliminating `ReadAndResolveReceiver`'s 4-tier guessing and `"Hit target not found"` hit drops.

### 5.2 Replication & Guest AI Suppression
- **Host:** Runs normal boss AI, `AbstractLevelProperties`, spawners, and `AbstractProjectile` logic. Streams compact `EntityStateBatch` snapshots over **Ch 1** (~30–60 Hz, dirty-filtered / quantized `pos`, `rot`, `scaleX`, `animStateHash`, `animNormalizedTime`, `active/colliderEnabled`) for tracked boss bodies, minions, and active hazards.
- **Guest:**
  - Suppresses boss AI state-machine progression (`Level` / `AbstractLevelProperties` AI coroutines and non-player `AbstractProjectile` spawns) — applying only Host-driven `BossPhaseSync`, `AuthoritativeReceiverHit`, `BossHealthSync`, and `LevelOutcome`.
  - Instantiates/activates mirrored visual + `Collider2D` / `DamageReceiver` hazard proxies from `EntitySpawnDestroy` and drives their transforms, facing, colliders, and `Animator` states from `EntityStateBatch`.
  - **Local Hazard Collision & Damage:** Guest's `LocalPlayer` (`PlayerDamageReceiver`) collides locally against those Host-synced hazard colliders (zero input lag, and Guest only gets hit by hazards that genuinely exist on Host's screen), and Guest's weapon shots collide locally against Host-synced `DamageReceiver`s and forward `DealDamageToTarget(netId, ...)`.
- **Fenced `BossTargetSelected` Queue:** Any remaining shared target hooks (`PlayerManager.GetRandom()`) tag events with `(transitionId, stateIndex, targetSeq)`, flush on phase/transition changes, and log underflows/skips cleanly.

### 5.3 Time, Frame Pacing & Parry Hit-Stop
- Keep V-Sync off + `Application.targetFrameRate = 60` while `Session.IsActive` (restored on disconnect).
- **No random-latency remote parry freeze:** Under Option A, only Host simulates Boss AI/timers, so a local parry's `PauseManager.Pause()` hit-stop on Guest no longer desynchronizes boss state. We keep partner parry hit-stop disabled on the non-parrying machine (avoiding the 1-ping-late screen freeze UX regression noted in PR #13 / PR #26), while keeping spin, spark, SFX, and safe animator cleanup.

### 5.4 Pre-Implementation Spike Required Before Phase 5 Coding
Before implementing `EntitySpawnDestroy` / `EntityStateBatch`, inspect `Assembly-CSharp.dll` base types (`Level`, `AbstractLevelProperties`, `AbstractLevelEntity`, `AbstractProjectile`, `BasicProjectile`, `DamageReceiver`, pooling helpers) to verify:
1. How Cuphead instantiates vs. pools boss projectiles (`Create(...)` / `ObjectPool`) and attaches custom behavior subclasses.
2. Whether suppressing boss coroutines on Guest is cleanest at `Level` / `AbstractLevelComponent` / `Coroutine` entry points or by spawning lightweight visual+collider mirror prefabs indexed by prefab/asset path or pool ID.
3. Reference validation targets: a ground boss (`VeggiesLevel` + `SlimeLevel`) and a plane boss (`FlyingBlimpLevel`).

---

## 6. Remote Player State Contract (Eliminating Ch 0 vs. Ch 1 Races)

Today, `PlayerSnapshot` (Ch 1) and `PlayerActionEvent` (Ch 0) overwrite each other's weapon firing and `Animator` state. In `v0.2.0`:

1. **Ownership Split Between Ch 1 and Ch 0:**
   - **Ch 1 (`PlayerSnapshot`) owns:** Position, velocity, look/aim direction (`LookX`, `LookY`, `TrueLookX`, `MoveX`, `MoveY`), movement flags (`Grounded`, `Ducking`, `Dashing`, `Shrunk`, `Locked`, `GravityReversed`), and **locomotion** animator state (`Idle`, `Run`, `Jump`, `Duck`, `MapWalk/Idle`).
   - **Ch 0 (`PlayerActionEvent`, `ParryHit`, `PlayerHealthEvent`, `PlayerRevived`) owns:** Discrete **edge transitions** (`SwitchWeapon`, `StartBasic`/`EndBasic`, `StartEx`/`FireEx`/`EndEx`, `StartSuper`/`EndSuper`, `StartParry`, `DashStart`, `ChaliceDoubleJump`, `Health/Death/Revive`).
2. **Explicit `RemotePlayerState` Machine (no ad-hoc timers):**
   - Replace `_suppressRemoteAnimUntil` and `SnapshotRepairDelay` with an explicit state struct per `PlayerId`:
     - Tracks `ActiveWeapon`, `IsFiringBasic`, and `ActiveOverride (None | Parry | ParryHit | Ex | Super | Dead)` tagged with monotonic `actionSeq`.
     - While `ActiveOverride != None`, Ch 1 updates **transform/look only** and does **not** overwrite `Animator` or weapon firing state.
     - On weapon/firing reconciliation, Ch 1 only repairs mismatches against the last acknowledged `actionSeq` (never fighting an in-flight Ch 0 transition).
3. **Safe Remote Parry Lifecycle:**
   - `StartParry` raises `LevelPlayerMotor.OnParryEvent` cleanly (preserving the spin animation from PR #26).
   - `ParryHit` runs cleanup steps individually with guaranteed `finally` exit of `ActiveOverride` + `ResumeNormanAnim()`, so a single failed step can never freeze the partner.

---

## 7. Input & UI Isolation Contract

1. **Gameplay Input (`PlayerInput`):**
   - Active only when `Session.IsActive && PlayerData.inGame && !IsFrontendScene() && Level.AllowMultiplayer`.
   - `LocalPlayerId` → `Rewired.Player(0)`. `RemotePlayerId` → emptied `Rewired.Player(1)` (returns `0f`/`0`/`false`).
   - `CupheadInput.InputDisplayForButton` resolves glyphs against `Rewired` Player `0` for `LocalPlayerId`.
2. **`CupheadInput.AnyPlayerInput` & Menus (Never Lock Out):**
   - `SlotSelectScreen.Update` and `AnyPlayerInput` are **never** disabled on Guest (`v0.1.9` PR #26 behavior preserved).
   - On `scene_title` / `scene_slot_select`, Guest can browse freely; `SceneCoordinator` ignores Guest `SceneTransitionRequest` packets from menu scenes while showing the passive *"Waiting for host to pick save & start"* status pill.
3. **Clean Typed UI Sync (Preserve `EquipInputReplay` Pragmatically):**
   - **Map Popups (`MapEventNotification`) & Win Screen (`scene_win`):** Either player's confirm press emits `SharedConfirm(transitionId, kind)` on Ch 0; both screens dismiss/advance cleanly.
   - **Equip Menu (`AbstractEquipUI` / `MapEquipUICard`):** Keep `EquipInputReplay` (it only overrides `Rewired.Player.GetButtonDown` synchronously while `Replaying == true` inside the partner card's `HandleInput`), place it cleanly under `SyncScope`, keep `LoadoutChanged` as authoritative reconciliation, and move it out of `PlayerActionEvent` `201/202` into dedicated `EquipCardInput` (`36`).
   - **Shop (`ShopScene`):** Replace `PlayerActionEvent` `200` by extending `ShopSelection` (`15`) to carry `Exit` alongside `Select` / `CantPurchase` (keeping per-player wallets + `ShopPurchase`).
   - **Tutorial / World Doors (`TutorialLevelDoor`):** Replace `PlayerActionEvent` `203` with `WorldTriggerRequest` (`16`) so Guest requests Host execution and Host broadcasts the resulting save/scene delta.

---

## 8. Wire Protocol (`CoopProtocol.Version = 5`)

Existing `v4` packet IDs (`1–5`, `10–15`, `20–28`, `30–35`, `40–46`, `60`) are **preserved** so logs remain directly comparable across versions. All gameplay/scene packets (`20–48`) are fenced by `uint transitionId`.

| ID | Packet | Ch | Direction | Purpose & Changes from v4 |
|---|---|---|---|---|
| **Session (`1–9`)** | | | | |
| `1` | `Handshake` | Ch 0 | Both | `protocolVersion (5)`, `isHost`, `name`, `modVersion` |
| `2` | `HandshakeAck` | Ch 0 | Both | Accepted/rejected + reason + `partnerModVersion` |
| `3` | `Ping` | Ch 1 | Both | `sendRealtime` (moved to Ch 1 / kept compatible) |
| `4` | `Pong` | Ch 1 | Both | Echo `sendRealtime` |
| `5` | `Disconnect` | Ch 0 | Both | Clean disconnect reason |
| **Save & Shop (`10–19`)** | | | | |
| `10` | `SaveSnapshotChunk` | Ch 0 | H → G | Chunked `PlayerData` JSON + `Dialoguer` state |
| `11` | `SaveSnapshotComplete` | Ch 0 | H → G | Slot, `player1IsMugman`, `inGame`, initial scene/map (routed via `SceneCoordinator`) |
| `12` | `LoadoutChanged` | Ch 0 | Both | Independent `PlayerLoadout` for `playerId` |
| `13` | `ShopPurchase` | Ch 0 | Both | Per-player wallet purchase (`buyer`, `kind`, `itemId`, `cost`) |
| `14` | `CoinCollected` | Ch 0 | Both | `coinId`, `collected`, `collector` |
| `15` | `ShopSelection` | Ch 0 | Both | Extended with `Exit` action (replaces `PlayerActionEvent` `200`) |
| `16` | `WorldTriggerRequest` | Ch 0 | G → H | **New:** replaces `PlayerActionEvent` `203` (e.g. `TutorialLevelDoor` on Host) |
| **Scene & UI (`20–29`)** | | | | |
| `20` | `SceneTransitionRequest` | Ch 0 | G → H | `fromTransitionId`, target scene/level/context, `levelMode` (ignored in menu scenes) |
| `21` | `SceneTransitionExecute` | Ch 0 | H → G | New `transitionId`, target scene/level/context, `levelMode`, `rngSeed` |
| `22` | `SceneLoadedReady` | Ch 0 | Both | Reused as single barrier `SceneReady`: `transitionId`, `sceneName` |
| `23` | `PauseStateChanged` | Ch 0 | Both | `transitionId`, `paused` |
| `24` | `EquipStateChanged` | Ch 0 | Both | `transitionId`, `open` |
| `25` | `MapInteractiveActivated` | Ch 0 | Both | `transitionId`, `activatorId`, entity key/pos, initial `levelMode` |
| `26` | `MapStartUIAction` | Ch 0 | Both | `transitionId`, `Next(dir, mode)` / `Out()` |
| `27` | `DialogueAction` | Ch 0 | Both | `transitionId`, `Continue` / `Choice` / `Cursor` / `End`, `fromLine` |
| `28` | `SharedConfirm` | Ch 0 | Both | `transitionId`, `SharedConfirmKind` (win screen & map notifications) |
| `29` | `LevelStartSync` | Ch 0 | H → G | Reused as single barrier `SceneGo`: `transitionId`, `sceneName` |
| **Player Sync (`30–39`)** | | | | |
| `30` | `PlayerSnapshot` | Ch 1 | Both | `transitionId`, `seq`, `lastActionSeq`, mode, pos/vel/look/flags/anim |
| `31` | `PlayerActionEvent` | Ch 0 | Both | `transitionId`, `actionSeq`, `playerId`, `PlayerActionKind` (gameplay only; `200–203` removed) |
| `32` | `PlayerHealthEvent` | Ch 0 | Both | `transitionId`, `playerId`, HP, super, shield, dead, deaths, pos |
| `33` | `PlayerRevived` | Ch 0 | Both | `transitionId`, `revivedId`, pos, `isSteal` |
| `34` | `GhostPosition` | Ch 1 | Both | `transitionId`, pos |
| `35` | `ParryHit` | Ch 0 | Both | `transitionId`, `actorId`, `hitEnemy`, spark/target coords |
| `36` | `EquipCardInput` | Ch 0 | Both | **New:** `transitionId`, `playerId`, `EquipCardOp (ButtonMask | Ready)`, `arg` (replaces `201/202`) |
| **Level & Boss Authority (`40–49`)** | | | | |
| `40` | `DealDamageToTarget` | Ch 0 | G → H | `transitionId`, `netId`, fallback key/pos, damage payload |
| `41` | `AuthoritativeReceiverHit` | Ch 0 | H → G | `transitionId`, `netId`, fallback key/pos, damage payload + boss HP/state |
| `42` | `BossHealthSync` | Ch 0 | H → G | `transitionId`, `stateIndex`, `currentHealth` |
| `43` | `BossPhaseSync` | Ch 0 | H → G | `transitionId`, `rngSeed`, `stateIndex`, `currentHealth` |
| `44` | `BossTargetSelected` | Ch 0 | H → G | `transitionId`, `stateIndex`, `targetSeq`, `PlayerId` |
| `45` | `ObjectParried` | Ch 0 | Both | `transitionId`, `netId` / entity key/pos, `parrierId` |
| `46` | `LevelOutcome` | Ch 0 | H → G | `transitionId`, `won` |
| `47` | `EntitySpawnDestroy` | Ch 0 | H → G | **New (Option A):** `transitionId`, `netId`, spawn/destroy op, asset/pool key, init transform |
| `48` | `EntityStateBatch` | Ch 1 | H → G | **New (Option A):** `transitionId`, `tickSeq`, packed entity transforms/anim/collider flags |
| **Diagnostics (`60+`)** | | | | |
| `60` | `DebugStats` | Ch 1 | Both | F10 `DevDebugOverlay` telemetry (clock, frames, FPS, boss state, RNG hash, counts, pos error, unmatched hits, target skips) |

---

## 9. Single Re-entrancy Guard (`SyncScope`)

Replace all 12+ static booleans with a small scope utility in `src/CoopHead.Plugin/Sync/SyncScope.cs`:

```csharp
internal enum SyncDomain { Scene, Pause, MapUI, Dialogue, PlayerAction, EquipReplay, AuthoritativeDamage, AuthoritativeOutcome, SaveMutation }
```

Each domain exposes `SyncScope.IsActive(SyncDomain)` and `using (SyncScope.Enter(SyncDomain.X))` with reference-counted depth (safe for nested calls and guaranteed `Dispose()` cleanup even on exceptions).

---

## 10. Migration Plan: `v0.1.9` → `v0.2.0`

1. **Phase 1 — Protocol & Core Fencing (`CoopHead.Core`):**
   - Bump `CoopProtocol.Version = 5`; update `PacketType` enum (preserving v4 IDs) and `PlayerSnapshotData` (`transitionId`, `lastActionSeq`); add `BossTargetQueue` and `SyncScope` unit tests in `CoopHead.Tests`.
2. **Phase 2 — `SyncScope`, `SceneCoordinator` & Save Trigger Cleanup:**
   - Replace dual barriers in [`SceneSyncManager.cs`](../src/CoopHead.Plugin/Sync/SceneSyncManager.cs) with the single `transitionId`-fenced state machine (`SceneLoadedReady` / `LevelStartSync` barrier release + `SceneGo` re-seed) and single `ResetCoopState()`.
   - Coalesce `Save_Postfix` snapshots in [`SavePatches.cs`](../src/CoopHead.Plugin/Patches/SavePatches.cs) and route join-in-progress loads from [`SaveSyncManager.cs`](../src/CoopHead.Plugin/Save/SaveSyncManager.cs) through `SceneCoordinator`.
3. **Phase 3 — Clean UI & Typed Intent Packets:**
   - Migrate `PlayerActionEvent` `200–203` into `ShopSelection.Exit`, `WorldTriggerRequest`, and `EquipCardInput`; move `EquipInputReplay` under `SyncScope`.
4. **Phase 4 — `RemotePlayerState` State Machine:**
   - Refactor [`PlayerSyncController.cs`](../src/CoopHead.Plugin/Sync/PlayerSyncController.cs) into explicit `RemotePlayerState` (Ch 1 locomotion vs. Ch 0 `ActiveOverride` actions), removing `0.3s` `SnapshotRepairDelay` / `_suppressRemoteAnimUntil` races.
5. **Phase 5 — Host-Authoritative Boss & Hazard Replication (Option A):**
   - **Step 5a (Decompile Spike):** Inspect Cuphead's `Level`, `AbstractLevelProperties`, `AbstractLevelEntity`, `AbstractProjectile`, and `DamageReceiver` instantiation/pooling in `Assembly-CSharp.dll` to finalize the exact `EntitySpawnDestroy` / `EntityStateBatch` wire layout and Guest AI suppression hooks.
   - **Step 5b (Core & Fenced Targets):** Implement deterministic `EntityRegistry` (`netId`), fenced `BossTargetSelected` queue, and ordinal receiver fallback diagnostics.
   - **Step 5c (Boss & Hazard Replication):** Suppress Guest boss AI/spawners, stream Host `EntitySpawnDestroy` + `EntityStateBatch`, and validate on reference fights (`VeggiesLevel`, `SlimeLevel`, `FlyingBlimpLevel`, plus a Run & Gun stage).

---

## 11. Verification & Acceptance Criteria for `v0.2.0`

- **Automated (`CoopHead.Tests`):**
  - All `CoopProtocol.Version = 5` packet round-trips pass (including `EntitySpawnDestroy` / `EntityStateBatch`).
  - Stale `transitionId` packets are dropped cleanly without mutating active state.
  - `BossTargetQueue` enforces `(transitionId, stateIndex, targetSeq)` ordering, flushes on phase/transition change, and flags underflows/skips; `SyncScope` cleans up safely on exceptions.
- **Twin Test & Online Playtest Gates (with `DevDebugOverlay` F10):**
  - **Menus & Popups:** Guest browses Title/Slot Select freely; neither player can soft-lock the other on `MapEventNotification`, `SpeechBubble`, `AbstractEquipUI`, or `ShopScene`.
  - **Barrier & Transitions:** Zero `_pendingExecute` drops or redundant save snapshot bursts across `World Map → Level → Retry → Win → World Map`.
  - **Parry & Revive:** Partner parry shows spin + spark without freezing animator or jarring remote screen freezes; ghost parry/steal revives complete cleanly without hitting a `1.0s` watchdog.
  - **Full Boss Parity (`SlimeLevel`, `VeggiesLevel`, `FlyingBlimpLevel`):** `DevDebugOverlay` shows matching `Boss phase`, `Boss HP`, `Enemies`, and `Projectiles` on both Host and Guest throughout multi-minute fights, with zero unmatched hits and local hazard collisions matching what both screens display.
