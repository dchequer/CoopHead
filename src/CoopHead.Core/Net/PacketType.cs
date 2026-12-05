namespace CoopHead.Core.Net
{
    public static class CoopProtocol
    {
        // v2: per-player shop wallets + ShopSelection packet.
        // v3: DialogueAction carries a line counter; SharedConfirm packet (win screen A for both players).
        // v4: LevelStartSync barrier, equip-card input replay and level door forwarding (PlayerActionEvent 202/203).
        // v5 (docs/SYNC_CONTRACT.md): transitionId fencing, typed UI intents (WorldTriggerRequest, EquipCardInput,
        //     ShopSelection.Exit), host-authoritative entities (EntitySpawnDestroy, EntityStateBatch, GuestHazardHit).
        //     Existing v4 packet IDs are kept so logs stay comparable.
        // v6-v10: Puppet-mode replication + BossPattern + ScoreContribution.
        // v11 (Thin-Guest): Drop puppet AI (BossPattern/BossTargetSelected), add ObjectPool lifecycle,
        //     EntityState.Active, WorldSfx (50), WorldVfx (51), PlayerForces (52), CameraState (53), and rename
        //     22/29 to SceneReady/SceneGo while keeping wire IDs.
        // v12: Dynamic EntityState Parryable + SpriteRenderer (FlipX/FlipY/SpriteHidden), non-collidable
        //     AbstractMonoBehaviour spawns, and dirty child transform/sprite states.
        // v13: WorldSfx FadeSfxVolume/FadeSfxVolumeLinear with fade parameters.
        // v14: WorldSfx BGM, pitch, attenuation, and pan ops.
        // v15: Multi-layer EntityState Animator layers and child Collider2D state.
        public const ushort Version = 15;
        public const int MaxSaveChunkBytes = 16384;
    }

    public enum SendMode : byte
    {
        Reliable = 0,
        Unreliable = 1
    }

    public enum PacketType : byte
    {
        Handshake = 1,
        HandshakeAck = 2,
        Ping = 3,
        Pong = 4,
        Disconnect = 5,

        SaveSnapshotChunk = 10,
        SaveSnapshotComplete = 11,
        LoadoutChanged = 12,
        ShopPurchase = 13,
        CoinCollected = 14,
        ShopSelection = 15,
        WorldTriggerRequest = 16,

        SceneTransitionRequest = 20,
        SceneTransitionExecute = 21,
        SceneReady = 22,
        PauseStateChanged = 23,
        EquipStateChanged = 24,
        MapInteractiveActivated = 25,
        MapStartUIAction = 26,
        DialogueAction = 27,
        SharedConfirm = 28,
        SceneGo = 29,

        PlayerSnapshot = 30,
        PlayerActionEvent = 31,
        PlayerHealthEvent = 32,
        PlayerRevived = 33,
        GhostPosition = 34,
        ParryHit = 35,
        EquipCardInput = 36,
        ScoreContribution = 37,

        DealDamageToTarget = 40,
        AuthoritativeReceiverHit = 41,
        BossHealthSync = 42,
        BossPhaseSync = 43,
        ObjectParried = 45,
        LevelOutcome = 46,
        EntitySpawnDestroy = 47,
        EntityStateBatch = 48,
        GuestHazardHit = 49,

        WorldSfx = 50,
        WorldVfx = 51,
        PlayerForces = 52,
        CameraState = 53,

        // Dev-only: debug view samples (optional; peers without a handler ignore it).
        DebugStats = 60
    }

    public enum WorldSfxOp : byte
    {
        Play = 1,
        PlayLoop = 2,
        Stop = 3,
        Pause = 4,
        Unpause = 5,
        StopAll = 6,
        StartBgmAlternate = 7,
        FadeSfxVolume = 8,
        FadeSfxVolumeLinear = 9,
        FadeBgmVolume = 10,
        PlayBgm = 11,
        StopBgm = 12,
        PlayBgmPlaylistManually = 13,
        ChangeBgmPitch = 14,
        ChangeSfxPitch = 15,
        Attenuation = 16,
        Pan = 17
    }

    public enum CoopPlayerMode : byte
    {
        Level = 0,
        Plane = 1,
        Map = 2
    }

    public enum PlayerActionKind : byte
    {
        StartBasic = 1,
        EndBasic = 2,
        SwitchWeapon = 3,
        StartEx = 4,
        FireEx = 5,
        EndEx = 6,
        StartSuper = 7,
        EndSuper = 8,
        StartParry = 9,
        DashStart = 10,
        ChaliceDoubleJump = 11
    }

    public enum ShopItemKind : byte
    {
        Weapon = 0,
        Super = 1,
        Charm = 2
    }

    public enum ShopSelectionAction : byte
    {
        Select = 0,
        CantPurchase = 1,
        /// <summary>Leave the shop (replaces PlayerActionEvent sub-code 200 in v5).</summary>
        Exit = 2
    }

    public enum SharedConfirmKind : byte
    {
        AnyButton = 0,
        Action = 1
    }

    /// <summary>Why a HandshakeAck refused the connection (docs/SYNC_CONTRACT.md, packet 2).</summary>
    public enum HandshakeRejectReason : byte
    {
        None = 0,
        ProtocolVersion = 1,
        ModVersion = 2,
        RoleConflict = 3,
        /// <summary>The host is past the title/slot select; guests can only join from the menus.</summary>
        HostInGame = 4
    }

    /// <summary>Guest → host request to run a world trigger that changes the save (packet 16).</summary>
    public enum WorldTriggerKind : byte
    {
        /// <summary>TutorialLevelDoor: banks level coins, marks the tutorial done, saves, goes back to the house.</summary>
        TutorialExitDoor = 1
    }

    /// <summary>Equip card sync (packet 36), replacing PlayerActionEvent sub-codes 201/202.</summary>
    public enum EquipCardOp : byte
    {
        /// <summary>Replay this frame's equip-menu button presses (arg = button bit mask).</summary>
        ButtonMask = 1,
        /// <summary>Card closed (ready, arg = 1) or rotated back to the front (not ready, arg = 0).</summary>
        Ready = 2
    }

    /// <summary>Host-authoritative entity lifecycle (packet 47).</summary>
    public enum EntityLifecycleOp : byte
    {
        Spawn = 1,
        Destroy = 2
    }

    public enum SceneTransitionKind : byte
    {
        SceneName = 0,
        Level = 1,
        DicePalaceLevel = 2,
        ReloadLevel = 3,
        LoadLastMap = 4
    }
}
