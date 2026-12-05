using System;
using System.Collections.Generic;
using System.Text;
using CoopHead.Core.Sync;
using CoopHead.Plugin.Patches;
using CoopHead.Plugin.Session;
using UnityEngine;

namespace CoopHead.Plugin.Sync
{
    /// <summary>
    /// Tracks level entities and pooled spawns for Thin-Guest replication (docs/SYNC_CONTRACT.md section 4).
    ///
    /// - At Level.Start every AbstractCollidableObject already in the scene gets a deterministic Scene id.
    ///   On the guest, scene-placed AbstractLevelEntity AI scripts are silenced immediately.
    /// - Any non-player collidable instantiated or popped from ObjectPool after Level.Start gets a Spawned
    ///   netId on the host (including mid-fight boss bodies) and is mirrored on the guest.
    /// - On the guest, non-mirror spawns/pool acquires are suppressed eagerly at Awake/PoolGet and unhided
    ///   in LateUpdate only if player-owned (zero 1-frame phantom render/collision).
    /// </summary>
    public sealed class EntityTracker : MonoBehaviour
    {
        private const float SweepInterval = 1f;

        private sealed class SuppressedEntry
        {
            public readonly List<Renderer> HiddenRenderers = new List<Renderer>();
            public readonly List<Collider2D> DisabledColliders = new List<Collider2D>();
            public readonly List<Animator> DisabledAnimators = new List<Animator>();
        }

        private sealed class DestroyNotifier : MonoBehaviour
        {
            public AbstractMonoBehaviour Target;
            private void OnDestroy()
            {
                if (Target != null)
                {
                    Instance?.OnDestroyed(Target);
                }
            }
        }

        private readonly EntityRegistry<AbstractMonoBehaviour> _registry = new EntityRegistry<AbstractMonoBehaviour>();
        private readonly List<AbstractMonoBehaviour> _pending = new List<AbstractMonoBehaviour>();
        private readonly List<AbstractMonoBehaviour> _deferredInactive = new List<AbstractMonoBehaviour>();
        private readonly Dictionary<GameObject, SuppressedEntry> _suppressed = new Dictionary<GameObject, SuppressedEntry>();
        private CoopSessionManager _session;
        private bool _levelStarted;
        private float _nextSweep;

        public static EntityTracker Instance { get; private set; }

        public EntityRegistry<AbstractMonoBehaviour> Registry => _registry;
        public int IgnoredSpawns { get; private set; }
        public int Swept { get; private set; }
        public int PoolSpawns { get; private set; }
        public int SuppressedCount { get; private set; }

        public void Initialize(CoopSessionManager session)
        {
            Instance = this;
            _session = session;
        }

        private bool Active => _session != null && _session.IsActive && Level.Current != null;
        private bool IsHost => _session != null && _session.IsActive && _session.IsHost;
        public bool LevelStarted => _levelStarted;

        /// <summary>Level.Awake: a new level is loading.</summary>
        public void ResetLevel()
        {
            _registry.Reset(_session != null ? _session.Fence.Current : 0);
            _pending.Clear();
            _deferredInactive.Clear();
            _suppressed.Clear();
            _levelStarted = false;
            EntityReplicator.Instance?.ResetLevel();
            IgnoredSpawns = 0;
            Swept = 0;
            PoolSpawns = 0;
            SuppressedCount = 0;
        }

        /// <summary>Level.Start: catalog scene entities; on guest, silence scene-placed boss AI scripts.</summary>
        public void OnLevelStart()
        {
            if (_session == null || !_session.IsActive)
            {
                return;
            }
            bool silenceGuestSceneAi = !_session.IsHost
                && Level.Current != null
                && Level.Current.LevelType != Level.Type.Tutorial;

            AbstractCollidableObject[] all = Resources.FindObjectsOfTypeAll<AbstractCollidableObject>();
            for (int i = 0; i < all.Length; i++)
            {
                AbstractCollidableObject c = all[i];
                if (c == null || !c.gameObject.scene.IsValid() || IsIgnored(c))
                {
                    continue;
                }
                _registry.RegisterScene(ScenePath(c), c);
                if (silenceGuestSceneAi && c is AbstractLevelEntity)
                {
                    GuestAiSuppression.SilenceComponentTree(c);
                }
            }
            _levelStarted = true;
            EntityReplicator.Instance?.OnLevelStarted();
            _session.Log?.LogInfo("Entity registry: " + _registry.SceneCount + " scene entities (hash "
                + _registry.SceneHash.ToString("X8") + ", collisions " + _registry.Collisions + ").");
        }

        /// <summary>Base Awake of every game component; tracks collidables and spawned gameplay AbstractMonoBehaviours.</summary>
        public void OnAwake(AbstractMonoBehaviour component)
        {
            if (!_levelStarted || EntityReplicator.CreatingMirror || component == null || !Active)
            {
                return;
            }
            if (!(component is AbstractCollidableObject))
            {
                // Defer to AbstractCollidableObject if the same GameObject carries one.
                if (component.GetComponent<AbstractCollidableObject>() != null)
                {
                    return;
                }
                if (ShouldIgnoreNonCollidable(component))
                {
                    return;
                }
            }
            if (!IsHost && !(component is Effect) && !IsIgnored(component))
            {
                SuppressEagerly(component.gameObject);
            }
            if (!_pending.Contains(component))
            {
                _pending.Add(component);
            }
        }

        /// <summary>ObjectPool.Spawn popped an existing pooled GameObject (no Awake re-run).</summary>
        public void OnPooledSpawned(GameObject go)
        {
            if (go == null || !_levelStarted || EntityReplicator.CreatingMirror || !Active)
            {
                return;
            }
            AbstractMonoBehaviour c = (AbstractMonoBehaviour)go.GetComponent<AbstractCollidableObject>() ?? go.GetComponent<AbstractMonoBehaviour>();
            if (c == null)
            {
                return;
            }
            if (!(c is AbstractCollidableObject) && ShouldIgnoreNonCollidable(c))
            {
                return;
            }
            if (!IsHost && !(c is Effect) && !IsIgnored(c))
            {
                SuppressEagerly(go);
            }
            PoolSpawns++;
            if (!_pending.Contains(c))
            {
                _pending.Add(c);
            }
        }

        /// <summary>ObjectPool.Recycle returned a pooled GameObject (no OnDestroy).</summary>
        public void OnPooledRecycled(GameObject go)
        {
            if (go == null || !_levelStarted)
            {
                return;
            }
            RestoreSuppressed(go);
            AbstractMonoBehaviour c = (AbstractMonoBehaviour)go.GetComponent<AbstractCollidableObject>() ?? go.GetComponent<AbstractMonoBehaviour>();
            if (c == null)
            {
                return;
            }
            _pending.Remove(c);
            _deferredInactive.Remove(c);
            uint id = _registry.Unregister(c);
            if (CanBroadcastDestroy(id))
            {
                EntityReplicator.Instance?.HostDestroyed(id);
            }
        }

        /// <summary>ObjectPool.RecycleAll returned active pooled objects in bulk.</summary>
        public void OnPooledRecycleAll(GameObject prefab)
        {
            if (!_levelStarted || ObjectPool.instance == null)
            {
                return;
            }
            if (!(GameAccess.ObjectPoolSpawnedObjects?.GetValue(ObjectPool.instance) is Dictionary<GameObject, GameObject> spawned) || spawned.Count == 0)
            {
                return;
            }
            List<GameObject> matches = null;
            foreach (KeyValuePair<GameObject, GameObject> kv in spawned)
            {
                if (kv.Key != null && (prefab == null || kv.Value == prefab))
                {
                    (matches ?? (matches = new List<GameObject>())).Add(kv.Key);
                }
            }
            if (matches != null)
            {
                for (int i = 0; i < matches.Count; i++)
                {
                    OnPooledRecycled(matches[i]);
                }
            }
        }

        public void OnDestroyed(AbstractMonoBehaviour c)
        {
            if (!_levelStarted || c == null)
            {
                return;
            }
            _pending.Remove(c);
            _deferredInactive.Remove(c);
            _suppressed.Remove(c.gameObject);
            uint id = _registry.Unregister(c);
            if (CanBroadcastDestroy(id))
            {
                EntityReplicator.Instance?.HostDestroyed(id);
            }
        }

        private bool CanBroadcastDestroy(uint id)
        {
            return IsHost && _levelStarted && id != 0 && Level.Current != null && !SceneLoader.CurrentlyLoading;
        }

        /// <summary>Network id of a registered entity (or one of its children), 0 if none.</summary>
        public uint NetIdOf(Component c)
        {
            for (Transform t = c != null ? c.transform : null; t != null; t = t.parent)
            {
                AbstractMonoBehaviour[] monos = t.GetComponents<AbstractMonoBehaviour>();
                for (int i = 0; i < monos.Length; i++)
                {
                    if (monos[i] != null && _registry.TryGetId(monos[i], out uint id))
                    {
                        return id;
                    }
                }
            }
            return 0;
        }

        /// <summary>True if a guest MonoBehaviour is boss/enemy AI whose coroutines must not run locally.</summary>
        public bool IsAiSuppressedOnGuest(AbstractMonoBehaviour mb)
        {
            if (mb == null || !(mb is AbstractPausableComponent) || IsIgnored(mb))
            {
                return false;
            }
            if (mb is Effect || mb is DamageReceiver || mb is AbstractPlayerController
                || mb is AbstractSwitch || mb is LevelPlatform || mb is AbstractLevelHUDComponent
                || mb is LevelEnd || mb is Cutscene)
            {
                return false;
            }
            if (mb is AbstractLevelEntity || mb.GetComponentInParent<AbstractLevelEntity>() != null)
            {
                return true;
            }
            uint id = NetIdOf(mb);
            return id != 0;
        }

        public bool IsSuppressed(Component c)
        {
            for (Transform t = c != null ? c.transform : null; t != null; t = t.parent)
            {
                if (_suppressed.ContainsKey(t.gameObject))
                {
                    return true;
                }
            }
            return false;
        }

        public void UnsuppressIfPlayerOwned(AbstractMonoBehaviour c)
        {
            if (c != null)
            {
                RestoreSuppressed(c.gameObject);
            }
        }

        private void SuppressEagerly(GameObject go)
        {
            if (go == null || _suppressed.ContainsKey(go) || IsSuppressed(go.transform))
            {
                return;
            }
            SuppressedEntry entry = new SuppressedEntry();
            Renderer[] renderers = go.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                if (renderers[i] != null && renderers[i].enabled)
                {
                    renderers[i].enabled = false;
                    entry.HiddenRenderers.Add(renderers[i]);
                }
            }
            Collider2D[] colliders = go.GetComponentsInChildren<Collider2D>(true);
            for (int i = 0; i < colliders.Length; i++)
            {
                if (colliders[i] != null && colliders[i].enabled)
                {
                    colliders[i].enabled = false;
                    entry.DisabledColliders.Add(colliders[i]);
                }
            }
            Animator[] animators = go.GetComponentsInChildren<Animator>(true);
            for (int i = 0; i < animators.Length; i++)
            {
                if (animators[i] != null && animators[i].enabled)
                {
                    animators[i].enabled = false;
                    entry.DisabledAnimators.Add(animators[i]);
                }
            }
            _suppressed[go] = entry;
        }

        private void RestoreSuppressed(GameObject go)
        {
            if (go == null || !_suppressed.TryGetValue(go, out SuppressedEntry entry))
            {
                return;
            }
            _suppressed.Remove(go);
            for (int i = 0; i < entry.HiddenRenderers.Count; i++)
            {
                if (entry.HiddenRenderers[i] != null)
                {
                    entry.HiddenRenderers[i].enabled = true;
                }
            }
            for (int i = 0; i < entry.DisabledColliders.Count; i++)
            {
                if (entry.DisabledColliders[i] != null)
                {
                    entry.DisabledColliders[i].enabled = true;
                }
            }
            for (int i = 0; i < entry.DisabledAnimators.Count; i++)
            {
                if (entry.DisabledAnimators[i] != null)
                {
                    entry.DisabledAnimators[i].enabled = true;
                }
            }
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

            if (IsHost && _deferredInactive.Count > 0)
            {
                for (int i = _deferredInactive.Count - 1; i >= 0; i--)
                {
                    AbstractMonoBehaviour c = _deferredInactive[i];
                    if (c == null || _registry.Contains(c) || HasRegisteredOnSameGameObject(c.gameObject) || IsIgnored(c) || HasRegisteredSpawnAncestor(c))
                    {
                        _deferredInactive.RemoveAt(i);
                        continue;
                    }
                    if (!c.gameObject.activeInHierarchy)
                    {
                        continue;
                    }
                    _deferredInactive.RemoveAt(i);
                    RegisterHostSpawn(c);
                }
            }

            if (_levelStarted && Time.realtimeSinceStartup >= _nextSweep)
            {
                _nextSweep = Time.realtimeSinceStartup + SweepInterval;
                Swept += _registry.RemoveWhere(o => o == null, id =>
                {
                    if (CanBroadcastDestroy(id))
                    {
                        EntityReplicator.Instance?.HostDestroyed(id);
                    }
                });
            }
        }

        private void RegisterHostSpawn(AbstractMonoBehaviour c)
        {
            string key = PrefabKey(c);
            uint id = _registry.RegisterSpawn(key, c);
            if (id != 0)
            {
                if (!(c is AbstractCollidableObject) && c.GetComponent<DestroyNotifier>() == null)
                {
                    c.gameObject.AddComponent<DestroyNotifier>().Target = c;
                }
                EntityReplicator.Instance?.HostSpawned(id, c, key);
            }
        }

        private bool HasRegisteredOnSameGameObject(GameObject go)
        {
            if (go == null)
            {
                return false;
            }
            AbstractMonoBehaviour[] monos = go.GetComponents<AbstractMonoBehaviour>();
            for (int i = 0; i < monos.Length; i++)
            {
                if (monos[i] != null && _registry.Contains(monos[i]))
                {
                    return true;
                }
            }
            return false;
        }

        private void Classify(AbstractMonoBehaviour c)
        {
            if (c == null || _registry.Contains(c) || HasRegisteredOnSameGameObject(c.gameObject))
            {
                return;
            }
            if (IsIgnored(c))
            {
                if (!IsHost)
                {
                    RestoreSuppressed(c.gameObject);
                }
                IgnoredSpawns++;
                return;
            }
            if (HasRegisteredSpawnAncestor(c))
            {
                return;
            }
            if (IsHost)
            {
                // Pre-warmed ObjectPool instances awake inactive under ObjectPool; ObjectPool.Spawn registers them when popped.
                // Non-pooled entities that awake inactive (e.g. Dragon clouds) wait in _deferredInactive until activated.
                if (!c.gameObject.activeInHierarchy)
                {
                    if ((ObjectPool.instance == null || !c.transform.IsChildOf(ObjectPool.instance.transform)) && !_deferredInactive.Contains(c))
                    {
                        _deferredInactive.Add(c);
                    }
                    return;
                }
                RegisterHostSpawn(c);
            }
            else
            {
                // Stray non-player guest spawn/pool-acquire: recycle if pooled, otherwise deactivate and destroy
                // so a local boss/projectile never stays underneath Host's mirror or absorbs bullets.
                SuppressedCount++;
                RemoveStrayGuestSpawn(c.gameObject);
            }
        }

        private void RemoveStrayGuestSpawn(GameObject go)
        {
            if (go == null)
            {
                return;
            }
            if (ObjectPool.instance != null
                && GameAccess.ObjectPoolSpawnedObjects?.GetValue(ObjectPool.instance) is Dictionary<GameObject, GameObject> spawned
                && spawned.ContainsKey(go))
            {
                RestoreSuppressed(go);
                ObjectPool.Recycle(go);
                return;
            }
            _suppressed.Remove(go);
            go.SetActive(false);
            Destroy(go);
        }

        private bool HasRegisteredSpawnAncestor(AbstractMonoBehaviour c)
        {
            for (Transform t = c.transform.parent; t != null; t = t.parent)
            {
                AbstractMonoBehaviour[] parents = t.GetComponents<AbstractMonoBehaviour>();
                for (int i = 0; i < parents.Length; i++)
                {
                    AbstractMonoBehaviour parent = parents[i];
                    if (parent != null && _registry.TryGetId(parent, out uint id) && EntityRegistry<AbstractMonoBehaviour>.KindOf(id) == EntityKind.Spawned)
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        private static bool ShouldIgnoreNonCollidable(AbstractMonoBehaviour m)
        {
            if (m == null || m.transform.parent != null)
            {
                return true;
            }
            if (m.GetComponentInChildren<Renderer>(true) == null && m.GetComponentInChildren<Collider2D>(true) == null)
            {
                return true;
            }
            return IsIgnored(m);
        }

        /// <summary>Players, their bullets, supers and weapons, UI, and visual effects aren't gameplay entities.</summary>
        public static bool IsIgnored(AbstractMonoBehaviour c)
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
            if (c.CompareTag("PlayerProjectile") || c.CompareTag("Player") || c.GetComponentInParent<AbstractPlayerController>() != null)
            {
                return true;
            }
            if (!(c is AbstractCollidableObject))
            {
                if (c is AbstractPlayerController || c is AbstractLevelHUDComponent || c is LevelEnd
                    || c is Cutscene || c is SceneLoader || c is ScrollingSprite || c is ScrollingAnimatedSprite
                    || c is PlatformingLevelEnemySpawner || c is CupheadLevelCamera || c is LevelAudio
                    || c.GetComponent<RectTransform>() != null || c.GetComponentInParent<Canvas>() != null)
                {
                    return true;
                }
            }
            for (Type t = c.GetType(); t != null && t != typeof(AbstractMonoBehaviour); t = t.BaseType)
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
                    || name.StartsWith("ArcadeWeapon", StringComparison.Ordinal)
                    || (!(c is AbstractCollidableObject) && (name.StartsWith("LevelGUI", StringComparison.Ordinal)
                        || name.StartsWith("LevelGameOver", StringComparison.Ordinal)
                        || name.StartsWith("LevelPause", StringComparison.Ordinal)
                        || name.StartsWith("LevelNewPlayer", StringComparison.Ordinal)
                        || name.StartsWith("LevelHUD", StringComparison.Ordinal)
                        || name.StartsWith("LevelIntro", StringComparison.Ordinal)
                        || name.StartsWith("LevelKO", StringComparison.Ordinal)
                        || name.StartsWith("LevelAudio", StringComparison.Ordinal)
                        || name.StartsWith("SpeechBubble", StringComparison.Ordinal)
                        || name.StartsWith("Cuphead", StringComparison.Ordinal)
                        || name.StartsWith("Dialoguer", StringComparison.Ordinal))))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>"Type/PrefabName": the same prefab on both PCs (clones lose the "(Clone)" suffix).</summary>
        public static string PrefabKey(AbstractMonoBehaviour c)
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
