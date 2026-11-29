namespace CoopHead.Core.Sync
{
    /// <summary>
    /// Scene epoch (docs/SYNC_CONTRACT.md 4.1). The host starts a new transitionId for every
    /// SceneTransitionExecute; the guest adopts it from that packet. Scene-scoped packets that carry another
    /// id belong to a previous or future scene and are dropped by the packet router, never by gameplay code.
    /// 0 means "no scene yet" (menus before the first transition).
    /// </summary>
    public sealed class TransitionFence
    {
        public uint Current { get; private set; }

        /// <summary>Scene-scoped packets dropped because their transitionId wasn't current.</summary>
        public int Dropped { get; private set; }

        /// <summary>Host: start the next scene and return its id.</summary>
        public uint Next()
        {
            Current++;
            if (Current == 0)
            {
                Current = 1; // skip 0 on wrap-around; it means "no scene"
            }
            return Current;
        }

        /// <summary>Guest: adopt the id carried by the host's SceneTransitionExecute.</summary>
        public void Adopt(uint transitionId)
        {
            Current = transitionId;
        }

        /// <summary>True when a packet belongs to the current scene; counts it as dropped otherwise.</summary>
        public bool Accept(uint transitionId)
        {
            if (transitionId == Current)
            {
                return true;
            }
            Dropped++;
            return false;
        }

        /// <summary>Session start/teardown.</summary>
        public void Reset()
        {
            Current = 0;
            Dropped = 0;
        }
    }
}
