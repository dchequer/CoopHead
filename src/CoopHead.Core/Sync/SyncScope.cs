using System;

namespace CoopHead.Core.Sync
{
    /// <summary>Areas where applying a partner's change must not echo it back (docs/SYNC_CONTRACT.md section 9).</summary>
    public enum SyncDomain
    {
        Scene = 0,
        Pause,
        MapUI,
        Dialogue,
        PlayerAction,
        EquipReplay,
        AuthoritativeDamage,
        AuthoritativeOutcome,
        SaveMutation,
        /// <summary>Host running a world trigger the guest requested (WorldTriggerRequest, packet 16).</summary>
        WorldTrigger,
        /// <summary>Player, UI, or host-forwarded world SFX/VFX that must play locally and not be muted or echoed.</summary>
        WorldAudioVfx
    }

    /// <summary>
    /// One re-entrancy guard replacing the v0.1 static flags (IsApplyingRemoteAction, IsApplyingRemoteDialogue...).
    /// <code>using (SyncScope.Enter(SyncDomain.Dialogue)) { Dialoguer.ContinueDialogue(); }</code>
    /// Patches then skip re-broadcasting while <see cref="IsActive"/> is true. Depth is counted, so nested
    /// scopes are safe, and leaving the <c>using</c> block always restores it, even when the body throws.
    /// Unity calls these on the main thread only.
    /// </summary>
    public static class SyncScope
    {
        private static readonly int[] Depth = new int[Enum.GetValues(typeof(SyncDomain)).Length];

        public static bool IsActive(SyncDomain domain)
        {
            return Depth[(int)domain] > 0;
        }

        public static Handle Enter(SyncDomain domain)
        {
            Depth[(int)domain]++;
            return new Handle(domain);
        }

        /// <summary>Session teardown: drop any scope left open by an interrupted coroutine.</summary>
        public static void ResetAll()
        {
            Array.Clear(Depth, 0, Depth.Length);
        }

        public sealed class Handle : IDisposable
        {
            private readonly SyncDomain _domain;
            private bool _disposed;

            internal Handle(SyncDomain domain)
            {
                _domain = domain;
            }

            public void Dispose()
            {
                if (_disposed)
                {
                    return;
                }
                _disposed = true;
                if (Depth[(int)_domain] > 0)
                {
                    Depth[(int)_domain]--;
                }
            }
        }
    }
}
