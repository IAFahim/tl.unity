using System;
using KindGame;
using KindPure;
using ParityTests;
using Unity.Entities;
using Unity.Jobs.LowLevel.Unsafe;

namespace TlPhone
{
    public sealed class HashChecks
    {
        const string File = "hash.txt";
        int _passed;
        int _failed;

        sealed class SameRequestsToBothWorlds : IPureRequests
        {
            public PureWorld Tested;
            public PureWorld Reference;

            public void Request(int row, global::Tl.RequestOp op, ushort timeline, ushort at)
            {
                Tested.Request(row, op, timeline, at);
                Reference.Request(row, op, timeline, at);
            }
        }

        static readonly ulong[] ControlDigests =
        {
            0xEEEDD7E633288DF3UL, 0x7761CFF143A233BEUL, 0xC716AB32D9ABDAB9UL, 0xF13FADDBE4C91692UL, 0xACFCB48118D71CEEUL,
            0x349B466DE8A0CD66UL, 0xC7D9EDBF1CA8A407UL, 0x5984392BE60FF5B1UL, 0xF466A78B946CA864UL, 0xCA840499B24EF729UL,
        };

        public static void Run()
        {
            Log.Fresh(File);
            var checks = new HashChecks();
            var workers = JobsUtility.JobWorkerCount;
            foreach (var count in new[] { workers, 1, 0 })
            {
                JobsUtility.JobWorkerCount = count;
                checks.RunAll("workers=" + count + " ");
            }
            JobsUtility.JobWorkerCount = workers;
            Log.Line(File, "HASH RESULT " + (checks._failed == 0 ? "PASS" : "FAIL") + " passed=" + checks._passed + " failed=" + checks._failed + " " + Device.Describe());
        }

        void RunAll(string mode)
        {
            Check(mode + "Spread of partly hit rows", "ok", SpreadProbe.WrongRow);
            Kinds(mode);
            Parity(mode);
            KindShape(mode);
            Controls(mode);
            Looping(mode);
            Promotion(mode);
        }

        void Check(string name, string expected, Func<string> actual)
        {
            string value;
            try
            {
                value = actual();
            }
            catch (Exception exception)
            {
                value = exception.GetType().Name + ": " + exception.Message.Replace("\n", " ");
            }
            var same = value == expected;
            if (same) _passed++;
            else _failed++;
            Log.Line(File, "HASH " + name + " " + value + (same ? " same" : " DIFFERS from " + expected));
        }

        void Kinds(string mode)
        {
            Check(mode + "KindScript", KindScript.Pinned.ToString("X16"), () =>
            {
                using (var game = new KindWorld(KindScript.Rows)) return KindScript.Play(game, KindScript.Steps).ToString("X16");
            });
            Check(mode + "KindScript events", KindScript.EventsPinned.ToString("X16"), () =>
            {
                using (var game = new KindWorld(KindScript.Rows, true)) return KindScript.PlayEvents(game, KindScript.Steps).ToString("X16");
            });
        }

        void Parity(string mode)
        {
            Check(mode + "Parity column bytes", "ok", () => Test(tests => tests.ColumnBytesEveryTickEqualTheDotNetFixtureIncludingIdleAcrossAssembliesAndTheRewind()));
            Check(mode + "Parity reset row", "ok", () => Test(tests => tests.AResetRowDropsItsPlaybacksAndTheNextStartIsClean()));
            Check(mode + "Parity foreign pulse", "ok", () => Test(tests => tests.AForeignPulseKeepsItsPublishedValueWhenItsFeederRunsAgain()));
            var expected = new[] { 13, 19, -23, 19 };
            for (var i = 0; i < expected.Length; i++)
            {
                var scenario = i;
                Check(mode + "Parity deferred pulse " + scenario, "ok", () => Test(tests => tests.DeferredPulseResultsMatchImmediateDispatchAndDotNet(scenario, expected[scenario])));
            }
        }

        static string Test(Action<HostParityTests> run)
        {
            run(new HostParityTests());
            return "ok";
        }

        void KindShape(string mode)
        {
            var library = Baked.Bytes("shape");
            foreach (var (rows, active, hash) in new[] { (64, 4, 0x6A8FB244B3B8D901UL), (64, 12, 0x0FD6ED2A84680DBAUL), (300, 4, 0xFD0ACA1DAEA7C6CAUL), (300, 12, 0xA5094E80A1587797UL) })
                Check(mode + "KindShape " + rows + "x" + active, hash.ToString("X16"), () =>
                {
                    using (var game = ShapeWorld.Make(library, rows, active))
                    {
                        for (var i = 0; i < 57; i++) game.Step();
                        return game.Hash().ToString("X16");
                    }
                });
        }

        void Controls(string mode)
        {
            var first = Baked.Bytes("controls-first");
            var second = Baked.Bytes("controls-second");
            foreach (PureControl control in Enum.GetValues(typeof(PureControl)))
            foreach (PureRows rows in Enum.GetValues(typeof(PureRows)))
            foreach (var dense in new[] { false, true })
                Check(mode + "PureControls " + control + " " + rows + (dense ? " dense" : ""), ControlDigests[(int)control].ToString("X16"), () => Control(control, rows, dense, first, second));
        }

        static string Control(PureControl control, PureRows rows, bool dense, byte[] first, byte[] second)
        {
            using (var tested = new PureWorld(PureControls.Rows, first, second, false, rows, dense))
            using (var reference = new PureWorld(PureControls.Rows, first, second, true, PureRows.Eager))
            {
                var both = new SameRequestsToBothWorlds { Tested = tested, Reference = reference };
                var rng = PureControls.Seed;
                var swapped = false;
                var digest = global::Tl.TlStateHash.Begin();
                var firstDifference = "";
                for (var step = 0; step < PureControls.StepsOf(control); step++)
                {
                    PureControls.Requests(control, step, ref rng, both);
                    if (PureControls.SecondLibrary(control, step) != swapped)
                    {
                        swapped = !swapped;
                        tested.HotSwapLibrary(swapped);
                        reference.HotSwapLibrary(swapped);
                    }
                    var forward = PureControls.Forward(control, step);
                    tested.Step(forward);
                    reference.Step(forward);
                    var actual = tested.Hash();
                    var expected = reference.Hash();
                    if (actual != expected && firstDifference == "") firstDifference = " step " + step + " " + actual.ToString("X16") + " vs span walk " + expected.ToString("X16");
                    digest.Lane(actual);
                }
                return digest.Value.ToString("X16") + firstDifference;
            }
        }

        void Looping(string mode)
        {
            var library = Baked.Bytes("looping");
            foreach (PureRows rows in Enum.GetValues(typeof(PureRows)))
                Check(mode + "Certified looping " + rows, PureControls.CertifiedDigest.ToString("X16"), () =>
                {
                    using (var dense = new PureWorld(PureControls.Rows, library, null, false, rows, true))
                    using (var plain = new PureWorld(PureControls.Rows, library, null, false, rows, false))
                    {
                        var both = new SameRequestsToBothWorlds { Tested = dense, Reference = plain };
                        var digest = global::Tl.TlStateHash.Begin();
                        var firstDifference = "";
                        for (var step = 0; step < PureControls.CertifiedSteps; step++)
                        {
                            PureControls.CertifiedRequests(step, both);
                            var forward = PureControls.CertifiedForward(step);
                            dense.Step(forward);
                            plain.Step(forward);
                            var hash = dense.Hash();
                            if (hash != plain.Hash() && firstDifference == "") firstDifference = " step " + step;
                            digest.Lane(hash);
                        }
                        return digest.Value.ToString("X16") + firstDifference;
                    }
                });
        }

        void Promotion(string mode)
        {
            var library = Baked.Bytes("promotion");
            foreach (var (motion, expected) in new[] { (PromotionMotion.Returned, 28), (PromotionMotion.Parked, 20), (PromotionMotion.Handed, 31) })
                Check(mode + "Promotion " + motion, expected.ToString(), () =>
                {
                    using (var world = new PureWorld(1, library, false))
                    {
                        world.Step(true);
                        world.Step(true);
                        PureControls.PromotionCase(world.Request, motion, world.Step);
                        world.Entities.CompleteAllTrackedJobs();
                        return world.Entities.GetComponentData<KindPure.Movement_StaminaData>(world.Rows[0]).Value.Value.ToString();
                    }
                });
        }
    }
}
