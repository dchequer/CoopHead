# CoopHead v0.2.0 — Clean Hybrid Sync Contract & Rewrite Plan

> **Status:** **Accepted** architecture & wire contract for `v0.2.0` (`CoopProtocol.Version = 5`). The open questions were settled on 2026-11-29 (section 0). Breaking changes are allowed.
> **Baseline reference:** `v0.1.9` (`adb28d2`, PR #26 merged: partner parry spin/unfreeze, shared map popups, guest menu unlock), evolving the 2-channel architecture toward **full Host–Guest screen parity (Option A)**.

---

## 0. Locked Decisions (2026-11-29)

These answers settle the open design questions. Where an older section below disagrees, this section wins; the affected sections are updated to match.

| # | Topic | Decision |
|---|---|---|
| D1 | **Implementation order** | Phases 1 → 5 in order (section 10). The Phase 5 decompile spike runs at the start of Phase 5, not before Phase 1. |
| D2 | **Integration & releases** | Each phase merges straight to `master`. Starting at **`v0.2.0`**, every release keeps the `vX.Y.Z` tag format but is published as a **GitHub pre-release**; `v0.1.9` stays the stable "Latest" until `v0.2` is promoted. Phase 0 adds a launcher **beta channel** so testers can install pre-releases (section 10). |
| D3 | **Ownership** | All phases are implemented by one owner (PerrAdal + Claude Code), one PR per phase or sub-step. |
| D4 | **Guest boss handling** | **Option A, "puppet" mode first.** On the guest, boss and enemy scripts keep running for visuals, SFX and VFX, but they **cannot create gameplay entities** (projectiles, minions, hazards). Boss and enemy transforms and `Animator` state are **overwritten from the host**. Full script shutdown ("option B") is only considered if F10 shows puppet mode can't reach parity. |
| D5 | **Scope** | Validate on **World 1** first: The Root Pack (`VeggiesLevel`), Goopy Le Grande (`SlimeLevel`), Cagney Carnation (`FlowerLevel`), Ribby & Croaks (`FrogsLevel`), Hilda Berg (`FlyingBlimpLevel`, plane), and the World 1 Run & Gun levels (`PlatformingLevel`). The design must stay **generic** (base types only), because the goal is the whole game. |
| D6 | **Replicated hazard motion on the guest** | **Extrapolated** from the host's last position and velocity, and **corrected toward the host's state** on every `EntityStateBatch`. The host is authoritative over each hazard's existence, trajectory and destruction. Boss and enemy bodies are interpolated. |
| D7 | **Hits on the guest** | **Guest decides, host corrects the hazard.** The guest takes damage instantly from what collides on its own screen, then sends `GuestHazardHit(netId)` so the host destroys or ends that hazard on both screens. A host-side overlap with the guest's proxy **never** damages the guest (no ghost hits). Accepted trade-off: the host may occasionally see a projectile pass through the guest. |
| D8 | **Guest parry of host hazards** | **Optimistic.** A guest parry on a replicated pink hazard succeeds locally at once (spin, spark, hit-stop, super meter) and is reported to the host, which parries or removes its real entity. If the host's entity is already gone, the report is ignored; the guest's local parry stands. |
| D9 | **Guest SFX & VFX** | Come from the guest's own puppet scripts (D4). They don't have to match the host frame-for-frame; attacks and hazards must. |
| D10 | **Joining** | A guest can only join while the **host is on the title screen or slot select**. If the host is already in a map or level, the handshake is rejected with a clear reason and the guest stays in its menu. There is no join-in-progress, so `SaveSnapshotComplete` never loads a scene. |
| D11 | **Guest-local hit-stop** | While the guest is in its own parry or hit-stop pause, **replicated hazards keep moving** (mirror updates are not paused). The partner's parry still does not pause the other machine. |
| D12 | **Testing** | Online playtests are run by **PerrAdal and dchequer**. A phase is done when its section 11 gates pass in their playtest; locally it must also build, pass `CoopHead.Tests` and pass the Twin Test. |
| D13 | **Guest mirrors of host hazards** (Phase 5 spike) | **Live scripts.** A mirror is the real prefab: it animates, plays its sounds, deals damage and can be parried as in the base game. The guest only corrects its position from `EntityStateBatch` and blocks the mirror's own self-destruction (distance, lifetime, off-screen) and child spawns; it disappears only when the host says so, or through D7/D8. |
| D14 | **`BossTargetSelected` under puppet mode** | **Diagnostic only once 5c lands.** 5b replaces the single pending-target slot with the fenced `BossTargetQueue`, which still aims the guest's boss like the host's (today's behaviour, now without lost targets). After 5c the guest's boss body follows the host anyway, so the queue only feeds the F10 "Boss targets" row and can be removed later. |
| D15 | **Phase 5 delivery** | **5b and 5c are separate PRs.** 5b (entity ids and diagnostics, no gameplay change) is playtested and merged before 5c (replication). |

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
| **Session & Version** | Host (lobby), Both (version match) | Handshake & version gate | Ch 0 (`Handshake`, `HandshakeAck`, `Disconnect`) | Mismatched mod versions or `CoopProtocol.Version` never enter gameplay. A guest is only accepted while the host is on `scene_title` / `scene_slot_select` (D10). |
| **Save File & Progression** | Host (`PlayerData` active slot) | Isolated mirror (`coophead_mirror_<hostSteamId>.sav`) | Ch 0 (`SaveSnapshotChunk/Complete`, `CoinCollected`, `WorldTriggerRequest`) | Guest never overwrites solo `.sav` slots; `SaveSnapshotComplete` never loads a scene (no join-in-progress, D10). |
| **Shop Wallets & Unlocks** | Owner per player slot (vanilla co-op rules) | Mirror partner's inventory & shop UI | Ch 0 (`ShopSelection`, `ShopPurchase`) | Only the buyer pays coins and unlocks the item; cursor/cant-afford/exit mirror cleanly. |
| **Loadouts** | Owner per `PlayerId` (`P1` = Host, `P2` = Guest) | Mirror partner loadout & card visual | Ch 0 (`LoadoutChanged`) | Each player equips independently. |
| **Scene Flow & `Level.Mode`** | Host | Request transitions (in-game only); obey `SceneTransitionExecute` | Ch 0 (`SceneTransitionRequest`, `SceneTransitionExecute`, `SceneReady`, `SceneGo`) | Only Host starts from Title/Slot Select; every scene transition increments `transitionId`. |
| **Local Player Simulation** | Owner (`LocalPlayerId`) | Remote proxy driven by snapshots + actions | Ch 1 (`PlayerSnapshot`, `GhostPosition`) + Ch 0 (`PlayerAction`, `PlayerHealth`, `ParryHit`, `PlayerRevived`) | Owner simulates movement, hits taken (`PlayerDamageReceiver`), death, and steal-revive; partner simulates parry-revive on live ghost. The guest's hits come only from what collides on its own screen (D7). |
| **Boss / Enemy Simulation & Hazards** | Host (`Level.Current`, AI, spawners, boss projectiles) | Puppet mode (D4): guest scripts run for visuals/SFX but can't spawn gameplay entities; render replicated host entities; collide locally against synced hazards (D7); forward hits and parries by `netId` | Ch 0 (`EntitySpawnDestroy`, `DealDamageToTarget`, `AuthoritativeReceiverHit`, `GuestHazardHit`, `ObjectParried`, `BossPhaseSync`, `BossHealthSync`, `LevelOutcome`) + Ch 1 (`EntityStateBatch`) | Both screens show the same boss state, attacks and projectiles; Guest never triggers `zHack_OnWin()` / `_OnLose()`. |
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
1. **Single `transitionId` (`uint`):** Incremented by Host on every `SceneTransitionExecute`. Sessions always start in `FrontendMenu`: the host rejects a handshake while it is in a map or level (D10), so there is no join-in-progress path.
2. **One Barrier (`BarrierWaiting`):**
   - `SceneLoader.Out()` is **not** gated by a separate barrier (normal Cuphead loads go directly through `loop_cr` → `out_cr()`).
   - Upon `Level.Start()`, `Time.timeScale` is held at `0f` and `SceneReady(transitionId)` is sent reliably.
   - Host broadcasts `SceneGo(transitionId)` once both peers report `SceneReady(transitionId)`, and both sides apply `UnityEngine.Random.InitState(levelSeed)` cleanly on `SceneGo`.
   - If a newer `SceneTransitionExecute(transitionId + 1)` arrives while in `Transitioning` or `BarrierWaiting`, the previous state is cancelled immediately and the latest `transitionId` wins (no `_pendingExecute` race).
3. **Deduplicated Save Sync:**
   - Coalesce `PlayerData.Save()` broadcasts (one snapshot per frame / dirty-checked) and fully decouple save mirroring from scene loading: `SaveSnapshotComplete` only updates the guest's mirror and never loads a scene (D10).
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
- **Guest (puppet mode, D4):**
  - Boss and enemy scripts **keep running** for their visuals, SFX and VFX (D9), but every attempt to create a **gameplay entity** (non-player `AbstractProjectile`, minion or hazard) is blocked on the guest. Boss/enemy transforms and `Animator` state are **overwritten from the host** every `EntityStateBatch`. HP, phase and outcome come only from `BossPhaseSync`, `AuthoritativeReceiverHit`, `BossHealthSync` and `LevelOutcome`.
  - Instantiates or activates mirrored visual + `Collider2D` / `DamageReceiver` hazard proxies from `EntitySpawnDestroy`, and drives their transforms, facing, colliders and `Animator` states from `EntityStateBatch`.
  - **Hazard motion (D6):** hazards are **extrapolated** from the host's last position and velocity and corrected toward the host's state on each batch; boss and enemy bodies are interpolated. The host stays authoritative over each hazard's existence, trajectory and destruction.
  - **Hits on the guest (D7):** the guest's `PlayerDamageReceiver` collides locally against the replicated hazards and takes damage **instantly**, then sends `GuestHazardHit(netId)`. The host destroys or ends that hazard so it disappears on both screens. A host-side overlap with the guest's proxy never damages the guest.
  - **Guest parries (D8):** a guest parry on a replicated pink hazard succeeds locally at once (spin, spark, hit-stop, super meter) and is reported with `ObjectParried(netId)`. The host parries or removes its real entity; if that entity is already gone, the report is ignored and the guest's parry stands.
  - **Guest shots:** the guest's weapon shots collide locally against host-synced `DamageReceiver`s and forward `DealDamageToTarget(netId, ...)`.
- **Fenced `BossTargetSelected` Queue:** Any remaining shared target hooks (`PlayerManager.GetRandom()`) tag events with `(transitionId, stateIndex, targetSeq)`, flush on phase/transition changes, and log underflows/skips cleanly.

### 5.3 Time, Frame Pacing & Parry Hit-Stop
- Keep V-Sync off + `Application.targetFrameRate = 60` while `Session.IsActive` (restored on disconnect).
- **No random-latency remote parry freeze:** Under Option A, only Host simulates Boss AI/timers, so a local parry's `PauseManager.Pause()` hit-stop on Guest no longer desynchronizes boss state. We keep partner parry hit-stop disabled on the non-parrying machine (avoiding the 1-ping-late screen freeze UX regression noted in PR #13 / PR #26), while keeping spin, spark, SFX, and safe animator cleanup.
- **Guest-local pauses don't stop replicated hazards (D11):** while the guest is in its own parry hit-stop or `PauseManager` pause, mirror updates keep applying `EntityStateBatch` and extrapolating, so hazards keep moving in step with the host instead of jumping when the pause ends.

### 5.4 Pre-Implementation Spike Required Before Phase 5 Coding
Before implementing `EntitySpawnDestroy` / `EntityStateBatch`, inspect `Assembly-CSharp.dll` base types (`Level`, `AbstractLevelProperties`, `AbstractLevelEntity`, `AbstractProjectile`, `BasicProjectile`, `DamageReceiver`, pooling helpers) to verify:
1. How Cuphead instantiates vs. pools boss projectiles (`Create(...)` / `ObjectPool`) and attaches custom behavior subclasses.
2. Whether suppressing boss coroutines on Guest is cleanest at `Level` / `AbstractLevelComponent` / `Coroutine` entry points or by spawning lightweight visual+collider mirror prefabs indexed by prefab/asset path or pool ID.
3. Reference validation targets (D5): the World 1 bosses `VeggiesLevel`, `SlimeLevel`, `FlowerLevel`, `FrogsLevel` and the plane boss `FlyingBlimpLevel`, plus the World 1 Run & Gun `PlatformingLevel`s. Hooks must stay on generic base types so the rest of the game follows without per-boss code.
4. ~~The single choke point found so far:~~ (superseded by the spike results below) non-player projectiles are created through `AbstractProjectile.Create()` → `Object.Instantiate(prefab)` (subclass `Create(...)` overloads funnel into it), and only four classes use `ObjectPool`. Blocking spawns on the guest and tagging them with `netId` on the host can hook there.

**Spike results (2026-11-29, decompiled game):**
1. **There is no single creation choke point.** World 1 gameplay entities are created three ways: `AbstractProjectile.Create(...)` (most bullets), plain `Object.Instantiate(prefab)` (e.g. Cagney's seeds and cloud bomb, Goopy's tombstone slimes, Hilda's UFOs and tornados) and `AbstractMonoBehaviour.InstantiatePrefab<T>()` (the five Veggies bosses, the beet babies). 13 World 1 hazard types are plain `AbstractCollidableObject`s, neither projectiles nor `AbstractLevelEntity`. **Hook: the base Awake** (`AbstractPausableComponent.Awake`, which every collidable reaches through `base.Awake()`; `AbstractMonoBehaviour.Awake` is too small to patch reliably under Mono). Objects are classified in the same frame's `LateUpdate`, once the creator has set `PlayerId`, tag and parent.
2. **The guest can't refuse a spawn.** Boss coroutines keep what they create (`bulletSpawns.Add(...Create())`) and use it later; returning null or destroying it throws and kills the coroutine, and with it the guest's SFX/VFX (D9). In 5c the guest's own spawns are created but made **inert** (no renderer, collider, damage or parry) while their scripts run.
3. **Identity.** Objects already in the scene at `Level.Start` get a **Scene** id from their hierarchy path with sibling indexes (`Root[0]/Child[3]:Type`), the same on both PCs. Boss bodies (subclasses of `LevelProperties.<Boss>.Entity`) get a **Boss** id from type + ordinal, because some are created by the level script mid-fight (Veggies). Everything else created after `Level.Start` is **Spawned**: numbered by the host and sent in `EntitySpawnDestroy`; the guest finds the prefab by `Type/PrefabName` among loaded prefabs. Effects (`Effect`), players, player bullets/supers and weapons are excluded.
4. **Projectiles** move themselves in `FixedUpdate` (`BasicProjectile.Move`: direction × speed + gravity), self-destroy by distance, lifetime or leaving the screen, and pick a random visual variant in `Awake`. **Parry and damage are generic** (`AbstractParryEffect` → `OnParry`; `DamageDealer` → `PlayerDamageReceiver.TakeDamage`), so a mirror with its own collider and `DamageDealer` gives D7 and D8 almost for free.
5. **Run & Gun** enemies are created by `PlatformingLevelEnemySpawner`s from camera bounds; the same Awake hook covers them.
6. **Packet size:** one `EntityStateBatch` for ~60 hazards (~26 bytes each) exceeds the ~1200-byte unreliable Steam packet, so batches are split.

**Phase 5c implementation (v7):**
- **Host** announces every Spawned entity (`EntitySpawnDestroy`) and streams Spawned entities plus the boss/enemy bodies (Scene and Boss ids that are `AbstractLevelEntity`) at 20 Hz (`EntityStateBatch`). Projectiles also carry their animator state (v8): a bare prefab can start in a state only its creator leaves.
- **Guest puppets:** the guest's own spawns keep their scripts but lose renderers and colliders (re-disabled every frame). A host spawn becomes a **mirror** instantiated from the prefab found by `Type/PrefabName`, registered under the host's id, with distance/lifetime self-destruction off (D13). Spawns announced before the guest's `Level.Start` wait for it.
- **Motion (D6, D11):** mirrors are extrapolated (up to 0.25 s) and bodies lightly (0.1 s), then smoothed toward that point with unscaled time, so they keep moving during the guest's hit-stop. Body animators are only forced on a different state or more than 0.15 s of drift.
- **Contact rules (D7):** a Spawned entity ignores collisions with the partner's proxy on both PCs (no ghost hits, no mirror ending early). The guest reports `GuestHazardHit` when a mirror's collision lowered its health; the host replays `OnCollisionPlayer` against the proxy.
- **Hits and parries by id:** `DealDamageToTarget`, `AuthoritativeReceiverHit` and `ParryHit` carry the entity `netId`; key/position matching is only the fallback.
- **Mirror deaths (v9):** every `Die()` along a mirrored projectile's type chain is skipped for mirrors (patched on first use); the host's dead flag turns the mirror's colliders off while its death animation plays, and `Destroy` removes it.
- **Whole-game audit:** `docs/SYNC_AUDIT.md` lists, level by level, what this layer doesn't cover (forces on players, camera, pooled objects, attack timing) and the order to fix it.
- **Known limits:** objects reused through `ObjectPool` (4 classes) don't re-run `Awake` and aren't replicated; an object spawned after our `LateUpdate` can show for one frame on the guest before it's made inert.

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

Existing `v4` packet IDs (`1–5`, `10–15`, `20–28`, `30–35`, `40–46`, `60`) are **preserved** so logs remain directly comparable across versions. All gameplay/scene packets (`20–49`) are fenced by `uint transitionId`.

| ID | Packet | Ch | Direction | Purpose & Changes from v4 |
|---|---|---|---|---|
| **Session (`1–9`)** | | | | |
| `1` | `Handshake` | Ch 0 | Both | `protocolVersion (5)`, `isHost`, `name`, `modVersion` |
| `2` | `HandshakeAck` | Ch 0 | Both | Accepted/rejected + reason (`version`, `role`, **`host-in-game`** when the host is past the title/slot select, D10) + `partnerModVersion` |
| `3` | `Ping` | Ch 1 | Both | `sendRealtime` (moved to Ch 1 / kept compatible) |
| `4` | `Pong` | Ch 1 | Both | Echo `sendRealtime` |
| `5` | `Disconnect` | Ch 0 | Both | Clean disconnect reason |
| **Save & Shop (`10–19`)** | | | | |
| `10` | `SaveSnapshotChunk` | Ch 0 | H → G | Chunked `PlayerData` JSON + `Dialoguer` state |
| `11` | `SaveSnapshotComplete` | Ch 0 | H → G | Slot, `player1IsMugman`, `inGame`. Updates the guest mirror only and never loads a scene (D10) |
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
| `35` | `ParryHit` | Ch 0 | Both | `transitionId`, `actorId`, `hitEnemy`, spark/target coords, **v7:** `targetNetId` of the parried projectile (the host's entity or the guest's mirror of it; 0 = match by name/position). Carries the guest's optimistic parry of a mirror (D8) |
| `36` | `EquipCardInput` | Ch 0 | Both | **New:** `transitionId`, `playerId`, `EquipCardOp (ButtonMask | Ready)`, `arg` (replaces `201/202`) |
| `37` | `ScoreContribution` | Ch 0 | Both | **v9:** `transitionId`, the sender's own running totals of parries, hits taken and super-meter use for this level. Each PC reverts what the partner's replayed actions add to `Level.ScoringData` and adds the partner's totals instead, so both results screens grade the same fight |
| `38` | `BossPattern` | Ch 0 | H → G | **v10:** `transitionId`, `stateIndex`, `seq`, `patternIndex`, the attack, and the phase's pattern list. The guest's `AbstractLevelState.NextPattern` returns the host's attack (fenced queue). If the guest asks first, it aligns to the host's list and steps once, and the host's copy of that step is dropped by sequence (`docs/SYNC_AUDIT.md`) |
| **Level & Boss Authority (`40–49`)** | | | | |
| `40` | `DealDamageToTarget` | Ch 0 | G → H | `transitionId`, `netId`, fallback key/pos, damage payload |
| `41` | `AuthoritativeReceiverHit` | Ch 0 | H → G | `transitionId`, `netId`, fallback key/pos, damage payload + boss HP/state |
| `42` | `BossHealthSync` | Ch 0 | H → G | `transitionId`, `stateIndex`, `currentHealth` |
| `43` | `BossPhaseSync` | Ch 0 | H → G | `transitionId`, `rngSeed`, `stateIndex`, `currentHealth` |
| `44` | `BossTargetSelected` | Ch 0 | H → G | `transitionId`, `stateIndex`, `targetSeq`, `PlayerId` |
| `45` | `ObjectParried` | Ch 0 | Both | `transitionId`, `netId` / entity key/pos, `parrierId`. Also carries the guest's optimistic parry of a host hazard (D8) |
| `46` | `LevelOutcome` | Ch 0 | H → G | `transitionId`, `won` |
| `47` | `EntitySpawnDestroy` | Ch 0 | H → G | **v7:** `transitionId`, op (`Spawn`/`Destroy`), `netId`; Spawn adds prefab key `Type/PrefabName`, position, rotation Z, scale, velocity, **v8:** flags (`Parryable`), **v9:** projectile damage and collision-death masks (what `Create(...)` set on the instance) |
| `48` | `EntityStateBatch` | Ch 1 | H → G | **v7:** `transitionId`, host time, count, then per entity `netId`, flags, position, velocity, rotation Z, scale, [animator layer-0 state hash + normalized time, projectiles included since v8]; split into packets ≤ 1100 bytes, 20 Hz |
| `49` | `GuestHazardHit` | Ch 0 | G → H | **v7:** `transitionId`, `netId` of the mirror that hurt the guest locally; the host replays that contact against the guest's proxy (damage dropped), so the hazard dies/bursts as it would |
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

**Delivery (D1–D3, D12):** phases land in order, each as its own PR merged straight to `master`. Each one can ship as the next `v0.2.x` pre-release, so PerrAdal and dchequer can test it online before the next phase starts.

0. **Phase 0 — Beta release channel (prerequisite):**
   - The launcher gets an **"Include beta releases"** option, saved locally. With it on, **Launch**, **UPDATE**, the in-game update window and the release picker use the newest release including GitHub pre-releases; with it off, they stay on the stable "Latest" (`v0.1.9`).
   - `publish-update.ps1` (new and `-AttachToRelease`) and `scripts/macos/attach-release.sh` publish `v0.2.x` as **pre-releases**. Drafts from the Draft Release workflow are published with "Set as a pre-release".
   - The tag format stays `vX.Y.Z`. Only the GitHub pre-release flag marks a beta.
1. **Phase 1 — Protocol & Core Fencing (`CoopHead.Core`):**
   - Bump `CoopProtocol.Version = 5`; update `PacketType` enum (preserving v4 IDs) and `PlayerSnapshotData` (`transitionId`, `lastActionSeq`); add `BossTargetQueue` and `SyncScope` unit tests in `CoopHead.Tests`.
2. **Phase 2 — `SyncScope`, `SceneCoordinator` & Save Trigger Cleanup:**
   - Replace dual barriers in [`SceneSyncManager.cs`](../src/CoopHead.Plugin/Sync/SceneSyncManager.cs) with the single `transitionId`-fenced state machine (`SceneLoadedReady` / `LevelStartSync` barrier release + `SceneGo` re-seed) and single `ResetCoopState()`.
   - Coalesce `Save_Postfix` snapshots in [`SavePatches.cs`](../src/CoopHead.Plugin/Patches/SavePatches.cs). Remove the join-in-progress scene load in [`SaveSyncManager.cs`](../src/CoopHead.Plugin/Save/SaveSyncManager.cs) (`ExecuteRemoteSceneName` with a locally rolled seed), and reject handshakes while the host is past the title/slot select with `HandshakeAck` reason `host-in-game` (D10).
3. **Phase 3 — Clean UI & Typed Intent Packets:**
   - Migrate `PlayerActionEvent` `200–203` into `ShopSelection.Exit`, `WorldTriggerRequest`, and `EquipCardInput`; move `EquipInputReplay` under `SyncScope`.
4. **Phase 4 — `RemotePlayerState` State Machine:**
   - Refactor [`PlayerSyncController.cs`](../src/CoopHead.Plugin/Sync/PlayerSyncController.cs) into explicit `RemotePlayerState` (Ch 1 locomotion vs. Ch 0 `ActiveOverride` actions), removing `0.3s` `SnapshotRepairDelay` / `_suppressRemoteAnimUntil` races.
5. **Phase 5 — Host-Authoritative Boss & Hazard Replication (Option A):**
   - **Step 5a (Decompile Spike):** Inspect Cuphead's `Level`, `AbstractLevelProperties`, `AbstractLevelEntity`, `AbstractProjectile`, and `DamageReceiver` instantiation/pooling in `Assembly-CSharp.dll` to finalize the exact `EntitySpawnDestroy` / `EntityStateBatch` wire layout and Guest AI suppression hooks.
   - **Step 5b (Core & Fenced Targets):** Implement deterministic `EntityRegistry` (`netId`), fenced `BossTargetSelected` queue, and ordinal receiver fallback diagnostics.
   - **Step 5c (Boss & Hazard Replication, puppet mode D4):**
     - Block gameplay-entity creation on the guest and stream the host's `EntitySpawnDestroy` + `EntityStateBatch`.
     - Extrapolate hazards and interpolate bodies (D6); add `GuestHazardHit` (D7) and the optimistic guest parry (D8); keep mirrors moving through guest-local pauses (D11).
     - Validate on World 1 (D5): `VeggiesLevel`, `SlimeLevel`, `FlowerLevel`, `FrogsLevel`, `FlyingBlimpLevel` and the World 1 Run & Gun levels.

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
  - **Full Boss Parity (World 1, D5: `VeggiesLevel`, `SlimeLevel`, `FlowerLevel`, `FrogsLevel`, `FlyingBlimpLevel`, World 1 Run & Gun):** `DevDebugOverlay` shows matching `Boss phase`, `Boss HP`, `Enemies` and `Projectiles` on both Host and Guest throughout multi-minute fights, with zero unmatched hits.
  - **Guest hits (D7):** the guest only takes damage from hazards that collide on its own screen, and the hazard that hit it disappears on the host's screen too. There are no ghost hits from host-side overlaps.
  - **Guest parry (D8) and guest pauses (D11):** a guest parry on a pink hazard succeeds instantly and removes it on both screens. During the guest's own hit-stop, replicated hazards keep moving and don't jump afterwards.
  - **Joining (D10):** a guest connecting while the host is on the map or in a level is rejected with a clear `host-in-game` message; joining from the host's title/slot select works.
- **Releases (D2):** `v0.2.x` builds are GitHub pre-releases. With "Include beta releases" on, the launcher installs them; with it off, it stays on `v0.1.9`.
