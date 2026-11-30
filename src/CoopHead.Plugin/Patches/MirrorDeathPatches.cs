using System;
using System.Collections.Generic;
using System.Reflection;
using CoopHead.Plugin.Sync;
using HarmonyLib;

namespace CoopHead.Plugin.Patches
{
    /// <summary>
    /// D13: only the host ends a mirror. A mirror is a bare prefab instance, so scripts that expect Create(...)
    /// can end it at once: the Veggies homing carrot's move coroutine ran for timeBeforeDeath = 0 and called
    /// Die(), which disabled its collider and hitbox (it could neither hurt the guest nor be shot).
    ///
    /// Die() is virtual and many projectiles override it without calling base first, so every Die declared
    /// along a mirror's type chain is patched the first time that type is mirrored. A mirror's death comes
    /// from the host instead: the dead flag in EntityStateBatch (colliders off, death animation through the
    /// animator) and EntitySpawnDestroy (Destroy).
    /// </summary>
    internal static class MirrorDeathPatches
    {
        private static readonly Harmony Harmony = new Harmony("com.coophead.mod.mirrors");
        private static readonly HashSet<Type> PatchedTypes = new HashSet<Type>();
        private static readonly HashSet<MethodBase> PatchedMethods = new HashSet<MethodBase>();
        private static readonly HarmonyMethod Prefix = new HarmonyMethod(typeof(MirrorDeathPatches).GetMethod(nameof(Die_Prefix), BindingFlags.Static | BindingFlags.NonPublic));

        public static void Ensure(Type type)
        {
            if (type == null || !PatchedTypes.Add(type))
            {
                return;
            }
            for (Type t = type; t != null && t != typeof(AbstractCollidableObject); t = t.BaseType)
            {
                MethodInfo die = t.GetMethod("Die", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly, null, Type.EmptyTypes, null);
                if (die == null || die.IsAbstract || !PatchedMethods.Add(die))
                {
                    continue;
                }
                try
                {
                    Harmony.Patch(die, prefix: Prefix);
                }
                catch (Exception ex)
                {
                    CoopHead.Plugin.Session.CoopSessionManager.Instance?.Log?.LogWarning("Could not patch " + t.Name + ".Die for mirrors: " + ex.Message);
                }
            }
        }

        private static bool Die_Prefix(AbstractCollidableObject __instance)
        {
            EntityReplicator rep = EntityReplicator.Instance;
            return rep == null || !rep.IsMirror(__instance);
        }
    }
}
