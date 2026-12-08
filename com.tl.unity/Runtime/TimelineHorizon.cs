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
            => TryDense(manager, out var dense) ? dense : default;

        static bool TryDense(EntityManager manager, out TimelineDense dense)
        {
            using var builder = new EntityQueryBuilder(Allocator.Temp).WithAll<TimelineDense>().WithOptions(EntityQueryOptions.IncludeSystems);
            using var query = builder.Build(manager);
            if (query.IsEmptyIgnoreFilter)
            {
                dense = default;
                return false;
            }
            dense = query.GetSingleton<TimelineDense>();
            return true;
        }

        public static void MoveEntitiesFrom(EntityManager destination, out NativeArray<Entity> moved, EntityManager source, EntityQuery query)
        {
            source.CompleteAllTrackedJobs();
            destination.CompleteAllTrackedJobs();
            using var rows = query.ToEntityArray(Allocator.Temp);
            var context = DenseTransfer.Context.Of(source);
            var appended = DenseTransfer.Settle(source, rows, in context);
            destination.MoveEntitiesFrom(out moved, source, query);
            DenseTransfer.MarkHeld(destination, in context.Index, appended);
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
                var appended = DenseTransfer.Settle(destination, made, in context);
                DenseTransfer.MarkHeld(destination, in context.Index, appended);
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
            var appended = DenseTransfer.Settle(source, rows, in context);
            DenseTransfer.MarkHeld(source, in context.Index, appended);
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
                if (!TryDense(manager, out var dense) || dense.Retired) return 0;
                if (dense.Space == null)
                    throw new global::System.InvalidOperationException("Tl: dense playback slots require an initialized dense space before reading.");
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
            public ulong Lanes;
            public bool Wrap;

            public static Context Of(EntityManager source)
            {
                var clock = TimelineTicks.Dense(source);
                using var query = source.CreateEntityQuery(ComponentType.ReadOnly<TimelineLibrary>());
                var index = query.IsEmptyIgnoreFilter ? default : query.GetSingleton<TimelineLibrary>().Kinds;
                return Of(in clock, in index);
            }

            internal static Context Of(in TimelineDense clock, in KindIndex index)
            {
                var context = new Context { Dense = clock, Index = index };
                var dense = index.Dense;
                if (clock.Space != null && dense != null && dense->Ready && !dense->DispatchingCarriedPulses)
                {
                    context.Wrap = dense->WalkSequence != clock.Sequence;
                    context.Lanes = context.Wrap ? dense->Lanes : dense->Lanes & ~dense->Dispatch.WalkedLanes;
                }
                return context;
            }
        }

        public static ulong Settle(EntityManager manager, NativeArray<Entity> rows, in Context context)
        {
            ulong appended = 0;
            var cells = stackalloc uint[KindDense.MaxSlots];
            for (var i = 0; i < rows.Length; i++)
            {
                var row = rows[i];
                if (!manager.HasBuffer<Playback>(row)) continue;
                var playback = manager.GetBuffer<Playback>(row, true);
                if (!DenseSlots.IsDense((global::Tl.Playback*)playback.GetUnsafeReadOnlyPtr(), playback.Length)) continue;
                if (context.Dense.Space == null) throw new global::System.InvalidOperationException("Tl: settling dense playback for transfer requires its source world's dense mapping.");
                playback = manager.GetBuffer<Playback>(row);
                var slots = (global::Tl.Playback*)playback.GetUnsafePtr();
                if ((context.Wrap || context.Lanes != 0) && !DenseSlots.HasExactPulses(slots))
                    appended |= AppendOwed(manager, row, slots, playback.Length, cells, in context);
                DenseSlots.Settle(context.Dense.Space, slots, playback.Length, context.Dense.Clock);
                if (manager.HasComponent<TimelineHorizon>(row)) manager.SetComponentData(row, new TimelineHorizon());
                if (manager.HasChunkComponent<TimelineDenseChunk>(row))
                {
                    var chunk = manager.GetChunk(row);
                    var info = manager.GetChunkComponentData<TimelineDenseChunk>(chunk);
                    info.Dense0 = 0;
                    info.Dense1 = 0;
                    manager.SetChunkComponentData(chunk, info);
                }
            }
            return appended;
        }

        internal static void CaptureForPublication(EntityManager manager, EntityQuery rows, in TimelineDense clock, in KindIndex source, in KindIndex target)
        {
            if (source.Publication == 0 || clock.Space == null) return;
            var context = Context.Of(in clock, in source);
            if (!context.Wrap && context.Lanes == 0) return;
            var cells = stackalloc uint[KindDense.MaxSlots];
            var handle = manager.GetBufferTypeHandle<Playback>(false);
            var entities = manager.GetEntityTypeHandle();
            using var chunks = rows.ToArchetypeChunkArray(Allocator.Temp);
            ulong appended = 0;
            foreach (var chunk in chunks)
            {
                var buffers = chunk.GetBufferAccessorRO(ref handle);
                var ids = chunk.GetNativeArray(entities);
                for (var row = 0; row < chunk.Count; row++)
                {
                    var buffer = buffers[row];
                    var slots = (global::Tl.Playback*)buffer.GetUnsafeReadOnlyPtr();
                    if (!DenseSlots.IsDense(slots, buffer.Length) || DenseSlots.HasExactPulses(slots)) continue;
                    buffer = chunk.GetBufferAccessor(ref handle)[row];
                    slots = (global::Tl.Playback*)buffer.GetUnsafePtr();
                    appended |= AppendOwed(manager, ids[row], slots, buffer.Length, cells, in context, row, publishing: true);
                }
            }
            MarkHeld(in source, in target, appended);
        }

        static ulong AppendOwed(EntityManager manager, Entity row, global::Tl.Playback* slots, int count, uint* cells, in Context context, int rowInChunk = -1, bool publishing = false)
        {
            var dense = context.Index.Dense;
            var n = global::System.Math.Min(count, KindDense.MaxSlots);
            var clock = context.Dense.Clock;
            var step = (int)context.Dense.Direction;
            DenseSlots.Recovery(dense, step, out var leave, out var table);
            var from = (ushort)(clock - step);
            for (var i = 0; i < n; i++)
                cells[i] = slots[i].Timeline == 0 ? 0u : DenseSlots.OwedCell(dense, slots + i, leave, table, from, clock, step, context.Lanes, context.Wrap);
            ulong appended = 0;
            for (var kinds = context.Lanes; kinds != 0; kinds &= kinds - 1)
            {
                var kind = (int)global::Unity.Mathematics.math.tzcnt(kinds);
                var insertAt = 0;
                for (var i = 0; i < n; i++)
                    if (cells[i] != 0 && Append(manager, row, kind, (int)cells[i] - 1, slots[i].Timeline, (byte)i, insertAt, in context, rowInChunk, publishing, out var added))
                        insertAt += added;
                if (insertAt != 0) appended |= 1ul << kind;
            }
            return appended;
        }

        static bool Append(EntityManager manager, Entity row, int kind, int cell, ushort timeline, byte slot, int insertAt, in Context context, int rowInChunk, bool publishing, out int added)
        {
            added = 0;
            var index = context.Index;
            var pv = index.PulseValuesTable + kind;
            if ((index.Bound >> kind & 1) == 0 || pv->Data == null || pv->Start == null || (uint)cell >= (uint)pv->Cells || timeline == 0 || timeline > index.TimelineCount) return false;
            var entryType = index.EntryTypes[kind];
            var activeType = index.ActiveTypes[kind];
            var enabledType = index.EnabledTypes[kind];
            if (!manager.HasComponent(row, entryType) || !manager.HasComponent(row, activeType) || !manager.HasComponent(row, enabledType)) return false;
            if (!publishing && !manager.IsComponentEnabled(row, enabledType)) return false;
            var first = pv->Start[cell];
            var count = pv->Start[cell + 1] - first;
            if (count <= 0) return false;
            var provenance = index.PulseProvenance(cell, timeline);
            var chunk = manager.GetChunk(row);
            if (rowInChunk < 0) rowInChunk = RowOf(chunk, manager.GetEntityTypeHandle(), row);
            var entryHandle = manager.GetDynamicComponentTypeHandle(ComponentType.ReadWrite(entryType.TypeIndex));
            var buffer = chunk.GetUntypedBufferAccessor(ref entryHandle);
            var stride = index.EntryStride[kind];
            var length = buffer.GetBufferLength(rowInChunk);
            buffer.ResizeUninitialized(rowInChunk, length + count);
            var origin = (byte*)buffer.GetUnsafePtr(rowInChunk);
            UnsafeUtility.MemMove(origin + (long)(insertAt + count) * stride, origin + (long)insertAt * stride, (long)(length - insertAt) * stride);
            if (length != 0 && manager.HasBuffer<KindEntryProvenance>(row))
                new KindEntrySides(manager.GetBuffer<KindEntryProvenance>(row), kind).Insert(insertAt, count);
            var firingOffset = index.FiringOffset(kind);
            var valueOffset = index.ValueOffset(kind);
            var values = pv->Data + (long)first * pv->Stride;
            for (var p = 0; p < count; p++)
            {
                var destination = origin + (long)(insertAt + p) * stride;
                UnsafeUtility.MemClear(destination, stride);
                *(global::Tl.KindEntry*)destination = new global::Tl.KindEntry { Slot = slot, Timeline = timeline,
                    Flags = global::Tl.KindEntryFlags.Pulse | global::Tl.KindEntryFlags.Ready };
                KindEntrySides.SetFiring((global::Tl.KindEntry*)destination, firingOffset, provenance);
                UnsafeUtility.MemCpy(destination + valueOffset, values + (long)p * pv->Stride, pv->Stride);
            }
            if (length == 0) manager.SetComponentEnabled(row, activeType, true);
            added = count;
            return true;
        }

        public static void MarkHeld(EntityManager manager, in KindIndex source, ulong mask)
        {
            if (mask == 0) return;
            using var query = manager.CreateEntityQuery(ComponentType.ReadOnly<TimelineLibrary>());
            if (query.IsEmptyIgnoreFilter) return;
            var target = query.GetSingleton<TimelineLibrary>().Kinds;
            MarkHeld(in source, in target, mask);
        }

        static void MarkHeld(in KindIndex source, in KindIndex target, ulong mask)
        {
            if (target.HeldBufferKinds == null) return;
            for (var kinds = mask; kinds != 0; kinds &= kinds - 1)
            {
                var srcKind = (int)global::Unity.Mathematics.math.tzcnt(kinds);
                var dstKind = target.KindOf(KindIndex.IdOf(source.Sec.NameOf(srcKind)));
                if ((uint)dstKind < (uint)target.KindCount) target.HeldBufferKinds[dstKind] = 1;
            }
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
                if (manager.GetBuffer<PlaybackSideState>(row, true).Length == 0) continue;
                var side = manager.GetBuffer<PlaybackSideState>(row);
                var playback = manager.GetBuffer<Playback>(row);
                var slots = (global::Tl.Playback*)playback.GetUnsafePtr();
                var length = playback.Length;
                for (var s = side.Length - 1; s >= 0; s--)
                {
                    var entry = side[s];
                    if (entry.Slot >= length)
                    {
                        side.RemoveAtSwapBack(s);
                        continue;
                    }
                    if (entry.History.Empty) continue;
                    if (entry.InstanceKey == 0)
                    {
                        side.RemoveAtSwapBack(s);
                        slots[entry.Slot].Flags &= ~global::Tl.PlaybackFlags.HasSideState;
                    }
                    else
                    {
                        entry.History = default;
                        entry.Stamp(default);
                        side[s] = entry;
                        slots[entry.Slot].Flags |= global::Tl.PlaybackFlags.HasSideState;
                    }
                }
            }
        }
    }
}
