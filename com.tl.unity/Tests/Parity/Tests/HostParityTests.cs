using System;
using System.Text;
using NUnit.Framework;
using ParityGame;
using ParityPack;
using Tl.Unity;
using Unity.Entities;

namespace ParityTests
{
    public class HostParityTests
    {
        const int Rows = 4;

        static string Hex(Screen screen)
        {
            var text = new StringBuilder();
            foreach (var value in new[] { screen.Caption, screen.Mood, screen.Reel })
                foreach (var b in BitConverter.GetBytes(value))
                    text.Append(b.ToString("X2"));
            return text.ToString();
        }

        [Test]
        public void TheIdleKindStaysInThePackAndTheGameAssemblyOnlyFeedsIt()
        {
            var pack = typeof(Caption).Assembly;
            var game = typeof(LineTrack).Assembly;
            Assert.IsNotNull(pack.GetType("Tl.Generated.TlAuto_Tl_Unity_ParityPack_Jobs"));
            Assert.IsNotNull(game.GetType("Tl.Generated.TlAuto_Tl_Unity_ParityGame_Feeds"));
            Assert.IsNull(game.GetType("Tl.Generated.TlAuto_Tl_Unity_ParityGame_Jobs"));
            Assert.IsTrue(typeof(IComponentData).IsAssignableFrom(typeof(Screen)));
        }

        sealed class Rig : IDisposable
        {
            public TlLibrary Library;
            public World World;
            public EntityManager Entities;
            public SystemHandle Tick, Feed, Apply;
            public Entity[] Rows = new Entity[Rows_];
            const int Rows_ = HostParityTests.Rows;

            public Rig()
            {
                Library = TlLibrary.FromBytes(ParityFixtureData.Library());
                World = new World("TlParity");
                Entities = World.EntityManager;
                Library.Publish(Entities);
                Tick = World.CreateSystem<TimelineKindTickSystem>();
                Feed = World.CreateSystem(typeof(TlFeedSystem<>).MakeGenericType(typeof(LineTrack).Assembly.GetType("Tl.Generated.TlAuto_Tl_Unity_ParityGame_Feeds", true)));
                Apply = World.CreateSystem(typeof(TlKindSystem<>).MakeGenericType(typeof(Caption).Assembly.GetType("Tl.Generated.TlAuto_Tl_Unity_ParityPack_Jobs", true)));
                for (var e = 0; e < Rows_; e++)
                {
                    var types = new System.Collections.Generic.List<ComponentType> { typeof(Playback), typeof(TimelineRequest), typeof(TimelinePlaying), typeof(Screen), typeof(Score), typeof(Stage) };
                    types.AddRange(CaptionKind.Types);
                    types.AddRange(MoodKind.Types);
                    types.AddRange(ReelKind.Types);
                    types.AddRange(ScorePulseKind.Types);
                    Rows[e] = Entities.CreateEntity(types.ToArray());
                    Entities.SetComponentEnabled<TimelinePlaying>(Rows[e], false);
                    CaptionKind.Init(Entities, Rows[e]);
                    MoodKind.Init(Entities, Rows[e]);
                    ReelKind.Init(Entities, Rows[e]);
                    ScorePulseKind.Init(Entities, Rows[e]);
                    Entities.SetComponentData(Rows[e], new Stage { Offset = e * 100 });
                }
            }

            public void Step(bool dispatch = true)
            {
                Tick.Update(World.Unmanaged);
                if (dispatch)
                {
                    Feed.Update(World.Unmanaged);
                    Apply.Update(World.Unmanaged);
                }
                Entities.CompleteAllTrackedJobs();
            }

            public void Dispose()
            {
                World.Dispose();
                Library.Dispose();
            }
        }

        [TestCase(0, 13)]
        [TestCase(1, 19)]
        [TestCase(2, -23)]
        [TestCase(3, 19)]
        public void DeferredPulseResultsMatchImmediateDispatchAndDotNet(int scenario, int expected)
        {
            foreach (var defer in new[] { false, true })
            {
                using var rig = new Rig();
                var row = rig.Rows[0];
                void Request(TimelineRequest request) => rig.Entities.GetBuffer<TimelineRequest>(row).Add(request);
                if (scenario == 2)
                {
                    Request(TimelineRequest.Start(0, 7, 4));
                    rig.Step();
                    Request(TimelineRequest.Reverse(0, 7, true));
                    rig.Step();
                    Request(TimelineRequest.Stop(0, 7));
                    rig.Step(!defer);
                    using var step = rig.Entities.CreateEntityQuery(typeof(TimelineStep));
                    step.SetSingleton(new TimelineStep { Forward = false });
                }
                else
                {
                    Request(TimelineRequest.Start(0, 6));
                    rig.Step();
                    Request(TimelineRequest.SetSpeed(0, 6, 32));
                    rig.Step(!defer);
                    Request(TimelineRequest.SetSpeed(0, 6, 16));
                    if (scenario is 1 or 3) rig.Step(!defer);
                    if (scenario == 1) rig.Step(!defer);
                }
                rig.Step();
                Assert.AreEqual(expected, rig.Entities.GetComponentData<Score>(row).Value, "defer = " + defer);
            }
        }

        [Test]
        public unsafe void AForeignPulseKeepsItsPublishedValueWhenItsFeederRunsAgain()
        {
            using var rig = new Rig();
            using var replacement = TlLibrary.FromBytes(ParityFixtureData.Library());
            var row = rig.Rows[0];
            rig.Entities.GetBuffer<TimelineRequest>(row).Add(TimelineRequest.Start(0, 6));
            rig.Step();
            rig.Entities.GetBuffer<TimelineRequest>(row).Add(TimelineRequest.SetSpeed(0, 6, 32));
            rig.Step(false);
            var entries = rig.Entities.GetBuffer<ScorePulseEntry>(row, true);
            Assert.AreEqual(1, entries.Length);
            var admitted = entries[0];
            Assert.AreNotEqual(0, admitted.Reserved);
            Assert.AreEqual((global::Tl.KindEntryFlags)0, admitted.Flags & global::Tl.KindEntryFlags.Ready);
            var index = rig.Library.Component.Kinds;
            var kind = index.KindOf(ScorePulseKind.Id);
            var provenance = new KindEntrySides(rig.Entities.GetBuffer<KindEntryProvenance>(row, true), kind);
            var tick = provenance.Read(0, (global::Tl.KindEntry*)entries.GetUnsafeReadOnlyPtr(), index.FiringOffset(kind)).Tick;
            var window = replacement.Component.Kinds.StepInWindow(admitted.Timeline, admitted.Step, tick);
            Assert.IsTrue(window != null);
            var clip = (BatchClip*)((byte*)window->FrameRow + sizeof(global::Tl.TlNoSettings<BatchClip>));
            Assert.AreEqual(13, clip->Value);
            clip->Value = 61;

            replacement.Publish(rig.Entities);
            Assert.AreEqual(global::Tl.KindEntryFlags.Ready, rig.Entities.GetBuffer<ScorePulseEntry>(row, true)[0].Flags & global::Tl.KindEntryFlags.Ready);
            rig.Feed.Update(rig.World.Unmanaged);
            rig.Feed.Update(rig.World.Unmanaged);
            rig.Apply.Update(rig.World.Unmanaged);

            Assert.AreEqual(13, rig.Entities.GetComponentData<Score>(row).Value);
            Assert.AreEqual(0, rig.Entities.GetBuffer<ScorePulseEntry>(row, true).Length);
        }

        [Test]
        public void ColumnBytesEveryTickEqualTheDotNetFixtureIncludingIdleAcrossAssembliesAndTheRewind()
        {
            var script = ParityFixtureData.Script().Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
            var expected = ParityFixtureData.Expected().Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
            Assert.AreEqual(script.Length, expected.Length);
            using var rig = new Rig();
            var entities = rig.Entities;
            var step = entities.CreateEntityQuery(typeof(TimelineStep));
            var forwardNow = true;
            var first = -1;
            for (var t = 0; t < script.Length && first < 0; t++)
            {
                var parts = script[t].Trim().Split(';');
                var forward = parts[0] == "1";
                if (forward != forwardNow)
                {
                    step.SetSingleton(new TimelineStep { Forward = forward });
                    forwardNow = forward;
                }
                if (parts.Length > 1 && parts[1].Length > 0)
                    foreach (var command in parts[1].Split(','))
                    {
                        var c = command.Split(':');
                        var requests = entities.GetBuffer<TimelineRequest>(rig.Rows[int.Parse(c[0])]);
                        if (c[1] == "S") requests.Add(TimelineRequest.Start(0, ushort.Parse(c[2]), 0));
                        else if (c[1] == "P") requests.Add(TimelineRequest.Stop(0, ushort.Parse(c[2])));
                        else requests.Add(TimelineRequest.StopAll(0));
                    }
                rig.Step();
                var actual = new StringBuilder();
                for (var e = 0; e < Rows; e++) actual.Append(Hex(entities.GetComponentData<Screen>(rig.Rows[e])));
                if (actual.ToString() != expected[t].Trim()) first = t;
            }
            Assert.AreEqual(-1, first, "column bytes first differ from the .NET fixture at tick " + first);
        }

        [Test]
        public void AResetRowDropsItsPlaybacksAndTheNextStartIsClean()
        {
            using var rig = new Rig();
            var entities = rig.Entities;
            var row = rig.Rows[0];
            entities.GetBuffer<TimelineRequest>(row).Add(TimelineRequest.Start(0, 4, 0));
            for (var i = 0; i < 6; i++) rig.Step();
            Assert.AreEqual(21, entities.GetComponentData<Screen>(row).Caption);
            var requests = entities.GetBuffer<TimelineRequest>(row);
            requests.Add(TimelineRequest.Reset(0));
            requests.Add(TimelineRequest.Start(0, 3, 0));
            rig.Step();
            var live = 0;
            foreach (var playback in entities.GetBuffer<Playback>(row))
            {
                if (playback.Timeline == 4) Assert.Fail("the old occupant's playback survived Reset");
                if (playback.Timeline == 3) live++;
            }
            Assert.AreEqual(1, live);
            Assert.AreEqual(-1, entities.GetComponentData<Screen>(row).Caption);
            Assert.AreEqual(0, entities.GetComponentData<Screen>(row).Mood);
        }
    }
}
