using Tl;

var rounds = args.Length > 0 ? int.Parse(args[0]) : Cases.Rounds;
var hashes = Cases.Run(false, rounds);
for (var i = 0; i < hashes.Length; i++) Console.WriteLine($"{Cases.Names[i]} {hashes[i]:X16}");

namespace Unity.Burst
{
    public enum FloatMode { Strict }
    public enum FloatPrecision { Standard }
    [AttributeUsage(AttributeTargets.All)]
    public sealed class BurstCompileAttribute : Attribute { public FloatMode FloatMode { get; set; } public FloatPrecision FloatPrecision { get; set; } }
}
