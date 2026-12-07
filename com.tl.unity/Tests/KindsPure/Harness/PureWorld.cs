using System;
using System.Collections.Generic;
using Tl.Unity;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Entities;

namespace KindPure
{
    [BurstCompile]
    [DisableAutoCreation]
    [UpdateInGroup(typeof(TimelineSimulationGroup))]
    [UpdateAfter(typeof(TimelineKindTickSystem))]
    public partial struct PureMovementSystem : ISystem
    {
        TimelineJobs.Movement _jobs;

        [BurstCompile]
        public void OnCreate(ref SystemState state)
        {
            state.RequireForUpdate<TimelineLibrary>();
            state.RequireForUpdate<TimelineStep>();
            _jobs = TimelineJobs.Movement.Create(ref state);
        }

        [BurstCompile]
        public void OnUpdate(ref SystemState state)
        {
            var library = SystemAPI.GetSingleton<TimelineLibrary>();
            var step = SystemAPI.GetSingleton<TimelineStep>();
            state.Dependency = _jobs.Schedule(ref state, library.View, library.Kinds, step.Forward, state.Dependency);
        }
    }

    [BurstCompile]
    [DisableAutoCreation]
    [UpdateInGroup(typeof(TimelineSimulationGroup))]
    [UpdateAfter(typeof(TimelineKindTickSystem))]
    public partial struct PureFusedSystem : ISystem
    {
        public TimelineJobs.Fused Jobs;

        [BurstCompile]
        public void OnCreate(ref SystemState state)
        {
            state.RequireForUpdate<TimelineLibrary>();
            state.RequireForUpdate<TimelineStep>();
            Jobs.Create(ref state);
        }

        [BurstCompile]
        public void OnUpdate(ref SystemState state)
        {
            var library = SystemAPI.GetSingleton<TimelineLibrary>();
            var step = SystemAPI.GetSingleton<TimelineStep>();
            state.Dependency = Jobs.Schedule(ref state, library.View, library.Kinds, step.Forward, state.Dependency);
        }
    }

    [BurstCompile]
    [DisableAutoCreation]
    [UpdateInGroup(typeof(TimelineSimulationGroup))]
    [UpdateAfter(typeof(TimelineKindTickSystem))]
    public unsafe partial struct PureSpanWalkMovementSystem : ISystem
    {
        EntityQuery _query;
        BufferTypeHandle<Playback> _playback;
        BufferTypeHandle<PlaybackCrossing> _crossings;
        BufferTypeHandle<KindEntryProvenance> _provenance;
        ComponentTypeHandle<TimelineClock> _clock;
        ComponentTypeHandle<TimelinePlaying> _playing;
        ComponentTypeHandle<TimelineParamRow> _paramRow;
        ComponentTypeHandle<Movement_MotionData> _motion;
        ComponentTypeHandle<Movement_WalkStatData> _walkStat;
        ComponentTypeHandle<Movement_JumpPowerData> _jumpPower;
        ComponentTypeHandle<Movement_StaminaData> _stamina;
        BufferTypeHandle<LocomotionEntry> _locomotionEntry;
        ComponentTypeHandle<LocomotionActive> _locomotionActive;
        ComponentTypeHandle<LocomotionEnabled> _locomotionEnabled;
        BufferTypeHandle<LiftEntry> _liftEntry;
        ComponentTypeHandle<LiftActive> _liftActive;
        ComponentTypeHandle<LiftEnabled> _liftEnabled;
        BufferTypeHandle<StatChangeEntry> _statChangeEntry;
        ComponentTypeHandle<StatChangeActive> _statChangeActive;
        ComponentTypeHandle<StatChangeEnabled> _statChangeEnabled;
        global::Tl.KindValues* _noTables;
        int _noTableCount;

        [BurstCompile]
        public void OnCreate(ref SystemState state)
        {
            state.RequireForUpdate<TimelineLibrary>();
            state.RequireForUpdate<TimelineStep>();
            _query = new EntityQueryBuilder(Allocator.Temp).WithAll<Playback>().WithAny<LocomotionEntry, LiftEntry, StatChangeEntry>().Build(ref state);
            _playback = state.GetBufferTypeHandle<Playback>(true);
            _crossings = state.GetBufferTypeHandle<PlaybackCrossing>(true);
            _provenance = state.GetBufferTypeHandle<KindEntryProvenance>(false);
            _clock = state.GetComponentTypeHandle<TimelineClock>(true);
            _playing = state.GetComponentTypeHandle<TimelinePlaying>(true);
            _paramRow = state.GetComponentTypeHandle<TimelineParamRow>(true);
            _motion = state.GetComponentTypeHandle<Movement_MotionData>(false);
            _walkStat = state.GetComponentTypeHandle<Movement_WalkStatData>(true);
            _jumpPower = state.GetComponentTypeHandle<Movement_JumpPowerData>(true);
            _stamina = state.GetComponentTypeHandle<Movement_StaminaData>(false);
            _locomotionEntry = state.GetBufferTypeHandle<LocomotionEntry>(false);
            _locomotionActive = state.GetComponentTypeHandle<LocomotionActive>(false);
            _locomotionEnabled = state.GetComponentTypeHandle<LocomotionEnabled>(true);
            _liftEntry = state.GetBufferTypeHandle<LiftEntry>(false);
            _liftActive = state.GetComponentTypeHandle<LiftActive>(false);
            _liftEnabled = state.GetComponentTypeHandle<LiftEnabled>(true);
            _statChangeEntry = state.GetBufferTypeHandle<StatChangeEntry>(false);
            _statChangeActive = state.GetComponentTypeHandle<StatChangeActive>(false);
            _statChangeEnabled = state.GetComponentTypeHandle<StatChangeEnabled>(true);
        }

        public void OnDestroy(ref SystemState state)
        {
            state.CompleteDependency();
            if (_noTables != null) UnsafeUtility.Free(_noTables, Allocator.Persistent);
        }

        [BurstCompile]
        public void OnUpdate(ref SystemState state)
        {
            var library = SystemAPI.GetSingleton<TimelineLibrary>();
            var step = SystemAPI.GetSingleton<TimelineStep>();
            if (_noTables == null || library.Kinds.KindCount > _noTableCount)
            {
                state.CompleteDependency();
                if (_noTables != null) UnsafeUtility.Free(_noTables, Allocator.Persistent);
                _noTableCount = library.Kinds.KindCount;
                var bytes = System.Math.Max(1, _noTableCount) * sizeof(global::Tl.KindValues);
                _noTables = (global::Tl.KindValues*)UnsafeUtility.Malloc(bytes, 16, Allocator.Persistent);
                UnsafeUtility.MemClear(_noTables, bytes);
            }
            _playback.Update(ref state);
            _crossings.Update(ref state);
            _provenance.Update(ref state);
            _clock.Update(ref state);
            _playing.Update(ref state);
            _paramRow.Update(ref state);
            _motion.Update(ref state);
            _walkStat.Update(ref state);
            _jumpPower.Update(ref state);
            _stamina.Update(ref state);
            _locomotionEntry.Update(ref state);
            _locomotionActive.Update(ref state);
            _locomotionEnabled.Update(ref state);
            _liftEntry.Update(ref state);
            _liftActive.Update(ref state);
            _liftEnabled.Update(ref state);
            _statChangeEntry.Update(ref state);
            _statChangeActive.Update(ref state);
            _statChangeEnabled.Update(ref state);
            var indexWithoutTables = library.Kinds;
            indexWithoutTables.Values = _noTables;
            var job = new MovementChunkJob
            {
                View = library.View,
                Index = indexWithoutTables,
                Forward = step.Forward,
                PlaybackHandle = _playback,
                CrossingHandle = _crossings,
                ProvenanceHandle = _provenance,
                ClockHandle = _clock,
                PlayingHandle = _playing,
                ParamRowHandle = _paramRow,
                MotionHandle = _motion,
                WalkStatHandle = _walkStat,
                JumpPowerHandle = _jumpPower,
                StaminaHandle = _stamina,
                LocomotionEntryHandle = _locomotionEntry,
                LocomotionActiveHandle = _locomotionActive,
                LocomotionEnabledHandle = _locomotionEnabled,
                LiftEntryHandle = _liftEntry,
                LiftActiveHandle = _liftActive,
                LiftEnabledHandle = _liftEnabled,
                StatChangeEntryHandle = _statChangeEntry,
                StatChangeActiveHandle = _statChangeActive,
                StatChangeEnabledHandle = _statChangeEnabled,
            };
            state.Dependency = job.ScheduleParallel(_query, state.Dependency);
        }
    }

    [BurstCompile]
    [DisableAutoCreation]
    [UpdateInGroup(typeof(TimelineSimulationGroup))]
    [UpdateAfter(typeof(TimelineKindTickSystem))]
    public partial struct PureVitalsSystem : ISystem
    {
        TimelineJobs.Vitals _jobs;

        [BurstCompile]
        public void OnCreate(ref SystemState state)
        {
            state.RequireForUpdate<TimelineLibrary>();
            state.RequireForUpdate<TimelineStep>();
            _jobs = TimelineJobs.Vitals.Create(ref state);
        }

        [BurstCompile]
        public void OnUpdate(ref SystemState state)
        {
            var library = SystemAPI.GetSingleton<TimelineLibrary>();
            var step = SystemAPI.GetSingleton<TimelineStep>();
            state.Dependency = _jobs.Schedule(ref state, library.View, library.Kinds, step.Forward, state.Dependency);
        }
    }

    [DisableAutoCreation]
    public unsafe partial struct PureSwapEveryTimelineSystem : ISystem
    {
        EntityQuery _playbacks;
        BufferTypeHandle<Playback> _playbackHandle;
        BufferTypeHandle<PlaybackSideState> _sideHandle;
        BufferTypeHandle<PlaybackCrossing> _crossingHandle;
        BufferTypeHandle<DeferredKindPulse> _deferredHandle;
        BufferTypeHandle<KindEntryProvenance> _provenanceHandle;
        ComponentTypeHandle<TimelinePlaying> _playingHandle;
        ComponentTypeHandle<TimelineClock> _clockHandle;

        public void OnCreate(ref SystemState state)
        {
            _playbacks = new EntityQueryBuilder(Allocator.Temp).WithAllRW<Playback>().WithOptions(EntityQueryOptions.IgnoreComponentEnabledState).Build(ref state);
            _playbackHandle = state.GetBufferTypeHandle<Playback>(false);
            _sideHandle = state.GetBufferTypeHandle<PlaybackSideState>(false);
            _crossingHandle = state.GetBufferTypeHandle<PlaybackCrossing>(false);
            _deferredHandle = state.GetBufferTypeHandle<DeferredKindPulse>(false);
            _provenanceHandle = state.GetBufferTypeHandle<KindEntryProvenance>(false);
            _playingHandle = state.GetComponentTypeHandle<TimelinePlaying>(false);
            _clockHandle = state.GetComponentTypeHandle<TimelineClock>(true);
            state.RequireForUpdate<TimelineLibrary>();
        }

        public void Swap(ref SystemState state, KindIndex index, ulong[] changes)
        {
            state.CompleteDependency();
            var everyTimeline = new NativeArray<ushort>(index.TimelineCount, Allocator.TempJob);
            for (var i = 0; i < everyTimeline.Length; i++)
                everyTimeline[i] = (ushort)(i + 1);
            var handles = default(KindHandleSet);
            for (var k = 0; k < index.KindCount; k++)
            {
                if ((index.Bound & (1ul << k)) == 0) continue;
                KindHandleSet.Put(ref handles, k, state.GetDynamicComponentTypeHandle(index.EntryTypes[k]), state.GetDynamicComponentTypeHandle(index.ActiveTypes[k]));
            }
            _playbackHandle.Update(ref state);
            _sideHandle.Update(ref state);
            _crossingHandle.Update(ref state);
            _deferredHandle.Update(ref state);
            _provenanceHandle.Update(ref state);
            _playingHandle.Update(ref state);
            _clockHandle.Update(ref state);
            var dense = TimelineTicks.Dense(state.EntityManager);
            fixed (ulong* changed = changes)
                new TlTimelineSwapJob
                {
                    Index = index,
                    PlaybackHandle = _playbackHandle,
                    SideHandle = _sideHandle,
                    CrossingHandle = _crossingHandle,
                    DeferredHandle = _deferredHandle,
                    ProvenanceHandle = _provenanceHandle,
                    PlayingHandle = _playingHandle,
                    ClockHandle = _clockHandle,
                    Space = dense.Space,
                    DenseClock = dense.Clock,
                    Handles = handles,
                    Swapped = everyTimeline,
                    Changes = changed,
                    ChangeCount = changes.Length,
                }.Run(_playbacks);
            everyTimeline.Dispose();
        }
    }

    [BurstCompile]
    public struct PureResumeEveryRowJob : IJobChunk
    {
        public BufferTypeHandle<TimelineRequest> RequestHandle;
        public int Every;
        public int Step;

        public void Execute(in ArchetypeChunk chunk, int unfilteredChunkIndex, bool useEnabledMask, in global::Unity.Burst.Intrinsics.v128 chunkEnabledMask)
        {
            var requests = chunk.GetBufferAccessor(ref RequestHandle);
            for (var row = 0; row < chunk.Count; row++)
                if ((unfilteredChunkIndex + row + Step) % Every == 0)
                    requests[row].Add(TimelineRequest.Resume(0, 1));
        }
    }

    [BurstCompile]
    [DisableAutoCreation]
    public partial struct PureRequestSystem : ISystem
    {
        public int Every;
        int _step;
        EntityQuery _rows;
        BufferTypeHandle<TimelineRequest> _requests;

        [BurstCompile]
        public void OnCreate(ref SystemState state)
        {
            _rows = new EntityQueryBuilder(Allocator.Temp).WithAllRW<TimelineRequest>().WithOptions(EntityQueryOptions.IgnoreComponentEnabledState).Build(ref state);
            _requests = state.GetBufferTypeHandle<TimelineRequest>(false);
        }

        [BurstCompile]
        public void OnUpdate(ref SystemState state)
        {
            if (Every <= 0) return;
            _requests.Update(ref state);
            state.Dependency = new PureResumeEveryRowJob { RequestHandle = _requests, Every = Every, Step = _step++ }.ScheduleParallel(_rows, state.Dependency);
        }
    }

    public enum PureRows
    {
        Eager,
        Glide,
        Lazy,
    }

    public sealed unsafe class PureWorld : IDisposable
    {
        public readonly World World;
        public readonly EntityManager Entities;
        public readonly SystemHandle TickHandle;
        public readonly SystemHandle MovementHandle;
        public readonly SystemHandle VitalsHandle;
        public readonly SystemHandle RequestHandle;
        public readonly Entity[] Rows;
        readonly TlLibrary _library;
        readonly TlLibrary _second;
        readonly EntityQuery _step;
        readonly EntityQuery _published;
        readonly SystemHandle _swap;
        bool _usingSecond;
        bool _forward = true;

        public PureWorld(int count, byte[] library) : this(count, library, null, false, PureRows.Eager, true)
        {
        }

        public PureWorld(int count, byte[] library, bool dense) : this(count, library, null, false, PureRows.Eager, dense)
        {
        }

        public PureWorld(int count, byte[] library, byte[] second, bool spanWalk, PureRows rows) : this(count, library, second, spanWalk, rows, false)
        {
        }

        public PureWorld(int count, byte[] library, byte[] second, bool spanWalk, PureRows rows, bool dense)
        {
            World = new World("TlKindsPure");
            Entities = World.EntityManager;
            _library = TlLibrary.FromBytes(library);
            _library.Publish(Entities);
            if (second != null)
                _second = TlLibrary.FromBytes(second);
            if (spanWalk)
            {
                WithoutPulseTables(_library);
                if (_second != null) WithoutPulseTables(_second);
            }
            _step = Entities.CreateEntityQuery(typeof(TimelineStep));
            _published = Entities.CreateEntityQuery(typeof(TimelineLibrary));
            TickHandle = World.CreateSystem<TimelineKindTickSystem>();
            if (spanWalk)
            {
                MovementHandle = World.CreateSystem<PureSpanWalkMovementSystem>();
                VitalsHandle = World.CreateSystem<PureVitalsSystem>();
            }
            else
            {
                MovementHandle = World.CreateSystem<PureFusedSystem>();
                World.Unmanaged.GetUnsafeSystemRef<PureFusedSystem>(MovementHandle).Jobs.DenseEnabled = dense;
            }
            _swap = World.CreateSystem<PureSwapEveryTimelineSystem>();
            RequestHandle = World.CreateSystem<PureRequestSystem>();
            Rows = new Entity[count];
            for (var i = 0; i < count; i++)
                Rows[i] = Spawn(rows);
        }

        Entity Spawn(PureRows rows)
        {
            var types = new List<ComponentType>
            {
                typeof(Playback),
                typeof(TimelineRequest),
                typeof(TimelinePlaying),
                typeof(Movement_MotionData),
                typeof(Movement_WalkStatData),
                typeof(Movement_JumpPowerData),
                typeof(Movement_StaminaData),
                typeof(Vitals_HealthData),
            };
            types.AddRange(LocomotionKind.Types);
            types.AddRange(LiftKind.Types);
            types.AddRange(StatChangeKind.Types);
            types.AddRange(DamageKind.Types);
            if (rows != PureRows.Eager)
                types.Add(typeof(TimelineHorizon));
            if (rows == PureRows.Lazy)
            {
                types.Add(typeof(TimelineClock));
                types.Add(typeof(PlaybackDue));
            }
            var entity = Entities.CreateEntity(types.ToArray());
            Entities.SetComponentEnabled<TimelinePlaying>(entity, false);
            LocomotionKind.Init(Entities, entity);
            LiftKind.Init(Entities, entity);
            StatChangeKind.Init(Entities, entity);
            DamageKind.Init(Entities, entity);
            Entities.SetComponentData(entity, new Movement_WalkStatData { Value = new WalkStat { Value = 1f } });
            Entities.SetComponentData(entity, new Movement_JumpPowerData { Value = new JumpPower { Value = 1f } });
            Entities.SetComponentData(entity, new Vitals_HealthData { Value = new Health { Value = 1_000_000 } });
            return entity;
        }

        public void Start(int row, ushort timeline, ushort at)
        {
            Entities.GetBuffer<TimelineRequest>(Rows[row]).Add(TimelineRequest.Start(0, timeline, at));
        }

        public void Request(int row, global::Tl.RequestOp op, ushort timeline, ushort at)
        {
            Entities.GetBuffer<TimelineRequest>(Rows[row]).Add(new TimelineRequest { Slot = 0, Timeline = timeline, At = at, Op = op });
        }

        public void Damage(int row, int amount)
        {
            var sender = Entities.GetComponentData<TimelineKindTick>(TickHandle).BeginPulses(1);
            var writer = sender.Writer;
            writer.Begin(0);
            new KindPulses<int>(writer, DamageKind.Id).To(Rows[row], amount);
            writer.End();
        }

        public void Stat(int row, int delta)
        {
            var sender = Entities.GetComponentData<TimelineKindTick>(TickHandle).BeginPulses(1);
            var writer = sender.Writer;
            writer.Begin(0);
            new KindPulses<int>(writer, StatChangeKind.Id).To(Rows[row], delta);
            writer.End();
        }

        public void HotSwapLibrary(bool second)
        {
            Entities.CompleteAllTrackedJobs();
            var published = _published.GetSingleton<TimelineLibrary>();
            var nextLibrary = second ? _second : _library;
            var changes = (_usingSecond ? _second : _library).ChangesTo(nextLibrary.Bytes);
            var next = nextLibrary.Component;
            next.Generation = published.Generation + 1;
            _published.SetSingleton(next);
            ref var state = ref World.Unmanaged.ResolveSystemStateRef(_swap);
            World.Unmanaged.GetUnsafeSystemRef<PureSwapEveryTimelineSystem>(_swap).Swap(ref state, next.Kinds, changes);
            _usingSecond = second;
        }

        public void RequestEvery(int every)
        {
            World.Unmanaged.GetUnsafeSystemRef<PureRequestSystem>(RequestHandle).Every = every;
        }

        public int RequestHeapBytes(int sample)
        {
            Entities.CompleteAllTrackedJobs();
            var inline = TypeManager.GetTypeInfo(TypeManager.GetTypeIndex<TimelineRequest>()).BufferCapacity;
            var bytes = 0L;
            var take = Math.Min(sample, Rows.Length);
            for (var i = 0; i < take; i++)
            {
                var capacity = Entities.GetBuffer<TimelineRequest>(Rows[(long)i * Rows.Length / take], true).Capacity;
                if (capacity > inline) bytes += (long)capacity * UnsafeUtility.SizeOf<TimelineRequest>();
            }
            return (int)(bytes / Math.Max(1, take));
        }

        bool Fused => VitalsHandle == default;

        void Kinds(bool vitals)
        {
            if (Fused)
            {
                World.Unmanaged.GetUnsafeSystemRef<PureFusedSystem>(MovementHandle).Jobs.Skip = vitals ? 0ul : 2ul;
                MovementHandle.Update(World.Unmanaged);
                return;
            }
            MovementHandle.Update(World.Unmanaged);
            if (vitals) VitalsHandle.Update(World.Unmanaged);
        }

        public void Step()
        {
            RequestHandle.Update(World.Unmanaged);
            TickHandle.Update(World.Unmanaged);
            Kinds(true);
        }

        public void Step(bool forward)
        {
            Step(forward, true);
        }

        public void Step(bool forward, bool vitals, bool runKinds = true)
        {
            if (forward != _forward)
            {
                _step.SetSingleton(new TimelineStep { Forward = forward });
                _forward = forward;
            }
            TickHandle.Update(World.Unmanaged);
            if (runKinds) Kinds(vitals);
        }

        public int DenseRowsWiderThan(int slots)
        {
            Entities.CompleteAllTrackedJobs();
            var wide = 0;
            foreach (var row in Rows)
                if (IsDense(row) && Entities.GetBuffer<Playback>(row, true).Length > slots)
                    wide++;
            return wide;
        }

        public int SpilledRows()
        {
            Entities.CompleteAllTrackedJobs();
            var spilled = 0;
            foreach (var row in Rows)
                if (Entities.GetBuffer<Playback>(row, true).Length > 4)
                    spilled++;
            return spilled;
        }

        public void StepEachSystemCompleted(double[] ticksPerSystem)
        {
            var start = System.Diagnostics.Stopwatch.GetTimestamp();
            TickHandle.Update(World.Unmanaged);
            Entities.CompleteAllTrackedJobs();
            var afterTick = System.Diagnostics.Stopwatch.GetTimestamp();
            if (Fused) Kinds(true);
            else MovementHandle.Update(World.Unmanaged);
            Entities.CompleteAllTrackedJobs();
            var afterMovement = System.Diagnostics.Stopwatch.GetTimestamp();
            if (!Fused) VitalsHandle.Update(World.Unmanaged);
            Entities.CompleteAllTrackedJobs();
            var afterVitals = System.Diagnostics.Stopwatch.GetTimestamp();
            ticksPerSystem[0] = afterTick - start;
            ticksPerSystem[1] = afterMovement - afterTick;
            ticksPerSystem[2] = afterVitals - afterMovement;
        }

        static void WithoutPulseTables(TlLibrary library)
        {
            var index = library.Component.Kinds;
            for (var k = 0; k < index.KindCount; k++)
                index.PulseValuesTable[k].Cells = -1;
        }

        public bool PulsesPrecombined(string kind)
        {
            Entities.CompleteAllTrackedJobs();
            var index = _published.GetSingleton<TimelineLibrary>().Kinds;
            var id = index.KindOf(KindIndex.IdOf(kind));
            return id >= 0 && index.PulseValuesTable[id].Data != null;
        }

        public bool Precombined(string kind)
        {
            Entities.CompleteAllTrackedJobs();
            var index = _published.GetSingleton<TimelineLibrary>().Kinds;
            var id = index.KindOf(KindIndex.IdOf(kind));
            return id >= 0 && index.Values[id].Data != null;
        }

        public ulong Hash()
        {
            Entities.CompleteAllTrackedJobs();
            var h = global::Tl.TlStateHash.Begin();
            var real = stackalloc global::Tl.Playback[KindSlots.MaxSlots];
            foreach (var row in Rows)
            {
                var motion = Entities.GetComponentData<Movement_MotionData>(row).Value;
                h.Float(motion.X);
                h.Float(motion.Y);
                h.Int(Entities.GetComponentData<Movement_StaminaData>(row).Value.Value);
                h.Int(Entities.GetComponentData<Vitals_HealthData>(row).Value.Value);
                TimelineSlots.Hash(ref h, Entities, row, real, TimelineTicks.Read(Entities, row, real, KindSlots.MaxSlots));
            }
            return h.Value;
        }

        public int DenseRows()
        {
            Entities.CompleteAllTrackedJobs();
            var dense = 0;
            foreach (var row in Rows)
                if (IsDense(row))
                    dense++;
            return dense;
        }

        bool IsDense(Entity row)
        {
            var slots = Entities.GetBuffer<Playback>(row, true);
            return DenseSlots.IsDense((global::Tl.Playback*)slots.GetUnsafeReadOnlyPtr(), slots.Length);
        }

        public void Dispose()
        {
            Entities.CompleteAllTrackedJobs();
            if (World.IsCreated)
                World.Dispose();
            _library?.Dispose();
            _second?.Dispose();
        }
    }
}
