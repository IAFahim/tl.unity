using System;
using System.Collections.Generic;
using System.Linq;
using KindGame;
using NUnit.Framework;
using Unity.Collections;
using Unity.Entities;

namespace Tl.Unity.Library.Tests
{
    public sealed class TlLibraryTests
    {
        [Test]
        public void AssemblesTheKindGameLibraryLikeTlbFromBlobs()
        {
            using var blobs = new KindGameBlobs();
            using var library = new TlLibrary(blobs.Settings);
            var errors = new List<string>();
            var shuffled = blobs.Blobs.OrderBy(b => b.Value.Asset.Value.x).ToList();
            Assert.IsTrue(library.Add(shuffled, errors), string.Join("\n", errors));
            Assert.IsEmpty(errors);
            Assert.AreEqual(blobs.GameTlib, library.Bytes);
            for (var i = 0; i < blobs.Names.Count; i++)
                Assert.AreEqual(i + 1, library.IdOf(blobs.Assets[i]), blobs.Names[i]);
        }

        [Test]
        public void KeepsIdsAndSkipsWorkForKnownBlobs()
        {
            using var blobs = new KindGameBlobs();
            using var library = new TlLibrary();
            var errors = new List<string>();
            Assert.IsTrue(library.Add(blobs.Blobs.Take(4).ToList(), errors));
            var generation = library.Generation;
            Assert.IsFalse(library.Add(blobs.Blobs.Take(4).ToList(), errors));
            Assert.AreEqual(generation, library.Generation);
            Assert.IsTrue(library.Add(blobs.Blobs, errors));
            Assert.IsEmpty(errors);
            for (var i = 0; i < blobs.Names.Count; i++)
                Assert.AreEqual(i + 1, library.IdOf(blobs.Assets[i]), blobs.Names[i]);
        }

        [Test]
        public void FindNamesEveryTimelineByItsOwnNameAlsoWhenItArrivedLate()
        {
            using var blobs = new KindGameBlobs();
            using var library = new TlLibrary();
            var errors = new List<string>();
            Assert.IsTrue(library.Add(blobs.Blobs.Skip(1).ToList(), errors));
            Assert.IsTrue(library.Add(blobs.Blobs, errors), string.Join("\n", errors));
            for (var i = 0; i < blobs.Names.Count; i++)
                Assert.AreEqual(library.IdOf(blobs.Assets[i]), library.Find(blobs.Names[i]), blobs.Names[i]);
            Assert.AreEqual(blobs.Names.Count, library.Find(blobs.Names[0]));
            Assert.AreEqual(0, library.Find("no such timeline"));
            using var loaded = TlLibrary.FromBytes(blobs.GameTlib);
            for (var i = 0; i < blobs.Names.Count; i++)
                Assert.AreEqual(i + 1, loaded.Find(blobs.Names[i]), blobs.Names[i]);
            Assert.AreEqual(0, loaded.Find("no such timeline"));
        }

        [Test]
        public void ATimelineAddedLaterKeepsEveryEarlierId()
        {
            using var blobs = new KindGameBlobs();
            using var library = new TlLibrary();
            var errors = new List<string>();
            Assert.IsTrue(library.Add(blobs.Blobs.Skip(1).ToList(), errors));
            var before = blobs.Assets.Skip(1).Select(library.IdOf).ToList();
            Assert.IsTrue(library.Add(blobs.Blobs, errors), string.Join("\n", errors));
            Assert.IsEmpty(errors);
            Assert.AreEqual(before, blobs.Assets.Skip(1).Select(library.IdOf).ToList());
            Assert.AreEqual(blobs.Names.Count, library.IdOf(blobs.Assets[0]));
        }

        [Test]
        public void ATimelineAddedAfterAHighUnicodeNameKeepsBothIds()
        {
            using var blobs = new KindGameBlobs();
            using var library = new TlLibrary();
            using var first = TlTimelineBlobs.Create(blobs.Assets[0], blobs.TickRate, "￥", Tlb(blobs, 0), null, null);
            using var second = TlTimelineBlobs.Create(blobs.Assets[1], blobs.TickRate, "Walk", Tlb(blobs, 1), null, null);
            var errors = new List<string>();

            Assert.IsTrue(library.Add(new[] { first }, errors), string.Join("\n", errors));
            Assert.IsTrue(library.Add(new[] { second }, errors), string.Join("\n", errors));
            Assert.IsEmpty(errors);
            Assert.AreEqual(1, library.IdOf(blobs.Assets[0]));
            Assert.AreEqual(2, library.IdOf(blobs.Assets[1]));
            Assert.AreEqual(1, library.Find("￥"));
            Assert.AreEqual(2, library.Find("Walk"));
        }

        [Test]
        public void AChangedTimelineKeepsItsId()
        {
            using var blobs = new KindGameBlobs();
            using var faster = new KindGameBlobs(120);
            using var library = new TlLibrary();
            var errors = new List<string>();
            Assert.IsTrue(library.Add(blobs.Blobs, errors));
            var id = library.IdOf(blobs.Assets[2]);
            var changed = TlTimelineBlobs.Create(blobs.Assets[2], blobs.TickRate, blobs.Names[2], Tlb(blobs, 2), TlTimelineBlobs.ToArray(ref blobs.Blobs[2].Value.Kinds), new[] { new Hash128(1, 2, 3, 4) });
            var relaid = TlTimelineBlobs.Create(blobs.Assets[2], blobs.TickRate, blobs.Names[2], Tlb(blobs, 2), Array.Empty<byte>(), Array.Empty<Hash128>());
            try
            {
                Assert.AreNotEqual(blobs.Blobs[2].Value.Content, changed.Value.Content);
                Assert.IsTrue(library.Add(new[] { changed }, errors), string.Join("\n", errors));
                Assert.AreEqual(id, library.IdOf(blobs.Assets[2]));
                CollectionAssert.AreEqual(new[] { id }, library.Swapped);
                Assert.IsFalse(library.Add(new[] { relaid }, errors), "a version that reaches other kinds is not swapped in");
                Assert.AreEqual(1, errors.Count);
                StringAssert.Contains("adds or removes a type of track", errors[0]);
                errors.Clear();
                Assert.AreEqual(blobs.Names.Count, library.Count);
                Assert.IsFalse(library.Add(new[] { faster.Blobs[0] }, errors));
                Assert.AreEqual(1, errors.Count);
                StringAssert.Contains("120 ticks per second but the library runs at 60", errors[0]);
            }
            finally
            {
                changed.Dispose();
                relaid.Dispose();
            }
        }

        [TestCase(3, 2u, 3, 0u, false, false, 3)]
        [TestCase(0, 4u, 5, 1u, false, false, 0)]
        [TestCase(3, 4u, 3, 0u, true, false, 3)]
        [TestCase(3, 4u, 5, 0u, false, false, 3)]
        [TestCase(3, 4u, 3, 0u, false, true, 0)]
        public unsafe void SwapKeepsNextHistoryOnlyForAnUnchangedPredecessorAndCatalog(
            int pulse, uint duration, int replacementPulse, uint pulseAt, bool shiftCatalog, bool changeTarget, int rewoundStamina)
        {
            using var blobs = new KindGameBlobs(vaultStamina: pulse);
            using var nextBlobs = new KindGameBlobs(vaultDuration: duration, vaultStamina: replacementPulse,
                staminaAt: pulseAt, shiftCatalog: shiftCatalog, waltzSpeed: changeTarget ? 8f : 7f);
            using var replacement = new TlLibrary(nextBlobs.Settings);
            using var game = new KindWorld(1, false, world => FromBlobs(world, blobs));
            var row = game.Rows[0];
            if (pulse == 0)
                foreach (var type in StatChangeKind.Types) game.Entities.RemoveComponent(row, type);
            game.Start(0, KindWorld.Vault);
            for (var i = 0; i < 5; i++) game.Step();
            Assert.AreEqual(KindWorld.Waltz, game.Slots(0)[0].Timeline);
            Assert.AreEqual(0, game.Slots(0)[0].Tick);
            Assert.AreEqual(pulse, game.Stamina(0));
            Assert.IsFalse(game.Entities.GetBuffer<PlaybackSideState>(row, true)[0].History.Empty);

            using var published = game.Entities.CreateEntityQuery(typeof(TimelineLibrary));
            var ordinal = published.GetSingleton<TimelineLibrary>().View.Kinds.IndexOf("KindGame.StatChange");
            if (pulse == 0 || shiftCatalog)
            {
                var errors = new List<string>();
                Assert.IsTrue(replacement.Add(nextBlobs.Blobs, errors), string.Join("\n", errors));
                Republish(game, published, replacement, pulse == 0 ? new[] { KindWorld.Vault } : Array.Empty<ushort>());
            }
            else
            {
                var name = changeTarget ? "waltz" : "vault";
                var holder = game.Entities.CreateEntity(typeof(TlTimelineSet), typeof(TlUnregistered));
                game.Entities.GetBuffer<TlTimelineSet>(holder).Add(new TlTimelineSet { Blob = nextBlobs.Blobs[nextBlobs.Names.IndexOf(name)] });
                game.World.GetExistingSystem<TlTimelineRegisterSystem>().Update(game.World.Unmanaged);
            }
            var view = published.GetSingleton<TimelineLibrary>().View;
            Assert.AreEqual(duration, view.Timelines[KindWorld.Vault - 1].Duration);
            if (shiftCatalog) Assert.AreEqual(ordinal + 1, view.Kinds.IndexOf("KindGame.StatChange"));
            Assert.AreEqual(changeTarget, game.Entities.GetBuffer<PlaybackSideState>(row, true).Length != 0);

            if (changeTarget) game.Step(false);
            game.Step(false);
            if (changeTarget)
            {
                Assert.AreEqual(KindWorld.Vault, game.Slots(0)[0].Timeline);
                Assert.AreEqual(3, game.Slots(0)[0].Tick);
                Assert.AreEqual(3, game.Stamina(0));
                for (var i = 0; i < 3; i++) game.Step(false);
                Assert.AreEqual(0, game.Slots(0)[0].Tick);
            }
            else
            {
                for (var i = 0; i < 4; i++) game.Step(false);
                Assert.IsFalse(Array.Exists(game.Slots(0), slot => slot.Timeline == KindWorld.Vault));
            }
            Assert.AreEqual(rewoundStamina, game.Stamina(0));
        }

        static unsafe void Republish(KindWorld game, EntityQuery published, TlLibrary next, ushort[] swapped)
        {
            game.Entities.CompleteAllTrackedJobs();
            var previous = game.Entities.GetComponentData<TlLibraryHandle>(published.GetSingletonEntity()).Library;
            var changes = previous.ChangesTo(next.Bytes);
            var component = next.Component;
            component.Generation = published.GetSingleton<TimelineLibrary>().Generation + 1;
            published.SetSingleton(component);
            var index = component.Kinds;
            ref var state = ref game.World.Unmanaged.ResolveSystemStateRef(game.TickHandle);
            var handles = default(KindHandleSet);
            for (var k = 0; k < index.KindCount; k++)
                if ((index.Bound & (1ul << k)) != 0)
                    KindHandleSet.Put(ref handles, k, state.GetDynamicComponentTypeHandle(index.EntryTypes[k]), state.GetDynamicComponentTypeHandle(index.ActiveTypes[k]));
            using var ids = new NativeArray<ushort>(swapped, Allocator.TempJob);
            using var targets = game.Entities.CreateEntityQuery(ComponentType.ReadWrite<Playback>());
            fixed (ulong* changed = changes)
                new TlTimelineSwapJob
                {
                    Index = index,
                    Handles = handles,
                    PlaybackHandle = state.GetBufferTypeHandle<Playback>(false),
                    SideHandle = state.GetBufferTypeHandle<PlaybackSideState>(false),
                    PlayingHandle = state.GetComponentTypeHandle<TimelinePlaying>(false),
                    ClockHandle = state.GetComponentTypeHandle<TimelineClock>(true),
                    Swapped = ids,
                    Changes = changed,
                    ChangeCount = changes.Length,
                }.Run(targets);
        }

        [Test]
        public void AWorldGetsItsLibraryFromTimelineSetsAndHashesLikeTheLegacyRoute()
        {
            using var blobs = new KindGameBlobs();
            using (var game = new KindWorld(KindScript.Rows, false, world => FromBlobs(world, blobs)))
                Assert.AreEqual(KindScript.Pinned, KindScript.Play(game, KindScript.Steps));
            using (var game = new KindWorld(KindScript.Rows, true, world => FromBlobs(world, blobs)))
                Assert.AreEqual(KindScript.EventsPinned, KindScript.PlayEvents(game, KindScript.Steps));
        }

        [Test]
        public void ARegisteredWorldUpdatesWithoutAllocating()
        {
            using var blobs = new KindGameBlobs();
            using var game = new KindWorld(1, false, world => FromBlobs(world, blobs));
            var library = game.World.GetExistingSystem<TlLibrarySystem>();
            var register = game.World.GetExistingSystem<TlTimelineRegisterSystem>();
            for (var i = 0; i < 8; i++)
            {
                library.Update(game.World.Unmanaged);
                register.Update(game.World.Unmanaged);
                game.Step();
            }
            game.Entities.CompleteAllTrackedJobs();
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < 64; i++)
            {
                library.Update(game.World.Unmanaged);
                register.Update(game.World.Unmanaged);
                game.Step();
            }
            game.Entities.CompleteAllTrackedJobs();
            var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.AreEqual(0L, allocated);
        }

        static SystemHandle FromBlobs(World world, KindGameBlobs blobs)
        {
            var library = world.CreateSystem<TlLibrarySystem>();
            var register = world.CreateSystem<TlTimelineRegisterSystem>();
            var manager = world.EntityManager;
            var holders = new Entity[3];
            for (var h = 0; h < holders.Length; h++)
            {
                holders[h] = manager.CreateEntity(typeof(TlTimelineSet), typeof(TlUnregistered));
                var set = manager.GetBuffer<TlTimelineSet>(holders[h]);
                for (var i = h; i < blobs.Blobs.Count; i += 2)
                    set.Add(new TlTimelineSet { Blob = blobs.Blobs[i] });
            }
            library.Update(world.Unmanaged);
            register.Update(world.Unmanaged);
            using var query = manager.CreateEntityQuery(typeof(TimelineLibrary));
            Assert.AreEqual(1, query.CalculateEntityCount());
            Assert.AreEqual(blobs.Names.Count, query.GetSingleton<TimelineLibrary>().View.TimelineCount);
            foreach (var holder in holders)
            {
                Assert.IsFalse(manager.IsComponentEnabled<TlUnregistered>(holder));
                var set = manager.GetBuffer<TlTimelineSet>(holder);
                for (var i = 0; i < set.Length; i++)
                    Assert.AreEqual(blobs.Names.IndexOf(TlTimelineBlobs.NameOf(ref set[i].Blob.Value)) + 1, set[i].Id);
            }
            using var index = manager.CreateEntityQuery(typeof(TlLibraryIndex));
            Assert.AreEqual(KindWorld.Vault, index.GetSingleton<TlLibraryIndex>().IdOf(KindGameBlobs.AssetOf("vault")));
            return library;
        }

        static byte[] Tlb(KindGameBlobs blobs, int index) => TlTimelineBlobs.ToArray(ref blobs.Blobs[index].Value.Tlb);
    }
}
