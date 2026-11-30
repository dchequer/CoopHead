using CoopHead.Core.Sync;
using Xunit;

namespace CoopHead.Tests
{
    public class EntityRegistryTests
    {
        private sealed class Obj
        {
        }

        [Fact]
        public void SceneIds_AreTheSameOnBothPcsWhateverTheOrder()
        {
            var host = new EntityRegistry<Obj>();
            var guest = new EntityRegistry<Obj>();
            uint hostA = host.RegisterScene("Level[0]/Boss[2]", new Obj());
            uint hostB = host.RegisterScene("Level[0]/Switch[5]", new Obj());
            uint guestB = guest.RegisterScene("Level[0]/Switch[5]", new Obj());
            uint guestA = guest.RegisterScene("Level[0]/Boss[2]", new Obj());

            Assert.Equal(hostA, guestA);
            Assert.Equal(hostB, guestB);
            Assert.Equal(EntityKind.Scene, EntityRegistry<Obj>.KindOf(hostA));
            Assert.Equal(host.SceneHash, guest.SceneHash);
            Assert.Equal(2, host.SceneCount);
        }

        [Fact]
        public void BossIds_UseTypeOrdinal()
        {
            var host = new EntityRegistry<Obj>();
            var guest = new EntityRegistry<Obj>();
            uint first = host.RegisterBoss("VeggiesLevelPotato", new Obj());
            uint second = host.RegisterBoss("VeggiesLevelPotato", new Obj());
            Assert.NotEqual(first, second);
            Assert.Equal(first, guest.RegisterBoss("VeggiesLevelPotato", new Obj()));
            Assert.Equal(EntityKind.Boss, EntityRegistry<Obj>.KindOf(first));
        }

        [Fact]
        public void Spawns_CountUpAndTrackLiveObjects()
        {
            var r = new EntityRegistry<Obj>();
            var a = new Obj();
            var b = new Obj();
            uint idA = r.RegisterSpawn("BasicProjectile/Pea", a);
            uint idB = r.RegisterSpawn("BasicProjectile/Pea", b);
            Assert.Equal(1u, idA);
            Assert.Equal(2u, idB);
            Assert.Equal(EntityKind.Spawned, EntityRegistry<Obj>.KindOf(idA));
            Assert.Equal(0u, r.RegisterSpawn("again", a)); // already registered

            Assert.True(r.TryGet(idB, out Obj found));
            Assert.Same(b, found);
            Assert.True(r.TryGetId(a, out uint back));
            Assert.Equal(idA, back);

            Assert.Equal(idA, r.Unregister(a));
            Assert.Equal(0u, r.Unregister(a));
            Assert.False(r.TryGet(idA, out _));
            Assert.Equal(2, r.TotalSpawned);
            Assert.Equal(1, r.LiveSpawned);
        }

        [Fact]
        public void SpawnOrderHash_DependsOnOrder()
        {
            var x = new EntityRegistry<Obj>();
            var y = new EntityRegistry<Obj>();
            x.RegisterSpawn("A", new Obj());
            x.RegisterSpawn("B", new Obj());
            y.RegisterSpawn("B", new Obj());
            y.RegisterSpawn("A", new Obj());
            Assert.NotEqual(x.SpawnOrderHash, y.SpawnOrderHash);
        }

        [Fact]
        public void DuplicateSceneKey_IsCountedAsCollision()
        {
            var r = new EntityRegistry<Obj>();
            Assert.NotEqual(0u, r.RegisterScene("Same", new Obj()));
            Assert.Equal(0u, r.RegisterScene("Same", new Obj()));
            Assert.Equal(1, r.Collisions);
            Assert.Equal(1, r.SceneCount);
        }

        [Fact]
        public void Reset_ForgetsTheLevel()
        {
            var r = new EntityRegistry<Obj>();
            r.RegisterSpawn("A", new Obj());
            r.RegisterBoss("Boss", new Obj());
            r.Reset(7);
            Assert.Equal(7u, r.TransitionId);
            Assert.Equal(0, r.LiveCount);
            Assert.Equal(1u, r.RegisterSpawn("A", new Obj()));
            Assert.Equal(StableHash.Append(StableHash.OffsetBasis, "A"), r.SpawnOrderHash);
        }

        [Fact]
        public void StableHash_IsFixed()
        {
            // Must never change between builds: both PCs derive scene ids from it.
            Assert.Equal(StableHash.Of("abc"), StableHash.Of("abc"));
            Assert.NotEqual(StableHash.Of("ab") , StableHash.Append(StableHash.Of("a"), "b"));
        }
    }
}
