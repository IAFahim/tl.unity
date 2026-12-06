using NUnit.Framework;
using Unity.Entities;

namespace KindGame
{
    [TestFixture]
    public class KindHashTests
    {
        public struct SplitMarker : IComponentData
        {
        }

        static bool Plays(KindWorld game, int row, ushort timeline) => System.Array.Exists(game.Slots(row), slot => slot.Timeline == timeline);

        [Test]
        public void SixHundredStepKindScriptHashesLikeDotNet()
        {
            using (var scan = new LogScan())
            using (var game = new KindWorld(KindScript.Rows))
            {
                var hash = KindScript.Play(game, KindScript.Steps);
                Assert.AreEqual("", scan.Report(), "warnings or errors logged during the steps");
                Assert.AreEqual(KindScript.Pinned, hash);
                Assert.AreEqual(0, game.Tick.DroppedPulses);
                Assert.AreEqual(0, game.Tick.DroppedStarts);
            }
        }

        [Test]
        public void OneWorkerAndEveryWorkerGiveTheSameHashAcrossChunks()
        {
            const int rows = 320;
            var workers = Unity.Jobs.LowLevel.Unsafe.JobsUtility.JobWorkerCount;
            if (Unity.Jobs.LowLevel.Unsafe.JobsUtility.JobWorkerMaximumCount < 2)
                Assert.Inconclusive("this machine has one job worker");
            try
            {
                var one = new ulong[2];
                var every = new ulong[2];
                for (var pass = 0; pass < 2; pass++)
                {
                    Unity.Jobs.LowLevel.Unsafe.JobsUtility.JobWorkerCount = pass == 0 ? 1 : Unity.Jobs.LowLevel.Unsafe.JobsUtility.JobWorkerMaximumCount;
                    var hashes = pass == 0 ? one : every;
                    using (var game = new KindWorld(rows))
                    {
                        Assert.IsFalse(game.Entities.GetChunk(game.Rows[0]).Equals(game.Entities.GetChunk(game.Rows[rows - 1])), "the rows fit one chunk");
                        hashes[0] = KindScript.Play(game, 300, rows);
                        Assert.AreEqual(0, game.Tick.DroppedStarts);
                    }
                    using (var game = new KindWorld(rows, true))
                    {
                        game.AimEachRowAtTheNext();
                        hashes[1] = KindScript.PlayCross(game, 300, rows);
                    }
                }
                Assert.AreEqual(one[0], every[0], "kind script");
                Assert.AreEqual(one[1], every[1], "cross script");
            }
            finally
            {
                Unity.Jobs.LowLevel.Unsafe.JobsUtility.JobWorkerCount = workers;
            }
        }

        [Test]
        public void EventScriptRaisesTheSameCuesAsThePlainHost()
        {
            using (var scan = new LogScan())
            using (var game = new KindWorld(KindScript.Rows, true))
            {
                var hash = KindScript.PlayEvents(game, KindScript.Steps);
                Assert.AreEqual("", scan.Report(), "warnings or errors logged during the steps");
                Assert.AreEqual(KindScript.EventsPinned, hash);
                Assert.AreEqual(0, game.Tick.DroppedStarts);
            }
        }

        [Test]
        public void EventsHashIsIndependentOfChunkPartitioning()
        {
            using var unsplit = new KindWorld(KindScript.Rows, true);
            using var split = new KindWorld(KindScript.Rows, true);
            var originalChunk = unsplit.Entities.GetChunk(unsplit.Rows[0]);
            for (var row = 1; row < KindScript.Rows; row++)
                Assert.AreEqual(originalChunk, unsplit.Entities.GetChunk(unsplit.Rows[row]));

            split.Entities.AddComponent<SplitMarker>(split.Rows[2]);
            split.Entities.AddComponent<SplitMarker>(split.Rows[3]);
            var untagged = split.Entities.GetChunk(split.Rows[0]);
            var tagged = split.Entities.GetChunk(split.Rows[2]);
            Assert.AreEqual(untagged, split.Entities.GetChunk(split.Rows[1]));
            Assert.AreEqual(tagged, split.Entities.GetChunk(split.Rows[3]));
            Assert.AreNotEqual(untagged.Archetype, tagged.Archetype);

            var expected = KindScript.PlayEvents(unsplit, KindScript.Steps);
            Assert.AreEqual(KindScript.EventsPinned, expected);
            Assert.AreEqual(expected, KindScript.PlayEvents(split, KindScript.Steps));
            Assert.AreEqual(0, split.Tick.DroppedPulses);
            Assert.AreEqual(0, split.Tick.DroppedStarts);
        }

        [Test]
        public void CrossScriptStompsTheAimedRowLikeThePlainHost()
        {
            using (var scan = new LogScan())
            using (var game = new KindWorld(KindScript.Rows, true))
            {
                game.AimEachRowAtTheNext();
                var hash = KindScript.PlayCross(game, KindScript.Steps);
                Assert.AreEqual("", scan.Report(), "warnings or errors logged during the steps");
                Assert.AreEqual(KindScript.CrossPinned, hash);
                Assert.AreEqual(0, game.Tick.DroppedStarts);
            }
        }

        [Test]
        public void CrossScriptOnRowsSpawnedWithoutKindsHashesLikeThePlainHost()
        {
            using (var scan = new LogScan())
            using (var game = KindWorld.WithoutKinds(KindScript.Rows, true))
            {
                var before = Bytes(game);
                game.AimEachRowAtTheNext();
                var hash = KindScript.PlayCross(game, KindScript.Steps);
                Assert.AreEqual("", scan.Report(), "warnings or errors logged during the steps");
                Assert.AreEqual(KindScript.CrossPinned, hash);
                Assert.AreEqual(0, game.Tick.DroppedStarts);
                TestContext.WriteLine("bytes per entity in its chunk: " + before + " spawned without kinds, " + Bytes(game) + " after the script");
            }
        }

        static int Bytes(KindWorld game)
        {
            var most = 0;
            foreach (var row in game.Rows)
                most = System.Math.Max(most, 16 * 1024 / System.Math.Max(1, game.Entities.GetChunk(row).Capacity));
            return most;
        }

        [Test]
        public void AWhistleOnOneRowStartsAStompOnTheRowItAimsAtWhichHitsTwoTicksLater()
        {
            using (var game = new KindWorld(3, true))
            {
                game.AimEachRowAtTheNext();
                game.Start(1, Timelines.Whistle);
                game.Step();
                Assert.AreEqual(1, game.Cues(1).Length);
                Assert.IsFalse(Plays(game, 2, Timelines.Stomp));
                game.Step();
                Assert.IsTrue(Plays(game, 2, Timelines.Stomp));
                game.Step();
                Assert.AreEqual(1000, game.Health(2));
                game.Step();
                Assert.AreEqual(975, game.Health(2));
                Assert.AreEqual(1000, game.Health(0));
                Assert.AreEqual(1000, game.Health(1));
                Assert.IsFalse(Plays(game, 0, Timelines.Stomp));
            }
        }

        [Test]
        public void AWhistleRaisesOneCueOnTheStepItStarts()
        {
            using (var game = new KindWorld(3, true))
            {
                game.Start(1, Timelines.Whistle);
                game.Step();
                Assert.AreEqual(1, game.Cues(1).Length);
                Assert.AreEqual(7, game.Cues(1)[0].Record.Value.Voice);
                Assert.AreEqual(0, game.Cues(0).Length);
                game.Step();
                Assert.AreEqual(0, game.Cues(1).Length);
            }
        }
    }
}
