using System;
using System.Reflection;
using CoopHead.Core.Net;
using CoopHead.Core.Sync;
using CoopHead.Plugin.Session;
using HarmonyLib;

namespace CoopHead.Plugin.Sync
{
    /// <summary>
    /// Boss attack pattern sync (docs/SYNC_AUDIT.md): the guest's puppet boss performs the host's attacks.
    ///
    /// Every boss picks its next attack with AbstractLevelState&lt;PATTERN, STATES&gt;.NextPattern. The host sends
    /// each step (BossPattern, packet 38): phase, sequence, the pattern list and index, and the attack. The
    /// guest's NextPattern returns the host's attack, so effects its own scripts drive (fan wind, magnets,
    /// conveyor floors, phase transitions, camera moves, sounds) happen in the same attack as on the host.
    ///
    /// AbstractLevelState is generic with enum arguments, so each boss has its own closed type; all of them
    /// are patched at startup through the closed PatternHooks&lt;P, S&gt; class.
    /// </summary>
    public static class PatternSync
    {
        private static readonly BossPatternQueue Queue = new BossPatternQueue();
        private static CoopSessionManager _session;
        private static uint _hostSeq;

        public static int UsedHost => Queue.UsedHost;
        public static int RanAhead => Queue.RanAhead;
        public static int HostSteps => (int)_hostSeq;

        public static void Initialize(CoopSessionManager session, Harmony harmony)
        {
            _session = session;
            _session.RegisterHandler(PacketType.BossPattern, OnBossPattern);
            PatchAllStates(harmony);
        }

        /// <summary>Level.Awake.</summary>
        public static void ResetLevel()
        {
            _hostSeq = 0;
            Queue.Reset(_session != null ? _session.Fence.Current : 0);
        }

        internal static bool IsHost => _session != null && _session.IsActive && _session.IsHost;
        internal static bool IsGuest => _session != null && _session.IsActive && !_session.IsHost;

        private static int CurrentStateIndex() => LevelSyncController.TryGetBossState(out int s, out float _) ? s : 0;

        internal static void HostStepped(int patternIndex, int pattern, int[] patterns)
        {
            PacketWriter w = new PacketWriter(32 + patterns.Length * 4);
            w.WriteInt32(CurrentStateIndex());
            w.WriteUInt32(++_hostSeq);
            w.WriteInt32(patternIndex);
            w.WriteInt32(pattern);
            w.WriteUInt16((ushort)patterns.Length);
            for (int i = 0; i < patterns.Length; i++)
            {
                w.WriteInt32(patterns[i]);
            }
            _session.Send(PacketType.BossPattern, w, SendMode.Reliable);
        }

        internal static PatternDecision GuestNext(out HostPattern entry)
        {
            return Queue.Next(_session.Fence.Current, CurrentStateIndex(), out entry);
        }

        private static void OnBossPattern(PacketReader reader)
        {
            HostPattern p = new HostPattern
            {
                StateIndex = reader.ReadInt32(),
                Seq = reader.ReadUInt32(),
                PatternIndex = reader.ReadInt32(),
                Pattern = reader.ReadInt32()
            };
            int count = reader.ReadUInt16();
            p.Patterns = new int[count];
            for (int i = 0; i < count; i++)
            {
                p.Patterns[i] = reader.ReadInt32();
            }
            if (IsGuest)
            {
                Queue.Enqueue(_session.Fence.Current, p);
            }
        }

        private static void PatchAllStates(Harmony harmony)
        {
            int patched = 0;
            foreach (Type nested in typeof(LevelProperties).GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic))
            {
                foreach (Type candidate in nested.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic))
                {
                    Type closed = FindAbstractLevelState(candidate);
                    if (closed == null)
                    {
                        continue;
                    }
                    try
                    {
                        Type[] args = closed.GetGenericArguments();
                        Type hooks = typeof(PatternHooks<,>).MakeGenericType(args);
                        MethodInfo getter = closed.GetProperty("NextPattern").GetGetMethod();
                        if (PatternHooks.Patched.Add(getter))
                        {
                            harmony.Patch(getter,
                                prefix: new HarmonyMethod(hooks.GetMethod("Prefix", BindingFlags.Static | BindingFlags.NonPublic)),
                                postfix: new HarmonyMethod(hooks.GetMethod("Postfix", BindingFlags.Static | BindingFlags.NonPublic)));
                            patched++;
                        }
                    }
                    catch (Exception ex)
                    {
                        _session?.Log?.LogWarning("Pattern sync: could not patch " + nested.Name + ": " + ex.Message);
                    }
                }
            }
            _session?.Log?.LogInfo("Pattern sync: patched NextPattern for " + patched + " bosses.");
        }

        private static Type FindAbstractLevelState(Type t)
        {
            for (; t != null; t = t.BaseType)
            {
                if (t.IsGenericType && !t.IsGenericTypeDefinition && t.GetGenericTypeDefinition() == typeof(AbstractLevelState<,>))
                {
                    return t;
                }
            }
            return null;
        }
    }

    internal static class PatternHooks
    {
        public static readonly System.Collections.Generic.HashSet<MethodInfo> Patched = new System.Collections.Generic.HashSet<MethodInfo>();
    }

    /// <summary>NextPattern hooks for one boss (P = its Pattern enum, S = its States enum).</summary>
    internal static class PatternHooks<P, S>
    {
        private static readonly FieldInfo PatternIndexField = AccessTools.Field(typeof(AbstractLevelState<P, S>), "patternIndex");
        private static readonly FieldInfo PatternsField = AccessTools.Field(typeof(AbstractLevelState<P, S>), "patterns");

        // Guest: take the host's attack (or align to the host's list and step once).
        private static bool Prefix(AbstractLevelState<P, S> __instance, ref P __result)
        {
            if (!PatternSync.IsGuest || !typeof(P).IsEnum)
            {
                return true;
            }
            PatternDecision d = PatternSync.GuestNext(out HostPattern host);
            if (d == PatternDecision.Own)
            {
                return true;
            }
            Align(__instance, host);
            if (d == PatternDecision.AlignToLatest)
            {
                return true; // the original steps from the host's last index to the host's next attack
            }
            __result = ToPattern(host.Pattern);
            return false;
        }

        // Host: report the step.
        private static void Postfix(AbstractLevelState<P, S> __instance, P __result)
        {
            if (!PatternSync.IsHost || __instance == null || PatternsField == null || PatternIndexField == null)
            {
                return;
            }
            P[] list = PatternsField.GetValue(__instance) as P[];
            int[] ints = new int[list != null ? list.Length : 0];
            for (int i = 0; i < ints.Length; i++)
            {
                ints[i] = Convert.ToInt32(list[i]);
            }
            PatternSync.HostStepped((int)PatternIndexField.GetValue(__instance), Convert.ToInt32(__result), ints);
        }

        private static void Align(AbstractLevelState<P, S> state, HostPattern host)
        {
            if (PatternsField != null && host.Patterns != null && host.Patterns.Length > 0)
            {
                P[] list = new P[host.Patterns.Length];
                for (int i = 0; i < list.Length; i++)
                {
                    list[i] = ToPattern(host.Patterns[i]);
                }
                PatternsField.SetValue(state, list);
            }
            PatternIndexField?.SetValue(state, host.PatternIndex);
        }

        private static P ToPattern(int value) => (P)Enum.ToObject(typeof(P), value);
    }
}
