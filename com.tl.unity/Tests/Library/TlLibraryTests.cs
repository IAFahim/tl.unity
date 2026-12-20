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

        [TestCase("duration", 3)]
        [TestCase("new pulse", 0)]
        [TestCase("catalog", 3)]
        [TestCase("delta", 3)]
        [TestCase("successor", 3)]
        [TestCase("unrelated", 3)]
        [TestCase("identical publication", 3)]
        [TestCase("known blob", 0)]
        [TestCase("payload", 0)]
        [TestCase("binding", 3)]
        [TestCase("recreate", 0)]
        [TestCase("recreate without publication", 0)]
        public unsafe void PublishingStartsFreshNextHistory(string edit, int rewoundStamina)
        {
            var addsPulse = edit == "new pulse" || edit == "recreate";
            var pulse = addsPulse ? 0 : edit == "payload" || edit == "binding" ? 5 : 3;
            var duration = edit == "duration" ? 2u : 4u;
            using var blobs = new KindGameBlobs(vaultStamina: pulse, staminaAt: edit == "payload" ? 1u : 0u,
                omitVaultKinds: edit == "payload", bindVaultStamina: edit == "binding");
            using var nextBlobs = new KindGameBlobs(vaultDuration: duration,
                vaultStamina: edit == "delta" || addsPulse ? 5 : pulse,
                staminaAt: edit == "payload" || addsPulse ? 1u : 0u, shiftCatalog: edit == "catalog",
                waltzSpeed: edit == "successor" ? 8f : 7f, jumpStamina: edit == "unrelated" ? -2 : -1);
            using var replacement = new TlLibrary(nextBlobs.Settings);
            using var parameters = new ParamTable(1, 1, 1);
            using var game = new KindWorld(1, false, world => FromBlobs(world, blobs));
            var row = game.Rows[0];
            if (pulse == 0 || edit == "payload")
                foreach (var type in StatChangeKind.Types) game.Entities.RemoveComponent(row, type);
            using var published = game.Entities.CreateEntityQuery(typeof(TimelineLibrary));
            var previous = published.GetSingleton<TimelineLibrary>();
            var ordinal = previous.View.Kinds.IndexOf("KindGame.StatChange");
            if (edit == "binding")
            {
                parameters.SetLayout(0, parameters.AddLayout(new ushort[] { 0 }));
                parameters.ValuesOf(0)[0] = 3;
                game.Entities.AddComponentData(row, new TimelineParamRow { Value = 0 });
                var holder = game.Entities.CreateEntity();
                game.Entities.AddComponentData(holder, TimelineParams.For(previous.Kinds, parameters.Rows));
            }
            game.Start(0, KindWorld.Vault);
            for (var i = 0; i < 5; i++) game.Step();
            Assert.AreEqual(KindWorld.Waltz, game.Slots(0)[0].Timeline);
            Assert.AreEqual(0, game.Slots(0)[0].Tick);
            Assert.AreEqual(edit == "payload" ? 0 : edit == "binding" ? 3 : pulse, game.Stamina(0));
            Assert.IsFalse(game.Entities.GetBuffer<PlaybackSideState>(row, true)[0].History.Empty);

            if (edit == "recreate" || edit == "recreate without publication")
                game.RecreateTickSystem();
            if (addsPulse || edit == "payload" || edit == "catalog" || edit == "identical publication")
            {
                var errors = new List<string>();
                Assert.IsTrue(replacement.Add(nextBlobs.Blobs, errors), string.Join("\n", errors));
                Republish(game, published, replacement, Array.Empty<ushort>());
            }
            else
            {
                var name = edit == "successor" ? "waltz" : edit == "unrelated" ? "jump" : "vault";
                Register(game, nextBlobs, name);
            }
            var current = published.GetSingleton<TimelineLibrary>();
            Assert.AreEqual(duration, current.View.Timelines[KindWorld.Vault - 1].Duration);
            if (edit == "catalog") Assert.AreEqual(ordinal + 1, current.View.Kinds.IndexOf("KindGame.StatChange"));
            var kept = edit == "known blob" || edit == "recreate without publication";
            Assert.AreEqual(kept, previous.Generation == current.Generation, "published generation");
            Assert.AreEqual(kept, game.Entities.GetBuffer<PlaybackSideState>(row, true).Length != 0, "saved history");

            if (edit == "successor") game.Step(false);
            game.Step(false);
            Assert.AreEqual(kept, Array.Exists(game.Slots(0), slot => slot.Timeline == KindWorld.Vault));
            for (var i = 0; i < 3; i++) game.Step(false);
            Assert.AreEqual(rewoundStamina, game.Stamina(0));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void PublishingAtTickZeroKeepsTheAppliedPulse(bool removeKindSection)
        {
            using var blobs = new KindGameBlobs();
            using var nextBlobs = new KindGameBlobs(jumpStamina: -2, omitAllKinds: removeKindSection);
            using var replacement = new TlLibrary(nextBlobs.Settings);
            using var game = new KindWorld(1, false, world => FromBlobs(world, blobs));
            game.Start(0, KindWorld.Jump);
            game.Step();
            Assert.AreEqual(0, game.Slots(0)[0].Tick);
            Assert.AreEqual(-1, game.Stamina(0));

            if (removeKindSection)
            {
                using var published = game.Entities.CreateEntityQuery(typeof(TimelineLibrary));
                var errors = new List<string>();
                Assert.IsTrue(replacement.Add(nextBlobs.Blobs, errors), string.Join("\n", errors));
                Assert.IsTrue(replacement.Component.View.Kinds.IsEmpty);
                Republish(game, published, replacement, new[] { KindWorld.Jump });
                using var targets = game.Entities.CreateEntityQuery(ComponentType.ReadWrite<Playback>());
                var advance = new TimelineAdvanceJob
                {
                    View = replacement.Component.View,
                    PlaybackHandle = game.Entities.GetBufferTypeHandle<Playback>(false),
                    SideHandle = game.Entities.GetBufferTypeHandle<PlaybackSideState>(false),
                    Backward = true,
                };
                advance.Run(targets);
            }
            else
            {
                Register(game, nextBlobs, "jump");
                game.Step(false);
            }
            Assert.AreEqual(0, game.Entities.GetBuffer<PlaybackSideState>(game.Rows[0], true).Length);
            Assert.AreEqual(0, game.Slots(0)[0].Tick);
            Assert.AreEqual(-1, game.Stamina(0));
        }

        [TestCase("public")]
        [TestCase("disabled")]
        [TestCase("reach")]
        [TestCase("marker")]
        public void RewindKeepsOnlyTheNewLibraryHistory(string change)
        {
            using var blobs = new KindGameBlobs(vaultStamina: change == "marker" ? 0 : 3,
                vaultMarker: change == "marker" ? 3 : 0);
            using var nextBlobs = new KindGameBlobs(vaultStamina: change == "marker" ? 0 : 5,
                omitVaultKinds: change == "reach");
            using var replacement = new TlLibrary(nextBlobs.Settings);
            using var game = new KindWorld(1, false, world => FromBlobs(world, blobs));
            var row = game.Rows[0];
            game.Start(0, KindWorld.Vault);
            for (var i = 0; i < 5; i++) game.Step();
            Assert.AreEqual(KindWorld.Waltz, game.Slots(0)[0].Timeline);
            Assert.AreEqual(0, game.Slots(0)[0].Tick);
            Assert.AreEqual(3, game.Stamina(0));
            Assert.IsFalse(game.Entities.GetBuffer<PlaybackSideState>(row, true)[0].History.Empty);

            using var published = game.Entities.CreateEntityQuery(typeof(TimelineLibrary));
            var generation = published.GetSingleton<TimelineLibrary>().Generation;
            if (change == "disabled")
            {
                game.Entities.SetEnabled(row, false);
                Register(game, nextBlobs, "vault");
                Assert.IsTrue(game.Entities.HasComponent<Disabled>(row));
                game.Entities.SetEnabled(row, true);
            }
            else
            {
                var errors = new List<string>();
                Assert.IsTrue(replacement.Add(nextBlobs.Blobs, errors), string.Join("\n", errors));
                if (change == "reach")
                {
                    foreach (var type in StatChangeKind.Types) game.Entities.RemoveComponent(row, type);
                    game.RecreateTickSystem();
                    Assert.IsFalse(game.Entities.HasComponent<StatChangeEntry>(row));
                }
                var holder = published.GetSingletonEntity();
                game.Entities.RemoveComponent(holder, typeof(TimelineLibrary));
                game.Entities.RemoveComponent(holder, typeof(TimelineStep));
                replacement.Publish(game.Entities);
            }
            game.Step(false);
            Assert.IsFalse(Array.Exists(game.Slots(0), slot => slot.Timeline == KindWorld.Vault));
            for (var i = 0; i < 5; i++) game.Step(false);
            Assert.AreEqual(3, game.Stamina(0));
            Assert.AreNotEqual(generation, published.GetSingleton<TimelineLibrary>().Generation);
            Assert.AreEqual(0, game.Entities.GetBuffer<PlaybackSideState>(row, true).Length);
        }

        [TestCase(false)]
        [TestCase(true)]
        public unsafe void ParameterRebindingKeepsTheNextReturnPoint(bool removeParameters)
        {
            using var blobs = new KindGameBlobs(vaultStamina: 5, bindVaultStamina: true);
            using var game = new KindWorld(1, false, world => FromBlobs(world, blobs));
            using var parameters = new ParamTable(1, 1, 1);
            parameters.SetLayout(0, parameters.AddLayout(new ushort[] { 0 }));
            parameters.ValuesOf(0)[0] = 3;
            var row = game.Rows[0];
            game.Entities.AddComponentData(row, new TimelineParamRow { Value = 0 });
            using var published = game.Entities.CreateEntityQuery(typeof(TimelineLibrary));
            var holder = game.Entities.CreateEntity(typeof(TimelineParams));
            game.Entities.SetComponentData(holder, TimelineParams.For(published.GetSingleton<TimelineLibrary>().Kinds, parameters.Rows));
            game.Start(0, KindWorld.Vault);
            for (var i = 0; i < 5; i++) game.Step();
            Assert.AreEqual(3, game.Stamina(0));
            Assert.AreEqual(KindWorld.Waltz, game.Slots(0)[0].Timeline);

            if (removeParameters) game.Entities.SetComponentData(holder, default(TimelineParams));
            else parameters.SetLayout(0, 0);
            game.Step(false);
            Assert.AreEqual(KindWorld.Vault, game.Slots(0)[0].Timeline);
            Assert.AreEqual(3, game.Slots(0)[0].Tick);
            Assert.AreEqual(3, game.Stamina(0));
        }

        [Test]
        public void EventCleanupFindsNewHoldersAcrossArchetypesWithoutClearingPlayback()
        {
            using var world = new World("timeline event cleanup");
            var manager = world.EntityManager;
            var events = world.CreateSystem<TimelineEventSystem>();
            events.Update(world.Unmanaged);
            var first = manager.CreateEntity(typeof(ClosedPlayback));
            manager.GetBuffer<ClosedPlayback>(first).Add(new ClosedPlayback { Slot = 1 });
            events.Update(world.Unmanaged);
            Assert.AreEqual(0, manager.GetBuffer<ClosedPlayback>(first).Length);

            var second = manager.CreateEntity(typeof(ClosedPlayback), typeof(Playback));
            manager.GetBuffer<Playback>(second).Add(new Playback { Timeline = 2, Tick = 7 });
            manager.GetBuffer<ClosedPlayback>(first).Add(new ClosedPlayback { Slot = 2 });
            manager.GetBuffer<ClosedPlayback>(second).Add(new ClosedPlayback { Slot = 3 });
            events.Update(world.Unmanaged);
            Assert.AreEqual(0, manager.GetBuffer<ClosedPlayback>(first).Length);
            Assert.AreEqual(0, manager.GetBuffer<ClosedPlayback>(second).Length);
            Assert.AreEqual(7, manager.GetBuffer<Playback>(second)[0].Tick);
        }

        [Test]
        public void PublicKindFreeAdvanceKeepsThePublishedReturnPointAfterRebinding()
        {
            var names = new[] { "first", "second" };
            var manifest = global::Tl.Gen.Tlb.LibraryBake.Manifest(names, Array.Empty<string>(), 60);
            var first = new global::Tl.Gen.Tlb.TypedTimeline { Name = names[0], Duration = 3, Next = names[1] };
            var second = new global::Tl.Gen.Tlb.TypedTimeline { Name = names[1], Duration = 3 };
            using var library = TlLibrary.FromBytes(LibraryAssembler.Assemble(new[]
            {
                new LibraryPart { Name = names[0], Tlb = global::Tl.Gen.Tlb.LibraryBake.BakeTyped(first, manifest), Next = 2 },
                new LibraryPart { Name = names[1], Tlb = global::Tl.Gen.Tlb.LibraryBake.BakeTyped(second, manifest) },
            }, 60, LibrarySettings.Default));
            using var world = new World("kind-free return point");
            using var parameters = new ParamTable(1, 1, 1);
            var manager = world.EntityManager;
            var holder = library.Publish(manager);
            manager.AddComponentData(holder, TimelineParams.For(library.Component.Kinds, parameters.Rows));
            var row = manager.CreateEntity(typeof(Playback), typeof(PlaybackSideState), typeof(TimelineParamRow));
            manager.GetBuffer<Playback>(row).Add(new Playback { Timeline = 1, Tick = 2 });
            var handle = world.CreateSystem<TimelineAdvanceSystem>();
            handle.Update(world.Unmanaged);
            Assert.AreEqual(2, manager.GetBuffer<Playback>(row)[0].Timeline);

            parameters.SetLayout(0, parameters.AddLayout(new ushort[] { 0 }));
            using var query = manager.CreateEntityQuery(ComponentType.ReadWrite<Playback>());
            ref var state = ref world.Unmanaged.ResolveSystemStateRef(handle);
            TimelineJobs.ScheduleAdvance(ref state, query, library.Component.View, false, state.Dependency).Complete();
            var restored = manager.GetBuffer<Playback>(row)[0];
            Assert.AreEqual(1, restored.Timeline);
            Assert.AreEqual(2, restored.Tick);
        }

        [Test]
        public void RewindDropsTheReturnPointWhenThePredecessorIsUnreachable()
        {
            using var blobs = new KindGameBlobs(vaultStamina: 3);
            using var game = new KindWorld(1, false, world => FromBlobs(world, blobs));
            game.Start(0, KindWorld.Vault);
            for (var i = 0; i < 5; i++) game.Step();
            Assert.AreEqual(KindWorld.Waltz, game.Slots(0)[0].Timeline);
            var row = game.Rows[0];
            Assert.IsFalse(game.Entities.GetBuffer<PlaybackSideState>(row, true)[0].History.Empty);

            foreach (var type in StatChangeKind.Types) game.Entities.RemoveComponent(row, type);
            game.RecreateTickSystem();
            game.Step(false);
            Assert.IsFalse(Array.Exists(game.Slots(0), slot => slot.Timeline == KindWorld.Vault));
            Assert.AreEqual(3, game.Stamina(0));
        }

        [Test]
        public void TickRejectsRawLibraryReplacementBeforeFollowingTheReturnPoint()
        {
            using var blobs = new KindGameBlobs(vaultStamina: 3);
            using var replacement = new TlLibrary(blobs.Settings);
            var errors = new List<string>();
            Assert.IsTrue(replacement.Add(new[] { blobs.Blobs[blobs.Names.IndexOf("waltz")] }, errors), string.Join("\n", errors));
            using var game = new KindWorld(1, false, world => FromBlobs(world, blobs));
            game.Start(0, KindWorld.Vault);
            for (var i = 0; i < 5; i++) game.Step();
            Assert.AreEqual(KindWorld.Waltz, game.Slots(0)[0].Timeline);
            using var published = game.Entities.CreateEntityQuery(typeof(TimelineLibrary));
            var component = replacement.Component;
            component.Generation = published.GetSingleton<TimelineLibrary>().Generation + 1;
            published.SetSingleton(component);

            var error = Assert.Throws<InvalidOperationException>(() => game.Step(false));
            StringAssert.Contains("TlLibrary.Publish", error.Message);
            Assert.AreEqual(3, game.Stamina(0));
            replacement.Publish(game.Entities);
            game.Step(false);
            Assert.AreEqual(3, game.Stamina(0));
        }

        [Test]
        public void RegisterRebindsEverySlotAfterAnExternalLibraryPublishesToTheHolder()
        {
            using var original = new KindGameBlobs();
            using var longer = new KindGameBlobs(vaultDuration: 12);
            using var changed = new KindGameBlobs(waltzSpeed: 8);
            using var external = new TlLibrary(longer.Settings);
            using var game = new KindWorld(1, false, world => FromBlobs(world, original));
            var errors = new List<string>();
            Assert.IsTrue(external.Add(longer.Blobs, errors), string.Join("\n", errors));
            external.Publish(game.Entities);
            game.Start(0, KindWorld.Vault, 8);
            game.Step();
            Assert.AreEqual(8, game.Slots(0)[0].Tick);

            Register(game, changed, "waltz");
            Assert.AreEqual(3, game.Slots(0)[0].Tick);
        }

        [Test]
        public void RegisterRebindsEveryTimelineChangedByStagedAdds()
        {
            using var original = new KindGameBlobs(vaultDuration: 12);
            using var shorter = new KindGameBlobs(vaultDuration: 4);
            using var changed = new KindGameBlobs(waltzSpeed: 8);
            using var game = new KindWorld(1, false, world => FromBlobs(world, original));
            game.Start(0, KindWorld.Vault, 8);
            game.Step();
            using var handles = game.Entities.CreateEntityQuery(typeof(TlLibraryHandle));
            var library = handles.GetSingleton<TlLibraryHandle>().Library;
            var errors = new List<string>();
            Assert.IsTrue(library.Add(new[] { shorter.Blobs[shorter.Names.IndexOf("vault")] }, errors), string.Join("\n", errors));
            Assert.AreEqual(8, game.Slots(0)[0].Tick);

            Register(game, changed, "waltz");

            Assert.AreEqual(3, game.Slots(0)[0].Tick);
        }

        [Test]
        public void ACloneCannotUseHistoryFromBeforeItsLibraryWasPublished()
        {
            using var blobs = new KindGameBlobs(vaultStamina: 3);
            using var nextBlobs = new KindGameBlobs(vaultStamina: 5);
            using var game = new KindWorld(1, false, world => FromBlobs(world, blobs));
            game.Start(0, KindWorld.Vault);
            for (var i = 0; i < 5; i++) game.Step();
            var prefab = game.Rows[0];
            Assert.AreEqual(KindWorld.Waltz, game.Slots(0)[0].Timeline);
            game.Entities.AddComponent<Prefab>(prefab);
            Register(game, nextBlobs, "vault");
            game.Rows[0] = game.Entities.Instantiate(prefab);

            game.Step(false);
            Assert.IsFalse(Array.Exists(game.Slots(0), slot => slot.Timeline == KindWorld.Vault));
            for (var i = 0; i < 5; i++) game.Step(false);
            Assert.AreEqual(3, game.Stamina(0));
        }

        [TestCase(false)]
        [TestCase(true)]
        public unsafe void ACloneRewindsLikeAFreshPlaybackAfterANextHandover(bool publish)
        {
            using var blobs = new KindGameBlobs(vaultStamina: 3, staminaAt: 1);
            using var nextBlobs = new KindGameBlobs(vaultStamina: 5);
            using var game = new KindWorld(2, false, world => FromBlobs(world, blobs));
            game.Start(0, KindWorld.Vault);
            for (var i = 0; i < 4; i++) game.Step();
            game.Start(1, KindWorld.Waltz);
            game.Step();
            var prefab = game.Rows[0];
            Assert.AreEqual(KindWorld.Vault, game.Entities.GetBuffer<PlaybackSideState>(prefab, true)[0].History.Predecessor);
            game.Entities.SetComponentData(game.Rows[1], new Movement_StaminaData { Value = new Stamina { Value = 3 } });
            game.Entities.SetComponentData(game.Rows[1], new Movement_MotionData { Value = game.Motion(0) });
            game.Entities.AddComponent<Prefab>(prefab);
            if (publish)
            {
                Register(game, nextBlobs, "vault");
                Assert.AreEqual(0, game.Entities.GetBuffer<PlaybackSideState>(prefab, true).Length);
            }
            game.Rows[0] = game.Entities.Instantiate(prefab);

            Assert.AreEqual(KindWorld.Waltz, game.Slots(0)[0].Timeline);
            Assert.AreEqual(0, game.Slots(0)[0].Tick);
            Assert.AreEqual(3, game.Stamina(0));
            ulong SlotHash(Entity row)
            {
                var slot = default(global::Tl.Playback);
                var count = TimelineTicks.Read(game.Entities, row, &slot, 1);
                var hash = global::Tl.TlStateHash.Begin();
                TimelineSlots.Hash(ref hash, game.Entities, row, &slot, count);
                return hash.Value;
            }
            if (!publish) Assert.AreNotEqual(SlotHash(game.Rows[1]), SlotHash(prefab));
            Assert.AreEqual(SlotHash(game.Rows[1]), SlotHash(game.Rows[0]));
            for (var step = 0; step < 6; step++)
            {
                game.Step(false);
                CollectionAssert.AreEqual(game.Slots(1), game.Slots(0));
                Assert.AreEqual(game.Motion(1), game.Motion(0));
                Assert.AreEqual(game.Stamina(1), game.Stamina(0));
                Assert.AreEqual(KindWorld.Waltz, game.Slots(0)[0].Timeline);
                Assert.AreEqual(0, game.Slots(0)[0].Tick);
                Assert.AreEqual(3, game.Stamina(0));
            }
            Assert.AreEqual(0, game.Entities.GetBuffer<PlaybackSideState>(game.Rows[0], true).Length);
        }

        [Test]
        public void RepublishingAKeyedPrefabKeepsItsInstanceKeyAndClearsItsHistory()
        {
            using var blobs = new KindGameBlobs();
            using var control = new KindWorld(1, false, world => FromBlobs(world, blobs));
            using var republished = new KindWorld(1, false, world => FromBlobs(world, blobs));
            using var library = TlLibrary.FromBytes(blobs.GameTlib);
            foreach (var game in new[] { control, republished })
            {
                var prefab = game.Rows[0];
                game.Entities.GetBuffer<TimelineRequest>(prefab).Add(TimelineRequest.Start(0, KindWorld.Vault, 0, 42));
                for (var tick = 0; tick < 5; tick++) game.Step();
                Assert.AreEqual(KindWorld.Waltz, game.Slots(0)[0].Timeline);
                Assert.AreEqual(KindWorld.Vault, game.Entities.GetBuffer<PlaybackSideState>(prefab, true)[0].History.Predecessor);
                game.Entities.AddComponent<Prefab>(prefab);
                if (game == republished)
                {
                    library.Publish(game.Entities);
                    var side = game.Entities.GetBuffer<PlaybackSideState>(prefab, true)[0];
                    Assert.IsTrue(side.History.Empty);
                    Assert.AreEqual(42u, side.InstanceKey);
                }
                var row = game.Entities.Instantiate(prefab);
                game.Rows[0] = row;
                game.Entities.GetBuffer<TimelineRequest>(row).Add(TimelineRequest.StopInstance(0, 42));
                game.Step();
                game.Step();
            }
            CollectionAssert.IsEmpty(System.Array.FindAll(control.Slots(0), slot => slot.Timeline != 0));
            CollectionAssert.AreEqual(control.Slots(0), republished.Slots(0));
            Assert.AreEqual(control.Stamina(0), republished.Stamina(0));
        }

        [TestCase("move", false)]
        [TestCase("move", true)]
        [TestCase("copy", false)]
        [TestCase("copy", true)]
        [TestCase("clone", false)]
        [TestCase("clone", true)]
        public void AKindFreeEntityRewindsLikeAFreshPlaybackAfterTransferOrClone(string transfer, bool standalone)
        {
            var clone = transfer == "clone";
            using var first = new KindGameBlobs(omitAllKinds: true);
            using var changed = new KindGameBlobs(vaultDuration: 5, omitAllKinds: true);
            using var source = new World("source");
            using var destination = new World("destination");
            using var sourceLibrary = TlLibrary.FromBytes(first.GameTlib);
            using var library = new TlLibrary(changed.Settings);
            var errors = new List<string>();
            Assert.IsTrue(library.Add(changed.Blobs, errors), string.Join("\n", errors));
            var into = destination.EntityManager;
            var holder = standalone ? Entity.Null : library.Publish(into);
            var from = clone ? into : source.EntityManager;
            var activeView = clone ? library.Component.View : sourceLibrary.Component.View;
            var runningWorld = clone ? destination : source;
            var scheduling = runningWorld.CreateSystem<TimelineAdvanceSystem>();
            ref var state = ref runningWorld.Unmanaged.ResolveSystemStateRef(scheduling);
            var row = from.CreateEntity(typeof(Playback), typeof(PlaybackSideState));
            from.GetBuffer<Playback>(row).Add(new Playback { Timeline = KindWorld.Vault, Tick = clone ? (ushort)4 : (ushort)3, Flags = global::Tl.PlaybackFlags.HasSideState });
            from.GetBuffer<PlaybackSideState>(row).Add(new PlaybackSideState { InstanceKey = 42 });
            using var movers = from.CreateEntityQuery(typeof(Playback));
            TimelineJobs.ScheduleAdvance(ref state, movers, activeView, true, default).Complete();
            var history = from.GetBuffer<PlaybackSideState>(row, true)[0].History;
            Assert.AreEqual(KindWorld.Vault, history.Predecessor);
            Assert.AreEqual(clone && !standalone ? library.Generation : 0u, history.Generation);
            var current = from.GetBuffer<Playback>(row, true)[0];
            Assert.AreEqual(KindWorld.Waltz, current.Timeline);
            Assert.AreEqual(0, current.Tick);

            var fresh = into.CreateEntity(typeof(Playback), typeof(PlaybackSideState));
            into.GetBuffer<Playback>(fresh).Add(current);
            into.GetBuffer<PlaybackSideState>(fresh).Add(new PlaybackSideState { InstanceKey = 42 });
            Entity transferred;
            if (clone)
            {
                from.AddComponent<Prefab>(row);
                transferred = into.Instantiate(row);
            }
            else if (transfer == "copy")
            {
                using var original = new NativeArray<Entity>(new[] { row }, Allocator.Temp);
                using var copied = new NativeArray<Entity>(1, Allocator.Temp);
                TimelineTicks.CopyEntitiesFrom(into, from, original, copied);
                transferred = copied[0];
                Assert.AreEqual(history, from.GetBuffer<PlaybackSideState>(row, true)[0].History);
            }
            else
            {
                TimelineTicks.MoveEntitiesFrom(into, out var moved, from, movers);
                using var movedRows = moved;
                Assert.AreEqual(1, movedRows.Length);
                transferred = movedRows[0];
                if (standalone) Assert.AreEqual(row, transferred);
            }
            if (standalone)
            {
                var rewinding = destination.GetOrCreateSystem<TimelineAdvanceSystem>();
                ref var rewindState = ref destination.Unmanaged.ResolveSystemStateRef(rewinding);
                using var rewinders = into.CreateEntityQuery(typeof(Playback));
                TimelineJobs.ScheduleAdvance(ref rewindState, rewinders, activeView, false, default).Complete();
            }
            else
            {
                into.SetComponentData(holder, new TimelineStep { Forward = false });
                destination.GetOrCreateSystem<TimelineAdvanceSystem>().Update(destination.Unmanaged);
            }
            var playback = into.GetBuffer<Playback>(transferred, true)[0];
            Assert.AreEqual(into.GetBuffer<Playback>(fresh, true)[0], playback);
            Assert.AreEqual(KindWorld.Waltz, playback.Timeline);
            Assert.AreEqual(0, playback.Tick);
            var side = into.GetBuffer<PlaybackSideState>(transferred, true)[0];
            Assert.IsTrue(side.History.Empty);
            Assert.AreEqual(42u, side.InstanceKey);
        }

        [Test]
        public void ForgetReturnPointsDropsOrphansAndHandlesLargeBatchTransfers()
        {
            using var blobs = new KindGameBlobs(omitAllKinds: true);
            using var sourceLibrary = TlLibrary.FromBytes(blobs.GameTlib);
            using var source = new World("source");
            using var destination = new World("destination");
            var from = source.EntityManager;
            var into = destination.EntityManager;
            var scheduling = source.CreateSystem<TimelineAdvanceSystem>();
            ref var state = ref source.Unmanaged.ResolveSystemStateRef(scheduling);

            var template = from.CreateEntity(typeof(Playback), typeof(PlaybackSideState));
            from.GetBuffer<Playback>(template).Add(new Playback { Timeline = KindWorld.Vault, Tick = 3, Flags = global::Tl.PlaybackFlags.HasSideState });
            from.GetBuffer<PlaybackSideState>(template).Add(new PlaybackSideState { InstanceKey = 42 });
            using var movers = from.CreateEntityQuery(typeof(Playback));
            TimelineJobs.ScheduleAdvance(ref state, movers, sourceLibrary.Component.View, true, default).Complete();
            var templateHistory = from.GetBuffer<PlaybackSideState>(template, true)[0].History;
            Assert.IsFalse(templateHistory.Empty);

            var orphanRow = from.Instantiate(template);
            from.GetBuffer<PlaybackSideState>(orphanRow).Add(new PlaybackSideState { Slot = 5, InstanceKey = 99, History = templateHistory });
            using var orphanRows = new NativeArray<Entity>(new[] { orphanRow }, Allocator.Temp);
            using var orphanCopies = new NativeArray<Entity>(1, Allocator.Temp);
            TimelineTicks.CopyEntitiesFrom(into, from, orphanRows, orphanCopies);
            var orphanSide = into.GetBuffer<PlaybackSideState>(orphanCopies[0], true);
            Assert.AreEqual(1, orphanSide.Length);
            Assert.AreEqual(0, orphanSide[0].Slot);
            Assert.AreEqual(42u, orphanSide[0].InstanceKey);
            Assert.IsTrue(orphanSide[0].History.Empty);
            Assert.AreNotEqual(global::Tl.PlaybackFlags.None, into.GetBuffer<Playback>(orphanCopies[0], true)[0].Flags & global::Tl.PlaybackFlags.HasSideState);
            from.DestroyEntity(orphanRow);

            const int batchCount = 70_000;
            var batch = new NativeArray<Entity>(batchCount, Allocator.Temp);
            try
            {
                batch[0] = template;
                var clones = batch.GetSubArray(1, batchCount - 1);
                from.Instantiate(template, clones);
                using var copies = new NativeArray<Entity>(batchCount, Allocator.Temp);
                TimelineTicks.CopyEntitiesFrom(into, from, batch, copies);
                for (var i = 0; i < batchCount; i++)
                {
                    var side = into.GetBuffer<PlaybackSideState>(copies[i], true);
                    Assert.AreEqual(1, side.Length);
                    Assert.AreEqual(42u, side[0].InstanceKey);
                    Assert.IsTrue(side[0].History.Empty);
                }
            }
            finally
            {
                batch.Dispose();
            }

            TimelineTicks.MoveEntitiesFrom(into, out var moved, from, movers);
            using var movedRows = moved;
            Assert.AreEqual(batchCount, movedRows.Length);
            for (var i = 0; i < movedRows.Length; i++)
            {
                var side = into.GetBuffer<PlaybackSideState>(movedRows[i], true);
                Assert.AreEqual(1, side.Length);
                Assert.AreEqual(42u, side[0].InstanceKey);
                Assert.IsTrue(side[0].History.Empty);
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ADeferredPulseSurvivesAnUnrelatedSwapIfEnabledAtDelivery(bool disable)
        {
            using var blobs = new KindGameBlobs();
            using var replacement = new KindGameBlobs(waltzSpeed: 8);
            using var game = new KindWorld(1, false, world => FromBlobs(world, blobs));
            var row = FireStompPulse(game);
            DeferStompPulse(game, row);

            Register(game, replacement, "waltz");
            Assert.AreEqual(1, game.Entities.GetBuffer<DeferredKindPulse>(row, true).Length);
            if (disable) game.Entities.SetComponentEnabled<DamageEnabled>(row, false);
            game.Entities.SetEnabled(row, true);
            game.Step(false);
            Assert.AreEqual(0, game.Entities.GetBuffer<DeferredKindPulse>(row, true).Length);
            Assert.AreEqual(disable ? 1000 : 975, game.Health(0));

            game.Entities.SetComponentEnabled<DamageEnabled>(row, true);
            game.Step(false);
            Assert.AreEqual(disable ? 1000 : 975, game.Health(0));
        }

        [Test]
        public void PublishUpdatesDeferredBufferVersionsOnlyInChunksWithHits()
        {
            using var original = new KindGameBlobs();
            using var changed = new KindGameBlobs(waltzSpeed: 8);
            using var game = new KindWorld(2, false, world => FromBlobs(world, original));
            var hit = FireStompPulse(game);
            DeferStompPulse(game, hit);
            var clean = game.Rows[1];
            Assert.AreEqual(0, game.Entities.GetBuffer<DeferredKindPulse>(clean, true).Length);
            Assert.AreNotEqual(game.Entities.GetChunk(hit), game.Entities.GetChunk(clean));
            var hitBefore = DeferredVersion(hit);
            var cleanBefore = DeferredVersion(clean);

            Register(game, changed, "waltz");

            Assert.AreNotEqual(hitBefore, DeferredVersion(hit));
            Assert.AreEqual(cleanBefore, DeferredVersion(clean));
            game.Entities.SetEnabled(hit, true);
            game.Step();
            Assert.AreEqual(975, game.Health(0));
            Assert.AreEqual(1000, game.Health(1));

            uint DeferredVersion(Entity row)
            {
                var handle = game.Entities.GetBufferTypeHandle<DeferredKindPulse>(true);
                return game.Entities.GetChunk(row).GetChangeVersion(ref handle);
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void RemovingTheKindDiscardsItsQueuedHits(bool deferred)
        {
            using var blobs = new KindGameBlobs();
            using var noKinds = new KindGameBlobs(omitAllKinds: true);
            using var replacement = new TlLibrary(noKinds.Settings);
            using var game = new KindWorld(1, false, world => FromBlobs(world, blobs));
            var row = FireStompPulse(game);
            if (deferred) DeferStompPulse(game, row);
            var errors = new List<string>();
            Assert.IsTrue(replacement.Add(noKinds.Blobs, errors), string.Join("\n", errors));

            replacement.Publish(game.Entities);
            Assert.AreEqual(-1, replacement.Component.Kinds.KindOf(DamageKind.Id));
            Assert.AreEqual(0, game.Entities.GetBuffer<DeferredKindPulse>(row, true).Length);
            using var handles = game.Entities.CreateEntityQuery(typeof(TlLibraryHandle));
            handles.GetSingleton<TlLibraryHandle>().Library.Publish(game.Entities);
            game.Entities.SetEnabled(row, true);
            game.Step(false);
            Assert.AreEqual(1000, game.Health(0));
        }

        [TestCase("tick", false)]
        [TestCase("dispatch", false)]
        [TestCase("deferred", false)]
        [TestCase("param row", false)]
        [TestCase("param row", true)]
        [TestCase("deferred param row", false)]
        [TestCase("catalog", false)]
        public unsafe void PendingDamageKeepsItsOldValueWhileNewHitsUseTheReplacement(string delivery, bool disable)
        {
            var catalog = delivery == "catalog";
            var paramRow = delivery == "param row" || delivery == "deferred param row" || catalog;
            using var original = new KindGameBlobs(bindStompDamage: paramRow);
            using var changed = new KindGameBlobs(shiftCatalog: catalog, bindStompDamage: paramRow, stompDamage: 50);
            var control = Run(false);
            var published = Run(true);
            var admittedHealth = 1000 - (disable ? 0 : paramRow ? 19 : 25);
            CollectionAssert.AreEqual(new[] { admittedHealth, admittedHealth - 25 }, control);
            CollectionAssert.AreEqual(new[] { control[0], admittedHealth - 50 }, published);

            int[] Run(bool publish)
            {
                using var replacement = catalog && publish ? new TlLibrary(changed.Settings) : null;
                using var game = new KindWorld(1, false, world => FromBlobs(world, original));
                var row = game.Rows[0];
                using var parameters = paramRow ? new ParamTable(1, 1, 1) : null;
                var holder = Entity.Null;
                if (paramRow)
                {
                    using var publishedLibrary = game.Entities.CreateEntityQuery(typeof(TimelineLibrary));
                    var index = publishedLibrary.GetSingleton<TimelineLibrary>().Kinds;
                    parameters.SetLayout(0, parameters.AddLayout(new ushort[] { 0 }));
                    parameters.ValuesOf(0)[0] = 19;
                    holder = game.Entities.CreateEntity(typeof(TimelineParams));
                    game.Entities.SetComponentData(holder, TimelineParams.For(index, parameters.Rows));
                    game.Entities.AddComponentData(row, new TimelineParamRow { Value = 0 });
                }
                FireStompPulse(game, buffered: paramRow);
                if (delivery == "deferred param row")
                {
                    game.TickHandle.Update(game.World.Unmanaged);
                    var entries = game.Entities.GetBuffer<DamageEntry>(row, true);
                    Assert.AreEqual(KindEntryFlags.Deferred, entries[0].Flags & (KindEntryFlags.Ready | KindEntryFlags.Deferred));
                }
                if (delivery == "deferred") DeferStompPulse(game, row);
                if (replacement != null)
                {
                    var errors = new List<string>();
                    Assert.IsTrue(replacement.Add(changed.Blobs, errors), string.Join("\n", errors));
                    replacement.Publish(game.Entities);
                }
                else if (publish) Register(game, changed, "stomp");
                game.Entities.SetEnabled(row, true);
                if (disable) game.Entities.SetComponentEnabled<DamageEnabled>(row, false);
                if (delivery == "dispatch" || disable) game.VitalsHandle.Update(game.World.Unmanaged);
                else game.Step();
                var admitted = game.Health(0);
                if (disable) game.Entities.SetComponentEnabled<DamageEnabled>(row, true);
                if (paramRow) game.Entities.DestroyEntity(holder);

                game.StopAll(0);
                game.Step();
                game.Start(0, KindWorld.Stomp, 2);
                game.Step();
                return new[] { admitted, game.Health(0) };
            }
        }

        [Test]
        public unsafe void ADeferredHitFlushedDuringAFastPulseTickReachesVitals()
        {
            using var game = new KindWorld(2);
            var row = FireStompPulse(game);
            DeferStompPulse(game, row);
            game.Step();
            Assert.AreEqual(1, game.Entities.GetBuffer<DeferredKindPulse>(row, true).Length);
            game.Entities.SetEnabled(row, true);
            game.TickHandle.Update(game.World.Unmanaged);
            game.Entities.CompleteAllTrackedJobs();
            using var libraries = game.Entities.CreateEntityQuery(typeof(TimelineLibrary));
            var index = libraries.GetSingleton<TimelineLibrary>().Kinds;
            var kind = index.KindOf(DamageKind.Id);
            Assert.AreNotEqual(0ul, *index.TickFastPulses & (1ul << kind));
            Assert.AreEqual(0, game.Entities.GetBuffer<DeferredKindPulse>(row, true).Length);
            Assert.AreEqual(1, game.Entities.GetBuffer<DamageEntry>(row, true).Length);

            game.VitalsHandle.Update(game.World.Unmanaged);

            Assert.AreEqual(975, game.Health(0));
            Assert.AreEqual(0, game.Entities.GetBuffer<DamageEntry>(row, true).Length);
        }

        [Test]
        public unsafe void PublishKeepsAnUnevaluatedPulseOnADisabledEntityAfterTheFastPathResumes()
        {
            using var original = new KindGameBlobs(bindStompDamage: true);
            using var changed = new KindGameBlobs(bindStompDamage: true, stompDamage: 50, omitSecondStompClip: true);
            using var game = new KindWorld(2, false, world => FromBlobs(world, original));
            using var parameters = new ParamTable(1, 1, 1);
            using var libraries = game.Entities.CreateEntityQuery(typeof(TimelineLibrary));
            var previous = libraries.GetSingleton<TimelineLibrary>().Kinds;
            var kind = previous.KindOf(DamageKind.Id);
            parameters.SetLayout(0, parameters.AddLayout(new ushort[] { 0 }));
            parameters.ValuesOf(0)[0] = 19;
            var holder = game.Entities.CreateEntity(typeof(TimelineParams));
            game.Entities.SetComponentData(holder, TimelineParams.For(previous, parameters.Rows));
            var row = game.Rows[0];
            game.Entities.AddComponentData(row, new TimelineParamRow { Value = 0 });
            FireStompPulse(game, buffered: true);
            game.Entities.SetEnabled(row, false);
            game.Step();
            game.Step();
            game.Entities.CompleteAllTrackedJobs();
            Assert.IsFalse(previous.NeedsBufferScan(kind));
            Assert.AreEqual(1, game.Entities.GetBuffer<DamageEntry>(row, true).Length);

            Register(game, changed, "stomp");

            game.Entities.SetEnabled(row, true);
            game.Step();
            Assert.AreEqual(981, game.Health(0));
            Assert.AreEqual(1000, game.Health(1));
        }

        [TestCase(false, false)]
        [TestCase(false, true)]
        [TestCase(true, false)]
        [TestCase(true, true)]
        public void PublishPreservesPulseFramesAndTheConsumerUsesCurrentContext(bool lookup, bool ranConsumer)
        {
            using var original = lookup ? new KindGameBlobs(vaultMarker: 19) : new KindGameBlobs(vaultStamina: 19);
            using var changed = lookup ? new KindGameBlobs(vaultMarker: 50) : new KindGameBlobs(vaultStamina: 50);

            Assert.AreEqual(26, Run(false));
            Assert.AreEqual(26, Run(true));

            int Run(bool publish)
            {
                using var game = new KindWorld(1, false, world => FromBlobs(world, original));
                var row = game.Rows[0];
                var context = game.Entities.CreateEntity(typeof(Anchor), typeof(PulseBonus));
                game.Entities.SetComponentData(row, new Movement_TargetData { Value = new Target { Value = context } });
                if (ranConsumer) game.Step();
                game.Start(0, KindWorld.Vault);
                game.ReachHandle.Update(game.World.Unmanaged);
                game.TickHandle.Update(game.World.Unmanaged);
                var entries = game.Entities.GetBuffer<StatChangeEntry>(row, true);
                Assert.AreEqual(1, entries.Length);
                Assert.AreEqual(KindEntryFlags.Pulse, entries[0].Flags & (KindEntryFlags.Pulse | KindEntryFlags.Ready));
                if (publish)
                {
                    Register(game, changed, "vault");
                    Register(game, original, "vault");
                    Register(game, changed, "vault");
                }
                game.Entities.SetComponentData(context, new Anchor { PulseDelta = 7 });
                game.Entities.SetComponentData(context, new PulseBonus { Delta = 7 });
                game.MovementHandle.Update(game.World.Unmanaged);
                Assert.AreEqual(0, game.Entities.GetBuffer<StatChangeEntry>(row, true).Length);
                Assert.AreEqual(0, game.Entities.GetBuffer<KindEntryProvenance>(row, true).Length);
                return game.Entities.GetComponentData<Movement_StaminaData>(row).Value.Value;
            }
        }

        [Test]
        public unsafe void ASlowPulseSurvivesWhenItsWindowIsRemoved()
        {
            using var original = new KindGameBlobs(bindStompDamage: true);
            using var shorter = new KindGameBlobs(bindStompDamage: true, omitSecondStompClip: true);
            using var game = new KindWorld(1, false, world => FromBlobs(world, original));
            var manager = game.Entities;
            var row = game.Rows[0];
            using var published = manager.CreateEntityQuery(typeof(TimelineLibrary));
            var previous = published.GetSingleton<TimelineLibrary>().Kinds;
            using var parameters = new ParamTable(1, 1, 1);
            var paramHolder = manager.CreateEntity(typeof(TimelineParams));
            manager.SetComponentData(paramHolder, TimelineParams.For(previous, parameters.Rows));
            manager.AddComponentData(row, new TimelineParamRow { Value = 0 });
            game.Step();
            game.Start(0, KindWorld.Stomp, 5);
            game.TickHandle.Update(game.World.Unmanaged);
            var oldEntries = manager.GetBuffer<DamageEntry>(row, true);
            Assert.AreEqual(1, oldEntries.Length);
            Assert.AreEqual(KindEntryFlags.Pulse, oldEntries[0].Flags & (KindEntryFlags.Pulse | KindEntryFlags.Ready));
            var firedWindow = oldEntries[0].Step;
            Assert.IsTrue(previous.StepInWindow(KindWorld.Stomp, firedWindow, 5) != null);

            Register(game, shorter, "stomp");

            var replacement = published.GetSingleton<TimelineLibrary>().Kinds;
            Assert.IsTrue(replacement.StepInWindow(KindWorld.Stomp, firedWindow, 5) == null);
            Assert.IsTrue(replacement.StepOf(KindWorld.Stomp, firedWindow, 5) == null);
            game.VitalsHandle.Update(game.World.Unmanaged);
            Assert.AreEqual(990, game.Health(0));
        }

        [Test]
        public void RestoringASnapshotKeepsThePublishedHitPayload()
        {
            using var original = new KindGameBlobs();
            using var changed = new KindGameBlobs(stompDamage: 50);
            using var game = new KindWorld(1, false, world => FromBlobs(world, original));
            FireStompPulse(game);
            Register(game, changed, "stomp");
            var snapshotter = new TimelineSnapshotter();
            var snapshot = TimelineSnapshot.Create(Allocator.Persistent, 4096);
            try
            {
                Assert.IsTrue(snapshotter.Capture(game.Entities, ref snapshot));
                game.TickHandle.Update(game.World.Unmanaged);
                game.Entities.CompleteAllTrackedJobs();

                Assert.IsTrue(snapshotter.Restore(game.Entities, in snapshot));
                game.VitalsHandle.Update(game.World.Unmanaged);
                Assert.AreEqual(975, game.Health(0));
            }
            finally
            {
                snapshot.Dispose();
                snapshotter.Dispose();
            }
        }

        [Test]
        public unsafe void AManualLibraryDoesNotCarryHitsAcrossWorlds()
        {
            using var library = TlLibrary.FromBytes(KindLibraryBytes.Bytes());
            using (var game = new KindWorld(1, false, world => { library.Publish(world.EntityManager); return default; }))
                FireStompPulse(game);

            using var next = new KindWorld(1);
            var index = library.Component.Kinds;
            var kind = index.KindOf(DamageKind.Id);
            for (var thread = 0; thread < index.ThreadCount; thread++)
            {
                var lane = index.PulseLanes + kind * index.ThreadCount + thread;
                for (var i = 0; i < lane->Count; i++) lane->Items[i].Entity = next.Rows[0];
            }
            library.Publish(next.Entities);
            next.Step();
            Assert.AreEqual(1000, next.Health(0));
            next.Start(0, KindWorld.Stomp, 2);
            next.Step();
            Assert.AreEqual(975, next.Health(0));
        }

        [Test]
        public void DisposingPublicationsDestroysTheirHolderEvenAfterReplacement()
        {
            using var world = new World("library holder lifetime");
            var manager = world.EntityManager;
            var entities = manager.UniversalQuery;
            var baseline = entities.CalculateEntityCount();
            for (var cycle = 0; cycle < 8; cycle++)
            {
                using var library = TlLibrary.FromBytes(KindLibraryBytes.Bytes());
                var holder = library.Publish(manager);
                Assert.AreEqual(baseline + 1, entities.CalculateEntityCount());
                if ((cycle & 1) == 0)
                {
                    using var replacement = TlLibrary.FromBytes(KindLibraryBytes.Bytes());
                    Assert.AreEqual(holder, replacement.Publish(manager));
                    library.Dispose();
                    Assert.IsTrue(manager.Exists(holder));
                    replacement.Dispose();
                }
                else library.Dispose();

                Assert.IsFalse(manager.Exists(holder));
                Assert.AreEqual(baseline, entities.CalculateEntityCount());
            }
        }

        [Test]
        public void DisposingAPublicationKeepsASuppliedHolder()
        {
            using var world = new World("supplied library holder");
            var manager = world.EntityManager;
            var holder = manager.CreateEntity();
            using var library = TlLibrary.FromBytes(KindLibraryBytes.Bytes());
            library.Publish(manager, holder);

            library.Dispose();
            Assert.IsTrue(manager.Exists(holder));
            Assert.IsFalse(manager.HasComponent<TimelineLibrary>(holder));
            Assert.IsFalse(manager.HasComponent<TimelineStep>(holder));
            Assert.IsFalse(manager.HasBuffer<ClosedPlayback>(holder));
        }

        [Test]
        public unsafe void AlternatingLibrariesCarryOnlyTheCurrentQueuedValue()
        {
            using var first = TlLibrary.FromBytes(KindLibraryBytes.Bytes());
            using var second = TlLibrary.FromBytes(KindLibraryBytes.Bytes());
            using var game = new KindWorld(1, false, world => { first.Publish(world.EntityManager); return default; });
            for (var cycle = 0; cycle < 8; cycle++)
            {
                var from = (cycle & 1) == 0 ? first : second;
                var to = (cycle & 1) == 0 ? second : first;
                FireStompPulse(game);
                var kind = to.Component.Kinds.KindOf(DamageKind.Id);
                var ready = to.Component.Kinds.HasPulseTable(kind);
                var nativeBytes = to.Component.Kinds.PulseValuesTable[kind].Bytes;
                to.Publish(game.Entities);
                var index = to.Component.Kinds;
                Assert.AreEqual(ready, index.HasPulseTable(kind));
                Assert.AreEqual(nativeBytes, index.PulseValuesTable[kind].Bytes);
                Assert.AreEqual(3 * sizeof(int), index.CarriedPulseValues[kind].Bytes);
                Assert.AreEqual(0, from.Component.Kinds.CarriedPulseValues[kind].Bytes);

                game.VitalsHandle.Update(game.World.Unmanaged);
                Assert.AreEqual(1000 - 25 * (cycle + 1), game.Health(0));
                game.StopAll(0);
                game.Step();
            }
        }

        [TestCase("add", false, "tick")]
        [TestCase("add", true, "tick")]
        [TestCase("add", false, "defer")]
        [TestCase("add", true, "defer")]
        [TestCase("catalog", false, "tick")]
        [TestCase("catalog", true, "tick")]
        [TestCase("catalog", false, "dispatch")]
        [TestCase("catalog", true, "dispatch")]
        [TestCase("shorter", false, "tick")]
        [TestCase("same", false, "tick")]
        public void PublishingKeepsTheOutcomeOfAnAdmittedHit(string change, bool disable, string delivery)
        {
            using var blobs = new KindGameBlobs();
            var defer = delivery == "defer";
            var control = Run(false);
            CollectionAssert.AreEqual(control, Run(true));
            var health = disable ? 1000 : 975;
            CollectionAssert.AreEqual(defer ? new[] { 1000, disable ? 0 : 1, health, 0, health, 0 } :
                new[] { health, 0, health, 0, health, 0 }, control);

            int[] Run(bool publish)
            {
                using var otherBlobs = change == "catalog" && publish ? new KindGameBlobs(shiftCatalog: true) : null;
                using var replacement = publish && (change == "catalog" || change == "shorter")
                    ? new TlLibrary((otherBlobs ?? blobs).Settings) : null;
                using var game = new KindWorld(1, false, world => FromBlobs(world, blobs));
                var manager = game.Entities;
                var row = FireStompPulse(game);
                Assert.AreEqual(1000, game.Health(0));
                if (disable) manager.SetComponentEnabled<DamageEnabled>(row, false);
                using var published = manager.CreateEntityQuery(typeof(TimelineLibrary));
                using var handles = manager.CreateEntityQuery(typeof(TlLibraryHandle));
                var library = handles.GetSingleton<TlLibraryHandle>().Library;
                var previous = published.GetSingleton<TimelineLibrary>();
                var previousEntity = published.GetSingletonEntity();
                if (publish)
                {
                    var errors = new List<string>();
                    if (change == "add")
                    {
                        var waltz = blobs.Names.IndexOf("waltz");
                        using var newTimeline = TlTimelineBlobs.Create(KindGameBlobs.AssetOf("late waltz"), blobs.TickRate,
                            "late waltz", Tlb(blobs, waltz), TlTimelineBlobs.ToArray(ref blobs.Blobs[waltz].Value.Kinds), null);
                        Assert.IsTrue(library.Add(new[] { newTimeline }, errors), string.Join("\n", errors));
                        Assert.AreEqual(12, library.Find("late waltz"));
                    }
                    if (replacement != null)
                    {
                        IReadOnlyList<BlobAssetReference<TlTimelineBlob>> next = change == "catalog"
                            ? otherBlobs.Blobs : new[] { blobs.Blobs[blobs.Names.IndexOf("jump")] };
                        Assert.IsTrue(replacement.Add(next, errors), string.Join("\n", errors));
                        Assert.AreEqual(previousEntity, replacement.Publish(manager));
                        var current = published.GetSingleton<TimelineLibrary>();
                        if (change == "catalog")
                            Assert.AreEqual(previous.Kinds.KindOf(DamageKind.Id) + 1, current.Kinds.KindOf(DamageKind.Id));
                        else
                            Assert.AreEqual(1, current.View.TimelineCount);
                        library.Dispose();
                    }
                    else
                        Assert.AreEqual(previousEntity, library.Publish(manager));
                    Assert.AreEqual(1, published.CalculateEntityCount());
                    Assert.AreNotEqual(previous.Generation, published.GetSingleton<TimelineLibrary>().Generation);
                }

                if (delivery == "defer") DeferStompPulse(game, row, disable ? 0 : 1);
                else if (delivery == "dispatch") game.VitalsHandle.Update(game.World.Unmanaged);
                else game.Step();
                var firstHealth = game.Health(0);
                var firstDeferred = manager.GetBuffer<DeferredKindPulse>(row, true).Length;
                if (defer)
                {
                    manager.SetEnabled(row, true);
                    game.Step();
                }
                var secondHealth = game.Health(0);
                var secondDeferred = manager.GetBuffer<DeferredKindPulse>(row, true).Length;
                if (disable) manager.SetComponentEnabled<DamageEnabled>(row, true);
                game.Step();
                return new[] { firstHealth, firstDeferred, secondHealth, secondDeferred, game.Health(0),
                    manager.GetBuffer<DeferredKindPulse>(row, true).Length };
            }
        }

        [Test]
        public void AddLeavesThePublishedRevisionUsableUntilPublish()
        {
            using var blobs = new KindGameBlobs();
            using var changed = new KindGameBlobs(jumpStamina: -2);
            using var latest = new KindGameBlobs(jumpStamina: -3);
            var control = Run(false);
            var staged = Run(true);
            Assert.AreEqual(control.Before, staged.Before);
            Assert.AreEqual(-3, control.After);
            Assert.AreEqual(control.After, staged.After);

            (int Before, int After) Run(bool addBeforeTick)
            {
                using var game = new KindWorld(2, false, world => FromBlobs(world, blobs));
                var manager = game.Entities;
                using var handles = manager.CreateEntityQuery(typeof(TlLibraryHandle));
                using var published = manager.CreateEntityQuery(typeof(TimelineLibrary));
                var library = handles.GetSingleton<TlLibraryHandle>().Library;
                var entity = published.GetSingletonEntity();
                var generation = published.GetSingleton<TimelineLibrary>().Generation;
                var errors = new List<string>();
                var jump = blobs.Names.IndexOf("jump");
                if (addBeforeTick)
                {
                    Assert.IsTrue(library.Add(new[] { changed.Blobs[jump] }, errors), string.Join("\n", errors));
                    Assert.IsTrue(library.Add(new[] { latest.Blobs[jump] }, errors), string.Join("\n", errors));
                    Assert.AreNotEqual(generation, library.Generation);
                }

                game.Start(0, KindWorld.Jump);
                game.Step();
                var before = game.Stamina(0);
                Assert.AreEqual(generation, published.GetSingleton<TimelineLibrary>().Generation);
                if (!addBeforeTick)
                    Assert.IsTrue(library.Add(new[] { latest.Blobs[jump] }, errors), string.Join("\n", errors));

                Assert.AreEqual(entity, library.Publish(manager));
                Assert.AreEqual(1, published.CalculateEntityCount());
                Assert.AreNotEqual(generation, published.GetSingleton<TimelineLibrary>().Generation);
                game.Start(1, KindWorld.Jump);
                game.Step();
                var after = game.Stamina(1);
                return (before, after);
            }
        }

        [TestCase(false, 975)]
        [TestCase(true, 1000)]
        public void APendingHitUsesThePublishedLibraryDuringAStagedAdd(bool disable, int expectedHealth)
        {
            using var original = new KindGameBlobs();
            using var changed = new KindGameBlobs(stompDamage: 50);
            using var game = new KindWorld(1, false, world => FromBlobs(world, original));
            var manager = game.Entities;
            var row = FireStompPulse(game);
            if (disable) manager.SetComponentEnabled<DamageEnabled>(row, false);
            using var handles = manager.CreateEntityQuery(typeof(TlLibraryHandle));
            using var published = manager.CreateEntityQuery(typeof(TimelineLibrary));
            var library = handles.GetSingleton<TlLibraryHandle>().Library;
            var previousEntity = published.GetSingletonEntity();
            var previousGeneration = published.GetSingleton<TimelineLibrary>().Generation;
            var errors = new List<string>();
            var stomp = changed.Names.IndexOf("stomp");
            Assert.IsTrue(library.Add(new[] { changed.Blobs[stomp] }, errors), string.Join("\n", errors));
            Assert.AreNotEqual(previousGeneration, library.Generation);

            game.Step();
            Assert.AreEqual(expectedHealth, game.Health(0));
            Assert.AreEqual(previousGeneration, published.GetSingleton<TimelineLibrary>().Generation);
            Assert.AreEqual(previousEntity, library.Publish(manager));
            Assert.AreEqual(1, published.CalculateEntityCount());
            Assert.AreEqual(library.Generation, published.GetSingleton<TimelineLibrary>().Generation);

            manager.SetComponentEnabled<DamageEnabled>(row, true);
            game.StopAll(0);
            game.Step();
            Assert.AreEqual(expectedHealth, game.Health(0));
            game.Start(0, KindWorld.Stomp, 2);
            game.Step();
            Assert.AreEqual(expectedHealth - 50, game.Health(0));
        }

        [Test]
        public void JumpUsesThePublishedValueBeforeStagedChangesArePublished()
        {
            using var original = new KindGameBlobs();
            using var changed = new KindGameBlobs(jumpStamina: -3);
            using var game = new KindWorld(1, false, world => FromBlobs(world, original));
            using var handles = game.Entities.CreateEntityQuery(typeof(TlLibraryHandle));
            var library = handles.GetSingleton<TlLibraryHandle>().Library;
            var errors = new List<string>();
            Assert.IsTrue(library.Add(new[] { changed.Blobs[changed.Names.IndexOf("jump")] }, errors), string.Join("\n", errors));

            game.Start(0, KindWorld.Jump);
            game.Step();
            Assert.AreEqual(-1, game.Stamina(0));
        }

        [TestCase(false, false, 975)]
        [TestCase(true, false, 975)]
        [TestCase(false, true, 1000)]
        [TestCase(true, true, 1000)]
        public unsafe void AnAdmittedHitUsesFiringValueOnlyIfEnabledAtFlush(bool pause, bool disable, int health)
        {
            using var blobs = new KindGameBlobs(bindStompDamage: true);
            using var game = new KindWorld(1, false, world => FromBlobs(world, blobs));
            using var parameters = new ParamTable(1, 1, 1);
            using var published = game.Entities.CreateEntityQuery(typeof(TimelineLibrary));
            var index = published.GetSingleton<TimelineLibrary>().Kinds;
            var holder = game.Entities.CreateEntity(typeof(TimelineParams));
            game.Entities.SetComponentData(holder, TimelineParams.For(index, parameters.Rows));
            var row = FireStompPulse(game);
            Assert.AreEqual(1000, game.Health(0));

            if (pause) DeferStompPulse(game, row);
            if (disable) game.Entities.SetComponentEnabled<DamageEnabled>(row, false);
            parameters.SetLayout(0, parameters.AddLayout(new ushort[] { 0 }));
            parameters.ValuesOf(0)[0] = 7;
            game.Entities.AddComponentData(row, new TimelineParamRow { Value = 0 });
            if (pause) game.Entities.SetEnabled(row, true);
            game.TickHandle.Update(game.World.Unmanaged);
            Assert.AreEqual(0, game.Entities.GetBuffer<TimelineRequest>(row, true).Length);
            Assert.AreEqual(0, game.Entities.GetBuffer<DeferredKindPulse>(row, true).Length);
            Assert.AreEqual(pause, Array.Exists(game.Slots(0), slot => (slot.Flags & PlaybackFlags.Paused) != 0));
            if (disable)
            {
                Assert.AreEqual(0, game.Entities.GetBuffer<DamageEntry>(row, true).Length);
                game.Entities.SetComponentEnabled<DamageEnabled>(row, true);
            }
            game.VitalsHandle.Update(game.World.Unmanaged);
            Assert.AreEqual(health, game.Health(0));

            game.Start(0, KindWorld.Stomp, 2);
            game.Step();
            Assert.AreEqual(health - 7, game.Health(0));

            if (!disable) return;
            game.Entities.SetComponentEnabled<DamageEnabled>(row, false);
            for (var i = 0; i < 64; i++)
            {
                game.Start(0, KindWorld.Stomp, 2);
                game.TickHandle.Update(game.World.Unmanaged);
                Assert.AreEqual(0, game.Entities.GetBuffer<DeferredKindPulse>(row, true).Length);
                Assert.AreEqual(0, game.Entities.GetBuffer<DamageEntry>(row, true).Length);
            }
        }

        [Test]
        public void AHitDisabledAtDispatchDoesNotReplayAfterReenable()
        {
            using var game = new KindWorld(1);
            var row = FireStompPulse(game);

            game.Entities.SetComponentEnabled<DamageEnabled>(row, false);
            game.VitalsHandle.Update(game.World.Unmanaged);
            Assert.AreEqual(1000, game.Health(0));
            game.Entities.SetComponentEnabled<DamageEnabled>(row, true);
            game.Step();
            Assert.AreEqual(1000, game.Health(0));

            game.Start(0, KindWorld.Stomp, 2);
            game.Step();
            Assert.AreEqual(975, game.Health(0));
        }

        [Test]
        public void ADisabledHitDoesNotEnterTheDeferredBufferWhilePauseIsPending()
        {
            using var game = new KindWorld(1);
            var row = FireStompPulse(game);

            game.Entities.GetBuffer<TimelineRequest>(row).Add(TimelineRequest.Pause(0, KindWorld.Stomp));
            game.Entities.SetComponentEnabled<DamageEnabled>(row, false);
            game.Entities.SetEnabled(row, false);
            game.TickHandle.Update(game.World.Unmanaged);
            Assert.AreEqual(1, game.Entities.GetBuffer<TimelineRequest>(row, true).Length);
            Assert.AreEqual(0, game.Entities.GetBuffer<DeferredKindPulse>(row, true).Length);
        }

        static unsafe Entity FireStompPulse(KindWorld game, bool buffered = false)
        {
            game.Step();
            game.Step();
            game.Start(0, KindWorld.Stomp);
            game.Step();
            game.Step();
            game.TickHandle.Update(game.World.Unmanaged);
            game.Entities.CompleteAllTrackedJobs();
            using var published = game.Entities.CreateEntityQuery(typeof(TimelineLibrary));
            var index = published.GetSingleton<TimelineLibrary>().Kinds;
            var damage = index.KindOf(DamageKind.Id);
            var hits = 0;
            for (var thread = 0; thread < index.ThreadCount; thread++)
                hits += index.PulseLanes[damage * index.ThreadCount + thread].Count;
            Assert.AreEqual(buffered ? 0 : 1, hits);
            var row = game.Rows[0];
            if (buffered)
            {
                var entries = game.Entities.GetBuffer<DamageEntry>(row, true);
                Assert.AreEqual(1, entries.Length);
                Assert.AreEqual(KindEntryFlags.Pulse, entries[0].Flags & (KindEntryFlags.Pulse | KindEntryFlags.Ready | KindEntryFlags.Deferred));
            }
            return row;
        }

        static void DeferStompPulse(KindWorld game, Entity row, int expected = 1)
        {
            game.Entities.GetBuffer<TimelineRequest>(row).Add(TimelineRequest.Pause(0, KindWorld.Stomp));
            game.Entities.SetEnabled(row, false);
            game.TickHandle.Update(game.World.Unmanaged);
            Assert.AreEqual(expected, game.Entities.GetBuffer<DeferredKindPulse>(row, true).Length);
        }

        [Test]
        public void AnUnrelatedSwapKeepsDamageDisabledOnRewind()
        {
            using var blobs = new KindGameBlobs();
            using var nextBlobs = new KindGameBlobs(waltzSpeed: 8);
            using var game = new KindWorld(1, false, world => FromBlobs(world, blobs));
            game.Start(0, KindWorld.Stomp);
            for (var i = 0; i < 4; i++) game.Step();
            Assert.AreEqual(975, game.Health(0));
            var row = game.Rows[0];
            game.Entities.SetComponentEnabled<DamageEnabled>(row, false);
            Register(game, nextBlobs, "waltz");

            for (var i = 0; i < 4; i++) game.Step(false);
            Assert.IsFalse(game.Entities.IsComponentEnabled<DamageEnabled>(row));
            Assert.AreEqual(975, game.Health(0));
        }

        [Test]
        public void AForwardMarkerPulseStaysAppliedAfterExitingTickZero()
        {
            using var blobs = new KindGameBlobs(vaultMarker: 3);
            using var game = new KindWorld(1, false, world => FromBlobs(world, blobs));
            game.Start(0, KindWorld.Vault);
            game.Step();
            Assert.AreEqual(3, game.Stamina(0));

            game.Step(false);
            Assert.AreEqual(3, game.Stamina(0));
        }

        [TestCase(false, false)]
        [TestCase(false, true)]
        [TestCase(true, false)]
        [TestCase(true, true)]
        public unsafe void AClockedSlotKeepsItsTickWhenSwapDropsItsLastReturnPoint(bool reverse, bool swapCurrent)
        {
            using var blobs = new KindGameBlobs();
            using var nextBlobs = new KindGameBlobs(vaultDuration: 2, waltzSpeed: swapCurrent ? 8f : 7f);
            using var replacement = new TlLibrary(nextBlobs.Settings);
            using var game = new KindWorld(1, false, world => FromBlobs(world, blobs));
            var row = game.Rows[0];
            game.Start(0, KindWorld.Vault);
            for (var i = 0; i < 5; i++) game.Step();
            game.Entities.CompleteAllTrackedJobs();
            var side = game.Entities.GetBuffer<PlaybackSideState>(row, true);
            Assert.AreEqual(KindWorld.Waltz, game.Slots(0)[0].Timeline);
            Assert.IsFalse(side[0].History.Empty);
            Assert.AreEqual(0u, side[0].InstanceKey);
            game.Edit(0, 0, slot =>
            {
                slot.Tick = 1;
                slot.Flags = global::Tl.PlaybackFlags.HasSideState |
                    (reverse ? global::Tl.PlaybackFlags.Reverse : global::Tl.PlaybackFlags.None);
                return slot;
            });
            game.Entities.AddComponentData(row, new TimelineClock { Value = 40 });

            using var published = game.Entities.CreateEntityQuery(typeof(TimelineLibrary));
            var errors = new List<string>();
            Assert.IsTrue(replacement.Add(nextBlobs.Blobs, errors), string.Join("\n", errors));
            var swapped = swapCurrent ? new[] { KindWorld.Vault, KindWorld.Waltz } : new[] { KindWorld.Vault };
            Republish(game, published, replacement, swapped);

            Assert.AreEqual(40, game.Entities.GetComponentData<TimelineClock>(row).Value);
            Assert.AreEqual(0, game.Entities.GetBuffer<PlaybackSideState>(row, true).Length);
            var slotAfter = default(global::Tl.Playback);
            Assert.AreEqual(1, TimelineTicks.Read(game.Entities, row, &slotAfter, 1));
            Assert.AreEqual(KindWorld.Waltz, slotAfter.Timeline);
            Assert.AreEqual(1, slotAfter.Tick);
            Assert.AreEqual(reverse, (slotAfter.Flags & global::Tl.PlaybackFlags.Reverse) != 0);
        }

        static void Register(KindWorld game, KindGameBlobs blobs, string name)
        {
            var holder = game.Entities.CreateEntity(typeof(TlTimelineSet), typeof(TlUnregistered));
            game.Entities.GetBuffer<TlTimelineSet>(holder).Add(new TlTimelineSet { Blob = blobs.Blobs[blobs.Names.IndexOf(name)] });
            game.World.GetExistingSystem<TlTimelineRegisterSystem>().Update(game.World.Unmanaged);
        }

        static void Republish(KindWorld game, EntityQuery published, TlLibrary next, ushort[] swapped)
            => next.Publish(game.Entities, published.GetSingletonEntity(), swapped);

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
