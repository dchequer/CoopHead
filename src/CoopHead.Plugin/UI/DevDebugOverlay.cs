using System;
using System.Text;
using CoopHead.Core.Net;
using CoopHead.Plugin.Session;
using CoopHead.Plugin.Sync;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace CoopHead.Plugin.UI
{
    /// <summary>
    /// Developer-only sync debug view (not exposed in the launcher or the F9 panel).
    /// Enable with BepInEx\config\com.coophead.mod.cfg → [Debug] DevOverlay = true, or launch with --coop-debug
    /// (Twin Test). F10 shows/hides it, Ctrl+F10 writes the current table to LogOutput.log.
    ///
    /// While visible it asks the partner for a sample 4x per second; the partner always answers (its own view
    /// may be off), so only one developer needs it enabled. Compares both PCs side by side: level clock,
    /// frames, FPS, boss phase/HP, RNG state, projectile/enemy counts, and where each sees the other player.
    /// </summary>
    public sealed class DevDebugOverlay : MonoBehaviour
    {
        private const float SampleInterval = 0.25f;
        private const byte FlagWantReply = 1;

        private struct Sample
        {
            public string Scene;
            public float LevelClock;
            public int LevelFrames;
            public float Fps;
            public bool HasBoss;
            public int BossState;
            public float BossHp;
            public uint RngHash;
            public int Projectiles;
            public int Enemies;
            public Vector2 SelfPos;
            public Vector2 PartnerSeenPos;
            public bool HasSelf;
            public bool HasPartner;
            // Phase 5b entity registry and target/hit diagnostics
            public int SceneEntities;
            public uint SceneHash;
            public int Bosses;
            public int Spawned;
            public int LiveSpawned;
            public uint SpawnHash;
            public int IdCollisions;
            public int Targets;
            public int TargetUnderflows;
            public int TargetSkipped;
            public int HitFallbacks;
            public int HitMisses;
            // Phase 5c replication
            public int Inert;
            public int MirrorMisses;
            public int HazardHits;
            public int HitsByNetId;
            public int PatternSteps;
            public int PatternUsed;
            public int PatternAhead;
        }

        public static bool Enabled { get; set; }

        private CoopSessionManager _session;
        private bool _visible;
        private float _nextSample;
        private float _nextReplyAllowed;
        private int _frameAtLoad;
        private float _fps = 60f;

        private Sample _local;
        private Sample _remote;
        private bool _hasRemote;
        private float _remoteReceivedAt;
        private float _phaseMismatchSince = -1f;
        private GUIStyle _box;
        private GUIStyle _label;

        public void Initialize(CoopSessionManager session)
        {
            _session = session;
            // Always answer requests, even with the view disabled here, so one developer is enough.
            _session.RegisterHandler(PacketType.DebugStats, OnDebugStats);
            SceneManager.sceneLoaded += (s, m) =>
            {
                _frameAtLoad = Time.frameCount;
                _hasRemote = false;
                _phaseMismatchSince = -1f;
            };
        }

        private void Update()
        {
            float dt = Time.unscaledDeltaTime;
            if (dt > 0f)
            {
                _fps = Mathf.Lerp(_fps, 1f / dt, 0.05f);
            }
            if (!Enabled)
            {
                return;
            }

            bool ctrl = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
            if (Input.GetKeyDown(KeyCode.F10))
            {
                if (ctrl)
                {
                    DumpToLog();
                }
                else
                {
                    _visible = !_visible;
                }
            }

            if (_visible && _session != null && _session.IsActive && Time.realtimeSinceStartup >= _nextSample)
            {
                _nextSample = Time.realtimeSinceStartup + SampleInterval;
                _local = Capture();
                Send(_local, FlagWantReply);
                TrackDesync();
            }
        }

        private Sample Capture()
        {
            Sample s = new Sample
            {
                Scene = SceneLoader.SceneName ?? string.Empty,
                LevelClock = Time.timeSinceLevelLoad,
                LevelFrames = Time.frameCount - _frameAtLoad,
                Fps = _fps
            };

            s.HasBoss = Level.Current != null && LevelSyncController.TryGetBossState(out s.BossState, out s.BossHp);
            s.RngHash = HashRandomState();

            if (Level.Current != null)
            {
                s.Projectiles = CountActive(FindObjectsOfType<AbstractProjectile>());
                DamageReceiver[] receivers = FindObjectsOfType<DamageReceiver>();
                for (int i = 0; i < receivers.Length; i++)
                {
                    DamageReceiver r = receivers[i];
                    if (r != null && r.enabled && r.gameObject.activeInHierarchy && r.type == DamageReceiver.Type.Enemy)
                    {
                        s.Enemies++;
                    }
                }

                AbstractPlayerController self = PlayerManager.GetPlayer(_session.LocalPlayerId);
                AbstractPlayerController partner = PlayerManager.GetPlayer(_session.RemotePlayerId);
                s.HasSelf = self != null && !self.IsDead;
                s.HasPartner = partner != null && !partner.IsDead;
                if (s.HasSelf)
                {
                    s.SelfPos = self.transform.position;
                }
                if (s.HasPartner)
                {
                    s.PartnerSeenPos = partner.transform.position;
                }
            }

            EntityTracker tracker = EntityTracker.Instance;
            if (tracker != null)
            {
                var reg = tracker.Registry;
                s.SceneEntities = reg.SceneCount;
                s.SceneHash = reg.SceneHash;
                s.Bosses = reg.BossCount;
                s.Spawned = reg.TotalSpawned;
                s.LiveSpawned = reg.LiveSpawned;
                s.SpawnHash = reg.SpawnOrderHash;
                s.IdCollisions = reg.Collisions;
            }
            s.Targets = LevelSyncController.TargetsSentOrUsed;
            s.TargetUnderflows = LevelSyncController.TargetQueue.Underflows;
            s.TargetSkipped = LevelSyncController.TargetQueue.Skipped;
            s.HitFallbacks = LevelSyncController.HitLookups.Fallback;
            s.HitMisses = LevelSyncController.HitLookups.Missed;
            s.HitsByNetId = LevelSyncController.HitLookups.ByNetId;
            s.PatternSteps = PatternSync.HostSteps;
            s.PatternUsed = PatternSync.UsedHost;
            s.PatternAhead = PatternSync.RanAhead;
            EntityReplicator rep = EntityReplicator.Instance;
            if (rep != null)
            {
                s.Inert = rep.InertTotal;
                s.MirrorMisses = rep.MirrorMisses;
                s.HazardHits = rep.GuestHazardHits;
            }
            return s;
        }

        private static int CountActive(Component[] items)
        {
            int n = 0;
            for (int i = 0; i < items.Length; i++)
            {
                if (items[i] != null && items[i].gameObject.activeInHierarchy)
                {
                    n++;
                }
            }
            return n;
        }

        /// <summary>FNV-1a of UnityEngine.Random's internal state; equal hashes = both PCs will roll the same numbers.</summary>
        private static uint HashRandomState()
        {
            string json = JsonUtility.ToJson(UnityEngine.Random.state);
            if (string.IsNullOrEmpty(json) || json == "{}")
            {
                return 0;
            }
            uint h = 2166136261;
            for (int i = 0; i < json.Length; i++)
            {
                h ^= json[i];
                h *= 16777619;
            }
            return h;
        }

        private void Send(Sample s, byte flags)
        {
            PacketWriter w = new PacketWriter(160);
            w.WriteByte(flags);
            w.WriteString(s.Scene);
            w.WriteSingle(s.LevelClock);
            w.WriteInt32(s.LevelFrames);
            w.WriteSingle(s.Fps);
            w.WriteBool(s.HasBoss);
            w.WriteInt32(s.BossState);
            w.WriteSingle(s.BossHp);
            w.WriteUInt32(s.RngHash);
            w.WriteInt32(s.Projectiles);
            w.WriteInt32(s.Enemies);
            w.WriteBool(s.HasSelf);
            w.WriteSingle(s.SelfPos.x);
            w.WriteSingle(s.SelfPos.y);
            w.WriteBool(s.HasPartner);
            w.WriteSingle(s.PartnerSeenPos.x);
            w.WriteSingle(s.PartnerSeenPos.y);
            w.WriteInt32(s.SceneEntities);
            w.WriteUInt32(s.SceneHash);
            w.WriteInt32(s.Bosses);
            w.WriteInt32(s.Spawned);
            w.WriteInt32(s.LiveSpawned);
            w.WriteUInt32(s.SpawnHash);
            w.WriteInt32(s.IdCollisions);
            w.WriteInt32(s.Targets);
            w.WriteInt32(s.TargetUnderflows);
            w.WriteInt32(s.TargetSkipped);
            w.WriteInt32(s.HitFallbacks);
            w.WriteInt32(s.HitMisses);
            w.WriteInt32(s.Inert);
            w.WriteInt32(s.MirrorMisses);
            w.WriteInt32(s.HazardHits);
            w.WriteInt32(s.HitsByNetId);
            w.WriteInt32(s.PatternSteps);
            w.WriteInt32(s.PatternUsed);
            w.WriteInt32(s.PatternAhead);
            _session.Send(PacketType.DebugStats, w, SendMode.Unreliable);
        }

        private void OnDebugStats(PacketReader reader)
        {
            byte flags = reader.ReadByte();
            Sample s = new Sample
            {
                Scene = reader.ReadString() ?? string.Empty,
                LevelClock = reader.ReadSingle(),
                LevelFrames = reader.ReadInt32(),
                Fps = reader.ReadSingle(),
                HasBoss = reader.ReadBool(),
                BossState = reader.ReadInt32(),
                BossHp = reader.ReadSingle(),
                RngHash = reader.ReadUInt32(),
                Projectiles = reader.ReadInt32(),
                Enemies = reader.ReadInt32()
            };
            s.HasSelf = reader.ReadBool();
            s.SelfPos = new Vector2(reader.ReadSingle(), reader.ReadSingle());
            s.HasPartner = reader.ReadBool();
            s.PartnerSeenPos = new Vector2(reader.ReadSingle(), reader.ReadSingle());
            s.SceneEntities = reader.ReadInt32();
            s.SceneHash = reader.ReadUInt32();
            s.Bosses = reader.ReadInt32();
            s.Spawned = reader.ReadInt32();
            s.LiveSpawned = reader.ReadInt32();
            s.SpawnHash = reader.ReadUInt32();
            s.IdCollisions = reader.ReadInt32();
            s.Targets = reader.ReadInt32();
            s.TargetUnderflows = reader.ReadInt32();
            s.TargetSkipped = reader.ReadInt32();
            s.HitFallbacks = reader.ReadInt32();
            s.HitMisses = reader.ReadInt32();
            s.Inert = reader.ReadInt32();
            s.MirrorMisses = reader.ReadInt32();
            s.HazardHits = reader.ReadInt32();
            s.HitsByNetId = reader.ReadInt32();
            s.PatternSteps = reader.ReadInt32();
            s.PatternUsed = reader.ReadInt32();
            s.PatternAhead = reader.ReadInt32();

            _remote = s;
            _hasRemote = true;
            _remoteReceivedAt = Time.realtimeSinceStartup;

            if ((flags & FlagWantReply) != 0 && Time.realtimeSinceStartup >= _nextReplyAllowed)
            {
                _nextReplyAllowed = Time.realtimeSinceStartup + 0.2f;
                Send(Capture(), 0);
            }
        }

        /// <summary>Partner's level clock extrapolated to now (one-way latency ≈ ping / 2).</summary>
        private float RemoteClockNow()
        {
            float oneWay = (_session != null ? _session.PingMs : 0) / 2000f;
            return _remote.LevelClock + (Time.realtimeSinceStartup - _remoteReceivedAt) + oneWay;
        }

        private bool SameScene => _hasRemote && string.Equals(_local.Scene, _remote.Scene, StringComparison.OrdinalIgnoreCase);

        private void TrackDesync()
        {
            if (!SameScene || !_local.HasBoss || !_remote.HasBoss)
            {
                return;
            }
            if (_local.BossState != _remote.BossState)
            {
                if (_phaseMismatchSince < 0f)
                {
                    _phaseMismatchSince = _local.LevelClock;
                    _session.Log?.LogWarning("[DevDebug] Boss phase differs at level time " + _local.LevelClock.ToString("F1")
                        + " s: here " + _local.BossState + ", partner " + _remote.BossState + ".");
                }
            }
            else
            {
                _phaseMismatchSince = -1f;
            }
        }

        private struct Row
        {
            public string Name, Here, Partner, Diff;
            public bool Bad;
        }

        private void OnGUI()
        {
            if (!Enabled || !_visible)
            {
                return;
            }
            if (_box == null)
            {
                _box = new GUIStyle(GUI.skin.box) { alignment = TextAnchor.UpperLeft, padding = new RectOffset(8, 8, 6, 6) };
                _box.normal.background = MakeTexture(new Color(0f, 0f, 0f, 0.82f));
                _label = new GUIStyle(GUI.skin.label) { fontSize = 12, richText = true, wordWrap = false, margin = new RectOffset(0, 0, 0, 0) };
                _label.normal.textColor = Color.white;
            }

            const float width = 460f;
            GUILayout.BeginArea(new Rect(Screen.width - width - 10f, 40f, width, Screen.height - 50f));
            GUILayout.BeginVertical(_box);
            GUILayout.Label(Header(rich: true), _label);
            string status = Status();
            if (status != null)
            {
                GUILayout.Label(status, _label);
            }
            else
            {
                DrawRow(new Row { Name = "", Here = "<b>HERE</b>", Partner = "<b>PARTNER</b>", Diff = "<b>DIFF</b>" });
                foreach (Row r in BuildRows())
                {
                    DrawRow(r);
                }
                GUILayout.Label(Footer(), _label);
            }
            GUILayout.EndVertical();
            GUILayout.EndArea();
        }

        private void DrawRow(Row r)
        {
            string open = r.Bad ? "<color=#FF6B5B>" : string.Empty;
            string close = r.Bad ? "</color>" : string.Empty;
            GUILayout.BeginHorizontal();
            GUILayout.Label(open + r.Name + close, _label, GUILayout.Width(120f));
            GUILayout.Label(open + r.Here + close, _label, GUILayout.Width(110f));
            GUILayout.Label(open + r.Partner + close, _label, GUILayout.Width(110f));
            GUILayout.Label(open + r.Diff + close, _label);
            GUILayout.EndHorizontal();
        }

        private string Header(bool rich)
        {
            string role = _session == null ? "-" : (_session.IsHost ? "HOST" : "GUEST");
            string title = rich ? "<b>CoopHead dev debug</b>" : "CoopHead dev debug";
            return title + "  (" + role + ", ping " + (_session != null ? _session.PingMs : 0) + " ms, F10 hide, Ctrl+F10 log)";
        }

        /// <summary>Null when the comparison table can be shown.</summary>
        private string Status()
        {
            if (_session == null || !_session.IsActive)
            {
                return "Not connected.";
            }
            return _hasRemote ? null : "Waiting for partner sample...";
        }

        private string Footer()
        {
            float age = Time.realtimeSinceStartup - _remoteReceivedAt;
            return "Sample age " + (age * 1000f).ToString("F0") + " ms. Counts/RNG are sampled at slightly different moments.";
        }

        private System.Collections.Generic.List<Row> BuildRows()
        {
            var rows = new System.Collections.Generic.List<Row>();
            rows.Add(new Row { Name = "Scene", Here = _local.Scene, Partner = _remote.Scene, Diff = SameScene ? "" : "DIFFERENT", Bad = !SameScene });
            if (SameScene)
            {
                float remoteNow = RemoteClockNow();
                float clockDiff = _local.LevelClock - remoteNow;
                rows.Add(new Row
                {
                    Name = "Level clock",
                    Here = _local.LevelClock.ToString("F2") + " s",
                    Partner = remoteNow.ToString("F2") + " s",
                    Diff = (clockDiff >= 0 ? "+" : "") + (clockDiff * 1000f).ToString("F0") + " ms",
                    Bad = Mathf.Abs(clockDiff) > 0.25f
                });
            }
            rows.Add(new Row { Name = "Frames", Here = _local.LevelFrames.ToString(), Partner = _remote.LevelFrames.ToString(), Diff = (_local.LevelFrames - _remote.LevelFrames).ToString() });
            rows.Add(new Row { Name = "FPS", Here = _local.Fps.ToString("F0"), Partner = _remote.Fps.ToString("F0"), Bad = Mathf.Abs(_local.Fps - _remote.Fps) > 10f });

            if (_local.HasBoss || _remote.HasBoss)
            {
                bool phaseDiff = _local.BossState != _remote.BossState;
                rows.Add(new Row
                {
                    Name = "Boss phase",
                    Here = _local.BossState.ToString(),
                    Partner = _remote.BossState.ToString(),
                    Diff = phaseDiff && _phaseMismatchSince >= 0f ? "since " + _phaseMismatchSince.ToString("F1") + " s" : "",
                    Bad = phaseDiff
                });
                float hpDiff = _local.BossHp - _remote.BossHp;
                rows.Add(new Row
                {
                    Name = "Boss HP",
                    Here = _local.BossHp.ToString("F1"),
                    Partner = _remote.BossHp.ToString("F1"),
                    Diff = hpDiff.ToString("F1"),
                    Bad = Mathf.Abs(hpDiff) > Mathf.Max(5f, _remote.BossHp * 0.03f)
                });
            }

            bool rngDiff = _local.RngHash != _remote.RngHash;
            rows.Add(new Row { Name = "RNG state", Here = _local.RngHash.ToString("X8"), Partner = _remote.RngHash.ToString("X8"), Diff = rngDiff ? "diverged" : "same", Bad = rngDiff });
            rows.Add(new Row { Name = "Projectiles", Here = _local.Projectiles.ToString(), Partner = _remote.Projectiles.ToString(), Diff = (_local.Projectiles - _remote.Projectiles).ToString(), Bad = _local.Projectiles != _remote.Projectiles });
            rows.Add(new Row { Name = "Enemy hitboxes", Here = _local.Enemies.ToString(), Partner = _remote.Enemies.ToString(), Diff = (_local.Enemies - _remote.Enemies).ToString(), Bad = _local.Enemies != _remote.Enemies });

            // Entity ids. Scene ids must match. Since 5c the guest's "Spawned" are mirrors of the host's spawns,
            // so count and order should match too; a difference means a spawn or destroy was missed.
            bool sceneDiff = _local.SceneHash != _remote.SceneHash || _local.SceneEntities != _remote.SceneEntities;
            rows.Add(new Row { Name = "Scene ids", Here = _local.SceneEntities + " " + _local.SceneHash.ToString("X8"), Partner = _remote.SceneEntities + " " + _remote.SceneHash.ToString("X8"), Diff = sceneDiff ? "DIFFERENT" : "same", Bad = sceneDiff });
            rows.Add(new Row { Name = "Spawned bosses", Here = _local.Bosses.ToString(), Partner = _remote.Bosses.ToString(), Diff = (_local.Bosses - _remote.Bosses).ToString(), Bad = _local.Bosses != _remote.Bosses });
            bool spawnOrderDiff = _local.SpawnHash != _remote.SpawnHash;
            rows.Add(new Row { Name = "Spawned (total)", Here = _local.Spawned.ToString(), Partner = _remote.Spawned.ToString(), Diff = (_local.Spawned - _remote.Spawned) + (spawnOrderDiff ? ", order diverged" : ", same order"), Bad = spawnOrderDiff });
            rows.Add(new Row { Name = "Spawned (live)", Here = _local.LiveSpawned.ToString(), Partner = _remote.LiveSpawned.ToString(), Diff = (_local.LiveSpawned - _remote.LiveSpawned).ToString() });
            if (_local.IdCollisions > 0 || _remote.IdCollisions > 0)
            {
                rows.Add(new Row { Name = "Id collisions", Here = _local.IdCollisions.ToString(), Partner = _remote.IdCollisions.ToString(), Bad = true });
            }
            Sample guest = _session.IsHost ? _remote : _local;
            bool targetGaps = guest.TargetUnderflows > 0 || guest.TargetSkipped > 0;
            rows.Add(new Row { Name = "Boss targets", Here = _local.Targets.ToString(), Partner = _remote.Targets.ToString(), Diff = "guest: " + guest.TargetUnderflows + " missing, " + guest.TargetSkipped + " unused", Bad = targetGaps });
            rows.Add(new Row { Name = "Hit lookup", Here = _local.HitFallbacks + " fb / " + _local.HitMisses + " miss", Partner = _remote.HitFallbacks + " fb / " + _remote.HitMisses + " miss", Bad = _local.HitMisses > 0 || _remote.HitMisses > 0 });
            rows.Add(new Row { Name = "Hits by netId", Here = _local.HitsByNetId.ToString(), Partner = _remote.HitsByNetId.ToString() });
            Sample hostSample = _session.IsHost ? _local : _remote;
            rows.Add(new Row { Name = "Boss patterns", Here = "host " + hostSample.PatternSteps, Partner = "guest used " + guest.PatternUsed, Diff = guest.PatternAhead + " ahead", Bad = hostSample.PatternSteps > 0 && guest.PatternUsed + guest.PatternAhead < hostSample.PatternSteps - 2 });
            rows.Add(new Row { Name = "Guest puppets", Here = guest.Inert + " inert", Diff = guest.MirrorMisses + " no prefab, " + guest.HazardHits + " hits sent", Bad = guest.MirrorMisses > 0 });

            // Alive/dead must agree: a partner counted alive here while dead there moves the camera (Run & Gun walls).
            bool aliveDiff = _local.HasPartner != _remote.HasSelf || _remote.HasPartner != _local.HasSelf;
            rows.Add(new Row { Name = "Alive (me/partner)", Here = (_local.HasSelf ? "yes" : "dead") + " / " + (_local.HasPartner ? "yes" : "dead"), Partner = (_remote.HasPartner ? "yes" : "dead") + " / " + (_remote.HasSelf ? "yes" : "dead"), Diff = aliveDiff ? "DIFFERENT" : "same", Bad = aliveDiff });

            // Where I draw my partner vs where my partner really is, and the other way around.
            if (_local.HasPartner && _remote.HasSelf)
            {
                float err = Vector2.Distance(_local.PartnerSeenPos, _remote.SelfPos);
                rows.Add(new Row { Name = "Partner pos err", Diff = err.ToString("F0") + " px", Bad = err > 60f });
            }
            if (_remote.HasPartner && _local.HasSelf)
            {
                float err = Vector2.Distance(_remote.PartnerSeenPos, _local.SelfPos);
                rows.Add(new Row { Name = "My pos on theirs", Diff = err.ToString("F0") + " px", Bad = err > 60f });
            }
            return rows;
        }

        /// <summary>Plain-text version of the table for LogOutput.log.</summary>
        private string BuildTable()
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine(Header(rich: false));
            string status = Status();
            if (status != null)
            {
                return sb.Append(status).ToString();
            }
            sb.AppendLine(Pad("", 18) + Pad("HERE", 18) + Pad("PARTNER", 18) + "DIFF");
            foreach (Row r in BuildRows())
            {
                sb.AppendLine(Pad(r.Name, 18) + Pad(r.Here, 18) + Pad(r.Partner, 18) + r.Diff + (r.Bad ? "   <-- MISMATCH" : ""));
            }
            return sb.Append(Footer()).ToString();
        }

        private static string Pad(string s, int n)
        {
            s = s ?? string.Empty;
            return s.Length >= n ? s.Substring(0, n - 1) + " " : s + new string(' ', n - s.Length);
        }


        private void DumpToLog()
        {
            if (_session == null)
            {
                return;
            }
            if (_session.IsActive)
            {
                _local = Capture();
            }
            _session.Log?.LogInfo("[DevDebug] snapshot\n" + BuildTable());
        }

        private static Texture2D MakeTexture(Color color)
        {
            Texture2D tex = new Texture2D(1, 1) { hideFlags = HideFlags.HideAndDontSave };
            tex.SetPixel(0, 0, color);
            tex.Apply();
            return tex;
        }
    }
}
