using Unity.Burst;
using Unity.Jobs;

namespace FightHost
{
    [BurstCompile]
    public struct EmptyJob<T> : IJob where T : unmanaged
    {
        public T Value;

        public void Execute()
        {
        }
    }

    [BurstCompile]
    public struct EmptyLoop<T> : IJobParallelFor where T : unmanaged
    {
        public T Value;

        public void Execute(int index)
        {
        }
    }

    public static class EmptyJobs
    {
        public const int Kinds = 8;

        public static JobHandle Chain(int jobs, int loops, int threads)
        {
            var last = default(JobHandle);
            for (var i = 0; i < jobs; i++) last = Job(i % Kinds, last);
            for (var i = 0; i < loops; i++) last = Loop(i % Kinds, threads, last);
            return last;
        }

        static JobHandle Job(int kind, JobHandle after)
        {
            switch (kind)
            {
                case 0: return new EmptyJob<byte>().Schedule(after);
                case 1: return new EmptyJob<short>().Schedule(after);
                case 2: return new EmptyJob<int>().Schedule(after);
                case 3: return new EmptyJob<long>().Schedule(after);
                case 4: return new EmptyJob<sbyte>().Schedule(after);
                case 5: return new EmptyJob<ushort>().Schedule(after);
                case 6: return new EmptyJob<uint>().Schedule(after);
                default: return new EmptyJob<ulong>().Schedule(after);
            }
        }

        static JobHandle Loop(int kind, int threads, JobHandle after)
        {
            switch (kind)
            {
                case 0: return new EmptyLoop<byte>().Schedule(threads, 1, after);
                case 1: return new EmptyLoop<short>().Schedule(threads, 1, after);
                case 2: return new EmptyLoop<int>().Schedule(threads, 1, after);
                case 3: return new EmptyLoop<long>().Schedule(threads, 1, after);
                case 4: return new EmptyLoop<sbyte>().Schedule(threads, 1, after);
                case 5: return new EmptyLoop<ushort>().Schedule(threads, 1, after);
                case 6: return new EmptyLoop<uint>().Schedule(threads, 1, after);
                default: return new EmptyLoop<ulong>().Schedule(threads, 1, after);
            }
        }
    }
}
