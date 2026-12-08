using Unity.Collections;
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
        }

        public static void CopyEntitiesFrom(EntityManager destination, EntityManager source, NativeArray<Entity> rows, NativeArray<Entity> copies = default)
        {
            SettleForTransfer(source, rows);
            destination.CopyEntitiesFrom(source, rows, copies);
        }

        public static void SettleForTransfer(EntityManager source, NativeArray<Entity> rows)
        {
            source.CompleteAllTrackedJobs();
            var dense = Dense(source);
            for (var i = 0; i < rows.Length; i++)
            {
                var row = rows[i];
                if (!source.HasBuffer<Playback>(row)) continue;
                var playback = source.GetBuffer<Playback>(row, true);
                if (!DenseSlots.IsDense((global::Tl.Playback*)playback.GetUnsafeReadOnlyPtr(), playback.Length)) continue;
                if (dense.Space == null) throw new global::System.InvalidOperationException("Tl: settling dense playback for transfer requires its source world's dense mapping.");
                playback = source.GetBuffer<Playback>(row);
                DenseSlots.Settle(dense.Space, (global::Tl.Playback*)playback.GetUnsafePtr(), playback.Length, dense.Clock);
                if (source.HasComponent<TimelineHorizon>(row)) source.SetComponentData(row, new TimelineHorizon());
            }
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
}
