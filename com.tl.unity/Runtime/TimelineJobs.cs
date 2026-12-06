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
                    var boundary = cells[i].Rate != 0 || global::Tl.PlaybackRules.HistoryBoundary(in cells[i], View.Timelines, View.TimelineCount);
                    var history = boundary ? side.Read(i).History : default;
                    var result = global::Tl.PlaybackRules.Step(ref cells[i], View.Timelines, View.TimelineCount, !Backward, ref history);
                    if (result == global::Tl.AdvanceResult.Kept)
                    {
                        if (boundary) side.SetHistory(i, history);
                        continue;
                    }
                    side.Clear(i);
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
    }

    public static partial class TimelineJobs
    {
        public static JobHandle ScheduleAdvance(ref SystemState state, EntityQuery query, global::Tl.LibraryView view, bool forward, JobHandle dependsOn)
        {
            var job = new TimelineAdvanceJob
            {
                View = view,
                PlaybackHandle = state.GetBufferTypeHandle<Playback>(false),
                SideHandle = state.GetBufferTypeHandle<PlaybackSideState>(false),
                Backward = !forward,
            };
            return job.ScheduleParallel(query, dependsOn);
        }
    }
}
