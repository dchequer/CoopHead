# CoopHead v0.2.0 — Clean Hybrid Sync Contract & Rewrite Plan

> **Status:** Proposed architecture & wire contract for `v0.2.0` (`CoopProtocol.Version = 5`).
> **Baseline reference:** `v0.1.8` (`master` @ `7b938c4`) + open PR #26 (`61833b3`), evolving the original 2-channel dual-simulation design.

---

## 1. Why `v0.2.0` Is Needed

The original design established the right high-level foundation:
- Both peers run Cuphead locally with **zero local input delay** (`Host = PlayerOne`, `Guest = PlayerTwo`, local `Rewired` Player 0 mapped to `LocalPlayerId`).
- Networking sits behind `ITransport` with **2 channels**: **Ch 0 (`Reliable`)** and **Ch 1 (`Unreliable`)**.
- Both peers run **dual simulation** in levels rather than serializing all 5,642+ Unity/Cuphead types.

However, over `v0.1.0`–`v0.1.8`, per-playtest fixes bypassed clean architectural boundaries and accumulated systemic debt:
1. **Overlapping scene barriers:** `SceneSyncManager` runs both a `SceneLoadedReady` barrier on `SceneLoader.Out()` (8 s timeout) and a `LevelStartSync` `Time.timeScale = 0` barrier on `Level.Start()` (30 s timeout), alongside `_pendingExecute` and `_returnGuestToTitle` flags.
2. **Channel 0 vs. Channel 1 state races:** `PlayerActionEvent` (Ch 0, immediate) and `PlayerSnapshot` (Ch 1, 45–80 ms `SnapshotInterpolator` delay) mutate the same weapon firing and `Animator` state, compensated with `0.3s` `SnapshotRepairDelay` and `HoldRemoteAnimForParry` suppression timers, plus a `1.0s` `WatchForStuckPlayers` watchdog and manual F9 *"Unstick characters"* button.
3. **UI/menu regressions from input hijacking:** `AnyPlayerInputPatches` (`SharedInputMode.HostOnly`), `SlotSelectScreenPatches.Update_Prefix`, and `EquipInputReplay` (intercepting `Rewired.Player.GetButtonDown(int)` globally) caused guest menu lockouts and map popup soft-locks (`v0.1.8` PR #25, partially reverted in PR #26).
4. **Ad-hoc packet overloading:** `PlayerActionEvent` carries overloaded sub-opcodes `200` (shop exit), `201` (equip ready), `202` (equip raw button mask), and `203` (tutorial door activation).
5. **Dual-simulation RNG & boss drift:** `UnityEngine.Random` is only seeded at scene load, `CreatePlayers`, and `zHack_OnStateChanged`. Local VFX/audio noise, asymmetric parry hit-stop (`PauseManager.Pause()`), and `PlayerManager.GetRandom()` single-slot target races cause `DevDebugOverlay` divergence and force `ReadAndResolveReceiver` to guess targets via 4 fallback heuristics.
6. **12+ scattered static re-entrancy booleans:** `IsApplyingRemoteSceneCommand`, `IsApplyingRemotePauseCommand`, `AllowLocalOutExecution`, `IsApplyingRemoteMapEvent`, `IsApplyingRemoteDialogue`, `IsApplyingRemoteAction`, `IsApplyingAuthoritativeDamage`, `IsApplyingAuthoritativeOutcome`, `IsApplyingRemoteSaveMutation`, `EquipInputReplay.Replaying`, `EquipInputReplay.InLocalHandleInput`, and `LevelDoorSyncPatches._hostApplying`.

`v0.2.0` keeps **dual simulation + zero local input delay**, and replaces ad-hoc patches with an explicit **Sync Contract**.

---

## 2. Core Principles & Non-Goals

### Principles
1. **Single Owner per Domain:** Every mutable state has exactly one authoritative owner. Non-owners send *intents/requests* or render *replicated state* — never both.
2. **Epoch/Transition Fencing:** Every scene-scoped packet carries `transitionId`. Packets from stale scenes or disconnected sessions are dropped at the router, never inside gameplay handlers.
3. **Strict 2-Channel Separation:**
   - **Ch 0 (`Reliable`, ordered):** Discrete domain intents, authority decisions, lifecycle transitions, save chunks.
   - **Ch 1 (`Unreliable`, unordered / latest-wins):** Continuous telemetry (`PlayerSnapshot`, `GhostPosition`, `Ping/Pong`, `DebugStats`).
   - Ch 1 **never** overrides an active Ch 0 state machine transition (weapons, parry, death, revive).
4. **Input Isolation Without UI Lockouts:** `PlayerInput` isolates character simulation (`PlayerOne` vs `PlayerTwo`); `AnyPlayerInput` and `Rewired.Player` are **never** globally disabled or spoofed to sync menus/popups.
5. **Scoped Re-entrancy:** One `SyncScope` mechanism replaces all 12+ static booleans.

### Explicit Non-Goals (Hybrid Boundary)
- **No full lockstep input delay:** Local movement/jumps/parries never wait for partner packets.
- **No full-world host-only boss serialization:** Bosses, level geometry, and projectiles continue to simulate locally on both machines (avoiding 5,000+ type-specific patches), hardened by time/RNG alignment and strict Host outcome/HP/target authority.

### Architecture Overview (2-Channel Hybrid Contract)

```mermaid
flowchart LR
    subgraph Host["Host Machine (PlayerOne = Local, PlayerTwo = Remote)"]
        HInput["Rewired P0 -> PlayerOne"]
        HRemote["RemotePlayerState Proxy -> PlayerTwo"]
        HBoss["Authoritative Boss HP / Phases / Targets / Win-Lose / RNG"]
        HSave["Host Save Slot (.sav) + Per-Player Wallets"]
    end

    subgraph Transport["ITransport (SteamP2P / LocalUdp, transitionId-fenced)"]
        Ch0["Ch 0: Reliable (Lifecycle, Save, UI Intents, Actions, Damage, Targets, RNG)"]
        Ch1["Ch 1: Unreliable (60Hz PlayerSnapshot, GhostPos, Ping, DebugStats)"]
    end

    subgraph Guest["Guest Machine (PlayerTwo = Local, PlayerOne = Remote)"]
        GInput["Rewired P0 -> PlayerTwo"]
        GRemote["RemotePlayerState Proxy -> PlayerOne"]
        GBoss["Dual-Sim + RngCheckpoint + Host Boss HP / Phases / Outcome"]
        GSave["Mirrored Co-op Save (coophead_mirror_*.sav) + Per-Player Wallets"]
    end

    HInput -->|Ch1 Snapshots + Ch0 Player/UI Events| Transport
    Transport --> GRemote
    GInput -->|Ch1 Snapshots + Ch0 Player/UI Events| Transport
    Transport --> HRemote
    HBoss -->|Ch0 HP / Phase / Targets / RNG / Win| Transport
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
| **Save File & Progression** | Host (`PlayerData` active slot) | Isolated mirror (`coophead_mirror_<hostSteamId>.sav`) | Ch 0 (`SaveSnapshotChunk/Complete`, `CoinCollected`, `WorldTrigger`) | Guest never overwrites solo `.sav` slots; Guest progression triggers (doors, coins) execute on Host first. |
| **Shop Wallets & Unlocks** | Owner per player slot (vanilla co-op rules) | Mirror partner's inventory & shop UI | Ch 0 (`ShopAction`, `ShopPurchase`) | Only the buyer pays coins and unlocks the item; cursor/cant-afford/exit mirror cleanly. |
| **Loadouts** | Owner per `PlayerId` (`P1` = Host, `P2` = Guest) | Mirror partner loadout & card visual | Ch 0 (`LoadoutChanged`) | Each player equips independently. |
| **Scene Flow & `Level.Mode`** | Host | Request transitions (in-game only); obey `SceneTransitionExecute` | Ch 0 (`SceneTransitionRequest`, `SceneTransitionExecute`, `SceneReady`, `SceneGo`) | Only Host starts from Title/Slot Select; all scenes carry a monotonic `transitionId`. |
| **Local Player Simulation** | Owner (`LocalPlayerId`) | Remote proxy driven by snapshots + actions | Ch 1 (`PlayerSnapshot`, `GhostPosition`) + Ch 0 (`PlayerAction`, `PlayerHealth`, `ParryHit`, `PlayerRevived`) | Owner simulates physics, hits taken (`PlayerDamageReceiver`), death, and steal-revive; partner simulates parry-revive on live ghost. |
| **Boss / Enemy HP, Phase, Outcome** | Host (`Level.Current`, `AbstractLevelProperties`) | Dual-simulate visuals/AI; forward hits via `DealDamageToTarget`; apply Host HP/phase/win/lose | Ch 0 (`DealDamageToTarget`, `AuthoritativeReceiverHit`, `BossPhaseSync`, `BossHealthSync`, `LevelOutcome`) | Guest never triggers `zHack_OnWin()` / `_OnLose()` or local `DamageReceiver.TakeDamage()` on enemies without Host authority. |
| **Boss Target & RNG Checkpoints** | Host | Consume Host target queue & RNG checkpoints | Ch 0 (`BossTargetSelected`, `RngCheckpoint`) | `PlayerManager.GetRandom()` never races on a single boolean; `Random.state` re-aligns cleanly. |
| **Shared UI (Pause, Equip, Map, Dialogue, Popups, Win)** | Symmetric / Intent-based (Host resolves conflicts) | Execute shared UI intents locally | Ch 0 (`PauseChanged`, `EquipChanged`, `EquipCardOp`, `MapEntityActivated`, `MapStartUIOp`, `DialogueOp`, `SharedConfirm`) | Neither player's local `AnyPlayerInput` or menu cursor is ever blocked by a partner's popup state. |

---

## 4. Unified Scene & Session Lifecycle State Machine

Replaces the dual `SceneLoadedReady` (8 s) + `LevelStartSync` (30 s) barriers and `_pendingExecute` / `_returnGuestToTitle` flags with **one** explicit state machine owned by `SceneCoordinator` (replacing `SceneSyncManager`).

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

    InGame --> FrontendMenu : ExitToTitle or Partner Disconnect\n(Cleanup + RestoreSinglePlayerInput)
```

### Lifecycle Rules
1. **Single `transitionId` (`uint`):** Incremented by Host on every `SceneTransitionExecute`. Stored in `SessionContext.CurrentTransitionId`.
2. **One Barrier (`BarrierWaiting`):**
   - Upon entering a gameplay scene (`Level` or `Map`), `Time.timeScale` is held at `0f` (only in `Level` scenes, or until `SceneLoader` finishes transitioning) and `SceneReady(transitionId)` is sent reliably.
   - `SceneLoader.Out()` is **not** separately gated by a second barrier.
   - Host broadcasts `SceneGo(transitionId)` once both peers report `SceneReady(transitionId)`.
   - If a new `SceneTransitionExecute(transitionId + 1)` arrives while still in `Transitioning` or `BarrierWaiting`, the previous state is cancelled cleanly and the latest `transitionId` wins (no `_pendingExecute` race).
3. **Clean Teardown on Disconnect (`FrontendMenu` reset):**
   - Guaranteed single teardown path (`ResetCoopState()`): releases `Time.timeScale = 1f`, ends `Dialoguer` if active, closes `AbstractEquipUI` / `AbstractPauseGUI`, restores `QualitySettings.vSyncCount`, restores `PlayerManager` single-player slots, and returns Guest to `scene_title` if `PlayerData.inGame`.

---

## 5. Dual-Simulation Hardening: Time, RNG & Boss Contract

Keeping dual simulation means accepting that 5,642+ Cuphead types run locally on both machines — while locking down the **exact choke points** that cause divergence:

### 5.1 Time & Frame Pacing Contract
- Keep V-Sync off + `Application.targetFrameRate = 60` while `Session.IsActive` (restored on disconnect).
- **Asymmetric Parry Hit-Stop Fix:** Today, local parries call `PauseManager.Pause()` (`~0.14–0.185 s`) locally while partner parries skip `PauseManager.Pause()` (PR #26), shifting `CupheadTime` / `Level` coroutines by ~10 frames per parry.
  - **Contract rule for `v0.2.0`:** Track cumulative local-only hit-stop drift (or evaluate a lightweight `Time.timeScale` catch-up / deterministic `CupheadTime` sync tolerance) and log exact hit-stop skew in `DevDebugOverlay`, rather than letting un-tracked parry pauses silently desync boss attack timers.

### 5.2 `UnityEngine.Random` & `PlayerManager.GetRandom()` Contract
- **Seed at deterministic boundaries:** `TransitionExecute`, `Level.Awake`, `Level.CreatePlayers`, and `zHack_OnStateChanged`.
- **Periodic / Checkpoint `Random.state` Sync (`RngCheckpoint`):**
  - Serialize `UnityEngine.Random.state` (4 `int` fields: `s0, s1, s2, s3`) and `levelTime` from Host on phase changes and at a configurable checkpoint cadence (or when `BossPhaseSync` fires) so transient VFX/audio RNG calls do not permanently diverge the rest of a 3-minute fight.
  - Isolate known local-only `Random` consumers on remote puppets (e.g., remote weapon fire/spread RNG or remote parry spark visuals) inside a `RandomStateGuard` (save `Random.state` before remote visual replay, restore after) so Guest's remote puppet visuals never advance the shared gameplay RNG stream!
- **Sequence-Ordered Target Queue (`BossTargetSelected`):**
  - Replace the single `HasPendingTargetOverride` boolean in [LevelSyncController.cs](file:///C:/Users/Diego/Documents/repos/CoopHead/src/CoopHead.Plugin/Sync/LevelSyncController.cs#L526-L542) with a FIFO `Queue<PlayerId>` (bounded/fenced by `transitionId`) plus fallback to deterministic alternation/seed if empty — eliminating target override drops when multiple `GetRandom()` calls happen back-to-back.

### 5.3 `DamageReceiver` Addressing & Boss Authority
- Keep Host-authoritative `DamageReceiver.TakeDamage`, `AbstractLevelProperties` `CurrentHealth` / `stateIndex`, and `Level.zHack_OnWin` / `_OnLose`.
- **Deterministic Receiver Registry:**
  - Keep `RegisterReceiver` at `Awake`, plus assign deterministic per-prefab/hierarchy ordinal keys (`parentPath/name#ordinal`) at registration time instead of scanning `FindObjectsOfType<DamageReceiver>()` on cache misses.
  - Log unmatched hits **once per `(transitionId, key)`** and surface total dropped/unmatched hit count in `DevDebugOverlay`.
- **No HP Clamping Side-Effects:**
  - Guest never evaluates win/death thresholds locally (`CurrentHealth <= 0` win calls blocked on Guest; `ApplyAuthoritativeBossHealthAndPhase` sets `CurrentHealth` cleanly and steps `stateIndex` + `OnStateChange` in order up to Host's `stateIndex`).

---

## 6. Remote Player State Contract (Eliminating Ch 0 vs. Ch 1 Races)

Today, `PlayerSnapshot` (Ch 1) and `PlayerActionEvent` (Ch 0) overwrite each other's weapon firing and `Animator` state. In `v0.2.0`:

1. **Ownership Split Between Ch 1 and Ch 0:**
   - **Ch 1 (`PlayerSnapshot`) owns:** Position, velocity, look/aim direction (`LookX`, `LookY`, `TrueLookX`, `MoveX`, `MoveY`), movement flags (`Grounded`, `Ducking`, `Dashing`, `Shrunk`, `Locked`, `GravityReversed`), and **locomotion** animator state (`Idle`, `Run`, `Jump`, `Duck`, `MapWalk/Idle`).
   - **Ch 0 (`PlayerAction`, `ParryHit`, `PlayerHealth`, `PlayerRevived`) owns:** Discrete **edge transitions** (`SwitchWeapon`, `StartBasic`/`EndBasic`, `StartEx`/`FireEx`/`EndEx`, `StartSuper`/`EndSuper`, `StartParry`, `DashStart`, `ChaliceDoubleJump`, `Health/Death/Revive`).
2. **Explicit Remote Action State Machine (no ad-hoc timers):**
   - Replace `_suppressRemoteAnimUntil` and `SnapshotRepairDelay` with an explicit `RemotePlayerState` per `PlayerId`:
     - Tracks `ActiveWeapon`, `IsFiringBasic`, `ActiveOverride (None | Parry | ParryHit | Ex | Super | Dead)` with monotonic `actionSeq`.
     - While `ActiveOverride != None`, Ch 1 updates **transform/look only** and does **not** overwrite `Animator` or weapon firing state.
     - On `WeaponState` reconciliation, Ch 1 only repairs `WeaponId` / `IsFiringBasic` against the last acknowledged `actionSeq` (never fighting an in-flight Ch 0 transition).
3. **Safe Remote Parry Lifecycle:**
   - `StartParry` raises `LevelPlayerMotor.OnParryEvent` cleanly (preserving the spin animation fixed in PR #26).
   - `ParryHit` runs cleanup steps individually with guaranteed `finally` exit of `ActiveOverride` + `ResumeNormanAnim()`, so a single failed step can never leave the partner frozen.

---

## 7. Input & UI Isolation Contract

1. **Gameplay Input (`PlayerInput`):**
   - Active only when `Session.IsActive && PlayerData.inGame && !IsFrontendScene() && Level.AllowMultiplayer`.
   - `LocalPlayerId` → `Rewired.Player(0)`. `RemotePlayerId` → emptied `Rewired.Player(1)` (returns `0f`/`0`/`false`).
   - `CupheadInput.InputDisplayForButton` resolves glyphs against `Rewired` Player `0` for `LocalPlayerId`.
2. **`CupheadInput.AnyPlayerInput` & Menus (Never Lock Out):**
   - `SlotSelectScreen.Update` and `AnyPlayerInput` are **never** disabled on Guest.
   - On `scene_title` / `scene_slot_select`, Guest can browse freely; `SceneCoordinator` simply ignores Guest `SceneTransitionRequest` packets from menu scenes while showing the passive *"Waiting for host to pick save & start"* status pill.
3. **Domain UI Intents (Remove `EquipInputReplay` & `SharedInputMode`):**
   - **Map Popups (`MapEventNotification`) & Win Screen (`scene_win`):** Either player's confirm press emits `SharedConfirm(transitionId, kind)` on Ch 0; both screens dismiss/advance cleanly. No `HostOnly` lockouts.
   - **Equip Menu (`AbstractEquipUI` / `MapEquipUICard`):** Replace `EquipInputReplay` (global `Rewired.Player.GetButtonDown` override) and `PlayerActionEvent` `201/202` with explicit `EquipCardOp(playerId, opKind, slotOrIndex)` + `LoadoutChanged` sync.
   - **Shop (`ShopScene`):** Replace `PlayerActionEvent` `200` with `ShopAction(playerId, Exit | Select | CantPurchase, index)` + `ShopPurchase`.
   - **Tutorial / World Doors (`TutorialLevelDoor`):** Replace `PlayerActionEvent` `203` with `WorldTriggerRequest(triggerKind, entityKey)` so Guest requests Host execution and Host broadcasts the resulting save/scene delta.

---

## 8. Proposed `v0.2.0` Wire Protocol (`CoopProtocol.Version = 5`)

All gameplay packets (`0x20`–`0x4F`) carry or validate against `uint transitionId` (except session-wide packets `0x01`–`0x1F`).

| ID | Packet | Ch | Direction | Purpose & Notes |
|---|---|---|---|---|
| **Session (`0x01–0x0F`)** | | | | |
| `1` | `Handshake` | Ch 0 | Both | `protocolVersion (5)`, `isHost`, `name`, `modVersion` |
| `2` | `HandshakeAck` | Ch 0 | Both | Accepted/rejected + reason + `partnerModVersion` |
| `3` | `Ping` | Ch 1 | Both | `sendRealtime` |
| `4` | `Pong` | Ch 1 | Both | Echo `sendRealtime` |
| `5` | `Disconnect` | Ch 0 | Both | Clean disconnect reason |
| **Save & Shop (`0x10–0x1F`)** | | | | |
| `10` | `SaveSnapshotChunk` | Ch 0 | H → G | Chunked `PlayerData` JSON + `Dialoguer` state |
| `11` | `SaveSnapshotComplete` | Ch 0 | H → G | Slot, `player1IsMugman`, `inGame`, active scene/map |
| `12` | `LoadoutChanged` | Ch 0 | Both | Independent `PlayerLoadout` for `playerId` |
| `13` | `ShopPurchase` | Ch 0 | Both | Per-player wallet purchase (`buyer`, `kind`, `itemId`, `cost`) |
| `14` | `ShopAction` | Ch 0 | Both | Replaces `ShopSelection` + `200` (`Select`, `CantPurchase`, `Exit`) |
| `15` | `CoinCollected` | Ch 0 | Both | `coinId`, `collected`, `collector` |
| `16` | `WorldTriggerRequest` | Ch 0 | G → H | Replaces `203` (e.g. `TutorialLevelDoor` activation on Host) |
| **Scene & UI (`0x20–0x2F`)** | | | | |
| `20` | `SceneTransitionRequest` | Ch 0 | G → H | `fromTransitionId`, target scene/level/context, `levelMode` (ignored in menu scenes) |
| `21` | `SceneTransitionExecute` | Ch 0 | H → G | New `transitionId`, target scene/level/context, `levelMode`, initial `rngSeed` |
| `22` | `SceneReady` | Ch 0 | Both | Replaces `SceneLoadedReady` + `LevelSyncReady`: `transitionId`, `sceneName` |
| `23` | `SceneGo` | Ch 0 | H → G | Replaces `LevelSyncGo`: releases single `BarrierWaiting` for `transitionId` |
| `24` | `PauseChanged` | Ch 0 | Both | `transitionId`, `paused` |
| `25` | `EquipMenuChanged` | Ch 0 | Both | `transitionId`, `open` |
| `26` | `EquipCardOp` | Ch 0 | Both | Replaces `201/202` + `Rewired` hijack (`playerId`, `op`, `arg`) |
| `27` | `MapInteractiveActivated` | Ch 0 | Both | `transitionId`, `activatorId`, entity key/pos, initial `levelMode` |
| `28` | `MapStartUIOp` | Ch 0 | Both | `transitionId`, `Next(dir, mode)` / `Out()` |
| `29` | `DialogueOp` | Ch 0 | Both | `transitionId`, `Continue` / `Choice` / `Cursor` / `End`, `fromLine` |
| `30` | `SharedConfirm` | Ch 0 | Both | `transitionId`, `SharedConfirmKind` (win screen & map notifications) |
| **Player Sync (`0x30–0x3F`)** | | | | |
| `31` | `PlayerSnapshot` | Ch 1 | Both | `transitionId`, `seq`, `lastActionSeq`, mode, pos/vel/look/flags/anim |
| `32` | `PlayerAction` | Ch 0 | Both | `transitionId`, `actionSeq`, `playerId`, `PlayerActionKind` (gameplay only; no `200–203`) |
| `33` | `PlayerHealth` | Ch 0 | Both | `transitionId`, `playerId`, HP, super, shield, dead, deaths, pos |
| `34` | `PlayerRevived` | Ch 0 | Both | `transitionId`, `revivedId`, pos, `isSteal` |
| `35` | `GhostPosition` | Ch 1 | Both | `transitionId`, pos |
| `36` | `ParryHit` | Ch 0 | Both | `transitionId`, `actorId`, `hitEnemy`, spark/target coords |
| **Level & Boss Authority (`0x40–0x4F`)** | | | | |
| `40` | `DealDamageToTarget` | Ch 0 | G → H | `transitionId`, receiver key/pos, damage payload |
| `41` | `AuthoritativeReceiverHit` | Ch 0 | H → G | `transitionId`, receiver key/pos, damage payload + boss HP/state |
| `42` | `BossHealthSync` | Ch 0 | H → G | `transitionId`, `stateIndex`, `currentHealth` |
| `43` | `BossPhaseSync` | Ch 0 | H → G | `transitionId`, `rngSeed`, `stateIndex`, `currentHealth` |
| `44` | `RngCheckpoint` | Ch 0 | H → G | `transitionId`, `levelTime`, serialized `Random.state` (`s0..s3`) |
| `45` | `BossTargetSelected` | Ch 0 | H → G | `transitionId`, `targetSeq`, `PlayerId` |
| `46` | `ObjectParried` | Ch 0 | Both | `transitionId`, entity key/pos, `parrierId` |
| `47` | `LevelOutcome` | Ch 0 | H → G | `transitionId`, `won` |
| **Diagnostics (`0x60+`)** | | | | |
| `60` | `DebugStats` | Ch 1 | Both | F10 `DevDebugOverlay` telemetry (clock, frames, FPS, boss state, RNG hash, counts, pos error, unmatched hits) |

---

## 9. Single Re-entrancy Guard (`SyncScope`)

Replace all 12+ static booleans with a small scope utility in `CoopHead.Plugin/Sync/SyncScope.cs`:

```csharp
internal enum SyncDomain { Scene, Pause, MapUI, Dialogue, PlayerAction, AuthoritativeDamage, AuthoritativeOutcome, SaveMutation }
```

Each domain exposes `SyncScope.IsActive(SyncDomain)` and `using (SyncScope.Enter(SyncDomain.X))` with reference-counted depth (safe for nested calls and guaranteed `Dispose()` cleanup even on exceptions).

---

## 10. Migration Plan: Current Codebase → `v0.2.0`

### Immediate Triage (Before Starting `v0.2.0`)
- Decide on open PR #26 (`origin/gameplay/parry-and-popup-sync`, `61833b3`): it fixes immediate `v0.1.8` playtest pain (partner parry spin, parry unfreeze, guest popup soft-lock, guest menu unlock). Either ship it as `v0.1.9` for testers while `v0.2.0` is built on a feature branch, or fold its behavioral fixes directly into the `v0.2.0` rewrite.

### Phased `v0.2.0` Workstreams
1. **Phase 1 — Protocol & Core Fencing (`CoopHead.Core`):**
   - Bump `CoopProtocol.Version = 5`; update `PacketType` enum and `PlayerSnapshotData` (`transitionId`, `lastActionSeq`); add unit tests in `CoopHead.Tests` for packet round-trips, `transitionId` rejection, and `BossTargetQueue` ordering.
2. **Phase 2 — `SyncScope` & Unified `SceneCoordinator`:**
   - Replace dual barriers in [SceneSyncManager.cs](file:///C:/Users/Diego/Documents/repos/CoopHead/src/CoopHead.Plugin/Sync/SceneSyncManager.cs) with the single `transitionId`-fenced state machine (`SceneReady` / `SceneGo`).
   - Route `Disconnect` / `OnSessionEnded` cleanup through one deterministic `ResetCoopState()`.
3. **Phase 3 — Clean UI & Input Isolation:**
   - Remove `EquipInputReplay` / `Rewired.Player.GetButtonDown` hook in [InputPatches.cs](file:///C:/Users/Diego/Documents/repos/CoopHead/src/CoopHead.Plugin/Patches/InputPatches.cs); remove `SlotSelectScreenPatches.Update_Prefix` menu lock in [SavePatches.cs](file:///C:/Users/Diego/Documents/repos/CoopHead/src/CoopHead.Plugin/Patches/SavePatches.cs); migrate `200`–`203` out of `PlayerActionEvent` into `ShopAction`, `EquipCardOp`, and `WorldTriggerRequest`.
4. **Phase 4 — Remote Player State Machine:**
   - Refactor [PlayerSyncController.cs](file:///C:/Users/Diego/Documents/repos/CoopHead/src/CoopHead.Plugin/Sync/PlayerSyncController.cs) into explicit `RemotePlayerState` (Ch 1 locomotion vs. Ch 0 action overrides) + `RandomStateGuard` around remote visual replay.
5. **Phase 5 — Dual-Sim RNG/Time Hardening & Level Authority:**
   - Add `RngCheckpoint`, sequence-ordered `BossTargetSelected` queue, ordinal `DamageReceiver` keys, and parry hit-stop time tracking in [LevelSyncController.cs](file:///C:/Users/Diego/Documents/repos/CoopHead/src/CoopHead.Plugin/Sync/LevelSyncController.cs) and [DevDebugOverlay.cs](file:///C:/Users/Diego/Documents/repos/CoopHead/src/CoopHead.Plugin/UI/DevDebugOverlay.cs).

---

## 11. Verification & Acceptance Criteria for `v0.2.0`

- **Automated (`CoopHead.Tests`):**
  - All protocol codecs round-trip at `CoopProtocol.Version = 5`.
  - Stale `transitionId` packets are dropped cleanly without mutating active state.
  - `BossTargetQueue` preserves FIFO target ordering across bursts; `SyncScope` handles nested enter/exit safely under exceptions.
- **Twin Test & Online Playtest Gates (with `DevDebugOverlay` F10):**
  - **Menus & Popups:** Guest can browse Title/Slot Select freely; neither player can soft-lock the other on `MapEventNotification`, `SpeechBubble`, `AbstractEquipUI`, or `ShopScene`.
  - **Barrier & Transitions:** Zero `_pendingExecute` drops on rapid transitions (`World Map → Level → Retry → Win → World Map`).
  - **Parry & Revive:** Partner parry shows spin + spark without freezing animator; ghost parry/steal revives complete without triggering the `1.0s` watchdog.
  - **Boss Sync (Ground, Plane, Run & Gun):** `DevDebugOverlay` shows aligned `Boss phase`, `Boss HP`, and `Random` state checkpoints across multi-minute fights with zero unmatched hit warnings or Guest-side premature win/lose.
