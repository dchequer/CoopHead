using System.Collections.Generic;

namespace CoopHead.Core.Sync
{
    /// <summary>How an entity got its network id (docs/SYNC_CONTRACT.md 5.4).</summary>
    public enum EntityKind : byte
    {
        None = 0,

        /// <summary>Part of the level scene when it loaded. Both PCs derive the same id from its hierarchy path.</summary>
        Scene = 1,

        /// <summary>A boss body created by the level script (e.g. each Veggies boss). Id from type name + ordinal.</summary>
        Boss = 2,

        /// <summary>Created during play (projectile, minion, hazard). The host numbers these and sends the id.</summary>
        Spawned = 3
    }

    /// <summary>
    /// Network ids for the gameplay entities of the current level (Phase 5b, docs/SYNC_CONTRACT.md 5.4).
    ///
    /// Id layout (uint): the top two bits are the kind. Scene and Boss ids are a stable 30-bit hash of their
    /// key, so both PCs agree without sending anything; Spawned ids count up from 1 on each PC (the host's are
    /// the ones that will be replicated in 5c). Hash collisions are counted and the second entity is left
    /// unregistered, which the debug view shows.
    ///
    /// Also keeps two fingerprints for the F10 view: an order-independent hash of the scene keys (must match
    /// on both PCs, or scene ids can't be trusted) and an order-dependent hash of what was spawned (shows when
    /// the guest's boss AI spawns something different from the host's).
    /// </summary>
    public sealed class EntityRegistry<T> where T : class
    {
        public const uint KindMask = 0xC0000000u;
        public const uint SceneBits = 0x40000000u;
        public const uint BossBits = 0x80000000u;
        public const uint HashMask = 0x3FFFFFFFu;

        private readonly Dictionary<uint, T> _byId = new Dictionary<uint, T>();
        private readonly Dictionary<T, uint> _idByObject = new Dictionary<T, uint>();
        private readonly Dictionary<string, int> _bossOrdinals = new Dictionary<string, int>();
        private uint _nextSpawnId;

        public uint TransitionId { get; private set; }
        public int SceneCount { get; private set; }
        public int BossCount { get; private set; }
        public int TotalSpawned { get; private set; }
        public int LiveSpawned { get; private set; }
        public int Collisions { get; private set; }

        /// <summary>Sum of the scene key hashes: independent of registration order.</summary>
        public uint SceneHash { get; private set; }

        /// <summary>FNV chain over spawn keys in spawn order.</summary>
        public uint SpawnOrderHash { get; private set; }

        public int LiveCount => _byId.Count;

        /// <summary>Live entities by id (don't register or unregister while enumerating).</summary>
        public IEnumerable<KeyValuePair<uint, T>> Entries => _byId;

        public EntityRegistry()
        {
            Reset(0);
        }

        /// <summary>New level: forget everything.</summary>
        public void Reset(uint transitionId)
        {
            TransitionId = transitionId;
            _byId.Clear();
            _idByObject.Clear();
            _bossOrdinals.Clear();
            _nextSpawnId = 0;
            SceneCount = 0;
            BossCount = 0;
            TotalSpawned = 0;
            LiveSpawned = 0;
            Collisions = 0;
            SceneHash = 0;
            SpawnOrderHash = StableHash.OffsetBasis;
        }

        /// <summary>Entity that was part of the scene when it loaded. Returns 0 if already known or on a collision.</summary>
        public uint RegisterScene(string pathKey, T obj)
        {
            uint id = SceneBits | (StableHash.Of(pathKey) & HashMask);
            if (!TryAdd(id, obj))
            {
                return 0;
            }
            SceneCount++;
            unchecked
            {
                SceneHash += StableHash.Of(pathKey);
            }
            return id;
        }

        /// <summary>Boss body created by the level script; the n-th of its type gets ordinal n on both PCs.</summary>
        public uint RegisterBoss(string typeKey, T obj)
        {
            if (obj == null || _idByObject.ContainsKey(obj))
            {
                return 0;
            }
            _bossOrdinals.TryGetValue(typeKey, out int ordinal);
            _bossOrdinals[typeKey] = ordinal + 1;
            uint id = BossBits | (StableHash.Of(typeKey + "#" + ordinal) & HashMask);
            if (!TryAdd(id, obj))
            {
                return 0;
            }
            BossCount++;
            return id;
        }

        /// <summary>Entity created during play. Ids count up from 1 for this level.</summary>
        public uint RegisterSpawn(string prefabKey, T obj)
        {
            if (obj == null || _idByObject.ContainsKey(obj))
            {
                return 0;
            }
            uint id = ++_nextSpawnId & ~KindMask;
            if (!TryAdd(id, obj))
            {
                return 0;
            }
            TotalSpawned++;
            LiveSpawned++;
            SpawnOrderHash = StableHash.Append(SpawnOrderHash, prefabKey);
            return id;
        }

        /// <summary>
        /// Guest: a mirror of the host's spawn, registered under the host's id so batches, hits and parries
        /// address it directly. Counts like a spawn, so the F10 totals compare host spawns with guest mirrors.
        /// </summary>
        public bool RegisterMirror(uint netId, string prefabKey, T obj)
        {
            if (KindOf(netId) != EntityKind.Spawned || !TryAdd(netId, obj))
            {
                return false;
            }
            TotalSpawned++;
            LiveSpawned++;
            SpawnOrderHash = StableHash.Append(SpawnOrderHash, prefabKey);
            return true;
        }

        /// <summary>The entity was destroyed. Returns its id, or 0 if it wasn't registered.</summary>
        public uint Unregister(T obj)
        {
            if (obj == null || !_idByObject.TryGetValue(obj, out uint id))
            {
                return 0;
            }
            _idByObject.Remove(obj);
            _byId.Remove(id);
            if (KindOf(id) == EntityKind.Spawned)
            {
                LiveSpawned--;
            }
            return id;
        }

        /// <summary>Drops entries whose object is gone (a destroy the hooks missed). Returns how many.</summary>
        public int RemoveWhere(System.Predicate<T> isGone, System.Action<uint> onRemoved = null)
        {
            List<T> gone = null;
            foreach (KeyValuePair<T, uint> kv in _idByObject)
            {
                if (isGone(kv.Key))
                {
                    (gone ?? (gone = new List<T>())).Add(kv.Key);
                }
            }
            if (gone == null)
            {
                return 0;
            }
            foreach (T obj in gone)
            {
                uint id = Unregister(obj);
                onRemoved?.Invoke(id);
            }
            return gone.Count;
        }

        public bool TryGet(uint netId, out T obj) => _byId.TryGetValue(netId, out obj);

        public bool TryGetId(T obj, out uint netId)
        {
            netId = 0;
            return obj != null && _idByObject.TryGetValue(obj, out netId);
        }

        public bool Contains(T obj) => obj != null && _idByObject.ContainsKey(obj);

        public static EntityKind KindOf(uint netId)
        {
            if (netId == 0)
            {
                return EntityKind.None;
            }
            switch (netId & KindMask)
            {
                case SceneBits:
                    return EntityKind.Scene;
                case BossBits:
                    return EntityKind.Boss;
                case 0:
                    return EntityKind.Spawned;
                default:
                    return EntityKind.None;
            }
        }

        private bool TryAdd(uint id, T obj)
        {
            if (obj == null || _idByObject.ContainsKey(obj))
            {
                return false;
            }
            if (_byId.ContainsKey(id))
            {
                Collisions++;
                return false;
            }
            _byId[id] = obj;
            _idByObject[obj] = id;
            return true;
        }
    }

    /// <summary>FNV-1a over UTF-16 code units. Unlike string.GetHashCode it's the same on Mono and .NET.</summary>
    public static class StableHash
    {
        public const uint OffsetBasis = 2166136261u;
        private const uint Prime = 16777619u;

        public static uint Of(string s) => Append(OffsetBasis, s);

        public static uint Append(uint hash, string s)
        {
            unchecked
            {
                if (s != null)
                {
                    for (int i = 0; i < s.Length; i++)
                    {
                        hash = (hash ^ s[i]) * Prime;
                    }
                }
                // Separator so ("ab","c") and ("a","bc") differ.
                hash = (hash ^ 0xFFFFu) * Prime;
                return hash;
            }
        }
    }
}
