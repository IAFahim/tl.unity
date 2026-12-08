using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Entities;
using Unity.Jobs;

namespace Tl.Unity
{
    public unsafe struct TimelineKindTick : IComponentData
    {
        [NativeDisableUnsafePtrRestriction] internal UnsafeList<KindPulseSender>* Senders;
        [NativeDisableUnsafePtrRestriction] internal UnsafeList<JobHandle>* Writers;
        [NativeDisableUnsafePtrRestriction] internal int* Counters;
        [NativeDisableUnsafePtrRestriction] internal JobHandle* Last;

        public bool IsCreated => Counters != null;

        public int DroppedPulses => Counter(KindCounter.DroppedPulses);

        public int DroppedStarts => Counter(KindCounter.DroppedStarts);

        public int ManagedRuns => Counter(KindCounter.ManagedRuns);

        int Counter(int index)
        {
            Last->Complete();
            return Counters[index];
        }

        public KindPulseSender BeginPulses(int foreachCount)
        {
            var sender = new KindPulseSender(foreachCount, Allocator.Persistent);
            Senders->Add(sender);
            return sender;
        }

        public void AddPulseWriter(JobHandle writer)
        {
            Writers->Add(writer);
        }

        internal static TimelineKindTick Create()
        {
            var tick = default(TimelineKindTick);
            tick.Senders = UnsafeList<KindPulseSender>.Create(4, Allocator.Persistent);
            tick.Writers = UnsafeList<JobHandle>.Create(4, Allocator.Persistent);
            var bytes = KindCounter.Count * sizeof(int);
            tick.Counters = (int*)UnsafeUtility.Malloc(bytes, 16, Allocator.Persistent);
            UnsafeUtility.MemClear(tick.Counters, bytes);
            tick.Last = (JobHandle*)UnsafeUtility.Malloc(sizeof(JobHandle), 16, Allocator.Persistent);
            *tick.Last = default;
            return tick;
        }

        internal void Dispose()
        {
            if (!IsCreated)
                return;
            for (var i = 0; i < Senders->Length; i++)
                Senders->ElementAt(i).Dispose();
            UnsafeList<KindPulseSender>.Destroy(Senders);
            UnsafeList<JobHandle>.Destroy(Writers);
            UnsafeUtility.Free(Counters, Allocator.Persistent);
            UnsafeUtility.Free(Last, Allocator.Persistent);
            this = default;
        }
    }

    public struct TimelineKindClock : IComponentData
    {
        public ushort Now;
        public int GlideStepDir;
        public int GlideLimit;
    }

    [BurstCompile]
    [UpdateInGroup(typeof(TimelineSimulationGroup))]
    [UpdateAfter(typeof(TimelineRequestSystem))]
    [UpdateAfter(typeof(TimelineAdvanceSystem))]
    public unsafe partial struct TimelineKindTickSystem : ISystem
    {
        EntityQuery _query;
        BufferTypeHandle<Playback> _playbackHandle;
        BufferTypeHandle<TimelineRequest> _requestHandle;
        ComponentTypeHandle<TimelinePlaying> _playingHandle;
        ComponentTypeHandle<TimelineHorizon> _horizonHandle;
        ComponentTypeHandle<TimelineClock> _clockHandle;
        BufferTypeHandle<PlaybackDue> _dueHandle;
        BufferTypeHandle<PlaybackSideState> _sideHandle;
        BufferTypeHandle<PlaybackCrossing> _crossingHandle;
        BufferTypeHandle<DeferredKindPulse> _deferredHandle;
        BufferTypeHandle<KindEntryProvenance> _provenanceHandle;
        BufferLookup<TimelineRequest> _requests;
        BufferLookup<DeferredKindPulse> _deferred;
        BufferLookup<KindEntryProvenance> _provenance;
        EntityTypeHandle _entityHandle;
        EntityStorageInfoLookup _storage;
        KindHandleSet _handles;
        KindEnableHandles _enableHandles;
        ulong _pulseKinds;
        TimelineKindTick _tick;
        uint _bound;
        bool _isBound;
        int _requestOrderVersion;
        uint _glideGeneration;
        ulong _glideIndex;
        SystemHandle _denseHandle;
        TimelineDenseStateSystem* _denseState;
        EntityQuery _leaving, _bare, _noSide, _noCrossings, _noDeferred, _noProvenance;
        ComponentTypeHandle<TimelineDenseChunk> _denseChunkHandle;
        ComponentTypeHandle<TimelineParamRow> _paramRowHandle;
        EntityQuery _params;
        NativeQueue<Entity> _resets;
        NativeHashSet<Entity> _resetSet;

        public void OnCreate(ref SystemState state)
        {
            _tick = TimelineKindTick.Create();
            _resets = new NativeQueue<Entity>(Allocator.Persistent);
            _resetSet = new NativeHashSet<Entity>(16, Allocator.Persistent);
            state.EntityManager.AddComponentData(state.SystemHandle, _tick);
            state.EntityManager.AddComponentData(state.SystemHandle, new TimelineKindClock());
            state.EntityManager.AddComponentData(state.SystemHandle, TimelineGlide.Default);
            _denseHandle = state.World.GetOrCreateSystem<TimelineDenseStateSystem>();
            _denseState = (TimelineDenseStateSystem*)UnsafeUtility.AddressOf(ref state.WorldUnmanaged.GetUnsafeSystemRef<TimelineDenseStateSystem>(_denseHandle));
            _query = new EntityQueryBuilder(Allocator.Temp)
                .WithAllRW<Playback>()
                .WithAllRW<TimelineRequest>()
                .WithAllRW<TimelinePlaying>()
                .WithOptions(EntityQueryOptions.IgnoreComponentEnabledState)
                .Build(ref state);
            _leaving = new EntityQueryBuilder(Allocator.Temp)
                .WithAllRW<Playback>()
                .WithAny<Disabled, Prefab>()
                .WithOptions(EntityQueryOptions.IncludeDisabledEntities | EntityQueryOptions.IncludePrefab | EntityQueryOptions.IgnoreComponentEnabledState)
                .AddAdditionalQuery()
                .WithAllRW<Playback>()
                .WithAbsent<TimelinePlaying>()
                .WithOptions(EntityQueryOptions.IgnoreComponentEnabledState)
                .AddAdditionalQuery()
                .WithAllRW<Playback>()
                .WithAbsent<TimelineRequest>()
                .WithOptions(EntityQueryOptions.IgnoreComponentEnabledState)
                .Build(ref state);
            _leaving.SetChangedVersionFilter(ComponentType.ReadOnly<Playback>());
            _leaving.AddOrderVersionFilter();
            _bare = new EntityQueryBuilder(Allocator.Temp)
                .WithAll<Playback, TimelineRequest, TimelinePlaying>()
                .WithNoneChunkComponent<TimelineDenseChunk>()
                .WithOptions(EntityQueryOptions.IgnoreComponentEnabledState)
                .Build(ref state);
            _noSide = Missing<PlaybackSideState>(ref state);
            _noCrossings = Missing<PlaybackCrossing>(ref state);
            _noDeferred = Missing<DeferredKindPulse>(ref state);
            _noProvenance = Missing<KindEntryProvenance>(ref state);
            _denseChunkHandle = state.GetComponentTypeHandle<TimelineDenseChunk>(false);
            _paramRowHandle = state.GetComponentTypeHandle<TimelineParamRow>(true);
            _params = state.GetEntityQuery(ComponentType.ReadOnly<TimelineParams>());
            _playbackHandle = state.GetBufferTypeHandle<Playback>(false);
            _requestHandle = state.GetBufferTypeHandle<TimelineRequest>(false);
            _playingHandle = state.GetComponentTypeHandle<TimelinePlaying>(false);
            _horizonHandle = state.GetComponentTypeHandle<TimelineHorizon>(false);
            _clockHandle = state.GetComponentTypeHandle<TimelineClock>(false);
            _dueHandle = state.GetBufferTypeHandle<PlaybackDue>(false);
            _entityHandle = state.GetEntityTypeHandle();
            _sideHandle = state.GetBufferTypeHandle<PlaybackSideState>(false);
            _crossingHandle = state.GetBufferTypeHandle<PlaybackCrossing>(false);
            _deferredHandle = state.GetBufferTypeHandle<DeferredKindPulse>(false);
            _provenanceHandle = state.GetBufferTypeHandle<KindEntryProvenance>(false);
            _requests = state.GetBufferLookup<TimelineRequest>(true);
            _deferred = state.GetBufferLookup<DeferredKindPulse>(false);
            _provenance = state.GetBufferLookup<KindEntryProvenance>(false);
            _storage = state.GetEntityStorageInfoLookup();
            state.RequireForUpdate<TimelineLibrary>();
            state.RequireForUpdate<TimelineStep>();
        }

        static EntityQuery Missing<T>(ref SystemState state) where T : unmanaged, IBufferElementData
            => new EntityQueryBuilder(Allocator.Temp).WithAll<Playback, TimelinePlaying, TimelineRequest>().WithAbsent<T>()
                .WithOptions(EntityQueryOptions.IgnoreComponentEnabledState).Build(ref state);

        public void OnDestroy(ref SystemState state)
        {
            state.CompleteDependency();
            _tick.Dispose();
            _resets.Dispose();
            _resetSet.Dispose();
        }

        void Bind(ref SystemState state, in KindIndex index)
        {
            var set = default(KindHandleSet);
            _enableHandles = default;
            _pulseKinds = 0;
            for (var k = 0; k < index.KindCount; k++)
            {
                if ((index.Bound & (1ul << k)) == 0) continue;
                KindHandleSet.Put(ref set, k, state.GetDynamicComponentTypeHandle(index.EntryTypes[k]), state.GetDynamicComponentTypeHandle(index.ActiveTypes[k]));
                if (index.Sec.Kinds[k].Accepts == 0) continue;
                KindEnableHandles.At(ref _enableHandles, k) = state.GetDynamicComponentTypeHandle(index.EnabledTypes[k]);
                _pulseKinds |= 1ul << k;
            }
            _handles = set;
            _isBound = true;
        }

        [BurstCompile]
        public void OnUpdate(ref SystemState state)
        {
            var library = SystemAPI.GetSingleton<TimelineLibrary>();
            library.Validate();
            if (library.Kinds.KindCount == 0)
                return;
            var index = library.Kinds;
            var identity = (ulong)index.WindowStep;
            if (!_isBound || _bound != library.Generation)
            {
                state.CompleteDependency();
                Bind(ref state, in index);
                _bound = library.Generation;
            }
            if (!_noSide.IsEmptyIgnoreFilter) state.EntityManager.AddComponent<PlaybackSideState>(_noSide);
            if (!_noCrossings.IsEmptyIgnoreFilter) state.EntityManager.AddComponent<PlaybackCrossing>(_noCrossings);
            if (!_noDeferred.IsEmptyIgnoreFilter) state.EntityManager.AddComponent<DeferredKindPulse>(_noDeferred);
            if (!_noProvenance.IsEmptyIgnoreFilter) state.EntityManager.AddComponent<KindEntryProvenance>(_noProvenance);
            if (!_bare.IsEmptyIgnoreFilter)
                state.EntityManager.AddComponent(_bare, ComponentType.ChunkComponent<TimelineDenseChunk>());
            KindHandleSet.Update(ref _handles, ref state, index.KindCount);
            for (var kinds = _pulseKinds; kinds != 0; kinds &= kinds - 1)
                KindEnableHandles.At(ref _enableHandles, (int)global::Unity.Mathematics.math.tzcnt(kinds)).Update(ref state);
            _denseChunkHandle.Update(ref state);
            _paramRowHandle.Update(ref state);
            _playbackHandle.Update(ref state);
            _requestHandle.Update(ref state);
            _playingHandle.Update(ref state);
            _horizonHandle.Update(ref state);
            _clockHandle.Update(ref state);
            _dueHandle.Update(ref state);
            _entityHandle.Update(ref state);
            var clock = state.EntityManager.GetComponentData<TimelineKindClock>(state.SystemHandle);
            var now = (ushort)((clock.Now + 1) & TimelineTicks.Mask);
            var dense = state.EntityManager.GetComponentData<TimelineDense>(_denseHandle);
            var denseStep = SystemAPI.GetSingleton<TimelineStep>().Forward ? 1 : -1;
            var denseForget = dense.Direction != denseStep;
            var walked = index.Dense != null && index.Dense->WalkSequence == dense.Sequence;
            var recoverLanes = index.Dense != null ? (walked ? index.Dense->Lanes & ~index.Dense->Dispatch.WalkedLanes : index.Dense->Lanes) : 0ul;
            var needRecover = (!walked || recoverLanes != 0) && dense.Space != null && index.Dense != null && index.Dense->Ready && !index.Dense->DispatchingCarriedPulses &&
                _denseState->Index == identity && _denseState->Generation == library.Generation;
            var inlineRecover = needRecover && !_denseState->Stale && _denseState->Space != null && index.Dense->BuiltEpoch == index.Dense->TableEpoch;
            if (needRecover && !inlineRecover)
                state.Dependency = new KindRecoverDensePulsesJob
                {
                    Index = index,
                    PlaybackHandle = _playbackHandle,
                    EntityHandle = _entityHandle,
                    Clock = dense.Clock,
                    Step = dense.Direction,
                    Lanes = recoverLanes,
                    Wrap = !walked,
                }.ScheduleParallel(_query, state.Dependency);
            if (dense.Space != null && !_leaving.IsEmptyIgnoreFilter)
            {
                if (needRecover)
                    state.Dependency = new KindDenseLeaveRecoverJob
                    {
                        Index = index,
                        Space = dense.Space,
                        PlaybackHandle = _playbackHandle,
                        HorizonHandle = _horizonHandle,
                        EntityHandle = _entityHandle,
                        Clock = dense.Clock,
                        Step = dense.Direction,
                        Lanes = recoverLanes,
                        Wrap = !walked,
                    }.ScheduleParallel(_leaving, state.Dependency);
                else
                    state.Dependency = new KindDenseLeaveJob
                    {
                        Space = dense.Space,
                        PlaybackHandle = _playbackHandle,
                        HorizonHandle = _horizonHandle,
                        Clock = dense.Clock,
                    }.ScheduleParallel(_leaving, state.Dependency);
            }
            if (_denseState->Stale)
            {
                state.CompleteDependency();
                dense.Space = null;
                state.EntityManager.SetComponentData(_denseHandle, dense);
                DenseSpace.Release(_denseState->Space);
                _denseState->Space = null;
                _denseState->Stale = false;
            }
            if (index.Dense != null && index.Dense->BuiltEpoch != index.Dense->TableEpoch)
            {
                state.CompleteDependency();
                KindDense.Refresh(ref index);
                denseForget = true;
            }
            if (_denseState->Space != null && (_denseState->Index != identity || _denseState->Generation != library.Generation))
            {
                denseForget = true;
                _denseState->Stale = true;
            }
            else if (_denseState->Space == null && index.Dense != null && index.Dense->Ready)
            {
                _denseState->Space = DenseSpace.Of(index.Dense, index.Timelines, index.TimelineCount);
                _denseState->Index = identity;
                _denseState->Generation = library.Generation;
            }
            var stepDir = SystemAPI.GetSingleton<TimelineStep>().Forward ? 1 : -1;
            var limit = (int)state.EntityManager.GetComponentData<TimelineGlide>(state.SystemHandle).Limit;
            var forget = _glideIndex != identity || _glideGeneration != library.Generation || clock.GlideStepDir != stepDir || clock.GlideLimit != limit;
            _glideIndex = identity;
            _glideGeneration = library.Generation;
            state.EntityManager.SetComponentData(state.SystemHandle, new TimelineKindClock { Now = now, GlideStepDir = stepDir, GlideLimit = limit });
            var handles = _handles;
            var counters = _tick.Counters;
            var dependency = state.Dependency;
            var writers = _tick.Writers;
            for (var i = 0; i < writers->Length; i++)
                dependency = JobHandle.CombineDependencies(dependency, (*writers)[i]);
            writers->Clear();
            var senders = _tick.Senders;
            _sideHandle.Update(ref state);
            _crossingHandle.Update(ref state);
            _deferredHandle.Update(ref state);
            _provenanceHandle.Update(ref state);
            _requests.Update(ref state);
            _deferred.Update(ref state);
            _provenance.Update(ref state);
            _storage.Update(ref state);
            var orderVer = state.EntityManager.GetComponentOrderVersion<Playback>();
            var sweep = (now & 63) == 0 || orderVer != _requestOrderVersion;
            _requestOrderVersion = orderVer;
            dependency = new KindPulseClearJob { Index = index, AllowFastPulses = senders->Length == 0, OrderVersion = orderVer, Storage = _storage, Handles = handles,
                Requests = _requests, Deferred = _deferred, Provenance = _provenance, Generation = library.Generation, EnableHandles = _enableHandles,
                RecoverLanes = inlineRecover ? recoverLanes : 0ul }.Schedule(dependency);
            var tick = new KindTickJob
            {
                Index = index,
                EntityHandle = _entityHandle,
                PlaybackHandle = _playbackHandle,
                RequestHandle = _requestHandle,
                SideHandle = _sideHandle,
                CrossingHandle = _crossingHandle,
                DeferredHandle = _deferredHandle,
                ProvenanceHandle = _provenanceHandle,
                PlayingHandle = _playingHandle,
                HorizonHandle = _horizonHandle,
                ClockHandle = _clockHandle,
                DueHandle = _dueHandle,
                Now = now,
                Sweep = sweep,
                Handles = handles,
                EnableHandles = _enableHandles,
                PulseKinds = _pulseKinds,
                Tables = index.Tables,
                Counters = counters,
                StepDir = stepDir,
                LastSystemVersion = state.LastSystemVersion,
                HorizonLimit = limit,
                ForgetHorizons = forget,
                Dense = index.Dense,
                Space = _denseState->Space,
                DenseFrom = dense.Clock,
                DenseSequence = dense.Sequence,
                DenseReady = !_denseState->Stale && _denseState->Space != null,
                DenseForget = denseForget,
                Walked = walked,
                RecoverDense = inlineRecover,
                RecoverLanes = inlineRecover ? recoverLanes : 0ul,
                RecoverStep = dense.Direction,
                DenseChunkHandle = _denseChunkHandle,
                ParamRowHandle = _paramRowHandle,
                Params = TimelineParams.Of(_params, index),
                Generation = library.Generation,
                Resets = _resets.AsParallelWriter(),
                TrackResets = senders->Length != 0,
            };
            dependency = tick.ScheduleParallel(_query, dependency);
            if (senders->Length != 0)
            {
                dependency = new KindResetsJob { Queue = _resets, Set = _resetSet }.Schedule(dependency);
                var storage = _storage;
                for (var i = 0; i < senders->Length; i++)
                {
                    ref var sender = ref senders->ElementAt(i);
                    var stream = sender.Stream;
                    var merge = new KindMergeJob
                    {
                        Reader = stream.AsReader(),
                        ForEachCount = stream.ForEachCount,
                        Storage = storage,
                        Handles = handles,
                        EnableHandles = _enableHandles,
                        Counters = counters,
                        Index = index,
                        Resets = _resetSet,
                    };
                    dependency = merge.Schedule(dependency);
                    dependency = sender.Dispose(dependency);
                }
                senders->Clear();
            }
            dense.Clock = (ushort)(dense.Clock + denseStep);
            dense.Direction = (sbyte)denseStep;
            dense.Sequence++;
            dense.Space = _denseState->Space;
            state.EntityManager.SetComponentData(_denseHandle, dense);
            *_tick.Last = dependency;
            state.Dependency = dependency;
        }
    }
}
