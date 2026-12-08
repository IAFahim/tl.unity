using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Unity.Burst;
using Unity.Burst.Intrinsics;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Entities;
using Unity.Entities.LowLevel.Unsafe;

[assembly: InternalsVisibleTo("Tl.Unity.KindsPure")]
[assembly: InternalsVisibleTo("Tl.Unity.KindsPure.Bench")]
[assembly: InternalsVisibleTo("Tl.Unity.KindsPure.Tests")]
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
        internal FixedList512Bytes<int> NextKinds;

        internal static void Run(EntityManager manager, KindIndex index, IReadOnlyList<ushort> swapped, in KindIndex previous,
            FixedList512Bytes<int> nextKinds)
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
            var remap = false;
            var removedKinds = 0ul;
            for (var k = 0; k < nextKinds.Length; k++)
            {
                var bit = 1ul << k;
                if ((previous.Bound & bit) == 0 || nextKinds[k] == k) continue;
                remap = true;
                if (nextKinds[k] >= 0) continue;
                removedKinds |= bit;
            }
            var dense = TimelineTicks.Dense(manager);
            DenseTransfer.CaptureForPublication(manager, targets, in dense, in previous, in index);
            if (removedKinds != 0) ClearRemovedKinds.Run(manager, targets, in previous, removedKinds);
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
                NextKinds = remap ? nextKinds : default,
            }.Run(targets);
        }

        public void Execute(in ArchetypeChunk chunk, int unfilteredChunkIndex, bool useEnabledMask, in v128 chunkEnabledMask)
        {
            var playbacks = chunk.GetBufferAccessor(ref PlaybackHandle);
            var clocks = chunk.Has(ref ClockHandle) ? (ushort*)chunk.GetNativeArray(ref ClockHandle).GetUnsafeReadOnlyPtr() : null;
            var kinds = Index.KindCount;
            var buffers = stackalloc UnsafeUntypedBufferAccessor[kinds > 0 ? kinds : 1];
            var cursor = new KindCursor { Index = (KindIndex*)UnsafeUtility.AddressOf(ref Index), Handles = (KindHandleSet*)UnsafeUtility.AddressOf(ref Handles), Buffers = buffers,
                KeepPendingPulses = true,
                PlayingHandlePtr = chunk.Has(ref PlayingHandle) ? (ComponentTypeHandle<TimelinePlaying>*)UnsafeUtility.AddressOf(ref PlayingHandle) : null,
                Playbacks = playbacks,
                Sides = chunk.Has(ref SideHandle) ? chunk.GetBufferAccessor(ref SideHandle) : default,
                Crossings = chunk.Has(ref CrossingHandle) ? chunk.GetBufferAccessor(ref CrossingHandle) : default,
                Provenance = chunk.Has(ref ProvenanceHandle) ? chunk.GetBufferAccessor(ref ProvenanceHandle) : default };
            cursor.Bind(in chunk);
            var tables = Index.Tables;
            for (var row = 0; row < chunk.Count; row++)
            {
                if (NextKinds.Length != 0 && cursor.Provenance.Length != 0)
                    RemapProvenance(cursor.Provenance[row]);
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

        [BurstCompile]
        struct ClearRemovedKinds : IJobChunk
        {
            [NativeDisableContainerSafetyRestriction] public KindHandleSet Handles;
            public ulong Kinds;

            internal static void Run(EntityManager manager, EntityQuery targets, in KindIndex previous, ulong removed)
            {
                var job = new ClearRemovedKinds { Kinds = removed };
                for (var kinds = removed; kinds != 0; kinds &= kinds - 1)
                {
                    var kind = (int)global::Unity.Mathematics.math.tzcnt(kinds);
                    KindHandleSet.Put(ref job.Handles, kind, manager.GetDynamicComponentTypeHandle(previous.EntryTypes[kind]),
                        manager.GetDynamicComponentTypeHandle(previous.ActiveTypes[kind]));
                }
                job.Run(targets);
            }

            public void Execute(in ArchetypeChunk chunk, int unfilteredChunkIndex, bool useEnabledMask, in v128 chunkEnabledMask)
            {
                var handles = (KindHandleSet*)UnsafeUtility.AddressOf(ref Handles);
                for (var kinds = Kinds; kinds != 0; kinds &= kinds - 1)
                {
                    var kind = (int)global::Unity.Mathematics.math.tzcnt(kinds);
                    ref var entry = ref *KindHandleSet.Entry(handles, kind);
                    ref var active = ref *KindHandleSet.Active(handles, kind);
                    if (!chunk.Has(ref entry) || !chunk.Has(ref active)) continue;
                    var rows = chunk.GetUntypedBufferAccessor(ref entry);
                    for (var row = 0; row < chunk.Count; row++)
                    {
                        if (rows.GetBufferLength(row) != 0) rows.ResizeUninitialized(row, 0);
                        chunk.SetComponentEnabled(ref active, row, false);
                    }
                }
            }
        }

        void RemapProvenance(DynamicBuffer<KindEntryProvenance> entries)
        {
            if (entries.Length == 0) return;
            var kept = 1;
            var deferred = 0ul;
            for (var i = 1; i < entries.Length; i++)
            {
                var entry = entries[i];
                var kind = entry.Kind & KindEntrySides.KindMask;
                if ((uint)kind >= (uint)NextKinds.Length || NextKinds[kind] < 0) continue;
                entry.Kind = (entry.Kind & ~KindEntrySides.KindMask) | NextKinds[kind];
                if (entry.Index == -1) deferred |= 1ul << NextKinds[kind];
                entries[kept++] = entry;
            }
            if (kept == 1) entries.Clear();
            else
            {
                var header = entries[0];
                header.DeferredKinds = deferred;
                entries[0] = header;
                entries.ResizeUninitialized(kept);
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
