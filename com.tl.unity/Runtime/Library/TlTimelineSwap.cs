using System.Runtime.CompilerServices;
using Unity.Burst;
using Unity.Burst.Intrinsics;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Entities;
using Unity.Entities.LowLevel.Unsafe;

[assembly: InternalsVisibleTo("Tl.Unity.KindsPure")]
[assembly: InternalsVisibleTo("Tl.Unity.Library.Tests")]

namespace Tl.Unity
{
    [BurstCompile]
    public unsafe struct TlTimelineSwapJob : IJobChunk
    {
        [NativeDisableUnsafePtrRestriction] public KindIndex Index;
        public BufferTypeHandle<Playback> PlaybackHandle;
        public BufferTypeHandle<PlaybackSideState> SideHandle;
        public BufferTypeHandle<PlaybackCrossing> CrossingHandle;
        public BufferTypeHandle<DeferredKindPulse> DeferredHandle;
        public BufferTypeHandle<KindEntryProvenance> ProvenanceHandle;
        public ComponentTypeHandle<TimelinePlaying> PlayingHandle;
        [ReadOnly] public ComponentTypeHandle<TimelineClock> ClockHandle;
        [NativeDisableUnsafePtrRestriction] public DenseSpace* Space;
        public ushort DenseClock;
        [NativeDisableContainerSafetyRestriction] public KindHandleSet Handles;
        [ReadOnly] public NativeArray<ushort> Swapped;

        public void Execute(in ArchetypeChunk chunk, int unfilteredChunkIndex, bool useEnabledMask, in v128 chunkEnabledMask)
        {
            var playbacks = chunk.GetBufferAccessor(ref PlaybackHandle);
            var clocks = chunk.Has(ref ClockHandle) ? (ushort*)chunk.GetNativeArray(ref ClockHandle).GetUnsafeReadOnlyPtr() : null;
            var kinds = Index.KindCount;
            var buffers = stackalloc UnsafeUntypedBufferAccessor[kinds > 0 ? kinds : 1];
            var cursor = new KindCursor { Index = (KindIndex*)UnsafeUtility.AddressOf(ref Index), Handles = (KindHandleSet*)UnsafeUtility.AddressOf(ref Handles), Buffers = buffers,
                PlayingHandlePtr = chunk.Has(ref PlayingHandle) ? (ComponentTypeHandle<TimelinePlaying>*)UnsafeUtility.AddressOf(ref PlayingHandle) : null,
                Playbacks = playbacks,
                Sides = chunk.Has(ref SideHandle) ? chunk.GetBufferAccessor(ref SideHandle) : default,
                Crossings = chunk.Has(ref CrossingHandle) ? chunk.GetBufferAccessor(ref CrossingHandle) : default,
                Deferred = chunk.Has(ref DeferredHandle) ? chunk.GetBufferAccessor(ref DeferredHandle) : default,
                Provenance = chunk.Has(ref ProvenanceHandle) ? chunk.GetBufferAccessor(ref ProvenanceHandle) : default };
            if (kinds > 0)
                cursor.Bind(in chunk);
            var tables = Index.Tables;
            for (var row = 0; row < chunk.Count; row++)
            {
                var slots = playbacks[row];
                var cells = (global::Tl.Playback*)slots.GetUnsafePtr();
                var dense = Space != null && DenseSlots.IsDense(cells, slots.Length);
                if (dense) DenseSlots.Settle(Space, cells, slots.Length, DenseClock);
                var clock = clocks == null ? (ushort)0 : clocks[row];
                var touched = false;
                for (var i = 0; i < slots.Length; i++)
                {
                    ref var s = ref cells[i];
                    if (s.Timeline == 0) continue;
                    var swapped = IsSwapped(s.Timeline);
                    var side = (s.Flags & global::Tl.PlaybackFlags.HasSideState) != 0;
                    if (!dense && !swapped && !side) continue;
                    if (!dense) TimelineTicks.Decode(cells + i, clock);
                    if (swapped) touched |= global::Tl.KindRules.Rebind(in tables, ref cursor, row, ref s, i);
                    else if (side) cursor.SetHistory(row, i, default);
                    TimelineTicks.Encode(cells + i, clock);
                }
                if (touched && chunk.Has(ref PlayingHandle))
                    chunk.SetComponentEnabled(ref PlayingHandle, row, true);
            }
        }

        bool IsSwapped(ushort id)
        {
            for (var i = 0; i < Swapped.Length; i++)
                if (Swapped[i] == id)
                    return true;
            return false;
        }
    }
}
