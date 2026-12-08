using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Unity.Collections.LowLevel.Unsafe;

namespace Tl.Unity
{
    internal unsafe struct DenseDispatch
    {
        internal const byte ExactPulsePhase = 0x20;
        internal const byte ExactPulses = 4;
        internal const byte OrderValid = 8;

        internal ulong OrderedLaneKinds;
        internal ulong WalkedLanes;

        [StructLayout(LayoutKind.Sequential)]
        struct ChunkLayout
        {
            internal ulong Dense0;
            internal ulong Dense1;
            internal uint WalkSequence;
            internal uint OrderVersion;
            internal byte State;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static ref uint OrderVersion(ref TimelineDenseChunk chunk)
            => ref UnsafeUtility.As<TimelineDenseChunk, ChunkLayout>(ref chunk).OrderVersion;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static bool HasExactPulses(global::Tl.Playback* slots) => (slots->Phase & ExactPulsePhase) != 0;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static DenseDispatch* Of(KindDense* dense) => (DenseDispatch*)(dense + 1) - 1;

        internal static void Register(KindDense* dense, ulong spanKinds, ulong laneKinds, ulong orderedLanes)
        {
            if (dense == null) return;
            var dispatch = Of(dense);
            if (dense->RegisteredSpanKinds == spanKinds && dense->LaneKinds == laneKinds && dispatch->OrderedLaneKinds == orderedLanes) return;
            dense->RegisteredSpanKinds = spanKinds;
            dense->LaneKinds = laneKinds;
            dispatch->OrderedLaneKinds = orderedLanes;
            dense->TableEpoch++;
        }
    }
}
