using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Entities;
using Unity.Jobs;

namespace Tl.Unity
{
    [UpdateInGroup(typeof(TlSimulationGroup))]
    public partial class TimelineSimulationGroup : ComponentSystemGroup
    {
    }

    [BurstCompile]
    [UpdateInGroup(typeof(TimelineSimulationGroup))]
    public partial struct TimelineRequestSystem : ISystem
    {
        EntityQuery _requestQuery;
        EntityQuery _closedQuery;
        EntityQuery _bare;
        int _sequence;
        int _steps;

        [BurstCompile]
        public void OnCreate(ref SystemState state)
        {
            _requestQuery = new EntityQueryBuilder(Allocator.Temp).WithAll<TimelineRequest>().WithAllRW<Playback>().Build(ref state);
            _bare = new EntityQueryBuilder(Allocator.Temp).WithAll<Playback>().WithAbsent<PlaybackSideState>().Build(ref state);
            _closedQuery = new EntityQueryBuilder(Allocator.Temp).WithAll<TimelineLibrary>().WithAllRW<ClosedPlayback>().Build(ref state);
            state.RequireForUpdate<TimelineLibrary>();
        }

        [BurstCompile]
        public unsafe void OnUpdate(ref SystemState state)
        {
            var library = SystemAPI.GetSingleton<TimelineLibrary>();
            library.Validate();
            if (library.Kinds.KindCount != 0)
                return;
            var view = library.View;
            if (!_bare.IsEmptyIgnoreFilter) state.EntityManager.AddComponent<PlaybackSideState>(_bare);
            var sweep = (++_steps & 63) == 0;
            if (_requestQuery.IsEmptyIgnoreFilter)
                return;
            var entities = _requestQuery.ToEntityArray(Allocator.Temp);
            var manager = state.EntityManager;
            var gathered = new NativeList<global::Tl.RequestRecord>(entities.Length * 2, Allocator.Temp);
            for (var e = 0; e < entities.Length; e++)
            {
                var requests = manager.GetBuffer<TimelineRequest>(entities[e]);
                if (sweep && requests.Length == 0 && requests.Capacity != 0) requests.TrimExcess();
                for (var r = 0; r < requests.Length; r++)
                    gathered.Add(new global::Tl.RequestRecord(entities[e].Index, requests[r].Slot, requests[r].Timeline, requests[r].At, requests[r].Op, _sequence++, requests[r].InstanceKey));
            }
            if (gathered.IsEmpty)
                return;
            var scratch = new NativeArray<global::Tl.RequestRecord>(gathered.Length, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
            global::Tl.RequestQueue.Sort((global::Tl.RequestRecord*)gathered.GetUnsafePtr(), gathered.Length, (global::Tl.RequestRecord*)scratch.GetUnsafePtr());
            var closed = new NativeList<ClosedPlayback>(gathered.Length, Allocator.Temp);
            var byIndex = new NativeHashMap<int, Entity>(entities.Length, Allocator.Temp);
            for (var e = 0; e < entities.Length; e++)
                byIndex[entities[e].Index] = entities[e];
            for (var i = 0; i < gathered.Length; i++)
            {
                var entry = gathered[i];
                if (!byIndex.TryGetValue(entry.Entity, out var target))
                    continue;
                var slots = new PlaybackSlots(manager.GetBuffer<Playback>(target), entry.Entity, closed, manager.GetBuffer<PlaybackSideState>(target));
                global::Tl.PlaybackRules.Apply(ref slots, view.Timelines, view.TimelineCount, entry.Op, entry.Timeline, entry.At, entry.InstanceKey);
                if (entry.Op == global::Tl.RequestOp.Reset) manager.GetBuffer<Playback>(target).Clear();
                manager.GetBuffer<TimelineRequest>(target).Clear();
            }
            if (closed.Length == 0)
                return;
            var holders = _closedQuery.ToEntityArray(Allocator.Temp);
            if (holders.Length == 0)
                return;
            var sink = manager.GetBuffer<ClosedPlayback>(holders[0]);
            for (var i = 0; i < closed.Length; i++)
                sink.Add(closed[i]);
        }
    }

    [BurstCompile]
    [UpdateInGroup(typeof(TimelineSimulationGroup))]
    [UpdateAfter(typeof(TimelineRequestSystem))]
    public partial struct TimelineAdvanceSystem : ISystem
    {
        EntityQuery _playbackQuery;
        BufferTypeHandle<Playback> _playback;
        BufferTypeHandle<PlaybackSideState> _side;
        EntityTypeHandle _entities;

        [BurstCompile]
        public void OnCreate(ref SystemState state)
        {
            _playback = state.GetBufferTypeHandle<Playback>(false);
            _side = state.GetBufferTypeHandle<PlaybackSideState>(false);
            _entities = state.GetEntityTypeHandle();
            _playbackQuery = new EntityQueryBuilder(Allocator.Temp).WithAllRW<Playback>().Build(ref state);
            state.RequireForUpdate<TimelineLibrary>();
        }

        [BurstCompile]
        public void OnUpdate(ref SystemState state)
        {
            var library = SystemAPI.GetSingleton<TimelineLibrary>();
            library.Validate();
            if (library.Kinds.KindCount != 0)
                return;
            var view = library.View;
            var forward = !SystemAPI.TryGetSingleton<TimelineStep>(out var step) || step.Forward;
            _playback.Update(ref state);
            _side.Update(ref state);
            _entities.Update(ref state);
            state.Dependency = TimelineJobs.ScheduleAdvance(_playbackQuery, view, forward, state.Dependency, library.Generation, _playback, _side, _entities);
        }
    }

    [BurstCompile]
    [UpdateInGroup(typeof(TimelineSimulationGroup))]
    [UpdateAfter(typeof(TimelineAdvanceSystem))]
    public partial struct TimelineEventSystem : ISystem
    {
        EntityQuery _closedQuery;
        BufferTypeHandle<ClosedPlayback> _closed;

        [BurstCompile]
        public void OnCreate(ref SystemState state)
        {
            _closedQuery = new EntityQueryBuilder(Allocator.Temp).WithAllRW<ClosedPlayback>().Build(ref state);
            _closed = state.GetBufferTypeHandle<ClosedPlayback>(false);
            state.RequireForUpdate(_closedQuery);
        }

        [BurstCompile]
        public void OnUpdate(ref SystemState state)
        {
            _closed.Update(ref state);
            state.Dependency = new ClearClosedJob { Closed = _closed }.ScheduleParallel(_closedQuery, state.Dependency);
        }

        [BurstCompile]
        struct ClearClosedJob : IJobChunk
        {
            public BufferTypeHandle<ClosedPlayback> Closed;

            public void Execute(in ArchetypeChunk chunk, int unfilteredChunkIndex, bool useEnabledMask, in global::Unity.Burst.Intrinsics.v128 chunkEnabledMask)
            {
                var buffers = chunk.GetBufferAccessor(ref Closed);
                for (var i = 0; i < chunk.Count; i++)
                    buffers[i].Clear();
            }
        }
    }
}
