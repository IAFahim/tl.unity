using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using NUnit.Framework;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Entities;

namespace Tl.Unity.Tests
{
    [TestFixture]
    public unsafe class TimelineSnapshotTests
    {
        const ushort Loop = 1;
        const ushort Stomp = 2;

        IntPtr _memory;
        World _world;
        EntityManager _entities;
        Entity _library;
        Entity _row;
        SystemHandle _requests;
        SystemHandle _advance;
        TimelineSnapshotter _snapshotter;
        TimelineSnapshot _snapshot;

        [SetUp]
        public void SetUp()
        {
            _memory = Marshal.AllocHGlobal(2 * sizeof(global::Tl.LibraryTimeline));
            var timelines = (global::Tl.LibraryTimeline*)_memory;
            timelines[0] = new global::Tl.LibraryTimeline { Id = Loop, Loop = 1, Duration = 40 };
            timelines[1] = new global::Tl.LibraryTimeline { Id = Stomp, Channel = 1, Duration = 30 };
            var view = new global::Tl.LibraryView { Version = 1, TimelineCount = 2, Timelines = timelines };
            _world = new World("TlSnapshotTests");
            _entities = _world.EntityManager;
            _library = _entities.CreateEntity();
            _entities.AddComponentData(_library, new TimelineLibrary { View = view });
            _entities.AddComponentData(_library, new TimelineStep { Forward = true });
            _row = _entities.CreateEntity(typeof(Playback), typeof(TimelineRequest));
            _requests = _world.CreateSystem<TimelineRequestSystem>();
            _advance = _world.CreateSystem<TimelineAdvanceSystem>();
            _snapshot = TimelineSnapshot.Create(Allocator.Persistent, 1024);
        }

        [TearDown]
        public void TearDown()
        {
            _snapshotter.Dispose();
            _snapshot.Dispose();
            if (_world != null && _world.IsCreated) _world.Dispose();
            _world = null;
            if (_memory != IntPtr.Zero) Marshal.FreeHGlobal(_memory);
            _memory = IntPtr.Zero;
        }

        void StepOnce()
        {
            _requests.Update(_world.Unmanaged);
            _advance.Update(_world.Unmanaged);
            _entities.CompleteAllTrackedJobs();
        }

        List<Playback[]> RunTicks(int count)
        {
            var trace = new List<Playback[]>(count);
            for (var i = 0; i < count; i++)
            {
                StepOnce();
                trace.Add(_entities.GetBuffer<Playback>(_row).AsNativeArray().ToArray());
            }
            return trace;
        }

        [Test]
        public void EveryTruncatedSnapshotLeavesLiveStateUntouched()
        {
            _entities.AddComponentData(_library, new TimelineKindClock { Now = 11 });
            _entities.AddComponentData(_library, new TimelineDense { Clock = 12 });
            _entities.AddBuffer<ClosedPlayback>(_library);
            _entities.GetBuffer<Playback>(_row).Add(new Playback { Timeline = Loop, Tick = 13 });
            Assert.IsTrue(_snapshotter.Capture(_entities, ref _snapshot));

            _entities.SetComponentData(_library, new TimelineStep { Forward = false });
            _entities.SetComponentData(_library, new TimelineKindClock { Now = 21 });
            _entities.SetComponentData(_library, new TimelineDense { Clock = 22 });
            _entities.GetBuffer<ClosedPlayback>(_library).Add(new ClosedPlayback { Slot = 3 });
            var livePlaybacks = _entities.GetBuffer<Playback>(_row);
            livePlaybacks[0] = new Playback { Timeline = Stomp, Tick = 23 };

            for (var length = _snapshot.Length - 1; length >= 0; length--)
            {
                _snapshot.Data.ResizeUninitialized(length);
                Assert.IsFalse(_snapshotter.Restore(_entities, in _snapshot), "Length " + length);
                Assert.IsFalse(_entities.GetComponentData<TimelineStep>(_library).Forward);
                Assert.AreEqual(21, _entities.GetComponentData<TimelineKindClock>(_library).Now);
                Assert.AreEqual(22, _entities.GetComponentData<TimelineDense>(_library).Clock);
                Assert.AreEqual(3, _entities.GetBuffer<ClosedPlayback>(_library)[0].Slot);
                Assert.AreEqual(23, _entities.GetBuffer<Playback>(_row)[0].Tick);
            }
        }

        [Test]
        public void SnapshotWithTrailingBytesLeavesLiveStateUntouched()
        {
            Assert.IsTrue(_snapshotter.Capture(_entities, ref _snapshot));
            _entities.SetComponentData(_library, new TimelineStep { Forward = false });
            _snapshot.Data.Add(0);

            Assert.IsFalse(_snapshotter.Restore(_entities, in _snapshot));
            Assert.IsFalse(_entities.GetComponentData<TimelineStep>(_library).Forward);
        }

        [TestCase(typeof(Playback))]
        [TestCase(typeof(TimelineRequest))]
        public void SnapshotWithMissingDestinationComponentLeavesLiveStateUntouched(Type component)
        {
            Assert.IsTrue(_snapshotter.Capture(_entities, ref _snapshot));
            _entities.SetComponentData(_library, new TimelineStep { Forward = false });
            _entities.RemoveComponent(_row, ComponentType.ReadWrite(component));

            Assert.IsFalse(_snapshotter.Restore(_entities, in _snapshot));
            Assert.IsFalse(_entities.GetComponentData<TimelineStep>(_library).Forward);
        }

        [TestCase(4)]
        [TestCase(5)]
        [TestCase(6)]
        [TestCase(7)]
        public void SnapshotRestoresTheKeyAndPredecessorAfterAKeyedStop(int format)
        {
            var timelines = (global::Tl.LibraryTimeline*)_memory;
            timelines[1].Duration = 4;
            timelines[1].Next = Loop;
            var library = _entities.GetComponentData<TimelineLibrary>(_library);
            library.Generation = 7;
            _entities.SetComponentData(_library, library);
            _entities.GetBuffer<TimelineRequest>(_row).Start(Stomp, 0, 512);
            RunTicks(4);
            Assert.AreEqual(Loop, _entities.GetBuffer<Playback>(_row)[0].Timeline);
            Assert.AreEqual(0, _entities.GetBuffer<Playback>(_row)[0].Tick);
            Assert.IsTrue(_snapshotter.Capture(_entities, ref _snapshot));
            var data = (byte*)_snapshot.Data.GetUnsafePtr();
            Assert.AreEqual(7, *(ushort*)(data + sizeof(uint)));
            if (format < 7) WriteRawSideState(format);

            _entities.SetComponentData(_library, new TimelineStep { Forward = false });
            var expected = RunTicks(5);
            Assert.AreEqual(Stomp, expected[0][0].Timeline);
            Assert.AreEqual(3, expected[0][0].Tick);

            _entities.GetBuffer<TimelineRequest>(_row).StopInstance(512);
            StepOnce();
            Assert.AreEqual(0, _entities.GetBuffer<Playback>(_row).Length);
            Assert.IsTrue(_snapshotter.Restore(_entities, in _snapshot));

            var state = _entities.GetBuffer<PlaybackSideState>(_row);
            Assert.AreEqual(1, state.Length);
            Assert.AreEqual(512u, state[0].InstanceKey);
            _entities.SetComponentData(_library, new TimelineStep { Forward = false });
            var actual = RunTicks(5);
            for (var tick = 0; tick < expected.Count; tick++) CollectionAssert.AreEqual(expected[tick], actual[tick]);
        }

        [Test]
        public void AFormatSixHeaderWithFormatSevenSidesIsRejectedWithoutMutation()
        {
            var timelines = (global::Tl.LibraryTimeline*)_memory;
            timelines[1].Duration = 4;
            timelines[1].Next = Loop;
            _entities.GetBuffer<TimelineRequest>(_row).Start(Stomp, 0, 512);
            RunTicks(4);
            Assert.IsTrue(_snapshotter.Capture(_entities, ref _snapshot));
            *(ushort*)((byte*)_snapshot.Data.GetUnsafePtr() + sizeof(uint)) = 6;
            _entities.SetComponentData(_library, new TimelineStep { Forward = false });
            var before = _entities.GetBuffer<Playback>(_row).AsNativeArray().ToArray();
            Assert.IsFalse(_snapshotter.Restore(_entities, in _snapshot));
            Assert.IsFalse(_entities.GetComponentData<TimelineStep>(_library).Forward);
            Assert.AreEqual(512u, _entities.GetBuffer<PlaybackSideState>(_row, true)[0].InstanceKey);
            CollectionAssert.AreEqual(before, _entities.GetBuffer<Playback>(_row).AsNativeArray().ToArray());
        }

        [Test]
        public void AFormatFiveRestoreOfACloneBindsTheCopiedReturnPointToTheCloneRow()
        {
            var timelines = (global::Tl.LibraryTimeline*)_memory;
            timelines[1].Duration = 4;
            timelines[1].Next = Loop;
            var library = _entities.GetComponentData<TimelineLibrary>(_library);
            library.Generation = 7;
            _entities.SetComponentData(_library, library);
            _entities.GetBuffer<TimelineRequest>(_row).Start(Stomp, 0, 512);
            RunTicks(4);
            var clone = _entities.Instantiate(_row);
            _entities.DestroyEntity(_row);
            _row = clone;
            Assert.AreEqual(Stomp, _entities.GetBuffer<PlaybackSideState>(_row, true)[0].History.Predecessor);
            Assert.IsTrue(_snapshotter.Capture(_entities, ref _snapshot));
            WriteRawSideState(5);

            _entities.SetComponentData(_library, new TimelineStep { Forward = false });
            StepOnce();
            Assert.AreEqual(Loop, _entities.GetBuffer<Playback>(_row)[0].Timeline);
            Assert.AreEqual(39, _entities.GetBuffer<Playback>(_row)[0].Tick);

            Assert.IsTrue(_snapshotter.Restore(_entities, in _snapshot));
            _entities.SetComponentData(_library, new TimelineStep { Forward = false });
            StepOnce();
            Assert.AreEqual(Stomp, _entities.GetBuffer<Playback>(_row)[0].Timeline);
            Assert.AreEqual(3, _entities.GetBuffer<Playback>(_row)[0].Tick);
            Assert.AreEqual(512u, _entities.GetBuffer<PlaybackSideState>(_row, true)[0].InstanceKey);
        }

        void WriteRawSideState(int format)
        {
            const int headerBytes = 48, sideImageBytes = 59;
            const int rowFlags = 7, lengths = 3;
            var sideOffset = headerBytes + sizeof(Entity) + rowFlags + lengths * sizeof(int) + sizeof(Playback);
            var current = (byte*)_snapshot.Data.GetUnsafeReadOnlyPtr();
            Assert.AreEqual(512u, *(uint*)(current + sideOffset));
            var state = _entities.GetBuffer<PlaybackSideState>(_row, true)[0];
            var raw = (byte*)&state;
            *(int*)(raw + 20) = 0;
            *(int*)(raw + 36) = 0;
            var legacy = TimelineSnapshot.Create(Allocator.Persistent, _snapshot.Length + sizeof(PlaybackSideState) - sideImageBytes);
            legacy.Data.AddRange(current, sideOffset);
            legacy.Data.AddRange(raw, sizeof(PlaybackSideState));
            var tail = sideOffset + sideImageBytes;
            legacy.Data.AddRange(current + tail, _snapshot.Length - tail);
            *(ushort*)((byte*)legacy.Data.GetUnsafePtr() + sizeof(uint)) = (ushort)format;
            _snapshot.Dispose();
            _snapshot = legacy;
        }

        [Test]
        public void ADirectAdvanceInitializerWithAGenerationMatchesTheScheduledPath()
        {
            var timelines = (global::Tl.LibraryTimeline*)_memory;
            timelines[1].Duration = 4;
            timelines[1].Next = Loop;
            var library = _entities.GetComponentData<TimelineLibrary>(_library);
            library.Generation = 7;
            _entities.SetComponentData(_library, library);
            _entities.AddBuffer<PlaybackSideState>(_row);
            var direct = _entities.CreateEntity(typeof(Playback), typeof(PlaybackSideState), typeof(Disabled));
            var initial = new Playback { Timeline = Stomp, Tick = 3, Channel = 1 };
            _entities.GetBuffer<Playback>(_row).Add(initial);
            _entities.GetBuffer<Playback>(direct).Add(initial);
            using var builder = new EntityQueryBuilder(Allocator.Temp).WithAll<Playback, Disabled>()
                .WithOptions(EntityQueryOptions.IncludeDisabledEntities);
            using var query = builder.Build(_entities);
            for (var step = 0; step < 3; step++)
            {
                var backward = step != 0;
                _entities.SetComponentData(_library, new TimelineStep { Forward = !backward });
                _advance.Update(_world.Unmanaged);
                _entities.CompleteAllTrackedJobs();
                new TimelineAdvanceJob
                {
                    View = library.View,
                    PlaybackHandle = _entities.GetBufferTypeHandle<Playback>(false),
                    SideHandle = _entities.GetBufferTypeHandle<PlaybackSideState>(false),
                    Generation = library.Generation,
                    Backward = backward,
                }.Run(query);
                var playback = _entities.GetBuffer<Playback>(direct, true)[0];
                Assert.AreEqual(_entities.GetBuffer<Playback>(_row, true)[0], playback);
                Assert.AreEqual(backward ? Stomp : Loop, playback.Timeline);
                Assert.AreEqual(backward ? 4 - step : 0, playback.Tick);
            }
        }

        [Test]
        public void KindFreeSnapshotAndRestoreMatchFirstRunBitForBitWithZeroWarmAllocations()
        {
            var requests = _entities.GetBuffer<TimelineRequest>(_row);
            requests.Start(Loop);
            requests.Start(Stomp, 4);

            RunTicks(12);
            Assert.IsTrue(_snapshotter.Capture(_entities, ref _snapshot));
            var expected = RunTicks(25);

            Assert.IsTrue(_snapshotter.Restore(_entities, in _snapshot));
            var actual = RunTicks(25);

            Assert.AreEqual(expected.Count, actual.Count);
            for (var i = 0; i < expected.Count; i++)
            {
                Assert.AreEqual(expected[i].Length, actual[i].Length, "Tick " + i + " slot count");
                for (var s = 0; s < expected[i].Length; s++)
                    Assert.AreEqual(expected[i][s], actual[i][s], "Tick " + i + " slot " + s);
            }

            long warmAllocated = 0;
            var allOk = true;
            for (var i = 0; i < 10; i++)
            {
                var before = GC.GetAllocatedBytesForCurrentThread();
                var capOk = _snapshotter.Capture(_entities, ref _snapshot);
                StepOnce();
                var resOk = _snapshotter.Restore(_entities, in _snapshot);
                StepOnce();
                warmAllocated += GC.GetAllocatedBytesForCurrentThread() - before;
                allOk &= capOk && resOk;
            }
            Assert.IsTrue(allOk);
            Assert.AreEqual(0L, warmAllocated, "Warm Capture, Restore, and step allocate zero managed bytes");
        }
    }
}
