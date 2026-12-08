using System;
using Tl.Unity;
using Unity.Burst;
using Unity.Collections;
using Unity.Entities;

namespace KindGame
{
    [BurstCompile]
    [UpdateInGroup(typeof(TimelineSimulationGroup))]
    [UpdateAfter(typeof(TimelineKindTickSystem))]
    public partial struct MovementSystem : ISystem
    {
        ComponentLookup<Anchor> _anchors;
        TimelineJobs.Movement _jobs;

        [BurstCompile]
        public void OnCreate(ref SystemState state)
        {
            state.RequireForUpdate<TimelineLibrary>();
            state.RequireForUpdate<TimelineStep>();
            _anchors = state.GetComponentLookup<Anchor>(true);
            _jobs = TimelineJobs.Movement.Create(ref state);
        }

        [BurstCompile]
        public void OnUpdate(ref SystemState state)
        {
            var library = SystemAPI.GetSingleton<TimelineLibrary>();
            var step = SystemAPI.GetSingleton<TimelineStep>();
            _anchors.Update(ref state);
            var anchors = new AnchorLookup { Anchors = _anchors };
            SystemAPI.TryGetSingleton<PulseBonus>(out var bonus);
            state.Dependency = _jobs.Schedule(ref state, library.View, library.Kinds, step.Forward, anchors, bonus, state.Dependency);
        }
    }

    [BurstCompile]
    [UpdateInGroup(typeof(TimelineSimulationGroup))]
    [UpdateAfter(typeof(TimelineKindTickSystem))]
    public partial struct VitalsSystem : ISystem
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

    public struct Aim : IComponentData
    {
        public Entity Target;
    }

    [BurstCompile]
    public partial struct StompTheAimOnACue : IJobEntity
    {
        public BufferLookup<TimelineRequest> Requests;

        void Execute(in DynamicBuffer<TimelineEvent<Cue>> cues, in Aim aim)
        {
            for (var i = 0; i < cues.Length; i++)
                global::Tl.TlRequests.Start(Requests[aim.Target], Timelines.Stomp);
        }
    }

    [BurstCompile]
    [DisableAutoCreation]
    [UpdateInGroup(typeof(TimelineSimulationGroup))]
    [UpdateAfter(typeof(MovementSystem))]
    public partial struct StompTheAimOnACueSystem : ISystem
    {
        BufferLookup<TimelineRequest> _requests;

        [BurstCompile]
        public void OnCreate(ref SystemState state)
        {
            _requests = state.GetBufferLookup<TimelineRequest>();
        }

        [BurstCompile]
        public void OnUpdate(ref SystemState state)
        {
            _requests.Update(ref state);
            state.Dependency = new StompTheAimOnACue { Requests = _requests }.Schedule(state.Dependency);
        }
    }

    public sealed class KindWorld : IDisposable
    {
        public const ushort Jump = 1, PotionHop = 2, Run = 3, RunLegacy = 4, SpeedBoost = 5, Stomp = 6, Vault = 7, Waltz = 8;

        public readonly World World;
        public readonly EntityManager Entities;
        public readonly SystemHandle LibraryHandle;
        public SystemHandle TickHandle { get; private set; }
        public readonly SystemHandle ReachHandle;
        public readonly SystemHandle MovementHandle;
        public readonly SystemHandle VitalsHandle;
        public readonly Entity[] Rows;
        readonly EntityQuery _step;
        readonly bool _events;
        readonly bool _kinds;
        readonly TlLibrary _library;
        bool _forward = true;
        SystemHandle _aim;
        bool _aims;

        public KindWorld(int count, bool events = false) : this(count, events, null)
        {
        }

        public KindWorld(int count, byte[] library) : this(count, false, null, library)
        {
        }

        public KindWorld(int count, bool events, Func<World, SystemHandle> library) : this(count, events, library, null)
        {
        }

        public static KindWorld WithoutKinds(int count, bool events = false) => new KindWorld(count, events, null, null, false);

        KindWorld(int count, bool events, Func<World, SystemHandle> library, byte[] bytes, bool kinds = true)
        {
            _events = events;
            _kinds = kinds;
            World = new World("TlKinds");
            Entities = World.EntityManager;
            if (library == null)
            {
                _library = TlLibrary.FromBytes(bytes ?? KindLibraryBytes.Bytes());
                _library.Publish(Entities);
            }
            else
                LibraryHandle = library(World);
            ReachHandle = World.CreateSystem<TlKindReachSystem>();
            TickHandle = World.CreateSystem<TimelineKindTickSystem>();
            MovementHandle = World.CreateSystem<MovementSystem>();
            VitalsHandle = World.CreateSystem<VitalsSystem>();
            _step = Entities.CreateEntityQuery(typeof(TimelineStep));
            Rows = new Entity[count];
            for (var i = 0; i < count; i++)
                Rows[i] = Spawn();
        }

        public TimelineKindTick Tick => Entities.GetComponentData<TimelineKindTick>(TickHandle);

        Entity Spawn()
        {
            var types = new System.Collections.Generic.List<ComponentType>
            {
                typeof(Playback),
                typeof(TimelineRequest),
                typeof(TimelinePlaying),
                typeof(Movement_MotionData),
                typeof(Movement_WalkStatData),
                typeof(Movement_JumpPowerData),
                typeof(Movement_TargetData),
                typeof(Movement_StaminaData),
                typeof(Vitals_HealthData),
            };
            if (_kinds)
            {
                types.AddRange(LocomotionKind.Types);
                types.AddRange(LiftKind.Types);
                types.AddRange(StatChangeKind.Types);
                types.AddRange(DamageKind.Types);
            }
            if (_events)
                types.Add(typeof(TimelineEvent<Cue>));
            var entity = Entities.CreateEntity(types.ToArray());
            Entities.SetComponentEnabled<TimelinePlaying>(entity, false);
            if (_kinds)
            {
                LocomotionKind.Init(Entities, entity);
                LiftKind.Init(Entities, entity);
                StatChangeKind.Init(Entities, entity);
                DamageKind.Init(Entities, entity);
            }
            Entities.SetComponentData(entity, new Movement_WalkStatData { Value = new WalkStat { Value = 1f } });
            Entities.SetComponentData(entity, new Movement_JumpPowerData { Value = new JumpPower { Value = 2f } });
            Entities.SetComponentData(entity, new Vitals_HealthData { Value = new Health { Value = 1000 } });
            return entity;
        }

        public void Start(int row, ushort timeline, ushort at = 0)
        {
            Entities.GetBuffer<TimelineRequest>(Rows[row]).Add(TimelineRequest.Start(0, timeline, at));
        }

        public void Stop(int row, ushort timeline)
        {
            Entities.GetBuffer<TimelineRequest>(Rows[row]).Add(TimelineRequest.Stop(0, timeline));
        }

        public void StopChannel(int row, byte channel)
        {
            Entities.GetBuffer<TimelineRequest>(Rows[row]).Add(TimelineRequest.StopChannel(0, channel));
        }

        public void StopAll(int row)
        {
            Entities.GetBuffer<TimelineRequest>(Rows[row]).Add(TimelineRequest.StopAll(0));
        }

        public void Step(bool forward = true)
        {
            if (forward != _forward)
            {
                _step.SetSingleton(new TimelineStep { Forward = forward });
                _forward = forward;
            }
            ReachHandle.Update(World.Unmanaged);
            TickHandle.Update(World.Unmanaged);
            MovementHandle.Update(World.Unmanaged);
            VitalsHandle.Update(World.Unmanaged);
            if (_aims)
                _aim.Update(World.Unmanaged);
        }

        public void RecreateTickSystem()
        {
            Entities.CompleteAllTrackedJobs();
            World.DestroySystem(TickHandle);
            TickHandle = World.CreateSystem<TimelineKindTickSystem>();
        }

        public void AimEachRowAtTheNext()
        {
            for (var i = 0; i < Rows.Length; i++)
                Entities.AddComponentData(Rows[i], new Aim { Target = Rows[(i + 1) % Rows.Length] });
            _aim = World.CreateSystem<StompTheAimOnACueSystem>();
            _aims = true;
        }

        public void Damage(int target, int amount)
        {
            var sender = Tick.BeginPulses(1);
            var writer = sender.Writer;
            writer.Begin(0);
            DamageKind.Pulses(writer).To(Rows[target], amount);
            writer.End();
        }

        public void Stat(int target, int delta)
        {
            var sender = Tick.BeginPulses(1);
            var writer = sender.Writer;
            writer.Begin(0);
            StatChangeKind.Pulses(writer).To(Rows[target], delta);
            writer.End();
        }

        public Playback[] Slots(int row)
        {
            var buffer = Entities.GetBuffer<Playback>(Rows[row]);
            var slots = new Playback[buffer.Length];
            for (var i = 0; i < slots.Length; i++)
                slots[i] = buffer[i];
            return slots;
        }

        public void Edit(int row, int slot, Func<Playback, Playback> change)
        {
            var buffer = Entities.GetBuffer<Playback>(Rows[row]);
            buffer[slot] = change(buffer[slot]);
        }

        public int Entries<T>(int row) where T : unmanaged, IBufferElementData
        {
            return Entities.GetBuffer<T>(Rows[row]).Length;
        }

        public int Spans(int row, string kind)
        {
            Entities.CompleteAllTrackedJobs();
            using var query = Entities.CreateEntityQuery(typeof(TimelineLibrary));
            var index = query.GetSingleton<TimelineLibrary>().Kinds;
            var id = index.KindOf(KindIndex.IdOf(kind));
            var slots = Entities.GetBuffer<Playback>(Rows[row], true);
            var clock = Entities.HasComponent<TimelineClock>(Rows[row]) ? Entities.GetComponentData<TimelineClock>(Rows[row]).Value : (ushort)0;
            var spans = 0;
            for (var i = 0; i < slots.Length; i++)
            {
                var slot = slots[i];
                if (slot.Timeline == 0 || !global::Tl.KindScore.Listed(slot.Flags)) continue;
                spans += index.SpanCount(slot.Timeline, TimelineTicks.Real(in slot, clock), id);
            }
            return spans;
        }

        public bool Active<T>(int row) where T : unmanaged, IComponentData, IEnableableComponent
        {
            return Entities.IsComponentEnabled<T>(Rows[row]);
        }

        public DynamicBuffer<TimelineEvent<Cue>> Cues(int row)
        {
            Entities.CompleteAllTrackedJobs();
            return Entities.GetBuffer<TimelineEvent<Cue>>(Rows[row]);
        }

        public Motion Motion(int row) => Entities.GetComponentData<Movement_MotionData>(Rows[row]).Value;

        public int Stamina(int row) => Entities.GetComponentData<Movement_StaminaData>(Rows[row]).Value.Value;

        public int Health(int row) => Entities.GetComponentData<Vitals_HealthData>(Rows[row]).Value.Value;

        public void Dispose()
        {
            Entities.CompleteAllTrackedJobs();
            if (World.IsCreated)
                World.Dispose();
            _library?.Dispose();
        }
    }
}
