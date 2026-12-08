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
                var least = control == PureControl.Rates ? dotNet / 2 : Math.Max(PureControls.Rows * steps / 10, dotNet / 2);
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

        [Test]
        public unsafe void RecreatingTheTickSystemKeepsDenseTicksAcrossANextReturn()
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
        public unsafe void DenseTransfersUseTheSourceClockIncludingPrefabsAtPublish(bool prefab)
        {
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
                control.HotSwapLibrary(false);
                destination.HotSwapLibrary(false);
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
                Assert.AreEqual(prefab && step > 0 ? 3 + step : 4 + step, actual.Tick);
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
        public void PendingPulseEntriesKeepAnEligibleRowOnTheExplicitPath()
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

            Assert.AreEqual(0, pending.DenseRows());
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
