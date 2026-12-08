using NUnit.Framework;
using Tl.Unity;
using Unity.Entities;

namespace KindPure
{
    [TestFixture]
    public class DenseDeliveryEnableTests
    {
        [TestCase(false, true)]
        [TestCase(true, true)]
        [TestCase(false, false)]
        [TestCase(true, false)]
        public unsafe void DensePulseUsesEnableAtDeliveryNotAtPublication(bool publish, bool enabledAtDelivery)
        {
            using var world = new PureWorld(1, PureControls.Library(false), PureControls.Library(true), false, PureRows.Eager, true);
            var manager = world.Entities;
            var row = world.Rows[0];
            world.Start(0, PureControls.Loop, 9);
            for (var i = 0; i < 3; i++) world.Step(true);
            manager.CompleteAllTrackedJobs();
            Assert.AreEqual(1, world.DenseRows());
            var slot = default(global::Tl.Playback);
            Assert.AreEqual(1, TimelineTicks.Read(manager, row, &slot, 1));
            Assert.AreEqual(11, slot.Tick);
            Assert.IsTrue(manager.IsComponentEnabled<StatChangeEnabled>(row));

            world.Step(true, true, runKinds: false);
            manager.CompleteAllTrackedJobs();
            Assert.AreEqual(1, TimelineTicks.Read(manager, row, &slot, 1));
            Assert.AreEqual(PureControls.Loop, slot.Timeline);
            Assert.AreEqual(12, slot.Tick);
            Assert.AreEqual(1, world.DenseRows());
            Assert.AreEqual(0, Stamina());
            Assert.AreEqual(0, manager.GetBuffer<StatChangeEntry>(row, true).Length);
            using var library = manager.CreateEntityQuery(typeof(TimelineLibrary));
            var before = library.GetSingleton<TimelineLibrary>();
            var kinds = before.Kinds;
            var stat = kinds.KindOf(StatChangeKind.Id);
            Assert.That(stat, Is.InRange(0, kinds.KindCount - 1));
            Assert.IsTrue(kinds.PulseLanes != null && kinds.ThreadCount > 0);
            for (var thread = 0; thread < kinds.ThreadCount; thread++)
                Assert.AreEqual(0, kinds.PulseLanes[stat * kinds.ThreadCount + thread].Count);

            manager.SetComponentEnabled<StatChangeEnabled>(row, false);
            if (publish) world.HotSwapLibrary(false);
            var after = library.GetSingleton<TimelineLibrary>();
            Assert.AreEqual(before.Kinds.Stamp, after.Kinds.Stamp);
            Assert.AreEqual(publish, before.Generation != after.Generation);
            if (enabledAtDelivery) manager.SetComponentEnabled<StatChangeEnabled>(row, true);
            Assert.AreEqual(enabledAtDelivery, manager.IsComponentEnabled<StatChangeEnabled>(row));

            var expected = enabledAtDelivery ? 3 : 0;
            for (var update = 0; update < 2; update++)
            {
                world.MovementHandle.Update(world.World.Unmanaged);
                manager.CompleteAllTrackedJobs();
                Assert.AreEqual(expected, Stamina(), "fused update " + update);
            }
            if (!enabledAtDelivery)
            {
                Assert.AreEqual(0, manager.GetBuffer<StatChangeEntry>(row, true).Length);
                manager.SetComponentEnabled<StatChangeEnabled>(row, true);
                world.MovementHandle.Update(world.World.Unmanaged);
                manager.CompleteAllTrackedJobs();
                Assert.AreEqual(0, Stamina(), "re-enabled after delivery");
            }
            world.Step(true);
            manager.CompleteAllTrackedJobs();
            Assert.AreEqual(expected, Stamina(), "next tick");

            int Stamina() => manager.GetComponentData<Movement_StaminaData>(row).Value.Value;
        }
    }
}
