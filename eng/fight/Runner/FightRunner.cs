using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using Unity.Collections;
using Unity.Jobs.LowLevel.Unsafe;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace FightHost
{
    public sealed partial class FightRunner : MonoBehaviour
    {
        const string FusedChanges = "twice-animation,twice-motion,twice-impulse,twice-blow,twice-window,twice-guard,twice-harm,twice-boon,twice-cost,twice-cue,twice-glow,without-animation,without-cue,without-glow";
        const string WrittenChanges = FusedChanges + ",twice-footstep,without-footstep";
        static readonly int[] Tl = { Phase.Send, Phase.Tick, Phase.Systems }, Game = { Phase.Decide, Phase.Move }, TickOnly = { Phase.Tick }, SystemsOnly = { Phase.Systems }, SendOnly = { Phase.Send };

        readonly Dictionary<string, string> _options = new Dictionary<string, string>();
        StreamWriter _file;
        Shape[] _shapes;
        int _allWorkers, _failures;

        void Start()
        {
            Application.SetStackTraceLogType(LogType.Log, StackTraceLogType.None);
            Application.runInBackground = true;
            Screen.sleepTimeout = SleepTimeout.NeverSleep;
            NativeLeakDetection.Mode = NativeLeakDetectionMode.Disabled;
            foreach (var part in Options().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
                _options[part.Split('=')[0]] = part.Substring(part.IndexOf('=') + 1);
            _file = new StreamWriter(Path.Combine(Application.persistentDataPath, "fight.log")) { AutoFlush = true };
            var made = Option("sizes", "", "").Replace('_', ' ').Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
            _shapes = Resources.Load<TextAsset>("shapes").text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Concat(made).Select(static line => new Shape(line)).ToArray();
            _allWorkers = JobsUtility.JobWorkerCount;
            Probe.TryAllocationCounter();
            StartCoroutine(Guarded(Everything()));
        }

        static string Options()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            using var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
            using var activity = player.GetStatic<AndroidJavaObject>("currentActivity");
            using var intent = activity.Call<AndroidJavaObject>("getIntent");
            return intent.Call<string>("getStringExtra", "fight") ?? "";
#else
            var arguments = Environment.GetCommandLineArgs();
            var at = Array.IndexOf(arguments, "-fight");
            return at >= 0 && at + 1 < arguments.Length ? arguments[at + 1] : "";
#endif
        }

        string Option(string name, string computer, string phone) => _options.TryGetValue(name, out var value) ? value : Application.isMobilePlatform ? phone : computer;

        int Number(string name, int computer, int phone) => int.Parse(Option(name, computer.ToString(CultureInfo.InvariantCulture), phone.ToString(CultureInfo.InvariantCulture)), CultureInfo.InvariantCulture);

        void Say(string text)
        {
            Debug.Log("FIGHT " + text);
            _file.WriteLine(text);
        }

        IEnumerator Guarded(IEnumerator work)
        {
            while (true)
            {
                object next;
                try
                {
                    if (!work.MoveNext()) break;
                    next = work.Current;
                }
                catch (Exception exception)
                {
                    _failures++;
                    Say("FAILED " + exception);
                    break;
                }
                yield return next;
            }
            Say("DONE failures=" + _failures);
            _file.Dispose();
            Application.Quit(_failures == 0 ? 0 : 3);
        }

        IEnumerator Everything()
        {
            Say("HOST " + Host(new Row()).Add("safetyChecks", JobsUtility.JobDebuggerEnabled ? 1 : 0).Add("build", Resources.Load<TextAsset>("build").text.Trim()));
            if (Probe.Compiled() == 0)
            {
                _failures++;
                Say("FAILED Burst did not compile this player");
            }
            var routes = Route.All.Where(r => Option("routes", "automatic,fused,fused-exact", "automatic,fused,fused-exact").Split(',').Contains(r.Name)).ToArray();
            var shapes = Option("shapes", "duel,pack,arena,horde,raid,battle", "duel,pack,arena,horde").Split(',').Select(Of).ToArray();
            var workers = Option("workers", "0,all", "0,all").Split(',').Select(w => w == "all" ? _allWorkers : int.Parse(w, CultureInfo.InvariantCulture)).ToArray();
            var quick = routes.Where(static r => r.Name != "fused-exact").ToArray();
            var paced = Option("paced", "duel,pack,horde,battle", "duel,pack,horde").Split(',').Select(Of).ToArray();
            var hot = Option("hot", "horde", "horde").Split(',').Select(Of).ToArray();
            yield return null;
            foreach (var mode in Option("modes", "check,frames,jobs,measure", "check,frames,jobs,measure,nonstop").Split(','))
            {
                var work = mode switch
                {
                    "trace" => Trace(routes[0], shapes[0], Number("steps", 600, 600)),
                    "check" => Check(routes, shapes),
                    "measure" => Measure(routes, shapes, workers, Number("runs", 5, 3), Number("steps", 1200, 1200), Number("warm", 300, 300)),
                    "tracks" => Tracks(routes, shapes, workers, Number("runs", 3, 3), Number("steps", 600, 600), Number("warm", 300, 300)),
                    "frames" => Play(routes, paced, workers, Number("seconds", 30, 30), 60),
                    "jobs" => Jobs(workers, Number("frames", 300, 300)),
                    "memory" => Memory(routes, shapes, Number("steps", 300, 300)),
                    "rewind" => Rewind(quick, shapes, workers, Number("kept", 1000, 1000)),
                    "nonstop" => Play(quick, hot, new[] { _allWorkers }, Number("hotSeconds", 120, 120), 0),
                    _ => throw new ArgumentException("No mode '" + mode + "'. The modes are trace, check, measure, tracks, frames, jobs, memory, rewind and nonstop."),
                };
                while (work.MoveNext()) yield return work.Current;
            }
        }

        Shape Of(string name) => _shapes.First(s => s.Name == name);

        static Row Host(Row row) => row
            .Add("unity", Application.unityVersion).Add("platform", Application.platform.ToString()).Add("device", SystemInfo.deviceModel).Add("system", SystemInfo.operatingSystem)
            .Add("machine", SystemInfo.processorType).Add("processors", SystemInfo.processorCount).Add("allWorkers", JobsUtility.JobWorkerMaximumCount).Add("backend", Backend).Add("burst", Probe.Compiled());

#if ENABLE_IL2CPP
        const string Backend = "IL2CPP";
#else
        const string Backend = "managed";
#endif

        IEnumerator Trace(Route route, Shape shape, int steps)
        {
            var at = new long[Phase.Count + 1];
            using var fight = route.Create(shape);
            for (var s = 0; s < steps; s++)
            {
                fight.Run(at, false);
                Say("TRACE " + s + " " + fight.Hashes());
                if (s % 100 == 99) yield return null;
            }
        }

        IEnumerator Check(Route[] routes, Shape[] shapes)
        {
            foreach (var route in routes)
                foreach (var shape in shapes)
                {
                    Check(route, shape);
                    yield return null;
                }
        }

        void Check(Route route, Shape shape)
        {
            var at = new long[Phase.Count + 1];
            var same = 0;
            using var fight = route.Create(shape);
            foreach (var line in route.Expected.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = line.Split(new[] { ' ' }, 3);
                if (parts[0] != shape.Name) continue;
                var step = int.Parse(parts[1], CultureInfo.InvariantCulture);
                while (fight.Step < step) fight.Run(at, false);
                var hashes = fight.Hashes();
                if (hashes == parts[2])
                {
                    same++;
                    continue;
                }
                _failures++;
                var expected = parts[2].Split(' ');
                Say("CHECK " + Named(route) + " " + shape.Name + " DIFFERS from .NET after step " + step + ": " + string.Join(" ", hashes.Split(' ').Where((h, i) => h != expected[i])));
                return;
            }
            var lost = fight.Dropped != 0 || fight.Full;
            if (lost || same == 0) _failures++;
            Say("CHECK " + Named(route) + " " + shape.Name + " same as .NET at " + same + " steps up to " + fight.Step + (lost ? ", but dropped " + fight.Dropped + " requests or pulses, order list full: " + fight.Full : ""));
        }

        sealed class Times
        {
            public readonly long[][] Chained, Split;
            public readonly double[] Setup, First;
            public long Allocated;
            public double Packed, Live;
            public int Most, ChunkCapacity;

            public Times(int runs, int steps)
            {
                Chained = Enumerable.Range(0, runs).Select(_ => new long[steps * Phase.Count]).ToArray();
                Split = Enumerable.Range(0, runs).Select(_ => new long[steps * Phase.Count]).ToArray();
                Setup = new double[runs];
                First = new double[runs];
            }
        }

        IEnumerator Measure(Route[] routes, Shape[] shapes, int[] workers, int runs, int steps, int warm)
        {
            foreach (var shape in shapes)
                foreach (var count in workers)
                {
                    var all = routes.Select(_ => new Times(runs, steps)).ToArray();
                    for (var run = -1; run < runs; run++)
                        for (var r = 0; r < routes.Length; r++)
                            foreach (var split in new[] { false, true })
                            {
                                JobsUtility.JobWorkerCount = count;
                                Time(routes[r], shape, warm, steps, split, run, all[r]);
                                JobsUtility.JobWorkerCount = _allWorkers;
                                yield return null;
                            }
                    for (var r = 0; r < routes.Length; r++) Report(routes[r], shape, count, runs, steps, warm, all[r]);
                }
        }

        void Report(Route route, Shape shape, int workers, int runs, int steps, int warm, Times times)
        {
            var tl = Across(times.Chained, steps, Tl);
            var median = Stats.Median(tl);
            Say("RESULT " + Host(new Row().Add("route", route.Name).Add("version", route.Version).Add("shape", shape.Name).Add("fighters", shape.Fighters).Add("workers", workers).Add("runs", runs).Add("steps", steps).Add("warmSteps", warm)
                .Add("medianMs", median).Add("p99Ms", Stats.At(tl, 0.99)).Add("slowestStepMs", Stats.Most(tl)).Add("slowestSeenMs", times.Chained.Max(run => Stats.Most(Across(new[] { run }, steps, Tl))))
                .Add("nsPerFighter", median * 1e6 / shape.Fighters).Add("nsPerTimeline", median * 1e6 / times.Live)
                .Add("sendMs", Stats.Median(Across(times.Split, steps, SendOnly))).Add("tickMs", Stats.Median(Across(times.Split, steps, TickOnly))).Add("systemsMs", Stats.Median(Across(times.Split, steps, SystemsOnly)))
                .Add("gameMs", Stats.Median(Across(times.Chained, steps, Game))).Add("setupMs", Stats.Median(times.Setup)).Add("firstStepMs", Stats.Median(times.First)).Add("managedBytes", Probe.CountsAllocations ? times.Allocated : -1)
                .Add("packed", times.Packed / shape.Fighters).Add("timelinesPerFighter", times.Live / shape.Fighters).Add("mostTimelines", times.Most).Add("fightersPerChunk", times.ChunkCapacity)));
        }

        static void Time(Route route, Shape shape, int warm, int steps, bool split, int run, Times times)
        {
            var at = new long[Phase.Count + 1];
            var from = Stopwatch.GetTimestamp();
            using var fight = route.Create(shape);
            var setup = Milliseconds(Stopwatch.GetTimestamp() - from);
            fight.Run(at, split);
            var first = Milliseconds(at[Phase.Systems + 1] - at[Phase.Send]);
            for (var s = 1; s < warm; s++) fight.Run(at, split);
            if (run < 0)
            {
                if (!split) Count(fight, at, steps, times);
                return;
            }
            var into = split ? times.Split[run] : times.Chained[run];
            var before = Probe.Allocated();
            for (var s = 0; s < steps; s++)
            {
                fight.Run(at, split);
                for (var p = 0; p < Phase.Count; p++) into[s * Phase.Count + p] = at[p + 1] - at[p];
            }
            times.Allocated = Math.Max(times.Allocated, Probe.Allocated() - before);
            if (split) return;
            times.Setup[run] = setup;
            times.First[run] = first;
        }

        static void Count(IFight fight, long[] at, int steps, Times times)
        {
            const int every = 10;
            for (var s = 0; s < steps; s++)
            {
                fight.Run(at, false);
                if (s % every != 0) continue;
                times.Packed += fight.Packed();
                times.Live += fight.Live(out var most);
                times.Most = Math.Max(times.Most, most);
            }
            var counted = (steps + every - 1) / every;
            times.Packed /= counted;
            times.Live /= counted;
            times.ChunkCapacity = fight.ChunkCapacity;
        }

        static string Named(Route route) => route.Change.Length == 0 ? route.Name : route.Name + " " + route.Change;

        IEnumerator Tracks(Route[] routes, Shape[] shapes, int[] workers, int runs, int steps, int warm)
        {
            foreach (var route in routes)
            {
                var changes = route.Version == "fused" ? FusedChanges : WrittenChanges;
                var others = Option("changes", changes, changes).Split(',').Select(route.With).Prepend(route).ToArray();
                foreach (var other in others)
                    foreach (var shape in shapes)
                    {
                        Check(other, shape);
                        yield return null;
                    }
                foreach (var shape in shapes)
                    foreach (var count in workers)
                        foreach (var other in others)
                        {
                            var pair = new[] { route, other };
                            var times = new[] { new Times(runs, steps), new Times(runs, steps) };
                            for (var run = -1; run < runs; run++)
                                for (var i = 0; i < pair.Length; i++)
                                {
                                    var arm = (i + run + 1) % pair.Length;
                                    JobsUtility.JobWorkerCount = count;
                                    Time(pair[arm], shape, warm, steps, false, run, times[arm]);
                                    JobsUtility.JobWorkerCount = _allWorkers;
                                    yield return null;
                                }
                            Say("TRACK " + Host(new Row().Add("route", route.Name).Add("version", route.Version).Add("change", other.Change.Length == 0 ? "same" : other.Change).Add("shape", shape.Name).Add("fighters", shape.Fighters).Add("workers", count).Add("runs", runs).Add("steps", steps).Add("warmSteps", warm)
                                .Add("ms", Across(times[1].Chained, steps, Tl).Average()).Add("msBefore", Across(times[0].Chained, steps, Tl).Average())
                                .Add("gameMs", Across(times[1].Chained, steps, Game).Average()).Add("gameMsBefore", Across(times[0].Chained, steps, Game).Average())
                                .Add("packed", times[1].Packed / shape.Fighters).Add("packedBefore", times[0].Packed / shape.Fighters).Add("libraryBytes", other.LibraryBytes).Add("libraryBytesBefore", route.LibraryBytes)));
                        }
            }
        }

        static double Milliseconds(long ticks) => ticks * 1000d / Stopwatch.Frequency;

        static double[] Across(long[][] runs, int steps, int[] phases)
        {
            var result = new double[steps];
            var across = new double[runs.Length];
            for (var s = 0; s < steps; s++)
            {
                for (var r = 0; r < runs.Length; r++)
                {
                    var sum = 0L;
                    foreach (var phase in phases) sum += runs[r][s * Phase.Count + phase];
                    across[r] = Milliseconds(sum);
                }
                result[s] = Stats.Median(across);
            }
            return result;
        }

        IEnumerator Play(Route[] routes, Shape[] shapes, int[] workers, int seconds, int framesPerSecond)
        {
            const int window = 10;
            const double burst = 0.1;
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = framesPerSecond == 0 ? -1 : framesPerSecond;
            var at = new long[Phase.Count + 1];
            var tl = new List<double>(1 << 20);
            var parts = new List<double>[Phase.Count];
            for (var p = 0; p < Phase.Count; p++) parts[p] = new List<double>(1 << 20);
            foreach (var shape in shapes)
                foreach (var route in routes)
                    foreach (var count in workers)
                    {
                        using var fight = route.Create(shape);
                        for (var from = 0; from < seconds; from += window)
                        {
                            tl.Clear();
                            foreach (var part in parts) part.Clear();
                            var clock = Stopwatch.StartNew();
                            while (clock.Elapsed.TotalSeconds < window)
                            {
                                yield return null;
                                JobsUtility.JobWorkerCount = count;
                                var until = clock.Elapsed.TotalSeconds + burst;
                                do
                                {
                                    fight.Run(at, false);
                                    tl.Add(Milliseconds(at[Phase.Systems + 1] - at[Phase.Send]));
                                    for (var p = 0; p < Phase.Count; p++) parts[p].Add(Milliseconds(at[p + 1] - at[p]));
                                }
                                while (framesPerSecond == 0 && clock.Elapsed.TotalSeconds < until);
                                JobsUtility.JobWorkerCount = _allWorkers;
                            }
                            var values = tl.ToArray();
                            Say((framesPerSecond == 0 ? "NONSTOP " : "FRAMES ") + new Row().Add("route", route.Name).Add("shape", shape.Name).Add("fighters", shape.Fighters).Add("workers", count).Add("fromSecond", from).Add("steps", values.Length)
                                .Add("medianMs", Stats.Median(values)).Add("p99Ms", Stats.At(values, 0.99)).Add("slowestMs", Stats.Most(values)).Add("sendMs", Middle(parts, Phase.Send)).Add("tickScheduleMs", Middle(parts, Phase.Tick)).Add("systemsAndWaitMs", Middle(parts, Phase.Systems))
                                .Add("decideMs", Middle(parts, Phase.Decide)).Add("moveMs", Middle(parts, Phase.Move)).Add("thermalStatus", Probe.ThermalStatus()));
                        }
                    }
        }

        IEnumerator Jobs(int[] workers, int frames)
        {
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = 60;
            var times = new double[frames];
            var threads = JobsUtility.ThreadIndexCount;
            foreach (var count in workers)
                foreach (var (jobs, loops) in new[] { (0, 0), (1, 0), (8, 0), (16, 0), (0, 1), (0, 8), (4, 4), (8, 8) })
                {
                    for (var f = 0; f < frames; f++)
                    {
                        yield return null;
                        JobsUtility.JobWorkerCount = count;
                        var from = Stopwatch.GetTimestamp();
                        EmptyJobs.Chain(jobs, loops, threads).Complete();
                        times[f] = Milliseconds(Stopwatch.GetTimestamp() - from);
                        JobsUtility.JobWorkerCount = _allWorkers;
                    }
                    Say("JOBS " + new Row().Add("workers", count).Add("emptyJobs", jobs).Add("emptyLoops", loops).Add("threads", threads).Add("frames", frames).Add("medianMs", Stats.Median(times)).Add("p99Ms", Stats.At(times, 0.99)));
                }
        }

        static double Middle(List<double>[] parts, int phase) => Stats.Median(parts[phase].ToArray());
    }
}
