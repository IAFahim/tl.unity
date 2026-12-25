using System;
using NUnit.Framework;
using Tl.Unity;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Entities;

namespace KindPure
{
    [DisableAutoCreation]
    public unsafe partial struct DenseReadOnDestroy : ISystem
    {
        public Entity Row;
        public NativeArray<int> Observed;

        public void OnDestroy(ref SystemState state)
        {
            if (!Observed.IsCreated) return;
            var playback = new global::Tl.Playback { Tick = ushort.MaxValue };
            Observed[0] = TimelineTicks.Read(state.EntityManager, Row, &playback, 1);
            Observed[1] = playback.Tick;
            Observed[2] = TimelineTicks.Dense(state.EntityManager).Space == null ? 0 : 1;
        }
    }

    public struct MovedRow : IComponentData { }

    [SetUpFixture]
    public class PackTablesAreReadyAtOnce
    {
        [OneTimeSetUp]
        public void Wait() => KindPackHook.Waits = true;

        [OneTimeTearDown]
        public void Run() => KindPackHook.Waits = false;
    }

    [TestFixture]
    public class DenseOracleTests
    {
        const int MixedDenseRowStepFloor = 832;
        byte[] _first;
        byte[] _second;
        byte[] _shapeFirst;
        byte[] _shapeSecond;
        byte[] _onceFirst;
        byte[] _onceSecond;

        [OneTimeSetUp]
        public void BakeBothControlLibrariesOnce()
        {
            _first = PureControls.Library(false);
            _second = PureControls.Library(true);
            _shapeFirst = PureShapeBench.Library(PureShapeBench.LiveTracks);
            _shapeSecond = PureShapeBench.Library(PureShapeBench.LiveTracks - 1);
            _onceFirst = PureShapeBench.Library(PureShapeBench.LiveTracks, 4, 0.3f);
            _onceSecond = PureShapeBench.Library(PureShapeBench.LiveTracks - 1, 4, 0.3f);
        }

        sealed class SameRequestsToBothWorlds : IPureRequests
        {
            public PureWorld Dense;
            public PureWorld Explicit;

            public void Request(int row, global::Tl.RequestOp op, ushort timeline, ushort at)
            {
                Dense.Request(row, op, timeline, at);
                Explicit.Request(row, op, timeline, at);
            }
        }

        static string Slot(in Playback slot, ushort tick) => "timeline " + slot.Timeline + " tick " + tick + " channel " + slot.Channel + " flags " + slot.Flags + " rate " + slot.Rate + " phase " + slot.Phase;

        static unsafe string FirstDifference(PureWorld dense, PureWorld plain, int step)
        {
            var a = dense.Entities;
            var b = plain.Entities;
            a.CompleteAllTrackedJobs();
            b.CompleteAllTrackedJobs();
            var px = stackalloc global::Tl.Playback[KindSlots.MaxSlots];
            var py = stackalloc global::Tl.Playback[KindSlots.MaxSlots];
            for (var r = 0; r < dense.Rows.Length; r++)
            {
                var x = dense.Rows[r];
                var y = plain.Rows[r];
                var at = "step " + step + " row " + r + ": ";
                var mx = a.GetComponentData<Movement_MotionData>(x).Value;
                var my = b.GetComponentData<Movement_MotionData>(y).Value;
                if (*(ulong*)&mx != *(ulong*)&my) return at + "motion dense (" + mx.X + ", " + mx.Y + ") explicit (" + my.X + ", " + my.Y + ")";
                if (a.GetComponentData<Movement_StaminaData>(x).Value.Value != b.GetComponentData<Movement_StaminaData>(y).Value.Value) return at + "stamina differs";
                if (a.GetComponentData<Vitals_HealthData>(x).Value.Value != b.GetComponentData<Vitals_HealthData>(y).Value.Value) return at + "health differs";
                if (a.IsComponentEnabled<TimelinePlaying>(x) != b.IsComponentEnabled<TimelinePlaying>(y)) return at + "playing bit differs";
                if (a.GetComponentData<TimelinePlaying>(x).Copies != b.GetComponentData<TimelinePlaying>(y).Copies) return at + "sampled copies differ";
                if (a.IsComponentEnabled<LocomotionActive>(x) != b.IsComponentEnabled<LocomotionActive>(y)) return at + "Locomotion active bit differs";
                if (a.IsComponentEnabled<LiftActive>(x) != b.IsComponentEnabled<LiftActive>(y)) return at + "Lift active bit differs";
                if (a.IsComponentEnabled<StatChangeActive>(x) != b.IsComponentEnabled<StatChangeActive>(y)) return at + "StatChange active bit differs";
                if (a.IsComponentEnabled<DamageActive>(x) != b.IsComponentEnabled<DamageActive>(y)) return at + "Damage active bit differs";
                if (a.GetBuffer<LocomotionEntry>(x, true).Length != b.GetBuffer<LocomotionEntry>(y, true).Length) return at + "Locomotion entries differ";
                if (a.GetBuffer<LiftEntry>(x, true).Length != b.GetBuffer<LiftEntry>(y, true).Length) return at + "Lift entries differ";
                if (a.GetBuffer<StatChangeEntry>(x, true).Length != b.GetBuffer<StatChangeEntry>(y, true).Length) return at + "StatChange entries differ";
                if (a.GetBuffer<DamageEntry>(x, true).Length != b.GetBuffer<DamageEntry>(y, true).Length) return at + "Damage entries differ";
                var nx = TimelineTicks.Read(a, x, px, KindSlots.MaxSlots);
                var ny = TimelineTicks.Read(b, y, py, KindSlots.MaxSlots);
                if (nx != ny) return at + "dense has " + nx + " slots, explicit " + ny;
                for (var i = 0; i < nx; i++)
                {
                    var p = *(Playback*)(px + i);
                    var q = *(Playback*)(py + i);
                    if (p.Timeline != q.Timeline || px[i].Tick != py[i].Tick || p.Channel != q.Channel || p.Flags != q.Flags || p.Rate != q.Rate || p.Phase != q.Phase)
                        return at + "slot " + i + " dense " + Slot(in p, px[i].Tick) + ", explicit " + Slot(in q, py[i].Tick);
                }
            }
            return "";
        }

        [TestCase(PromotionMotion.Returned, 14)]
        [TestCase(PromotionMotion.Parked, 3)]
        [TestCase(PromotionMotion.Handed, 31)]
        public void PromotionCreditsOnlyCrossingsAndTheForwardBegin(PromotionMotion motion, int expected)
        {
            using var world = new PureWorld(1, PureControls.PromotionLibrary(), false);
            world.Step(true);
            world.Step(true);
            PureControls.PromotionCase(world.Request, motion, world.Step);
            Assert.AreEqual(expected, world.Entities.GetComponentData<Movement_StaminaData>(world.Rows[0]).Value.Value);
        }

        [Test]
        public void PromotionKeepsTheLastAcceptedHitAndDropsTheRejectedHit()
        {
            CollectionAssert.AreEqual(new[] { 2, 1, 1, 254, 3, 3, 1, 0 }, PureControls.FilteredPromotion());
        }

        [Test]
        public unsafe void DenseClockRolloverKeepsOneLiveSlot()
        {
            using var world = new PureWorld(1, PureControls.ClockLibrary(), true);
            world.Step(true);
            world.Step(true);
            world.Request(0, global::Tl.RequestOp.Start, 1, 0);
            world.Step(true);
            world.Step(true);
            Assert.AreEqual(1, world.DenseRows());
            for (var i = 0; i < 65536; i++) world.Step(true);
            var slot = default(global::Tl.Playback);
            Assert.AreEqual(1, TimelineTicks.Read(world.Entities, world.Rows[0], &slot, 1));
            Assert.AreEqual(2, slot.Tick);
            Assert.AreEqual(1, world.DenseRows());
        }

        [Test]
        public void AllLoopingRowsMatchAcrossSeekAndRewind([Values] PureRows rows)
        {
            var library = PureControls.LoopingLibrary();
            using var dense = new PureWorld(PureControls.Rows, library, null, false, rows, true);
            using var plain = new PureWorld(PureControls.Rows, library, null, false, rows, false);
            var both = new SameRequestsToBothWorlds { Dense = dense, Explicit = plain };
            var digest = global::Tl.TlStateHash.Begin();
            for (var step = 0; step < PureControls.CertifiedSteps; step++)
            {
                PureControls.CertifiedRequests(step, both);
                var forward = PureControls.CertifiedForward(step);
                dense.Step(forward);
                plain.Step(forward);
                var hash = dense.Hash();
                Assert.AreEqual(plain.Hash(), hash, "step " + step);
                digest.Lane(hash);
            }
            Assert.AreEqual(PureControls.CertifiedDigest, digest.Value);
        }

        [TestCase(PureRows.Eager)]
        [TestCase(PureRows.Glide)]
        public void ARowPacksInTheStepThatBeginsItsPlayback(PureRows rows)
        {
            using var dense = new PureWorld(1, _first, null, false, rows, true);
            using var plain = new PureWorld(1, _first, null, false, rows, false);
            var both = new SameRequestsToBothWorlds { Dense = dense, Explicit = plain };
            for (var step = 0; step < 4; step++)
            {
                dense.Step(true);
                plain.Step(true);
            }
            both.Request(0, global::Tl.RequestOp.Start, PureControls.Loop, 1);
            dense.Step(true);
            plain.Step(true);
            Assert.AreEqual("", FirstDifference(dense, plain, 0));
            Assert.AreEqual(1, dense.DenseRows());

            dense.Step(true);
            plain.Step(true);
            Assert.AreEqual("", FirstDifference(dense, plain, 1));
            Assert.AreEqual(1, dense.DenseRows());
        }

        [Test]
        public void DisabledDenseLoopPulsesNeverAccumulate()
        {
            using var world = new PureWorld(1, _first, null, false, PureRows.Eager, true);
            var entities = world.Entities;
            var row = world.Rows[0];
            for (var i = 0; i < 4; i++) world.Step(true);
            world.Request(0, global::Tl.RequestOp.Start, PureControls.Loop, 1);
            world.Step(true);
            entities.CompleteAllTrackedJobs();
            var health = entities.GetComponentData<Vitals_HealthData>(row).Value.Value;
            var capacity = entities.GetBuffer<DamageEntry>(row).Capacity;

            entities.SetComponentEnabled<DamageEnabled>(row, false);
            for (var i = 0; i < 24 * 64; i++) world.Step(true);
            entities.CompleteAllTrackedJobs();
            Assert.AreEqual(health, entities.GetComponentData<Vitals_HealthData>(row).Value.Value);
            Assert.AreEqual(0, entities.GetBuffer<DamageEntry>(row).Length);
            Assert.AreEqual(capacity, entities.GetBuffer<DamageEntry>(row).Capacity);
            Assert.IsFalse(entities.IsComponentEnabled<DamageActive>(row));

            entities.SetComponentEnabled<DamageEnabled>(row, true);
            world.Step(true);
            entities.CompleteAllTrackedJobs();
            Assert.AreEqual(health, entities.GetComponentData<Vitals_HealthData>(row).Value.Value);
        }

        [TestCase(false, false)]
        [TestCase(true, false)]
        [TestCase(true, true)]
        public unsafe void CertifiedSpillMatchesExplicitPulsesNextHistoryAndKeys(bool disableDamage, bool skipConsumers)
        {
            var library = KindPureDispatch.DispatchWorld.SpilledLibrary();
            using var dense = new PureWorld(1, library, true);
            using var plain = new PureWorld(1, library, false);
            var arms = new[] { dense, plain };
            var slots = stackalloc global::Tl.Playback[5];
            for (var step = 0; step < 17; step++)
            {
                foreach (var arm in arms)
                {
                    var entity = arm.Rows[0];
                    var entities = arm.Entities;
                    if (step == 2)
                    {
                        var requests = entities.GetBuffer<TimelineRequest>(entity);
                        requests.Add(TimelineRequest.Start(0, 1, 0, 17));
                        for (uint key = 31; key <= 34; key++) requests.Add(TimelineRequest.Start(0, 3, 0, key));
                    }
                    if (step == 5)
                    {
                        if (disableDamage) entities.SetComponentEnabled<DamageEnabled>(entity, false);
                        else arm.Damage(0, 11);
                    }
                    if (step == 6 && disableDamage) entities.SetComponentEnabled<DamageEnabled>(entity, true);
                    if (step == 14) entities.GetBuffer<TimelineRequest>(entity).Add(TimelineRequest.StopInstance(0, 32));
                    if (step == 15) arm.Request(0, global::Tl.RequestOp.Stop, 3, 0);
                    arm.Step(step < 12, true, !skipConsumers || step != 5);
                }
                Assert.AreEqual("", FirstDifference(dense, plain, step));
                Assert.AreEqual(plain.Hash(), dense.Hash(), "step " + step);
                Assert.AreEqual(0, plain.DenseRows());
                if (step == 4 || step == 5 || step == 11)
                    Assert.AreEqual(1, dense.DenseRowsWiderThan(4));
                if (step == 5 || step == 10 || step == 13 || step == 14 || step == 16)
                {
                    var count = TimelineTicks.Read(dense.Entities, dense.Rows[0], slots, 5);
                    Assert.AreEqual(step == 10 || step == 13 ? 2 : 1, slots[0].Timeline);
                    if (step == 5) Assert.AreEqual(3, slots[0].Tick);
                    if (step == 13) Assert.AreEqual(0, slots[0].Tick);
                    if (step == 14) Assert.AreEqual(7, slots[0].Tick);
                    if (step == 16)
                        for (var i = 1; i < count; i++) Assert.AreEqual(0, slots[i].Timeline);
                }
                if (step == 14)
                {
                    var side = dense.Entities.GetBuffer<PlaybackSideState>(dense.Rows[0], true);
                    var keys = new uint[5];
                    for (var i = 0; i < side.Length; i++) keys[side[i].Slot] = side[i].InstanceKey;
                    CollectionAssert.AreEqual(new uint[] { 17, 31, 0, 33, 34 }, keys);
                }
                if (step >= 4 && step <= 6)
                    Assert.AreEqual(disableDamage || step == 4 ? 1_000_000 : 999_982,
                        dense.Entities.GetComponentData<Vitals_HealthData>(dense.Rows[0]).Value.Value);
            }
        }

        [Test]
        public void ARowSwitchedOffBetweenTickAndKindsStillGetsItsPulse([Values] bool prefab)
        {
            using var dense = new PureWorld(2, PureControls.TickZeroLibrary(), true);
            using var plain = new PureWorld(2, PureControls.TickZeroLibrary(), false);
            foreach (var world in new[] { dense, plain })
            {
                world.Start(0, PureControls.Loop, 0);
                world.Start(1, PureControls.Loop, 0);
            }
            var crossed = 0;
            for (var step = 0; step < 90; step++)
            {
                var row = dense.Rows[0];
                var before = dense.Entities.GetComponentData<Movement_StaminaData>(row).Value.Value;
                foreach (var world in new[] { dense, plain })
                {
                    world.Step(true, true, runKinds: false);
                    world.Entities.CompleteAllTrackedJobs();
                    if (step > 5) Off(world, true);
                    world.MovementHandle.Update(world.World.Unmanaged);
                    world.Entities.CompleteAllTrackedJobs();
                    if (step > 5) Off(world, false);
                }
                for (var i = 0; i < 2; i++)
                    Assert.AreEqual(plain.Entities.GetComponentData<Movement_StaminaData>(plain.Rows[i]).Value.Value, dense.Entities.GetComponentData<Movement_StaminaData>(dense.Rows[i]).Value.Value, "step " + step + " row " + i);
                if (step > 5 && dense.Entities.GetComponentData<Movement_StaminaData>(row).Value.Value != before) crossed++;
            }
            Assert.Greater(crossed, 1);

            void Off(PureWorld world, bool off)
            {
                if (prefab && off) world.Entities.AddComponent<Prefab>(world.Rows[0]);
                else if (prefab) world.Entities.RemoveComponent<Prefab>(world.Rows[0]);
                else if (off) world.Entities.AddComponent<Disabled>(world.Rows[0]);
                else world.Entities.RemoveComponent<Disabled>(world.Rows[0]);
            }
        }

        [Test]
        public unsafe void ALazyRowBroughtFromAnotherClockStaysInsideItsTimeline([Values] bool forward)
        {
            using var world = new PureWorld(1, _first, null, false, PureRows.Lazy, false);
            var entities = world.Entities;
            var row = world.Rows[0];
            world.Start(0, PureControls.Loop, 0);
            for (var i = 0; i < 5; i++) world.Step(true);
            entities.CompleteAllTrackedJobs();
            using var libraries = entities.CreateEntityQuery(typeof(TimelineLibrary));
            var duration = (int)libraries.GetSingleton<TimelineLibrary>().Kinds.Timelines[PureControls.Loop - 1].Duration;
            var slot = default(global::Tl.Playback);
            for (var step = 0; step < 3 * duration; step++)
            {
                if (step % duration == 0)
                {
                    entities.SetComponentData(row, default(TimelineHorizon));
                    entities.SetComponentData(row, new TimelineClock { Value = (ushort)(entities.GetComponentData<TimelineClock>(row).Value + 20000 + step) });
                    entities.GetBuffer<PlaybackDue>(row).Clear();
                }
                world.Step(forward);
                entities.CompleteAllTrackedJobs();
                TimelineTicks.Read(entities, row, &slot, 1);
                Assert.Less(slot.Tick, duration, $"step {step}");
            }
        }

        [Test]
        public unsafe void APackedRowWithATickPastItsEndIsLeftAlone()
        {
            using var world = new PureWorld(1, _first, true);
            world.Start(0, PureControls.Loop, 0);
            for (var i = 0; i < 6; i++) world.Step(true);
            Assert.AreEqual(1, world.DenseRows());
            world.Step(true, true, runKinds: false);
            world.Entities.CompleteAllTrackedJobs();
            var before = world.Entities.GetComponentData<Movement_MotionData>(world.Rows[0]).Value;
            for (var tick = 200; tick < 600; tick++)
            {
                ((global::Tl.Playback*)world.Entities.GetBuffer<Playback>(world.Rows[0]).GetUnsafePtr())->Tick = (ushort)tick;
                world.MovementHandle.Update(world.World.Unmanaged);
                world.Entities.CompleteAllTrackedJobs();
                var after = world.Entities.GetComponentData<Movement_MotionData>(world.Rows[0]).Value;
                Assert.AreEqual((before.X, before.Y), (after.X, after.Y), "tick " + tick);
            }
        }

        [Test]
        public unsafe void OnlyTimelinesThatPlayTakeWorkAfterMostRowsStop()
        {
            const int rows = 1200, few = 5;
            using var dense = PureShapeBench.World(_shapeFirst, rows, 2);
            using var plain = PureShapeBench.World(_shapeFirst, rows, 2, false);
            var both = new SameRequestsToBothWorlds { Dense = dense, Explicit = plain };
            int all = 0, later = 0;
            for (var step = 0; step < 560; step++)
            {
                if (step == 30 || step == 545)
                    for (var row = few; row < rows; row++)
                        both.Request(row, step == 30 ? global::Tl.RequestOp.StopAll : global::Tl.RequestOp.Start, (ushort)(step == 30 ? 0 : 1 + row % 400), 0);
                if (step == 300) both.Request(1, global::Tl.RequestOp.Start, 77, 3);
                dense.Step(step % 97 != 96);
                plain.Step(step % 97 != 96);
                dense.Entities.CompleteAllTrackedJobs();
                if (step is > 5 and < 30) all += TimelineTicks.Dense(dense.Entities).World->Moved;
                if (step is > 305 and < 345) later += TimelineTicks.Dense(dense.Entities).World->Moved;
                if (step % 16 != 0 && step is > 40 and < 540 && step % 256 > 4) continue;
                Assert.AreEqual(plain.Hash(), dense.Hash(), "step " + step);
                if (step is not (29 or 320 or 528 or 559)) continue;
                Assert.AreEqual(step is 29 or 559 ? rows : few, dense.DenseRows());
            }
            Assert.Greater(later, 0);
            Assert.Less(later * 4, all);
        }

        [Test]
        public void PackTablesBuiltByAWorkerChangeNoValueAndStallNoStep()
        {
            KindPackHook.Waits = false;
            try
            {
                for (var steps = 1; steps < 4; steps++)
                {
                    using var gone = PureShapeBench.World(_shapeFirst, 40, 3);
                    for (var i = 0; i < steps; i++) gone.Step(true);
                }
                using var dense = PureShapeBench.World(_shapeFirst, 40, 3);
                using var plain = PureShapeBench.World(_shapeFirst, 40, 3, false);
                var both = new SameRequestsToBothWorlds { Dense = dense, Explicit = plain };
                var step = 0;
                for (var turned = 0; turned < 2; turned++)
                {
                    var until = step + 2000;
                    for (var packed = 0; packed < 40; step++)
                    {
                        Assert.Less(step, until, "the tables never came: " + packed + " of 40 rows are packed");
                        dense.Step(true);
                        plain.Step(true);
                        var differs = FirstDifference(dense, plain, step);
                        if (differs.Length != 0) Assert.Fail(differs);
                        packed = dense.DenseRows();
                        System.Threading.Thread.Sleep(1);
                    }
                    if (turned == 0) both.Request(0, global::Tl.RequestOp.Reverse, 1, 1);
                    dense.Step(true);
                    plain.Step(true);
                }
            }
            finally
            {
                KindPackHook.Waits = true;
            }
        }

        [TestCase(false, false)]
        [TestCase(true, false)]
        [TestCase(true, true)]
        public unsafe void ExactSpillPulsesKeepDispatchOrder(bool splitSchedule, bool disableAtCrossing)
        {
            const ulong skipDamage = 1, skipObservation = 2;
            var library = KindPureDispatch.DispatchWorld.Library();
            using var dense = new KindPureDispatch.DispatchWorld(library, true);
            using var explicitRows = new KindPureDispatch.DispatchWorld(library, false);
            var playback = stackalloc global::Tl.Playback[5];
            foreach (var world in new[] { dense, explicitRows })
            {
                for (var i = 0; i < 4; i++) world.Step(true);
                var requests = world.Entities.GetBuffer<TimelineRequest>(world.Row);
                requests.Add(TimelineRequest.Start(0, 1, 4, 1));
                for (uint key = 2; key <= 5; key++) requests.Add(TimelineRequest.Start(0, 1, 2, key));
                for (var i = 0; i < 5; i++) world.Step(false);
                for (var i = 0; i < 3; i++) world.Step(true);
                Assert.AreEqual(5, TimelineTicks.Read(world.Entities, world.Row, playback, 5));
                Assert.AreEqual(2, playback[0].Tick);
                Assert.AreEqual(world == dense, world.IsDense);

                world.Entities.SetComponentEnabled<KindPureDispatch.DamageEnabled>(world.Row, !disableAtCrossing);
                world.Step(true, !splitSchedule);
                if (splitSchedule)
                {
                    if (disableAtCrossing)
                    {
                        world.Schedule(skipDamage);
                        world.Entities.SetComponentEnabled<KindPureDispatch.DamageEnabled>(world.Row, true);
                        world.Schedule(skipObservation);
                    }
                    else
                    {
                        world.Schedule(skipObservation);
                        world.Schedule(skipDamage);
                    }
                }
                Assert.AreEqual(5, TimelineTicks.Read(world.Entities, world.Row, playback, 5));
                Assert.AreEqual(3, playback[0].Tick);
                Assert.AreEqual(world == dense, world.IsDense);
                Assert.AreEqual(disableAtCrossing && world == dense, world.HasExactPulses);
            }

            var expected = disableAtCrossing ? 100 : 93;
            Assert.AreEqual(expected, explicitRows.Health);
            Assert.AreEqual(expected, explicitRows.ObservedHealth);
            Assert.AreEqual(explicitRows.Health, dense.Health);
            Assert.AreEqual(explicitRows.ObservedHealth, dense.ObservedHealth);
            dense.Step(true);
            explicitRows.Step(true);
            Assert.AreEqual(explicitRows.Health, dense.Health);
            Assert.AreEqual(explicitRows.ObservedHealth, dense.ObservedHealth);
            Assert.IsTrue(dense.IsDense);
            Assert.IsFalse(dense.HasExactPulses);
        }

        [TestCase(false)]
        [TestCase(true)]
        public unsafe void SplitFusedScheduleOnWarmDensePulseAppliesOnce(bool observeFirst)
        {
            const ulong skipDamage = 1, skipObservation = 2;
            var library = KindPureDispatch.DispatchWorld.Library();
            using var single = new KindPureDispatch.DispatchWorld(library, true);
            using var split = new KindPureDispatch.DispatchWorld(library, true);
            using var explicitSplit = new KindPureDispatch.DispatchWorld(library, false);
            var playback = stackalloc global::Tl.Playback[1];
            foreach (var world in new[] { single, split, explicitSplit })
            {
                for (var i = 0; i < 4; i++) world.Step(true);
                world.Entities.GetBuffer<TimelineRequest>(world.Row).Add(TimelineRequest.Start(0, 1, 0, 1));
                for (var i = 0; i < 3; i++) world.Step(true);
                Assert.AreEqual(1, TimelineTicks.Read(world.Entities, world.Row, playback, 1));
                Assert.AreEqual(2, playback[0].Tick);
                Assert.AreEqual(world != explicitSplit, world.IsDense);
                Assert.IsFalse(world.HasExactPulses);
            }

            single.Step(true);
            split.Step(true, false);
            explicitSplit.Step(true, false);
            Assert.AreEqual(1, TimelineTicks.Read(split.Entities, split.Row, playback, 1));
            Assert.AreEqual(3, playback[0].Tick);
            Assert.IsTrue(split.IsDense);
            Assert.IsFalse(split.HasExactPulses);

            foreach (var world in new[] { split, explicitSplit })
            {
                if (observeFirst)
                {
                    world.Schedule(skipDamage);
                    world.Schedule(skipObservation);
                }
                else
                {
                    world.Schedule(skipObservation);
                    world.Schedule(skipDamage);
                }
            }

            Assert.AreEqual(93, single.Health);
            Assert.AreEqual(93, single.ObservedHealth);
            Assert.AreEqual(explicitSplit.Health, split.Health);
            Assert.AreEqual(explicitSplit.ObservedHealth, split.ObservedHealth);
            Assert.AreEqual(93, split.Health);
            Assert.AreEqual(observeFirst ? 100 : 93, split.ObservedHealth);

            single.Step(true);
            split.Step(true);
            explicitSplit.Step(true);
            Assert.AreEqual(93, single.Health);
            Assert.AreEqual(93, single.ObservedHealth);
            Assert.AreEqual(single.Health, split.Health);
            Assert.AreEqual(single.ObservedHealth, split.ObservedHealth);
            Assert.AreEqual(explicitSplit.Health, split.Health);
            Assert.AreEqual(explicitSplit.ObservedHealth, split.ObservedHealth);
        }

        [Test]
        public unsafe void MovedDisabledCrossingRowIntoWarmChunkDoesNotReplayExactPulse([Values] bool splitSchedule)
        {
            const ulong skipDamage = 1, skipObservation = 2;
            var library = KindPureDispatch.DispatchWorld.Library();
            using var dense = new KindPureDispatch.DispatchWorld(library, true);
            using var explicitRows = new KindPureDispatch.DispatchWorld(library, false);
            var playback = stackalloc global::Tl.Playback[5];
            foreach (var world in new[] { dense, explicitRows })
            {
                var warmRow = world.SpawnRow();
                world.Entities.AddSharedComponent(world.Row, new KindPureDispatch.DispatchGroup { Value = 1 });
                world.Entities.AddSharedComponent(warmRow, new KindPureDispatch.DispatchGroup { Value = 2 });
                Assert.IsFalse(world.Entities.GetChunk(world.Row).Equals(world.Entities.GetChunk(warmRow)));

                for (var i = 0; i < 4; i++) world.Step(true);
                var requests = world.Entities.GetBuffer<TimelineRequest>(world.Row);
                requests.Add(TimelineRequest.Start(0, 1, 4, 1));
                for (uint key = 2; key <= 5; key++) requests.Add(TimelineRequest.Start(0, 1, 2, key));
                world.Entities.GetBuffer<TimelineRequest>(warmRow).Add(TimelineRequest.Start(0, 1, 0, 10));
                for (var i = 0; i < 5; i++) world.Step(false);
                for (var i = 0; i < 3; i++) world.Step(true);
                Assert.AreEqual(5, TimelineTicks.Read(world.Entities, world.Row, playback, 5));
                Assert.AreEqual(2, playback[0].Tick);
                Assert.AreEqual(world == dense, world.IsDense);
                Assert.AreEqual(world == dense, world.IsDenseEntity(warmRow));
                Assert.IsFalse(world.HasExactPulsesEntity(warmRow));

                world.Entities.SetComponentEnabled<KindPureDispatch.DamageEnabled>(world.Row, false);
                world.Step(true, false);
                Assert.AreEqual(world == dense, world.IsDense);
                Assert.AreEqual(world == dense, world.HasExactPulses);

                world.Entities.SetSharedComponent(world.Row, new KindPureDispatch.DispatchGroup { Value = 2 });
                Assert.IsTrue(world.Entities.GetChunk(world.Row).Equals(world.Entities.GetChunk(warmRow)));

                world.Entities.SetComponentEnabled<KindPureDispatch.DamageEnabled>(world.Row, true);
                if (splitSchedule)
                {
                    world.Schedule(skipDamage);
                    world.Schedule(skipObservation);
                }
                else
                {
                    world.Schedule(0);
                }
                Assert.AreEqual(5, TimelineTicks.Read(world.Entities, world.Row, playback, 5));
                Assert.AreEqual(3, playback[0].Tick);
                Assert.AreEqual(100, world.Health);
                Assert.AreEqual(100, world.ObservedHealth);
            }

            dense.Step(true);
            explicitRows.Step(true);
            Assert.AreEqual(100, explicitRows.Health);
            Assert.AreEqual(100, explicitRows.ObservedHealth);
            Assert.AreEqual(explicitRows.Health, dense.Health);
            Assert.AreEqual(explicitRows.ObservedHealth, dense.ObservedHealth);
            Assert.IsTrue(dense.IsDense);
            Assert.IsFalse(dense.HasExactPulses);
        }

        [Test]
        public unsafe void SkippedWarmHitDeliversToStandaloneDamageConsumerOnce([Values] bool dense)
        {
            const ulong skipDamage = 1, skipObservation = 2;
            var library = KindPureDispatch.DispatchWorld.Library();

            using (var world = WarmHitAtTick3(library, dense))
            {
                world.Schedule(skipDamage);
                Assert.AreEqual(100, world.Health);
                Assert.AreEqual(100, world.ObservedHealth);
                world.ScheduleDamage();
                Assert.AreEqual(93, world.Health);
                world.Schedule(skipObservation);
                Assert.AreEqual(93, world.Health);
                world.Step(true);
                Assert.AreEqual(93, world.Health);
                Assert.AreEqual(93, world.ObservedHealth);
            }

            using (var world = WarmHitAtTick3(library, dense))
            {
                world.Schedule(skipDamage);
                world.Schedule(skipDamage);
                world.ScheduleDamage();
                Assert.AreEqual(93, world.Health);
                world.Step(true);
                Assert.AreEqual(93, world.Health);
                Assert.AreEqual(93, world.ObservedHealth);
            }

            using (var world = WarmHitAtTick3(library, dense))
            {
                world.Schedule(skipObservation);
                Assert.AreEqual(93, world.Health);
                world.ScheduleDamage();
                Assert.AreEqual(93, world.Health);
                world.Step(true);
                Assert.AreEqual(93, world.Health);
                Assert.AreEqual(93, world.ObservedHealth);
            }
        }

        [Test]
        public void SkippedWarmHitUsesDamageEnablementAtDelivery([Values] bool disableDuringSkip,
            [Values] bool enabledAtDelivery)
        {
            const ulong skipDamage = 1ul;
            using var world = WarmHitAtTick3(KindPureDispatch.DispatchWorld.Library(), true);
            world.Entities.SetComponentEnabled<KindPureDispatch.DamageEnabled>(world.Row, !disableDuringSkip);
            world.Schedule(skipDamage);
            Assert.AreEqual(100, world.Health);

            world.Entities.SetComponentEnabled<KindPureDispatch.DamageEnabled>(world.Row, enabledAtDelivery);
            world.ScheduleDamage();
            var expected = enabledAtDelivery ? 93 : 100;
            Assert.AreEqual(expected, world.Health);
            world.Entities.SetComponentEnabled<KindPureDispatch.DamageEnabled>(world.Row, true);
            world.Step(true);
            Assert.AreEqual(expected, world.Health);
            Assert.AreEqual(expected, world.ObservedHealth);
        }

        [Test]
        public void ExplicitSystemWrappersStillFeedTheirOwnColumns([Values] bool dense)
        {
            using var world = WarmHitAtTick3(KindPureDispatch.DispatchWorld.Library(), dense, wrappers: true);
            world.Schedule(0ul);
            Assert.AreEqual(93, world.Health);
            world.Step(true);
            Assert.AreEqual(93, world.Health);
            Assert.AreEqual(73, world.ObservedHealth);
        }

        static unsafe KindPureDispatch.DispatchWorld WarmHitAtTick3(byte[] library, bool dense, bool wrappers = false, uint key = 1)
        {
            var world = new KindPureDispatch.DispatchWorld(library, dense, wrappers);
            var playback = stackalloc global::Tl.Playback[1];
            for (var i = 0; i < 4; i++) world.Step(true);
            world.Entities.GetBuffer<TimelineRequest>(world.Row).Add(TimelineRequest.Start(0, 1, 0, key));
            for (var i = 0; i < 3; i++) world.Step(true);
            Assert.AreEqual(1, TimelineTicks.Read(world.Entities, world.Row, playback, 1));
            Assert.AreEqual(2, playback[0].Tick);
            Assert.AreEqual(dense, world.IsDense);
            world.Step(true, false);
            Assert.AreEqual(100, world.Health);
            return world;
        }

        [Test]
        public unsafe void LegacySnapshotRestoresWithAllLanesWalkSemantics([Values(4, 5)] int version, [Values] bool walked)
        {
            using var world = WarmHitAtTick3(KindPureDispatch.DispatchWorld.Library(), true);
            var filename = "v" + version + (walked ? "-walked" : "-unwalked") + ".bytes";
            var fixture = global::UnityEditor.AssetDatabase.LoadAssetAtPath<global::UnityEngine.TextAsset>(
                "Packages/com.tl.unity/Tests/KindsPure/Tests/Fixtures/" + filename);
            Assert.IsNotNull(fixture, filename);

            using var libraries = world.Entities.CreateEntityQuery(typeof(TimelineLibrary));
            var runtimeLibrary = libraries.GetSingleton<TimelineLibrary>();
            var fixtureLibrary = runtimeLibrary;
            fixtureLibrary.Generation = 1;
            fixtureLibrary.Kinds.Publication = 1;
            fixtureLibrary.Kinds.ThreadCount = 1;
            var index = runtimeLibrary.Kinds;
            var discovered = KindRegistry.Discover();
            var registry = new KindRegistry();
            for (var kind = 0; kind < discovered.Count; kind++)
                if (discovered[kind].Name.StartsWith("KindPureDispatch.", StringComparison.Ordinal))
                    registry.Add(discovered[kind]);
            var expectedHealth = walked ? 93 : 100;
            var snapshotter = default(TimelineSnapshotter);
            var snapshot = TimelineSnapshot.Create(Allocator.Persistent);
            try
            {
                var bytes = fixture.bytes;
                BindLegacyFixtureEntity(bytes, version, world.Row, index.KindCount);
                fixed (byte* data = bytes) snapshot.Data.AddRange(data, bytes.Length);

                for (var replay = 0; replay < 2; replay++)
                {
                    world.Entities.SetComponentData(world.Row, new KindPureDispatch.Health { Value = 55 });
                    index.Dense->WalkedLanes = walked ? 0ul : index.Dense->Pulses;
                    libraries.SetSingleton(fixtureLibrary);
                    Assert.IsTrue(snapshotter.Restore(world.Entities, in snapshot, registry), filename);
                    libraries.SetSingleton(runtimeLibrary);
                    Assert.AreEqual(expectedHealth, world.Health);
                    Assert.AreEqual(expectedHealth, world.ObservedHealth);
                    Assert.AreNotEqual(0ul, index.Dense->Pulses);
                    Assert.AreEqual(walked ? index.Dense->Pulses : 0ul, index.Dense->WalkedLanes);

                    if (replay == 0) world.Schedule(0);
                    world.Step(true);
                    Assert.AreEqual(93, world.Health);
                    Assert.AreEqual(93, world.ObservedHealth);
                }
            }
            finally
            {
                libraries.SetSingleton(runtimeLibrary);
                snapshot.Dispose();
                snapshotter.Dispose();
            }
        }

        static unsafe void BindLegacyFixtureEntity(byte[] bytes, int version, Entity entity, int kinds)
        {
            const int headerSize = 48;
            const int kindStatePrefixSize = 25;
            const int kindCountersSize = 1 + 3 * sizeof(int);
            Assert.AreEqual(version, BitConverter.ToUInt16(bytes, sizeof(uint)));
            Assert.AreEqual(1, BitConverter.ToInt32(bytes, 16));
            Assert.AreEqual(kinds, BitConverter.ToInt32(bytes, headerSize - sizeof(int)));
            var offset = headerSize + kindStatePrefixSize + kindCountersSize * kinds;
            for (var kind = 0; kind < kinds; kind++, offset += sizeof(int))
                Assert.AreEqual(0, BitConverter.ToInt32(bytes, offset));
            fixed (byte* data = bytes)
                UnsafeUtility.MemCpy(data + offset, &entity, sizeof(Entity));
        }

        [TestCase(6, true)]
        [TestCase(8, true)]
        [TestCase(6, false)]
        [TestCase(8, false)]
        public unsafe void SnapshotRoundTripsAndReplaysPendingPulseLanesBitExactly(int format, bool dense)
        {
            const uint key = 0x73355a61u;
            using var world = WarmHitAtTick3(KindPureDispatch.DispatchWorld.Library(), dense, key: key);
            var queued = dense ? 0 : 1;
            world.Schedule(1ul);
            Assert.AreEqual(100, world.Health);
            var index = world.LibrarySingleton.Kinds;
            var damage = index.KindOf(KindPureDispatch.DamageKind.Id);
            Assert.AreEqual(queued, CountPendingHits(in index, damage));

            var snapshotter = default(TimelineSnapshotter);
            var pending = TimelineSnapshot.Create(Allocator.Persistent);
            var replayed = TimelineSnapshot.Create(Allocator.Persistent);
            try
            {
                Assert.IsTrue(snapshotter.Capture(world.Entities, ref pending));
                var pendingBytes = pending.Data.AsArray().ToArray();
                Assert.AreEqual(8, System.BitConverter.ToUInt16(pendingBytes, sizeof(uint)));
                var sides = world.Entities.GetBuffer<PlaybackSideState>(world.Row, true);
                Assert.AreEqual(1, sides.Length);
                Assert.AreEqual(key, sides[0].InstanceKey);
                if (format == 6) WriteReleasedFormatSix(ref pending, key, sides[0]);
                ReplaySkippedDamage(world, in index, damage);
                Assert.IsTrue(snapshotter.Capture(world.Entities, ref replayed));
                var replayedBytes = replayed.Data.AsArray().ToArray();

                Assert.IsTrue(snapshotter.Restore(world.Entities, in pending));
                Assert.AreEqual(100, world.Health);
                Assert.AreEqual(queued, CountPendingHits(in index, damage));
                Assert.IsTrue(snapshotter.Capture(world.Entities, ref replayed));
                CollectionAssert.AreEqual(pendingBytes, replayed.Data.AsArray().ToArray());

                ReplaySkippedDamage(world, in index, damage);
                Assert.IsTrue(snapshotter.Capture(world.Entities, ref replayed));
                CollectionAssert.AreEqual(replayedBytes, replayed.Data.AsArray().ToArray());
            }
            finally
            {
                pending.Dispose();
                replayed.Dispose();
                snapshotter.Dispose();
            }
        }

        static unsafe void WriteReleasedFormatSix(ref TimelineSnapshot snapshot, uint key, PlaybackSideState raw)
        {
            const int imageSize = 59;
            var source = (byte*)snapshot.Data.GetUnsafeReadOnlyPtr();
            var offset = -1;
            for (var i = 5; i + imageSize <= snapshot.Length; i++)
            {
                if (*(uint*)(source + i) != key || source[i - 5] != 1 || *(int*)(source + i - 4) != 1)
                    continue;
                Assert.AreEqual(-1, offset);
                offset = i;
            }
            Assert.GreaterOrEqual(offset, 0);
            var copy = TimelineSnapshot.Create(Allocator.Persistent, snapshot.Length + sizeof(PlaybackSideState) - imageSize);
            copy.Data.AddRange(source, offset);
            copy.Data.AddRange((byte*)&raw, sizeof(PlaybackSideState));
            var tail = offset + imageSize;
            copy.Data.AddRange(source + tail, snapshot.Length - tail);
            *(ushort*)((byte*)copy.Data.GetUnsafePtr() + sizeof(uint)) = 6;
            snapshot.Dispose();
            snapshot = copy;
        }

        static unsafe int CountPendingHits(in KindIndex index, int kind)
        {
            var count = 0;
            for (var thread = 0; thread < index.ThreadCount; thread++)
                count += index.PulseLanes[kind * index.ThreadCount + thread].Count;
            return count;
        }

        static void ReplaySkippedDamage(KindPureDispatch.DispatchWorld world, in KindIndex index, int damage)
        {
            world.ScheduleDamage();
            Assert.AreEqual(93, world.Health);
            Assert.AreEqual(0, CountPendingHits(in index, damage));
            world.Step(true);
            Assert.AreEqual(93, world.Health);
            Assert.AreEqual(93, world.ObservedHealth);
        }

        [Test]
        public unsafe void DenseSnapshotRestoreRequiresValidSpaceAndReadRejectsMissingSpace()
        {
            var library = KindPureDispatch.DispatchWorld.Library();
            using var world = WarmHitAtTick3(library, true);
            world.Schedule(0);
            Assert.AreEqual(93, world.Health);

            var snapshotter = default(TimelineSnapshotter);
            var snapshot = TimelineSnapshot.Create(Allocator.Persistent, 4096);
            try
            {
                Assert.IsTrue(snapshotter.Capture(world.Entities, ref snapshot));
                using var denseQuery = new EntityQueryBuilder(Allocator.Temp).WithAllRW<TimelineDense>().WithOptions(EntityQueryOptions.IncludeSystems).Build(world.Entities);
                var savedDense = denseQuery.GetSingleton<TimelineDense>();
                Assert.IsTrue(savedDense.Space != null);
                try
                {
                    var missingSpace = savedDense;
                    missingSpace.Space = null;
                    denseQuery.SetSingleton(missingSpace);

                    var slot = stackalloc global::Tl.Playback[1];
                    Assert.Throws<InvalidOperationException>(() => TimelineTicks.Read(world.Entities, world.Row, slot, 1));

                    world.Entities.SetComponentData(world.Row, new KindPureDispatch.Health { Value = 42 });
                    Assert.IsFalse(snapshotter.Restore(world.Entities, in snapshot));
                    Assert.AreEqual(42, world.Health);
                }
                finally
                {
                    denseQuery.SetSingleton(savedDense);
                }

                Assert.IsTrue(snapshotter.Restore(world.Entities, in snapshot));
                Assert.AreEqual(93, world.Health);
            }
            finally
            {
                snapshot.Dispose();
                snapshotter.Dispose();
            }
        }

        [Test]
        public unsafe void DisabledDenseHeldEntriesKeepHeldBufferKindsWithoutChurn()
        {
            using var world = new PureWorld(1, _first, true);
            var entities = world.Entities;
            var row = world.Rows[0];
            world.Start(0, PureControls.Loop, 5);
            world.Step(true);
            world.Step(true);
            Assert.AreEqual(1, world.DenseRows());
            var before = entities.GetComponentData<Movement_StaminaData>(row).Value.Value;

            using var libraries = entities.CreateEntityQuery(typeof(TimelineLibrary));
            var index = libraries.GetSingleton<TimelineLibrary>().Kinds;
            var statKind = index.KindOf(StatChangeKind.Id);
            Assert.GreaterOrEqual(statKind, 0);

            AppendStatPulse(world, 17);
            entities.SetComponentEnabled<StatChangeEnabled>(row, false);

            world.Step(true);
            world.Step(true);
            entities.CompleteAllTrackedJobs();
            Assert.AreEqual(1, world.DenseRows());
            Assert.AreEqual(1, index.HeldBufferKinds[statKind]);
            Assert.AreEqual(0ul, *index.TickFastPulses & (1ul << statKind));
            Assert.AreEqual(before, entities.GetComponentData<Movement_StaminaData>(row).Value.Value);

            world.Step(true);
            entities.CompleteAllTrackedJobs();
            Assert.AreEqual(1, world.DenseRows());
            Assert.AreEqual(1, index.HeldBufferKinds[statKind]);
            Assert.AreEqual(0ul, *index.TickFastPulses & (1ul << statKind));

            entities.SetComponentEnabled<StatChangeEnabled>(row, true);
            world.Step(true);
            entities.CompleteAllTrackedJobs();
            Assert.AreEqual(before + 17, entities.GetComponentData<Movement_StaminaData>(row).Value.Value);
            Assert.AreEqual(0, index.HeldBufferKinds[statKind]);

            world.Step(true);
            entities.CompleteAllTrackedJobs();
            Assert.AreNotEqual(0ul, *index.TickFastPulses & (1ul << statKind));
        }

        [Test]
        public unsafe void DisabledDensePulsesDoNotSpillWhenFastDispatchIsOff()
        {
            using var world = new PureWorld(1, PureControls.TickZeroLibrary(), true);
            var entities = world.Entities;
            var row = world.Rows[0];
            world.Start(0, PureControls.Loop, 0);
            for (var i = 0; i < 5; i++) world.Step(true);
            for (var i = 0; i < 4; i++) world.Step(false);
            Assert.AreEqual(1, world.DenseRows());
            var slot = default(global::Tl.Playback);
            Assert.AreEqual(1, TimelineTicks.Read(entities, row, &slot, 1));
            Assert.AreEqual(1, slot.Tick);
            var stamina = entities.GetComponentData<Movement_StaminaData>(row).Value.Value;
            world.Step(false, true, runKinds: false);
            Assert.AreEqual(1, world.DenseRows());
            Assert.AreEqual(1, TimelineTicks.Read(entities, row, &slot, 1));
            Assert.AreEqual(0, slot.Tick);
            using var libraries = entities.CreateEntityQuery(typeof(TimelineLibrary));
            var index = libraries.GetSingleton<TimelineLibrary>().Kinds;
            var statChange = index.KindOf(StatChangeKind.Id);
            Assert.AreNotEqual(0ul, *index.TickFastPulses & (1ul << statChange));
            entities.SetComponentEnabled<StatChangeEnabled>(row, false);
            *index.TickFastPulses &= ~(1ul << statChange);

            world.MovementHandle.Update(world.World.Unmanaged);
            entities.CompleteAllTrackedJobs();

            Assert.AreEqual(0, entities.GetBuffer<StatChangeEntry>(row, true).Length);
            Assert.IsFalse(entities.IsComponentEnabled<StatChangeActive>(row));
            Assert.AreEqual(stamina, entities.GetComponentData<Movement_StaminaData>(row).Value.Value);
        }

        [Test]
        public void DenseRowsMatchExplicitRowsEveryStepThroughEveryControl([Values] PureControl control, [Values] PureRows rows)
        {
            using var dense = new PureWorld(PureControls.Rows, _first, _second, false, rows, true);
            using var plain = new PureWorld(PureControls.Rows, _first, _second, false, rows, false);
            var both = new SameRequestsToBothWorlds { Dense = dense, Explicit = plain };
            var rng = PureControls.Seed;
            var second = false;
            var digest = global::Tl.TlStateHash.Begin();
            var denseRowSteps = 0;
            var denseWhileRated = 0;
            var steps = PureControls.StepsOf(control);
            for (var step = 0; step < steps; step++)
            {
                PureControls.Requests(control, step, ref rng, both);
                if (PureControls.SecondLibrary(control, step) != second)
                {
                    second = !second;
                    dense.HotSwapLibrary(second);
                    plain.HotSwapLibrary(second);
                }
                var forward = PureControls.Forward(control, step);
                dense.Step(forward);
                plain.Step(forward);
                var differs = FirstDifference(dense, plain, step);
                if (differs.Length != 0)
                    Assert.Fail(control + " with " + rows + " rows: the dense world left the explicit one at " + differs);
                digest.Lane(dense.Hash());
                var denseRows = dense.DenseRows();
                denseRowSteps += denseRows;
                if (control == PureControl.Rates && step >= 3) denseWhileRated += denseRows;
            }
            Assert.AreEqual(0, plain.DenseRows(), "the unfused world must never run dense");
            UnityEngine.Debug.Log("TlDenseOracle: " + control + " " + rows + " denseRowSteps=" + denseRowSteps + " of " + PureControls.Rows * steps);
            Assert.AreEqual(PrecombineControlTests.DotNetDigest(control).ToString("X16"), digest.Value.ToString("X16"), control + ": the dense world's per-step state hashes differ from the .NET host's");
            if (rows == PureRows.Lazy) Assert.AreEqual(0, denseRowSteps, "lazy rows (TimelineClock) are opt-in and stay off the dense path");
            else
            {
                var dotNet = DotNetDenseRowSteps(control);
                var least = control == PureControl.Mixed ? MixedDenseRowStepFloor : control == PureControl.Rates ? dotNet / 2 : Math.Max(PureControls.Rows * steps / 10, dotNet / 2);
                Assert.GreaterOrEqual(denseRowSteps, least, control + " with " + rows + " rows: only " + denseRowSteps + " of " + PureControls.Rows * steps + " row-steps ran dense; the .NET host runs " + dotNet + " of them dense");
                if (control == PureControl.Rates) Assert.AreEqual(0, denseWhileRated, "Rates: a row ran dense while one of its playbacks was rated");
            }
        }

        static int DotNetDenseRowSteps(PureControl control)
        {
            switch (control)
            {
                case PureControl.PauseResume: return 2940;
                case PureControl.Reverse: return 3738;
                case PureControl.WorldRewind: return 1907;
                case PureControl.Rates: return 48;
                case PureControl.Seek: return 2070;
                case PureControl.Handover: return 3760;
                case PureControl.Loop: return 3656;
                case PureControl.Stop: return 3006;
                case PureControl.Republish: return 2588;
                default: return PureControls.MixedDenseRowSteps;
            }
        }

        static uint Next(ref uint state)
        {
            state ^= state << 13;
            state ^= state >> 17;
            state ^= state << 5;
            return state;
        }

        static void RandomControl(IPureRequests both, int row, uint roll, int timelines)
        {
            var timeline = (ushort)(1 + (roll >> 8) % (uint)timelines);
            var at = (ushort)((roll >> 16) % 40);
            switch (roll & 31)
            {
                case 6: case 7: case 8: both.Request(row, global::Tl.RequestOp.Pause, timeline, 0); return;
                case 9: case 10: case 11: both.Request(row, global::Tl.RequestOp.Resume, timeline, 0); return;
                case 12: case 13: case 14: both.Request(row, global::Tl.RequestOp.Reverse, timeline, (ushort)(at & 1)); return;
                case 15: case 16: both.Request(row, global::Tl.RequestOp.Speed, timeline, 32); return;
                case 17: both.Request(row, global::Tl.RequestOp.Speed, timeline, 8); return;
                case 18: case 19: both.Request(row, global::Tl.RequestOp.Speed, timeline, 16); return;
                case 20: case 21: case 22: both.Request(row, global::Tl.RequestOp.Seek, timeline, at); return;
                case 23: case 24: case 25: both.Request(row, global::Tl.RequestOp.Stop, timeline, 0); return;
                case 26: both.Request(row, global::Tl.RequestOp.StopAll, 0, 0); return;
                case 27: both.Request(row, global::Tl.RequestOp.Reset, 0, 0); return;
                default: both.Request(row, global::Tl.RequestOp.Start, timeline, at); return;
            }
        }

        [Test]
        public void DenseRowsMatchExplicitRowsUnderARandomScriptWithRewindsReloadAndSkippedVitals([Values] PureRows rows, [Values(4, 7, 24)] int slots, [Values(1, 8)] int gap)
        {
            const int Rows = 48;
            const int Steps = 600;
            const int Calm = 9;
            const uint SeeksStopsAndStarts = 20;
            var wideRows = slots > 16;
            var timelines = wideRows ? 40 : 5;
            var libraries = !wideRows ? (_first, _second) : gap == 1 ? (_shapeFirst, _shapeSecond) : (_onceFirst, _onceSecond);
            using var dense = new PureWorld(Rows, libraries.Item1, libraries.Item2, false, rows, true);
            using var plain = new PureWorld(Rows, libraries.Item1, libraries.Item2, false, rows, false);
            var both = new SameRequestsToBothWorlds { Dense = dense, Explicit = plain };
            var rng = 0xC0FFEE12u;
            for (var r = 0; r < Rows; r++)
                for (var k = 1 + (int)(Next(ref rng) % (uint)slots); k > 0; k--)
                    both.Request(r, global::Tl.RequestOp.Start, (ushort)(1 + Next(ref rng) % (uint)timelines), (ushort)(Next(ref rng) % 40));
            var forward = true;
            var second = false;
            int rewinds = 0, controls = 0, skipped = 0, denseRowSteps = 0, spilled = 0, wide = 0;
            for (var step = 0; step < Steps; step++)
            {
                if (step % 97 == 41 || Next(ref rng) % 211 == 0)
                {
                    forward = !forward;
                    rewinds++;
                }
                if (step == Steps / 2 || step == Steps * 3 / 4)
                {
                    second = !second;
                    dense.HotSwapLibrary(second);
                    plain.HotSwapLibrary(second);
                }
                for (var r = 0; step % gap == 0 && r < Rows; r++)
                {
                    if (Next(ref rng) % (gap == 1 ? Calm : 2) != 0) continue;
                    RandomControl(both, r, gap == 1 ? Next(ref rng) : Next(ref rng) | SeeksStopsAndStarts, timelines);
                    controls++;
                }
                var vitals = step % 23 is < 5 or > 10;
                if (!vitals) skipped++;
                dense.Step(forward, vitals);
                plain.Step(forward, vitals);
                var differs = FirstDifference(dense, plain, step);
                if (differs.Length != 0)
                    Assert.Fail(rows + " rows, " + slots + " slots: the dense world left the explicit one at " + differs);
                denseRowSteps += dense.DenseRows();
                spilled += dense.SpilledRows();
                wide += dense.DenseRowsWiderThan(16);
            }
            UnityEngine.Debug.Log("TlDenseOracle: random " + rows + " slots=" + slots + " denseRowSteps=" + denseRowSteps + " of " + Rows * Steps + " rewinds=" + rewinds + " controls=" + controls + " skippedVitals=" + skipped + " spilledRowSteps=" + spilled + " denseRowStepsOver16Slots=" + wide);
            Assert.AreEqual(0, plain.DenseRows(), "the unfused world must never run dense");
            if (rows == PureRows.Lazy) Assert.AreEqual(0, denseRowSteps, "lazy rows (TimelineClock) are opt-in and stay off the dense path");
            else Assert.Greater(denseRowSteps * 10, Rows * Steps, "only " + denseRowSteps + " of " + Rows * Steps + " row-steps ran dense (the .NET random oracle requires 10%)");
            Assert.Greater(rewinds, 4, "the script rewound the world too rarely");
            Assert.Greater(controls, Rows * 4, "the script sent too few controls");
            Assert.Greater(skipped, 0, "the script never skipped the Vitals system");
            if (slots > 4) Assert.Greater(spilled, 0, "no row spilled past the four inline playback slots");
            if (slots > 16 && rows != PureRows.Lazy) Assert.Greater(wide, 0, "no dense row held more than 16 slots, so the wide due scan never ran");
        }

        [Test]
        public void PackedRowsMatchExplicitRowsWhileEntitiesMoveCopyAndToggle([Values(3, 7, 24)] int slots, [Values] bool betweenTickAndKinds)
        {
            const int Rows = 300;
            const int Steps = 260;
            var wideRows = slots > 16;
            var timelines = wideRows ? 40 : 5;
            var library = wideRows ? _shapeFirst : _first;
            using var dense = new PureWorld(Rows, library, null, false, PureRows.Eager, true);
            using var plain = new PureWorld(Rows, library, null, false, PureRows.Eager, false);
            var worlds = new[] { dense, plain };
            var both = new SameRequestsToBothWorlds { Dense = dense, Explicit = plain };
            var rng = 0x5EED0011u + (uint)slots;
            for (var r = 0; r < Rows; r++)
                for (var k = 1 + (int)(Next(ref rng) % (uint)slots); k > 0; k--)
                    both.Request(r, global::Tl.RequestOp.Start, (ushort)(1 + Next(ref rng) % (uint)timelines), (ushort)(Next(ref rng) % 40));
            var forward = true;
            var packed = 0;
            for (var step = 0; step < Steps; step++)
            {
                if (step % 71 == 40) forward = !forward;
                var busy = step % 50 < 25;
                if (busy)
                    for (var r = 0; r < Rows; r++)
                        if (Next(ref rng) % 40 == 0) RandomControl(both, r, Next(ref rng), timelines);
                if (betweenTickAndKinds)
                    foreach (var world in worlds) world.Step(forward, true, runKinds: false);
                for (var n = busy ? 6 : step % 50 == 30 ? 1 : 0; n > 0; n--)
                {
                    var row = (int)(Next(ref rng) % Rows);
                    var from = (int)(Next(ref rng) % Rows);
                    var roll = Next(ref rng) % 12;
                    foreach (var world in worlds)
                    {
                        var entities = world.Entities;
                        var entity = world.Rows[row];
                        if (roll >= 8)
                        {
                            if (roll < 11) entities.SetComponentEnabled<TimelinePlaying>(entity, !entities.IsComponentEnabled<TimelinePlaying>(entity));
                            else if (row % 6 == 0 && !entities.HasComponent<TimelineClock>(entity))
                            {
                                entities.AddComponent<TimelineHorizon>(entity);
                                entities.AddComponent<TimelineClock>(entity);
                                entities.AddBuffer<PlaybackDue>(entity);
                            }
                            continue;
                        }
                        if (roll < 4)
                        {
                            if (entities.HasComponent<MovedRow>(entity)) entities.RemoveComponent<MovedRow>(entity);
                            else entities.AddComponent<MovedRow>(entity);
                        }
                        else if (roll < 6) entities.SetComponentEnabled<DamageEnabled>(entity, !entities.IsComponentEnabled<DamageEnabled>(entity));
                        else if (row != from && !betweenTickAndKinds)
                        {
                            entities.DestroyEntity(entity);
                            world.Rows[row] = entities.Instantiate(world.Rows[from]);
                        }
                    }
                }
                foreach (var world in worlds)
                    if (betweenTickAndKinds) world.MovementHandle.Update(world.World.Unmanaged);
                    else world.Step(forward, true);
                Assert.AreEqual("", FirstDifference(dense, plain, step));
                packed += dense.DenseRows();
            }
            UnityEngine.Debug.Log("TlDenseOracle: moving rows slots=" + slots + " packedRowSteps=" + packed + " of " + Rows * Steps);
            Assert.AreEqual(0, plain.DenseRows());
            Assert.Greater(packed * 10, Rows * Steps * 3);
        }

        void BothFrom(ushort at, int steps, Action<PureWorld> change, int after)
        {
            using var dense = new PureWorld(1, _first, true);
            using var plain = new PureWorld(1, _first, false);
            foreach (var world in new[] { dense, plain })
            {
                world.Start(0, PureControls.Loop, at);
                for (var step = 0; step < 3; step++) world.Step(true);
                Assert.AreEqual(world == dense ? 1 : 0, world.DenseRows());
                change(world);
            }
            Assert.AreEqual("", FirstDifference(dense, plain, 0));
            for (var step = 1; step <= steps; step++)
            {
                foreach (var world in new[] { dense, plain })
                {
                    if (step == after) world.Entities.SetComponentEnabled<TimelinePlaying>(world.Rows[0], true);
                    world.Step(true);
                }
                Assert.AreEqual("", FirstDifference(dense, plain, step));
            }
        }

        [Test]
        public void ARowThatStopsPlayingBetweenTickAndKindsStillGetsItsPulse()
        {
            var stamina = 0;
            BothFrom(9, 30, world =>
            {
                world.Entities.SetComponentEnabled<LocomotionEnabled>(world.Rows[0], false);
                world.Entities.SetComponentEnabled<LiftEnabled>(world.Rows[0], false);
                world.Step(true, true, runKinds: false);
                world.Entities.SetComponentEnabled<TimelinePlaying>(world.Rows[0], false);
                world.MovementHandle.Update(world.World.Unmanaged);
                stamina += world.Entities.GetComponentData<Movement_StaminaData>(world.Rows[0]).Value.Value;
            }, 4);
            Assert.AreEqual(6, stamina);
        }

        [Test]
        public void ARowThatStopsPlayingAndMovesToAnotherChunkKeepsItsTick()
            => BothFrom(5, 30, world =>
            {
                world.Entities.SetComponentEnabled<TimelinePlaying>(world.Rows[0], false);
                world.Entities.AddComponent<MovedRow>(world.Rows[0]);
                world.Step(true);
            }, 4);

        [Test]
        public void ARowThatStopsPlayingWhileTheTablesAreRebuiltKeepsItsTick()
        {
            using var dense = new PureWorld(2, _first, true);
            using var plain = new PureWorld(2, _first, false);
            var both = new SameRequestsToBothWorlds { Dense = dense, Explicit = plain };
            var worlds = new[] { dense, plain };
            foreach (var world in worlds) world.Entities.AddComponent<MovedRow>(world.Rows[1]);
            for (var row = 0; row < 2; row++) both.Request(row, global::Tl.RequestOp.Start, PureControls.Loop, 5);
            for (var step = 0; step < 40; step++)
            {
                if (step == 4) both.Request(1, global::Tl.RequestOp.Reverse, PureControls.Loop, 1);
                foreach (var world in worlds)
                {
                    if (step is 5 or 20) world.Entities.SetComponentEnabled<TimelinePlaying>(world.Rows[0], step == 20);
                    world.Step(true);
                }
                Assert.AreEqual("", FirstDifference(dense, plain, step));
            }
            Assert.AreEqual(2, dense.DenseRows());
        }

        [Test]
        public void ARowThatMovesAndThenStopsPlayingKeepsItsTick([Values(0, 1, 2)] int gap)
            => BothFrom(5, 30, world =>
            {
                world.Entities.AddComponent<MovedRow>(world.Rows[0]);
                for (var step = 0; step < gap; step++) world.Step(true);
                world.Entities.SetComponentEnabled<TimelinePlaying>(world.Rows[0], false);
                world.Step(true);
            }, 4);

        [Test]
        public void AnIdleLazyRowKeepsItsPlayingBitWhenAPackedRowJoins()
        {
            using var dense = new PureWorld(2, _first, true);
            using var plain = new PureWorld(2, _first, false);
            var worlds = new[] { dense, plain };
            foreach (var world in worlds)
            {
                Clocked(world, 0);
                world.Start(1, PureControls.Loop, 5);
            }
            for (var step = 0; step < 30; step++)
            {
                foreach (var world in worlds)
                {
                    if (step is 4 or 6) world.Entities.SetComponentEnabled<TimelinePlaying>(world.Rows[0], true);
                    if (step == 6) Clocked(world, 1);
                    world.Step(true);
                }
                Assert.AreEqual("", FirstDifference(dense, plain, step));
            }
        }

        static void Clocked(PureWorld world, int row)
        {
            world.Entities.AddComponent<TimelineHorizon>(world.Rows[row]);
            world.Entities.AddComponent<TimelineClock>(world.Rows[row]);
            world.Entities.AddBuffer<PlaybackDue>(world.Rows[row]);
        }

        [Test]
        public void ARowThatGainsItsOwnClockKeepsItsTick()
            => BothFrom(5, 60, world =>
            {
                Clocked(world, 0);
                world.Step(true);
            }, 0);

        [Test]
        public void PackedRowsThatGainAClockGoOnAtTheirTick([Values] bool lazyFirst)
        {
            using var dense = new PureWorld(3, _first, null, false, lazyFirst ? PureRows.Lazy : PureRows.Eager, true);
            using var plain = new PureWorld(3, _first, null, false, lazyFirst ? PureRows.Lazy : PureRows.Eager, false);
            var worlds = new[] { dense, plain };
            foreach (var world in worlds)
                for (var row = 0; row < 3; row++)
                {
                    if (lazyFirst) world.Entities.RemoveComponent<TimelineHorizon>(world.Rows[row]);
                    world.Start(row, PureControls.Loop, (ushort)(5 * row));
                }
            for (var step = 0; step < 40; step++)
            {
                if (step == 9)
                {
                    Assert.AreEqual(3, dense.DenseRows());
                    foreach (var world in worlds)
                        foreach (var row in world.Rows)
                        {
                            world.Entities.AddComponent<TimelineHorizon>(row);
                            if (lazyFirst) continue;
                            world.Entities.AddComponent<TimelineClock>(row);
                            world.Entities.AddBuffer<PlaybackDue>(row);
                        }
                }
                foreach (var world in worlds) world.Step(true);
                Assert.AreEqual("", FirstDifference(dense, plain, step));
            }
            Assert.AreEqual(0, dense.DenseRows());
        }

        [Test]
        public void RowsPausedBetweenTheTickAndTheKindsMatchExplicitRows([Values(1, 3)] int rows)
        {
            using var dense = new PureWorld(rows, _first, true);
            using var plain = new PureWorld(rows, _first, false);
            var worlds = new[] { dense, plain };
            foreach (var world in worlds)
                for (var row = 0; row < rows; row++) world.Start(row, row == 1 ? PureControls.Walk : PureControls.Loop, (ushort)(7 * row));
            for (var step = 0; step < 90; step++)
            {
                var paused = step < 5 ? rows : step % (rows + 1);
                foreach (var world in worlds)
                {
                    world.Step(true, true, runKinds: false);
                    if (paused < rows) world.Entities.SetComponentEnabled<TimelinePlaying>(world.Rows[paused], false);
                    world.MovementHandle.Update(world.World.Unmanaged);
                }
                Assert.AreEqual("", FirstDifference(dense, plain, step));
                if (step == 4) Assert.AreEqual(rows, dense.DenseRows());
                foreach (var world in worlds)
                    if (paused < rows) world.Entities.SetComponentEnabled<TimelinePlaying>(world.Rows[paused], true);
            }
        }

        [Test]
        public void PackedRowsThatMoveAndPauseStayAtTheirTick([Values(0, 1)] int pauseAfter)
        {
            using var dense = new PureWorld(1, _first, true);
            using var plain = new PureWorld(1, _first, false);
            var worlds = new[] { dense, plain };
            foreach (var world in worlds) world.Start(0, PureControls.Loop, 1);
            for (var step = 0; step < 60; step++)
            {
                if (step == 9) Assert.AreEqual(1, dense.DenseRows());
                foreach (var world in worlds)
                {
                    if (step == 9) world.Entities.AddComponent<MovedRow>(world.Rows[0]);
                    if (step == 9 + pauseAfter) world.Entities.SetComponentEnabled<TimelinePlaying>(world.Rows[0], false);
                    if (step == 20) world.Entities.SetComponentEnabled<TimelinePlaying>(world.Rows[0], true);
                    world.Step(true);
                }
                Assert.AreEqual("", FirstDifference(dense, plain, step));
            }
        }

        [Test]
        public void GlideRowsForgetTheirHorizonWhileTheyAreDisabled([Values] bool rewind)
        {
            using var glide = new PureWorld(20, _first, _second, false, PureRows.Glide, false);
            using var eager = new PureWorld(20, _first, _second, false, PureRows.Eager, false);
            var worlds = new[] { glide, eager };
            foreach (var world in worlds)
                for (var row = 0; row < 20; row++) world.Start(row, PureControls.Loop, (ushort)row);
            for (var step = 0; step < 60; step++)
            {
                foreach (var world in worlds)
                {
                    if (step == 9)
                        foreach (var row in world.Rows) world.Entities.AddComponent<Disabled>(row);
                    if (step == 10 && !rewind) world.HotSwapLibrary(true);
                    if (step == 14)
                        foreach (var row in world.Rows) world.Entities.RemoveComponent<Disabled>(row);
                    world.Step(!rewind || step < 10);
                }
                Assert.AreEqual("", FirstDifference(glide, eager, step));
            }
        }

        [Test]
        public void ARowPausedByTheGameDropsItsCrossingsOnTheNextTick([Values(10, 11)] int pauseAt, [Values] bool withCalmRow)
        {
            var rows = withCalmRow ? 2 : 1;
            using var dense = new PureWorld(rows, _first, true);
            using var plain = new PureWorld(rows, _first, false);
            var both = new SameRequestsToBothWorlds { Dense = dense, Explicit = plain };
            both.Request(0, global::Tl.RequestOp.Start, PureControls.Loop, 0);
            both.Request(0, global::Tl.RequestOp.Speed, PureControls.Loop, 8);
            if (withCalmRow) both.Request(1, global::Tl.RequestOp.Start, PureControls.Loop, 5);
            for (var step = 0; step < 40; step++)
            {
                if (step == pauseAt + 6)
                {
                    both.Request(0, global::Tl.RequestOp.StopAll, 0, 0);
                    both.Request(0, global::Tl.RequestOp.Start, PureControls.Walk, 6);
                }
                foreach (var world in new[] { dense, plain })
                {
                    if (step == pauseAt) world.Entities.SetComponentEnabled<TimelinePlaying>(world.Rows[0], false);
                    world.Step(true);
                    world.Entities.CompleteAllTrackedJobs();
                    if (step >= pauseAt) Assert.AreEqual(0, world.Entities.GetComponentData<TimelinePlaying>(world.Rows[0]).Copies, "step " + step);
                }
                Assert.AreEqual("", FirstDifference(dense, plain, step));
            }
        }

        [Test]
        public unsafe void BusyPulseListsKeepTheirRoom()
        {
            const int Rows = 1500;
            var workers = Unity.Jobs.LowLevel.Unsafe.JobsUtility.JobWorkerCount;
            Unity.Jobs.LowLevel.Unsafe.JobsUtility.JobWorkerCount = 0;
            try
            {
                using var world = new PureWorld(Rows, _first, false);
                for (var row = 0; row < Rows; row++) world.Start(row, PureControls.Loop, 1);
                using var libraries = world.Entities.CreateEntityQuery(typeof(TimelineLibrary));
                var index = libraries.GetSingleton<TimelineLibrary>().Kinds;
                var room = 0;
                for (var step = 0; step < 200; step++)
                {
                    world.Step(true);
                    world.Entities.CompleteAllTrackedJobs();
                    var now = 0;
                    for (var lane = 0; lane < index.KindCount * index.ThreadCount; lane++) now = Math.Max(now, index.PulseLanes[lane].Capacity);
                    if (step > 60) Assert.AreEqual(room, now, "step " + step);
                    room = now;
                }
                if (room <= 1024) Assert.Ignore("the pulses were spread over several lists");
            }
            finally
            {
                Unity.Jobs.LowLevel.Unsafe.JobsUtility.JobWorkerCount = workers;
            }
        }

        [Test]
        public void TurningTheWorldBetweenTheTickAndTheKindsMatchesExplicitRows()
        {
            const int Rows = 30;
            using var dense = new PureWorld(Rows, _first, true);
            using var plain = new PureWorld(Rows, _first, false);
            var worlds = new[] { dense, plain };
            foreach (var world in worlds)
                for (var row = 0; row < Rows; row++) world.Start(row, row % 2 == 0 ? PureControls.Loop : PureControls.Walk, (ushort)row);
            for (var step = 0; step < 70; step++)
            {
                var forward = step < 40;
                foreach (var world in worlds)
                {
                    using var steps = world.Entities.CreateEntityQuery(typeof(TimelineStep));
                    world.Step(forward, true, runKinds: false);
                    if (step % 3 == 2) steps.SetSingleton(new TimelineStep { Forward = !forward });
                    world.MovementHandle.Update(world.World.Unmanaged);
                    steps.SetSingleton(new TimelineStep { Forward = forward });
                }
                Assert.AreEqual("", FirstDifference(dense, plain, step));
            }
            Assert.Greater(dense.DenseRows(), 0);
        }

        [Test]
        public unsafe void ARestoreLeavesRowsBornAfterTheCaptureAtTheirTick()
        {
            using var world = new PureWorld(1, _first, true);
            world.Start(0, PureControls.Loop, 2);
            for (var step = 0; step < 4; step++) world.Step(true);
            var snapshotter = new TimelineSnapshotter();
            var snapshot = TimelineSnapshot.Create(Allocator.Persistent, 4096);
            try
            {
                world.Entities.CompleteAllTrackedJobs();
                Assert.IsTrue(snapshotter.Capture(world.Entities, ref snapshot));
                for (var step = 0; step < 5; step++) world.Step(true);
                var born = world.Entities.Instantiate(world.Rows[0]);
                world.Step(true);
                Assert.AreEqual(1, world.DenseRows());
                var before = default(global::Tl.Playback);
                var after = default(global::Tl.Playback);
                world.Entities.CompleteAllTrackedJobs();
                Assert.AreEqual(1, TimelineTicks.Read(world.Entities, born, &before, 1));
                Assert.IsTrue(snapshotter.Restore(world.Entities, in snapshot));
                Assert.AreEqual(1, TimelineTicks.Read(world.Entities, born, &after, 1));
                Assert.AreEqual(before.Tick, after.Tick);
                world.Step(true);
                world.Entities.CompleteAllTrackedJobs();
                Assert.AreEqual(1, TimelineTicks.Read(world.Entities, born, &after, 1));
                Assert.AreEqual(before.Tick + 1, after.Tick);
            }
            finally
            {
                snapshotter.Dispose();
                snapshot.Dispose();
            }
        }

        [Test]
        public void ARestoreBeforeTheSequenceWrapsReadsNoOldFrame()
        {
            using var dense = PureShapeBench.World(PureShapeBench.Library(PureShapeBench.LiveTracks), 40, 4);
            using var plain = PureShapeBench.World(PureShapeBench.Library(PureShapeBench.LiveTracks), 40, 4, false);
            var worlds = new[] { dense, plain };
            var makers = new[] { new TimelineSnapshotter(), new TimelineSnapshotter() };
            var shots = new[] { TimelineSnapshot.Create(Allocator.Persistent, 4096), TimelineSnapshot.Create(Allocator.Persistent, 4096) };
            try
            {
                foreach (var world in worlds)
                {
                    using var query = world.Entities.CreateEntityQuery(new EntityQueryDesc { All = new[] { ComponentType.ReadWrite<TimelineDense>() }, Options = EntityQueryOptions.IncludeSystems });
                    var state = query.GetSingleton<TimelineDense>();
                    state.Sequence = uint.MaxValue - 6;
                    query.SetSingleton(state);
                }
                for (var step = 0; step < 6; step++) foreach (var world in worlds) world.Step(true);
                Assert.AreEqual(40, dense.DenseRows());
                for (var i = 0; i < 2; i++)
                {
                    worlds[i].Entities.CompleteAllTrackedJobs();
                    Assert.IsTrue(makers[i].Capture(worlds[i].Entities, ref shots[i]));
                    for (var step = 0; step < 4; step++) worlds[i].Step(true);
                    worlds[i].Entities.CompleteAllTrackedJobs();
                    Assert.IsTrue(makers[i].Restore(worlds[i].Entities, in shots[i]));
                }
                for (var step = 0; step < 4; step++)
                {
                    foreach (var world in worlds) world.Step(true);
                    Assert.AreEqual(plain.Hash(), dense.Hash(), "step " + step);
                }
            }
            finally
            {
                for (var i = 0; i < 2; i++)
                {
                    makers[i].Dispose();
                    shots[i].Dispose();
                }
            }
        }

        [Test]
        public void RowsThatStayPackedWhenTheWorldTurnsMatchExplicitRows([Values] PureRows rows, [Values(1, 4, 24)] int slots, [Values(0, 1, 2, 3)] int between, [Values(1u, 2u)] uint seed)
        {
            const int Rows = 150, Steps = 240;
            var wideRows = slots > 16;
            var timelines = wideRows ? 40 : 5;
            var library = wideRows ? _shapeFirst : _first;
            var other = wideRows ? _shapeSecond : _second;
            using var dense = new PureWorld(Rows, library, other, false, rows, true);
            using var plain = new PureWorld(Rows, library, other, false, rows, false);
            var worlds = new[] { dense, plain };
            var both = new SameRequestsToBothWorlds { Dense = dense, Explicit = plain };
            var snapshotters = new TimelineSnapshotter[2];
            var snapshots = new[] { TimelineSnapshot.Create(Allocator.Persistent, 4096), TimelineSnapshot.Create(Allocator.Persistent, 4096) };
            var rng = 0x7A11u * seed + (uint)slots;
            for (var r = 0; r < Rows; r++)
                for (var k = 1 + (int)(Next(ref rng) % (uint)slots); k > 0; k--)
                    both.Request(r, global::Tl.RequestOp.Start, wideRows || k > 1 ? (ushort)(1 + Next(ref rng) % (uint)timelines) : PureControls.Loop, (ushort)(Next(ref rng) % 40));
            var forward = true;
            var second = false;
            var turned = 0;
            try
            {
                for (var step = 0; step < Steps; step++)
                {
                    var flips = step > 5 && Next(ref rng) % 4 == 0;
                    if (flips) forward = !forward;
                    for (var r = 0; r < Rows; r++)
                        if (Next(ref rng) % 60 == 0) RandomControl(both, r, Next(ref rng), timelines);
                    foreach (var world in worlds) world.Step(forward, true, runKinds: between == 0);
                    if (flips) turned += dense.DenseRows();
                    if (between != 0)
                    {
                        var row = (int)(Next(ref rng) % Rows);
                        for (var w = 0; w < 2; w++)
                        {
                            var entities = worlds[w].Entities;
                            entities.CompleteAllTrackedJobs();
                            var entity = worlds[w].Rows[row];
                            if (between == 1 && entities.HasComponent<MovedRow>(entity)) entities.RemoveComponent<MovedRow>(entity);
                            else if (between == 1) entities.AddComponent<MovedRow>(entity);
                            else if (between == 2 && flips)
                            {
                                Assert.IsTrue(snapshotters[w].Capture(entities, ref snapshots[w]));
                                Assert.IsTrue(snapshotters[w].Restore(entities, in snapshots[w]));
                            }
                            else if (between == 3 && flips) worlds[w].HotSwapLibrary(!second);
                            worlds[w].MovementHandle.Update(worlds[w].World.Unmanaged);
                        }
                        if (between == 3 && flips) second = !second;
                    }
                    Assert.AreEqual("", FirstDifference(dense, plain, step));
                }
            }
            finally
            {
                for (var w = 0; w < 2; w++)
                {
                    snapshotters[w].Dispose();
                    snapshots[w].Dispose();
                }
            }
            if (rows != PureRows.Lazy) Assert.Greater(turned, 10 * Rows);
        }

        [Test]
        public void ALibraryPublishedRightAfterATurnMatchesExplicitRows([Values] PureRows rows, [Values] bool readsBefore, [Values(0, 1, 2)] int gap)
        {
            const int Rows = 24;
            using var dense = new PureWorld(Rows, _first, _second, false, rows, true);
            using var plain = new PureWorld(Rows, _first, _second, false, rows, false);
            var worlds = new[] { dense, plain };
            var both = new SameRequestsToBothWorlds { Dense = dense, Explicit = plain };
            var second = false;
            for (var r = 0; r < Rows; r++) both.Request(r, global::Tl.RequestOp.Start, (ushort)(1 + r % 5), (ushort)(r % 11));
            for (var step = 0; step < 240; step++)
            {
                if (step % 20 == 5)
                    for (var r = 0; r < Rows; r++) both.Request(r, global::Tl.RequestOp.Reverse, (ushort)(1 + r % 5), (ushort)(step / 20 + r & 1));
                if (step % 20 == 12)
                    for (var r = 0; r < Rows; r++) both.Request(r, global::Tl.RequestOp.Start, (ushort)(1 + (r + step) % 5), (ushort)(r % 11));
                if (step % 20 == 5 + gap)
                {
                    foreach (var world in worlds) world.Step(step / 20 % 3 != 2, true, runKinds: readsBefore);
                    second = !second;
                    foreach (var world in worlds) world.HotSwapLibrary(second);
                    if (readsBefore) continue;
                    foreach (var world in worlds) world.MovementHandle.Update(world.World.Unmanaged);
                }
                else
                    foreach (var world in worlds) world.Step(step / 20 % 3 != 2);
                Assert.AreEqual("", FirstDifference(dense, plain, step));
            }
        }

        [Test]
        public unsafe void HitsThatWaitNeverReadALibraryThatIsGone([Values] PureRows rows, [Values] bool publishes)
        {
            const int Rows = 40, Trash = 4096;
            var seen = 0;
            for (var wait = 0; wait < 14; wait++)
            {
                using var dense = new PureWorld(Rows, _first, _second, false, rows, true);
                using var plain = new PureWorld(Rows, _first, _second, false, rows, false);
                var worlds = new[] { dense, plain };
                var both = new SameRequestsToBothWorlds { Dense = dense, Explicit = plain };
                for (var r = 0; r < Rows; r++) both.Request(r, global::Tl.RequestOp.Start, r % 3 == 0 ? (ushort)(1 + r % 5) : PureControls.Loop, (ushort)(r % 11));
                for (var step = 0; step < 6; step++) foreach (var world in worlds) world.Step(true);
                for (var r = 0; r < Rows; r += 2) both.Request(r, global::Tl.RequestOp.Speed, PureControls.Loop, (ushort)(24 + r % 3 * 8));
                for (var r = 1; r < Rows; r += 4) both.Request(r, global::Tl.RequestOp.Reverse, PureControls.Loop, 1);
                foreach (var world in worlds) world.Step(true);
                for (var r = 0; r < Rows; r += 4) both.Request(r, global::Tl.RequestOp.Speed, PureControls.Loop, 16);
                for (var step = 0; step <= wait; step++) foreach (var world in worlds) world.Step(true, true, runKinds: false);
                seen += dense.DenseRows();
                if (!publishes) continue;
                foreach (var world in worlds)
                {
                    world.HotSwapLibrary(true);
                    world.DisposeFirstLibrary();
                }
                var trash = new void*[256];
                for (var i = 0; i < trash.Length; i++) UnsafeUtility.MemSet(trash[i] = UnsafeUtility.Malloc(Trash << i % 6, 64, Allocator.Persistent), 0xCD, Trash << i % 6);
                try
                {
                    foreach (var world in worlds) world.MovementHandle.Update(world.World.Unmanaged);
                    Assert.AreEqual("", FirstDifference(dense, plain, -1), "after waiting " + wait);
                    for (var step = 0; step < 20; step++)
                    {
                        foreach (var world in worlds) world.Step(true);
                        Assert.AreEqual("", FirstDifference(dense, plain, step), "after waiting " + wait);
                    }
                }
                finally
                {
                    foreach (var block in trash) UnsafeUtility.Free(block, Allocator.Persistent);
                }
            }
            if (rows != PureRows.Lazy) Assert.Greater(seen, 0);
        }

        static unsafe ushort TickOf(PureWorld world, Entity row)
        {
            world.Entities.CompleteAllTrackedJobs();
            var slot = default(global::Tl.Playback);
            Assert.AreEqual(1, TimelineTicks.Read(world.Entities, row, &slot, 1));
            return slot.Tick;
        }

        [Test]
        public void ARestoreGivesARowThatGotItsOwnClockItsCapturedTick([Values] bool packed, [Values(1, 4)] int clockedSteps)
        {
            using var world = new PureWorld(1, _first, packed);
            var snapshotter = new TimelineSnapshotter();
            var snapshot = TimelineSnapshot.Create(Allocator.Persistent, 4096);
            try
            {
                world.Step(true);
                world.Start(0, PureControls.Loop, 5);
                for (var step = 0; step < 3; step++) world.Step(true);
                var captured = TickOf(world, world.Rows[0]);
                Assert.IsTrue(snapshotter.Capture(world.Entities, ref snapshot));
                world.Step(true);
                Clocked(world, 0);
                for (var step = 0; step < clockedSteps; step++) world.Step(true, true, runKinds: step + 1 < clockedSteps);
                world.Entities.CompleteAllTrackedJobs();
                Assert.IsTrue(snapshotter.Restore(world.Entities, in snapshot));
                Assert.AreEqual(captured, TickOf(world, world.Rows[0]));
                world.MovementHandle.Update(world.World.Unmanaged);
                world.Step(true);
                Assert.AreEqual(captured + 1, TickOf(world, world.Rows[0]));
            }
            finally
            {
                snapshotter.Dispose();
                snapshot.Dispose();
            }
        }

        [Test]
        public void ARestoreKeepsThePulseOfARowMadeAfterTheCapture([Values] bool packed, [Values] bool clocked)
        {
            var losses = new int[2];
            for (var restores = 0; restores < 2; restores++)
            {
                using var world = new PureWorld(1, _first, packed);
                var snapshotter = new TimelineSnapshotter();
                var snapshot = TimelineSnapshot.Create(Allocator.Persistent, 4096);
                try
                {
                    world.Step(true);
                    world.Start(0, PureControls.Loop, 0);
                    for (var step = 0; step < 3; step++) world.Step(true);
                    world.Entities.CompleteAllTrackedJobs();
                    Assert.IsTrue(snapshotter.Capture(world.Entities, ref snapshot));
                    var original = world.Rows[0];
                    world.Rows[0] = world.Entities.Instantiate(original);
                    if (clocked) Clocked(world, 0);
                    var health = world.Entities.GetComponentData<Vitals_HealthData>(world.Rows[0]).Value.Value;
                    for (var step = 0; step < 60; step++)
                    {
                        world.Step(true, true, runKinds: false);
                        world.Entities.CompleteAllTrackedJobs();
                        if (restores == 1)
                        {
                            var tick = TickOf(world, world.Rows[0]);
                            Assert.IsTrue(snapshotter.Restore(world.Entities, in snapshot));
                            Assert.AreEqual(tick, TickOf(world, world.Rows[0]), "step " + step);
                        }
                        world.MovementHandle.Update(world.World.Unmanaged);
                    }
                    world.Entities.CompleteAllTrackedJobs();
                    losses[restores] = health - world.Entities.GetComponentData<Vitals_HealthData>(world.Rows[0]).Value.Value;
                }
                finally
                {
                    snapshotter.Dispose();
                    snapshot.Dispose();
                }
            }
            Assert.AreNotEqual(0, losses[0]);
            Assert.AreEqual(losses[0], losses[1]);
        }

        public enum Later { Disables, MakesPrefab, DropsPlayback, GivesPlaybackBack, Plays }

        [Test]
        public void AHitThatWaitsAtARestoreIsGivenExactlyOnce([Values] bool packed, [Values] Later later)
        {
            if (packed && later is Later.DropsPlayback or Later.GivesPlaybackBack) packed = false;
            var straight = HitOf(packed, later, false);
            Assert.AreNotEqual(0, straight.First);
            Assert.AreEqual(straight.First, straight.Second);
            Assert.AreEqual(straight, HitOf(packed, later, true));
        }

        (int First, int Second) HitOf(bool packed, Later later, bool restores)
        {
            using var world = new PureWorld(2, _first, packed);
            var entities = world.Entities;
            var snapshotter = new TimelineSnapshotter();
            var snapshot = TimelineSnapshot.Create(Allocator.Persistent, 4096);
            try
            {
                for (var step = 0; step < 4; step++) world.Step(true);
                var row = world.Rows[1];
                entities.CompleteAllTrackedJobs();
                if (later != Later.GivesPlaybackBack)
                {
                    Assert.IsTrue(snapshotter.Capture(entities, ref snapshot));
                    row = entities.Instantiate(row);
                }
                entities.GetBuffer<TimelineRequest>(row).Add(TimelineRequest.Start(0, PureControls.Loop, 1));
                for (var step = 0; step < 60; step++)
                {
                    world.Step(true, true, runKinds: false);
                    entities.CompleteAllTrackedJobs();
                    if (step > 4 && Waits(entities, row)) break;
                    world.MovementHandle.Update(world.World.Unmanaged);
                }
                entities.CompleteAllTrackedJobs();
                Assert.IsTrue(Waits(entities, row));
                var health = entities.GetComponentData<Vitals_HealthData>(row).Value.Value;
                if (later == Later.Disables) entities.AddComponent<Disabled>(row);
                if (later == Later.MakesPrefab) entities.AddComponent<Prefab>(row);
                if (later is Later.DropsPlayback or Later.GivesPlaybackBack) entities.RemoveComponent<Playback>(row);
                if (later == Later.GivesPlaybackBack)
                {
                    Assert.IsTrue(snapshotter.Capture(entities, ref snapshot));
                    entities.AddBuffer<Playback>(row);
                }
                if (restores) Assert.IsTrue(snapshotter.Restore(entities, in snapshot));
                if (later == Later.DropsPlayback) entities.AddBuffer<Playback>(row);
                world.MovementHandle.Update(world.World.Unmanaged);
                entities.CompleteAllTrackedJobs();
                var first = health - entities.GetComponentData<Vitals_HealthData>(row).Value.Value;
                world.MovementHandle.Update(world.World.Unmanaged);
                entities.CompleteAllTrackedJobs();
                return (first, health - entities.GetComponentData<Vitals_HealthData>(row).Value.Value);
            }
            finally
            {
                snapshotter.Dispose();
                snapshot.Dispose();
            }
        }

        [Test]
        public void ARestoreGivesTheHitItHeldAndTheOneThatWaitsNow()
        {
            using var world = new PureWorld(1, _first, false);
            var entities = world.Entities;
            var row = world.Rows[0];
            var snapshotter = new TimelineSnapshotter();
            var snapshot = TimelineSnapshot.Create(Allocator.Persistent, 4096);

            int Health() => entities.GetComponentData<Vitals_HealthData>(row).Value.Value;

            void UntilAHitWaits()
            {
                for (var step = 0; step < 60; step++)
                {
                    world.Step(true, true, runKinds: false);
                    entities.CompleteAllTrackedJobs();
                    if (step > 4 && Waits(entities, row)) return;
                    world.MovementHandle.Update(world.World.Unmanaged);
                    entities.CompleteAllTrackedJobs();
                }
                Assert.Fail("no hit");
            }

            void Kinds()
            {
                world.MovementHandle.Update(world.World.Unmanaged);
                entities.CompleteAllTrackedJobs();
            }

            try
            {
                for (var step = 0; step < 4; step++) world.Step(true);
                world.Start(0, PureControls.Loop, 1);
                UntilAHitWaits();
                entities.RemoveComponent<Playback>(row);
                Assert.IsTrue(snapshotter.Capture(entities, ref snapshot));
                var before = Health();
                Kinds();
                var hit = before - Health();
                Assert.Greater(hit, 0);
                entities.AddBuffer<Playback>(row);
                world.Step(true);
                world.Start(0, PureControls.Loop, 3);
                UntilAHitWaits();
                before = Health();
                Assert.IsTrue(snapshotter.Restore(entities, in snapshot));
                Kinds();
                Assert.AreEqual(2 * hit, before - Health());
                Kinds();
                Assert.AreEqual(2 * hit, before - Health());
            }
            finally
            {
                snapshotter.Dispose();
                snapshot.Dispose();
            }
        }

        static unsafe bool Waits(EntityManager entities, Entity row)
        {
            using var libraries = entities.CreateEntityQuery(typeof(TimelineLibrary));
            var index = libraries.GetSingleton<TimelineLibrary>().Kinds;
            var damage = index.KindOf(DamageKind.Id);
            var slots = entities.GetBuffer<Playback>(row, true);
            var raw = (global::Tl.Playback*)slots.GetUnsafeReadOnlyPtr();
            var dense = TimelineTicks.Dense(entities);
            for (var i = 0; DenseSlots.IsDense(raw, slots.Length) && i < slots.Length; i++)
            {
                var cell = DenseSlots.PulseCell(dense.Space, in index, raw + i, dense.Clock, false);
                if (cell >= 0 && (index.PulseMasks[cell] >> damage & 1) != 0) return true;
            }
            if (entities.IsComponentEnabled<DamageActive>(row)) return true;
            for (var t = 0; t < index.ThreadCount; t++)
            {
                var lane = index.PulseLanes[damage * index.ThreadCount + t];
                for (var h = 0; h < lane.Count; h++)
                    if (lane.Items[h].Entity == row) return true;
            }
            return false;
        }

        [Test]
        public void ARestoreFromBeforeTheFirstTickKeepsPackedRowsMadeSince()
        {
            var world = new World("TlSnapshotBeforeTicks");
            var library = TlLibrary.FromBytes(_first);
            library.Publish(world.EntityManager);
            var snapshotter = new TimelineSnapshotter();
            var snapshot = TimelineSnapshot.Create(Allocator.Persistent, 4096);
            try
            {
                Assert.IsTrue(snapshotter.Capture(world.EntityManager, ref snapshot));
                using var game = new PureWorld(1, null, null, false, PureRows.Eager, true, world, library);
                game.Start(0, PureControls.Loop, 5);
                for (var step = 0; step < 4; step++) game.Step(true);
                Assert.AreEqual(1, game.DenseRows());
                var tick = TickOf(game, game.Rows[0]);
                Assert.IsTrue(snapshotter.Restore(world.EntityManager, in snapshot));
                Assert.AreEqual(tick, TickOf(game, game.Rows[0]));
                game.Step(true);
                Assert.AreEqual(tick + 1, TickOf(game, game.Rows[0]));
                snapshotter.Dispose();
            }
            finally
            {
                snapshot.Dispose();
            }
        }

        [Test]
        public void ANewPackedRowWithARunningClockKeepsItsTickAtARestore()
        {
            using var world = new PureWorld(1, _first, true);
            var snapshotter = new TimelineSnapshotter();
            var snapshot = TimelineSnapshot.Create(Allocator.Persistent, 4096);
            try
            {
                world.Step(true);
                world.Entities.CompleteAllTrackedJobs();
                Assert.IsTrue(snapshotter.Capture(world.Entities, ref snapshot));
                world.Rows[0] = world.Entities.Instantiate(world.Rows[0]);
                world.Start(0, PureControls.Loop, 5);
                for (var step = 0; step < 4; step++) world.Step(true);
                Assert.AreEqual(1, world.DenseRows());
                Clocked(world, 0);
                world.Entities.SetComponentData(world.Rows[0], new TimelineClock { Value = 3 });
                var tick = TickOf(world, world.Rows[0]);
                Assert.IsTrue(snapshotter.Restore(world.Entities, in snapshot));
                Assert.AreEqual(tick, TickOf(world, world.Rows[0]));
                world.Step(true);
                Assert.AreEqual(tick + 1, TickOf(world, world.Rows[0]));
            }
            finally
            {
                snapshotter.Dispose();
                snapshot.Dispose();
            }
        }

        [Test]
        public unsafe void ASnapshotThatClaimsTooManyEntitiesIsRefusedAndChangesNothing()
        {
            using var world = new PureWorld(3, _first, true);
            var snapshotter = new TimelineSnapshotter();
            var snapshot = TimelineSnapshot.Create(Allocator.Persistent, 4096);
            try
            {
                for (var row = 0; row < 3; row++) world.Start(row, PureControls.Loop, (ushort)row);
                for (var step = 0; step < 4; step++) world.Step(true);
                world.Entities.CompleteAllTrackedJobs();
                Assert.IsTrue(snapshotter.Capture(world.Entities, ref snapshot));
                var words = (int*)snapshot.Data.GetUnsafePtr();
                Assert.AreEqual(3, words[4]);
                words[4] = 100_000_000;
                world.Step(true);
                var before = world.Hash();
                Assert.IsFalse(snapshotter.Restore(world.Entities, in snapshot));
                Assert.AreEqual(before, world.Hash());
            }
            finally
            {
                snapshotter.Dispose();
                snapshot.Dispose();
            }
        }

        [Test]
        public void PackedRowsMatchExplicitRowsThroughRestoresWhileEntitiesAppearMoveAndGainClocks([Values(3, 7, 24)] int slots, [Values] bool betweenTickAndKinds, [Values(1u, 2u, 3u)] uint seed)
        {
            const int Rows = 40;
            const int Steps = 400;
            var wideRows = slots > 16;
            var timelines = wideRows ? 40 : 5;
            var library = wideRows ? _shapeFirst : _first;
            using var dense = new PureWorld(Rows, library, null, false, PureRows.Eager, true);
            using var plain = new PureWorld(Rows, library, null, false, PureRows.Eager, false);
            var worlds = new[] { dense, plain };
            var both = new SameRequestsToBothWorlds { Dense = dense, Explicit = plain };
            var snapshotters = new TimelineSnapshotter[2];
            var snapshots = new[] { TimelineSnapshot.Create(Allocator.Persistent, 4096), TimelineSnapshot.Create(Allocator.Persistent, 4096) };
            var older = new Entity[2, Rows];
            var replaced = new bool[Rows];
            var rng = 0x5EED0011u * seed + (uint)slots;
            for (var r = 0; r < Rows; r++)
                for (var k = 1 + (int)(Next(ref rng) % (uint)slots); k > 0; k--)
                    both.Request(r, global::Tl.RequestOp.Start, (ushort)(1 + Next(ref rng) % (uint)timelines), (ushort)(Next(ref rng) % 40));
            int packed = 0, restores = 0, made = 0, clocked = 0;
            var held = false;
            try
            {
                for (var step = 0; step < Steps; step++)
                {
                    if (step % 3 == 0)
                        for (var r = 0; r < Rows; r++)
                            if (Next(ref rng) % 40 == 0) RandomControl(both, r, Next(ref rng), timelines);
                    var forward = step % 71 < 40;
                    if (betweenTickAndKinds)
                        foreach (var world in worlds) world.Step(forward, true, runKinds: false);
                    var roll = Next(ref rng) % 10;
                    var row = (int)(Next(ref rng) % Rows);
                    var clones = !betweenTickAndKinds && held && !replaced[row] && roll < 3;
                    if (clones) replaced[row] = true;
                    for (var w = 0; w < 2; w++)
                    {
                        var world = worlds[w];
                        var entities = world.Entities;
                        entities.CompleteAllTrackedJobs();
                        if (clones)
                        {
                            older[w, row] = world.Rows[row];
                            world.Rows[row] = entities.Instantiate(world.Rows[row]);
                        }
                        else if (roll == 3 && !entities.HasComponent<TimelineClock>(world.Rows[row]) && step % 100 > 50)
                        {
                            Clocked(world, row);
                            clocked += w;
                        }
                        else if (roll == 4) entities.SetComponentEnabled<DamageEnabled>(world.Rows[row], !entities.IsComponentEnabled<DamageEnabled>(world.Rows[row]));
                        else if (roll == 5 && !entities.HasComponent<MovedRow>(world.Rows[row])) entities.AddComponent<MovedRow>(world.Rows[row]);
                        else if (roll == 6) entities.SetComponentEnabled<TimelinePlaying>(world.Rows[row], !entities.IsComponentEnabled<TimelinePlaying>(world.Rows[row]));
                    }
                    if (clones) made++;
                    if (step % 9 == 4)
                    {
                        for (var w = 0; w < 2; w++) Assert.IsTrue(snapshotters[w].Capture(worlds[w].Entities, ref snapshots[w]));
                        held = true;
                        Array.Clear(replaced, 0, Rows);
                    }
                    else if (held && step % 9 != 5 && Next(ref rng) % 4 == 0)
                    {
                        for (var w = 0; w < 2; w++) Assert.IsTrue(snapshotters[w].Restore(worlds[w].Entities, in snapshots[w]));
                        restores++;
                        Assert.AreEqual("", FirstDifference(dense, plain, step), "right after the restore");
                    }
                    foreach (var world in worlds)
                        if (betweenTickAndKinds) world.MovementHandle.Update(world.World.Unmanaged);
                        else world.Step(forward, true);
                    Assert.AreEqual("", FirstDifference(dense, plain, step));
                    for (var r = 0; r < Rows; r++)
                        if (replaced[r])
                            for (var w = 0; w < 2; w++) (worlds[w].Rows[r], older[w, r]) = (older[w, r], worlds[w].Rows[r]);
                    Assert.AreEqual("", FirstDifference(dense, plain, step), "rows replaced by a copy");
                    for (var r = 0; r < Rows; r++)
                        if (replaced[r])
                            for (var w = 0; w < 2; w++) (worlds[w].Rows[r], older[w, r]) = (older[w, r], worlds[w].Rows[r]);
                    packed += dense.DenseRows();
                }
            }
            finally
            {
                for (var w = 0; w < 2; w++)
                {
                    snapshotters[w].Dispose();
                    snapshots[w].Dispose();
                }
            }
            Assert.AreEqual(0, plain.DenseRows());
            Assert.Greater(restores, 20);
            Assert.Greater(clocked, 3);
            if (!betweenTickAndKinds) Assert.Greater(made, 20);
            Assert.Greater(packed * 10, Rows * Steps);
        }

        [Test]
        public void ARestoreEmptiesTheKindsARowGotAfterTheCapture()
        {
            using var world = new PureWorld(1, _first, true);
            var entities = world.Entities;
            var row = world.Rows[0];
            foreach (var type in DamageKind.Types) entities.RemoveComponent(row, type);
            for (var step = 0; step < 3; step++) world.Step(true);
            var health = entities.GetComponentData<Vitals_HealthData>(row).Value.Value;
            var snapshotter = new TimelineSnapshotter();
            var snapshot = TimelineSnapshot.Create(Allocator.Persistent, 4096);
            try
            {
                entities.CompleteAllTrackedJobs();
                Assert.IsTrue(snapshotter.Capture(entities, ref snapshot));
                foreach (var type in DamageKind.Types) entities.AddComponent(row, type);
                DamageKind.Init(entities, row);
                world.Damage(0, 5);
                world.Step(true, true, false);
                entities.CompleteAllTrackedJobs();
                Assert.AreEqual(1, entities.GetBuffer<DamageEntry>(row).Length);
                Assert.IsTrue(snapshotter.Restore(entities, in snapshot));
                Assert.AreEqual(0, entities.GetBuffer<DamageEntry>(row).Length);
                Assert.IsFalse(entities.IsComponentEnabled<DamageActive>(row));
                for (var step = 0; step < 3; step++) world.Step(true);
                Assert.AreEqual(health, entities.GetComponentData<Vitals_HealthData>(row).Value.Value);
            }
            finally
            {
                snapshotter.Dispose();
                snapshot.Dispose();
            }
        }

        [Test]
        public unsafe void ADirectBufferPulseDrainsAlongsideTheCurrentTimelinePulse([Values] bool dense)
        {
            using var world = new PureWorld(1, _first, dense);
            var entities = world.Entities;
            var row = world.Rows[0];
            world.Start(0, PureControls.Arc, 0);
            world.Step(true);
            world.Step(true);
            Assert.IsTrue(world.PulsesPrecombined("KindPure.Damage"));
            var before = entities.GetComponentData<Vitals_HealthData>(row).Value.Value;
            using var libraries = entities.CreateEntityQuery(typeof(TimelineLibrary));
            var index = libraries.GetSingleton<TimelineLibrary>().Kinds;
            var kind = index.KindOf(DamageKind.Id);
            Assert.AreNotEqual(0ul, *index.TickFastPulses & (1ul << kind));
            var buffer = entities.GetBuffer<DamageEntry>(row);
            buffer.Add(new DamageEntry { Flags = global::Tl.KindEntryFlags.Pulse });
            *(int*)((byte*)buffer.GetUnsafePtr() + index.ValueOffset(kind)) = 7;
            entities.SetComponentEnabled<DamageActive>(row, true);

            world.Step(true);
            entities.CompleteAllTrackedJobs();
            Assert.AreEqual(before - 7 - 3, entities.GetComponentData<Vitals_HealthData>(row).Value.Value);
            Assert.AreEqual(0, entities.GetBuffer<DamageEntry>(row, true).Length);
            Assert.IsFalse(entities.IsComponentEnabled<DamageActive>(row));
        }

        [Test]
        public void AConsumerThatSkipsStepsStillGetsEveryTimelineAndGamePulseExactlyOnce()
        {
            const int Rows = 24, Steps = 120, Skipped = Steps / 4;
            using var dense = new PureWorld(Rows, _first, _second, false, PureRows.Eager, true);
            using var plain = new PureWorld(Rows, _first, _second, false, PureRows.Eager, false);
            using var every = new PureWorld(Rows, _first, _second, false, PureRows.Eager, true);
            foreach (var world in new[] { dense, plain, every })
                for (var row = 0; row < Rows; row++)
                    world.Start(row, PureControls.Loop, (ushort)(row % 7));
            var denseRowSteps = 0;
            for (var step = 0; step < Steps; step++)
            {
                var skip = step % 4 == 1;
                if (skip)
                    foreach (var world in new[] { dense, plain, every })
                        for (var row = 0; row < Rows; row++)
                        {
                            world.Damage(row, 7);
                            world.Damage(row, 11);
                            world.Stat(row, 100 + row);
                        }
                dense.Step(true, !skip);
                plain.Step(true, !skip);
                every.Step(true, true);
                var differs = FirstDifference(dense, plain, step);
                if (differs.Length != 0)
                    Assert.Fail("step " + step + ": the dense world left the explicit one at " + differs);
                denseRowSteps += dense.DenseRows();
                if (skip) continue;
                differs = FirstDifference(dense, every, step);
                if (differs.Length != 0)
                    Assert.Fail("step " + step + ": a consumer that skipped steps read other pulses than one that ran every step, at " + differs);
            }
            UnityEngine.Debug.Log("TlDenseOracle: skippedConsumer denseRowSteps=" + denseRowSteps + " of " + Rows * Steps);
            Assert.GreaterOrEqual(denseRowSteps * 5, Rows * Steps * 2, "only " + denseRowSteps + " of " + Rows * Steps + " row-steps ran dense while the consumer skipped");
            for (var row = 0; row < Rows; row++)
                Assert.Less(Health(every, row), 1_000_000 - Skipped * 18, "row " + row + " never received a timeline hit next to its game pulses");
        }

        [Test]
        public unsafe void SkippingTheFusedScheduleKeepsEveryPulseAcrossWrapsAndRewinds()
        {
            const int rows = 24, steps = 120;
            using var dense = new PureWorld(rows, _first, true);
            using var plain = new PureWorld(rows, _first, false);
            for (var row = 0; row < rows; row++)
            {
                dense.Start(row, PureControls.Loop, (ushort)row);
                plain.Start(row, PureControls.Loop, (ushort)row);
            }
            for (var step = 0; step < steps; step++)
            {
                var run = step % 7 < 5 || step == steps - 1;
                var forward = step % 11 < 8;
                dense.Step(forward, true, run);
                plain.Step(forward, true, run);
                if (run)
                    Assert.AreEqual("", FirstDifference(dense, plain, step));
                else
                    for (var row = 0; row < rows; row++)
                    {
                        var actual = default(global::Tl.Playback);
                        var expected = default(global::Tl.Playback);
                        Assert.AreEqual(1, TimelineTicks.Read(dense.Entities, dense.Rows[row], &actual, 1));
                        Assert.AreEqual(1, TimelineTicks.Read(plain.Entities, plain.Rows[row], &expected, 1));
                        Assert.AreEqual(expected.Tick, actual.Tick, $"step {step}, row {row}");
                    }
                if (step == 4) Assert.Greater(dense.DenseRows(), 0);
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public unsafe void RecreatingTheTickSystemKeepsDenseTicksAcrossANextReturn(bool recreateDuringRewind)
        {
            using var uninterrupted = new PureWorld(1, _first, true);
            using var recreated = new PureWorld(1, _first, true);
            foreach (var world in new[] { uninterrupted, recreated })
            {
                world.Start(0, PureControls.Arc, 17);
                for (var step = 0; step < 8; step++) world.Step(true);
                Assert.AreEqual(1, world.DenseRows());
                Assert.AreEqual(8, TimelineTicks.Dense(world.Entities).Clock);
                var slot = default(global::Tl.Playback);
                Assert.AreEqual(1, TimelineTicks.Read(world.Entities, world.Rows[0], &slot, 1));
                Assert.AreEqual(PureControls.Walk, slot.Timeline);
                Assert.AreEqual(4, slot.Tick);
                Assert.AreEqual(PureControls.Arc, world.Entities.GetBuffer<PlaybackSideState>(world.Rows[0], true)[0].History.Predecessor);
            }

            recreated.RecreateTickSystem();
            var dense = TimelineTicks.Dense(recreated.Entities);
            Assert.AreEqual(8, dense.Clock);
            Assert.AreEqual(8u, dense.Sequence);
            Assert.AreEqual("", FirstDifference(recreated, uninterrupted, 0));
            var expectedTicks = new[] { 5, 5, 4, 3, 2, 1, 0, 19 };
            var actual = default(global::Tl.Playback);
            for (var step = 0; step < expectedTicks.Length; step++)
            {
                if (recreateDuringRewind && step > 0)
                {
                    recreated.RecreateTickSystem();
                    Assert.AreEqual("", FirstDifference(recreated, uninterrupted, step));
                }
                uninterrupted.Step(step == 0);
                recreated.Step(step == 0);
                Assert.AreEqual("", FirstDifference(recreated, uninterrupted, step + 1));
                Assert.AreEqual(uninterrupted.Hash(), recreated.Hash());
                Assert.AreEqual(1, TimelineTicks.Read(recreated.Entities, recreated.Rows[0], &actual, 1));
                Assert.AreEqual(step < 7 ? PureControls.Walk : PureControls.Arc, actual.Timeline);
                Assert.AreEqual(expectedTicks[step], actual.Tick);
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public unsafe void ATeardownReaderSeesSettledTicksOrAnEmptyResult(bool createdBeforeTick)
        {
            var world = new World("Dense teardown");
            var reader = createdBeforeTick ? world.CreateSystem<DenseReadOnDestroy>() : default;
            using var game = new PureWorld(1, _first, null, false, PureRows.Eager, true, world);
            if (!createdBeforeTick) reader = world.CreateSystem<DenseReadOnDestroy>();
            game.Start(0, PureControls.Arc, 17);
            for (var step = 0; step < 8; step++) game.Step(true);
            Assert.AreEqual(1, game.DenseRows());
            game.World.DestroySystem(game.TickHandle);
            var expected = default(global::Tl.Playback);
            Assert.AreEqual(1, TimelineTicks.Read(game.Entities, game.Rows[0], &expected, 1));
            Assert.AreEqual(4, expected.Tick);

            using var observed = new NativeArray<int>(3, Allocator.Persistent);
            ref var system = ref world.Unmanaged.GetUnsafeSystemRef<DenseReadOnDestroy>(reader);
            system.Row = game.Rows[0];
            system.Observed = observed;
            world.Dispose();

            Assert.AreEqual(createdBeforeTick ? 0 : 1, observed[2]);
            Assert.AreEqual(createdBeforeTick ? 0 : 1, observed[0]);
            Assert.AreEqual(createdBeforeTick ? ushort.MaxValue : expected.Tick, observed[1]);
        }

        [TestCase(false)]
        [TestCase(true)]
        public unsafe void FusedUpdatesWithoutAFreshTickMatchTheExplicitConsumer(bool destroyTick)
        {
            using var dense = new PureWorld(1, _first, true);
            using var plain = new PureWorld(1, _first, false);
            foreach (var game in new[] { dense, plain })
            {
                game.Start(0, PureControls.Loop, 9);
                for (var step = 0; step < 4; step++) game.Step(true);
            }
            Assert.AreEqual("", FirstDifference(dense, plain, 4));
            Assert.AreEqual(1, dense.DenseRows());
            var pulse = default(global::Tl.Playback);
            Assert.AreEqual(1, TimelineTicks.Read(dense.Entities, dense.Rows[0], &pulse, 1));
            Assert.AreEqual(12, pulse.Tick);
            var stamina = dense.Entities.GetComponentData<Movement_StaminaData>(dense.Rows[0]).Value.Value;
            Assert.AreEqual(3, stamina);

            if (destroyTick)
            {
                dense.World.DestroySystem(dense.TickHandle);
                plain.World.DestroySystem(plain.TickHandle);
            }
            for (var update = 0; update < 2; update++)
            {
                dense.MovementHandle.Update(dense.World.Unmanaged);
                plain.MovementHandle.Update(plain.World.Unmanaged);
                Assert.AreEqual("", FirstDifference(dense, plain, update));
                Assert.AreEqual(stamina, dense.Entities.GetComponentData<Movement_StaminaData>(dense.Rows[0]).Value.Value);
                Assert.AreEqual(stamina, plain.Entities.GetComponentData<Movement_StaminaData>(plain.Rows[0]).Value.Value);
                var actual = default(global::Tl.Playback);
                Assert.AreEqual(1, TimelineTicks.Read(dense.Entities, dense.Rows[0], &actual, 1));
                Assert.AreEqual(pulse, actual);
            }
        }

        [Test]
        public unsafe void RepeatedConsumerUpdatesAfterSkippedKindsMatchPlain()
        {
            using var dense = new PureWorld(1, _first, true);
            using var plain = new PureWorld(1, _first, false);
            foreach (var game in new[] { dense, plain })
            {
                game.Start(0, PureControls.Loop, 9);
                for (var step = 0; step < 3; step++) game.Step(true);
                game.Step(true, true, runKinds: false);
            }
            Assert.AreEqual(1, dense.DenseRows());
            for (var update = 0; update < 3; update++)
            {
                dense.MovementHandle.Update(dense.World.Unmanaged);
                plain.MovementHandle.Update(plain.World.Unmanaged);
                Assert.AreEqual("", FirstDifference(dense, plain, update));
                Assert.AreEqual(3, dense.Entities.GetComponentData<Movement_StaminaData>(dense.Rows[0]).Value.Value);
            }
            Assert.AreEqual(1, dense.DenseRows());
            for (var step = 0; step < 4; step++)
            {
                dense.Step(true);
                plain.Step(true);
                Assert.AreEqual("", FirstDifference(dense, plain, 10 + step));
            }
        }

        [Test]
        public unsafe void ConsumerUpdateWithoutFreshTickAtClockThirtyReadsInBounds()
        {
            using var dense = new PureWorld(1, _first, true);
            using var plain = new PureWorld(1, _first, false);
            for (var step = 0; step < 30; step++)
            {
                dense.Step(true);
                plain.Step(true);
            }
            Assert.AreEqual(30, TimelineTicks.Dense(dense.Entities).Clock);
            foreach (var game in new[] { dense, plain })
            {
                game.Start(0, PureControls.Arc, 10);
                game.Step(true);
                game.Step(true);
            }
            Assert.AreEqual(32, TimelineTicks.Dense(dense.Entities).Clock);
            Assert.AreEqual(1, dense.DenseRows());
            for (var update = 0; update < 2; update++)
            {
                dense.MovementHandle.Update(dense.World.Unmanaged);
                plain.MovementHandle.Update(plain.World.Unmanaged);
                Assert.AreEqual("", FirstDifference(dense, plain, update));
            }
            for (var step = 0; step < 4; step++)
            {
                dense.Step(true);
                plain.Step(true);
                Assert.AreEqual("", FirstDifference(dense, plain, 10 + step));
            }
        }

        [Test]
        public void DenseSnapshotRollbackOneStepReplaysTheOwedPulse()
        {
            using var plain = new PureWorld(1, _first, false);
            using var control = new PureWorld(1, _first, true);
            using var dense = new PureWorld(1, _first, true);
            foreach (var game in new[] { plain, control, dense })
            {
                game.Start(0, PureControls.Loop, 9);
                for (var step = 0; step < 3; step++) game.Step(true);
            }
            Assert.AreEqual(1, dense.DenseRows());
            Assert.AreEqual(0, dense.Entities.GetComponentData<Movement_StaminaData>(dense.Rows[0]).Value.Value);
            var snapshotter = new TimelineSnapshotter();
            var snapshot = TimelineSnapshot.Create(Allocator.Persistent, 4096);
            try
            {
                dense.Entities.CompleteAllTrackedJobs();
                Assert.IsTrue(snapshotter.Capture(dense.Entities, ref snapshot));
                dense.Step(true);
                Assert.AreEqual(3, dense.Entities.GetComponentData<Movement_StaminaData>(dense.Rows[0]).Value.Value);
                Assert.IsTrue(snapshotter.Restore(dense.Entities, in snapshot));
                Assert.AreEqual(0, dense.Entities.GetComponentData<Movement_StaminaData>(dense.Rows[0]).Value.Value);
            }
            finally
            {
                snapshotter.Dispose();
                snapshot.Dispose();
            }
            for (var step = 0; step < 7; step++)
            {
                plain.Step(true);
                control.Step(true);
                dense.Step(true);
                Assert.AreEqual("", FirstDifference(dense, plain, step));
                Assert.AreEqual("", FirstDifference(dense, control, step));
                if (step == 0) Assert.AreEqual(3, dense.Entities.GetComponentData<Movement_StaminaData>(dense.Rows[0]).Value.Value);
            }
        }

        [Test]
        public void DenseSnapshotRestoreAfterConsumingAnOwedPulseReplaysIt()
        {
            using var plain = new PureWorld(1, _first, false);
            using var control = new PureWorld(1, _first, true);
            using var dense = new PureWorld(1, _first, true);
            foreach (var game in new[] { plain, control, dense })
            {
                game.Start(0, PureControls.Loop, 9);
                for (var step = 0; step < 3; step++) game.Step(true);
                game.Step(true, true, runKinds: false);
            }
            Assert.AreEqual(1, dense.DenseRows());
            var snapshotter = new TimelineSnapshotter();
            var snapshot = TimelineSnapshot.Create(Allocator.Persistent, 4096);
            try
            {
                dense.Entities.CompleteAllTrackedJobs();
                Assert.IsTrue(snapshotter.Capture(dense.Entities, ref snapshot));
                dense.MovementHandle.Update(dense.World.Unmanaged);
                Assert.AreEqual(3, dense.Entities.GetComponentData<Movement_StaminaData>(dense.Rows[0]).Value.Value);
                Assert.IsTrue(snapshotter.Restore(dense.Entities, in snapshot));
                Assert.AreEqual(0, dense.Entities.GetComponentData<Movement_StaminaData>(dense.Rows[0]).Value.Value);
            }
            finally
            {
                snapshotter.Dispose();
                snapshot.Dispose();
            }
            foreach (var game in new[] { plain, control, dense })
                game.MovementHandle.Update(game.World.Unmanaged);
            Assert.AreEqual(3, dense.Entities.GetComponentData<Movement_StaminaData>(dense.Rows[0]).Value.Value);
            Assert.AreEqual("", FirstDifference(dense, plain, 0));
            Assert.AreEqual("", FirstDifference(dense, control, 0));
            for (var step = 0; step < 6; step++)
            {
                plain.Step(true);
                control.Step(true);
                dense.Step(true);
                Assert.AreEqual("", FirstDifference(dense, plain, step + 1));
                Assert.AreEqual("", FirstDifference(dense, control, step + 1));
            }
        }

        static Entity MovedRow(PureWorld destination, NativeArray<Entity> moved)
        {
            var found = Entity.Null;
            var rows = 0;
            foreach (var entity in moved)
                if (destination.Entities.HasBuffer<Playback>(entity))
                {
                    found = entity;
                    rows++;
                }
            Assert.AreEqual(1, rows);
            return found;
        }

        static unsafe string Describe(PureWorld game, Entity row)
        {
            game.Entities.CompleteAllTrackedJobs();
            var motion = game.Entities.GetComponentData<Movement_MotionData>(row).Value;
            var slot = default(global::Tl.Playback);
            var count = TimelineTicks.Read(game.Entities, row, &slot, 1);
            return "stamina " + game.Entities.GetComponentData<Movement_StaminaData>(row).Value.Value +
                " health " + game.Entities.GetComponentData<Vitals_HealthData>(row).Value.Value +
                " motion " + motion.X + "," + motion.Y +
                " slots " + count + " timeline " + slot.Timeline + " tick " + slot.Tick + " flags " + slot.Flags;
        }

        [TestCase(false)]
        [TestCase(true)]
        public unsafe void ATransferAfterATickWithoutTheKindWalkAppliesTheOwedPulseOnce(bool copy)
        {
            using var plain = new PureWorld(1, _first, false);
            using var control = new PureWorld(1, _first, true);
            using var source = new PureWorld(1, _first, true);
            using var destination = new PureWorld(0, _first, true);
            foreach (var game in new[] { plain, control, source })
            {
                game.Start(0, PureControls.Loop, 9);
                for (var step = 0; step < 3; step++) game.Step(true);
                game.Step(true, true, runKinds: false);
            }
            Assert.AreEqual(1, source.DenseRows());
            var owed = default(global::Tl.Playback);
            Assert.AreEqual(1, TimelineTicks.Read(source.Entities, source.Rows[0], &owed, 1));
            Assert.AreEqual(12, owed.Tick);
            var before = Describe(source, source.Rows[0]);

            Entity transferred;
            if (copy)
            {
                using var originals = new NativeArray<Entity>(source.Rows, Allocator.Temp);
                using var copies = new NativeArray<Entity>(1, Allocator.Temp);
                TimelineTicks.CopyEntitiesFrom(destination.Entities, source.Entities, originals, copies);
                Assert.AreEqual(1, source.DenseRows());
                transferred = copies[0];
            }
            else
            {
                using var rows = source.Entities.CreateEntityQuery(typeof(Playback));
                TimelineTicks.MoveEntitiesFrom(destination.Entities, out var moved, source.Entities, rows);
                using var movedRows = moved;
                transferred = MovedRow(destination, movedRows);
            }

            for (var step = 0; step < 6; step++)
            {
                plain.Step(true);
                control.Step(true);
                destination.Step(true);
                if (copy) source.Step(true);
                var expected = Describe(plain, plain.Rows[0]);
                if (step == 0) Assert.AreNotEqual(before, expected);
                Assert.AreEqual(expected, Describe(control, control.Rows[0]), "control, step " + step);
                Assert.AreEqual(expected, Describe(destination, transferred), "transferred row, step " + step);
                if (copy) Assert.AreEqual(expected, Describe(source, source.Rows[0]), "source row, step " + step);
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public unsafe void ARestoreBetweenTheTickAndTheConsumerAppliesTheOwedPulseOnce(bool consumedBeforeCapture)
        {
            using var plain = new PureWorld(1, _first, false);
            using var dense = new PureWorld(1, _first, true);
            foreach (var game in new[] { plain, dense })
            {
                game.Start(0, PureControls.Loop, 9);
                for (var step = 0; step < 3; step++) game.Step(true);
                game.Step(true, true, runKinds: false);
            }
            Assert.AreEqual(1, dense.DenseRows());
            if (consumedBeforeCapture)
                foreach (var game in new[] { plain, dense })
                    game.MovementHandle.Update(game.World.Unmanaged);

            var snapshotter = new TimelineSnapshotter();
            var snapshot = TimelineSnapshot.Create(Allocator.Persistent, 4096);
            try
            {
                dense.Entities.CompleteAllTrackedJobs();
                Assert.IsTrue(snapshotter.Capture(dense.Entities, ref snapshot));
                Assert.IsTrue(snapshotter.Restore(dense.Entities, in snapshot));
            }
            finally
            {
                snapshotter.Dispose();
                snapshot.Dispose();
            }

            if (!consumedBeforeCapture)
                foreach (var game in new[] { plain, dense })
                    game.MovementHandle.Update(game.World.Unmanaged);
            Assert.AreEqual(Describe(plain, plain.Rows[0]), Describe(dense, dense.Rows[0]));
            for (var step = 0; step < 6; step++)
            {
                plain.Step(true);
                dense.Step(true);
                Assert.AreEqual(Describe(plain, plain.Rows[0]), Describe(dense, dense.Rows[0]), "step " + step);
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public unsafe void DenseRowsThatLeaveTheTickQueryStayAtTheirTick(bool prefab)
        {
            using var plain = new PureWorld(1, _first, false);
            using var dense = new PureWorld(1, _first, true);
            foreach (var game in new[] { plain, dense })
            {
                for (var step = 0; step < 8; step++)
                {
                    if (step == 3) game.Start(0, PureControls.Walk, 0);
                    game.Step(true);
                }
            }
            Assert.AreEqual(1, dense.DenseRows());
            var type = prefab ? ComponentType.ReadWrite<Prefab>() : ComponentType.ReadWrite<Disabled>();
            var frozen = Describe(plain, plain.Rows[0]);
            foreach (var game in new[] { plain, dense }) game.Entities.AddComponent(game.Rows[0], type);
            for (var step = 0; step < 45; step++)
            {
                plain.Step(true);
                dense.Step(true);
                Assert.AreEqual(frozen, Describe(plain, plain.Rows[0]));
                Assert.AreEqual(frozen, Describe(dense, dense.Rows[0]), "step " + step);
            }
            Assert.AreEqual(0, dense.DenseRows());
            if (prefab) return;
            foreach (var game in new[] { plain, dense }) game.Entities.RemoveComponent(game.Rows[0], type);
            for (var step = 0; step < 30; step++)
            {
                plain.Step(true);
                dense.Step(true);
                Assert.AreEqual("", FirstDifference(dense, plain, step));
            }
        }

        [Test]
        public unsafe void ADenseRowThatLeavesTheQueryBeforeItsConsumerStillReceivesTheOwedPulse()
        {
            using var plain = new PureWorld(1, _first, false);
            using var dense = new PureWorld(1, _first, true);
            foreach (var game in new[] { plain, dense })
            {
                game.Start(0, PureControls.Loop, 9);
                for (var step = 0; step < 3; step++) game.Step(true);
                game.Step(true, true, runKinds: false);
                game.Entities.AddComponent<Disabled>(game.Rows[0]);
                game.Step(true);
                game.Step(true);
                game.Entities.RemoveComponent<Disabled>(game.Rows[0]);
            }
            Assert.AreEqual("", FirstDifference(dense, plain, 0));
            for (var step = 0; step < 8; step++)
            {
                plain.Step(true);
                dense.Step(true);
                Assert.AreEqual("", FirstDifference(dense, plain, step + 1));
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void DenseTransfersUseTheSourceClockIncludingPrefabsAtPublish(bool prefab)
            => CompareDenseTransfer(prefab, prefab);

        [Test]
        public void ANoOpPrefabRepublishKeepsTheCopiedTickAdvancing()
            => CompareDenseTransfer(true, false);

        unsafe void CompareDenseTransfer(bool prefab, bool replaceLibrary)
        {
            using var controlReplacement = replaceLibrary ? TlLibrary.FromBytes(_first) : null;
            using var destinationReplacement = replaceLibrary ? TlLibrary.FromBytes(_first) : null;
            using var control = new PureWorld(1, _first, true);
            using var source = new PureWorld(1, _first, true);
            using var destination = new PureWorld(0, _first, true);
            foreach (var game in new[] { control, source })
            {
                for (var step = 0; step < 8; step++)
                {
                    if (step == (prefab ? 0 : 3)) game.Start(0, prefab ? PureControls.Arc : PureControls.Walk, prefab ? (ushort)17 : (ushort)0);
                    game.Step(true);
                }
                Assert.AreEqual(1, game.DenseRows());
                if (prefab) game.Entities.AddComponent<Prefab>(game.Rows[0]);
            }
            for (var step = 0; step < 12; step++) destination.Step(true);
            Assert.AreEqual(8, TimelineTicks.Dense(source.Entities).Clock);
            Assert.AreEqual(12, TimelineTicks.Dense(destination.Entities).Clock);
            Entity transferred;
            if (prefab)
            {
                using var originals = new NativeArray<Entity>(source.Rows, Allocator.Temp);
                using var copies = new NativeArray<Entity>(1, Allocator.Temp);
                TimelineTicks.CopyEntitiesFrom(destination.Entities, source.Entities, originals, copies);
                Assert.IsTrue(destination.Entities.HasComponent<Prefab>(copies[0]));
                if (replaceLibrary)
                {
                    controlReplacement.Publish(control.Entities);
                    destinationReplacement.Publish(destination.Entities);
                }
                else
                {
                    control.HotSwapLibrary(false);
                    destination.HotSwapLibrary(false);
                }
                control.Rows[0] = control.Entities.Instantiate(control.Rows[0]);
                transferred = destination.Entities.Instantiate(copies[0]);
            }
            else
            {
                using var rows = source.Entities.CreateEntityQuery(typeof(Playback));
                TimelineTicks.MoveEntitiesFrom(destination.Entities, out var moved, source.Entities, rows);
                using var movedRows = moved;
                transferred = MovedRow(destination, movedRows);
            }

            var expected = default(global::Tl.Playback);
            var actual = default(global::Tl.Playback);
            for (var step = 0; step < 4; step++)
            {
                Assert.AreEqual(1, TimelineTicks.Read(control.Entities, control.Rows[0], &expected, 1));
                Assert.AreEqual(1, TimelineTicks.Read(destination.Entities, transferred, &actual, 1));
                Assert.AreEqual(PureControls.Walk, actual.Timeline);
                Assert.AreEqual(replaceLibrary && step > 0 ? 3 + step : 4 + step, actual.Tick,
                    "step " + step + ", control tick " + expected.Tick);
                Assert.AreEqual(expected, actual);
                control.Step(true);
                destination.Step(true);
            }
        }

        [Test]
        public unsafe void DenseRewindAppliesTheAuthoredPulseOnArrivalAtTickZero()
        {
            using var dense = new PureWorld(1, PureControls.TickZeroLibrary(), true);
            var entity = dense.Rows[0];
            int Stamina() => dense.Entities.GetComponentData<Movement_StaminaData>(entity).Value.Value;
            var initial = Stamina();
            dense.Start(0, PureControls.Loop, 0);
            for (var i = 0; i < 5; i++) dense.Step(true);
            Assert.IsTrue(dense.PulsesPrecombined("KindPure.StatChange"));
            Assert.AreEqual(initial + 3, Stamina());

            for (var i = 0; i < 4; i++) dense.Step(false);
            Assert.AreEqual(1, dense.DenseRows());
            var slot = default(global::Tl.Playback);
            Assert.AreEqual(1, TimelineTicks.Read(dense.Entities, entity, &slot, 1));
            Assert.AreEqual(1, slot.Tick);

            dense.Step(false);
            Assert.AreEqual(1, TimelineTicks.Read(dense.Entities, entity, &slot, 1));
            Assert.AreEqual(0, slot.Tick);
            Assert.AreEqual(initial, Stamina());
            dense.Step(false);
            Assert.AreEqual(initial, Stamina());
        }

        [TestCase(0)]
        [TestCase(1)]
        [TestCase(2)]
        [TestCase(3)]
        [TestCase(4)]
        public unsafe void PublicationBetweenTickAndFusedRetainsTheOldCrossingExactlyOnce(int publication)
        {
            bool startsChanged = publication == 4;
            var expected = startsChanged ? 4 : 3;
            var first = startsChanged ? _second : _first;
            var next = publication == 2 ? _first : _second;
            using var witness = new PureWorld(1, first, false);
            using var world = new PureWorld(1, first, next, false, PureRows.Eager, true);
            witness.Start(0, PureControls.Loop, 9);
            for (int i = 0; i < 3; i++) witness.Step(true);
            witness.Entities.CompleteAllTrackedJobs();
            Assert.AreEqual(0, witness.Entities.GetComponentData<Movement_StaminaData>(witness.Rows[0]).Value.Value);
            witness.Step(true, true, runKinds: false);
            witness.Entities.CompleteAllTrackedJobs();
            Assert.AreEqual(0, witness.Entities.GetComponentData<Movement_StaminaData>(witness.Rows[0]).Value.Value);
            witness.MovementHandle.Update(witness.World.Unmanaged);
            witness.Entities.CompleteAllTrackedJobs();
            Assert.AreEqual(expected, witness.Entities.GetComponentData<Movement_StaminaData>(witness.Rows[0]).Value.Value);
            var manager = world.Entities;
            var row = world.Rows[0];
            using var library = manager.CreateEntityQuery(typeof(TimelineLibrary));
            world.Start(0, PureControls.Loop, 9);
            for (int i = 0; i < 3; i++) world.Step(true);
            manager.CompleteAllTrackedJobs();
            Assert.AreEqual(1, world.DenseRows());
            var slot = default(global::Tl.Playback);
            Assert.AreEqual(1, TimelineTicks.Read(manager, row, &slot, 1));
            Assert.AreEqual(11, slot.Tick);
            var published = library.GetSingleton<TimelineLibrary>();
            var kinds = published.Kinds;
            var stat = kinds.KindOf(StatChangeKind.Id);
            Assert.That(stat, Is.InRange(0, kinds.KindCount - 1));
            Assert.IsTrue(kinds.PulseLanes != null && kinds.ThreadCount > 0);
            Assert.AreEqual(0, CountPendingHits(in kinds, stat));
            Assert.AreEqual(0, manager.GetBuffer<StatChangeEntry>(row, true).Length);
            Assert.AreEqual(0, Stamina());

            world.Step(true, true, runKinds: false);
            manager.CompleteAllTrackedJobs();
            Assert.AreEqual(1, TimelineTicks.Read(manager, row, &slot, 1));
            Assert.AreEqual(PureControls.Loop, slot.Timeline);
            Assert.AreEqual(12, slot.Tick);
            Assert.AreEqual(0, Stamina());
            UnityEngine.Debug.Log("TL80 crossing=" + publication + " denseRows=" + world.DenseRows() +
                " entries=" + manager.GetBuffer<StatChangeEntry>(row, true).Length + " lanes=" + CountPendingHits(in kinds, stat));
            if (publication == 1) world.HotSwapLibrary(false);
            if (publication == 2 || publication == 3) world.HotSwapLibrary(true);
            var current = library.GetSingleton<TimelineLibrary>();
            Assert.AreEqual(publication == 0 || publication == 1 || publication == 4, current.Kinds.Stamp == published.Kinds.Stamp);
            Assert.AreEqual(publication == 0 || publication == 4, current.Generation == published.Generation);
            Assert.AreEqual(current.Generation, current.Kinds.Publication);
            for (int i = 0; i < 2; i++)
            {
                world.MovementHandle.Update(world.World.Unmanaged);
                manager.CompleteAllTrackedJobs();
                Assert.AreEqual(expected, Stamina(), "immediate fused update " + i);
            }
            world.Step(true);
            manager.CompleteAllTrackedJobs();
            Assert.AreEqual(expected, Stamina(), "next tick");
            int Stamina() => manager.GetComponentData<Movement_StaminaData>(row).Value.Value;
        }

        [TestCase(false)]
        [TestCase(true)]
        public void RepeatedPublicationDoesNotDropOrRepeatADenseCrossing(bool consumeBeforePublish)
        {
            using var world = new PureWorld(1, _first, _second, false, PureRows.Eager, true);
            world.Start(0, PureControls.Loop, 9);
            for (int i = 0; i < 3; i++) world.Step(true);
            world.Entities.CompleteAllTrackedJobs();
            Assert.AreEqual(1, world.DenseRows());
            Assert.AreEqual(0, Stamina());
            world.Step(true, true, runKinds: false);
            world.Entities.CompleteAllTrackedJobs();
            if (consumeBeforePublish) Observe();
            Assert.AreEqual(consumeBeforePublish ? 3 : 0, Stamina());
            world.HotSwapLibrary(true);
            world.HotSwapLibrary(false);
            Observe();
            Assert.AreEqual(3, Stamina());
            Observe();
            world.Step(true);
            world.Entities.CompleteAllTrackedJobs();
            Assert.AreEqual(3, Stamina());

            void Observe()
            {
                world.MovementHandle.Update(world.World.Unmanaged);
                world.Entities.CompleteAllTrackedJobs();
            }

            int Stamina() => world.Entities.GetComponentData<Movement_StaminaData>(world.Rows[0]).Value.Value;
        }

        [Test]
        public unsafe void RestoringAfterPublicationReplaysOnlyTheAdmittedPulse()
        {
            using var world = new PureWorld(1, _first, _second, false, PureRows.Eager, true);
            var manager = world.Entities;
            var row = world.Rows[0];
            using var libraries = manager.CreateEntityQuery(typeof(TimelineLibrary));
            world.HotSwapLibrary(true);
            for (var i = 0; i < 4; i++) world.Step(true);
            Assert.IsTrue(libraries.GetSingleton<TimelineLibrary>().Kinds.Dense->Ready);
            world.HotSwapLibrary(false);
            world.Start(0, PureControls.Loop, 6);
            for (var i = 0; i < 4; i++) world.Step(true);
            Assert.AreEqual(1, world.DenseRows());

            var index = libraries.GetSingleton<TimelineLibrary>().Kinds;
            var kind = index.KindOf(DamageKind.Id);
            using var playbacks = manager.CreateEntityQuery(typeof(Playback));
            using var chunks = playbacks.ToArchetypeChunkArray(Allocator.Temp);
            Assert.AreEqual(1, chunks.Length);
            var chunk = chunks[0];
            var cell = index.PulseBase[PureControls.Loop - 1] << 1;
            Assert.IsTrue(index.PushDensePulse(kind, 0, in chunk, row, 0, cell, PureControls.Loop, 0));
            var health = Health(world, 0);
            world.HotSwapLibrary(true);
            Assert.AreEqual(0, world.DenseRows());

            var snapshotter = new TimelineSnapshotter();
            var snapshot = TimelineSnapshot.Create();
            try
            {
                Assert.IsTrue(snapshotter.Capture(manager, ref snapshot));
                var control = Run();
                Assert.AreEqual(health - 2, control[0]);
                Assert.IsTrue(libraries.GetSingleton<TimelineLibrary>().Kinds.Dense->Ready);
                Assert.IsTrue(snapshotter.Restore(manager, in snapshot));
                CollectionAssert.AreEqual(control, Run());
            }
            finally
            {
                snapshot.Dispose();
                snapshotter.Dispose();
            }

            int[] Run()
            {
                var values = new int[3];
                for (var i = 0; i < values.Length; i++)
                {
                    world.Step(true);
                    values[i] = Health(world, 0);
                }
                return values;
            }
        }

        [Test]
        public unsafe void FlushedHitsKeepTheExplicitEntryOrderWhenTheConsumerSkipsAStep()
        {
            using var dense = new PureWorld(1, _first, true);
            dense.Start(0, PureControls.Loop, 9);
            dense.Step(true);
            dense.Step(true);
            dense.Step(true);
            var slot = default(global::Tl.Playback);
            var entity = dense.Rows[0];
            TimelineTicks.Read(dense.Entities, entity, &slot, 1);
            Assert.AreEqual(11, slot.Tick);
            Assert.AreEqual(1, dense.DenseRows());

            dense.Step(true, true, false);
            AppendStatPulse(dense, 17);
            AppendStatPulse(dense, -17);
            dense.Step(true, true, false);

            var entries = dense.Entities.GetBuffer<StatChangeEntry>(entity, true);
            Assert.AreEqual(3, entries.Length);
            var bytes = (byte*)entries.GetUnsafeReadOnlyPtr();
            Assert.AreEqual(3, *(int*)(bytes + 8));
            Assert.AreEqual(17, *(int*)(bytes + sizeof(StatChangeEntry) + 8));
            Assert.AreEqual(-17, *(int*)(bytes + 2 * sizeof(StatChangeEntry) + 8));
        }

        [Test]
        public void PendingPulseEntriesCanBeConsumedOnAnEligibleDenseRow()
        {
            using var pending = new PureWorld(1, _first, true);
            using var empty = new PureWorld(1, _first, true);
            foreach (var world in new[] { pending, empty })
            {
                world.Start(0, PureControls.Loop, 5);
                world.Step(true);
                world.Step(true);
                Assert.AreEqual(1, world.DenseRows());
            }

            int Stamina(PureWorld world) => world.Entities.GetComponentData<Movement_StaminaData>(world.Rows[0]).Value.Value;

            AppendStatPulse(pending, 17);
            pending.Step(true);
            empty.Step(true);

            Assert.AreEqual(1, pending.DenseRows());
            Assert.AreEqual(1, empty.DenseRows());
            Assert.AreEqual(Stamina(empty) + 17, Stamina(pending));
        }

        unsafe void AppendStatPulse(PureWorld world, int value)
        {
            var entity = world.Rows[0];
            var entries = world.Entities.GetBuffer<StatChangeEntry>(entity);
            entries.Add(new StatChangeEntry { Flags = global::Tl.KindEntryFlags.Pulse });
            *(int*)((byte*)entries.GetUnsafePtr() + (entries.Length - 1) * sizeof(StatChangeEntry) + 8) = value;
            world.Entities.SetComponentEnabled<StatChangeActive>(entity, true);
        }

        [TestCase(false, 999_997)]
        [TestCase(true, 1_000_000)]
        public unsafe void AnArcHitIsDeliveredOnlyIfItsKindIsEnabledAtFlush(bool disable, int expected)
        {
            using var game = new PureWorld(1, _first, dense: false);
            var entities = game.Entities;
            var row = game.Rows[0];
            game.Start(0, PureControls.Arc, 1);
            game.Step();
            game.Step(true, vitals: false, runKinds: false);
            entities.CompleteAllTrackedJobs();
            using var library = entities.CreateEntityQuery(typeof(TimelineLibrary));
            var index = library.GetSingleton<TimelineLibrary>().Kinds;
            var kind = index.KindOf(DamageKind.Id);
            var hits = 0;
            for (var thread = 0; thread < index.ThreadCount; thread++)
                hits += index.PulseLanes[kind * index.ThreadCount + thread].Count;
            Assert.AreEqual(1, hits);

            entities.SetComponentEnabled<DamageEnabled>(row, !disable);
            game.Step(true, vitals: false, runKinds: false);
            entities.SetComponentEnabled<DamageEnabled>(row, true);
            game.Step();
            Assert.AreEqual(expected, Health(game, 0));
        }

        [Test]
        public void EqualPrioritiesGoToTheLaterSlotAcrossAFreedAndReusedSlot()
        {
            const int Rows = 24, Steps = 40;
            using var dense = new PureWorld(Rows, _first, _second, false, PureRows.Eager, true);
            using var plain = new PureWorld(Rows, _first, _second, false, PureRows.Eager, false);
            using var walk = new PureWorld(Rows, _first, _second, true, PureRows.Eager);
            var worlds = new[] { dense, plain, walk };
            var lastX = new float[Rows];
            var denseRowSteps = 0;
            for (var step = 0; step < Steps; step++)
            {
                foreach (var world in worlds)
                    for (var row = 0; row < Rows; row++)
                    {
                        if (step == 0) world.Request(row, global::Tl.RequestOp.Start, PureControls.Loop, 0);
                        if (step == 0 || step == 20)
                        {
                            world.Request(row, global::Tl.RequestOp.Start, PureControls.Walk, 20);
                            world.Request(row, global::Tl.RequestOp.Reverse, PureControls.Walk, 1);
                        }
                        if (step == 10) world.Request(row, global::Tl.RequestOp.Stop, PureControls.Walk, 0);
                        if (step == 21) world.Request(row, global::Tl.RequestOp.Stop, PureControls.Loop, 0);
                        if (step == 26) world.Request(row, global::Tl.RequestOp.Start, PureControls.Loop, 6);
                    }
                foreach (var world in worlds) world.Step(true);
                var differs = FirstDifference(dense, plain, step);
                if (differs.Length != 0)
                    Assert.Fail("step " + step + ": the dense world left the explicit one at " + differs);
                Assert.AreEqual(walk.Hash(), dense.Hash(), "step " + step + ": the dense world left the span walk");
                denseRowSteps += dense.DenseRows();
                var tie = step is >= 1 and <= 3 ? -1f : (step is >= 5 and <= 9) || step == 26 ? -3f : 0f;
                for (var row = 0; row < Rows; row++)
                {
                    var x = X(dense, row);
                    if (tie != 0f) Assert.AreEqual(tie, x - lastX[row], "step " + step + " row " + row + ": equal priorities must go to the later slot");
                    lastX[row] = x;
                }
            }
            UnityEngine.Debug.Log("TlDenseOracle: equalPriorities denseRowSteps=" + denseRowSteps + " of " + Rows * Steps);
            Assert.Greater(denseRowSteps * 2, Rows * Steps, "only " + denseRowSteps + " of " + Rows * Steps + " row-steps ran dense, so the vector Pick never met a tie");
        }

        [TestCase(false)]
        [TestCase(true)]
        public unsafe void AWarmDestinationAppliesTransferredOwedPulsesOnImmediateConsumerUpdate(bool copy)
        {
            using var plain = new PureWorld(1, _first, false);
            using var control = new PureWorld(1, _first, true);
            using var source = new PureWorld(1, _first, true);
            using var destination = new PureWorld(0, _first, true);
            destination.Step(true);
            destination.Step(true);
            destination.Entities.CompleteAllTrackedJobs();
            using (var libraries = destination.Entities.CreateEntityQuery(typeof(TimelineLibrary)))
            {
                var dstIndex = libraries.GetSingleton<TimelineLibrary>().Kinds;
                Assert.IsFalse(dstIndex.NeedsBufferScan(dstIndex.KindOf(StatChangeKind.Id)));
            }
            foreach (var game in new[] { plain, control, source })
            {
                game.Start(0, PureControls.Loop, 9);
                for (var step = 0; step < 3; step++) game.Step(true);
                game.Step(true, true, runKinds: false);
            }
            Assert.AreEqual(1, source.DenseRows());
            Entity transferred;
            if (copy)
            {
                using var originals = new NativeArray<Entity>(source.Rows, Allocator.Temp);
                using var copies = new NativeArray<Entity>(1, Allocator.Temp);
                TimelineTicks.CopyEntitiesFrom(destination.Entities, source.Entities, originals, copies);
                transferred = copies[0];
            }
            else
            {
                using var rows = source.Entities.CreateEntityQuery(typeof(Playback));
                TimelineTicks.MoveEntitiesFrom(destination.Entities, out var moved, source.Entities, rows);
                using var movedRows = moved;
                transferred = MovedRow(destination, movedRows);
            }
            foreach (var game in new[] { plain, control, destination })
                game.MovementHandle.Update(game.World.Unmanaged);
            if (copy) source.MovementHandle.Update(source.World.Unmanaged);
            var expectedImmediate = Describe(plain, plain.Rows[0]);
            Assert.AreEqual(3, destination.Entities.GetComponentData<Movement_StaminaData>(transferred).Value.Value);
            Assert.AreEqual(expectedImmediate, Describe(control, control.Rows[0]));
            Assert.AreEqual(expectedImmediate, Describe(destination, transferred));
            if (copy) Assert.AreEqual(expectedImmediate, Describe(source, source.Rows[0]));
            for (var step = 0; step < 6; step++)
            {
                plain.Step(true);
                control.Step(true);
                destination.Step(true);
                if (copy) source.Step(true);
                var expected = Describe(plain, plain.Rows[0]);
                Assert.AreEqual(expected, Describe(control, control.Rows[0]), "control, step " + step);
                Assert.AreEqual(expected, Describe(destination, transferred), "destination, step " + step);
                if (copy) Assert.AreEqual(expected, Describe(source, source.Rows[0]), "source, step " + step);
            }
        }

        [Test]
        public unsafe void SettleForTransferOnAWarmWorldAppliesOwedPulsesOnNextConsumerUpdate()
        {
            using var plain = new PureWorld(1, _first, false);
            using var control = new PureWorld(1, _first, true);
            using var source = new PureWorld(1, _first, true);
            foreach (var game in new[] { plain, control, source })
            {
                game.Start(0, PureControls.Loop, 9);
                for (var step = 0; step < 3; step++) game.Step(true);
            }
            source.Entities.CompleteAllTrackedJobs();
            using (var libraries = source.Entities.CreateEntityQuery(typeof(TimelineLibrary)))
            {
                var srcIndex = libraries.GetSingleton<TimelineLibrary>().Kinds;
                Assert.IsFalse(srcIndex.NeedsBufferScan(srcIndex.KindOf(StatChangeKind.Id)));
            }
            foreach (var game in new[] { plain, control, source })
                game.Step(true, true, runKinds: false);
            using (var rows = new NativeArray<Entity>(source.Rows, Allocator.Temp))
                TimelineTicks.SettleForTransfer(source.Entities, rows);
            Assert.AreEqual(0, source.DenseRows());
            foreach (var game in new[] { plain, control, source })
                game.MovementHandle.Update(game.World.Unmanaged);
            Assert.AreEqual(3, source.Entities.GetComponentData<Movement_StaminaData>(source.Rows[0]).Value.Value);
            Assert.AreEqual("", FirstDifference(source, plain, 0));
            Assert.AreEqual("", FirstDifference(source, control, 0));
            for (var step = 0; step < 6; step++)
            {
                plain.Step(true);
                control.Step(true);
                source.Step(true);
                Assert.AreEqual("", FirstDifference(source, plain, step + 1));
                Assert.AreEqual("", FirstDifference(source, control, step + 1));
            }
        }

        [TestCase(false, 0)]
        [TestCase(true, 0)]
        [TestCase(false, 1)]
        [TestCase(true, 1)]
        [TestCase(false, 2)]
        [TestCase(true, 2)]
        public unsafe void ATransferWithAQueuedRequestHandlesOwedPulsesLikePlain(bool copy, int variant)
        {
            using var plain = new PureWorld(1, _first, false);
            using var control = new PureWorld(1, _first, true);
            using var source = new PureWorld(1, _first, true);
            using var destination = new PureWorld(0, _first, true);
            destination.Step(true);
            destination.Step(true);
            using (var srcLib = source.Entities.CreateEntityQuery(typeof(TimelineLibrary)))
            using (var dstLib = destination.Entities.CreateEntityQuery(typeof(TimelineLibrary)))
                Assert.AreNotEqual(srcLib.GetSingleton<TimelineLibrary>().Generation, dstLib.GetSingleton<TimelineLibrary>().Generation);
            foreach (var game in new[] { plain, control, source })
            {
                game.Start(0, PureControls.Loop, 9);
                for (var step = 0; step < 3; step++) game.Step(true);
                game.Step(true, true, runKinds: false);
                if (variant == 0) game.Request(0, global::Tl.RequestOp.Start, PureControls.Walk, 0);
                else if (variant == 1) game.Request(0, global::Tl.RequestOp.Seek, PureControls.Loop, 5);
                else game.Request(0, global::Tl.RequestOp.Reset, 0, 0);
            }
            Entity transferred;
            if (copy)
            {
                using var originals = new NativeArray<Entity>(source.Rows, Allocator.Temp);
                using var copies = new NativeArray<Entity>(1, Allocator.Temp);
                TimelineTicks.CopyEntitiesFrom(destination.Entities, source.Entities, originals, copies);
                transferred = copies[0];
            }
            else
            {
                using var rows = source.Entities.CreateEntityQuery(typeof(Playback));
                TimelineTicks.MoveEntitiesFrom(destination.Entities, out var moved, source.Entities, rows);
                using var movedRows = moved;
                transferred = MovedRow(destination, movedRows);
            }
            for (var step = 0; step < 6; step++)
            {
                plain.Step(true);
                control.Step(true);
                destination.Step(true);
                if (copy) source.Step(true);
                var expected = Describe(plain, plain.Rows[0]);
                if (step == 0)
                    Assert.AreEqual(variant == 0 ? 3 : 0, destination.Entities.GetComponentData<Movement_StaminaData>(transferred).Value.Value);
                Assert.AreEqual(expected, Describe(control, control.Rows[0]), "control, step " + step);
                Assert.AreEqual(expected, Describe(destination, transferred), "destination, step " + step);
                if (copy) Assert.AreEqual(expected, Describe(source, source.Rows[0]), "source, step " + step);
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void LeavingChunksKeepUnchangedPlaybackAndHorizonVersionsAcrossTicks(bool prefab)
        {
            using var world = new PureWorld(1, _first, null, false, PureRows.Glide, true);
            var entities = world.Entities;
            var leaveTag = prefab ? ComponentType.ReadWrite<Prefab>() : ComponentType.ReadWrite<Disabled>();
            var untouched = entities.CreateEntity(typeof(Playback), typeof(TimelineHorizon), leaveTag);
            entities.CompleteAllTrackedJobs();
            var pbHandle = entities.GetBufferTypeHandle<Playback>(true);
            var hzHandle = entities.GetComponentTypeHandle<TimelineHorizon>(true);
            var untouchedChunk = entities.GetChunk(untouched);
            var untouchedPbVer = untouchedChunk.GetChangeVersion(ref pbHandle);
            var untouchedHzVer = untouchedChunk.GetChangeVersion(ref hzHandle);

            for (var step = 0; step < 8; step++)
            {
                if (step == 3) world.Start(0, PureControls.Walk, 0);
                world.Step(true);
            }
            Assert.AreEqual(1, world.DenseRows());
            entities.AddComponent(world.Rows[0], leaveTag);
            world.Step(true);
            entities.CompleteAllTrackedJobs();
            Assert.AreEqual(0, world.DenseRows());
            Assert.AreEqual(0, entities.GetComponentData<TimelineHorizon>(world.Rows[0]).Steps);
            var settledChunk = entities.GetChunk(world.Rows[0]);
            var settledPbVer = settledChunk.GetChangeVersion(ref pbHandle);
            var settledHzVer = settledChunk.GetChangeVersion(ref hzHandle);

            for (var step = 0; step < 10; step++) world.Step(true);
            entities.CompleteAllTrackedJobs();
            Assert.AreEqual(untouchedPbVer, untouchedChunk.GetChangeVersion(ref pbHandle));
            Assert.AreEqual(untouchedHzVer, untouchedChunk.GetChangeVersion(ref hzHandle));
            Assert.AreEqual(settledPbVer, settledChunk.GetChangeVersion(ref pbHandle));
            Assert.AreEqual(settledHzVer, settledChunk.GetChangeVersion(ref hzHandle));
        }

        [TestCase(false)]
        [TestCase(true)]
        public unsafe void DenseRowsLosingPlayingOrRequestLeaveTheDensePath(bool removePlaying)
        {
            using var plain = new PureWorld(1, _first, false);
            using var dense = new PureWorld(1, _first, true);
            foreach (var game in new[] { plain, dense })
            {
                for (var step = 0; step < 8; step++)
                {
                    if (step == 3) game.Start(0, PureControls.Walk, 0);
                    game.Step(true);
                }
            }
            Assert.AreEqual(1, dense.DenseRows());
            var frozen = default(global::Tl.Playback);
            Assert.AreEqual(1, TimelineTicks.Read(plain.Entities, plain.Rows[0], &frozen, 1));
            var removedType = removePlaying ? ComponentType.ReadWrite<TimelinePlaying>() : ComponentType.ReadWrite<TimelineRequest>();
            foreach (var game in new[] { plain, dense }) game.Entities.RemoveComponent(game.Rows[0], removedType);

            var expected = default(global::Tl.Playback);
            var actual = default(global::Tl.Playback);
            for (var step = 0; step < 10; step++)
            {
                plain.Step(true);
                dense.Step(true);
                Assert.AreEqual(0, dense.DenseRows());
                Assert.AreEqual(1, TimelineTicks.Read(plain.Entities, plain.Rows[0], &expected, 1));
                Assert.AreEqual(1, TimelineTicks.Read(dense.Entities, dense.Rows[0], &actual, 1));
                Assert.AreEqual(frozen.Tick, actual.Tick, "step " + step);
                Assert.AreEqual(expected, actual, "step " + step);
                Assert.AreEqual(Describe(plain, plain.Rows[0]), Describe(dense, dense.Rows[0]), "describe step " + step);
            }

            foreach (var game in new[] { plain, dense }) game.Entities.AddComponent(game.Rows[0], removedType);
            for (var step = 0; step < 10; step++)
            {
                plain.Step(true);
                dense.Step(true);
                Assert.AreEqual("", FirstDifference(dense, plain, 10 + step));
            }
        }

        static int Health(PureWorld world, int row) => world.Entities.GetComponentData<Vitals_HealthData>(world.Rows[row]).Value.Value;

        static float X(PureWorld world, int row) => world.Entities.GetComponentData<Movement_MotionData>(world.Rows[row]).Value.X;
    }
}
