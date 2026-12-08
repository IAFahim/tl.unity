using System;
using System.Collections.Generic;
using Tl;
using Tl.Gen.Tlb;
using Tl.Unity;
using Unity.Burst;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Entities;
using Playback = Tl.Unity.Playback;

namespace KindPureDispatch
{
    [TlState]
    public partial struct Health { public int Value; }

    [TlState]
    public partial struct ObservedHealth { public int Value; }

    [TimelineKind(Accepts = KindEntries.Pulses)]
    public struct Damage
    {
        public static void Combine(ref int total, in int next) => total += next;
        public static void Apply(in int total, ref Health health) => health.Value -= total;
    }

    [TimelineKind(Combine = KindCombine.Sum)]
    public struct Observe
    {
        public static void Combine(ref int total, in int next) => total += next;
        public static void Apply(in int total, in Health health, ref ObservedHealth observed) => observed.Value = health.Value;
    }

    public struct DamageClip { public int Amount; }
    public struct DamageTrack : IBlend<DamageClip>
    {
        public void Blend(in DamageClip first, in DamageClip second, float factor, out DamageClip result) => result = first;
    }

    public struct ObserveClip { }
    public struct ObserveTrack : IBlend<ObserveClip>
    {
        public void Blend(in ObserveClip first, in ObserveClip second, float factor, out ObserveClip result) => result = first;
    }

    [TimelineSystemMember(typeof(ApplyDamage))]
    public struct Hit : ITrack<DamageTrack, DamageClip>
    {
        [Pulse(typeof(Damage), On = ClipEvent.Start)]
        public static int Start(in Frame<DamageTrack, DamageClip> frame) => frame.Direction > 0 ? frame.Clip.Amount : 0;
    }

    [TimelineSystemMember(typeof(ReadHealth))]
    public struct Sample : ITrack<ObserveTrack, ObserveClip>
    {
        [Feeds(typeof(Observe))]
        public static int Evaluate(in Frame<ObserveTrack, ObserveClip> frame) => frame.Direction;
    }

    [TimelineSystem]
    public ref partial struct ApplyDamage
    {
        public Span<Health> Health;
    }

    [TimelineSystem]
    public ref partial struct ReadHealth
    {
        public ReadOnlySpan<Health> Health;
        public Span<ObservedHealth> Observed;
    }

    public struct DispatchGroup : ISharedComponentData { public int Value; }

    [BurstCompile]
    [DisableAutoCreation]
    public partial struct DispatchSystem : ISystem
    {
        public TimelineJobs.Fused Jobs;

        [BurstCompile]
        public void OnCreate(ref SystemState state) => Jobs.Create(ref state);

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
    public partial struct StandaloneDamageSystem : ISystem
    {
        TimelineJobs.ApplyDamage _jobs;

        [BurstCompile]
        public void OnCreate(ref SystemState state)
        {
            state.RequireForUpdate<TimelineLibrary>();
            state.RequireForUpdate<TimelineStep>();
            _jobs = TimelineJobs.ApplyDamage.Create(ref state);
        }

        [BurstCompile]
        public void OnUpdate(ref SystemState state)
        {
            var library = SystemAPI.GetSingleton<TimelineLibrary>();
            var step = SystemAPI.GetSingleton<TimelineStep>();
            state.Dependency = _jobs.Schedule(ref state, library.View, library.Kinds, step.Forward, state.Dependency);
        }
    }

    public sealed unsafe class DispatchWorld : IDisposable
    {
        readonly World _world = new World("TlExactSpillDispatch");
        readonly TlLibrary _library;
        readonly Entity _published;
        readonly SystemHandle _tick;
        readonly SystemHandle _dispatch;
        readonly SystemHandle _standaloneDamage;
        readonly bool _wrappers;
        bool _forward = true;

        public EntityManager Entities => _world.EntityManager;
        public Entity Row { get; }
        public SystemHandle TickHandle => _tick;
        public TimelineLibrary LibrarySingleton => Entities.GetComponentData<TimelineLibrary>(_published);
        public int Health => _wrappers ? Entities.GetComponentData<ApplyDamage_HealthData>(Row).Value.Value : Entities.GetComponentData<Health>(Row).Value;
        public int ObservedHealth => _wrappers ? Entities.GetComponentData<ReadHealth_ObservedData>(Row).Value.Value : Entities.GetComponentData<ObservedHealth>(Row).Value;

        public DispatchWorld(byte[] library, bool dense, bool wrappers = false)
        {
            _wrappers = wrappers;
            _library = TlLibrary.FromBytes(library);
            _published = _library.Publish(Entities);
            _tick = _world.CreateSystem<TimelineKindTickSystem>();
            _dispatch = _world.CreateSystem<DispatchSystem>();
            _standaloneDamage = _world.CreateSystem<StandaloneDamageSystem>();
            _world.Unmanaged.GetUnsafeSystemRef<DispatchSystem>(_dispatch).Jobs.DenseEnabled = dense;
            Row = SpawnRow();
        }

        public Entity SpawnRow()
        {
            var types = new List<ComponentType> { typeof(Playback), typeof(TimelineRequest), typeof(TimelinePlaying) };
            if (_wrappers)
            {
                types.Add(typeof(ApplyDamage_HealthData));
                types.Add(typeof(ReadHealth_HealthData));
                types.Add(typeof(ReadHealth_ObservedData));
            }
            else
            {
                types.Add(typeof(Health));
                types.Add(typeof(ObservedHealth));
            }
            types.AddRange(DamageKind.Types);
            types.AddRange(ObserveKind.Types);
            var entity = Entities.CreateEntity(types.ToArray());
            Entities.SetComponentEnabled<TimelinePlaying>(entity, false);
            if (_wrappers)
            {
                Entities.SetComponentData(entity, new ApplyDamage_HealthData { Value = new Health { Value = 100 } });
                Entities.SetComponentData(entity, new ReadHealth_HealthData { Value = new Health { Value = 73 } });
            }
            else
                Entities.SetComponentData(entity, new Health { Value = 100 });
            DamageKind.Init(Entities, entity);
            ObserveKind.Init(Entities, entity);
            return entity;
        }

        public void Step(bool forward, bool schedule = true)
        {
            if (forward != _forward)
            {
                Entities.SetComponentData(_published, new TimelineStep { Forward = forward });
                _forward = forward;
            }
            _tick.Update(_world.Unmanaged);
            if (schedule) Schedule(0);
        }

        public void Schedule(ulong skip)
        {
            _world.Unmanaged.GetUnsafeSystemRef<DispatchSystem>(_dispatch).Jobs.Skip = skip;
            _dispatch.Update(_world.Unmanaged);
        }

        public void ScheduleDamage() => _standaloneDamage.Update(_world.Unmanaged);

        public bool IsDense => IsDenseEntity(Row);

        public bool HasExactPulses => HasExactPulsesEntity(Row);

        public bool IsDenseEntity(Entity entity)
        {
            var slots = Entities.GetBuffer<Playback>(entity, true);
            return DenseSlots.IsDense((global::Tl.Playback*)slots.GetUnsafeReadOnlyPtr(), slots.Length);
        }

        public bool HasExactPulsesEntity(Entity entity)
        {
            var slots = Entities.GetBuffer<Playback>(entity, true);
            return slots.Length != 0 && DenseSlots.HasExactPulses((global::Tl.Playback*)slots.GetUnsafeReadOnlyPtr());
        }

        public void Dispose()
        {
            Entities.CompleteAllTrackedJobs();
            _world.Dispose();
            _library.Dispose();
        }

        public static byte[] Library()
        {
            const string name = "health";
            var timeline = new TypedTimeline { Name = name, Duration = 8, Loops = true };
            var pulse = new TypedTrack { Name = "damage", Type = typeof(DamageTrack), Data = Raw(default(DamageTrack)) };
            pulse.Clips.Add(new TypedClip { Type = typeof(DamageClip), Start = 3, End = 6, Data = Raw(new DamageClip { Amount = 7 }) });
            var span = new TypedTrack { Name = "observe", Type = typeof(ObserveTrack), Data = Raw(default(ObserveTrack)) };
            span.Clips.Add(new TypedClip { Type = typeof(ObserveClip), Start = 0, End = 8, Data = Raw(default(ObserveClip)) });
            timeline.Tracks.Add(pulse);
            timeline.Tracks.Add(span);
            return Bake(typeof(Hit), timeline);
        }

        public static byte[] SpilledLibrary()
        {
            var first = new TypedTimeline { Name = "a", Duration = 8, Next = "b" };
            var firstArc = new TypedTrack { Name = "t0", Type = typeof(KindPure.ArcTrack), Data = Raw(new KindPure.ArcTrack { Scale = 1f }) };
            firstArc.Clips.Add(new TypedClip { Type = typeof(KindPure.ArcClip), Start = 0, End = 8, Data = Raw(new KindPure.ArcClip { Velocity = 2 }) });
            first.Tracks.Add(firstArc);
            var damage = new TypedTrack { Name = "t1", Type = typeof(KindPure.HitTrack), Data = Raw(new KindPure.HitTrack { Scale = 1f }) };
            damage.Clips.Add(new TypedClip { Type = typeof(KindPure.HitClip), Start = 3, End = 6, Data = Raw(new KindPure.HitClip { Amount = 7 }) });
            first.Tracks.Add(damage);

            var next = new TypedTimeline { Name = "b", Duration = 8, Loops = true };
            var nextArc = new TypedTrack { Name = "t0", Type = typeof(KindPure.ArcTrack), Data = Raw(new KindPure.ArcTrack { Scale = 1f }) };
            nextArc.Clips.Add(new TypedClip { Type = typeof(KindPure.ArcClip), Start = 0, End = 8, Data = Raw(new KindPure.ArcClip { Velocity = 3 }) });
            next.Tracks.Add(nextArc);

            var parallel = new TypedTimeline { Name = "c", Duration = 16, Loops = true };
            var walk = new TypedTrack { Name = "t0", Type = typeof(KindPure.WalkTrack), Data = Raw(new KindPure.WalkTrack { Scale = 1f }) };
            walk.Clips.Add(new TypedClip { Type = typeof(KindPure.WalkClip), Start = 0, End = 16, Data = Raw(new KindPure.WalkClip { Speed = 1 }) });
            parallel.Tracks.Add(walk);
            return Bake(typeof(KindPure.WalkTrack), first, next, parallel);
        }

        static byte[] Bake(Type track, params TypedTimeline[] timelines)
        {
            var names = new List<string>(timelines.Length);
            foreach (var timeline in timelines) names.Add(timeline.Name);
            var manifest = LibraryBake.Manifest(names, new List<string>(), 60);
            var kinds = LibraryBake.Kinds(new[] { track.Assembly });
            var parts = new List<LibraryPart>(timelines.Length);
            foreach (var timeline in timelines)
            {
                var tlb = LibraryBake.BakeTyped(timeline, manifest);
                parts.Add(new LibraryPart
                {
                    Name = timeline.Name,
                    Tlb = tlb,
                    Kinds = LibraryBake.KindPayload(timeline.Name, tlb, kinds),
                    Next = (ushort)LibraryAssembler.NextOf(tlb),
                });
            }
            return LibraryAssembler.Assemble(parts, 60, LibrarySettings.Default);
        }

        static byte[] Raw<T>(T value) where T : unmanaged
        {
            var bytes = new byte[sizeof(T)];
            fixed (byte* at = bytes) *(T*)at = value;
            return bytes;
        }
    }
}
