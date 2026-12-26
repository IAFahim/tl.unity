using System;
using System.Globalization;

namespace FightHost
{
    public readonly struct Shape
    {
        public readonly string Name;
        public readonly int Fighters, BrawlSize, Heroes, PassivesPerHero, PassivesPerFoe;

        public Shape(string line)
        {
            var parts = line.Split(' ');
            Name = parts[0];
            Fighters = int.Parse(parts[1], CultureInfo.InvariantCulture);
            BrawlSize = int.Parse(parts[2], CultureInfo.InvariantCulture);
            Heroes = int.Parse(parts[3], CultureInfo.InvariantCulture);
            PassivesPerHero = int.Parse(parts[4], CultureInfo.InvariantCulture);
            PassivesPerFoe = int.Parse(parts[5], CultureInfo.InvariantCulture);
        }
    }

    public static class Phase
    {
        public const int Decide = 0, Send = 1, Tick = 2, Systems = 3, Move = 4, Count = 5;
    }

    public interface IFight : IDisposable
    {
        int Step { get; }
        int ChunkCapacity { get; }
        long Dropped { get; }
        bool Full { get; }
        void Run(long[] at, bool split);
        int Packed();
        int Live(out int most);
        string Hashes();
        int KeptSteps { get; }
        long KeptBytes { get; }
        void Keep(int steps);
        double Record();
        bool Back(int steps);
        void Return();
        bool Replay(int steps, long[] at);
        void Memory(out double chunk, out double buffers, out int game);
    }
}
