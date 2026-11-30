namespace CoopHead.Plugin.Sync
{
    /// <summary>Packs a projectile's DamagesType and CollisionDeath into the v9 spawn masks.</summary>
    internal static class ProjectileMasks
    {
        public static byte Damage(DamageDealer.DamageTypesManager d)
        {
            if (d == null) return 0;
            return (byte)((d.Player ? 1 : 0) | (d.Enemies ? 2 : 0) | (d.Other ? 4 : 0));
        }

        public static void ApplyDamage(DamageDealer.DamageTypesManager d, byte mask)
        {
            d.Player = (mask & 1) != 0;
            d.Enemies = (mask & 2) != 0;
            d.Other = (mask & 4) != 0;
        }

        public static byte CollisionDeath(AbstractProjectile.CollisionProperties c)
        {
            if (c == null) return 0;
            return (byte)((c.Walls ? 1 : 0) | (c.Ceiling ? 2 : 0) | (c.Ground ? 4 : 0) | (c.Enemies ? 8 : 0)
                | (c.EnemyProjectiles ? 16 : 0) | (c.Player ? 32 : 0) | (c.PlayerProjectiles ? 64 : 0) | (c.Other ? 128 : 0));
        }

        public static void ApplyCollisionDeath(AbstractProjectile.CollisionProperties c, byte mask)
        {
            c.Walls = (mask & 1) != 0;
            c.Ceiling = (mask & 2) != 0;
            c.Ground = (mask & 4) != 0;
            c.Enemies = (mask & 8) != 0;
            c.EnemyProjectiles = (mask & 16) != 0;
            c.Player = (mask & 32) != 0;
            c.PlayerProjectiles = (mask & 64) != 0;
            c.Other = (mask & 128) != 0;
        }
    }
}
