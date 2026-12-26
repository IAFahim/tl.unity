using System;
using System.IO;
using System.Linq;
using FightHost;
using NUnit.Framework;

public sealed class FightCheck
{
    static readonly string Files = Environment.GetEnvironmentVariable("FIGHT_FILES");

    [TestCase("automatic", true)]
    [TestCase("fused", true)]
    [TestCase("fused", false)]
    public void Same(string route, bool packs)
    {
        var version = route == "fused" ? "fused" : "written";
        var library = File.ReadAllBytes(Path.Combine(Files, version + "-library.bytes"));
        var rules = File.ReadAllBytes(Path.Combine(Files, version + "-rules.bytes"));
        var expected = File.ReadAllLines(Path.Combine(Files, version + "-expected.txt"));
        var at = new long[Phase.Count + 1];
        foreach (var shape in File.ReadAllLines(Path.Combine(Files, "shapes.txt")).Where(static l => l.Length != 0).Select(static l => new Shape(l)))
        {
            if (shape.Fighters > 2000) continue;
            var packed = 0L;
            using var fight = version == "fused" ? new FightFused.FightWorld(library, rules, shape, packs) : (IFight)new Fight.FightWorld(library, rules, shape, packs);
            foreach (var line in expected.Where(l => l.StartsWith(shape.Name + " ", StringComparison.Ordinal)))
            {
                var parts = line.Split(new[] { ' ' }, 3);
                while (fight.Step < int.Parse(parts[1]))
                {
                    fight.Run(at, false);
                    packed += fight.Packed();
                }
                Assert.AreEqual(parts[2], fight.Hashes(), route + " " + shape.Name + " after step " + parts[1]);
            }
            Assert.AreEqual(0, fight.Dropped);
            Assert.IsFalse(fight.Full);
            Console.WriteLine(route + (packs ? "" : " with nothing packed") + " " + shape.Name + ": same as .NET, " + (100d * packed / fight.Step / shape.Fighters).ToString("F1") + " % packed");
        }
    }

    static string Components(IFight fight)
    {
        var hashes = fight.Hashes();
        return hashes.Substring(0, hashes.IndexOf("Fighter=", StringComparison.Ordinal));
    }

    [TestCase("automatic")]
    [TestCase("fused")]
    public void SameAfterGoingBack(string route)
    {
        const int before = 100, kept = 60, steps = 90;
        var library = File.ReadAllBytes(Path.Combine(Files, (route == "fused" ? "fused" : "written") + "-library.bytes"));
        var rules = File.ReadAllBytes(Path.Combine(Files, (route == "fused" ? "fused" : "written") + "-rules.bytes"));
        var at = new long[Phase.Count + 1];
        foreach (var shape in File.ReadAllLines(Path.Combine(Files, "shapes.txt")).Where(static l => l.Length != 0).Select(static l => new Shape(l)))
        {
            if (shape.Fighters > 500) continue;
            IFight Open() => route == "fused" ? new FightFused.FightWorld(library, rules, shape, true) : (IFight)new Fight.FightWorld(library, rules, shape, true);
            using IFight plain = Open(), fight = Open();
            for (var s = 0; s < before; s++) fight.Run(at, false);
            fight.Keep(kept);
            var seen = new string[steps];
            for (var s = 0; s < steps; s++)
            {
                fight.Run(at, false);
                fight.Record();
                seen[s] = Components(fight);
            }
            while (plain.Step < fight.Step) plain.Run(at, false);
            var now = plain.Hashes();
            Assert.AreEqual(kept, fight.KeptSteps);
            foreach (var far in new[] { 1, 40, kept })
            {
                Assert.IsTrue(fight.Back(far));
                Assert.AreEqual(seen[steps - 1 - far], Components(fight), shape.Name + " " + far + " steps back");
                fight.Return();
                Assert.AreEqual(now, fight.Hashes(), shape.Name + " after a look " + far + " steps back");
                Assert.IsTrue(fight.Replay(far, at));
                Assert.AreEqual(plain.Step, fight.Step);
                Assert.AreEqual(now, fight.Hashes(), shape.Name + " after " + far + " steps played again");
            }
            fight.Memory(out var chunk, out var buffers, out var game);
            Assert.Greater(chunk, game);
            Assert.GreaterOrEqual(buffers, 0);
            Assert.AreEqual(0, fight.Dropped);
            Console.WriteLine(route + " " + shape.Name + ": same after going back, " + fight.KeptBytes / 1024 + " KB for " + kept + " steps, " + (chunk + buffers - game).ToString("F0") + " bytes of tl for each fighter");
        }
    }
}
