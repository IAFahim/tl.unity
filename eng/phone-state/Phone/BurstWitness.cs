using Unity.Burst;

namespace TlPhone
{
    [BurstCompile]
    public static class BurstWitness
    {
        [BurstCompile]
        public static int Compiled()
        {
            var burst = 1;
            Managed(ref burst);
            return burst;
        }

        [BurstDiscard]
        static void Managed(ref int burst) => burst = 0;
    }
}
