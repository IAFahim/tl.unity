using System.Runtime.InteropServices;
using NUnit.Framework;
using Tl.Unity;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Entities;

namespace KindGame
{
    [TestFixture]
    public class KindRuleTests
    {
        const int Rows = 4;

        KindWorld _game;

        [SetUp]
        public void SetUp()
        {
            _game = new KindWorld(Rows);
        }

        [TearDown]
        public void TearDown()
        {
            _game.Dispose();
        }

        void Steps(int count)
        {
            for (var i = 0; i < count; i++)
                _game.Step();
        }

        bool Plays(int row, ushort timeline) => System.Array.Exists(_game.Slots(row), slot => slot.Timeline == timeline);

        unsafe void Swap(ushort timeline)
        {
            _game.Entities.CompleteAllTrackedJobs();
            using var libraryQuery = _game.Entities.CreateEntityQuery(ComponentType.ReadOnly<TimelineLibrary>());
            var library = libraryQuery.GetSingleton<TimelineLibrary>();
            var index = library.Kinds;
            ref var state = ref _game.World.Unmanaged.ResolveSystemStateRef(_game.TickHandle);
            var handles = default(KindHandleSet);
            for (var k = 0; k < index.KindCount; k++)
                if ((index.Bound & (1ul << k)) != 0)
                    KindHandleSet.Put(ref handles, k, state.GetDynamicComponentTypeHandle(index.EntryTypes[k]), state.GetDynamicComponentTypeHandle(index.ActiveTypes[k]));
            using var changed = new NativeArray<ushort>(new[] { timeline }, Allocator.TempJob);
            using var targets = _game.Entities.CreateEntityQuery(ComponentType.ReadWrite<Playback>());
            new TlTimelineSwapJob
            {
                Index = index,
                Handles = handles,
                PlaybackHandle = state.GetBufferTypeHandle<Playback>(false),
                SideHandle = state.GetBufferTypeHandle<PlaybackSideState>(false),
                PlayingHandle = state.GetComponentTypeHandle<TimelinePlaying>(false),
                ClockHandle = state.GetComponentTypeHandle<TimelineClock>(true),
                Swapped = changed,
            }.Run(targets);
        }

        [Test]
        public void ALiveSwapKeepsTheTickWithoutRepeatingStartPulses()
        {
            _game.Start(0, KindWorld.Jump);
            _game.Step();
            Assert.AreEqual(-1, _game.Stamina(0));
            Swap(KindWorld.Jump);
            _game.Step();
            Assert.AreEqual(0, _game.Slots(0)[0].Tick);
            Assert.AreEqual(-1, _game.Stamina(0));
            Assert.AreEqual(12f, _game.Motion(0).Y);
            Assert.AreEqual(1, _game.Spans(0, "KindGame.Lift"));
            _game.Step();
            Assert.AreEqual(1, _game.Slots(0)[0].Tick);
            Assert.AreEqual(-1, _game.Stamina(0));
        }

        [Test]
        public void ALiveSwapPreservesPauseAndDoesNotApplyItsSpans()
        {
            _game.Start(0, KindWorld.Jump);
            _game.Step();
            _game.Entities.GetBuffer<TimelineRequest>(_game.Rows[0]).Add(TimelineRequest.Pause(0, KindWorld.Jump));
            _game.Step();
            var before = _game.Motion(0).Y;
            Swap(KindWorld.Jump);
            _game.Step();
            Assert.AreNotEqual(0, (int)(_game.Slots(0)[0].Flags & global::Tl.PlaybackFlags.Paused));
            Assert.AreEqual(0, _game.Slots(0)[0].Tick);
            Assert.AreEqual(before, _game.Motion(0).Y);
            Assert.AreEqual(-1, _game.Stamina(0));
            _game.Entities.GetBuffer<TimelineRequest>(_game.Rows[0]).Add(TimelineRequest.Resume(0, KindWorld.Jump));
            _game.Step();
            Assert.AreEqual(1, _game.Slots(0)[0].Tick);
            Assert.AreEqual(before + 6f, _game.Motion(0).Y);
        }

        [Test]
        public void ALiveSwapKeepsAnotherPlaybacksSpanOnTheSameKind()
        {
            _game.Start(0, KindWorld.Jump);
            _game.Start(0, KindWorld.PotionHop);
            _game.Step();
            Assert.AreEqual(8f, _game.Motion(0).Y);
            Swap(KindWorld.Jump);
            _game.Step();
            Assert.AreEqual(2, _game.Spans(0, "KindGame.Lift"));
            Assert.AreEqual(16f, _game.Motion(0).Y);
            Assert.AreEqual(-1, _game.Stamina(0));
        }

        [Test]
        public void ALiveSwapDropsStoppingSlots()
        {
            _game.Start(0, KindWorld.Jump);
            _game.Step();
            _game.Stop(0, KindWorld.Jump);
            _game.Step();
            Swap(KindWorld.Jump);
            _game.Step();
            Assert.AreEqual(0, _game.Slots(0)[0].Timeline);
            Assert.AreEqual(6f, _game.Motion(0).Y);
            Assert.AreEqual(-1, _game.Stamina(0));
            Assert.AreEqual(0, _game.Spans(0, "KindGame.Lift"));
        }

        [Test]
        public void SpeedBoostOverridesTheNormalWalkByPriorityThenRunTakesOver()
        {
            _game.Start(0, KindWorld.Run);
            _game.Step();
            Assert.AreEqual(2f, _game.Motion(0).X);
            _game.Start(0, KindWorld.SpeedBoost);
            _game.Step();
            Assert.AreEqual(7f, _game.Motion(0).X);
            Assert.AreEqual(2, _game.Spans(0, "KindGame.Locomotion"));
            Steps(19);
            Assert.AreEqual(102f, _game.Motion(0).X);
            _game.Step();
            Assert.AreEqual(104f, _game.Motion(0).X);
            Assert.AreEqual(1, _game.Spans(0, "KindGame.Locomotion"));
        }

        [Test]
        public void LiftsAddUpAndStatChangePulsesFromClipsAndMarkersApplyEachOnce()
        {
            _game.Start(0, KindWorld.Jump);
            Steps(2);
            _game.Start(0, KindWorld.PotionHop);
            Steps(4);
            Assert.AreEqual(44f, _game.Motion(0).Y);
            Assert.AreEqual(-1, _game.Stamina(0));
            _game.Step();
            Assert.AreEqual(9, _game.Stamina(0));
            Steps(8);
            Assert.AreEqual(84f, _game.Motion(0).Y);
            Assert.AreEqual(12f, _game.Motion(0).X);
            Assert.AreEqual(9, _game.Stamina(0));
            var slots = _game.Slots(0);
            Assert.AreEqual(0, slots.Length > 0 ? slots[0].Timeline : 0);
        }

        [Test]
        public void BulletsAndTimelineHitsSumIntoOneHealthWritePerStep()
        {
            _game.Start(0, KindWorld.Stomp);
            _game.Step();
            _game.Damage(1, 7);
            _game.Step();
            Assert.AreEqual(993, _game.Health(1));
            _game.Damage(0, 10);
            _game.Damage(0, 10);
            _game.Step();
            Assert.AreEqual(955, _game.Health(0));
            Steps(2);
            Assert.AreEqual(955, _game.Health(0));
            _game.Step();
            Assert.AreEqual(945, _game.Health(0));
            Assert.AreEqual(1000, _game.Health(2));
            Assert.AreEqual(0, _game.Tick.DroppedPulses);
        }

        [Test]
        public void ADisabledKindRowSkipsItsEntriesUntilEnabledAgain()
        {
            _game.Start(0, KindWorld.Run);
            _game.Step();
            _game.Entities.SetComponentEnabled<LocomotionEnabled>(_game.Rows[0], false);
            Steps(3);
            Assert.AreEqual(2f, _game.Motion(0).X);
            Assert.AreEqual(1, _game.Spans(0, "KindGame.Locomotion"));
            _game.Entities.SetComponentEnabled<LocomotionEnabled>(_game.Rows[0], true);
            _game.Step();
            Assert.AreEqual(4f, _game.Motion(0).X);
        }

        [Test]
        public void StoppingRemovesSpansAtOnceAndHoldsTheSlotForTwoTicks()
        {
            _game.Start(0, KindWorld.Run);
            Steps(3);
            Assert.AreEqual(6f, _game.Motion(0).X);
            _game.Stop(0, KindWorld.Run);
            _game.Step();
            Assert.AreEqual(6f, _game.Motion(0).X);
            Assert.AreEqual(0, _game.Spans(0, "KindGame.Locomotion"));
            Assert.IsFalse(_game.Active<LocomotionActive>(0));
            Assert.AreNotEqual(0, (int)(_game.Slots(0)[0].Flags & global::Tl.PlaybackFlags.Stopping));
            Assert.AreEqual(KindWorld.Run, _game.Slots(0)[0].Timeline);
            _game.Step();
            Assert.AreEqual(0, _game.Slots(0)[0].Timeline);
            Assert.IsFalse(_game.Entities.IsComponentEnabled<TimelinePlaying>(_game.Rows[0]));
        }

        [Test]
        public void RequestsInOneBufferApplyInSlotOrderLikeDotNet()
        {
            var requests = _game.Entities.GetBuffer<TimelineRequest>(_game.Rows[0]);
            requests.Add(TimelineRequest.Start(1, KindWorld.Run));
            requests.Add(TimelineRequest.Stop(0, KindWorld.Run));
            _game.Step();
            var slots = _game.Slots(0);
            Assert.AreEqual(KindWorld.Run, slots[0].Timeline);
            Assert.AreEqual(0, (int)(slots[0].Flags & global::Tl.PlaybackFlags.Stopping));
            Assert.AreEqual(1, _game.Spans(0, "KindGame.Locomotion"));
        }

        [Test]
        public void AFreedSlotIsReusedLowestFirstAndKeepsItsIndexForItsWholeLife()
        {
            _game.Start(0, KindWorld.Run);
            _game.Start(0, KindWorld.SpeedBoost);
            _game.Step();
            var slots = _game.Slots(0);
            Assert.AreEqual(KindWorld.Run, slots[0].Timeline);
            Assert.AreEqual(KindWorld.SpeedBoost, slots[1].Timeline);
            _game.Stop(0, KindWorld.Run);
            Steps(3);
            Assert.AreEqual(KindWorld.SpeedBoost, _game.Slots(0)[1].Timeline);
            Assert.AreEqual(0, _game.Slots(0)[0].Timeline);
            _game.Start(0, KindWorld.Jump);
            _game.Step();
            Assert.AreEqual(KindWorld.Jump, _game.Slots(0)[0].Timeline);
            Assert.AreEqual(KindWorld.SpeedBoost, _game.Slots(0)[1].Timeline);
        }

        [Test]
        public void StartingOnTheSameChannelStopsThePlaybackItReplaces()
        {
            _game.Start(0, KindWorld.Run);
            Steps(2);
            _game.Start(0, KindWorld.Jump);
            _game.Step();
            var slots = _game.Slots(0);
            Assert.AreNotEqual(0, (int)(slots[0].Flags & global::Tl.PlaybackFlags.Stopping));
            Assert.AreEqual(KindWorld.Jump, slots[1].Timeline);
            Assert.AreEqual(1, _game.Spans(0, "KindGame.Locomotion"));
            Assert.AreEqual(1, _game.Spans(0, "KindGame.Lift"));
        }

        [Test]
        public void ALoopWrapKeepsExactlyOneSpanEntryAndKeepsPlaying()
        {
            _game.Start(0, KindWorld.Run);
            Steps(45);
            Assert.AreEqual(1, _game.Spans(0, "KindGame.Locomotion"));
            Assert.AreEqual(4, _game.Slots(0)[0].Tick);
            Assert.AreEqual(90f, _game.Motion(0).X);
        }

        [Test]
        public unsafe void ProvenanceFollowsEntriesAcrossInsertionAndRemoval()
        {
            var entity = _game.Entities.CreateEntity(typeof(KindEntryProvenance));
            var buffer = _game.Entities.GetBuffer<KindEntryProvenance>(entity);
            var firstKind = new KindEntrySides(buffer, 0);
            var secondKind = new KindEntrySides(buffer, 1);
            global::Tl.KindEntry first = default, second = default;
            firstKind.Set(2, &first, 12, new global::Tl.KindProvenance(19, -1, 2) { Batch = 7 });
            secondKind.Set(2, &second, 12, new global::Tl.KindProvenance(11, 1, 0) { Batch = 2 });
            firstKind.Insert(1, 3);
            firstKind.Move(5, 0, first.Flags);
            Assert.AreEqual(1, firstKind.DeferredCount);
            Assert.AreEqual(1, secondKind.DeferredCount);
            Assert.AreEqual(19, firstKind.Read(0).Tick);
            Assert.AreEqual(11, secondKind.Read(2).Tick);
            firstKind.Drop(0, first.Flags);
            Assert.AreEqual(0, firstKind.DeferredCount);
            Assert.AreEqual(11, secondKind.Read(2).Tick);
            secondKind.Clear();
            Assert.AreEqual(0, buffer.Length);
            _game.Entities.DestroyEntity(entity);
        }

        unsafe struct PulseRows : global::Tl.IKindRows
        {
            internal bool Enabled;
            internal int Fired;
            internal global::Tl.KindEntry* Entry;
            global::Tl.MotionHistory _history;

            public global::Tl.KindEntry* Append(int row, global::Tl.LibraryFeeder* feeder, global::Tl.KindProvenance provenance)
            {
                if (!Enabled) return null;
                Fired++;
                *Entry = default;
                return Entry;
            }

            public void Purge(int row, byte slot) { }
            public global::Tl.MotionHistory HistoryOf(int row, int slot) => _history;
            public void SetHistory(int row, int slot, in global::Tl.MotionHistory history) => _history = history;
            public global::Tl.KindCrossing* ReserveCrossings(int row, ushort length) => null;
            public void Sampled(int row, ushort samples) { }
            public void ClearSlot(int row, int slot) => _history = default;
        }

        [TestCase(false, false)]
        [TestCase(true, false)]
        [TestCase(false, true)]
        public unsafe void OnlyEnabledForwardWrapsFireWithOrWithoutPulseLookup(bool omitBits, bool omitMasks)
        {
            var loop = new global::Tl.LibraryTimeline { Duration = 2, Loop = 1 };
            var kindTimeline = new global::Tl.LibraryKindTimeline { KindMask = 1, EventBits = 0, EventIndex = 4, Events = 24 };
            var feeder = default(global::Tl.LibraryFeeder);
            var data = stackalloc uint[] { 1, 0, 1, 1, 1, 1, 0, 0 };
            ((global::Tl.LibraryKindEvent*)(data + 6))->Op = (byte)global::Tl.KindEventOp.PulseStart;
            var pulseBase = 0;
            var masks = stackalloc ulong[] { 1, 0, 0, 0 };
            var tables = new global::Tl.KindTables
            {
                Timelines = &loop, TimelineCount = 1, KindCount = 1,
                Sec = new global::Tl.KindSectionView { Base = (byte*)data, TimelineCount = 1, Feeders = &feeder, Timelines = &kindTimeline },
                PulseBase = &pulseBase, PulseBits = omitBits ? null : (byte*)data, PulseMasks = omitMasks ? null : masks,
            };
            var slot = new global::Tl.Playback { Timeline = 1 };
            var entry = default(global::Tl.KindEntry);
            var rows = new PulseRows { Entry = &entry };
            for (var wrap = 0; wrap < 6; wrap++)
            {
                rows.Enabled = (wrap & 1) != 0;
                global::Tl.KindRules.TickEntity(in tables, &slot, 1, ref rows, 0, 1);
                global::Tl.KindRules.TickEntity(in tables, &slot, 1, ref rows, 0, 1);
            }
            Assert.AreEqual(3, rows.Fired);
            for (var i = 0; i < 14; i++)
            {
                global::Tl.KindRules.TickEntity(in tables, &slot, 1, ref rows, 0, -1);
                Assert.AreEqual((i + 1) % 2, slot.Tick);
                Assert.AreEqual(3, rows.Fired);
            }
            Assert.IsTrue(rows.HistoryOf(0, 0).Empty);
        }

        [Test]
        public unsafe void AnAgedStopIsNotASyntheticBegin()
        {
            var window = new global::Tl.LibraryStep { WindowStart = 1, WindowEnd = 4 };
            Assert.IsFalse(global::Tl.KindScore.Synthetic(global::Tl.PlaybackFlags.Stopping | global::Tl.PlaybackFlags.Began, 2, &window, false));
        }

        [Test]
        public unsafe void OrdinaryPulseCoordinatesDoNotAllocateProvenance()
        {
            var entity = _game.Entities.CreateEntity(typeof(KindEntryProvenance));
            var buffer = _game.Entities.GetBuffer<KindEntryProvenance>(entity);
            var sides = new KindEntrySides(buffer, 0);
            var data = stackalloc byte[16];
            var entry = (global::Tl.KindEntry*)data;
            *entry = new global::Tl.KindEntry { Timeline = 1, Flags = global::Tl.KindEntryFlags.Pulse };
            var fired = new global::Tl.KindProvenance(19, -1, 3);
            var capacity = buffer.Capacity;
            sides.Set(0, entry, 12, fired);
            Assert.AreEqual(0, buffer.Length);
            Assert.AreEqual(capacity, buffer.Capacity);
            *(int*)(data + 8) = 17;
            entry->Flags |= global::Tl.KindEntryFlags.Ready;
            Assert.AreEqual(fired, sides.Read(0, entry, 12));
            _game.Entities.DestroyEntity(entity);
        }

        [Test]
        public unsafe void ClearingABatchRemovesTheSideRecordAndKeepsTheNewFiringCoordinates()
        {
            var entity = _game.Entities.CreateEntity(typeof(KindEntryProvenance));
            var buffer = _game.Entities.GetBuffer<KindEntryProvenance>(entity);
            var sides = new KindEntrySides(buffer, 0);
            var data = stackalloc byte[16];
            var entry = (global::Tl.KindEntry*)data;
            *entry = new global::Tl.KindEntry { Timeline = 1, Flags = global::Tl.KindEntryFlags.Pulse | global::Tl.KindEntryFlags.Ready };
            sides.Set(0, entry, 12, new global::Tl.KindProvenance(19, -1, 3) { Batch = 4 });
            Assert.AreEqual(1, sides.DeferredCount);
            var fired = new global::Tl.KindProvenance(20, 1, 2);
            sides.Set(0, entry, 12, fired);
            Assert.AreEqual(0, sides.DeferredCount);
            Assert.AreEqual(global::Tl.KindEntryFlags.Pulse | global::Tl.KindEntryFlags.Ready, entry->Flags);
            Assert.AreEqual(fired, sides.Read(0, entry, 12));
            Assert.AreEqual(0, buffer.Length);
            _game.Entities.DestroyEntity(entity);
        }

        [Test]
        public unsafe void SnapshotWithoutProvenanceRestoresTheEmptyDeferredCount()
        {
            Steps(1);
            var entities = _game.Entities;
            var row = _game.Rows[0];
            entities.RemoveComponent<KindEntryProvenance>(row);
            var entries = entities.GetBuffer<DamageEntry>(row);
            entries.Add(new DamageEntry { Flags = global::Tl.KindEntryFlags.Pulse | global::Tl.KindEntryFlags.Ready });
            var entryBytes = (byte*)entries.GetUnsafePtr();
            *(int*)(entryBytes + 8) = 17;
            const uint trailingBytes = 0xF1C67A94u;
            *(uint*)(entryBytes + 12) = trailingBytes;
            var snapshotter = new TimelineSnapshotter();
            var snapshot = TimelineSnapshot.Create(Allocator.Persistent, 4096);
            try
            {
                Assert.IsTrue(snapshotter.Capture(entities, ref snapshot));
                var bytes = (byte*)snapshot.Data.GetUnsafePtr();
                ((ushort*)bytes)[2] = 4;
                Assert.AreEqual(1, (*(V4SnapshotHeader*)bytes).HasKind);
                var walkedLanesAt = sizeof(V4SnapshotHeader) + 5;
                UnsafeUtility.MemMove(bytes + walkedLanesAt, bytes + walkedLanesAt + 8, snapshot.Length - walkedLanesAt - 8);
                snapshot.Data.ResizeUninitialized(snapshot.Length - 8);
                bytes = (byte*)snapshot.Data.GetUnsafePtr();
                var end = 0;
                while (end <= snapshot.Length - 4 && *(uint*)(bytes + end) != trailingBytes) end++;
                Assert.LessOrEqual(end, snapshot.Length - 4);
                UnsafeUtility.MemMove(bytes + end, bytes + end + 4, snapshot.Length - end - 4);
                snapshot.Data.ResizeUninitialized(snapshot.Length - 4);
                entities.GetBuffer<DamageEntry>(row).Clear();
                var sides = new KindEntrySides(entities.AddBuffer<KindEntryProvenance>(row), 0);
                var entry = new global::Tl.KindEntry { Flags = global::Tl.KindEntryFlags.Pulse };
                sides.Set(0, &entry, 12, new global::Tl.KindProvenance { Batch = 1 });
                Assert.AreEqual(1, sides.DeferredCount);
                Assert.IsTrue(snapshotter.Restore(entities, in snapshot));
                var buffer = entities.GetBuffer<KindEntryProvenance>(row);
                Assert.AreEqual(0, buffer.Length);
                Assert.AreEqual(0, new KindEntrySides(buffer, 0).DeferredCount);
                var restored = entities.GetBuffer<DamageEntry>(row);
                Assert.AreEqual(1, restored.Length);
                var restoredBytes = (byte*)restored.GetUnsafeReadOnlyPtr();
                Assert.AreEqual(17, *(int*)(restoredBytes + 8));
                Assert.AreEqual(0u, *(uint*)(restoredBytes + 12));
            }
            finally
            {
                snapshot.Dispose();
                snapshotter.Dispose();
            }
        }

        [Test]
        public void RepublishKeepsTheKeyClearsTheHistoryAndKeepsTheAppliedPulse()
        {
            Steps(1);
            var entities = _game.Entities;
            var row = _game.Rows[0];
            entities.GetBuffer<TimelineRequest>(row).Add(TimelineRequest.Start(0, KindWorld.Jump, instanceKey: 42));
            Steps(1);
            Assert.AreEqual(42u, entities.GetBuffer<PlaybackSideState>(row)[0].InstanceKey);
            Assert.AreEqual(0, _game.Slots(0)[0].Tick);
            Assert.AreEqual(-1, _game.Stamina(0));
            Swap(KindWorld.Jump);
            var kept = entities.GetBuffer<PlaybackSideState>(row, true);
            Assert.AreEqual(1, kept.Length);
            Assert.AreEqual(42u, kept[0].InstanceKey);
            Assert.IsTrue(kept[0].History.Empty);
            _game.Step(false);
            Assert.IsTrue(Plays(0, KindWorld.Jump));
            Assert.AreEqual(0, _game.Slots(0)[0].Tick);
            Assert.AreEqual(-1, _game.Stamina(0));
        }

        [Test]
        public void SwappingOneTimelinePreservesTheKeyOfAnother()
        {
            var row = _game.Rows[0];
            var requests = _game.Entities.GetBuffer<TimelineRequest>(row);
            requests.Add(TimelineRequest.Start(0, KindWorld.RunLegacy, instanceKey: 42));
            requests.Add(TimelineRequest.Start(0, KindWorld.Jump, instanceKey: 7));
            Steps(2);
            Assert.IsTrue(Plays(0, KindWorld.RunLegacy));
            Assert.AreEqual(1, System.Array.Find(_game.Slots(0), slot => slot.Timeline == KindWorld.Jump).Tick);
            Assert.AreEqual(-1, _game.Stamina(0));
            var before = _game.Entities.GetBuffer<PlaybackSideState>(row, true);
            Assert.AreEqual(2, before.Length);
            CollectionAssert.AreEquivalent(new[] { 42u, 7u }, new[] { before[0].InstanceKey, before[1].InstanceKey });

            Swap(KindWorld.Jump);

            var side = _game.Entities.GetBuffer<PlaybackSideState>(row, true);
            Assert.AreEqual(2, side.Length);
            CollectionAssert.AreEquivalent(new[] { 42u, 7u }, new[] { side[0].InstanceKey, side[1].InstanceKey });
            _game.Entities.GetBuffer<TimelineRequest>(row).Add(TimelineRequest.StopInstance(0, 42));
            _game.Step(false);
            _game.Step(false);
            Assert.IsFalse(Plays(0, KindWorld.RunLegacy));
            Assert.IsTrue(Plays(0, KindWorld.Jump));
            Assert.AreEqual(0, System.Array.Find(_game.Slots(0), slot => slot.Timeline == KindWorld.Jump).Tick);
            Assert.AreEqual(0, _game.Stamina(0));
        }

        [Test]
        public unsafe void KindFreeAdvanceKeepsKeyedHistoryInALibraryWithoutHandovers()
        {
            var entities = _game.Entities;
            var row = entities.CreateEntity(typeof(Playback), typeof(PlaybackSideState));
            entities.GetBuffer<Playback>(row).Add(new Playback { Timeline = 1, Tick = 1, Flags = global::Tl.PlaybackFlags.HasSideState });
            entities.GetBuffer<PlaybackSideState>(row).Add(new PlaybackSideState { InstanceKey = 42 });
            var loop = new global::Tl.LibraryTimeline { Duration = 2, Loop = 1 };
            using var targets = entities.CreateEntityQuery(ComponentType.ReadWrite<Playback>(), ComponentType.ReadWrite<PlaybackSideState>());
            var job = new TimelineAdvanceJob
            {
                View = new global::Tl.LibraryView { NoNext = true, Timelines = &loop, TimelineCount = 1 },
                PlaybackHandle = entities.GetBufferTypeHandle<Playback>(false),
                SideHandle = entities.GetBufferTypeHandle<PlaybackSideState>(false),
            };
            job.Run(targets);
            var side = entities.GetBuffer<PlaybackSideState>(row)[0];
            Assert.IsFalse(side.History.Empty);
            Assert.AreEqual(42u, side.InstanceKey);
            entities.DestroyEntity(row);
        }

        [Test]
        public unsafe void DamageEntriesKeepTheirInlineCapacityWithFiringCoordinates()
        {
            Assert.AreEqual(16, sizeof(DamageEntry));
            Assert.AreEqual(10, DamageKind.InlineCapacity);
        }

        [Test]
        public void AFiniteTimelineEndRemovesItsEntriesAndFreesTheSlot()
        {
            _game.Start(0, KindWorld.SpeedBoost);
            Steps(20);
            Assert.AreEqual(100f, _game.Motion(0).X);
            Assert.AreEqual(1, _game.Spans(0, "KindGame.Locomotion"));
            _game.Step();
            Assert.AreEqual(100f, _game.Motion(0).X);
            Assert.AreEqual(0, _game.Spans(0, "KindGame.Locomotion"));
            Assert.IsFalse(_game.Active<LocomotionActive>(0));
            Assert.AreEqual(0, _game.Slots(0)[0].Timeline);
        }

        [Test]
        public void APausedPlaybackKeepsItsTickAndContributesNothing()
        {
            _game.Start(0, KindWorld.Run);
            Steps(2);
            _game.Edit(0, 0, p => { p.Flags |= global::Tl.PlaybackFlags.Paused; return p; });
            Steps(3);
            Assert.AreEqual(4f, _game.Motion(0).X);
            Assert.AreEqual(1, _game.Slots(0)[0].Tick);
            _game.Edit(0, 0, p => { p.Flags &= ~global::Tl.PlaybackFlags.Paused; return p; });
            _game.Step();
            Assert.AreEqual(6f, _game.Motion(0).X);
        }

        [Test]
        public void ReversedStepsUndoWhatForwardStepsDid()
        {
            _game.Start(0, KindWorld.Jump);
            Steps(5);
            var up = _game.Motion(0).Y;
            Assert.AreEqual(5 * 6f, up);
            for (var i = 0; i < 4; i++)
                _game.Step(false);
            Assert.AreEqual(0, _game.Slots(0)[0].Tick);
            Assert.AreEqual(6f, _game.Motion(0).Y);
        }

        [Test]
        public void PulsesToAnEntityWithoutTheKindAreCountedAndDropped()
        {
            var bare = _game.Entities.CreateEntity();
            var sender = _game.Tick.BeginPulses(1);
            var writer = sender.Writer;
            writer.Begin(0);
            DamageKind.Pulses(writer).To(bare, 5);
            writer.End();
            _game.Step();
            Assert.AreEqual(1, _game.Tick.DroppedPulses);
            Assert.AreEqual(1000, _game.Health(0));
        }

        [Test]
        public void PulsesQueuedForAnEntityDestroyedBeforeTheTickAreCountedAndDropped()
        {
            _game.Damage(0, 5);
            _game.Damage(1, 5);
            _game.Entities.DestroyEntity(_game.Rows[0]);
            _game.Step();
            _game.Step();
            Assert.AreEqual(1, _game.Tick.DroppedPulses);
            Assert.AreEqual(995, _game.Health(1));
        }

        [Test]
        public void AResetDropsTheGamePulsesQueuedForItsEntityBeforeTheStep()
        {
            _game.Damage(0, 5);
            _game.Damage(1, 5);
            _game.Entities.GetBuffer<TimelineRequest>(_game.Rows[0]).Add(TimelineRequest.Reset(0));
            _game.Step();
            Assert.AreEqual(1000, _game.Health(0));
            Assert.AreEqual(995, _game.Health(1));
            _game.Damage(0, 5);
            _game.Step();
            Assert.AreEqual(995, _game.Health(0));
            Assert.AreEqual(0, _game.Tick.DroppedPulses);
        }

        [Test]
        public void FullPlaybackCountsOverflowAndPreservesTheOccupiedChannel()
        {
            var requests = _game.Entities.GetBuffer<TimelineRequest>(_game.Rows[0]);
            requests.Add(TimelineRequest.Start(0, KindWorld.Run));
            for (uint key = 1; key < global::Tl.PlaybackTable.MaxSlots; key++)
                requests.Add(TimelineRequest.Start(0, KindWorld.SpeedBoost, instanceKey: key));
            requests.Add(TimelineRequest.Start(0, KindWorld.SpeedBoost, instanceKey: 1));
            _game.Step();
            Assert.AreEqual(global::Tl.PlaybackTable.MaxSlots, _game.Slots(0).Length);
            Assert.AreEqual(0, _game.Tick.DroppedStarts);

            _game.Start(0, KindWorld.Jump);
            _game.Start(0, KindWorld.SpeedBoost);
            _game.Start(1, KindWorld.Jump);
            _game.Step();
            Assert.AreEqual(2, _game.Tick.DroppedStarts);
            Assert.IsTrue(Plays(0, KindWorld.Run));
            Assert.IsFalse(Plays(0, KindWorld.Jump));
            Assert.IsTrue(Plays(1, KindWorld.Jump));
        }

        [Test]
        public void AStartOfAnIdPastTheLibraryIsDroppedAndCountedAndIdZeroIsANoOp()
        {
            var before = _game.Slots(0).Length;
            var requests = _game.Entities.GetBuffer<TimelineRequest>(_game.Rows[0]);
            requests.Add(TimelineRequest.Start(0, 60000));
            requests.Add(TimelineRequest.Start(0, 0));
            _game.Step();
            Assert.AreEqual(1, _game.Tick.DroppedStarts);
            Assert.AreEqual(before, _game.Slots(0).Length);
        }

        [Test]
        public void AStartOnAnEntityWithoutTheKindsAddsThemAndPlaysInTheSameStep()
        {
            var bare = _game.Entities.CreateEntity(typeof(Playback), typeof(TimelineRequest), typeof(TimelinePlaying));
            _game.Entities.SetComponentEnabled<TimelinePlaying>(bare, false);
            _game.Entities.GetBuffer<TimelineRequest>(bare).Add(TimelineRequest.Start(0, KindWorld.Run));
            _game.Start(0, KindWorld.Run);
            _game.Step();
            Assert.AreEqual(0, _game.Tick.DroppedStarts);
            foreach (var type in LocomotionKind.Types)
                Assert.IsTrue(_game.Entities.HasComponent(bare, type), type.ToString());
            Assert.IsTrue(_game.Entities.HasComponent<Movement_MotionData>(bare));
            Assert.AreEqual(1, _game.Entities.GetBuffer<Playback>(bare).Length);
            Assert.AreEqual(KindWorld.Run, _game.Entities.GetBuffer<Playback>(bare)[0].Timeline);
            Assert.AreEqual(_game.Entities.GetBuffer<Playback>(_game.Rows[0])[0].Tick, _game.Entities.GetBuffer<Playback>(bare)[0].Tick);
        }

        [Test]
        public void TheCheckedStartsSystemThrowsOnceForEachNewDroppedStart()
        {
            var check = _game.World.CreateSystem<TlCheckedStartsSystem>();
            _game.Step();
            check.Update(_game.World.Unmanaged);
            _game.Start(0, 60000);
            _game.Step();
            UnityEngine.TestTools.LogAssert.Expect(UnityEngine.LogType.Exception, new System.Text.RegularExpressions.Regex(@"InvalidOperationException: Tl: 1 start\(s\) dropped"));
            check.Update(_game.World.Unmanaged);
            Assert.AreEqual(1, _game.Tick.DroppedStarts);
            check.Update(_game.World.Unmanaged);
        }

        [Test]
        public void AnEntityWithSomeKindsGetsTheRestOnTheStartThatNeedsThemAndPlaysLikeAFullRow()
        {
            var partial = _game.Entities.CreateEntity(typeof(Playback), typeof(TimelineRequest), typeof(TimelinePlaying));
            _game.Entities.SetComponentEnabled<TimelinePlaying>(partial, false);
            foreach (var type in LocomotionKind.Types)
                _game.Entities.AddComponent(partial, type);
            LocomotionKind.Init(_game.Entities, partial);
            global::Tl.TlRequests.Start(_game.Entities.GetBuffer<TimelineRequest>(partial), KindWorld.Run);
            _game.Start(0, KindWorld.Run);
            Steps(2);
            Assert.AreEqual(0, _game.Tick.DroppedStarts);
            Assert.IsFalse(_game.Entities.HasComponent(partial, LiftKind.Types[0]));
            global::Tl.TlRequests.Start(_game.Entities.GetBuffer<TimelineRequest>(partial), KindWorld.Jump);
            _game.Start(0, KindWorld.Jump);
            Steps(1);
            Assert.AreEqual(0, _game.Tick.DroppedStarts);
            var row = _game.Entities.GetBuffer<Playback>(_game.Rows[0]).AsNativeArray().ToArray();
            var played = _game.Entities.GetBuffer<Playback>(partial).AsNativeArray().ToArray();
            Assert.AreEqual(row.Length, played.Length);
            for (var i = 0; i < row.Length; i++)
            {
                Assert.AreEqual(row[i].Timeline, played[i].Timeline, "slot " + i);
                Assert.AreEqual(row[i].Tick, played[i].Tick, "slot " + i);
                Assert.AreEqual(row[i].Flags, played[i].Flags, "slot " + i);
            }
        }

        [Test]
        public void AnOverflowedBufferReturnsInlineAfterItsPulsesAreApplied()
        {
            var inline = DamageKind.InlineCapacity;
            for (var i = 0; i < inline + 4; i++)
                _game.Damage(0, 1);
            _game.TickHandle.Update(_game.World.Unmanaged);
            _game.Entities.CompleteAllTrackedJobs();
            Assert.Greater(_game.Entities.GetBuffer<DamageEntry>(_game.Rows[0]).Capacity, inline);
            _game.VitalsHandle.Update(_game.World.Unmanaged);
            _game.Entities.CompleteAllTrackedJobs();
            Assert.AreEqual(inline, _game.Entities.GetBuffer<DamageEntry>(_game.Rows[0]).Capacity);
            Assert.AreEqual(1000 - (inline + 4), _game.Health(0));
        }

        [Test]
        public void AFeederReadsAnotherEntityThroughAComponentLookupContext()
        {
            var leader = _game.Entities.CreateEntity(typeof(Anchor));
            _game.Entities.SetComponentData(leader, new Anchor { Boost = 3f });
            _game.Entities.SetComponentData(_game.Rows[1], new Movement_TargetData { Value = new Target { Value = leader } });
            _game.Start(0, KindWorld.Run);
            _game.Start(1, KindWorld.Run);
            Steps(2);
            Assert.AreEqual(4f, _game.Motion(0).X);
            Assert.AreEqual(12f, _game.Motion(1).X);
        }

        [Test]
        public void ANextChainEntersTheNamedTimelineAtTickZero()
        {
            _game.Start(0, KindWorld.Vault);
            Steps(5);
            var slots = _game.Slots(0);
            Assert.AreEqual(KindWorld.Waltz, slots[0].Timeline);
            Assert.AreEqual(0, slots[0].Tick);
            Assert.AreEqual(43f, _game.Motion(0).X);
            Steps(3);
            slots = _game.Slots(0);
            Assert.AreEqual(KindWorld.Waltz, slots[0].Timeline);
            Assert.AreEqual(2, slots[0].Tick);
        }

        [Test]
        public void AHandedOverPlaybackKeepsItsSourceChannel()
        {
            const byte locomotion = 1, action = 2;
            _game.Start(0, Timelines.Waltz);
            _game.Step();
            Assert.AreEqual(locomotion, _game.Slots(0)[0].Channel);

            _game.Start(1, Timelines.ZCrossChannel);
            _game.Step();
            Assert.AreEqual(action, _game.Slots(1)[0].Channel);
            Steps(2);
            var handed = _game.Slots(1)[0];
            Assert.AreEqual(Timelines.Waltz, handed.Timeline);
            Assert.AreEqual(0, handed.Tick);
            Assert.AreEqual(action, handed.Channel);

            _game.StopChannel(1, locomotion);
            _game.Step();
            Assert.IsTrue(Plays(1, Timelines.Waltz));
            _game.StopChannel(1, action);
            Steps(2);
            Assert.IsFalse(Plays(1, Timelines.Waltz));
        }

        [Test]
        public void RejectingADuplicateStartKeepsTheOccupiedChannel()
        {
            _game.Start(0, Timelines.Run);
            _game.Start(0, Timelines.ZCrossChannel);
            Steps(3);
            Assert.IsTrue(Plays(0, Timelines.Run));
            Assert.IsTrue(Plays(0, Timelines.Waltz));

            _game.Start(0, Timelines.Waltz);
            Steps(2);
            Assert.IsTrue(Plays(0, Timelines.Run));
            Assert.IsTrue(Plays(0, Timelines.Waltz));
            Assert.AreEqual(2, _game.Slots(0).Length);
        }

        [Test]
        public void AHoldTimelineKeepsItsLastTickAndEndsQuietly()
        {
            _game.Start(0, KindWorld.Waltz);
            Steps(3);
            Assert.AreEqual(2, _game.Slots(0)[0].Tick);
            _game.Step();
            var slots = _game.Slots(0);
            Assert.AreEqual(KindWorld.Waltz, slots[0].Timeline);
            Assert.AreEqual(2, slots[0].Tick);
            Assert.AreNotEqual(0, (int)(slots[0].Flags & global::Tl.PlaybackFlags.Ended));
            Assert.AreEqual(0, _game.Spans(0, "KindGame.Locomotion"));
            Assert.AreEqual(21f, _game.Motion(0).X);
            _game.Step();
            Assert.AreEqual(2, _game.Slots(0)[0].Tick);
            Assert.AreEqual(21f, _game.Motion(0).X);
        }

        [Test]
        public void DirectPulseToSpansOnlyKindIsDropped()
        {
            _game.Step();
            var before = _game.Motion(0);
            var sender = _game.Tick.BeginPulses(1);
            var writer = sender.Writer;
            writer.Begin(0);
            new KindPulses<Speed>(writer, LocomotionKind.Id).To(_game.Rows[0], new Speed { Value = 9f, Priority = 1 });
            writer.End();
            _game.Step();
            Assert.AreEqual(1, _game.Tick.DroppedPulses);
            Assert.AreEqual(before.X, _game.Motion(0).X);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void FastPulsesPreserveEnabledRecipientsWithoutHoldingDisabledHits(bool moveChunk)
        {
            _game.Step();
            _game.Step();
            _game.Start(0, KindWorld.Stomp);
            _game.Start(1, KindWorld.Stomp);
            _game.Start(2, KindWorld.Stomp);
            _game.Step();
            _game.Step();
            _game.TickHandle.Update(_game.World.Unmanaged);
            _game.Entities.SetComponentEnabled<DamageEnabled>(_game.Rows[2], false);
            if (moveChunk)
            {
                _game.Entities.AddComponentData(_game.Rows[0], new Aim { Target = _game.Rows[1] });
                _game.Entities.DestroyEntity(_game.Rows[3]);
            }
            _game.MovementHandle.Update(_game.World.Unmanaged);
            _game.VitalsHandle.Update(_game.World.Unmanaged);
            _game.Entities.CompleteAllTrackedJobs();
            Assert.AreEqual(975, _game.Health(0));
            Assert.AreEqual(975, _game.Health(1));
            Assert.AreEqual(1000, _game.Health(2));
            Assert.AreEqual(0, _game.Entities.GetBuffer<DamageEntry>(_game.Rows[2]).Length);
            _game.Entities.SetComponentEnabled<DamageEnabled>(_game.Rows[2], true);
            _game.Step();
            Assert.AreEqual(975, _game.Health(0));
            Assert.AreEqual(975, _game.Health(1));
            Assert.AreEqual(1000, _game.Health(2));
            Assert.AreEqual(0, _game.Entities.GetBuffer<DamageEntry>(_game.Rows[2]).Length);
        }

        [Test]
        public unsafe void RestoringFastPulsesUsesTheOriginalEntityAfterAChunkMove()
        {
            Steps(2);
            _game.Start(0, KindWorld.Stomp);
            Steps(2);
            var entities = _game.Entities;
            var row = _game.Rows[0];
            _game.TickHandle.Update(_game.World.Unmanaged);
            entities.CompleteAllTrackedJobs();
            using var library = entities.CreateEntityQuery(typeof(TimelineLibrary));
            var index = library.GetSingleton<TimelineLibrary>().Kinds;
            var damage = index.KindOf(DamageKind.Id);
            Assert.GreaterOrEqual(damage, 0);
            Assert.AreNotEqual(0ul, *index.TickFastPulses & (1ul << damage));
            var hits = 0;
            for (var thread = 0; thread < index.ThreadCount; thread++)
                hits += index.PulseLanes[damage * index.ThreadCount + thread].Count;
            Assert.AreEqual(1, hits);
            var oldChunk = entities.GetChunk(row);

            var snapshotter = new TimelineSnapshotter();
            var snapshot = TimelineSnapshot.Create(Allocator.Persistent, 4096);
            try
            {
                Assert.IsTrue(snapshotter.Capture(entities, ref snapshot));
                entities.AddComponentData(row, new Aim { Target = _game.Rows[1] });
                Assert.AreNotEqual(oldChunk, entities.GetChunk(row));
                _game.TickHandle.Update(_game.World.Unmanaged);
                entities.CompleteAllTrackedJobs();

                Assert.IsTrue(snapshotter.Restore(entities, in snapshot));
                _game.VitalsHandle.Update(_game.World.Unmanaged);
                entities.CompleteAllTrackedJobs();
                Assert.AreEqual(975, _game.Health(0));
                for (var i = 1; i < Rows; i++) Assert.AreEqual(1000, _game.Health(i));
            }
            finally
            {
                snapshot.Dispose();
                snapshotter.Dispose();
            }
        }

        [Test]
        public void BackToBackTicksWithoutVitalsPreserveFastPulses()
        {
            _game.Step();
            _game.Step();
            _game.Start(0, KindWorld.Stomp);
            for (var i = 0; i < 6; i++)
                _game.TickHandle.Update(_game.World.Unmanaged);
            _game.VitalsHandle.Update(_game.World.Unmanaged);
            _game.Entities.CompleteAllTrackedJobs();
            Assert.AreEqual(965, _game.Health(0));
        }

        [Test]
        public void StopAndSteppingSlotOnSameEntityStayConsistent()
        {
            _game.Step();
            _game.Step();
            _game.Start(0, KindWorld.Jump);
            _game.Start(0, KindWorld.Stomp);
            _game.Start(1, KindWorld.Run);
            _game.Start(1, KindWorld.Stomp);
            _game.Step();
            _game.Step();
            _game.Stop(0, KindWorld.Jump);
            _game.Start(1, KindWorld.Jump);
            _game.Step();
            Assert.AreEqual(975, _game.Health(0));
            Assert.AreEqual(12f, _game.Motion(0).Y);
            Assert.AreEqual(-1, _game.Stamina(0));
            Assert.AreEqual(975, _game.Health(1));
            Assert.AreEqual(5f, _game.Motion(1).X);
            Assert.AreEqual(6f, _game.Motion(1).Y);
        }

        [Test]
        public void DisabledGamePulsesDoNotRetainEntriesOrReplayAfterEnable()
        {
            Steps(2);
            var entities = _game.Entities;
            var row = _game.Rows[0];
            var capacity = entities.GetBuffer<DamageEntry>(row).Capacity;
            var dropped = _game.Tick.DroppedPulses;
            entities.SetComponentEnabled<DamageEnabled>(row, false);
            for (var i = 0; i < 64; i++)
            {
                _game.Damage(0, 17);
                _game.Step();
            }

            entities.CompleteAllTrackedJobs();
            Assert.AreEqual(1000, _game.Health(0));
            Assert.AreEqual(0, entities.GetBuffer<DamageEntry>(row).Length);
            Assert.AreEqual(capacity, entities.GetBuffer<DamageEntry>(row).Capacity);
            Assert.IsFalse(entities.IsComponentEnabled<DamageActive>(row));
            Assert.AreEqual(dropped, _game.Tick.DroppedPulses);

            entities.SetComponentEnabled<DamageEnabled>(row, true);
            _game.Step();
            Assert.AreEqual(1000, _game.Health(0));
            _game.Damage(0, 23);
            _game.Step();
            Assert.AreEqual(977, _game.Health(0));
            _game.Step();
            Assert.AreEqual(977, _game.Health(0));
        }

        [TestCase(false)]
        [TestCase(true)]
        public unsafe void DisabledFastPulsesDoNotSpillOrReplayAfterEnable(bool tickWithoutVitals)
        {
            Steps(2);
            _game.Start(0, KindWorld.Stomp);
            _game.Start(1, KindWorld.Stomp);
            Steps(2);
            var entities = _game.Entities;
            var row = _game.Rows[1];
            entities.SetComponentEnabled<DamageEnabled>(row, false);
            _game.TickHandle.Update(_game.World.Unmanaged);
            entities.CompleteAllTrackedJobs();
            using var library = entities.CreateEntityQuery(typeof(TimelineLibrary));
            var index = library.GetSingleton<TimelineLibrary>().Kinds;
            var damage = index.KindOf(DamageKind.Id);
            Assert.GreaterOrEqual(damage, 0);
            Assert.AreNotEqual(0ul, *index.TickFastPulses & (1ul << damage));
            var hits = 0;
            for (var thread = 0; thread < index.ThreadCount; thread++)
                hits += index.PulseLanes[damage * index.ThreadCount + thread].Count;
            Assert.GreaterOrEqual(hits, 1);

            if (tickWithoutVitals) _game.TickHandle.Update(_game.World.Unmanaged);
            _game.VitalsHandle.Update(_game.World.Unmanaged);
            entities.CompleteAllTrackedJobs();
            Assert.AreEqual(975, _game.Health(0));
            Assert.AreEqual(1000, _game.Health(1));
            Assert.AreEqual(0, entities.GetBuffer<DamageEntry>(row).Length);
            var provenance = entities.GetBuffer<KindEntryProvenance>(row);
            for (var i = 0; i < provenance.Length; i++)
                Assert.AreNotEqual(damage, provenance[i].Kind);

            entities.SetComponentEnabled<DamageEnabled>(row, true);
            _game.Step();
            Assert.AreEqual(975, _game.Health(0));
            Assert.AreEqual(1000, _game.Health(1));
        }

        [Test]
        public void ADisabledKindWithOnlyAGamePulseDoesNotDirtyItsBuffers()
        {
            Steps(2);
            var entities = _game.Entities;
            var row = _game.Rows[0];
            _game.Damage(0, 17);
            _game.TickHandle.Update(_game.World.Unmanaged);
            entities.CompleteAllTrackedJobs();
            entities.SetComponentEnabled<DamageEnabled>(row, false);
            var entryVersion = Version<DamageEntry>();
            var provenanceVersion = Version<KindEntryProvenance>();

            _game.VitalsHandle.Update(_game.World.Unmanaged);
            entities.CompleteAllTrackedJobs();

            Assert.AreEqual(1, entities.GetBuffer<DamageEntry>(row, true).Length);
            Assert.AreEqual(entryVersion, Version<DamageEntry>());
            Assert.AreEqual(provenanceVersion, Version<KindEntryProvenance>());

            uint Version<T>() where T : unmanaged, IBufferElementData
            {
                var handle = entities.GetBufferTypeHandle<T>(true);
                return entities.GetChunk(row).GetChangeVersion(ref handle);
            }
        }

        [Test]
        public void AGamePulseAdmittedBeforeDisableRemainsBufferedUntilEnable()
        {
            Steps(2);
            var entities = _game.Entities;
            var row = _game.Rows[0];
            _game.Damage(0, 17);
            _game.TickHandle.Update(_game.World.Unmanaged);
            entities.CompleteAllTrackedJobs();
            Assert.AreEqual(1, entities.GetBuffer<DamageEntry>(row).Length);

            entities.SetComponentEnabled<DamageEnabled>(row, false);
            _game.Step();
            Assert.AreEqual(1000, _game.Health(0));
            Assert.AreEqual(1, entities.GetBuffer<DamageEntry>(row).Length);

            entities.SetComponentEnabled<DamageEnabled>(row, true);
            _game.Step();
            Assert.AreEqual(983, _game.Health(0));
            Assert.AreEqual(0, entities.GetBuffer<DamageEntry>(row).Length);
            _game.Step();
            Assert.AreEqual(983, _game.Health(0));
        }

        [TestCase(false)]
        [TestCase(true)]
        public unsafe void AdmittedGamePulseSurvivesTwoOmittedFramesWithoutRepublishing(bool omitEntity)
        {
            Steps(2);
            var entities = _game.Entities;
            var row = _game.Rows[0];
            using var library = entities.CreateEntityQuery(typeof(TimelineLibrary));
            _game.Damage(0, 17);
            _game.TickHandle.Update(_game.World.Unmanaged);
            entities.CompleteAllTrackedJobs();
            CheckEntry();
            var before = library.GetSingleton<TimelineLibrary>();
            entities.SetComponentEnabled<DamageEnabled>(row, false);
            if (omitEntity) entities.AddComponent<Disabled>(row);
            Steps(2);
            entities.CompleteAllTrackedJobs();
            Assert.AreEqual(1000, _game.Health(0));
            CheckEntry();
            var current = library.GetSingleton<TimelineLibrary>();
            Assert.AreEqual(before.Generation, current.Generation);
            var index = current.Kinds;
            var damage = index.KindOf(DamageKind.Id);
            Assert.That(damage, Is.InRange(0, index.KindCount - 1));
            UnityEngine.Debug.Log("TL80 omitted=" + omitEntity + " scanBeforeEnable=" + index.NeedsBufferScan(damage));
            if (omitEntity) entities.RemoveComponent<Disabled>(row);
            entities.SetComponentEnabled<DamageEnabled>(row, true);
            _game.VitalsHandle.Update(_game.World.Unmanaged);
            entities.CompleteAllTrackedJobs();
            Assert.AreEqual(983, _game.Health(0));
            Assert.AreEqual(0, entities.GetBuffer<DamageEntry>(row, true).Length);
            _game.Step();
            Assert.AreEqual(983, _game.Health(0));

            void CheckEntry()
            {
                var entries = entities.GetBuffer<DamageEntry>(row, true);
                Assert.AreEqual(1, entries.Length);
                var entry = entries[0];
                Assert.AreEqual(0, entry.Timeline);
                Assert.IsTrue((entry.Flags & global::Tl.KindEntryFlags.Pulse) != 0);
                var kinds = library.GetSingleton<TimelineLibrary>().Kinds;
                var slot = kinds.KindOf(DamageKind.Id);
                Assert.That(slot, Is.InRange(0, kinds.KindCount - 1));
                var offset = kinds.ValueOffset(slot);
                Assert.That((int)offset, Is.InRange(0, sizeof(DamageEntry) - sizeof(int)));
                Assert.AreEqual(17, *(int*)((byte*)entries.GetUnsafeReadOnlyPtr() + offset));
            }
        }

        [Test]
        public void ReturningWhileKindDisabledKeepsTheAdmittedPulseUntilFirstEligibleRead()
        {
            Steps(2);
            var entities = _game.Entities;
            var row = _game.Rows[0];
            _game.Damage(0, 17);
            _game.TickHandle.Update(_game.World.Unmanaged);
            entities.CompleteAllTrackedJobs();
            entities.SetComponentEnabled<DamageEnabled>(row, false);
            entities.AddComponent<Disabled>(row);
            Steps(2);
            entities.CompleteAllTrackedJobs();
            entities.RemoveComponent<Disabled>(row);
            var before = EntryVersion();
            Observe();
            Assert.AreEqual(before, EntryVersion());
            Assert.AreEqual(1000, _game.Health(0));
            Assert.AreEqual(1, entities.GetBuffer<DamageEntry>(row, true).Length);
            entities.SetComponentEnabled<DamageEnabled>(row, true);
            Observe();
            Assert.AreEqual(983, _game.Health(0));
            Assert.AreEqual(0, entities.GetBuffer<DamageEntry>(row, true).Length);
            var quiet = EntryVersion();
            Observe();
            Assert.AreEqual(983, _game.Health(0));
            Assert.AreEqual(quiet, EntryVersion());
            Assert.AreEqual(1000, _game.Health(1));

            void Observe()
            {
                _game.VitalsHandle.Update(_game.World.Unmanaged);
                entities.CompleteAllTrackedJobs();
            }

            uint EntryVersion()
            {
                var handle = entities.GetBufferTypeHandle<DamageEntry>(true);
                return entities.GetChunk(row).GetChangeVersion(ref handle);
            }
        }

        [Test]
        public void DisabledGamePulseDoesNotReplayAfterLibraryRepublish()
        {
            _game.Step();
            _game.Step();
            _game.Entities.SetComponentEnabled<DamageEnabled>(_game.Rows[0], false);
            _game.Damage(0, 17);
            _game.Step();
            _game.Entities.CompleteAllTrackedJobs();
            using var next = TlLibrary.FromBytes(KindLibraryBytes.Bytes());
            next.Publish(_game.Entities);
            _game.Step();
            Assert.AreEqual(1000, _game.Health(0));
            _game.Entities.SetComponentEnabled<DamageEnabled>(_game.Rows[0], true);
            _game.Step();
            Assert.AreEqual(1000, _game.Health(0));
        }

        [StructLayout(LayoutKind.Sequential)]
        struct V4SnapshotHeader
        {
            public uint Magic;
            public ushort Version;
            public ushort KindCount;
            public ushort ColumnCount;
            public ushort EventCount;
            public uint Generation;
            public int EntityCount;
            public byte HasStep;
            public byte Forward;
            public byte HasClock;
            public byte HasKind;
            public ushort Now;
            public int GlideStepDir;
            public int GlideLimit;
            public byte HasDense;
            public sbyte DenseDirection;
            public ushort DenseClock;
            public uint DenseSequence;
            public int IndexKindCount;
        }
    }
}
