using Tl.Unity;
using Unity.Burst;
using Unity.Burst.Intrinsics;

namespace TlPhone
{
    [BurstCompile]
    public static unsafe class SpreadProbe
    {
        [BurstCompile]
        static void Spread(ulong rows0, ulong rows1, int count, int* on) => KindPackRows.Spread(new v128(rows0, rows1), count, on);

        public static string WrongRow()
        {
            var on = stackalloc int[128];
            var state = 7ul;
            for (var round = 0; round < 20000; round++)
            {
                state = state * 6364136223846793005ul + 1442695040888963407ul;
                var rows0 = state ^ state >> 31;
                state = state * 6364136223846793005ul + 1442695040888963407ul;
                var rows1 = state ^ state >> 31;
                var count = 1 + round % 128;
                Spread(rows0, rows1, count, on);
                for (var row = 0; row < count; row++)
                {
                    var hit = ((row < 64 ? rows0 : rows1) >> (row & 63) & 1) != 0;
                    if (on[row] != (hit ? -1 : 0)) return "round " + round + " row " + row + " of " + count + " is " + on[row];
                }
            }
            return "ok";
        }
    }
}
