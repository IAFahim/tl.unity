using System.Collections.Generic;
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
        const ushort AllTimelines = 0;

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

        internal static void Run(EntityManager manager, KindIndex index, IReadOnlyList<ushort> swapped)
        {
            using var targets = new EntityQueryBuilder(Allocator.Temp).WithAllRW<Playback>()
                .WithOptions(EntityQueryOptions.IncludePrefab | EntityQueryOptions.IncludeDisabledEntities | EntityQueryOptions.IgnoreComponentEnabledState).Build(manager);
            if (targets.IsEmptyIgnoreFilter) return;
            using var ids = new NativeArray<ushort>(swapped?.Count ?? 1, Allocator.TempJob);
            var values = (ushort*)ids.GetUnsafePtr();
            if (swapped == null) values[0] = AllTimelines;
            else for (var i = 0; i < ids.Length; i++) values[i] = swapped[i];
            var handles = default(KindHandleSet);
            for (var k = 0; k < index.KindCount; k++)
                if ((index.Bound & (1ul << k)) != 0)
                    KindHandleSet.Put(ref handles, k, manager.GetDynamicComponentTypeHandle(index.EntryTypes[k]), manager.GetDynamicComponentTypeHandle(index.ActiveTypes[k]));
            var dense = TimelineTicks.Dense(manager);
            new TlTimelineSwapJob
            {
                Index = index,
                PlaybackHandle = manager.GetBufferTypeHandle<Playback>(false),
                PlayingHandle = manager.GetComponentTypeHandle<TimelinePlaying>(false),
                SideHandle = manager.GetBufferTypeHandle<PlaybackSideState>(false),
                CrossingHandle = manager.GetBufferTypeHandle<PlaybackCrossing>(false),
                DeferredHandle = manager.GetBufferTypeHandle<DeferredKindPulse>(false),
                ProvenanceHandle = manager.GetBufferTypeHandle<KindEntryProvenance>(false),
                ClockHandle = manager.GetComponentTypeHandle<TimelineClock>(true),
                Space = dense.Space,
                DenseClock = dense.Clock,
                Handles = handles,
                Swapped = ids,
            }.Run(targets);
        }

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
            cursor.Bind(in chunk);
            var tables = Index.Tables;
            for (var row = 0; row < chunk.Count; row++)
            {
                if (cursor.Deferred.Length != 0) cursor.Deferred[row].Clear();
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
                    if (swapped)
                    {
                        var sides = cursor.Side(row);
                        var key = side ? sides.Read(i).InstanceKey : 0u;
                        if (global::Tl.KindRules.Rebind(in tables, ref cursor, row, ref s, i))
                        {
                            touched = true;
                            if (key != 0)
                            {
                                sides.SetKey(i, key);
                                s.Flags |= global::Tl.PlaybackFlags.HasSideState;
                            }
                        }
                    }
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
                if (Swapped[i] == id || Swapped[i] == AllTimelines)
                    return true;
            return false;
        }
    }
}
