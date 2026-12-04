using System;
using System.Collections.Generic;
using System.Reflection;
using CoopHead.Core.Net;
using CoopHead.Core.Sync;
using CoopHead.Plugin.Patches;
using CoopHead.Plugin.Session;
using HarmonyLib;
using UnityEngine;

namespace CoopHead.Plugin.Sync
{
    /// <summary>
    /// Thin-Guest entity replication (docs/SYNC_CONTRACT.md section 4).
    ///
    /// Host: every Spawned entity (new instantiations, mid-fight boss bodies, and ObjectPool spawns) is
    /// announced with EntitySpawnDestroy and streamed in EntityStateBatch at 20 Hz together with Scene
    /// AbstractLevelEntity states (Active, ColliderEnabled, CanHurt, Transform, Animator).
    ///
    /// Guest: mirrors keep only Animator, Renderer, Collider2D, DamageReceiver, and Thin-Guest hazard/parry
    /// hooks (AI scripts do not run). Positions follow Host using unscaled time, and CanHurt drives
    /// PlayerTwo hazard damage without relying on disabled enemy/projectile Update loops.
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

        private struct HostSample
        {
            public Vector2 Pos;
            public float Time;
        }

        private static readonly MethodInfo OnCollisionPlayerMethod =
            AccessTools.Method(typeof(AbstractCollidableObject), "OnCollisionPlayer");
        private static readonly FieldInfo EntityCanParryField =
            AccessTools.Field(typeof(AbstractLevelEntity), "_canParry");
        private static readonly Dictionary<Type, FieldInfo[]> DamageDealerFieldsCache = new Dictionary<Type, FieldInfo[]>();

        private readonly Dictionary<uint, Target> _targets = new Dictionary<uint, Target>();
        private readonly Dictionary<uint, HostSample> _hostSamples = new Dictionary<uint, HostSample>();
        private readonly Dictionary<uint, bool> _lastSentSceneActive = new Dictionary<uint, bool>();
        private readonly Dictionary<uint, Animator> _animators = new Dictionary<uint, Animator>();
        private readonly Dictionary<uint, Collider2D[]> _colliders = new Dictionary<uint, Collider2D[]>();
        private readonly Dictionary<uint, bool> _canHurt = new Dictionary<uint, bool>();
        private readonly List<EntitySpawn> _pendingSpawns = new List<EntitySpawn>();
        private readonly HashSet<GameObject> _mirrorObjects = new HashSet<GameObject>();
        private readonly Dictionary<string, AbstractCollidableObject> _prefabs = new Dictionary<string, AbstractCollidableObject>();
        private readonly HashSet<string> _prefabMissesLogged = new HashSet<string>();
        private readonly List<EntityState> _batch = new List<EntityState>();
        private readonly List<EntityState> _received = new List<EntityState>();
        private readonly Dictionary<uint, float> _hazardHitSentAt = new Dictionary<uint, float>();
        private readonly List<uint> _scratchIds = new List<uint>();

        private CoopSessionManager _session;
        private float _nextBatch;
        private bool _prefabsScanned;

        public static EntityReplicator Instance { get; private set; }
        public static bool CreatingMirror { get; private set; }
        public static AbstractCollidableObject CollidingEntity { get; set; }
        public static bool ReplayingGuestHit { get; private set; }

        public int MirrorMisses { get; private set; }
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
            _lastSentSceneActive.Clear();
            _animators.Clear();
            _colliders.Clear();
            _canHurt.Clear();
            _pendingSpawns.Clear();
            _mirrorObjects.Clear();
            _prefabs.Clear();
            _prefabMissesLogged.Clear();
            _hazardHitSentAt.Clear();
            _prefabsScanned = false;
            MirrorMisses = 0;
            GuestHazardHits = 0;
            CollidingEntity = null;
        }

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
            EntitySpawnFlags flags = IsParryable(c) ? EntitySpawnFlags.Parryable : EntitySpawnFlags.None;
            if (HasEnabledCollider(netId, c))
            {
                flags |= EntitySpawnFlags.ColliderEnabled;
            }
            if (CanDamagePlayer(netId, c))
            {
                flags |= EntitySpawnFlags.CanHurt;
            }
            EntitySpawn spawn = new EntitySpawn
            {
                NetId = netId,
                PrefabKey = prefabKey,
                PosX = t.position.x,
                PosY = t.position.y,
                RotZ = t.eulerAngles.z,
                ScaleX = t.localScale.x,
                ScaleY = t.localScale.y,
                Flags = flags
            };
            if (c is AbstractProjectile proj)
            {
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
            _colliders.Remove(netId);
            _lastSentSceneActive.Remove(netId);
            PacketWriter w = new PacketWriter(8);
            EntityWire.WriteDestroy(w, netId);
            _session.Send(PacketType.EntitySpawnDestroy, w, SendMode.Reliable);
        }

        private Collider2D[] CollidersOf(uint netId, AbstractCollidableObject c)
        {
            if (!_colliders.TryGetValue(netId, out Collider2D[] cols) || cols == null)
            {
                cols = c.GetComponentsInChildren<Collider2D>(true);
                _colliders[netId] = cols;
            }
            return cols;
        }

        private bool HasEnabledCollider(uint netId, AbstractCollidableObject c)
        {
            if (c == null || !c.gameObject.activeInHierarchy)
            {
                return false;
            }
            Collider2D[] cols = CollidersOf(netId, c);
            for (int i = 0; i < cols.Length; i++)
            {
                if (cols[i] != null && cols[i].enabled && cols[i].gameObject.activeInHierarchy)
                {
                    return true;
                }
            }
            return false;
        }

        private bool CanDamagePlayer(uint netId, AbstractCollidableObject c)
        {
            if (!HasEnabledCollider(netId, c))
            {
                return false;
            }
            if (c is AbstractProjectile p)
            {
                if (p.dead)
                {
                    return false;
                }
                if (p.DamagesType != null && !p.DamagesType.Player)
                {
                    return false;
                }
                if (GameAccess.ProjectileAllowCollisionPlayer?.Invoke(p, null) is bool allowed && allowed)
                {
                    return true;
                }
                if (GameAccess.ProjectilePlayerSafeTime?.Invoke(p, null) is float safeTime)
                {
                    return safeTime <= 0f;
                }
                return true;
            }
            if (c is AbstractLevelEntity && !(c is LevelPlatform) && !(c is AbstractSwitch))
            {
                return HasPlayerDamageDealer(c);
            }
            return false;
        }

        private static bool HasPlayerDamageDealer(AbstractCollidableObject c)
        {
            Type type = c.GetType();
            if (!DamageDealerFieldsCache.TryGetValue(type, out FieldInfo[] fields))
            {
                List<FieldInfo> list = null;
                for (Type cur = type; cur != null && cur != typeof(AbstractCollidableObject); cur = cur.BaseType)
                {
                    FieldInfo[] declared = cur.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                    for (int i = 0; i < declared.Length; i++)
                    {
                        if (declared[i].FieldType == typeof(DamageDealer))
                        {
                            (list ?? (list = new List<FieldInfo>())).Add(declared[i]);
                        }
                    }
                }
                fields = list != null ? list.ToArray() : new FieldInfo[0];
                DamageDealerFieldsCache[type] = fields;
            }
            for (int i = 0; i < fields.Length; i++)
            {
                if (fields[i].GetValue(c) is DamageDealer dd)
                {
                    if (GameAccess.DamageDealerDamageTypes?.GetValue(dd) is DamageDealer.DamageTypesManager tm)
                    {
                        if (tm.GetType(DamageReceiver.Type.Player))
                        {
                            return true;
                        }
                    }
                    else
                    {
                        return true;
                    }
                }
            }
            return false;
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
                if (c == null)
                {
                    continue;
                }
                EntityKind kind = EntityRegistry<AbstractCollidableObject>.KindOf(kv.Key);
                bool body = kind != EntityKind.Spawned;
                if (body && !(c is AbstractLevelEntity))
                {
                    continue;
                }
                bool isActive = c.gameObject.activeInHierarchy;
                bool trackActive = body || !(c is AbstractProjectile);
                if (!trackActive && !isActive)
                {
                    continue;
                }
                if (trackActive)
                {
                    bool hadPrev = _lastSentSceneActive.TryGetValue(kv.Key, out bool prevActive);
                    _lastSentSceneActive[kv.Key] = isActive;
                    if (!isActive && (!hadPrev || !prevActive))
                    {
                        continue; // still inactive; send once when it transitions to inactive
                    }
                }

                Transform t = c.transform;
                Vector2 pos = t.position;
                Vector2 vel = Vector2.zero;
                if (isActive && _hostSamples.TryGetValue(kv.Key, out HostSample prev) && now > prev.Time)
                {
                    vel = (pos - prev.Pos) / (now - prev.Time);
                }
                if (isActive)
                {
                    _hostSamples[kv.Key] = new HostSample { Pos = pos, Time = now };
                }

                EntityState s = new EntityState
                {
                    NetId = kv.Key,
                    PosX = pos.x,
                    PosY = pos.y,
                    VelX = vel.x,
                    VelY = vel.y,
                    RotZ = t.eulerAngles.z,
                    ScaleX = t.localScale.x,
                    ScaleY = t.localScale.y,
                    Active = isActive,
                    ColliderEnabled = HasEnabledCollider(kv.Key, c),
                    CanHurt = CanDamagePlayer(kv.Key, c)
                };
                Animator anim = AnimatorOf(kv.Key, c);
                if (isActive && anim != null && anim.isActiveAndEnabled && anim.layerCount > 0)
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
                return;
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
                _canHurt.Remove(s.NetId);
                _colliders.Remove(s.NetId);
                _animators.Remove(s.NetId);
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
                if ((s.Flags & EntitySpawnFlags.HasProjectileMasks) != 0)
                {
                    if (proj.DamagesType == null) proj.DamagesType = new DamageDealer.DamageTypesManager();
                    ProjectileMasks.ApplyDamage(proj.DamagesType, s.DamageMask);
                    if (proj.CollisionDeath != null) ProjectileMasks.ApplyCollisionDeath(proj.CollisionDeath, s.CollisionDeathMask);
                }
                if ((s.Flags & EntitySpawnFlags.Parryable) != 0)
                {
                    proj.SetParryable(true);
                }
            }
            else if (mirror is AbstractLevelEntity entity && (s.Flags & EntitySpawnFlags.Parryable) != 0)
            {
                EntityCanParryField?.SetValue(entity, true);
            }

            // Thin-Guest: mirrors keep Animator, Renderer, Collider2D, DamageReceiver, and contact/parry hooks;
            // AI scripts/coroutines do not run (also eliminates MirrorDeathPatches / MirrorLifetimePatches).
            GuestAiSuppression.SilenceComponentTree(mirror);

            bool canHurt = (s.Flags & EntitySpawnFlags.CanHurt) != 0;
            bool colEnabled = (s.Flags & EntitySpawnFlags.ColliderEnabled) != 0;
            _canHurt[s.NetId] = canHurt;

            _targets[s.NetId] = new Target
            {
                State = new EntityState
                {
                    NetId = s.NetId,
                    PosX = s.PosX,
                    PosY = s.PosY,
                    VelX = s.VelX,
                    VelY = s.VelY,
                    RotZ = s.RotZ,
                    ScaleX = s.ScaleX,
                    ScaleY = s.ScaleY,
                    Active = true,
                    CanHurt = canHurt,
                    ColliderEnabled = colEnabled
                },
                ReceivedAt = Time.realtimeSinceStartup,
                IsBody = !(mirror is AbstractProjectile)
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
                _prefabsScanned = true;
                AbstractCollidableObject[] all = Resources.FindObjectsOfTypeAll<AbstractCollidableObject>();
                for (int i = 0; i < all.Length; i++)
                {
                    AbstractCollidableObject c = all[i];
                    if (c != null && !c.gameObject.scene.IsValid())
                    {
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
                    _prefabs[key] = null;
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
                _canHurt[s.NetId] = !s.Dead && s.CanHurt;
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

                if ((EntityRegistry<AbstractCollidableObject>.KindOf(kv.Key) == EntityKind.Scene || !(c is AbstractProjectile))
                    && c.gameObject.activeSelf != s.Active)
                {
                    c.gameObject.SetActive(s.Active);
                    if (s.Active)
                    {
                        GuestAiSuppression.SilenceComponentTree(c);
                    }
                }
                if (!c.gameObject.activeInHierarchy)
                {
                    continue;
                }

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
                if (!(c is LevelPlatform) && !(c is AbstractSwitch))
                {
                    bool wantCol = !s.Dead && s.ColliderEnabled;
                    Collider2D[] cols = CollidersOf(kv.Key, c);
                    for (int i = 0; i < cols.Length; i++)
                    {
                        if (cols[i] != null && cols[i].enabled != wantCol)
                        {
                            cols[i].enabled = wantCol;
                        }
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
                _canHurt.Remove(_scratchIds[i]);
                _colliders.Remove(_scratchIds[i]);
                _animators.Remove(_scratchIds[i]);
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
            float hostTime = s.AnimTime > 1f ? s.AnimTime - Mathf.Floor(s.AnimTime) : s.AnimTime;
            float localTime = info.normalizedTime > 1f ? info.normalizedTime - Mathf.Floor(info.normalizedTime) : info.normalizedTime;
            float drift = Mathf.Abs(localTime - hostTime);
            drift = Mathf.Min(drift, 1f - drift) * Mathf.Max(info.length, 0.01f);
            if (info.fullPathHash != s.AnimHash || drift > 0.15f)
            {
                anim.Play(s.AnimHash, 0, hostTime);
                anim.Update(0f);
            }
        }

        /// <summary>
        /// Thin-Guest hazard contact/projectile hit on Guest: when Host reports an entity as CanHurt and it
        /// touches Guest's local player hurtbox, deal 1 damage locally and tell Host so projectiles pop.
        /// </summary>
        public bool TryHandleGuestHazardCollision(AbstractCollidableObject c, Collider2D col, CollisionPhase phase)
        {
            if (!IsGuest || phase == CollisionPhase.Exit || c == null || col == null || Registry == null)
            {
                return false;
            }
            if (!col.CompareTag("Player"))
            {
                return false;
            }
            AbstractPlayerController owner = col.GetComponentInParent<AbstractPlayerController>();
            if (owner == null || owner.id != _session.LocalPlayerId)
            {
                return false;
            }
            uint netId = EntityTracker.Instance != null ? EntityTracker.Instance.NetIdOf(c) : 0u;
            if (netId == 0 || !_canHurt.TryGetValue(netId, out bool canHurt) || !canHurt)
            {
                return false;
            }

            if (owner.CanTakeDamage && owner.damageReceiver != null && owner.damageReceiver.enabled)
            {
                int prevHp = owner.stats != null ? owner.stats.Health : 0;
                bool prevShield = owner.stats != null && owner.stats.ChaliceShieldOn;
                var info = new DamageDealer.DamageInfo(1f, DamageDealer.Direction.Neutral, c.transform.position, DamageDealer.DamageSource.Enemy);
                owner.damageReceiver.TakeDamage(info);
                bool hitApplied = owner.stats != null && (owner.stats.Health < prevHp || (prevShield && !owner.stats.ChaliceShieldOn));
                if (hitApplied)
                {
                    OnLocalPlayerHitBy(c);
                }
            }
            return true;
        }

        public void OnLocalPlayerHitBy(AbstractCollidableObject c)
        {
            uint netId = EntityTracker.Instance != null ? EntityTracker.Instance.NetIdOf(c) : 0u;
            if (!IsGuest || c == null || netId == 0)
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
            ApplyTargets();
        }
    }
}
