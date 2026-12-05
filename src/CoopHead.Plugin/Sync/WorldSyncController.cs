using System;
using System.Collections;
using System.Collections.Generic;
using CoopHead.Core.Net;
using CoopHead.Core.Sync;
using CoopHead.Plugin.Session;
using UnityEngine;

namespace CoopHead.Plugin.Sync
{
    /// <summary>
    /// Thin-Guest world streams (docs/SYNC_CONTRACT.md section 5):
    /// - Host forwards non-player AudioManager events (WorldSfx, 50) and Effect spawns (WorldVfx, 51), plus
    ///   PlayerTwo's VelocityManager external forces (PlayerForces, 52) and CupheadLevelCamera state (CameraState, 53).
    /// - Guest mutes non-player local SFX/VFX, plays Host-forwarded audio/effects inside SyncDomain.WorldAudioVfx,
    ///   and applies Host forces and camera bounds.
    /// </summary>
    public sealed class WorldSyncController : MonoBehaviour
    {
        private const float StateInterval = 0.05f;
        private const float ForceHeartbeatInterval = 0.25f;

        private CoopSessionManager _session;
        private static int _localEffectDepth;
        private static int _localAudioDepth;
        private readonly Dictionary<string, Effect> _effectPrefabs = new Dictionary<string, Effect>();
        private readonly HashSet<string> _effectMissesLogged = new HashSet<string>();
        private bool _effectPrefabsScanned;

        private PlayerForcesState _lastSentForces;
        private float _lastForcesHeartbeat;
        private float _nextStateSend;

        private PlayerForcesState _guestForces;
        private bool _hasGuestForces;
        private readonly List<LevelPlayerMotor.VelocityManager.Force> _appliedHostForces = new List<LevelPlayerMotor.VelocityManager.Force>();
        private float _appliedGroundForce;
        private float _appliedAirForce;

        private CameraStateData _guestCamera;
        private bool _hasGuestCamera;

        public static WorldSyncController Instance { get; private set; }

        public int WorldSfxCount { get; private set; }
        public int WorldVfxCount { get; private set; }
        public bool HasGuestCamera => _hasGuestCamera;

        public void Initialize(CoopSessionManager session)
        {
            Instance = this;
            _session = session;
            _session.RegisterHandler(PacketType.WorldSfx, OnWorldSfx);
            _session.RegisterHandler(PacketType.WorldVfx, OnWorldVfx);
            _session.RegisterHandler(PacketType.PlayerForces, OnPlayerForces);
            _session.RegisterHandler(PacketType.CameraState, OnCameraState);
            _session.OnSessionEnded += _ => ResetLevel();
        }

        public void ResetLevel()
        {
            _localEffectDepth = 0;
            _localAudioDepth = 0;
            _effectPrefabs.Clear();
            _effectMissesLogged.Clear();
            _effectPrefabsScanned = false;
            _lastSentForces = default(PlayerForcesState);
            _lastForcesHeartbeat = 0f;
            _nextStateSend = 0f;
            _guestForces = default(PlayerForcesState);
            _hasGuestForces = false;
            _appliedHostForces.Clear();
            _appliedGroundForce = 0f;
            _appliedAirForce = 0f;
            _guestCamera = default(CameraStateData);
            _hasGuestCamera = false;
            WorldSfxCount = 0;
            WorldVfxCount = 0;
        }

        private bool IsActiveLevel =>
            _session != null
            && _session.IsActive
            && Level.Current != null
            && EntityTracker.Instance != null
            && EntityTracker.Instance.LevelStarted;

        // ---------------- Filtering ----------------

        public static void PushLocalAudio() => _localAudioDepth++;

        public static void PopLocalAudio()
        {
            if (_localAudioDepth > 0)
            {
                _localAudioDepth--;
            }
        }

        public static bool IsInLocalAudioScope()
        {
            return _localAudioDepth > 0
                || SceneLoader.CurrentlyLoading
                || SyncScope.IsActive(SyncDomain.WorldAudioVfx)
                || SyncScope.IsActive(SyncDomain.PlayerAction)
                || SyncScope.IsActive(SyncDomain.Pause)
                || SyncScope.IsActive(SyncDomain.MapUI)
                || SyncScope.IsActive(SyncDomain.Dialogue);
        }

        public static bool IsLocalPlayerOrUiSfx(string key)
        {
            if (IsInLocalAudioScope())
            {
                return true;
            }
            if (string.IsNullOrEmpty(key))
            {
                return true;
            }
            string k = key.ToLowerInvariant();
            return k.StartsWith("player_")
                || k.StartsWith("sfx_player_")
                || k.StartsWith("weapon_")
                || k.StartsWith("plane_shmup_")
                || k.StartsWith("chalice_")
                || k.StartsWith("charm_")
                || k.StartsWith("level_announcer_")
                || k == "level_bell_intro"
                || k.StartsWith("menu_")
                || k.StartsWith("ui_")
                || k.StartsWith("bgm_");
        }

        public static void PushLocalEffect()
        {
            _localEffectDepth++;
        }

        public static void PopLocalEffect()
        {
            if (_localEffectDepth > 0)
            {
                _localEffectDepth--;
            }
        }

        public static bool IsLocalPlayerOrUiEffect(Effect effect)
        {
            if (_localEffectDepth > 0
                || SyncScope.IsActive(SyncDomain.WorldAudioVfx)
                || SyncScope.IsActive(SyncDomain.PlayerAction))
            {
                return true;
            }
            if (effect == null)
            {
                return true;
            }
            if (effect.GetComponentInParent<AbstractPlayerController>() != null)
            {
                return true;
            }
            for (Type t = effect.GetType(); t != null && t != typeof(Effect); t = t.BaseType)
            {
                string n = t.Name;
                if (n.StartsWith("Weapon", StringComparison.Ordinal)
                    || n.StartsWith("LevelPlayer", StringComparison.Ordinal)
                    || n.StartsWith("PlanePlayer", StringComparison.Ordinal)
                    || n.StartsWith("PlaneWeapon", StringComparison.Ordinal)
                    || n.StartsWith("PlayerSuper", StringComparison.Ordinal)
                    || n.StartsWith("PlaneSuper", StringComparison.Ordinal)
                    || n.StartsWith("AbstractParry", StringComparison.Ordinal)
                    || n.StartsWith("ArcadePlayer", StringComparison.Ordinal)
                    || n.StartsWith("Charm", StringComparison.Ordinal)
                    || n.StartsWith("HealerCharm", StringComparison.Ordinal)
                    || n == "PlaneLevelEffect"
                    || n == "ParryAttackSpark"
                    || n == "MapPlayerDust")
                {
                    return true;
                }
            }
            string goName = effect.gameObject.name.ToLowerInvariant();
            return goName.StartsWith("player")
                || goName.StartsWith("weapon")
                || goName.StartsWith("chalice")
                || goName.StartsWith("charm")
                || goName.StartsWith("parry")
                || goName.StartsWith("plane_weapon")
                || goName.StartsWith("plane_player")
                || goName.StartsWith("shmup")
                || goName.StartsWith("super_");
        }

        // ---------------- Host Send ----------------

        public void HostEmitSfx(
            WorldSfxOp op,
            string key = "",
            int intArg = 0,
            float floatA = 0f,
            float floatB = 0f,
            float floatC = 0f,
            bool requiresKey = true)
        {
            if (!IsActiveLevel || !_session.IsHost)
            {
                return;
            }
            if (requiresKey ? IsLocalPlayerOrUiSfx(key) : IsInLocalAudioScope())
            {
                return;
            }
            WorldSfxCount++;
            PacketWriter w = new PacketWriter(64);
            WorldWire.WriteSfx(w, new WorldSfxMessage
            {
                Op = op,
                Key = key ?? string.Empty,
                IntArg = intArg,
                FloatA = floatA,
                FloatB = floatB,
                FloatC = floatC
            });
            _session.Send(PacketType.WorldSfx, w, SendMode.Reliable);
        }

        public void HostEmitVfx(Effect effect, Vector3 pos, Vector3 scale)
        {
            if (!IsActiveLevel || !_session.IsHost || effect == null || IsLocalPlayerOrUiEffect(effect))
            {
                return;
            }
            WorldVfxCount++;
            PacketWriter w = new PacketWriter(64);
            WorldWire.WriteVfx(w, new WorldVfxMessage
            {
                PrefabKey = EntityTracker.PrefabKey(effect),
                PosX = pos.x,
                PosY = pos.y,
                ScaleX = scale.x,
                ScaleY = scale.y,
                RotZ = effect.transform.eulerAngles.z
            });
            _session.Send(PacketType.WorldVfx, w, SendMode.Unreliable);
        }

        private void LateUpdate()
        {
            if (!IsActiveLevel)
            {
                return;
            }
            if (_session.IsHost)
            {
                if (Time.realtimeSinceStartup >= _nextStateSend)
                {
                    _nextStateSend = Time.realtimeSinceStartup + StateInterval;
                    SendPlayerTwoForcesIfNeeded();
                    SendCameraState();
                }
            }
        }

        private void SendPlayerTwoForcesIfNeeded()
        {
            LevelPlayerController p2 = PlayerManager.GetPlayer(PlayerId.PlayerTwo) as LevelPlayerController;
            if (p2 == null || p2.motor == null || GameAccess.LevelMotorVelocityManager == null)
            {
                return;
            }
            if (!(GameAccess.LevelMotorVelocityManager.GetValue(p2.motor) is LevelPlayerMotor.VelocityManager vm))
            {
                return;
            }

            List<ExternalForceItem> active = new List<ExternalForceItem>();
            if (GameAccess.VelMgrForces?.GetValue(vm) is IList list)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    object f = list[i];
                    if (f == null) continue;
                    bool enabled = GameAccess.ForceEnabled == null || (bool)GameAccess.ForceEnabled.GetValue(f);
                    if (!enabled) continue;
                    bool yAxis = GameAccess.ForceYAxis != null && (bool)GameAccess.ForceYAxis.GetValue(f);
                    float val = GameAccess.ForceValue != null ? (float)GameAccess.ForceValue.GetValue(f) : 0f;
                    if (Mathf.Abs(val) > 0.01f)
                    {
                        active.Add(new ExternalForceItem { YAxis = yAxis, Value = val });
                    }
                }
            }

            PlayerForcesState current = new PlayerForcesState
            {
                GroundForce = vm.GroundForce,
                AirForce = vm.AirForce,
                Forces = active.ToArray()
            };

            bool nonZero = Mathf.Abs(current.GroundForce) > 0.01f || Mathf.Abs(current.AirForce) > 0.01f || current.Forces.Length > 0;
            bool changed = !ForcesEqual(current, _lastSentForces);
            float now = Time.realtimeSinceStartup;
            if (changed || (nonZero && now - _lastForcesHeartbeat >= ForceHeartbeatInterval))
            {
                _lastSentForces = current;
                _lastForcesHeartbeat = now;
                PacketWriter w = new PacketWriter(32);
                WorldWire.WriteForces(w, current);
                _session.Send(PacketType.PlayerForces, w, SendMode.Unreliable);
            }
        }

        private static bool ForcesEqual(PlayerForcesState a, PlayerForcesState b)
        {
            if (Mathf.Abs(a.GroundForce - b.GroundForce) > 0.01f || Mathf.Abs(a.AirForce - b.AirForce) > 0.01f)
            {
                return false;
            }
            int la = a.Forces != null ? a.Forces.Length : 0;
            int lb = b.Forces != null ? b.Forces.Length : 0;
            if (la != lb)
            {
                return false;
            }
            for (int i = 0; i < la; i++)
            {
                if (a.Forces[i].YAxis != b.Forces[i].YAxis || Mathf.Abs(a.Forces[i].Value - b.Forces[i].Value) > 0.01f)
                {
                    return false;
                }
            }
            return true;
        }

        private void SendCameraState()
        {
            CupheadLevelCamera cam = CupheadLevelCamera.Current;
            if (cam == null)
            {
                return;
            }
            Vector3 pos = GameAccess.CameraBasePosition?.GetValue(cam) is Vector3 basePos
                ? basePos
                : cam.transform.position;
            CameraStateData data = new CameraStateData
            {
                PosX = pos.x,
                PosY = pos.y,
                OrthoSize = cam.zoom,
                Locked = cam.cameraLocked,
                AutoScrolling = cam.autoScrolling,
                Left = cam.Left,
                Right = cam.Right,
                Bottom = cam.Bottom,
                Top = cam.Top
            };
            PacketWriter w = new PacketWriter(40);
            WorldWire.WriteCamera(w, data);
            _session.Send(PacketType.CameraState, w, SendMode.Unreliable);
        }

        // ---------------- Guest Receive & Apply ----------------

        private void OnWorldSfx(PacketReader reader)
        {
            WorldSfxMessage msg = WorldWire.ReadSfx(reader);
            if (!IsActiveLevel || _session.IsHost)
            {
                return;
            }
            WorldSfxCount++;
            using (SyncScope.Enter(SyncDomain.WorldAudioVfx))
            {
                switch (msg.Op)
                {
                    case WorldSfxOp.Play:
                        AudioManager.Play(msg.Key);
                        break;
                    case WorldSfxOp.PlayLoop:
                        AudioManager.PlayLoop(msg.Key);
                        break;
                    case WorldSfxOp.Stop:
                        AudioManager.Stop(msg.Key);
                        break;
                    case WorldSfxOp.Pause:
                        AudioManager.Pause(msg.Key);
                        break;
                    case WorldSfxOp.Unpause:
                        AudioManager.Unpaused(msg.Key);
                        break;
                    case WorldSfxOp.StopAll:
                        AudioManager.StopAll();
                        break;
                    case WorldSfxOp.StartBgmAlternate:
                        AudioManager.StartBGMAlternate(msg.IntArg);
                        break;
                    case WorldSfxOp.FadeSfxVolume:
                        AudioManager.FadeSFXVolume(msg.Key, msg.FloatA, msg.FloatB, msg.FloatC);
                        break;
                    case WorldSfxOp.FadeSfxVolumeLinear:
                        AudioManager.FadeSFXVolumeLinear(msg.Key, msg.FloatA, msg.FloatB, msg.FloatC);
                        break;
                    case WorldSfxOp.FadeBgmVolume:
                        AudioManager.FadeBGMVolume(msg.FloatA, msg.FloatB, msg.IntArg != 0);
                        break;
                    case WorldSfxOp.PlayBgm:
                        AudioManager.PlayBGM();
                        break;
                    case WorldSfxOp.StopBgm:
                        AudioManager.StopBGM();
                        break;
                    case WorldSfxOp.PlayBgmPlaylistManually:
                        AudioManager.PlayBGMPlaylistManually(msg.IntArg != 0);
                        break;
                    case WorldSfxOp.ChangeBgmPitch:
                        AudioManager.ChangeBGMPitch(msg.FloatA, msg.FloatB);
                        break;
                    case WorldSfxOp.ChangeSfxPitch:
                        AudioManager.ChangeSFXPitch(msg.Key, msg.FloatA, msg.FloatB);
                        break;
                    case WorldSfxOp.Attenuation:
                        AudioManager.Attenuation(msg.Key, msg.IntArg != 0, msg.FloatA);
                        break;
                    case WorldSfxOp.Pan:
                        AudioManager.Pan(msg.Key, msg.FloatA);
                        break;
                }
            }
        }

        private void OnWorldVfx(PacketReader reader)
        {
            WorldVfxMessage msg = WorldWire.ReadVfx(reader);
            if (!IsActiveLevel || _session.IsHost || string.IsNullOrEmpty(msg.PrefabKey))
            {
                return;
            }
            Effect prefab = FindEffectPrefab(msg.PrefabKey);
            if (prefab == null)
            {
                if (_effectMissesLogged.Add(msg.PrefabKey))
                {
                    _session.Log?.LogWarning("No Effect prefab for world VFX " + msg.PrefabKey);
                }
                return;
            }
            WorldVfxCount++;
            using (SyncScope.Enter(SyncDomain.WorldAudioVfx))
            {
                Effect fx = prefab.Create(new Vector3(msg.PosX, msg.PosY, 0f), new Vector3(msg.ScaleX, msg.ScaleY, 1f));
                if (fx != null)
                {
                    fx.transform.rotation = Quaternion.Euler(0f, 0f, msg.RotZ);
                }
            }
        }

        private Effect FindEffectPrefab(string key)
        {
            if (_effectPrefabs.TryGetValue(key, out Effect cached) && cached != null)
            {
                return cached;
            }
            if (!_effectPrefabsScanned || !_effectPrefabs.ContainsKey(key))
            {
                _effectPrefabsScanned = true;
                Effect[] all = Resources.FindObjectsOfTypeAll<Effect>();
                for (int i = 0; i < all.Length; i++)
                {
                    Effect fx = all[i];
                    if (fx != null && !fx.gameObject.scene.IsValid())
                    {
                        string k = EntityTracker.PrefabKey(fx);
                        bool isRoot = fx.transform.parent == null;
                        if (!_effectPrefabs.TryGetValue(k, out Effect known) || known == null || (isRoot && known.transform.parent != null))
                        {
                            _effectPrefabs[k] = fx;
                        }
                    }
                }
                if (!_effectPrefabs.ContainsKey(key))
                {
                    _effectPrefabs[key] = null;
                }
            }
            _effectPrefabs.TryGetValue(key, out cached);
            return cached;
        }

        private void OnPlayerForces(PacketReader reader)
        {
            PlayerForcesState state = WorldWire.ReadForces(reader);
            if (_session.IsHost)
            {
                return;
            }
            _guestForces = state;
            _hasGuestForces = true;
        }

        public void ApplyGuestExternalForces(LevelPlayerMotor motor)
        {
            if (!_hasGuestForces || !IsActiveLevel || _session.IsHost || motor == null || motor.player == null || motor.player.id != _session.LocalPlayerId)
            {
                return;
            }
            if (!(GameAccess.LevelMotorVelocityManager?.GetValue(motor) is LevelPlayerMotor.VelocityManager vm))
            {
                return;
            }

            if (Mathf.Abs(_guestForces.GroundForce - _appliedGroundForce) > 0.01f || Mathf.Abs(_guestForces.GroundForce) > 0.01f)
            {
                GameAccess.VelMgrGroundForce?.SetValue(vm, _guestForces.GroundForce);
                _appliedGroundForce = _guestForces.GroundForce;
            }
            if (Mathf.Abs(_guestForces.AirForce - _appliedAirForce) > 0.01f || Mathf.Abs(_guestForces.AirForce) > 0.01f)
            {
                GameAccess.VelMgrAirForce?.SetValue(vm, _guestForces.AirForce);
                _appliedAirForce = _guestForces.AirForce;
            }

            for (int i = 0; i < _appliedHostForces.Count; i++)
            {
                motor.RemoveForce(_appliedHostForces[i]);
            }
            _appliedHostForces.Clear();

            if (_guestForces.Forces != null)
            {
                for (int i = 0; i < _guestForces.Forces.Length; i++)
                {
                    ExternalForceItem item = _guestForces.Forces[i];
                    var force = new LevelPlayerMotor.VelocityManager.Force(LevelPlayerMotor.VelocityManager.Force.Type.All, item.Value, item.YAxis);
                    force.enabled = true;
                    motor.AddForce(force);
                    _appliedHostForces.Add(force);
                }
            }
        }

        private void OnCameraState(PacketReader reader)
        {
            CameraStateData cam = WorldWire.ReadCamera(reader);
            if (_session.IsHost)
            {
                return;
            }
            _guestCamera = cam;
            _hasGuestCamera = true;
        }

        public bool ApplyGuestCameraInUpdate(CupheadLevelCamera cam)
        {
            if (!_hasGuestCamera || !IsActiveLevel || _session.IsHost || cam == null)
            {
                return false;
            }

            GameAccess.CameraLocked?.SetValue(cam, _guestCamera.Locked);
            GameAccess.CameraAutoScrolling?.SetValue(cam, _guestCamera.AutoScrolling);
            GameAccess.CameraLeft?.SetValue(cam, _guestCamera.Left);
            GameAccess.CameraRight?.SetValue(cam, _guestCamera.Right);
            GameAccess.CameraBottom?.SetValue(cam, _guestCamera.Bottom);
            GameAccess.CameraTop?.SetValue(cam, _guestCamera.Top);

            Vector3 curPos = GameAccess.CameraBasePosition?.GetValue(cam) is Vector3 basePos
                ? basePos
                : cam.transform.position;
            Vector3 target = new Vector3(_guestCamera.PosX, _guestCamera.PosY, curPos.z);
            float blend = 1f - Mathf.Exp(-25f * Time.unscaledDeltaTime);
            Vector3 next = (target - curPos).sqrMagnitude > 40000f ? target : Vector3.Lerp(curPos, target, blend);

            GameAccess.CameraBasePosition?.SetValue(cam, next);
            GameAccess.CameraTargetPos?.SetValue(cam, target);

            float targetZoom = Mathf.Max(0.1f, _guestCamera.OrthoSize);
            if (Mathf.Abs(cam.zoom - targetZoom) > 0.001f)
            {
                GameAccess.CameraSetZoom?.Invoke(cam, new object[] { targetZoom });
            }

            if (GameAccess.CameraMove != null)
            {
                GameAccess.CameraMove.Invoke(cam, null);
            }
            else
            {
                cam.transform.position = next;
            }
            return true;
        }
    }
}
