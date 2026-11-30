# Sync audit: what the generic layer doesn't cover

> Static audit of the decompiled game (all 46 `Level` subclasses and their ~850 level scripts, base game + DLC), done on 2026-11-29 after the Phase 5c playtests. Goal: stop discovering desyncs boss by boss. Each category below is something Phase 5 (puppet mode, `docs/SYNC_CONTRACT.md` D4) does **not** replicate by itself, with every level where it appears.

## What is already generic

| Covered by | What |
|---|---|
| `EntityTracker` / `EntityReplicator` (5c) | Every projectile, minion and hazard **created** during play, through `Create(...)`, `Object.Instantiate` or `InstantiatePrefab`. Includes their position, animator, damage and collision masks, parry flag, death and destruction. |
| Boss/enemy body batches (5c) | Position, scale and animator of every `AbstractLevelEntity` that exists in the scene or is spawned as a boss body. |
| `LevelSyncController` | Boss HP and phase (`BossHealthSync`, `BossPhaseSync`), hits by `netId`, win/lose. |
| `ScoreSync` | The results-screen score. |

## Why the remaining desyncs happen

In puppet mode, the guest's boss scripts keep running so that sounds and effects play locally (D9). The host overwrites the **bodies** and owns the **spawned objects**, but anything a script does that is **neither** of those still follows the guest's own timeline:

- **Forces on players** (wind, conveyor floors), changes to player state, camera moves.
- **Which attack comes next and when.** The guest's coroutine calls `NextPattern` at its own moment.

If the guest's script is doing a different attack, the wind blows at a different time or not at all. The frogs' phase change also didn't finish on the guest: it got stuck in the spin before the slot machine.

## The fix that covers most of it: attack pattern sync

Every boss picks its next attack the same way: `properties.CurrentState.NextPattern` (`AbstractLevelState<PATTERN, STATES>`). It's called in **one loop per boss**, for example `FrogsLevel.mainState_cr`, `FlowerLevel`, `FlyingBlimpLevel` and `SlimeLevel.nextPattern_cr`; 59 classes use it.

The pattern list and its starting index are chosen with `Random.Range` when the state is built. After that, `NextPattern` just steps through the list. So:

1. **Same list, same starting point.** The host sends its pattern state at each phase start, so a different RNG on the guest can't change it.
2. **Same attack at each step.** Each host `NextPattern` is sent with `(transitionId, stateIndex, seq, pattern)`. The guest's `NextPattern` returns the host's value from a fenced queue, the same design as `BossTargetQueue`.
3. **Same moment.** The guest's attack loop waits for the host's next pattern instead of starting early. Because the guest's boss body and animator already follow the host, the attack's animation events then fire on both PCs together.

This gives the wind (Ribby & Croaks fan, Cala Maria spray, Dr. Kahl magnet, Esther's vacuum, the Baroness castle scroll), phase transitions and attack sounds to every boss in one change, instead of one fix per boss.

## Categories and where they appear

### A. Forces on the local player (`LevelPlayerMotor.AddForce`)
Each PC applies them to its own player; the partner's motor doesn't run there. They're correct as soon as the guest's script runs the same attack at the same time, which pattern sync provides.

| Level | Script | Effect |
|---|---|---|
| Ribby & Croaks (W1) | `FrogsLevelTall` | Fan wind (`fanForce`) |
| Baroness Von Bon Bon (W2) | `BaronessLevelCastle` | Scroll force while the castle moves |
| King Dice: Domino (Hell) | `DicePalaceDominoLevelFloor` | Conveyor floor |
| Cala Maria (W3) | `FlyingMermaidLevelSeahorseSpray` | Seahorse water spray |
| Dr. Kahl (W3) | `RobotLevelRobotChest` | Magnet pull |
| Esther Winchester (DLC) | `FlyingCowboyLevelCowboy` | Vacuum |
| Funhouse Frazzle (R&G) | `FunhousePlatformingLevelMovingFloor` | Moving floor (scene object, triggered by the player: already local on each PC) |
| Rugged Ridge (R&G) | `MountainPlatformingLevelFanBlow` | Fans (scene object, triggered by the player: already local on each PC) |

### B. Gravity and player state changed by the level
| Level | Script | Effect | Status |
|---|---|---|---|
| Funhouse Frazzle (R&G) | `PlatformingLevelReverseGravitySwitch` | Parry switch flips gravity of the player who parried | Each PC flips its own player; the partner's flip comes through the `GravityReversed` snapshot flag. **Check in playtest.** |
| All levels | `LevelPit` | Falling into a pit | Local per player: OK |
| The Moonshine Mob (DLC) | `RumRunnersLevel` | Bridge knock-up (`OnTrampolineKnockUp`) | Pattern sync |
| Saltbaker (DLC) | `SaltbakerLevel*` | Post-super hop, input clear | Pattern sync + **check** |
| House / tutorials | `HouseLevelExit`, `*ParryNext` | Door and tutorial parries | Already synced (`WorldTriggerRequest`) |

### C. Camera changes by level scripts
These are deterministic triggers from player position, so they're the same on both PCs **as long as both PCs agree who is alive** (see `docs/SYNC_CONTRACT.md` and PR #38: the stuck `_isReviving` flag made one camera follow a dead player).

| Level | Script |
|---|---|
| All Run & Gun | `PlatformingLevel`, `PlatformingLevelAutoscrollObject`, `PlatformingLevelBigEnemy` (camera locks for mini-bosses) |
| Funhouse Frazzle | `FunhousePlatformingLevelWall` |
| Perilous Piers | `HarbourPlatformingLevelOctopus` |
| Rugged Ridge | `MountainPlatformingLevelCyclops`, `MountainPlatformingLevelElevatorHandler` |
| Saltbaker kitchen / Glumstone / Mortimer Freeze (DLC) | `KitchenLevel`, `OldManLevel`, `SnowCultLevel` (boss-driven camera moves: pattern sync) |

### D. Objects reused from a pool (`ObjectPool`, `Recycle`)
Pooled objects don't run `Awake` again when reused, so **5c doesn't replicate them** (known limit). The guest makes them inert the first time and never sees the reuse. They need their own hook (`ObjectPool` get/return) before these levels can work.

| Level | Pooled objects |
|---|---|
| Grim Matchstick (W2) | **Cloud platforms** (`DragonLevelCloudPlatform`, `DragonLevelPlatformManager`). Blocking: the guest has nowhere to stand. |
| Wally Warbles (W2) | Feathers (`FlyingBirdLevelBirdFeather`) |
| Dr. Kahl (W3) | Gem projectiles (`RobotLevelGemProjectile`) |
| Howling Aces (DLC) | Drop bullets (`AirplaneLevelDropBullet`) |
| King's Leap (DLC) | `ChessBOldALevelWall`, `ChessQueenLevelLightning`, Rook cannonballs and hazards |
| Glumstone (DLC) | Gnomes, goose, puppet ball, spit projectiles |
| Moonshine Mob (DLC) | Beetles, cop balls, mines |
| Saltbaker (DLC) | Leaves, sugarcubes |
| Mortimer Freeze (DLC) | Bats, eye projectiles, quad shots, shards, snowballs, split shots |

### E. Damage that doesn't come from a collision
| Level | Script | Status |
|---|---|---|
| Rumor Honeybottoms (W3) | `BeeLevelSecurityGuard.OnTakeDamage` | Enemy reacting to damage: host-authoritative already |
| King's Leap: Pawns (DLC) | `ChessPawnLevel.TakeDamage` | Boss loses HP when a pawn is parried: goes through `OnParry`, **check** |
| Saltbaker (DLC) | `SaltbakerLevelHeart`, `SaltbakerLevelPillarHandler` | Damage forwarded between boss parts: host-authoritative |

### F. Randomness used by the guest's own scripts
Almost every boss rolls its attack details (positions, sides, timings) with `Random.Range` or `MinMax.RandomFloat`. With pattern sync, the attack is the same, but its **details** come from the guest's RNG, which diverges. Spawned objects don't care, because their positions come from the host. What can still differ is non-spawned motion decided by RNG (a boss jumping left or right before the body batch corrects it). The body batch and pattern sync make this a visual offset of a few frames, not a different attack.

## Recommended order
1. **Attack pattern sync** (next PR): covers A, the boss-driven part of B and C, and most phase transitions, for every boss.
2. **Pooled objects** (D): hook `ObjectPool` get/return so pooled objects are announced like spawns. Needed before World 2's Grim Matchstick and most DLC bosses.
3. **Playtest checklist** per world using this table, so each playtest *checks* the listed effects instead of discovering them.
