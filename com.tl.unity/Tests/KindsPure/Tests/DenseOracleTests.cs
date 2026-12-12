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

    [TestFixture]
    public class DenseOracleTests
    {
        const int MixedDenseRowStepFloor = 839;
        byte[] _first;
        byte[] _second;
        byte[] _shapeFirst;
        byte[] _shapeSecond;

        [OneTimeSetUp]
        public void BakeBothControlLibrariesOnce()
        {
            _first = PureControls.Library(false);
            _second = PureControls.Library(true);
            _shapeFirst = PureShapeBench.Library(PureShapeBench.LiveTracks);
            _shapeSecond = PureShapeBench.Library(PureShapeBench.LiveTracks - 1);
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
                    if (p.Timeline != q.Timeline || p.Tick != q.Tick || p.Channel != q.Channel || p.Flags != q.Flags || p.Rate != q.Rate || p.Phase != q.Phase)
                        return at + "slot " + i + " dense " + Slot(in p, p.Tick) + ", explicit " + Slot(in q, q.Tick);
                }
            }
            return "";
        }

        [TestCase(PromotionMotion.Returned, 28)]
        [TestCase(PromotionMotion.Parked, 20)]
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
        public void TheFirstOrdinaryStepAfterBeginCanCertifyTheRow(PureRows rows)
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
            Assert.AreEqual(0, dense.DenseRows());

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
                if (step == 5 || step == 10 || step == 13 || step == 16)
                {
                    var count = TimelineTicks.Read(dense.Entities, dense.Rows[0], slots, 5);
                    Assert.AreEqual(step == 10 ? 2 : 1, slots[0].Timeline);
                    if (step == 5) Assert.AreEqual(3, slots[0].Tick);
                    if (step == 13) Assert.AreEqual(7, slots[0].Tick);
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
                for (uint key = 2; key <= 5; key++) requests.Add(TimelineRequest.Start(0, 1, 5, key));
                for (var i = 0; i < 3; i++) world.Step(false);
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
                Assert.AreEqual(disableAtCrossing && world == dense, world.IsDense);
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
                for (uint key = 2; key <= 5; key++) requests.Add(TimelineRequest.Start(0, 1, 5, key));
                world.Entities.GetBuffer<TimelineRequest>(warmRow).Add(TimelineRequest.Start(0, 1, 0, 10));
                for (var i = 0; i < 3; i++) world.Step(false);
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
                    index.Dense->Dispatch.WalkedLanes = walked ? 0ul : index.Dense->Lanes;
                    libraries.SetSingleton(fixtureLibrary);
                    Assert.IsTrue(snapshotter.Restore(world.Entities, in snapshot, registry), filename);
                    libraries.SetSingleton(runtimeLibrary);
                    Assert.AreEqual(expectedHealth, world.Health);
                    Assert.AreEqual(expectedHealth, world.ObservedHealth);
                    Assert.AreNotEqual(0ul, index.Dense->Lanes);
                    Assert.AreEqual(walked ? index.Dense->Lanes : 0ul, index.Dense->Dispatch.WalkedLanes);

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

        [TestCase(6)]
        [TestCase(7)]
        public unsafe void SnapshotRoundTripsAndReplaysPendingPulseLanesBitExactly(int format)
        {
            const uint key = 0x73355a61u;
            using var world = WarmHitAtTick3(KindPureDispatch.DispatchWorld.Library(), true, key: key);
            world.Schedule(1ul);
            Assert.AreEqual(100, world.Health);
            var index = world.LibrarySingleton.Kinds;
            var damage = index.KindOf(KindPureDispatch.DamageKind.Id);
            Assert.AreEqual(1, CountPendingHits(in index, damage));

            var snapshotter = default(TimelineSnapshotter);
            var pending = TimelineSnapshot.Create(Allocator.Persistent);
            var replayed = TimelineSnapshot.Create(Allocator.Persistent);
            try
            {
                Assert.IsTrue(snapshotter.Capture(world.Entities, ref pending));
                var pendingBytes = pending.Data.AsArray().ToArray();
                Assert.AreEqual(7, System.BitConverter.ToUInt16(pendingBytes, sizeof(uint)));
                var sides = world.Entities.GetBuffer<PlaybackSideState>(world.Row, true);
                Assert.AreEqual(1, sides.Length);
                Assert.AreEqual(key, sides[0].InstanceKey);
                if (format == 6) WriteReleasedFormatSix(ref pending, key, sides[0]);
                ReplaySkippedDamage(world, in index, damage);
                Assert.IsTrue(snapshotter.Capture(world.Entities, ref replayed));
                var replayedBytes = replayed.Data.AsArray().ToArray();

                Assert.IsTrue(snapshotter.Restore(world.Entities, in pending));
                Assert.AreEqual(100, world.Health);
                Assert.AreEqual(1, CountPendingHits(in index, damage));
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
            for (var i = 0; i < 3; i++) world.Step(false);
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
        public void DenseRowsMatchExplicitRowsUnderARandomScriptWithRewindsReloadAndSkippedVitals([Values] PureRows rows, [Values(4, 7, 24)] int slots)
        {
            const int Rows = 48;
            const int Steps = 600;
            const int Calm = 9;
            var wideRows = slots > 16;
            var timelines = wideRows ? 40 : 5;
            using var dense = new PureWorld(Rows, wideRows ? _shapeFirst : _first, wideRows ? _shapeSecond : _second, false, rows, true);
            using var plain = new PureWorld(Rows, wideRows ? _shapeFirst : _first, wideRows ? _shapeSecond : _second, false, rows, false);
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
                for (var r = 0; r < Rows; r++)
                {
                    if (Next(ref rng) % Calm != 0) continue;
                    RandomControl(both, r, Next(ref rng), timelines);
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
            var expectedTicks = new[] { 5, 4, 3, 2, 1, 0, 19, 18 };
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
                Assert.AreEqual(step < 6 ? PureControls.Walk : PureControls.Arc, actual.Timeline);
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
            Assert.AreEqual(0, dense.DenseRows());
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

            for (var i = 0; i < 3; i++) dense.Step(false);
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
