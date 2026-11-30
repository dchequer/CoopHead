using System;
using System.Collections.Generic;
using CoopHead.Core.Net;
using CoopHead.Core.Sync;
using CoopHead.Plugin.Session;
using HarmonyLib;
using UnityEngine;

namespace CoopHead.Plugin.Sync
{
    /// <summary>
    /// Phase 5c, puppet mode (docs/SYNC_CONTRACT.md D4, D6–D9, D11, D13).
    ///
    /// Host: every Spawned entity is announced with EntitySpawnDestroy (Spawn, then Destroy) and its state is
    /// streamed in EntityStateBatch at 20 Hz together with the boss/enemy bodies (Scene and Boss ids that are
    /// AbstractLevelEntity).
    ///
    /// Guest:
    /// - Its own spawns are created by its puppet scripts as usual but made inert (no renderer, no collider),
    ///   so coroutines that keep references don't break and their SFX/VFX still play (D9).
    /// - Each host spawn becomes a mirror: the real prefab with live scripts (D13), registered under the host's
    ///   id. The mirror hurts the guest and can be parried on the guest's own screen (D7, D8); its position
    ///   follows the host (extrapolated for hazards, smoothed for bodies, D6), also during the guest's own
    ///   hit-stop (D11). It ends when the host says so, or when it dies on the guest's screen.
    /// - GuestHazardHit tells the host which hazard hit the guest; the host replays that collision against the
    ///   guest's proxy (whose damage is ignored there), so the hazard does what it would do on contact.
    /// </summary>
    public sealed class EntityReplicator : MonoBehaviour
    {
        private const float BatchInterval = 0.05f;
        private const float MaxExtrapolationSec = 0.25f;
        private const float BodyExtrapolationSec = 0.1f;
        private const float SmoothingRate = 20f;
        private const float SnapDistance = 400f;

        private sealed class Target
        {
            public EntityState State;
            public float ReceivedAt;
            public bool IsBody;
        }

        private sealed class InertEntry
        {
            public GameObject Go;
            public Collider2D[] Colliders;
            public Renderer[] Renderers;
        }

        private struct HostSample
        {
            public Vector2 Pos;
            public float Time;
        }

        private static readonly System.Reflection.MethodInfo OnCollisionPlayerMethod =
            AccessTools.Method(typeof(AbstractCollidableObject), "OnCollisionPlayer");
        private static readonly System.Reflection.FieldInfo EntityCanParryField =
            AccessTools.Field(typeof(AbstractLevelEntity), "_canParry");

        private readonly Dictionary<uint, Target> _targets = new Dictionary<uint, Target>();
        private readonly Dictionary<uint, HostSample> _hostSamples = new Dictionary<uint, HostSample>();
        private readonly Dictionary<uint, Animator> _animators = new Dictionary<uint, Animator>();
        private readonly List<EntitySpawn> _pendingSpawns = new List<EntitySpawn>();
        private readonly List<InertEntry> _inert = new List<InertEntry>();
        private readonly HashSet<GameObject> _mirrorObjects = new HashSet<GameObject>();
        private readonly Dictionary<string, AbstractCollidableObject> _prefabs = new Dictionary<string, AbstractCollidableObject>();
        private readonly HashSet<string> _prefabMissesLogged = new HashSet<string>();
        private readonly List<EntityState> _batch = new List<EntityState>();
        private readonly List<EntityState> _received = new List<EntityState>();
        private readonly Dictionary<uint, float> _hazardHitSentAt = new Dictionary<uint, float>();
        private readonly List<uint> _scratchIds = new List<uint>();
        private readonly HashSet<uint> _deadMirrors = new HashSet<uint>();

        private CoopSessionManager _session;
        private float _nextBatch;
        private bool _prefabsScanned;

        public static EntityReplicator Instance { get; private set; }

        /// <summary>True while this PC instantiates a mirror: EntityTracker must not treat it as a local spawn.</summary>
        public static bool CreatingMirror { get; private set; }

        /// <summary>Set by the checkCollision patch while a registered entity runs its collision code.</summary>
        public static AbstractCollidableObject CollidingEntity { get; set; }

        /// <summary>Host: replaying a GuestHazardHit, the only time a spawn may react to the guest's proxy.</summary>
        public static bool ReplayingGuestHit { get; private set; }

        // F10 counters (per level)
        public int MirrorMisses { get; private set; }
        public int InertLive => _inert.Count;
        public int InertTotal { get; private set; }
        public int GuestHazardHits { get; private set; }

        public void Initialize(CoopSessionManager session)
        {
            Instance = this;
            _session = session;
            _session.RegisterHandler(PacketType.EntitySpawnDestroy, OnEntitySpawnDestroy);
            _session.RegisterHandler(PacketType.EntityStateBatch, OnEntityStateBatch);
            _session.RegisterHandler(PacketType.GuestHazardHit, OnGuestHazardHit);
        }

        private static EntityRegistry<AbstractCollidableObject> Registry => EntityTracker.Instance?.Registry;

        private bool IsGuest => _session != null && _session.IsActive && !_session.IsHost;

        public bool IsMirror(AbstractCollidableObject c) => c != null && _mirrorObjects.Contains(c.gameObject);

        public void ResetLevel()
        {
            _targets.Clear();
            _hostSamples.Clear();
            _animators.Clear();
            _pendingSpawns.Clear();
            _inert.Clear();
            _mirrorObjects.Clear();
            _prefabs.Clear();
            _prefabMissesLogged.Clear();
            _hazardHitSentAt.Clear();
            _deadMirrors.Clear();
            _prefabsScanned = false;
            MirrorMisses = 0;
            InertTotal = 0;
            GuestHazardHits = 0;
            CollidingEntity = null;
        }

        /// <summary>Level.Start on this PC: spawns the host announced while this PC was still loading.</summary>
        public void OnLevelStarted()
        {
            if (!IsGuest || _pendingSpawns.Count == 0)
            {
                return;
            }
            List<EntitySpawn> pending = new List<EntitySpawn>(_pendingSpawns);
            _pendingSpawns.Clear();
            foreach (EntitySpawn s in pending)
            {
                CreateMirror(s);
            }
        }

        // ---------------- Host ----------------

        public void HostSpawned(uint netId, AbstractCollidableObject c, string prefabKey)
        {
            Transform t = c.transform;
            EntitySpawn spawn = new EntitySpawn
            {
                NetId = netId,
                PrefabKey = prefabKey,
                PosX = t.position.x,
                PosY = t.position.y,
                RotZ = t.eulerAngles.z,
                ScaleX = t.localScale.x,
                ScaleY = t.localScale.y,
                Flags = IsParryable(c) ? EntitySpawnFlags.Parryable : EntitySpawnFlags.None
            };
            if (c is AbstractProjectile proj)
            {
                // Create(...) usually sets these on the instance (e.g. DamagesType.OnlyPlayer()); the bare
                // prefab the guest instantiates doesn't have them.
                spawn.Flags |= EntitySpawnFlags.HasProjectileMasks;
                spawn.DamageMask = ProjectileMasks.Damage(proj.DamagesType);
                spawn.CollisionDeathMask = ProjectileMasks.CollisionDeath(proj.CollisionDeath);
            }
            PacketWriter w = new PacketWriter(64);
            EntityWire.WriteSpawn(w, spawn);
            _session.Send(PacketType.EntitySpawnDestroy, w, SendMode.Reliable);
            _hostSamples[netId] = new HostSample { Pos = t.position, Time = Time.time };
        }

        private static bool IsParryable(AbstractCollidableObject c)
        {
            return (c is AbstractProjectile p && p.CanParry) || (c is AbstractLevelEntity e && e.canParry);
        }

        public void HostDestroyed(uint netId)
        {
            if (_session == null || !_session.IsActive || !_session.IsHost)
            {
                return;
            }
            _hostSamples.Remove(netId);
            _animators.Remove(netId);
            PacketWriter w = new PacketWriter(8);
            EntityWire.WriteDestroy(w, netId);
            _session.Send(PacketType.EntitySpawnDestroy, w, SendMode.Reliable);
        }

        private void SendHostBatch()
        {
            EntityRegistry<AbstractCollidableObject> reg = Registry;
            if (reg == null)
            {
                return;
            }
            _batch.Clear();
            float now = Time.time;
            foreach (KeyValuePair<uint, AbstractCollidableObject> kv in reg.Entries)
            {
                AbstractCollidableObject c = kv.Value;
                if (c == null || !c.gameObject.activeInHierarchy)
                {
                    continue;
                }
                EntityKind kind = EntityRegistry<AbstractCollidableObject>.KindOf(kv.Key);
                bool body = kind != EntityKind.Spawned;
                if (body && !(c is AbstractLevelEntity))
                {
                    continue; // scene props, switches, platforms: deterministic on both PCs
                }

                Transform t = c.transform;
                Vector2 pos = t.position;
                Vector2 vel = Vector2.zero;
                if (_hostSamples.TryGetValue(kv.Key, out HostSample prev) && now > prev.Time)
                {
                    vel = (pos - prev.Pos) / (now - prev.Time);
                }
                _hostSamples[kv.Key] = new HostSample { Pos = pos, Time = now };

                EntityState s = new EntityState
                {
                    NetId = kv.Key,
                    PosX = pos.x,
                    PosY = pos.y,
                    VelX = vel.x,
                    VelY = vel.y,
                    RotZ = t.eulerAngles.z,
                    ScaleX = t.localScale.x,
                    ScaleY = t.localScale.y
                };
                // Projectiles too: a bare prefab's animator can start in an empty state that only the host's
                // creator leaves (the Veggies carrots were invisible on the guest).
                Animator anim = AnimatorOf(kv.Key, c);
                if (anim != null && anim.isActiveAndEnabled && anim.layerCount > 0)
                {
                    AnimatorStateInfo info = anim.GetCurrentAnimatorStateInfo(0);
                    s.HasAnim = true;
                    s.AnimHash = info.fullPathHash;
                    s.AnimTime = info.normalizedTime;
                }
                s.Dead = c is AbstractProjectile dying && dying.dead;
                _batch.Add(s);
            }
            foreach (PacketWriter w in EntityWire.WriteBatches(Time.realtimeSinceStartup, _batch))
            {
                _session.Send(PacketType.EntityStateBatch, w, SendMode.Unreliable);
            }
        }

        private Animator AnimatorOf(uint netId, AbstractCollidableObject c)
        {
            if (!_animators.TryGetValue(netId, out Animator anim) || anim == null)
            {
                anim = c.GetComponent<Animator>();
                _animators[netId] = anim;
            }
            return anim;
        }

        private void OnGuestHazardHit(PacketReader reader)
        {
            uint netId = reader.ReadUInt32();
            if (!_session.IsHost || Registry == null || !Registry.TryGet(netId, out AbstractCollidableObject c) || c == null)
            {
                return; // already gone on the host: nothing to end
            }
            AbstractPlayerController proxy = PlayerManager.GetPlayer(_session.RemotePlayerId);
            PlayerDamageReceiver receiver = proxy != null ? proxy.GetComponentInChildren<PlayerDamageReceiver>() : null;
            if (receiver == null || OnCollisionPlayerMethod == null)
            {
                return;
            }
            GuestHazardHits++;
            try
            {
                // The hazard reacts as if it touched the guest here (dies, bursts, keeps going...). Its damage
                // to the proxy is dropped by PlayerDamageSyncPatches: the guest already took it (D7).
                ReplayingGuestHit = true;
                OnCollisionPlayerMethod.Invoke(c, new object[] { receiver.gameObject, CollisionPhase.Enter });
            }
            catch (Exception ex)
            {
                _session.Log?.LogWarning("GuestHazardHit on " + c.name + " failed: " + (ex.InnerException ?? ex).Message);
            }
            finally
            {
                ReplayingGuestHit = false;
            }
        }

        // ---------------- Guest ----------------

        /// <summary>Guest: one of its own puppet spawns. It keeps running, but can't be seen, hit or hurt anyone.</summary>
        public void MakeInert(AbstractCollidableObject c)
        {
            InertEntry e = new InertEntry
            {
                Go = c.gameObject,
                Colliders = c.GetComponentsInChildren<Collider2D>(true),
                Renderers = c.GetComponentsInChildren<Renderer>(true)
            };
            Disable(e);
            _inert.Add(e);
            InertTotal++;
        }

        private static void Disable(InertEntry e)
        {
            for (int i = 0; i < e.Colliders.Length; i++)
            {
                if (e.Colliders[i] != null && e.Colliders[i].enabled) e.Colliders[i].enabled = false;
            }
            for (int i = 0; i < e.Renderers.Length; i++)
            {
                if (e.Renderers[i] != null && e.Renderers[i].enabled) e.Renderers[i].enabled = false;
            }
        }

        private void OnEntitySpawnDestroy(PacketReader reader)
        {
            if (!IsGuest)
            {
                return;
            }
            EntityLifecycleOp op = EntityWire.ReadLifecycle(reader, out EntitySpawn s);
            if (op == EntityLifecycleOp.Spawn)
            {
                if (EntityTracker.Instance == null || !EntityTracker.Instance.LevelStarted)
                {
                    _pendingSpawns.Add(s);
                }
                else
                {
                    CreateMirror(s);
                }
            }
            else if (op == EntityLifecycleOp.Destroy)
            {
                _pendingSpawns.RemoveAll(p => p.NetId == s.NetId);
                _targets.Remove(s.NetId);
                if (Registry != null && Registry.TryGet(s.NetId, out AbstractCollidableObject c))
                {
                    Registry.Unregister(c);
                    if (c != null)
                    {
                        _mirrorObjects.Remove(c.gameObject);
                        Destroy(c.gameObject);
                    }
                }
            }
        }

        private void CreateMirror(EntitySpawn s)
        {
            AbstractCollidableObject prefab = FindPrefab(s.PrefabKey);
            if (prefab == null)
            {
                MirrorMisses++;
                if (_prefabMissesLogged.Add(s.PrefabKey))
                {
                    _session.Log?.LogWarning("No prefab for host entity " + s.PrefabKey + " on this PC; it won't be shown here.");
                }
                return;
            }

            GameObject go;
            CreatingMirror = true;
            try
            {
                go = Instantiate(prefab.gameObject, new Vector3(s.PosX, s.PosY, prefab.transform.position.z), Quaternion.Euler(0f, 0f, s.RotZ));
            }
            finally
            {
                CreatingMirror = false;
            }
            go.transform.localScale = new Vector3(s.ScaleX, s.ScaleY, prefab.transform.localScale.z);

            AbstractCollidableObject mirror = go.GetComponent(prefab.GetType()) as AbstractCollidableObject;
            if (mirror == null || Registry == null || !Registry.RegisterMirror(s.NetId, s.PrefabKey, mirror))
            {
                Destroy(go);
                return;
            }
            _mirrorObjects.Add(go);

            if (mirror is AbstractProjectile proj)
            {
                // Only the host ends a mirror (D13). Distance and lifetime deaths are blocked by
                // MirrorLifetimePatches, Die() by MirrorDeathPatches; distance is also switched off here.
                proj.DestroyDistance = 0f;
                Patches.MirrorDeathPatches.Ensure(proj.GetType());
                if ((s.Flags & EntitySpawnFlags.HasProjectileMasks) != 0)
                {
                    // Before the mirror's Start, which builds its DamageDealer from DamagesType.
                    if (proj.DamagesType == null) proj.DamagesType = new DamageDealer.DamageTypesManager();
                    ProjectileMasks.ApplyDamage(proj.DamagesType, s.DamageMask);
                    if (proj.CollisionDeath != null) ProjectileMasks.ApplyCollisionDeath(proj.CollisionDeath, s.CollisionDeathMask);
                }
                if ((s.Flags & EntitySpawnFlags.Parryable) != 0)
                {
                    // The host's creator made it pink after Create (e.g. the potato's last clod in a volley).
                    proj.SetParryable(true);
                }
            }
            else if (mirror is AbstractLevelEntity entity && (s.Flags & EntitySpawnFlags.Parryable) != 0)
            {
                EntityCanParryField?.SetValue(entity, true);
            }

            _targets[s.NetId] = new Target
            {
                State = new EntityState { NetId = s.NetId, PosX = s.PosX, PosY = s.PosY, VelX = s.VelX, VelY = s.VelY, RotZ = s.RotZ, ScaleX = s.ScaleX, ScaleY = s.ScaleY },
                ReceivedAt = Time.realtimeSinceStartup
            };
        }

        private AbstractCollidableObject FindPrefab(string key)
        {
            if (_prefabs.TryGetValue(key, out AbstractCollidableObject prefab) && prefab != null)
            {
                return prefab;
            }
            if (!_prefabsScanned || !_prefabs.ContainsKey(key))
            {
                // Prefab assets (no scene) the level has loaded. Rescan once per unknown key: some are loaded late.
                _prefabsScanned = true;
                AbstractCollidableObject[] all = Resources.FindObjectsOfTypeAll<AbstractCollidableObject>();
                for (int i = 0; i < all.Length; i++)
                {
                    AbstractCollidableObject c = all[i];
                    if (c != null && !c.gameObject.scene.IsValid())
                    {
                        // Prefer prefab roots; a piece inside another prefab (e.g. the pink ParrySwitch of a
                        // Run & Gun enemy, spawned on its own by the host) is used only when no root matches.
                        string k = EntityTracker.PrefabKey(c);
                        bool isRoot = c.transform.parent == null;
                        if (!_prefabs.TryGetValue(k, out AbstractCollidableObject known) || known == null || (isRoot && known.transform.parent != null))
                        {
                            _prefabs[k] = c;
                        }
                    }
                }
                if (!_prefabs.ContainsKey(key))
                {
                    _prefabs[key] = null; // don't rescan for this key again this level
                }
            }
            _prefabs.TryGetValue(key, out prefab);
            return prefab;
        }

        private void OnEntityStateBatch(PacketReader reader)
        {
            if (!IsGuest || Registry == null)
            {
                return;
            }
            _received.Clear();
            EntityWire.ReadBatch(reader, _received);
            float now = Time.realtimeSinceStartup;
            for (int i = 0; i < _received.Count; i++)
            {
                EntityState s = _received[i];
                if (!Registry.TryGet(s.NetId, out AbstractCollidableObject c) || c == null)
                {
                    continue;
                }
                if (!_targets.TryGetValue(s.NetId, out Target t))
                {
                    t = new Target();
                    _targets[s.NetId] = t;
                }
                t.State = s;
                t.ReceivedAt = now;
                t.IsBody = EntityRegistry<AbstractCollidableObject>.KindOf(s.NetId) != EntityKind.Spawned || !(c is AbstractProjectile);
            }
        }

        private void ApplyTargets()
        {
            EntityRegistry<AbstractCollidableObject> reg = Registry;
            if (reg == null || _targets.Count == 0)
            {
                return;
            }
            float now = Time.realtimeSinceStartup;
            // Unscaled: mirrors keep moving through the guest's own hit-stop and pauses (D11).
            float blend = 1f - Mathf.Exp(-SmoothingRate * Time.unscaledDeltaTime);
            _scratchIds.Clear();
            foreach (KeyValuePair<uint, Target> kv in _targets)
            {
                if (!reg.TryGet(kv.Key, out AbstractCollidableObject c) || c == null)
                {
                    _scratchIds.Add(kv.Key);
                    continue;
                }
                Target t = kv.Value;
                EntityState s = t.State;
                float age = Mathf.Min(now - t.ReceivedAt, t.IsBody ? BodyExtrapolationSec : MaxExtrapolationSec);
                Vector3 current = c.transform.position;
                Vector3 goal = new Vector3(s.PosX + s.VelX * age, s.PosY + s.VelY * age, current.z);
                c.transform.position = (goal - current).sqrMagnitude > SnapDistance * SnapDistance ? goal : Vector3.Lerp(current, goal, blend);
                c.transform.rotation = Quaternion.Euler(0f, 0f, s.RotZ);
                Vector3 scale = c.transform.localScale;
                if (scale.x != s.ScaleX || scale.y != s.ScaleY)
                {
                    c.transform.localScale = new Vector3(s.ScaleX, s.ScaleY, scale.z);
                }
                if (s.Dead && _deadMirrors.Add(kv.Key))
                {
                    // The host's projectile is in its death animation: like the real one, it can't hit anymore.
                    foreach (Collider2D col in c.GetComponentsInChildren<Collider2D>())
                    {
                        col.enabled = false;
                    }
                }
                if (s.HasAnim)
                {
                    ApplyAnimator(kv.Key, c, s);
                }
            }
            for (int i = 0; i < _scratchIds.Count; i++)
            {
                _targets.Remove(_scratchIds[i]);
            }
        }

        private void ApplyAnimator(uint netId, AbstractCollidableObject c, EntityState s)
        {
            Animator anim = AnimatorOf(netId, c);
            if (anim == null || !anim.isActiveAndEnabled || anim.layerCount == 0)
            {
                return;
            }
            AnimatorStateInfo info = anim.GetCurrentAnimatorStateInfo(0);
            // Looping states count up past 1; compare and play within the current loop.
            float hostTime = s.AnimTime > 1f ? s.AnimTime - Mathf.Floor(s.AnimTime) : s.AnimTime;
            float localTime = info.normalizedTime > 1f ? info.normalizedTime - Mathf.Floor(info.normalizedTime) : info.normalizedTime;
            float drift = Mathf.Abs(localTime - hostTime);
            drift = Mathf.Min(drift, 1f - drift) * Mathf.Max(info.length, 0.01f);
            // Force only on a different state or a clear drift: replaying every batch would retrigger or skip
            // animation events (the guest's SFX/VFX, D9).
            if (info.fullPathHash != s.AnimHash || drift > 0.15f)
            {
                anim.Play(s.AnimHash, 0, hostTime);
            }
        }

        /// <summary>Guest: the local player took damage while a mirror was colliding with it.</summary>
        public void OnLocalPlayerHitBy(AbstractCollidableObject c)
        {
            if (!IsGuest || c == null || Registry == null || !IsMirror(c) || !Registry.TryGetId(c, out uint netId))
            {
                return;
            }
            float now = Time.realtimeSinceStartup;
            if (_hazardHitSentAt.TryGetValue(netId, out float last) && now - last < 0.5f)
            {
                return;
            }
            _hazardHitSentAt[netId] = now;
            GuestHazardHits++;
            PacketWriter w = new PacketWriter(8);
            w.WriteUInt32(netId);
            _session.Send(PacketType.GuestHazardHit, w, SendMode.Reliable);
        }

        private void LateUpdate()
        {
            if (_session == null || !_session.IsActive || Level.Current == null)
            {
                return;
            }
            if (_session.IsHost)
            {
                if (EntityTracker.Instance != null && EntityTracker.Instance.LevelStarted && Time.realtimeSinceStartup >= _nextBatch)
                {
                    _nextBatch = Time.realtimeSinceStartup + BatchInterval;
                    SendHostBatch();
                }
                return;
            }

            for (int i = _inert.Count - 1; i >= 0; i--)
            {
                if (_inert[i].Go == null)
                {
                    _inert.RemoveAt(i);
                }
                else
                {
                    Disable(_inert[i]); // their scripts may switch colliders/renderers back on
                }
            }
            ApplyTargets();
        }
    }
}
