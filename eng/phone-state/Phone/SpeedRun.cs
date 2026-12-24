using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using KindPure;

namespace TlPhone
{
    public static class SpeedRun
    {
        const string File = "speed.txt";
        const double WindowSeconds = 10;
        const int StepsBeforeHash = 57;

        public static IEnumerator Run(string cells, double seconds, double hz)
        {
            Log.Fresh(File);
            Log.Line(File, "SPEED env " + Device.Describe() + " scenario=synthetic-looping seconds=" + seconds + " hz=" + hz);
            var library = Baked.Bytes("shape");
            foreach (var cell in cells.Split(','))
            {
                var parts = cell.Split('x');
                var run = Cell(library, int.Parse(parts[0], CultureInfo.InvariantCulture), int.Parse(parts[1], CultureInfo.InvariantCulture), seconds, hz);
                while (run.MoveNext()) yield return run.Current;
                GC.Collect();
                yield return null;
            }
            Log.Line(File, "SPEED RESULT done");
        }

        static IEnumerator Cell(byte[] library, int rows, int active, double seconds, double hz)
        {
            var name = rows + "x" + active;
            Log.Line(File, "SPEED start " + name);
            yield return null;
            var clock = Stopwatch.StartNew();
            using var game = ShapeWorld.Make(library, rows, active);
            var setup = clock.Elapsed.TotalMilliseconds;
            var first = StepMs(game);
            Log.Line(File, Format("SPEED setup {0} setupMs={1:F0} firstStepMs={2:F2}", name, setup, first));
            yield return null;
            var steps = new List<double>();
            for (var i = 1; i < StepsBeforeHash; i++) steps.Add(StepMs(game));
            Report(name, 0, steps);
            steps.Clear();
            Log.Line(File, "SPEED hash " + name + " step=" + StepsBeforeHash + " " + game.Hash().ToString("X16") + " allocatedMb=" + UnityEngine.Profiling.Profiler.GetTotalAllocatedMemoryLong() / 1048576);
            yield return null;
            var all = 0;
            clock.Restart();
            var next = 1.0;
            while (clock.Elapsed.TotalSeconds < seconds)
            {
                if (hz > 0)
                {
                    while (steps.Count + all < clock.Elapsed.TotalSeconds * hz) steps.Add(StepMs(game));
                    yield return null;
                }
                else
                {
                    var burst = Stopwatch.StartNew();
                    while (burst.Elapsed.TotalSeconds < 0.25) steps.Add(StepMs(game));
                    yield return null;
                }
                if (steps.Count == 0 || clock.Elapsed.TotalSeconds < next) continue;
                Report(name, clock.Elapsed.TotalSeconds, steps);
                all += steps.Count;
                steps.Clear();
                next += next < WindowSeconds ? 1 : WindowSeconds;
            }
            if (steps.Count > 0) Report(name, clock.Elapsed.TotalSeconds, steps);
            all += steps.Count;
            Log.Line(File, "SPEED end " + name + " steps=" + (all + StepsBeforeHash) + " hash=" + game.Hash().ToString("X16"));
        }

        static double StepMs(PureWorld game)
        {
            var start = Stopwatch.GetTimestamp();
            game.Step();
            game.Entities.CompleteAllTrackedJobs();
            return (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency;
        }

        static void Report(string name, double at, List<double> steps)
        {
            var sorted = steps.ToArray();
            Array.Sort(sorted);
            Log.Line(File, Format("SPEED window {0} t={1:F1}s steps={2} medianMs={3:F3} p95Ms={4:F3} maxMs={5:F3}", name, at, sorted.Length, sorted[sorted.Length / 2], sorted[sorted.Length * 95 / 100], sorted[sorted.Length - 1]));
        }

        static string Format(string format, params object[] values) => string.Format(CultureInfo.InvariantCulture, format, values);
    }
}
