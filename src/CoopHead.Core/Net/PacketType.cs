namespace CoopHead.Core.Net
{
    public static class CoopProtocol
    {
        // v2: per-player shop wallets + ShopSelection packet.
        // v3: DialogueAction carries a line counter; SharedConfirm packet (win screen A for both players).
        // v4: LevelStartSync barrier, equip-card input replay and level door forwarding (PlayerActionEvent 202/203).
        public const ushort Version = 4;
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

        SceneTransitionRequest = 20,
        SceneTransitionExecute = 21,
        SceneLoadedReady = 22,
        PauseStateChanged = 23,
        EquipStateChanged = 24,
        MapInteractiveActivated = 25,
        MapStartUIAction = 26,
        DialogueAction = 27,
        SharedConfirm = 28,
        LevelStartSync = 29,

        PlayerSnapshot = 30,
        PlayerActionEvent = 31,
        PlayerHealthEvent = 32,
        PlayerRevived = 33,
        GhostPosition = 34,
        ParryHit = 35,

        DealDamageToTarget = 40,
        AuthoritativeReceiverHit = 41,
        BossHealthSync = 42,
        BossPhaseSync = 43,
        BossTargetSelected = 44,
        ObjectParried = 45,
        LevelOutcome = 46,

        // Dev-only: debug view samples (optional; peers without a handler ignore it).
        DebugStats = 60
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
        CantPurchase = 1
    }

    public enum SharedConfirmKind : byte
    {
        AnyButton = 0,
        Action = 1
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
