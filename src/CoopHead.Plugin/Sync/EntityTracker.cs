using System;
using System.Collections.Generic;
using System.Text;
using CoopHead.Core.Sync;
using CoopHead.Plugin.Session;
using UnityEngine;

namespace CoopHead.Plugin.Sync
{
    /// <summary>
    /// Phase 5b/5c (docs/SYNC_CONTRACT.md 5.4): gives every gameplay entity of the current level a network id.
    /// The host replicates its spawns through EntityReplicator; the guest makes its own spawns inert and keeps
    /// the host's mirrors under the host's ids.
    ///
    /// - At Level.Start every AbstractCollidableObject already in the scene (active or not) gets a Scene id
    ///   from its hierarchy path with sibling indexes, so both PCs derive the same id.
    /// - Anything awoken later is a candidate. It's classified in LateUpdate, once its creator has set the
    ///   PlayerId, tag and parent: player-owned objects and effects are ignored, boss bodies get a Boss id
    ///   (type + ordinal), the rest a Spawned id on the host or an inert puppet on the guest. Children of a
    ///   registered spawn, a mirror or an inert puppet come with it.
    /// - Spawns are created through Create(), Object.Instantiate and InstantiatePrefab, so the hook is the
    ///   base Awake, not one of those.
    /// </summary>
    public sealed class EntityTracker : MonoBehaviour
    {
        private const float SweepInterval = 1f;

        private readonly EntityRegistry<AbstractCollidableObject> _registry = new EntityRegistry<AbstractCollidableObject>();
        private readonly List<AbstractCollidableObject> _pending = new List<AbstractCollidableObject>();
        private readonly HashSet<GameObject> _inertRoots = new HashSet<GameObject>();
        private CoopSessionManager _session;
        private bool _levelStarted;
        private float _nextSweep;

        public static EntityTracker Instance { get; private set; }

        public EntityRegistry<AbstractCollidableObject> Registry => _registry;

        /// <summary>Player-owned objects and effects seen after the level started (not registered).</summary>
        public int IgnoredSpawns { get; private set; }

        /// <summary>Entries removed by the sweep because their OnDestroy never reached us.</summary>
        public int Swept { get; private set; }

        public void Initialize(CoopSessionManager session)
        {
            Instance = this;
            _session = session;
        }

        private bool Active => _session != null && _session.IsActive && Level.Current != null;

        /// <summary>Level.Awake: a new level is loading.</summary>
        public void ResetLevel()
        {
            _registry.Reset(_session != null ? _session.Fence.Current : 0);
            _pending.Clear();
            _levelStarted = false;
            _inertRoots.Clear();
            EntityReplicator.Instance?.ResetLevel();
            IgnoredSpawns = 0;
            Swept = 0;
        }

        /// <summary>Level.Start: everything in the scene now is a scene entity; anything later is a spawn.</summary>
        public void OnLevelStart()
        {
            if (_session == null || !_session.IsActive)
            {
                return;
            }
            AbstractCollidableObject[] all = Resources.FindObjectsOfTypeAll<AbstractCollidableObject>();
            for (int i = 0; i < all.Length; i++)
            {
                AbstractCollidableObject c = all[i];
                if (c == null || !c.gameObject.scene.IsValid() || IsIgnored(c))
                {
                    continue; // prefabs (no scene), players, effects
                }
                _registry.RegisterScene(ScenePath(c), c);
            }
            _levelStarted = true;
            EntityReplicator.Instance?.OnLevelStarted();
            _session.Log?.LogInfo("Entity registry: " + _registry.SceneCount + " scene entities (hash "
                + _registry.SceneHash.ToString("X8") + ", collisions " + _registry.Collisions + ").");
        }

        /// <summary>Base Awake of every game component; only collidables awoken after Level.Start matter.</summary>
        public void OnAwake(AbstractPausableComponent component)
        {
            if (!_levelStarted || EntityReplicator.CreatingMirror || !(component is AbstractCollidableObject c) || !Active)
            {
                return;
            }
            _pending.Add(c);
        }

        public void OnDestroyed(AbstractCollidableObject c)
        {
            if (!_levelStarted)
            {
                return;
            }
            _inertRoots.Remove(c.gameObject);
            uint id = _registry.Unregister(c);
            if (IsHost && EntityRegistry<AbstractCollidableObject>.KindOf(id) == EntityKind.Spawned)
            {
                EntityReplicator.Instance?.HostDestroyed(id);
            }
        }

        private bool IsHost => _session != null && _session.IsActive && _session.IsHost;

        public bool LevelStarted => _levelStarted;

        /// <summary>Network id of a registered entity (or one of its children), 0 if none.</summary>
        public uint NetIdOf(Component c)
        {
            for (Transform t = c != null ? c.transform : null; t != null; t = t.parent)
            {
                AbstractCollidableObject o = t.GetComponent<AbstractCollidableObject>();
                if (o != null && _registry.TryGetId(o, out uint id))
                {
                    return id;
                }
            }
            return 0;
        }

        public bool IsInert(Component c)
        {
            for (Transform t = c != null ? c.transform : null; t != null; t = t.parent)
            {
                if (_inertRoots.Contains(t.gameObject))
                {
                    return true;
                }
            }
            return false;
        }

        private void LateUpdate()
        {
            if (_pending.Count > 0)
            {
                for (int i = 0; i < _pending.Count; i++)
                {
                    Classify(_pending[i]);
                }
                _pending.Clear();
            }

            if (_levelStarted && Time.realtimeSinceStartup >= _nextSweep)
            {
                _nextSweep = Time.realtimeSinceStartup + SweepInterval;
                Swept += _registry.RemoveWhere(o => o == null, id =>
                {
                    if (IsHost && EntityRegistry<AbstractCollidableObject>.KindOf(id) == EntityKind.Spawned)
                    {
                        EntityReplicator.Instance?.HostDestroyed(id);
                    }
                });
                _inertRoots.RemoveWhere(g => g == null);
            }
        }

        private void Classify(AbstractCollidableObject c)
        {
            if (c == null || _registry.Contains(c))
            {
                return;
            }
            if (IsIgnored(c))
            {
                IgnoredSpawns++;
                return;
            }
            if (HasRegisteredSpawnAncestor(c) || IsInert(c))
            {
                return; // part of a spawned prefab (or a mirror); it moves with its root
            }
            if (IsBossBody(c.GetType()))
            {
                _registry.RegisterBoss(c.GetType().Name, c);
                return;
            }
            string key = PrefabKey(c);
            if (IsHost)
            {
                uint id = _registry.RegisterSpawn(key, c);
                if (id != 0)
                {
                    EntityReplicator.Instance?.HostSpawned(id, c, key);
                }
            }
            else
            {
                // Phase 5c: the guest's own spawns are puppets; the host's mirrors are the real ones (D4).
                _inertRoots.Add(c.gameObject);
                EntityReplicator.Instance?.MakeInert(c);
            }
        }

        private bool HasRegisteredSpawnAncestor(AbstractCollidableObject c)
        {
            for (Transform t = c.transform.parent; t != null; t = t.parent)
            {
                AbstractCollidableObject parent = t.GetComponent<AbstractCollidableObject>();
                if (parent != null && _registry.TryGetId(parent, out uint id) && EntityRegistry<AbstractCollidableObject>.KindOf(id) == EntityKind.Spawned)
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>Players, their bullets, supers and weapons, and visual effects aren't gameplay entities.</summary>
        private static bool IsIgnored(AbstractCollidableObject c)
        {
            if (c is Effect)
            {
                return true; // includes AbstractParryEffect
            }
            if (c is AbstractProjectile p)
            {
                if (p.PlayerId == PlayerId.PlayerOne || p.PlayerId == PlayerId.PlayerTwo)
                {
                    return true;
                }
                if (p.DamagesType != null && !p.DamagesType.Player && p.DamagesType.Enemies)
                {
                    return true; // hurts enemies only: a player's bullet, super or charm
                }
            }
            if (c.CompareTag("PlayerProjectile") || c.GetComponentInParent<AbstractPlayerController>() != null)
            {
                return true;
            }
            // Player weapons, supers, charms and the death parry switch, by their type or any base type.
            for (Type t = c.GetType(); t != null && t != typeof(AbstractCollidableObject); t = t.BaseType)
            {
                string name = t.Name;
                if (name.StartsWith("Weapon", StringComparison.Ordinal)
                    || name.StartsWith("Player", StringComparison.Ordinal)
                    || name.StartsWith("LevelPlayer", StringComparison.Ordinal)
                    || name.StartsWith("PlanePlayer", StringComparison.Ordinal)
                    || name.StartsWith("PlaneWeapon", StringComparison.Ordinal)
                    || name.StartsWith("AbstractPlayer", StringComparison.Ordinal)
                    || name.StartsWith("AbstractPlane", StringComparison.Ordinal)
                    || name.StartsWith("Charm", StringComparison.Ordinal)
                    || name.StartsWith("ArcadePlayer", StringComparison.Ordinal)
                    || name.StartsWith("ArcadeWeapon", StringComparison.Ordinal))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>Subclasses of LevelProperties.&lt;Boss&gt;.Entity are the bosses' bodies.</summary>
        private static bool IsBossBody(Type t)
        {
            for (; t != null; t = t.BaseType)
            {
                if (t.Name == "Entity" && t.DeclaringType != null && t.DeclaringType.DeclaringType == typeof(LevelProperties))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>"Type/PrefabName": the same prefab on both PCs (clones lose the "(Clone)" suffix).</summary>
        public static string PrefabKey(AbstractCollidableObject c)
        {
            string name = c.gameObject.name;
            int clone = name.IndexOf("(Clone)", StringComparison.Ordinal);
            if (clone >= 0)
            {
                name = name.Substring(0, clone);
            }
            return c.GetType().Name + "/" + name.Trim();
        }

        /// <summary>"Root[0]/Child[3]/Leaf[1]:Type": unique per scene and the same on both PCs.</summary>
        public static string ScenePath(AbstractCollidableObject c)
        {
            StringBuilder sb = new StringBuilder();
            for (Transform t = c.transform; t != null; t = t.parent)
            {
                string part = t.name + "[" + t.GetSiblingIndex() + "]";
                sb.Insert(0, sb.Length > 0 ? part + "/" : part);
            }
            return sb.Append(':').Append(c.GetType().Name).ToString();
        }
    }
}
