using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using KindPure;
using Tl.Unity;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs.LowLevel.Unsafe;
using UnityEngine.Profiling;

namespace PureBench
{
    public static class Bench
    {
        public static void Run()
        {
            var log = Arg("-pureLog", "PureBench.log");
            var arm = Arg("-pureArm", "head");
            var shapes = Arg("-pureShapes", "10000x40,50000x100,1000000x2,1000000x4");
            var workers = Arg("-pureWorkers", "11,0");
            s_random = Arg("-pureRandom", "0") == "1";
            var warm = int.Parse(Arg("-pureWarm", "72"), CultureInfo.InvariantCulture);
            var measure = int.Parse(Arg("-pureMeasure", "64"), CultureInfo.InvariantCulture);
            Unity.Burst.BurstCompiler.Options.EnableBurstCompileSynchronously = true;
            Unity.Burst.BurstCompiler.Options.EnableBurstSafetyChecks = false;
            JobsUtility.JobDebuggerEnabled = false;
            NativeLeakDetection.Mode = NativeLeakDetectionMode.Disabled;
            using var writer = new StreamWriter(log, true);
            var library = PureShapeBench.Library(PureShapeBench.LiveTracks);
            Cell(null, arm, library, 200, 16, 2, 8, 8);
            foreach (var shape in shapes.Split(','))
            {
                var parts = shape.Split('x');
                foreach (var count in workers.Split(','))
                    Cell(writer, arm, library, int.Parse(parts[0]), int.Parse(parts[1]), int.Parse(count), warm, measure);
            }
        }

        static bool s_random;

        static PureWorld Make(byte[] library, int rows, int active)
        {
            if (!s_random) return PureShapeBench.World(library, rows, active);
            var game = new PureWorld(rows, library, true);
            var state = 0xC0FFEE11u;
            uint Next() { state ^= state << 13; state ^= state >> 17; state ^= state << 5; return state; }
            for (var e = 0; e < rows; e++)
                for (var k = 0; k < active; k++) game.Start(e, (ushort)(1 + Next() % 500), (ushort)(Next() % 30));
            return game;
        }

        static string Arg(string name, string fallback)
        {
            var args = Environment.GetCommandLineArgs();
            var at = Array.IndexOf(args, name);
            return at >= 0 && at + 1 < args.Length ? args[at + 1] : fallback;
        }

        static double Resident()
        {
            foreach (var line in File.ReadLines("/proc/self/status"))
                if (line.StartsWith("VmRSS:", StringComparison.Ordinal))
                    return long.Parse(line.Substring(6).Replace("kB", "").Trim(), CultureInfo.InvariantCulture) / 1024.0;
            return 0;
        }

        static void Cell(StreamWriter writer, string arm, byte[] library, int rows, int active, int workers, int warm, int measure)
        {
            GC.Collect();
            JobsUtility.JobWorkerCount = Math.Min(workers, JobsUtility.JobWorkerMaximumCount);
            var held = Profiler.GetTotalAllocatedMemoryLong();
            var resident = Resident();
            var memory = Memory();
            var clock = Stopwatch.StartNew();
            using var game = Make(library, rows, active);
            var built = clock.Elapsed.TotalMilliseconds;
            memory += Memory();
            clock.Restart();
            game.Step();
            game.Entities.CompleteAllTrackedJobs();
            var first = built + clock.Elapsed.TotalMilliseconds;
            memory += Memory();
            clock.Restart();
            game.Step();
            game.Entities.CompleteAllTrackedJobs();
            var second = first + clock.Elapsed.TotalMilliseconds;
            System.Threading.Thread.Sleep(500);
            var slept = clock.Elapsed.TotalMilliseconds;
            game.Step();
            game.Entities.CompleteAllTrackedJobs();
            var third = clock.Elapsed.TotalMilliseconds;
            memory += Memory();
            var warmest = 0.0;
            for (var i = 3; i < warm; i++)
            {
                var start = Stopwatch.GetTimestamp();
                game.Step();
                game.Entities.CompleteAllTrackedJobs();
                warmest = Math.Max(warmest, Since(start));
            }
            memory += Memory();
            var samples = new double[measure];
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < measure; i++)
            {
                var start = Stopwatch.GetTimestamp();
                game.Step();
                game.Entities.CompleteAllTrackedJobs();
                samples[i] = Since(start);
            }
            var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            var mean = 0.0;
            foreach (var sample in samples) mean += sample / measure;
            Array.Sort(samples);
            var ticks = new double[measure];
            var reads = new double[measure];
            for (var i = 0; i < measure; i++)
            {
                var start = Stopwatch.GetTimestamp();
                game.Step(true, true, false);
                game.Entities.CompleteAllTrackedJobs();
                ticks[i] = Since(start);
                start = Stopwatch.GetTimestamp();
                game.MovementHandle.Update(game.World.Unmanaged);
                game.Entities.CompleteAllTrackedJobs();
                reads[i] = Since(start);
            }
            Array.Sort(ticks);
            Array.Sort(reads);
            memory += Memory();
            var bytes = Profiler.GetTotalAllocatedMemoryLong() - held;
            var grown = Resident() - resident;
            var chunks = game.Entities.GetChunk(game.Rows[0]).Archetype;
            var packed = game.DenseRows();
            var hash = game.Hash();
            game.Request(0, global::Tl.RequestOp.Reverse, 1, 1);
            var turnBytes = GC.GetAllocatedBytesForCurrentThread();
            var turn = 0.0;
            for (var i = 0; i < 40; i++)
            {
                var start = Stopwatch.GetTimestamp();
                game.Step();
                game.Entities.CompleteAllTrackedJobs();
                turn = Math.Max(turn, Since(start));
            }
            turnBytes = GC.GetAllocatedBytesForCurrentThread() - turnBytes;
            var busy = new double[32];
            for (var i = 0; i < busy.Length; i++)
            {
                for (var row = i / 2; row < rows; row += 100)
                    game.Request(row, i % 2 == 0 ? global::Tl.RequestOp.Start : global::Tl.RequestOp.Stop, 7, 0);
                var start = Stopwatch.GetTimestamp();
                game.Step();
                game.Entities.CompleteAllTrackedJobs();
                busy[i] = Since(start);
            }
            Array.Sort(busy);
            var end = game.Hash();
            if (writer == null) return;
            var line = string.Format(CultureInfo.InvariantCulture,
                (s_random ? "TlPureRandom: arm={0}" : "TlPureBench: arm={0}") + " shape={1}x{2} workers={3} step={4:F3} mean={5:F3} min={6:F3} max={7:F3} ms | tick={20:F3} kinds={21:F3} ms | world={8:F0} first={9:F0} second={10:F1} third={11:F1} warmest={12:F2} turn={22:F2} ms turnAlloc={23} busy={24:F3} ms | alloc={13} heldPerRow={14:F0} rssPerRow={15:F0} chunkRows={16} chunks={17} dense={18} hash={19:X16} end={25:X16}",
                arm, rows, active, JobsUtility.JobWorkerCount, samples[measure / 2], mean, samples[0], samples[measure - 1], built, first - built, second - first, third - slept, warmest,
                allocated, (double)bytes / rows, grown * 1048576.0 / rows, chunks.ChunkCapacity, chunks.ChunkCount, packed, hash, ticks[measure / 2], reads[measure / 2], turn, turnBytes, busy[16], end);
            writer.WriteLine(line);
            writer.Flush();
            writer.WriteLine("TlPureMemory: arm=" + arm + " shape=" + rows + "x" + active + " workers=" + JobsUtility.JobWorkerCount + " start,built,first,third,warm,end as resident/reserved/allocated MB:" + memory);
            writer.Flush();
            UnityEngine.Debug.Log(line);
        }

        static string Memory() => string.Format(CultureInfo.InvariantCulture, " {0:F0}/{1:F0}/{2:F0}", Resident(), Profiler.GetTotalReservedMemoryLong() / 1048576.0, Profiler.GetTotalAllocatedMemoryLong() / 1048576.0);

        static double Since(long start) => (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency;
    }
}
