using System;
using System.Reflection;
using HarmonyLib;

namespace CoopHead.Plugin
{
    /// <summary>
    /// Cached reflection accessors for non-public members in Assembly-CSharp,
    /// avoiding runtime FieldAccessException / MethodAccessException on Unity 2017.4 Mono.
    /// </summary>
    internal static class GameAccess
    {
        private static readonly Type SteamManagerType = AccessTools.TypeByName("SteamManager");
        private static readonly FieldInfo SteamInstanceField = SteamManagerType != null
            ? AccessTools.Field(SteamManagerType, "s_instance")
            : null;
        private static readonly FieldInfo SteamInitializedField = SteamManagerType != null
            ? AccessTools.Field(SteamManagerType, "m_bInitialized")
            : null;

        public static bool IsSteamInitialized()
        {
            if (SteamInstanceField == null || SteamInitializedField == null)
            {
                return false;
            }
            // Read s_instance directly without invoking SteamManager.get_Instance(),
            // avoiding premature creation before Cuphead's persistent OnlineInterfaceSteam.Init().
            object instance = SteamInstanceField.GetValue(null);
            if (!(instance is UnityEngine.Object unityObj) || unityObj == null)
            {
                return false;
            }
            object val = SteamInitializedField.GetValue(instance);
            return val is bool b && b;
        }

        // Level & Map
        public static readonly FieldInfo LevelAllowMultiplayer = AccessTools.Field(typeof(Level), "allowMultiplayer");
        public static readonly MethodInfo MapOnPlayerJoined = AccessTools.Method(typeof(Map), "OnPlayerJoined", new[] { typeof(PlayerId) });
        public static readonly MethodInfo LevelOnWin = AccessTools.Method(typeof(Level), "zHack_OnWin");
        public static readonly MethodInfo LevelOnLose = AccessTools.Method(typeof(Level), "_OnLose");

        // PlayerManager
        public static readonly FieldInfo PlayerManagerSlots = AccessTools.Field(typeof(PlayerManager), "playerSlots");
        public static readonly Type PlayerSlotType = typeof(PlayerManager).GetNestedType("PlayerSlot", BindingFlags.Public | BindingFlags.NonPublic);
        public static readonly FieldInfo SlotJoinState = PlayerSlotType != null ? AccessTools.Field(PlayerSlotType, "joinState") : null;
        public static readonly FieldInfo SlotCanJoin = PlayerSlotType != null ? AccessTools.Field(PlayerSlotType, "canJoin") : null;
        public static readonly FieldInfo SlotControllerState = PlayerSlotType != null ? AccessTools.Field(PlayerSlotType, "controllerState") : null;
        public static readonly FieldInfo SlotDisconnectPlm = PlayerSlotType != null ? AccessTools.Field(PlayerSlotType, "controllerDisconnectFromPlm") : null;
        public static readonly Type JoinStateType = PlayerSlotType != null ? PlayerSlotType.GetNestedType("JoinState", BindingFlags.Public | BindingFlags.NonPublic) : null;
        public static readonly object JoinStateJoined = JoinStateType != null ? Enum.Parse(JoinStateType, "Joined") : null;
        public static readonly Type ControllerStateType = PlayerSlotType != null ? PlayerSlotType.GetNestedType("ControllerState", BindingFlags.Public | BindingFlags.NonPublic) : null;
        public static readonly object ControllerStateNoController = ControllerStateType != null ? Enum.Parse(ControllerStateType, "NoController") : null;
        public static readonly MethodInfo InterruptingPromptDismiss = AccessTools.Method(typeof(InterruptingPrompt), "Dismiss");

        // Input
        public static readonly FieldInfo PlayerInputActionsBacking = AccessTools.Field(typeof(PlayerInput), "<actions>k__BackingField");
        public static readonly FieldInfo AnyPlayerCheckIfDead = AccessTools.Field(typeof(CupheadInput.AnyPlayerInput), "checkIfDead");

        // PlayerData
        public static readonly FieldInfo PlayerDataInventories = AccessTools.Field(typeof(PlayerData), "inventories");
        public static readonly FieldInfo PlayerDataDialoguerState = AccessTools.Field(typeof(PlayerData), "dialoguerState");
        public static readonly MethodInfo PlayerDataLoadDialogue = AccessTools.Method(typeof(PlayerData), "LoadDialogueVariables");
        public static readonly MethodInfo PlayerDataMigrate = AccessTools.Method(typeof(PlayerData), "Migrate");
        public static readonly FieldInfo InvWeapons = AccessTools.Field(typeof(PlayerData.PlayerInventory), "_weapons");
        public static readonly FieldInfo InvSupers = AccessTools.Field(typeof(PlayerData.PlayerInventory), "_supers");
        public static readonly FieldInfo InvCharms = AccessTools.Field(typeof(PlayerData.PlayerInventory), "_charms");
        public static readonly PropertyInfo SteamSavePathProp = AccessTools.Property(typeof(OnlineInterfaceSteam), "SavePath");

        // Shop & Equip UI
        public static readonly FieldInfo ShopPlayerOne = AccessTools.Field(typeof(ShopScene), "playerOne");
        public static readonly FieldInfo ShopPlayerTwo = AccessTools.Field(typeof(ShopScene), "playerTwo");
        public static readonly PropertyInfo ShopCurrentItem = AccessTools.Property(typeof(ShopScenePlayer), "CurrentItem");
        public static readonly FieldInfo ShopPlayerId = AccessTools.Field(typeof(ShopScenePlayer), "player");
        public static readonly FieldInfo ShopPlayerInput = AccessTools.Field(typeof(ShopScenePlayer), "input");
        public static readonly MethodInfo ShopPlayerPurchase = AccessTools.Method(typeof(ShopScenePlayer), "Purchase");
        public static readonly MethodInfo ShopPlayerExit = AccessTools.Method(typeof(ShopScenePlayer), "Exit");
        public static readonly MethodInfo ShopPlayerUpdateSelection = AccessTools.Method(typeof(ShopScenePlayer), "UpdateSelection");
        public static readonly MethodInfo ShopPlayerCantPurchase = AccessTools.Method(typeof(ShopScenePlayer), "CantPurchase");
        public static readonly FieldInfo ShopPlayerIndex = AccessTools.Field(typeof(ShopScenePlayer), "index");
        public static readonly FieldInfo ShopPlayerItems = AccessTools.Field(typeof(ShopScenePlayer), "items");
        public static readonly MethodInfo ShopItemPurchaseRoutine = AccessTools.Method(typeof(ShopSceneItem), "purchase_cr");

        public static readonly FieldInfo EquipPlayerOne = AccessTools.Field(typeof(AbstractEquipUI), "playerOne");
        public static readonly FieldInfo EquipPlayerTwo = AccessTools.Field(typeof(AbstractEquipUI), "playerTwo");
        public static readonly FieldInfo EquipCardPlayerId = AccessTools.Field(typeof(MapEquipUICard), "playerID");
        public static readonly FieldInfo EquipCardPlayerInput = AccessTools.Field(typeof(MapEquipUICard), "playerInput");
        public static readonly FieldInfo EquipCardFront = AccessTools.Field(typeof(MapEquipUICard), "front");
        public static readonly MethodInfo EquipCardClose = AccessTools.Method(typeof(MapEquipUICard), "Close");
        public static readonly MethodInfo EquipCardHandleInput = AccessTools.Method(typeof(MapEquipUICard), "HandleInput");
        public static readonly MethodInfo EquipCardRotateToFront = AccessTools.Method(typeof(MapEquipUICard), "RotateToFront");
        public static readonly MethodInfo EquipCardFrontRefresh = AccessTools.Method(typeof(MapEquipUICardFront), "Refresh");
        public static readonly PropertyInfo EquipSidePlayerId = AccessTools.Property(typeof(AbstractMapEquipUICardSide), "playerID");

        // Map Interactive Entities, Start UI, & Dialogues
        public static readonly FieldInfo MapInteractiveDialogues = AccessTools.Field(typeof(AbstractMapInteractiveEntity), "dialogues");
        public static readonly FieldInfo MapInteractiveHasPopupOpened = AccessTools.Field(typeof(AbstractMapInteractiveEntity), "HasPopupOpened");
        public static readonly PropertyInfo MapInteractiveStateProp = AccessTools.Property(typeof(AbstractMapInteractiveEntity), "state");
        public static readonly object MapInteractiveStateInactive = MapInteractiveStateProp != null
            ? Enum.Parse(MapInteractiveStateProp.PropertyType, "Inactive")
            : null;
        public static readonly MethodInfo MapInteractiveActivate = AccessTools.Method(typeof(AbstractMapInteractiveEntity), "Activate", new[] { typeof(MapPlayerController) });
        public static readonly MethodInfo MapDialogueStartSpeechBubble = AccessTools.Method(typeof(MapDialogueInteraction), "StartSpeechBubble");
        public static readonly FieldInfo StartUIPlayer = AccessTools.Field(typeof(AbstractMapSceneStartUI), "player");
        public static readonly PropertyInfo StartUIAbleProp = AccessTools.Property(typeof(AbstractMapSceneStartUI), "Able");
        public static readonly FieldInfo DiffStartUIIndex = AccessTools.Field(typeof(MapDifficultySelectStartUI), "index");
        public static readonly FieldInfo DiffStartUIOptions = AccessTools.Field(typeof(MapDifficultySelectStartUI), "options");
        public static readonly MethodInfo DiffStartUINext = AccessTools.Method(typeof(MapDifficultySelectStartUI), "Next", new[] { typeof(int) });
        public static readonly FieldInfo SpeechBubbleCurrentChoice = AccessTools.Field(typeof(SpeechBubble), "currentChoiceIndex");
        public static readonly FieldInfo SpeechBubbleCursorRoot = AccessTools.Field(typeof(SpeechBubble), "cursorRoot");
        public static readonly MethodInfo SpeechBubbleGetCursorPos = AccessTools.Method(typeof(SpeechBubble), "getCursorPos", new[] { typeof(int), typeof(int) });
        public static readonly FieldInfo DialoguerCurrentDialogue = AccessTools.Field(typeof(DialoguerCore.DialoguerDialogueManager), "dialogue");

        // Scene & Pause
        public static readonly FieldInfo MapUIEquipUI = AccessTools.Field(typeof(MapUI), "equipUI");
        public static readonly FieldInfo MapUIPauseUI = AccessTools.Field(typeof(MapUI), "pauseUI");
        public static readonly MethodInfo SceneLoaderOut = AccessTools.Method(typeof(SceneLoader), "Out");
        public static readonly MethodInfo PauseGuiPause = AccessTools.Method(typeof(AbstractPauseGUI), "Pause");
        public static readonly MethodInfo PauseGuiUnpause = AccessTools.Method(typeof(AbstractPauseGUI), "Unpause");
        public static readonly MethodInfo LevelCoinCollect = AccessTools.Method(typeof(LevelCoin), "Collect", new[] { typeof(PlayerId) });

        // Players, Motors, Weapons, Stats, Damage
        public static readonly FieldInfo LevelMotorLookDir = AccessTools.Field(typeof(LevelPlayerMotor), "<LookDirection>k__BackingField");
        public static readonly FieldInfo LevelMotorTrueLookDir = AccessTools.Field(typeof(LevelPlayerMotor), "<TrueLookDirection>k__BackingField");
        public static readonly FieldInfo LevelMotorMoveDir = AccessTools.Field(typeof(LevelPlayerMotor), "<MoveDirection>k__BackingField");
        public static readonly FieldInfo LevelMotorGrounded = AccessTools.Field(typeof(LevelPlayerMotor), "<Grounded>k__BackingField");
        public static readonly FieldInfo LevelMotorLocked = AccessTools.Field(typeof(LevelPlayerMotor), "<Locked>k__BackingField");
        public static readonly FieldInfo LevelMotorGravRev = AccessTools.Field(typeof(LevelPlayerMotor), "<GravityReversed>k__BackingField");

        public static readonly FieldInfo PlaneMotorMoveDir = AccessTools.Field(typeof(PlanePlayerMotor), "<MoveDirection>k__BackingField");
        public static readonly FieldInfo MapMotorVelocity = AccessTools.Field(typeof(MapPlayerMotor), "<velocity>k__BackingField");
        public static readonly FieldInfo MapAnimAxis = AccessTools.Field(typeof(MapPlayerAnimationController), "axis");
        public static readonly FieldInfo MapAnimState = AccessTools.Field(typeof(MapPlayerAnimationController), "<state>k__BackingField");
        public static readonly MethodInfo MapAnimSetDirRotation = AccessTools.Method(typeof(MapPlayerAnimationController), "SetDirectionRotation");

        public static readonly FieldInfo LevelWeaponCurrent = AccessTools.Field(typeof(LevelPlayerWeaponManager), "currentWeapon");
        public static readonly FieldInfo LevelWeaponBasic = AccessTools.Field(typeof(LevelPlayerWeaponManager), "basic");
        public static readonly FieldInfo WeaponStateFiring = AccessTools.Field(typeof(LevelPlayerWeaponManager.WeaponState), "firing");
        public static readonly MethodInfo LevelWeaponUpdateAim = AccessTools.Method(typeof(LevelPlayerWeaponManager), "UpdateAim");
        public static readonly FieldInfo PlaneWeaponCurrent = AccessTools.Field(typeof(PlanePlayerWeaponManager), "currentWeapon");

        public static readonly FieldInfo LevelWeaponPlayer = AccessTools.Field(typeof(AbstractLevelWeapon), "player");
        public static readonly FieldInfo SpreadExChildPrefab = AccessTools.Field(typeof(PlayerLevelSpreadEx), "childPrefab");
        public static readonly FieldInfo ExploderExplosionDamageDealer = AccessTools.Field(typeof(WeaponExploderProjectileExplosion), "damageDealer");
        public static readonly FieldInfo ExploderExplosionWeapon = AccessTools.Field(typeof(WeaponExploderProjectileExplosion), "weapon");
        public static readonly FieldInfo BombExplosionDamageDealer = AccessTools.Field(typeof(PlaneWeaponBombExplosion), "damageDealer");
        public static readonly FieldInfo ChaliceBounceBallSuper = AccessTools.Field(typeof(PlayerSuperChaliceBounceBall), "super");
        public static readonly FieldInfo AbstractSuperPlayer = AccessTools.Field(typeof(AbstractPlayerSuper), "player");

        public static readonly FieldInfo DamageDealerTimers = AccessTools.Field(typeof(DamageDealer), "timers");
        public static readonly FieldInfo DamageDealerTimersList = AccessTools.Field(typeof(DamageDealer), "timersList");
        public static readonly FieldInfo DamageDealerPlayerId = AccessTools.Field(typeof(DamageDealer), "playerId");
        public static readonly FieldInfo DamageDealerDamage = AccessTools.Field(typeof(DamageDealer), "damage");
        public static readonly FieldInfo DamageDealerMultiplier = AccessTools.Field(typeof(DamageDealer), "damageMultiplier");
        public static readonly FieldInfo DamageDealerRate = AccessTools.Field(typeof(DamageDealer), "damageRate");
        public static readonly FieldInfo DamageDealerSource = AccessTools.Field(typeof(DamageDealer), "damageSource");
        public static readonly FieldInfo DamageDealerDirection = AccessTools.Field(typeof(DamageDealer), "direction");
        public static readonly FieldInfo DamageDealerOrigin = AccessTools.Field(typeof(DamageDealer), "origin");
        public static readonly FieldInfo DamageDealerDamageTypes = AccessTools.Field(typeof(DamageDealer), "damageTypes");
        public static readonly FieldInfo DamageDealerOnDealDamage = AccessTools.Field(typeof(DamageDealer), "OnDealDamage");
        public static readonly FieldInfo DamageDealerDamageDealt = AccessTools.Field(typeof(DamageDealer), "<DamageDealt>k__BackingField");

        public static readonly MethodInfo LevelStartBasic = AccessTools.Method(typeof(LevelPlayerWeaponManager), "StartBasic");
        public static readonly MethodInfo LevelEndBasic = AccessTools.Method(typeof(LevelPlayerWeaponManager), "EndBasic");
        public static readonly MethodInfo LevelSwitchWeapon = AccessTools.Method(typeof(LevelPlayerWeaponManager), "SwitchWeapon", new[] { typeof(Weapon) });
        public static readonly MethodInfo LevelStartEx = AccessTools.Method(typeof(LevelPlayerWeaponManager), "StartEx");
        public static readonly MethodInfo LevelFireEx = AccessTools.Method(typeof(LevelPlayerWeaponManager), "FireEx");
        public static readonly MethodInfo LevelEndEx = AccessTools.Method(typeof(LevelPlayerWeaponManager), "EndEx");
        public static readonly MethodInfo LevelStartSuper = AccessTools.Method(typeof(LevelPlayerWeaponManager), "StartSuper");
        public static readonly MethodInfo LevelEndSuper = AccessTools.Method(typeof(LevelPlayerWeaponManager), "EndSuper");

        public static readonly MethodInfo PlaneStartBasic = AccessTools.Method(typeof(PlanePlayerWeaponManager), "StartBasic");
        public static readonly MethodInfo PlaneEndBasic = AccessTools.Method(typeof(PlanePlayerWeaponManager), "EndBasic");
        public static readonly MethodInfo PlaneSwitchWeapon = AccessTools.Method(typeof(PlanePlayerWeaponManager), "SwitchWeapon", new[] { typeof(Weapon) });
        public static readonly MethodInfo PlaneStartEx = AccessTools.Method(typeof(PlanePlayerWeaponManager), "StartEx");
        public static readonly MethodInfo PlaneStartSuper = AccessTools.Method(typeof(PlanePlayerWeaponManager), "StartSuper");

        public static readonly MethodInfo LevelStartParry = AccessTools.Method(typeof(LevelPlayerParryController), "StartParry");
        // A local parry raises LevelPlayerMotor.OnParryEvent: the parry controller AND the animation (spin) listen to it.
        public static readonly FieldInfo LevelMotorParryEvent = AccessTools.Field(typeof(LevelPlayerMotor), "OnParryEvent");
        public static readonly PropertyInfo LevelMotorParrying = AccessTools.Property(typeof(LevelPlayerMotor), "Parrying");
        // Puppet dash of the partner (its motor's FixedUpdate is skipped on this PC).
        public static readonly FieldInfo LevelMotorDashManager = AccessTools.Field(typeof(LevelPlayerMotor), "dashManager");
        public static readonly FieldInfo LevelMotorDashStartEvent = AccessTools.Field(typeof(LevelPlayerMotor), "OnDashStartEvent");
        public static readonly FieldInfo LevelMotorDashEndEvent = AccessTools.Field(typeof(LevelPlayerMotor), "OnDashEndEvent");
        private static readonly FieldInfo LevelMotorProperties = AccessTools.Field(typeof(LevelPlayerMotor), "properties");

        /// <summary>The motor's dash duration (LevelPlayerMotor.Properties.dashTime), 0 if unavailable.</summary>
        public static float LevelMotorDashTime(LevelPlayerMotor motor)
        {
            return motor != null && LevelMotorProperties?.GetValue(motor) is LevelPlayerMotor.Properties p ? p.dashTime : 0f;
        }

        public static readonly MethodInfo PlaneStartParry = AccessTools.Method(typeof(PlanePlayerParryController), "StartParry");
        public static readonly FieldInfo LevelParryCtrlEffect = AccessTools.Field(typeof(LevelPlayerParryController), "effect");
        public static readonly FieldInfo PlaneParryCtrlEffect = AccessTools.Field(typeof(PlanePlayerParryController), "effect");
        public static readonly FieldInfo PlaneParryCtrlEffectInstance = AccessTools.Field(typeof(PlanePlayerParryController), "effectInstance");
        public static readonly FieldInfo ParryEffectPlayer = AccessTools.Field(typeof(AbstractParryEffect), "player");
        public static readonly FieldInfo ParryEffectSprites = AccessTools.Field(typeof(AbstractParryEffect), "sprites");
        public static readonly FieldInfo ParryEffectSpark = AccessTools.Field(typeof(AbstractParryEffect), "spark");
        public static readonly FieldInfo ParryEffectParryAttack = AccessTools.Field(typeof(AbstractParryEffect), "parryAttack");
        public static readonly FieldInfo ParryEffectProjectiles = AccessTools.Field(typeof(AbstractParryEffect), "projectiles");
        public static readonly FieldInfo ParryEffectSwitches = AccessTools.Field(typeof(AbstractParryEffect), "switches");
        public static readonly FieldInfo ParryEffectEntities = AccessTools.Field(typeof(AbstractParryEffect), "entities");
        public static readonly FieldInfo ParryEffectDidHitSomething = AccessTools.Field(typeof(AbstractParryEffect), "didHitSomething");
        public static readonly MethodInfo ParryEffectOnPaused = AccessTools.Method(typeof(AbstractParryEffect), "OnPaused");
        public static readonly MethodInfo ParryEffectOnSuccess = AccessTools.Method(typeof(AbstractParryEffect), "OnSuccess");
        public static readonly MethodInfo ParryEffectOnUnpaused = AccessTools.Method(typeof(AbstractParryEffect), "OnUnpaused");
        public static readonly MethodInfo ParryEffectOnEnd = AccessTools.Method(typeof(AbstractParryEffect), "OnEnd");

        public static readonly FieldInfo StatsSuperMeter = AccessTools.Field(typeof(PlayerStatsManager), "<SuperMeter>k__BackingField");
        public static readonly FieldInfo StatsDeaths = AccessTools.Field(typeof(PlayerStatsManager), "<Deaths>k__BackingField");
        // IsDead is "Health <= 0 unless _isReviving". A partner revive replayed here could leave it set, so the dead
        // partner kept counting as alive (camera centred between both players: an invisible wall in Run & Gun).
        public static readonly FieldInfo PlayerIsReviving = AccessTools.Field(typeof(AbstractPlayerController), "_isReviving");
        // Raises OnSuperChangedEvent, which is what the HUD super cards listen to.
        public static readonly MethodInfo StatsOnSuperChanged = AccessTools.Method(typeof(PlayerStatsManager), "OnSuperChanged", new[] { typeof(bool) });
        public static readonly MethodInfo StatsOnDeath = AccessTools.Method(typeof(PlayerStatsManager), "OnStatsDeath");
        public static readonly MethodInfo StatsOnPreRevive = AccessTools.Method(typeof(PlayerStatsManager), "OnPreRevive");
        public static readonly MethodInfo StatsOnRevive = AccessTools.Method(typeof(PlayerStatsManager), "OnRevive");
        public static readonly MethodInfo StatsOnPartnerStealHealth = AccessTools.Method(typeof(PlayerStatsManager), "OnPartnerStealHealth");

        public static readonly FieldInfo LevelDeathEffect = AccessTools.Field(typeof(LevelPlayerController), "deathEffect");
        public static readonly FieldInfo PlaneDeathEffect = AccessTools.Field(typeof(PlanePlayerController), "deathEffect");
        public static readonly MethodInfo LevelPlayerOnDeath = AccessTools.Method(typeof(LevelPlayerController), "OnDeath", new[] { typeof(PlayerId) });
        public static readonly MethodInfo PlanePlayerOnDeath = AccessTools.Method(typeof(PlanePlayerController), "OnDeath", new[] { typeof(PlayerId) });
        public static readonly MethodInfo PlayerOnPreRevive = AccessTools.Method(typeof(AbstractPlayerController), "OnPreRevive", new[] { typeof(UnityEngine.Vector3) });
        public static readonly MethodInfo PlayerOnRevive = AccessTools.Method(typeof(AbstractPlayerController), "OnRevive", new[] { typeof(UnityEngine.Vector3) });
        public static readonly MethodInfo LevelPlayerOnChaliceRevive = AccessTools.Method(typeof(LevelPlayerMotor), "OnChaliceRevive");

        public static readonly FieldInfo PlayerDamageReceiverPlayer = AccessTools.Field(typeof(PlayerDamageReceiver), "player");
        public static readonly FieldInfo DeathEffectPlayerId = AccessTools.Field(typeof(PlayerDeathEffect), "playerId");
        public static readonly FieldInfo DeathEffectExiting = AccessTools.Field(typeof(PlayerDeathEffect), "exiting");
        public static readonly FieldInfo DeathEffectOnReviveEvent = AccessTools.Field(typeof(PlayerDeathEffect), "OnReviveEvent");
        public static readonly MethodInfo DeathEffectOnParrySwitch = AccessTools.Method(typeof(PlayerDeathEffect), "OnParrySwitch");
        public static readonly MethodInfo DeathEffectReviveOutOfFrame = AccessTools.Method(typeof(PlayerDeathEffect), "ReviveOutOfFrame");
        public static readonly MethodInfo DeathEffectOnReviveParryAnimComplete = AccessTools.Method(typeof(PlayerDeathEffect), "OnReviveParryAnimComplete");

        // Thin-Guest: ObjectPool, AbstractProjectile, VelocityManager forces, CupheadLevelCamera
        public static readonly MethodInfo ProjectileAllowCollisionPlayer = AccessTools.PropertyGetter(typeof(AbstractProjectile), "allowCollisionPlayer");
        public static readonly MethodInfo ProjectilePlayerSafeTime = AccessTools.PropertyGetter(typeof(AbstractProjectile), "PlayerSafeTime");
        public static readonly FieldInfo ObjectPoolSpawnedObjects = AccessTools.Field(typeof(ObjectPool), "spawnedObjects");
        public static readonly FieldInfo LevelMotorVelocityManager = AccessTools.Field(typeof(LevelPlayerMotor), "velocityManager");
        public static readonly FieldInfo VelMgrGroundForce = AccessTools.Field(typeof(LevelPlayerMotor.VelocityManager), "<GroundForce>k__BackingField");
        public static readonly FieldInfo VelMgrAirForce = AccessTools.Field(typeof(LevelPlayerMotor.VelocityManager), "<AirForce>k__BackingField");
        public static readonly FieldInfo VelMgrForces = AccessTools.Field(typeof(LevelPlayerMotor.VelocityManager), "forces");
        public static readonly FieldInfo ForceYAxis = AccessTools.Field(typeof(LevelPlayerMotor.VelocityManager.Force), "yAxisForce");
        public static readonly FieldInfo ForceEnabled = AccessTools.Field(typeof(LevelPlayerMotor.VelocityManager.Force), "enabled");
        public static readonly FieldInfo ForceValue = AccessTools.Field(typeof(LevelPlayerMotor.VelocityManager.Force), "value");
        public static readonly FieldInfo CameraLocked = AccessTools.Field(typeof(CupheadLevelCamera), "<cameraLocked>k__BackingField");
        public static readonly FieldInfo CameraAutoScrolling = AccessTools.Field(typeof(CupheadLevelCamera), "<autoScrolling>k__BackingField");
        public static readonly FieldInfo CameraLeft = AccessTools.Field(typeof(CupheadLevelCamera), "<Left>k__BackingField");
        public static readonly FieldInfo CameraRight = AccessTools.Field(typeof(CupheadLevelCamera), "<Right>k__BackingField");
        public static readonly FieldInfo CameraBottom = AccessTools.Field(typeof(CupheadLevelCamera), "<Bottom>k__BackingField");
        public static readonly FieldInfo CameraTop = AccessTools.Field(typeof(CupheadLevelCamera), "<Top>k__BackingField");
        public static readonly FieldInfo CameraTargetPos = AccessTools.Field(typeof(CupheadLevelCamera), "targetPos");
        public static readonly FieldInfo CameraBounds = AccessTools.Field(typeof(CupheadLevelCamera), "bounds");
        public static readonly FieldInfo CameraBasePosition = AccessTools.Field(typeof(AbstractCupheadGameCamera), "_position");
        public static readonly MethodInfo CameraMove = AccessTools.Method(typeof(AbstractCupheadGameCamera), "Move");
        public static readonly MethodInfo CameraSetZoom = AccessTools.Method(typeof(AbstractCupheadGameCamera), "set_zoom", new[] { typeof(float) });
    }
}
