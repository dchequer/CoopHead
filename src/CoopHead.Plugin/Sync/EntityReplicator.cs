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

        private sealed class ChildTrack
        {
            public Transform Transform;
            public SpriteRenderer Sprite;
            public Collider2D Collider;
            public bool BaseActive;
            public bool BaseFlipX;
            public bool BaseFlipY;
            public bool BaseHidden;
            public bool BaseHasCollider;
            public bool BaseColliderEnabled;
            public float BasePosX;
            public float BasePosY;
            public float BaseRotZ;
            public float BaseScaleX;
            public float BaseScaleY;
            public bool Dirty;
        }

        private static readonly MethodInfo OnCollisionPlayerMethod =
            AccessTools.Method(typeof(AbstractCollidableObject), "OnCollisionPlayer");
        private static readonly FieldInfo EntityCanParryField =
            AccessTools.Field(typeof(AbstractLevelEntity), "_canParry");
        private static readonly Dictionary<Type, FieldInfo[]> DamageDealerFieldsCache = new Dictionary<Type, FieldInfo[]>();
        private static readonly Dictionary<Type, bool> NoOpOnCollisionPlayerCache = new Dictionary<Type, bool>();

        private readonly Dictionary<uint, Target> _targets = new Dictionary<uint, Target>();
        private readonly Dictionary<uint, HostSample> _hostSamples = new Dictionary<uint, HostSample>();
        private readonly Dictionary<uint, bool> _lastSentSceneActive = new Dictionary<uint, bool>();
        private readonly Dictionary<uint, Animator> _animators = new Dictionary<uint, Animator>();
        private readonly Dictionary<uint, SpriteRenderer> _spriteRenderers = new Dictionary<uint, SpriteRenderer>();
        private readonly Dictionary<uint, Collider2D[]> _colliders = new Dictionary<uint, Collider2D[]>();
        private readonly Dictionary<uint, int> _colliderChildCount = new Dictionary<uint, int>();
        private readonly Dictionary<uint, ChildTrack[]> _childTracks = new Dictionary<uint, ChildTrack[]>();
        private readonly Dictionary<uint, HashSet<Collider2D>> _managedChildColliders = new Dictionary<uint, HashSet<Collider2D>>();
        private readonly Dictionary<uint, bool> _canHurt = new Dictionary<uint, bool>();
        private readonly List<EntitySpawn> _pendingSpawns = new List<EntitySpawn>();
        private readonly Dictionary<string, AbstractMonoBehaviour> _prefabs = new Dictionary<string, AbstractMonoBehaviour>();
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
        public static AbstractMonoBehaviour CollidingEntity { get; set; }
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

        private static EntityRegistry<AbstractMonoBehaviour> Registry => EntityTracker.Instance?.Registry;
        private bool IsGuest => _session != null && _session.IsActive && !_session.IsHost;

        public void ResetLevel()
        {
            _targets.Clear();
            _hostSamples.Clear();
            _lastSentSceneActive.Clear();
            _animators.Clear();
            _spriteRenderers.Clear();
            _colliders.Clear();
            _colliderChildCount.Clear();
            _childTracks.Clear();
            _managedChildColliders.Clear();
            _canHurt.Clear();
            _pendingSpawns.Clear();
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

        public void HostSpawned(uint netId, AbstractMonoBehaviour c, string prefabKey)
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
            SpriteRenderer sr = SpriteRendererOf(netId, c);
            if (sr != null)
            {
                if (sr.flipX) flags |= EntitySpawnFlags.FlipX;
                if (sr.flipY) flags |= EntitySpawnFlags.FlipY;
                if (!sr.enabled) flags |= EntitySpawnFlags.SpriteHidden;
            }
            ChildTracksOf(netId, c);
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

        private static bool IsParryable(AbstractMonoBehaviour c)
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
            _spriteRenderers.Remove(netId);
            _colliders.Remove(netId);
            _colliderChildCount.Remove(netId);
            _childTracks.Remove(netId);
            _managedChildColliders.Remove(netId);
            _lastSentSceneActive.Remove(netId);
            PacketWriter w = new PacketWriter(8);
            EntityWire.WriteDestroy(w, netId);
            _session.Send(PacketType.EntitySpawnDestroy, w, SendMode.Reliable);
        }

        private SpriteRenderer SpriteRendererOf(uint netId, AbstractMonoBehaviour c)
        {
            if (!_spriteRenderers.TryGetValue(netId, out SpriteRenderer sr) || sr == null)
            {
                sr = c.GetComponent<SpriteRenderer>();
                _spriteRenderers[netId] = sr;
            }
            return sr;
        }

        private ChildTrack[] ChildTracksOf(uint netId, AbstractMonoBehaviour c)
        {
            if (_childTracks.TryGetValue(netId, out ChildTrack[] existing))
            {
                return existing;
            }
            var list = new List<ChildTrack>();
            CollectChildTracks(c.transform, c.transform, list);
            ChildTrack[] arr = list.ToArray();
            _childTracks[netId] = arr;
            HashSet<Collider2D> managed = null;
            for (int i = 0; i < arr.Length; i++)
            {
                if (arr[i].Collider != null)
                {
                    (managed ?? (managed = new HashSet<Collider2D>())).Add(arr[i].Collider);
                }
            }
            if (managed != null)
            {
                _managedChildColliders[netId] = managed;
            }
            return arr;
        }

        private static void CollectChildTracks(Transform root, Transform current, List<ChildTrack> list)
        {
            for (int i = 0; i < current.childCount && list.Count < 64; i++)
            {
                Transform ch = current.GetChild(i);
                if (ch != null && ch != root && ch.name != "Damage Shit!")
                {
                    SpriteRenderer sr = ch.GetComponent<SpriteRenderer>();
                    Collider2D col = ch.GetComponent<Collider2D>();
                    if (ch.GetComponent<Renderer>() != null || col != null)
                    {
                        Vector3 lp = ch.localPosition;
                        Vector3 ls = ch.localScale;
                        list.Add(new ChildTrack
                        {
                            Transform = ch,
                            Sprite = sr,
                            Collider = col,
                            BaseActive = ch.gameObject.activeSelf,
                            BaseFlipX = sr != null && sr.flipX,
                            BaseFlipY = sr != null && sr.flipY,
                            BaseHidden = sr != null && !sr.enabled,
                            BaseHasCollider = col != null,
                            BaseColliderEnabled = col != null && col.enabled,
                            BasePosX = lp.x,
                            BasePosY = lp.y,
                            BaseRotZ = ch.localEulerAngles.z,
                            BaseScaleX = ls.x,
                            BaseScaleY = ls.y
                        });
                    }
                    CollectChildTracks(root, ch, list);
                }
            }
        }

        private Collider2D[] CollidersOf(uint netId, AbstractMonoBehaviour c)
        {
            int childCount = c != null ? c.transform.childCount : 0;
            bool countChanged = !_colliderChildCount.TryGetValue(netId, out int knownCount) || knownCount != childCount;
            if (countChanged || !_colliders.TryGetValue(netId, out Collider2D[] cols) || cols == null || cols.Length == 0)
            {
                cols = c.GetComponentsInChildren<Collider2D>(true);
                _colliders[netId] = cols;
                _colliderChildCount[netId] = childCount;
            }
            return cols;
        }

        private bool HasEnabledCollider(uint netId, AbstractMonoBehaviour c)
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

        private bool CanDamagePlayer(uint netId, AbstractMonoBehaviour c)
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
                if (HasNoOpOnCollisionPlayer(p.GetType()) && p.GetComponentInChildren<CollisionChild>(true) == null)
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
            if (!(c is LevelPlatform) && !(c is AbstractSwitch))
            {
                return HasPlayerDamageDealer(c);
            }
            return false;
        }

        private static bool HasNoOpOnCollisionPlayer(Type type)
        {
            if (NoOpOnCollisionPlayerCache.TryGetValue(type, out bool noOp))
            {
                return noOp;
            }
            MethodInfo m = type.GetMethod("OnCollisionPlayer", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            noOp = false;
            if (m != null && m.DeclaringType != typeof(AbstractProjectile) && m.DeclaringType != typeof(BasicProjectile))
            {
                byte[] il = m.GetMethodBody()?.GetILAsByteArray();
                noOp = il != null && il.Length == 1 && il[0] == 0x2A; // ret only
            }
            NoOpOnCollisionPlayerCache[type] = noOp;
            return noOp;
        }

        private static bool HasPlayerDamageDealer(AbstractMonoBehaviour c)
        {
            Type type = c.GetType();
            if (!DamageDealerFieldsCache.TryGetValue(type, out FieldInfo[] fields))
            {
                List<FieldInfo> list = null;
                for (Type cur = type; cur != null && cur != typeof(AbstractMonoBehaviour); cur = cur.BaseType)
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

        private static void DealPlayerDamageWithDealers(AbstractMonoBehaviour c, GameObject receiverGo)
        {
            Type type = c.GetType();
            if (!DamageDealerFieldsCache.TryGetValue(type, out FieldInfo[] fields))
            {
                HasPlayerDamageDealer(c);
                DamageDealerFieldsCache.TryGetValue(type, out fields);
            }
            if (fields == null)
            {
                return;
            }
            for (int i = 0; i < fields.Length; i++)
            {
                if (fields[i].GetValue(c) is DamageDealer dd)
                {
                    dd.DealDamage(receiverGo);
                }
            }
        }

        private void SendHostBatch()
        {
            EntityRegistry<AbstractMonoBehaviour> reg = Registry;
            if (reg == null)
            {
                return;
            }
            _batch.Clear();
            float now = Time.time;
            foreach (KeyValuePair<uint, AbstractMonoBehaviour> kv in reg.Entries)
            {
                AbstractMonoBehaviour c = kv.Value;
                if (c == null)
                {
                    continue;
                }
                EntityKind kind = EntityRegistry<AbstractMonoBehaviour>.KindOf(kv.Key);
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

                SpriteRenderer sr = SpriteRendererOf(kv.Key, c);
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
                    CanHurt = CanDamagePlayer(kv.Key, c),
                    Parryable = IsParryable(c),
                    FlipX = sr != null && sr.flipX,
                    FlipY = sr != null && sr.flipY,
                    SpriteHidden = sr != null && !sr.enabled
                };
                Animator anim = AnimatorOf(kv.Key, c);
                if (isActive && anim != null && anim.isActiveAndEnabled && anim.layerCount > 0)
                {
                    AnimatorStateInfo info = anim.GetCurrentAnimatorStateInfo(0);
                    s.HasAnim = true;
                    s.AnimHash = info.fullPathHash;
                    s.AnimTime = info.normalizedTime;
                    if (anim.layerCount > 1)
                    {
                        int maxLayer = anim.layerCount > 8 ? 8 : anim.layerCount;
                        var extra = new List<EntityAnimLayer>(maxLayer - 1);
                        for (int li = 1; li < maxLayer; li++)
                        {
                            AnimatorStateInfo liInfo = anim.GetCurrentAnimatorStateInfo(li);
                            extra.Add(new EntityAnimLayer
                            {
                                Layer = (byte)li,
                                Weight = anim.GetLayerWeight(li),
                                Hash = liInfo.fullPathHash,
                                Time = liInfo.normalizedTime
                            });
                        }
                        s.ExtraAnimLayers = extra;
                    }
                }
                s.Dead = c is AbstractProjectile dying && dying.dead;
                if (isActive)
                {
                    s.Children = BuildChildStates(kv.Key, c);
                }
                _batch.Add(s);
            }
            foreach (PacketWriter w in EntityWire.WriteBatches(Time.realtimeSinceStartup, _batch))
            {
                _session.Send(PacketType.EntityStateBatch, w, SendMode.Unreliable);
            }
        }

        private List<EntityChildState> BuildChildStates(uint netId, AbstractMonoBehaviour c)
        {
            ChildTrack[] tracks = ChildTracksOf(netId, c);
            if (tracks.Length == 0)
            {
                return null;
            }
            List<EntityChildState> list = null;
            for (int i = 0; i < tracks.Length; i++)
            {
                ChildTrack ct = tracks[i];
                if (ct.Transform == null)
                {
                    continue;
                }
                bool active = ct.Transform.gameObject.activeSelf;
                bool fx = ct.Sprite != null && ct.Sprite.flipX;
                bool fy = ct.Sprite != null && ct.Sprite.flipY;
                bool hidden = ct.Sprite != null && !ct.Sprite.enabled;
                bool hasCol = ct.Collider != null;
                bool colEnabled = hasCol && ct.Collider.enabled;
                Vector3 lp = ct.Transform.localPosition;
                float lrz = ct.Transform.localEulerAngles.z;
                Vector3 ls = ct.Transform.localScale;
                if (!ct.Dirty)
                {
                    if (active == ct.BaseActive
                        && fx == ct.BaseFlipX
                        && fy == ct.BaseFlipY
                        && hidden == ct.BaseHidden
                        && colEnabled == ct.BaseColliderEnabled
                        && Mathf.Abs(lp.x - ct.BasePosX) < 0.001f
                        && Mathf.Abs(lp.y - ct.BasePosY) < 0.001f
                        && Mathf.Abs(lrz - ct.BaseRotZ) < 0.01f
                        && Mathf.Abs(ls.x - ct.BaseScaleX) < 0.001f
                        && Mathf.Abs(ls.y - ct.BaseScaleY) < 0.001f)
                    {
                        continue;
                    }
                    ct.Dirty = true;
                }
                (list ?? (list = new List<EntityChildState>())).Add(new EntityChildState
                {
                    Index = (byte)i,
                    Active = active,
                    FlipX = fx,
                    FlipY = fy,
                    SpriteHidden = hidden,
                    HasCollider = hasCol,
                    ColliderEnabled = colEnabled,
                    LocalPosX = lp.x,
                    LocalPosY = lp.y,
                    LocalRotZ = lrz,
                    LocalScaleX = ls.x,
                    LocalScaleY = ls.y
                });
            }
            return list;
        }

        private Animator AnimatorOf(uint netId, AbstractMonoBehaviour c)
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
            if (!_session.IsHost || Registry == null || !Registry.TryGet(netId, out AbstractMonoBehaviour c) || c == null)
            {
                return;
            }
            AbstractPlayerController proxy = PlayerManager.GetPlayer(_session.RemotePlayerId);
            PlayerDamageReceiver receiver = proxy != null ? proxy.GetComponentInChildren<PlayerDamageReceiver>() : null;
            if (receiver == null)
            {
                return;
            }
            GuestHazardHits++;
            try
            {
                ReplayingGuestHit = true;
                if (c is AbstractCollidableObject col && OnCollisionPlayerMethod != null)
                {
                    OnCollisionPlayerMethod.Invoke(col, new object[] { receiver.gameObject, CollisionPhase.Enter });
                }
                else
                {
                    DealPlayerDamageWithDealers(c, receiver.gameObject);
                }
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
                _colliderChildCount.Remove(s.NetId);
                _animators.Remove(s.NetId);
                _spriteRenderers.Remove(s.NetId);
                _childTracks.Remove(s.NetId);
                _managedChildColliders.Remove(s.NetId);
                if (Registry != null && Registry.TryGet(s.NetId, out AbstractMonoBehaviour c))
                {
                    Registry.Unregister(c);
                    if (c != null)
                    {
                        Destroy(c.gameObject);
                    }
                }
            }
        }

        private void CreateMirror(EntitySpawn s)
        {
            AbstractMonoBehaviour prefab = FindPrefab(s.PrefabKey);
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

            AbstractMonoBehaviour mirror = go.GetComponent(prefab.GetType()) as AbstractMonoBehaviour;
            if (mirror == null || Registry == null || !Registry.RegisterMirror(s.NetId, s.PrefabKey, mirror))
            {
                Destroy(go);
                return;
            }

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

            SpriteRenderer sr = SpriteRendererOf(s.NetId, mirror);
            if (sr != null)
            {
                sr.flipX = (s.Flags & EntitySpawnFlags.FlipX) != 0;
                sr.flipY = (s.Flags & EntitySpawnFlags.FlipY) != 0;
                sr.enabled = (s.Flags & EntitySpawnFlags.SpriteHidden) == 0;
            }
            ChildTracksOf(s.NetId, mirror);

            // AbstractFrogsLevelSlotBullet creates its "Damage Shit!" platform hurtbox inside Start(), which
            // never runs on silenced Guest mirrors; add the trigger CollisionChild here so drums/slot bullets hurt Guest.
            if (mirror is AbstractFrogsLevelSlotBullet)
            {
                GameObject dmgGo = new GameObject("Damage Shit!");
                dmgGo.transform.SetParent(mirror.transform, false);
                dmgGo.transform.localPosition = Vector3.zero;
                dmgGo.transform.localRotation = Quaternion.identity;
                dmgGo.transform.localScale = Vector3.one;
                BoxCollider2D box = dmgGo.AddComponent<BoxCollider2D>();
                box.size = new Vector2(240f, 40f);
                box.isTrigger = true;
                dmgGo.AddComponent<CollisionChild>();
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
                    ColliderEnabled = colEnabled,
                    Parryable = (s.Flags & EntitySpawnFlags.Parryable) != 0,
                    FlipX = (s.Flags & EntitySpawnFlags.FlipX) != 0,
                    FlipY = (s.Flags & EntitySpawnFlags.FlipY) != 0,
                    SpriteHidden = (s.Flags & EntitySpawnFlags.SpriteHidden) != 0
                },
                ReceivedAt = Time.realtimeSinceStartup,
                IsBody = !(mirror is AbstractProjectile)
            };
        }

        private AbstractMonoBehaviour FindPrefab(string key)
        {
            if (_prefabs.TryGetValue(key, out AbstractMonoBehaviour prefab) && prefab != null)
            {
                return prefab;
            }
            if (!_prefabsScanned || !_prefabs.ContainsKey(key))
            {
                _prefabsScanned = true;
                AbstractMonoBehaviour[] all = Resources.FindObjectsOfTypeAll<AbstractMonoBehaviour>();
                for (int i = 0; i < all.Length; i++)
                {
                    AbstractMonoBehaviour c = all[i];
                    if (c != null && !c.gameObject.scene.IsValid())
                    {
                        string k = EntityTracker.PrefabKey(c);
                        bool isRoot = c.transform.parent == null;
                        if (!_prefabs.TryGetValue(k, out AbstractMonoBehaviour known) || known == null || (isRoot && known.transform.parent != null))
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
                if (!Registry.TryGet(s.NetId, out AbstractMonoBehaviour c) || c == null)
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
                t.IsBody = EntityRegistry<AbstractMonoBehaviour>.KindOf(s.NetId) != EntityKind.Spawned || !(c is AbstractProjectile);
                _canHurt[s.NetId] = !s.Dead && s.CanHurt;
            }
        }

        private void ApplyTargets()
        {
            EntityRegistry<AbstractMonoBehaviour> reg = Registry;
            if (reg == null || _targets.Count == 0)
            {
                return;
            }
            float now = Time.realtimeSinceStartup;
            float blend = 1f - Mathf.Exp(-SmoothingRate * Time.unscaledDeltaTime);
            _scratchIds.Clear();
            foreach (KeyValuePair<uint, Target> kv in _targets)
            {
                if (!reg.TryGet(kv.Key, out AbstractMonoBehaviour c) || c == null)
                {
                    _scratchIds.Add(kv.Key);
                    continue;
                }
                Target t = kv.Value;
                EntityState s = t.State;

                if ((EntityRegistry<AbstractMonoBehaviour>.KindOf(kv.Key) == EntityKind.Scene || !(c is AbstractProjectile))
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

                SpriteRenderer sr = SpriteRendererOf(kv.Key, c);
                if (sr != null)
                {
                    if (sr.flipX != s.FlipX) sr.flipX = s.FlipX;
                    if (sr.flipY != s.FlipY) sr.flipY = s.FlipY;
                    bool wantVisible = !s.SpriteHidden;
                    if (sr.enabled != wantVisible) sr.enabled = wantVisible;
                }
                if (c is AbstractProjectile proj && proj.CanParry != s.Parryable)
                {
                    proj.SetParryable(s.Parryable);
                }
                else if (c is AbstractLevelEntity ent && ent.canParry != s.Parryable)
                {
                    EntityCanParryField?.SetValue(ent, s.Parryable);
                }

                if (!(c is LevelPlatform) && !(c is AbstractSwitch))
                {
                    bool wantCol = !s.Dead && s.ColliderEnabled;
                    _managedChildColliders.TryGetValue(kv.Key, out HashSet<Collider2D> managedCols);
                    Collider2D[] cols = CollidersOf(kv.Key, c);
                    for (int i = 0; i < cols.Length; i++)
                    {
                        Collider2D col = cols[i];
                        if (col != null && (managedCols == null || !managedCols.Contains(col)) && col.enabled != wantCol)
                        {
                            col.enabled = wantCol;
                        }
                    }
                }
                if (s.Children != null && s.Children.Count > 0)
                {
                    ApplyChildren(kv.Key, c, s.Children, s.Dead);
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
                _colliderChildCount.Remove(_scratchIds[i]);
                _animators.Remove(_scratchIds[i]);
                _spriteRenderers.Remove(_scratchIds[i]);
                _childTracks.Remove(_scratchIds[i]);
                _managedChildColliders.Remove(_scratchIds[i]);
            }
        }

        private void ApplyChildren(uint netId, AbstractMonoBehaviour c, List<EntityChildState> children, bool dead)
        {
            ChildTrack[] tracks = ChildTracksOf(netId, c);
            for (int i = 0; i < children.Count; i++)
            {
                EntityChildState cs = children[i];
                if (cs.Index >= tracks.Length)
                {
                    continue;
                }
                ChildTrack ct = tracks[cs.Index];
                if (ct.Transform == null)
                {
                    continue;
                }
                if (ct.Transform.gameObject.activeSelf != cs.Active)
                {
                    ct.Transform.gameObject.SetActive(cs.Active);
                }
                ct.Transform.localPosition = new Vector3(cs.LocalPosX, cs.LocalPosY, ct.Transform.localPosition.z);
                ct.Transform.localRotation = Quaternion.Euler(0f, 0f, cs.LocalRotZ);
                Vector3 ls = ct.Transform.localScale;
                if (ls.x != cs.LocalScaleX || ls.y != cs.LocalScaleY)
                {
                    ct.Transform.localScale = new Vector3(cs.LocalScaleX, cs.LocalScaleY, ls.z);
                }
                if (ct.Sprite != null)
                {
                    if (ct.Sprite.flipX != cs.FlipX) ct.Sprite.flipX = cs.FlipX;
                    if (ct.Sprite.flipY != cs.FlipY) ct.Sprite.flipY = cs.FlipY;
                    bool vis = !cs.SpriteHidden;
                    if (ct.Sprite.enabled != vis) ct.Sprite.enabled = vis;
                }
                if (ct.Collider != null && cs.HasCollider)
                {
                    bool wantCol = !dead && cs.ColliderEnabled;
                    if (ct.Collider.enabled != wantCol) ct.Collider.enabled = wantCol;
                }
            }
        }

        private void ApplyAnimator(uint netId, AbstractMonoBehaviour c, EntityState s)
        {
            Animator anim = AnimatorOf(netId, c);
            if (anim == null || !anim.isActiveAndEnabled || anim.layerCount == 0)
            {
                return;
            }
            bool anyChanged = SyncAnimatorLayer(anim, 0, s.AnimHash, s.AnimTime);
            if (s.ExtraAnimLayers != null)
            {
                for (int i = 0; i < s.ExtraAnimLayers.Count; i++)
                {
                    EntityAnimLayer el = s.ExtraAnimLayers[i];
                    if (el.Layer >= anim.layerCount)
                    {
                        continue;
                    }
                    if (Mathf.Abs(anim.GetLayerWeight(el.Layer) - el.Weight) > 0.01f)
                    {
                        anim.SetLayerWeight(el.Layer, el.Weight);
                    }
                    if (SyncAnimatorLayer(anim, el.Layer, el.Hash, el.Time))
                    {
                        anyChanged = true;
                    }
                }
            }
            if (anyChanged)
            {
                anim.Update(0f);
            }
        }

        private static bool SyncAnimatorLayer(Animator anim, int layer, int targetHash, float targetNormTime)
        {
            AnimatorStateInfo info = anim.GetCurrentAnimatorStateInfo(layer);
            float hostTime = targetNormTime > 1f ? targetNormTime - Mathf.Floor(targetNormTime) : targetNormTime;
            float localTime = info.normalizedTime > 1f ? info.normalizedTime - Mathf.Floor(info.normalizedTime) : info.normalizedTime;
            float drift = Mathf.Abs(localTime - hostTime);
            drift = Mathf.Min(drift, 1f - drift) * Mathf.Max(info.length, 0.01f);
            if (info.fullPathHash != targetHash || drift > 0.15f)
            {
                anim.Play(targetHash, layer, hostTime);
                return true;
            }
            return false;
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

            if (IsParryable(c) && IsActivelyParrying(owner))
            {
                return true;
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

        private static bool IsActivelyParrying(AbstractPlayerController player)
        {
            return (player is LevelPlayerController lc && lc.parryController != null && lc.parryController.State == LevelPlayerParryController.ParryState.Parrying)
                || (player is PlanePlayerController pc && pc.parryController != null && pc.parryController.State == PlanePlayerParryController.ParryState.Parrying);
        }

        public void OnLocalPlayerHitBy(AbstractMonoBehaviour c)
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
