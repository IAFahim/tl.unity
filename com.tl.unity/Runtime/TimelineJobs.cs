using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Entities;
using Unity.Jobs;

namespace Tl.Unity
{
    [BurstCompile]
    public unsafe partial struct TimelineAdvanceJob : IJobChunk
    {
        [global::Unity.Collections.LowLevel.Unsafe.NativeDisableUnsafePtrRestriction] public global::Tl.LibraryView View;
        public BufferTypeHandle<Playback> PlaybackHandle;
        public BufferTypeHandle<PlaybackSideState> SideHandle;
        public bool Backward;
        internal bool OwnsHistory;
        public uint Generation;
        [NativeDisableContainerSafetyRestriction] internal EntityTypeHandle EntityHandle;

        public void Execute(in ArchetypeChunk chunk, int unfilteredChunkIndex, bool useEnabledMask, in global::Unity.Burst.Intrinsics.v128 chunkEnabledMask)
        {
            var playbacks = chunk.GetBufferAccessor(ref PlaybackHandle);
            var sides = chunk.Has(ref SideHandle) ? chunk.GetBufferAccessor(ref SideHandle) : default;
            for (var row = 0; row < chunk.Count; row++)
            {
                var slots = playbacks[row];
                var cells = (global::Tl.Playback*)slots.GetUnsafePtr();
                var length = slots.Length;
                var removed = false;
                var side = new PlaybackSideRows { Buffer = sides.Length == 0 ? default : sides[row] };
                for (var i = 0; i < length; i++)
                {
                    if (cells[i].Timeline == 0) continue;
                    var result = cells[i].Rate == 0 && global::Tl.PlaybackRules.TryAdvance(ref cells[i], View.Timelines, View.TimelineCount, !Backward) ? global::Tl.AdvanceResult.Kept : AdvanceBoundary(ref cells[i], i, ref side, in chunk, row);
                    if (result == global::Tl.AdvanceResult.Kept) continue;
                    if ((cells[i].Flags & global::Tl.PlaybackFlags.HasSideState) != 0) side.Clear(i);
                    cells[i] = default;
                    removed = true;
                }
                if (!removed)
                    continue;
                while (length > 0 && cells[length - 1].Timeline == 0)
                    length--;
                slots.ResizeUninitialized(length);
            }
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        global::Tl.AdvanceResult AdvanceBoundary(ref global::Tl.Playback slot, int index, ref PlaybackSideRows side, in ArchetypeChunk chunk, int row)
        {
            if ((slot.Flags & global::Tl.PlaybackFlags.HasSideState) == 0 && (View.NoNext || (uint)(slot.Timeline - 1) >= (uint)View.TimelineCount || View.Timelines[slot.Timeline - 1].Next == 0))
                return global::Tl.PlaybackRules.Step(ref slot, View.Timelines, View.TimelineCount, !Backward);
            var hasOwner = OwnsHistory || HasEntityHandle(EntityHandle);
            var history = side.HistoryOf(index, Generation, in chunk, EntityHandle, row, hasOwner);
            var result = global::Tl.PlaybackRules.Step(ref slot, View.Timelines, View.TimelineCount, !Backward, ref history);
            if (result == global::Tl.AdvanceResult.Kept) side.SetOwnedHistory(index, ref slot, history, Generation, in chunk, EntityHandle, row, hasOwner);
            return result;
        }

        static bool HasEntityHandle(EntityTypeHandle handle)
        {
            var absent = default(EntityTypeHandle);
            return UnsafeUtility.MemCmp(&handle, &absent, sizeof(EntityTypeHandle)) != 0;
        }
    }

    public static partial class TimelineJobs
    {
        public static unsafe JobHandle ScheduleAdvance(ref SystemState state, EntityQuery query, global::Tl.LibraryView view, bool forward, JobHandle dependsOn)
        {
            var published = state.GetEntityQuery(ComponentType.ReadOnly<TimelineLibrary>());
            uint generation = 0;
            if (published.TryGetSingleton<TimelineLibrary>(out var library) &&
                library.View.Timelines == view.Timelines && library.View.TimelineCount == view.TimelineCount)
            {
                library.Validate();
                generation = library.Generation;
            }
            return ScheduleAdvance(ref state, query, view, forward, dependsOn, generation);
        }

        internal static JobHandle ScheduleAdvance(ref SystemState state, EntityQuery query, global::Tl.LibraryView view, bool forward, JobHandle dependsOn, uint generation)
        {
            var job = new TimelineAdvanceJob
            {
                View = view,
                PlaybackHandle = state.GetBufferTypeHandle<Playback>(false),
                SideHandle = state.GetBufferTypeHandle<PlaybackSideState>(false),
                EntityHandle = state.GetEntityTypeHandle(),
                OwnsHistory = true,
                Backward = !forward,
                Generation = generation,
            };
            return job.ScheduleParallel(query, dependsOn);
        }
    }
}
