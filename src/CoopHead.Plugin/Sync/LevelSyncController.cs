using CoopHead.Core.Sync;
using System;
using System.Collections.Generic;
using System.Reflection;
using CoopHead.Core.Net;
using CoopHead.Plugin.Session;
using HarmonyLib;
using UnityEngine;

namespace CoopHead.Plugin.Sync
{
    public sealed class LevelSyncController : MonoBehaviour
    {
        private sealed class BossPropsDescriptor
        {
            public FieldInfo PropertiesField;
            public FieldInfo CurrentHealthField;
            public FieldInfo StateIndexField;
            public FieldInfo OnStateChangeField;
        }

        private static readonly Dictionary<Type, BossPropsDescriptor> PropsCache = new Dictionary<Type, BossPropsDescriptor>();

        private readonly Dictionary<int, DamageReceiver> _receiversById = new Dictionary<int, DamageReceiver>();
        private readonly Dictionary<DamageReceiver, int> _idsByReceiver = new Dictionary<DamageReceiver, int>();
        private readonly Dictionary<string, List<DamageReceiver>> _receiversByKey = new Dictionary<string, List<DamageReceiver>>();
        private int _nextReceiverId = 1;
        private readonly HashSet<string> _unmatchedLogged = new HashSet<string>();
        private float _lastSentBossHealth = float.NaN;
        private int _lastSentBossState = -1;
        private float _nextBossHealthSyncTime;

        private CoopSessionManager _session;

        public static LevelSyncController Instance { get; private set; }
        /// <summary>How hits from the partner found their target on this PC (F10). Fallbacks and misses mean the two PCs disagree on what exists.</summary>
        public sealed class HitLookupStats
        {
            public int ByNetId;
            public int Exact;
            public int ByKey;
            public int Fallback;
            public int Missed;
        }

        public static readonly HitLookupStats HitLookups = new HitLookupStats();

        /// <summary>Guest: host targets in order, fenced by transition and boss phase (docs/SYNC_CONTRACT.md 5.2).</summary>
        public static readonly BossTargetQueue TargetQueue = new BossTargetQueue();

        /// <summary>Host: targets sent this level. Guest: host targets its boss actually used.</summary>
        public static int TargetsSentOrUsed { get; private set; }

        private uint _nextTargetSeq;

        public void Initialize(CoopSessionManager session)
        {
            Instance = this;
            _session = session;
            _session.RegisterHandler(PacketType.DealDamageToTarget, OnDealDamageToTarget);
            _session.RegisterHandler(PacketType.AuthoritativeReceiverHit, OnAuthoritativeReceiverHit);
            _session.RegisterHandler(PacketType.BossHealthSync, OnBossHealthSync);
            _session.RegisterHandler(PacketType.BossPhaseSync, OnBossPhaseSync);
            _session.RegisterHandler(PacketType.BossTargetSelected, OnBossTargetSelected);
            _session.RegisterHandler(PacketType.ObjectParried, OnObjectParried);
            _session.RegisterHandler(PacketType.LevelOutcome, OnLevelOutcome);
        }

        public void ResetSceneRegistry()
        {
            _receiversById.Clear();
            _idsByReceiver.Clear();
            _receiversByKey.Clear();
            _nextReceiverId = 1;
            _unmatchedLogged.Clear();
            _lastSentBossHealth = float.NaN;
            _lastSentBossState = -1;
            _nextBossHealthSyncTime = 0f;
            HitLookups.ByNetId = HitLookups.Exact = HitLookups.ByKey = HitLookups.Fallback = HitLookups.Missed = 0;
            TargetQueue.Reset(_session != null ? _session.Fence.Current : 0);
            TargetsSentOrUsed = 0;
            _nextTargetSeq = 0;
        }

        private void Update()
        {
            if (_session == null || !_session.IsActive || !_session.IsHost || Level.Current == null)
            {
                return;
            }

            if (Time.realtimeSinceStartup < _nextBossHealthSyncTime)
            {
                return;
            }

            if (TryGetBossProps(out object _, out BossPropsDescriptor _, out int stateIndex, out float currentHealth))
            {
                if (stateIndex != _lastSentBossState || Mathf.Abs(currentHealth - _lastSentBossHealth) > 0.01f)
                {
                    _lastSentBossState = stateIndex;
                    _lastSentBossHealth = currentHealth;
                    _nextBossHealthSyncTime = Time.realtimeSinceStartup + 0.15f;

                    PacketWriter w = new PacketWriter(12);
                    w.WriteInt32(stateIndex);
                    w.WriteSingle(currentHealth);
                    _session.Send(PacketType.BossHealthSync, w, SendMode.Reliable);
                }
            }
        }

        public void RegisterReceiver(DamageReceiver receiver)
        {
            if (receiver == null || receiver is PlayerDamageReceiver || _idsByReceiver.ContainsKey(receiver))
            {
                return;
            }

            int id = _nextReceiverId++;
            string key = BuildReceiverKey(receiver);
            _receiversById[id] = receiver;
            _idsByReceiver[receiver] = id;

            if (!_receiversByKey.TryGetValue(key, out List<DamageReceiver> list))
            {
                list = new List<DamageReceiver>();
                _receiversByKey[key] = list;
            }
            list.Add(receiver);
        }

        public int GetReceiverId(DamageReceiver receiver)
        {
            if (receiver != null && _idsByReceiver.TryGetValue(receiver, out int id))
            {
                return id;
            }
            return 0;
        }

        public static string BuildReceiverKey(DamageReceiver receiver)
        {
            if (receiver == null)
            {
                return string.Empty;
            }
            Transform t = receiver.transform;
            string name = t.name ?? "Receiver";
            Transform p = t.parent;
            return p != null ? p.name + "/" + name : name;
        }

        public void SendGuestDamageRequest(DamageReceiver receiver, float damage, DamageDealer.DamageSource source, DamageDealer.Direction dir, Vector2 origin, float stoneTime)
        {
            if (_session == null || !_session.IsActive || _session.IsHost || receiver == null)
            {
                return;
            }

            int id = GetReceiverId(receiver);
            string key = BuildReceiverKey(receiver);
            Vector2 pos = receiver.transform.position;

            PacketWriter w = new PacketWriter(64);
            w.WriteInt32(id);
            w.WriteUInt32(EntityTracker.Instance != null ? EntityTracker.Instance.NetIdOf(receiver) : 0u); // v7
            w.WriteString(key);
            w.WriteSingle(pos.x);
            w.WriteSingle(pos.y);
            w.WriteSingle(damage);
            w.WriteInt32((int)source);
            w.WriteInt32((int)dir);
            w.WriteSingle(origin.x);
            w.WriteSingle(origin.y);
            w.WriteSingle(stoneTime);
            _session.Send(PacketType.DealDamageToTarget, w, SendMode.Reliable);
        }

        public void BroadcastAuthoritativeReceiverHit(DamageReceiver receiver, DamageDealer.DamageInfo info)
        {
            if (_session == null || !_session.IsActive || !_session.IsHost || receiver == null || info == null)
            {
                return;
            }

            int id = GetReceiverId(receiver);
            string key = BuildReceiverKey(receiver);
            Vector2 pos = receiver.transform.position;
            bool hasBossProps = TryGetBossProps(out object _, out BossPropsDescriptor _, out int stateIndex, out float currentHealth);

            PacketWriter w = new PacketWriter(76);
            w.WriteInt32(id);
            w.WriteUInt32(EntityTracker.Instance != null ? EntityTracker.Instance.NetIdOf(receiver) : 0u); // v7
            w.WriteString(key);
            w.WriteSingle(pos.x);
            w.WriteSingle(pos.y);
            w.WriteSingle(info.damage);
            w.WriteInt32((int)info.damageSource);
            w.WriteInt32((int)info.direction);
            w.WriteSingle(info.origin.x);
            w.WriteSingle(info.origin.y);
            w.WriteSingle(info.stoneTime);
            w.WriteBool(hasBossProps);
            if (hasBossProps)
            {
                w.WriteInt32(stateIndex);
                w.WriteSingle(currentHealth);
            }
            _session.Send(PacketType.AuthoritativeReceiverHit, w, SendMode.Reliable);
        }

        public void BroadcastBossPhaseChange()
        {
            if (_session == null || !_session.IsActive || !_session.IsHost)
            {
                return;
            }
            int nextSeed = UnityEngine.Random.Range(int.MinValue, int.MaxValue);
            UnityEngine.Random.InitState(nextSeed);

            bool hasBossProps = TryGetBossProps(out object _, out BossPropsDescriptor _, out int stateIndex, out float currentHealth);
            if (hasBossProps)
            {
                _lastSentBossState = stateIndex;
                _lastSentBossHealth = currentHealth;
            }

            PacketWriter w = new PacketWriter(20);
            w.WriteInt32(nextSeed);
            w.WriteBool(hasBossProps);
            if (hasBossProps)
            {
                w.WriteInt32(stateIndex);
                w.WriteSingle(currentHealth);
            }
            _session.Send(PacketType.BossPhaseSync, w, SendMode.Reliable);
        }

        public void BroadcastTargetSelection(PlayerId targetId)
        {
            if (_session == null || !_session.IsActive || !_session.IsHost)
            {
                return;
            }
            int stateIndex = TryGetBossState(out int s, out float _) ? s : 0;
            PacketWriter w = new PacketWriter(12);
            w.WriteInt32(stateIndex);
            w.WriteUInt32(++_nextTargetSeq);
            w.WriteByte((byte)targetId);
            _session.Send(PacketType.BossTargetSelected, w, SendMode.Reliable);
            TargetsSentOrUsed++;
        }

        public void BroadcastObjectParried(string key, Vector2 pos, PlayerId parrier)
        {
            if (_session == null || !_session.IsActive || SyncScope.IsActive(SyncDomain.AuthoritativeOutcome))
            {
                return;
            }
            PacketWriter w = new PacketWriter(48);
            w.WriteString(key ?? string.Empty);
            w.WriteSingle(pos.x);
            w.WriteSingle(pos.y);
            w.WriteByte((byte)parrier);
            _session.Send(PacketType.ObjectParried, w, SendMode.Reliable);
        }

        public void BroadcastLevelOutcome(bool won)
        {
            if (_session == null || !_session.IsActive || !_session.IsHost)
            {
                return;
            }
            PacketWriter w = new PacketWriter(4);
            w.WriteBool(won);
            _session.Send(PacketType.LevelOutcome, w, SendMode.Reliable);
        }

        private void OnDealDamageToTarget(PacketReader reader)
        {
            if (!_session.IsHost)
            {
                return;
            }

            DamageReceiver receiver = ReadAndResolveReceiver(reader, out DamageDealer.DamageInfo info);
            if (receiver != null && receiver.enabled)
            {
                receiver.TakeDamage(info);
            }
        }

        private void OnAuthoritativeReceiverHit(PacketReader reader)
        {
            if (_session.IsHost)
            {
                return;
            }

            DamageReceiver receiver = ReadAndResolveReceiver(reader, out DamageDealer.DamageInfo info);
            bool hasBossProps = reader.ReadBool();
            int hostStateIndex = hasBossProps ? reader.ReadInt32() : 0;
            float hostHealth = hasBossProps ? reader.ReadSingle() : 0f;

            if (receiver != null)
            {
                // Keep Guest boss health aligned before applying hit so DealDamage triggers states in lockstep with Host.
                if (hasBossProps && TryGetBossProps(out object propsObj, out BossPropsDescriptor desc, out int guestState, out float guestHp))
                {
                    if (hostHealth > 0f && guestState <= hostStateIndex)
                    {
                        desc.CurrentHealthField?.SetValue(propsObj, hostHealth + info.damage);
                    }
                }

                SyncScope.Handle damageScope = SyncScope.Enter(SyncDomain.AuthoritativeDamage);
                try
                {
                    receiver.TakeDamage(info);
                }
                finally
                {
                    damageScope.Dispose();
                }
            }

            if (hasBossProps)
            {
                ApplyAuthoritativeBossHealthAndPhase(hostStateIndex, hostHealth);
            }
        }

        private void OnBossHealthSync(PacketReader reader)
        {
            int hostStateIndex = reader.ReadInt32();
            float hostHealth = reader.ReadSingle();
            if (_session.IsHost)
            {
                return;
            }
            ApplyAuthoritativeBossHealthAndPhase(hostStateIndex, hostHealth);
        }

        private void OnBossPhaseSync(PacketReader reader)
        {
            int nextSeed = reader.ReadInt32();
            UnityEngine.Random.InitState(nextSeed);

            bool hasBossProps = reader.ReadBool();
            int hostStateIndex = hasBossProps ? reader.ReadInt32() : 0;
            float hostHealth = hasBossProps ? reader.ReadSingle() : 0f;

            if (!_session.IsHost && hasBossProps)
            {
                ApplyAuthoritativeBossHealthAndPhase(hostStateIndex, hostHealth);
            }
        }

        /// <summary>Boss phase and HP of the current level, for the dev debug view.</summary>
        public static bool TryGetBossState(out int stateIndex, out float currentHealth)
        {
            return TryGetBossProps(out object _, out BossPropsDescriptor _, out stateIndex, out currentHealth);
        }

        private static bool TryGetBossProps(out object propsObj, out BossPropsDescriptor desc, out int stateIndex, out float currentHealth)
        {
            propsObj = null;
            desc = null;
            stateIndex = 0;
            currentHealth = 0f;

            Level lvl = Level.Current;
            if (lvl == null)
            {
                return false;
            }

            Type lvlType = lvl.GetType();
            if (!PropsCache.TryGetValue(lvlType, out desc))
            {
                // Quiet lookup: Run & Gun levels have no "properties" field and AccessTools.Field logs a warning.
                FieldInfo propsField = FindFieldInHierarchy(lvlType, "properties");
                if (propsField != null && !propsField.IsStatic)
                {
                    Type pType = propsField.FieldType;
                    FieldInfo chField = FindFieldInHierarchy(pType, "<CurrentHealth>k__BackingField");
                    FieldInfo siField = FindFieldInHierarchy(pType, "stateIndex");
                    FieldInfo scField = FindFieldInHierarchy(pType, "OnStateChange");
                    if (chField != null && siField != null)
                    {
                        desc = new BossPropsDescriptor
                        {
                            PropertiesField = propsField,
                            CurrentHealthField = chField,
                            StateIndexField = siField,
                            OnStateChangeField = scField
                        };
                    }
                }
                PropsCache[lvlType] = desc;
            }

            if (desc == null)
            {
                return false;
            }

            propsObj = desc.PropertiesField.GetValue(lvl);
            if (propsObj == null)
            {
                return false;
            }

            stateIndex = (int)desc.StateIndexField.GetValue(propsObj);
            currentHealth = (float)desc.CurrentHealthField.GetValue(propsObj);
            return true;
        }

        private static FieldInfo FindFieldInHierarchy(Type t, string name)
        {
            while (t != null)
            {
                FieldInfo fi = t.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                if (fi != null)
                {
                    return fi;
                }
                t = t.BaseType;
            }
            return null;
        }

        private static void ApplyAuthoritativeBossHealthAndPhase(int hostStateIndex, float hostHealth)
        {
            if (!TryGetBossProps(out object propsObj, out BossPropsDescriptor desc, out int guestState, out float _))
            {
                return;
            }

            // Never let Guest local health reach <= 0 and call WinInstantly; Wait for Host's LevelOutcome(true).
            float clampedHealth = Mathf.Max(0.01f, hostHealth);
            desc.CurrentHealthField.SetValue(propsObj, clampedHealth);

            if (guestState < hostStateIndex)
            {
                Action onStateChange = desc.OnStateChangeField?.GetValue(propsObj) as Action;
                for (int next = guestState + 1; next <= hostStateIndex; next++)
                {
                    desc.StateIndexField.SetValue(propsObj, next);
                    onStateChange?.Invoke();
                }
            }
            else if (guestState > hostStateIndex)
            {
                desc.StateIndexField.SetValue(propsObj, hostStateIndex);
            }
        }

        private DamageReceiver ReadAndResolveReceiver(PacketReader reader, out DamageDealer.DamageInfo info)
        {
            int id = reader.ReadInt32();
            uint netId = reader.ReadUInt32();
            string key = reader.ReadString();
            float rx = reader.ReadSingle();
            float ry = reader.ReadSingle();
            float damage = reader.ReadSingle();
            DamageDealer.DamageSource source = (DamageDealer.DamageSource)reader.ReadInt32();
            DamageDealer.Direction dir = (DamageDealer.Direction)reader.ReadInt32();
            float ox = reader.ReadSingle();
            float oy = reader.ReadSingle();
            float stoneTime = reader.ReadSingle();

            info = new DamageDealer.DamageInfo(damage, dir, new Vector2(ox, oy), source);
            if (stoneTime > 0f)
            {
                info.SetStoneTime(stoneTime);
            }

            // v7: the entity's network id names the same boss part, minion or mirror on both PCs.
            DamageReceiver byNetId = ResolveByNetId(netId, key);
            if (byNetId != null)
            {
                HitLookups.ByNetId++;
                return byNetId;
            }

            if (id > 0 && _receiversById.TryGetValue(id, out DamageReceiver exact) && exact != null && exact.enabled && BuildReceiverKey(exact) == key)
            {
                HitLookups.Exact++;
                return exact;
            }

            Vector2 targetPos = new Vector2(rx, ry);
            if (!string.IsNullOrEmpty(key) && _receiversByKey.TryGetValue(key, out List<DamageReceiver> list))
            {
                DamageReceiver closest = Closest(list, targetPos, r => BuildReceiverKey(r) == key);
                if (closest != null)
                {
                    HitLookups.ByKey++;
                    return closest;
                }
            }

            // Fallbacks: the registry is keyed by "parent/name" at Awake time, but bosses often re-parent or
            // spawn parts later, so the guest's live key can differ from the host's registered one. Those hits
            // used to be dropped ("player 2 deals no damage"). Match by live key, then by object name, nearest first.
            List<DamageReceiver> all = new List<DamageReceiver>(_idsByReceiver.Keys);
            DamageReceiver byLiveKey = Closest(all, targetPos, r => BuildReceiverKey(r) == key);
            if (byLiveKey != null)
            {
                HitLookups.Fallback++;
                return byLiveKey;
            }

            string objectName = key;
            int slash = key != null ? key.LastIndexOf('/') : -1;
            if (slash >= 0)
            {
                objectName = key.Substring(slash + 1);
            }
            DamageReceiver byName = Closest(all, targetPos, r => r.transform.name == objectName);
            if (byName != null)
            {
                HitLookups.Fallback++;
                return byName;
            }

            DamageReceiver[] scene = FindObjectsOfType<DamageReceiver>();
            DamageReceiver unregistered = Closest(scene, targetPos, r => !(r is PlayerDamageReceiver) && r.type != DamageReceiver.Type.Player && r.transform.name == objectName);
            if (unregistered != null)
            {
                RegisterReceiver(unregistered);
                HitLookups.Fallback++;
                return unregistered;
            }

            HitLookups.Missed++;
            if (_unmatchedLogged.Add(key ?? string.Empty))
            {
                // Usually means the two PCs spawned different enemies (boss AI out of step). Logged once per target.
                _session.Log?.LogWarning("Hit target not found on this PC (" + (_session.IsHost ? "guest hit" : "host hit") + "): " + key);
            }
            return null;
        }

        private static DamageReceiver ResolveByNetId(uint netId, string key)
        {
            EntityTracker tracker = EntityTracker.Instance;
            if (netId == 0 || tracker == null || !tracker.Registry.TryGet(netId, out AbstractCollidableObject entity) || entity == null)
            {
                return null;
            }
            DamageReceiver[] receivers = entity.GetComponentsInChildren<DamageReceiver>();
            string objectName = key;
            int slash = key != null ? key.LastIndexOf('/') : -1;
            if (slash >= 0)
            {
                objectName = key.Substring(slash + 1);
            }
            DamageReceiver only = null;
            int usable = 0;
            for (int i = 0; i < receivers.Length; i++)
            {
                DamageReceiver r = receivers[i];
                if (r == null || r is PlayerDamageReceiver)
                {
                    continue;
                }
                if (r.transform.name == objectName)
                {
                    return r;
                }
                only = r;
                usable++;
            }
            return usable == 1 ? only : null;
        }

        private static DamageReceiver Closest(IEnumerable<DamageReceiver> candidates, Vector2 pos, Func<DamageReceiver, bool> match)
        {
            DamageReceiver best = null;
            float bestDist = float.MaxValue;
            foreach (DamageReceiver cand in candidates)
            {
                if (cand == null || !cand.enabled || !cand.gameObject.activeInHierarchy || !match(cand))
                {
                    continue;
                }
                float dist = ((Vector2)cand.transform.position - pos).sqrMagnitude;
                if (dist < bestDist)
                {
                    bestDist = dist;
                    best = cand;
                }
            }
            return best;
        }

        private void OnBossTargetSelected(PacketReader reader)
        {
            int stateIndex = reader.ReadInt32();
            uint seq = reader.ReadUInt32();
            byte target = reader.ReadByte();
            if (!_session.IsHost)
            {
                // The router already dropped targets from other transitions; the queue checks again on use.
                TargetQueue.Enqueue(_session.Fence.Current, stateIndex, seq, target);
            }
        }

        /// <summary>
        /// Guest: the host's next target for the boss phase the guest is in. Until 5c puppets the guest's boss
        /// this keeps its attacks aimed like the host's; after that it's only a diagnostic (F10 "Boss targets").
        /// </summary>
        public static bool ConsumeTargetOverride(out PlayerId targetId)
        {
            targetId = PlayerId.PlayerOne;
            CoopSessionManager session = CoopSessionManager.Instance;
            if (session == null)
            {
                return false;
            }
            int stateIndex = TryGetBossState(out int s, out float _) ? s : 0;
            if (TargetQueue.TryDequeue(session.Fence.Current, stateIndex, out byte target))
            {
                targetId = (PlayerId)target;
                TargetsSentOrUsed++;
                return true;
            }
            return false;
        }

        private void OnObjectParried(PacketReader reader)
        {
            string key = reader.ReadString();
            float x = reader.ReadSingle();
            float y = reader.ReadSingle();
            PlayerId parrierId = (PlayerId)reader.ReadByte();

            AbstractPlayerController parrier = PlayerManager.GetPlayer(parrierId);
            if (parrier == null)
            {
                return;
            }

            Vector2 pos = new Vector2(x, y);
            AbstractLevelEntity[] entities = FindObjectsOfType<AbstractLevelEntity>();
            AbstractLevelEntity best = null;
            float bestDist = 40000f;
            for (int i = 0; i < entities.Length; i++)
            {
                AbstractLevelEntity e = entities[i];
                if (e == null || !e.canParry) continue;
                float d = ((Vector2)e.transform.position - pos).sqrMagnitude;
                if (d < bestDist)
                {
                    bestDist = d;
                    best = e;
                }
            }

            if (best != null)
            {
                SyncScope.Handle outcomeScope = SyncScope.Enter(SyncDomain.AuthoritativeOutcome);
                try
                {
                    best.OnParry(parrier);
                }
                finally
                {
                    outcomeScope.Dispose();
                }
            }
        }

        private void OnLevelOutcome(PacketReader reader)
        {
            if (_session.IsHost || Level.Current == null)
            {
                return;
            }

            bool won = reader.ReadBool();
            SyncScope.Handle outcomeScope = SyncScope.Enter(SyncDomain.AuthoritativeOutcome);
            try
            {
                if (won)
                {
                    GameAccess.LevelOnWin?.Invoke(Level.Current, null);
                }
                else
                {
                    GameAccess.LevelOnLose?.Invoke(Level.Current, null);
                }
            }
            finally
            {
                outcomeScope.Dispose();
            }
        }
    }
}
