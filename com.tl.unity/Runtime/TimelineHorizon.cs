using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Entities;

namespace Tl.Unity
{
    public struct TimelineHorizon : IComponentData
    {
        public byte Steps;
    }

    public struct TimelineGlide : IComponentData
    {
        public byte Limit;

        public static TimelineGlide Default => new TimelineGlide { Limit = global::Tl.Horizon.Max };
    }

    public struct TimelineClock : IComponentData
    {
        public ushort Value;
    }

    [InternalBufferCapacity(4)]
    public struct PlaybackDue : IBufferElementData
    {
        public ushort Tick;
    }

    static unsafe class DueScan
    {
        public static int Collect(ushort* dues, int count, ushort now, byte* hits, ref int near, ref bool live)
        {
            var held = 0;
            var i = 0;
            var calmest = (int)TimelineTicks.Mask;
            if (global::Unity.Burst.Intrinsics.X86.Avx2.IsAvx2Supported)
            {
                var bias = new global::Unity.Burst.Intrinsics.v256((ushort)(now + 1));
                var mask = new global::Unity.Burst.Intrinsics.v256(TimelineTicks.Mask);
                var edge = new global::Unity.Burst.Intrinsics.v256((ushort)TimelineTicks.MaxCalm);
                var least = mask;
                for (; i + 16 <= count; i += 16)
                {
                    var due = global::Unity.Burst.Intrinsics.X86.Avx.mm256_loadu_si256(dues + i);
                    var inert = global::Unity.Burst.Intrinsics.X86.Avx2.mm256_srai_epi16(due, 15);
                    var ahead = global::Unity.Burst.Intrinsics.X86.Avx2.mm256_and_si256(global::Unity.Burst.Intrinsics.X86.Avx2.mm256_sub_epi16(due, bias), mask);
                    var late = global::Unity.Burst.Intrinsics.X86.Avx2.mm256_cmpgt_epi16(ahead, edge);
                    var hit = global::Unity.Burst.Intrinsics.X86.Avx2.mm256_andnot_si256(inert, late);
                    least = global::Unity.Burst.Intrinsics.X86.Avx2.mm256_min_epu16(least, global::Unity.Burst.Intrinsics.X86.Avx2.mm256_and_si256(global::Unity.Burst.Intrinsics.X86.Avx2.mm256_or_si256(ahead, global::Unity.Burst.Intrinsics.X86.Avx2.mm256_or_si256(inert, late)), mask));
                    var bits = (uint)global::Unity.Burst.Intrinsics.X86.Avx2.mm256_movemask_epi8(hit) & 0x55555555u;
                    while (bits != 0)
                    {
                        hits[held++] = (byte)(i + (global::Unity.Mathematics.math.tzcnt(bits) >> 1));
                        bits &= bits - 1;
                    }
                }
                calmest = Least(least.Lo128, Least(least.Hi128, calmest));
            }
            else if (global::Unity.Burst.Intrinsics.X86.Sse2.IsSse2Supported)
            {
                var bias = new global::Unity.Burst.Intrinsics.v128((ushort)(now + 1));
                var mask = new global::Unity.Burst.Intrinsics.v128(TimelineTicks.Mask);
                var edge = new global::Unity.Burst.Intrinsics.v128((ushort)TimelineTicks.MaxCalm);
                var least = mask;
                for (; i + 8 <= count; i += 8)
                {
                    var due = global::Unity.Burst.Intrinsics.X86.Sse2.loadu_si128(dues + i);
                    var inert = global::Unity.Burst.Intrinsics.X86.Sse2.srai_epi16(due, 15);
                    var ahead = global::Unity.Burst.Intrinsics.X86.Sse2.and_si128(global::Unity.Burst.Intrinsics.X86.Sse2.sub_epi16(due, bias), mask);
                    var late = global::Unity.Burst.Intrinsics.X86.Sse2.cmpgt_epi16(ahead, edge);
                    var hit = global::Unity.Burst.Intrinsics.X86.Sse2.andnot_si128(inert, late);
                    least = global::Unity.Burst.Intrinsics.X86.Sse2.min_epi16(least, global::Unity.Burst.Intrinsics.X86.Sse2.and_si128(global::Unity.Burst.Intrinsics.X86.Sse2.or_si128(ahead, global::Unity.Burst.Intrinsics.X86.Sse2.or_si128(inert, late)), mask));
                    var bits = (uint)global::Unity.Burst.Intrinsics.X86.Sse2.movemask_epi8(hit) & 0x5555u;
                    while (bits != 0)
                    {
                        hits[held++] = (byte)(i + (global::Unity.Mathematics.math.tzcnt(bits) >> 1));
                        bits &= bits - 1;
                    }
                }
                calmest = Least(least, calmest);
            }
            for (; i < count; i++)
            {
                var due = dues[i];
                if ((due & TimelineTicks.Inert) != 0) continue;
                var ahead = (due - now - 1) & TimelineTicks.Mask;
                if (ahead > TimelineTicks.MaxCalm) hits[held++] = (byte)i;
                else if (ahead < calmest) calmest = ahead;
            }
            if (calmest < TimelineTicks.Mask)
            {
                live = true;
                if (calmest + 1 < near) near = calmest + 1;
            }
            return held;
        }

        static int Least(global::Unity.Burst.Intrinsics.v128 lanes, int least)
        {
            if (lanes.UShort0 < least) least = lanes.UShort0;
            if (lanes.UShort1 < least) least = lanes.UShort1;
            if (lanes.UShort2 < least) least = lanes.UShort2;
            if (lanes.UShort3 < least) least = lanes.UShort3;
            if (lanes.UShort4 < least) least = lanes.UShort4;
            if (lanes.UShort5 < least) least = lanes.UShort5;
            if (lanes.UShort6 < least) least = lanes.UShort6;
            if (lanes.UShort7 < least) least = lanes.UShort7;
            return least;
        }
    }

    public static unsafe partial class TimelineTicks
    {
        public static ushort Real(in Playback playback, ushort clock)
        {
            var copy = playback;
            return Real((global::Tl.Playback*)&copy, clock);
        }

        public static TimelineDense Dense(EntityManager manager)
        {
            using var builder = new EntityQueryBuilder(Allocator.Temp).WithAll<TimelineDense>().WithOptions(EntityQueryOptions.IncludeSystems);
            using var query = builder.Build(manager);
            return query.IsEmptyIgnoreFilter ? default : query.GetSingleton<TimelineDense>();
        }

        public static void MoveEntitiesFrom(EntityManager destination, out NativeArray<Entity> moved, EntityManager source, EntityQuery query)
        {
            using var rows = query.ToEntityArray(Allocator.Temp);
            SettleForTransfer(source, rows);
            destination.MoveEntitiesFrom(out moved, source, query);
            DenseTransfer.ForgetReturnPoints(destination, moved);
        }

        public static void CopyEntitiesFrom(EntityManager destination, EntityManager source, NativeArray<Entity> rows, NativeArray<Entity> copies = default)
        {
            source.CompleteAllTrackedJobs();
            destination.CompleteAllTrackedJobs();
            var made = copies.IsCreated ? copies : new NativeArray<Entity>(rows.Length, Allocator.Temp);
            try
            {
                destination.CopyEntitiesFrom(source, rows, made);
                var context = DenseTransfer.Context.Of(source);
                DenseTransfer.Settle(destination, made, in context);
                DenseTransfer.ForgetReturnPoints(destination, made);
            }
            finally
            {
                if (!copies.IsCreated) made.Dispose();
            }
        }

        public static void SettleForTransfer(EntityManager source, NativeArray<Entity> rows)
        {
            source.CompleteAllTrackedJobs();
            var context = DenseTransfer.Context.Of(source);
            DenseTransfer.Settle(source, rows, in context);
        }

        public static int Read(EntityManager manager, Entity entity, global::Tl.Playback* into, int capacity)
        {
            if (manager.HasChunkComponent<TimelineDenseChunk>(entity))
                manager.CompleteDependencyBeforeRO<TimelineDenseChunk>();
            var slots = manager.GetBuffer<Playback>(entity, true);
            var count = global::System.Math.Min(slots.Length, capacity);
            var raw = (global::Tl.Playback*)slots.GetUnsafeReadOnlyPtr();
            if (DenseSlots.IsDense(raw, count))
            {
                var dense = Dense(manager);
                if (dense.Space == null) return 0;
                DenseSlots.Read(dense.Space, dense.Clock, raw, count, into);
                return count;
            }
            var clock = manager.HasComponent<TimelineClock>(entity) ? manager.GetComponentData<TimelineClock>(entity).Value : (ushort)0;
            for (var i = 0; i < count; i++)
            {
                into[i] = raw[i];
                Decode(into + i, clock);
            }
            return count;
        }
    }

    internal static unsafe class DenseTransfer
    {
        internal struct Context
        {
            public TimelineDense Dense;
            public KindIndex Index;
            public uint Generation;
            public bool Owed;

            public static Context Of(EntityManager source)
            {
                var context = new Context { Dense = TimelineTicks.Dense(source) };
                using var query = source.CreateEntityQuery(ComponentType.ReadOnly<TimelineLibrary>());
                if (query.IsEmptyIgnoreFilter) return context;
                var library = query.GetSingleton<TimelineLibrary>();
                context.Index = library.Kinds;
                context.Generation = library.Generation;
                context.Owed = context.Dense.Space != null && context.Index.Dense != null && context.Index.Dense->Ready &&
                    context.Index.Dense->WalkSequence != context.Dense.Sequence;
                return context;
            }
        }

        public static void Settle(EntityManager manager, NativeArray<Entity> rows, in Context context)
        {
            for (var i = 0; i < rows.Length; i++)
            {
                var row = rows[i];
                if (!manager.HasBuffer<Playback>(row)) continue;
                var playback = manager.GetBuffer<Playback>(row, true);
                if (!DenseSlots.IsDense((global::Tl.Playback*)playback.GetUnsafeReadOnlyPtr(), playback.Length)) continue;
                if (context.Dense.Space == null) throw new global::System.InvalidOperationException("Tl: settling dense playback for transfer requires its source world's dense mapping.");
                if (context.Owed && !manager.HasBuffer<KindEntryProvenance>(row)) manager.AddComponent<KindEntryProvenance>(row);
                playback = manager.GetBuffer<Playback>(row);
                var slots = (global::Tl.Playback*)playback.GetUnsafePtr();
                if (context.Owed) AppendOwed(manager, row, slots, playback.Length, in context);
                DenseSlots.Settle(context.Dense.Space, slots, playback.Length, context.Dense.Clock);
                if (manager.HasComponent<TimelineHorizon>(row)) manager.SetComponentData(row, new TimelineHorizon());
            }
        }

        static void AppendOwed(EntityManager manager, Entity row, global::Tl.Playback* slots, int count, in Context context)
        {
            var dense = context.Index.Dense;
            if (dense->Lanes == 0) return;
            var clock = context.Dense.Clock;
            var step = (int)context.Dense.Direction;
            DenseSlots.Recovery(dense, step, out var leave, out var table);
            var cells = stackalloc uint[count];
            var from = (ushort)(clock - step);
            for (var i = 0; i < count; i++)
                cells[i] = slots[i].Timeline == 0 ? 0u : DenseSlots.OwedCell(dense, slots + i, leave, table, from, clock, step);
            for (var kinds = dense->Lanes; kinds != 0; kinds &= kinds - 1)
            {
                var kind = (int)global::Unity.Mathematics.math.tzcnt(kinds);
                var insertAt = 0;
                for (var i = 0; i < count; i++)
                    if (cells[i] != 0 && Append(manager, row, kind, (int)cells[i] - 1, slots[i].Timeline, (byte)i, insertAt, in context, out var added))
                        insertAt += added;
            }
        }

        static bool Append(EntityManager manager, Entity row, int kind, int cell, ushort timeline, byte slot, int insertAt, in Context context, out int added)
        {
            added = 0;
            var index = context.Index;
            var pv = index.PulseValuesTable + kind;
            if ((index.Bound >> kind & 1) == 0 || pv->Data == null || pv->Start == null || (uint)cell >= (uint)pv->Cells || timeline == 0 || timeline > index.TimelineCount) return false;
            var entryType = index.EntryTypes[kind];
            var activeType = index.ActiveTypes[kind];
            var enabledType = index.EnabledTypes[kind];
            if (!manager.HasComponent(row, entryType) || !manager.HasComponent(row, activeType) || !manager.HasComponent(row, enabledType) || !manager.IsComponentEnabled(row, enabledType)) return false;
            var provenance = index.PulseProvenance(cell, timeline);
            provenance.Batch = 1;
            if (manager.HasBuffer<TimelineRequest>(row) && manager.GetBuffer<TimelineRequest>(row, true).Length != 0 && manager.HasBuffer<DeferredKindPulse>(row))
            {
                provenance.Batch = (int)context.Generation;
                manager.GetBuffer<DeferredKindPulse>(row).Add(new DeferredKindPulse { Kind = (byte)kind, Slot = slot, Cell = cell, Timeline = timeline, Provenance = provenance });
                return false;
            }
            var first = pv->Start[cell];
            var count = pv->Start[cell + 1] - first;
            if (count <= 0) return false;
            var chunk = manager.GetChunk(row);
            var rowInChunk = RowOf(chunk, manager.GetEntityTypeHandle(), row);
            var entryHandle = manager.GetDynamicComponentTypeHandle(ComponentType.ReadWrite(entryType.TypeIndex));
            var buffer = chunk.GetUntypedBufferAccessor(ref entryHandle);
            var stride = index.EntryStride[kind];
            var length = buffer.GetBufferLength(rowInChunk);
            buffer.ResizeUninitialized(rowInChunk, length + count);
            var origin = (byte*)buffer.GetUnsafePtr(rowInChunk);
            UnsafeUtility.MemMove(origin + (long)(insertAt + count) * stride, origin + (long)insertAt * stride, (long)(length - insertAt) * stride);
            var sides = new KindEntrySides(manager.GetBuffer<KindEntryProvenance>(row), kind);
            sides.Insert(insertAt, count);
            var values = pv->Data + (long)first * pv->Stride;
            for (var p = 0; p < count; p++)
            {
                var destination = origin + (long)(insertAt + p) * stride;
                UnsafeUtility.MemClear(destination, stride);
                *(global::Tl.KindEntry*)destination = new global::Tl.KindEntry { Slot = slot, Timeline = timeline,
                    Flags = global::Tl.KindEntryFlags.Pulse | global::Tl.KindEntryFlags.Ready };
                sides.Set(insertAt + p, (global::Tl.KindEntry*)destination, index.FiringOffset(kind), provenance);
                UnsafeUtility.MemCpy(destination + index.ValueOffset(kind), values + (long)p * pv->Stride, pv->Stride);
            }
            if (length == 0) manager.SetComponentEnabled(row, activeType, true);
            added = count;
            return true;
        }

        static int RowOf(ArchetypeChunk chunk, EntityTypeHandle handle, Entity row)
        {
            var entities = chunk.GetNativeArray(handle);
            for (var i = 0; i < entities.Length; i++)
                if (entities[i] == row) return i;
            return -1;
        }

        public static void ForgetReturnPoints(EntityManager manager, NativeArray<Entity> rows)
        {
            for (var i = 0; i < rows.Length; i++)
            {
                var row = rows[i];
                if (!manager.HasBuffer<PlaybackSideState>(row) || !manager.HasBuffer<Playback>(row)) continue;
                var side = manager.GetBuffer<PlaybackSideState>(row);
                var playback = manager.GetBuffer<Playback>(row);
                var rowsOfSide = new PlaybackSideRows { Buffer = side };
                var slots = (global::Tl.Playback*)playback.GetUnsafePtr();
                var held = stackalloc byte[side.Length];
                var heldCount = 0;
                for (var s = 0; s < side.Length; s++)
                    if (!side[s].History.Empty && side[s].Slot < playback.Length) held[heldCount++] = side[s].Slot;
                for (var h = 0; h < heldCount; h++)
                    rowsOfSide.SetHistory(held[h], ref slots[held[h]], default);
            }
        }
    }
}
