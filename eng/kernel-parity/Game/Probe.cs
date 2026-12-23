using Unity.Burst;

namespace Tl
{
    [BurstCompile(FloatMode = FloatMode.Strict, FloatPrecision = FloatPrecision.Standard)]
    public static unsafe class Probe
    {
        [BurstCompile] public static void Ramp(int* to, int duration, int now, int from, int back) => PackKernels.Ramp(to, duration, now, from, back != 0);
        [BurstCompile] public static void Rotate(ushort* from, ushort* to, int duration, int now, int back) => PackKernels.Rotate(from, to, duration, now, back != 0);
        [BurstCompile] public static void Ahead(int* starts, int count, byte* word, ushort* spans, ushort* row) => PackKernels.Ahead(starts, count, in *(PackWord*)word, spans, row);
        [BurstCompile] public static void Rise(int* starts, int count, float* spans, float* row) => PackKernels.Ahead(starts, count, spans, row);
        [BurstCompile] public static void TurnAll(ushort* rows, byte* window, int stride, int count) => PackKernels.TurnAll(rows, window, stride, count);
        [BurstCompile] public static void Gather(ushort* cells, int columns, byte* word, ushort* frame, ushort* record) => PackKernels.Gather(cells, columns, in *(PackWord*)word, frame, record);
        [BurstCompile] public static void GatherWide(int* cells, int columns, byte* word, ushort* frame, ushort* record) => PackKernels.Gather(cells, columns, in *(PackWord*)word, frame, record);
        [BurstCompile] public static void Lift(ushort* cells, int columns, float* rise, float* record) => PackKernels.Gather(cells, columns, rise, record);
        [BurstCompile] public static ulong Marks(byte* record, uint mark) => PackKernels.Marks(record, mark);
        [BurstCompile] public static ulong Equal(ushort* lane, int value) => PackKernels.Equal(lane, (ushort)value);
        [BurstCompile] public static void Sum(ushort* words, byte* field, uint minus, ulong rows, int* to) => PackKernels.Sum(words, (PackField*)field, minus, rows, to);
        [BurstCompile] public static void Look(ushort* lane, byte* table, int size, int* to) => PackKernels.Look(lane, table, size, to);
        [BurstCompile] public static void Put(byte* from, int size, ulong rows, byte* to, int stride) => PackKernels.Put(from, size, rows, to, stride);
        [BurstCompile] public static int Compiled() { var burst = 1; Managed(ref burst); return burst; }
        [BurstDiscard] static void Managed(ref int burst) => burst = 0;
    }
}
