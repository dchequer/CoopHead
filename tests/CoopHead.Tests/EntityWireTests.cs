using System.Collections.Generic;
using CoopHead.Core.Net;
using CoopHead.Core.Sync;
using Xunit;

namespace CoopHead.Tests
{
    public class EntityWireTests
    {
        private static PacketReader ReaderOf(PacketWriter w)
        {
            byte[] bytes = w.ToArray();
            return new PacketReader(bytes, 0, bytes.Length);
        }

        [Fact]
        public void SpawnAndDestroy_RoundTrip()
        {
            var w = new PacketWriter();
            EntityWire.WriteSpawn(w, new EntitySpawn { NetId = 42, PrefabKey = "BasicProjectile/Pea", PosX = 1, PosY = 2, RotZ = 90, ScaleX = -1, ScaleY = 1, VelX = 300, VelY = -5, Flags = EntitySpawnFlags.Parryable | EntitySpawnFlags.HasProjectileMasks | EntitySpawnFlags.CanHurt | EntitySpawnFlags.ColliderEnabled, DamageMask = 1, CollisionDeathMask = 0xA5 });
            EntityLifecycleOp op = EntityWire.ReadLifecycle(ReaderOf(w), out EntitySpawn s);
            Assert.Equal(EntityLifecycleOp.Spawn, op);
            Assert.Equal(42u, s.NetId);
            Assert.Equal("BasicProjectile/Pea", s.PrefabKey);
            Assert.Equal(-1f, s.ScaleX);
            Assert.Equal(300f, s.VelX);
            Assert.Equal(EntitySpawnFlags.Parryable | EntitySpawnFlags.HasProjectileMasks | EntitySpawnFlags.CanHurt | EntitySpawnFlags.ColliderEnabled, s.Flags);
            Assert.Equal(1, s.DamageMask);
            Assert.Equal(0xA5, s.CollisionDeathMask);

            w = new PacketWriter();
            EntityWire.WriteDestroy(w, 7);
            op = EntityWire.ReadLifecycle(ReaderOf(w), out s);
            Assert.Equal(EntityLifecycleOp.Destroy, op);
            Assert.Equal(7u, s.NetId);
        }

        [Fact]
        public void Batches_StayUnderTheLimitAndKeepEveryEntity()
        {
            var states = new List<EntityState>();
            for (uint i = 1; i <= 100; i++)
            {
                states.Add(new EntityState { NetId = i, PosX = i, HasAnim = i % 3 == 0, AnimHash = (int)i * 7, AnimTime = 0.5f, ScaleX = 1, ScaleY = 1, Dead = i % 5 == 0, Active = i % 2 == 0, CanHurt = i % 4 == 0, ColliderEnabled = i % 6 == 0 });
            }

            List<PacketWriter> packets = EntityWire.WriteBatches(12.5f, states);
            Assert.True(packets.Count > 1);

            var read = new List<EntityState>();
            foreach (PacketWriter p in packets)
            {
                Assert.True(p.ToArray().Length <= EntityWire.MaxBatchBytes);
                Assert.Equal(12.5f, EntityWire.ReadBatch(ReaderOf(p), read));
            }
            Assert.Equal(100, read.Count);
            Assert.Equal(99u, read[98].NetId);
            Assert.True(read[98].HasAnim);
            Assert.Equal(99 * 7, read[98].AnimHash);
            Assert.False(read[99].HasAnim);
            Assert.True(read[99].Dead);
            Assert.False(read[98].Dead);
            Assert.True(read[99].Active);
            Assert.False(read[98].Active);
            Assert.True(read[99].CanHurt);
            Assert.False(read[98].CanHurt);
            Assert.True(read[95].ColliderEnabled);
            Assert.False(read[94].ColliderEnabled);
        }

        [Fact]
        public void EntityState_RoundTripsSpriteFlagsParryableAndChildren()
        {
            var states = new List<EntityState>
            {
                new EntityState
                {
                    NetId = 9,
                    PosX = 10,
                    PosY = -20,
                    RotZ = 180,
                    ScaleX = 1,
                    ScaleY = 1,
                    Active = true,
                    ColliderEnabled = true,
                    Parryable = true,
                    FlipX = true,
                    FlipY = true,
                    SpriteHidden = true,
                    Children = new List<EntityChildState>
                    {
                        new EntityChildState
                        {
                            Index = 2,
                            Active = true,
                            FlipX = false,
                            FlipY = true,
                            SpriteHidden = false,
                            HasCollider = true,
                            ColliderEnabled = false,
                            LocalPosX = 1.5f,
                            LocalPosY = 250f,
                            LocalRotZ = 45f,
                            LocalScaleX = 1.2f,
                            LocalScaleY = -1f
                        }
                    },
                    ExtraAnimLayers = new List<EntityAnimLayer>
                    {
                        new EntityAnimLayer
                        {
                            Layer = 1,
                            Weight = 1f,
                            Hash = -551234,
                            Time = 0.42f
                        }
                    }
                }
            };

            List<PacketWriter> packets = EntityWire.WriteBatches(5.5f, states);
            Assert.Single(packets);
            var read = new List<EntityState>();
            EntityWire.ReadBatch(ReaderOf(packets[0]), read);
            Assert.Single(read);
            EntityState s = read[0];
            Assert.True(s.Parryable);
            Assert.True(s.FlipX);
            Assert.True(s.FlipY);
            Assert.True(s.SpriteHidden);
            Assert.NotNull(s.Children);
            Assert.Single(s.Children);
            Assert.Equal(2, s.Children[0].Index);
            Assert.True(s.Children[0].Active);
            Assert.False(s.Children[0].FlipX);
            Assert.True(s.Children[0].FlipY);
            Assert.False(s.Children[0].SpriteHidden);
            Assert.True(s.Children[0].HasCollider);
            Assert.False(s.Children[0].ColliderEnabled);
            Assert.Equal(250f, s.Children[0].LocalPosY);
            Assert.Equal(45f, s.Children[0].LocalRotZ);
            Assert.Equal(1.2f, s.Children[0].LocalScaleX);
            Assert.Equal(-1f, s.Children[0].LocalScaleY);
            Assert.NotNull(s.ExtraAnimLayers);
            Assert.Single(s.ExtraAnimLayers);
            Assert.Equal(1, s.ExtraAnimLayers[0].Layer);
            Assert.Equal(1f, s.ExtraAnimLayers[0].Weight);
            Assert.Equal(-551234, s.ExtraAnimLayers[0].Hash);
            Assert.Equal(0.42f, s.ExtraAnimLayers[0].Time);
        }

        [Fact]
        public void EmptyBatch_SendsNothing()
        {
            Assert.Empty(EntityWire.WriteBatches(0f, new List<EntityState>()));
        }

        [Fact]
        public void Mirrors_UseTheHostIdAndCountAsSpawns()
        {
            var guest = new EntityRegistry<object>();
            var mirror = new object();
            Assert.True(guest.RegisterMirror(5, "A", mirror));
            Assert.False(guest.RegisterMirror(5, "A", new object())); // id taken
            Assert.False(guest.RegisterMirror(EntityRegistry<object>.SceneBits | 5, "A", new object())); // not a spawn id
            Assert.True(guest.TryGet(5, out object found));
            Assert.Same(mirror, found);
            Assert.Equal(1, guest.TotalSpawned);

            var host = new EntityRegistry<object>();
            for (int i = 0; i < 4; i++) host.RegisterSpawn("x", new object());
            host.RegisterSpawn("A", new object()); // id 5
            var guest2 = new EntityRegistry<object>();
            for (uint id = 1; id <= 4; id++) guest2.RegisterMirror(id, "x", new object());
            guest2.RegisterMirror(5, "A", new object());
            Assert.Equal(host.SpawnOrderHash, guest2.SpawnOrderHash);
        }
    }
}
