using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using Unity.Jobs.LowLevel.Unsafe;

namespace FightHost
{
    public sealed partial class FightRunner
    {
        IEnumerator Memory(Route[] routes, Shape[] shapes, int steps)
        {
            var at = new long[Phase.Count + 1];
            foreach (var shape in shapes)
                foreach (var route in routes)
                {
                    var before = Probe.ProcessBytes();
                    using var fight = route.Create(shape);
                    var allocated = Probe.Allocated();
                    for (var s = 0; s < steps; s++)
                    {
                        fight.Run(at, false);
                        if (s % 100 == 99) yield return null;
                    }
                    allocated = Probe.Allocated() - allocated;
                    fight.Memory(out var chunk, out var buffers, out var game);
                    var live = fight.Live(out _);
                    Say("MEMORY " + Host(new Row().Add("route", route.Name).Add("shape", shape.Name).Add("fighters", shape.Fighters).Add("steps", steps).Add("timelinesPerFighter", live / (double)shape.Fighters)
                        .Add("tlBytesPerFighter", chunk + buffers - game).Add("gameBytesPerFighter", game).Add("inChunk", chunk).Add("inBuffers", buffers).Add("fightersPerChunk", fight.ChunkCapacity)
                        .Add("managedBytes", Probe.CountsAllocations ? allocated : -1).Add("processBytesBefore", before).Add("processBytes", Probe.ProcessBytes())));
                }
        }

        IEnumerator Rewind(Route[] routes, Shape[] shapes, int[] workers, int kept)
        {
            const int warm = 200, turn = 50, near = 40;
            if (routes.Length == 0) throw new ArgumentException("rewind measures the routes automatic and fused.");
            var at = new long[Phase.Count + 1];
            foreach (var shape in shapes)
                foreach (var route in routes)
                    foreach (var count in workers)
                    {
                        using IFight plain = route.Create(shape), fight = route.Create(shape);
                        List<double> without = new List<double>(), with = new List<double>(), record = new List<double>();
                        double Step(IFight played)
                        {
                            played.Run(at, false);
                            return Milliseconds(at[Phase.Count] - at[0]);
                        }
                        for (var s = 0; s < warm; s++)
                        {
                            Step(plain);
                            Step(fight);
                        }
                        fight.Keep(kept);
                        var opened = fight.KeptBytes;
                        for (var s = 0; s < kept + warm; s += turn)
                        {
                            JobsUtility.JobWorkerCount = count;
                            for (var t = 0; t < turn; t++) without.Add(Step(plain));
                            for (var t = 0; t < turn; t++)
                            {
                                with.Add(Step(fight));
                                record.Add(fight.Record());
                            }
                            JobsUtility.JobWorkerCount = _allWorkers;
                            yield return null;
                        }
                        var bytes = fight.KeptBytes;
                        var records = record.ToArray();
                        var row = new Row().Add("route", route.Name).Add("shape", shape.Name).Add("fighters", shape.Fighters).Add("workers", count).Add("keptSteps", fight.KeptSteps)
                            .Add("stepMs", Stats.Median(without.ToArray())).Add("stepKeptMs", Stats.Median(with.ToArray())).Add("recordMs", Stats.Median(records)).Add("recordP99Ms", Stats.At(records, 0.99)).Add("recordSlowestMs", Stats.Most(records))
                            .Add("openedBytes", opened).Add("bytes", bytes).Add("bytesPerStep", (bytes - opened) / (double)kept);
                        var reached = true;
                        foreach (var far in new[] { 1, near, 500, 1000 })
                        {
                            if (far > fight.KeptSteps) break;
                            JobsUtility.JobWorkerCount = count;
                            List<double> back = new List<double>(), home = new List<double>(), again = new List<double>();
                            for (var i = 0; i < 21; i++)
                            {
                                back.Add(Took(() => reached &= fight.Back(far)));
                                home.Add(Took(fight.Return));
                            }
                            for (var i = 0; i < (far <= near ? 9 : 3); i++) again.Add(Took(() => reached &= fight.Replay(far, at)));
                            row.Add("back" + far + "Ms", Stats.Median(back.ToArray())).Add("return" + far + "Ms", Stats.Median(home.ToArray())).Add("replay" + far + "Ms", Stats.Median(again.ToArray()));
                            JobsUtility.JobWorkerCount = _allWorkers;
                            yield return null;
                        }
                        var single = new List<double>();
                        JobsUtility.JobWorkerCount = count;
                        for (var i = 0; i < Math.Min(100, fight.KeptSteps); i++) single.Add(Took(() => reached &= fight.Back(1)));
                        fight.Return();
                        JobsUtility.JobWorkerCount = _allWorkers;
                        var exact = reached && fight.Step == plain.Step && fight.Hashes() == plain.Hashes() && fight.Dropped == 0 && plain.Dropped == 0;
                        if (!exact) _failures++;
                        Say("REWIND " + Host(row.Add("eachBackMs", Stats.Median(single.ToArray())).Add("exact", exact ? 1 : 0).Add("processBytes", Probe.ProcessBytes())));
                        yield return null;
                    }
        }

        static double Took(Action work)
        {
            var from = Stopwatch.GetTimestamp();
            work();
            return Milliseconds(Stopwatch.GetTimestamp() - from);
        }
    }
}
