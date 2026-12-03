using System;
using System.Collections.Generic;
using Tl;
using Tl.Unity;
using Unity.Burst;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Entities;

namespace ParamsGame
{
    public struct Motion { public float X, Y; }
    public struct Health { public int Value; }

    [TlClip("Params/Walk")]
    public struct WalkClip { public float Speed; public byte Priority; }
    public struct WalkTrack : IBlend<WalkClip>
    {
        public float Scale;
        public void Blend(in WalkClip first, in WalkClip second, float factor, out WalkClip result) => result = first;
    }

    public struct ArcClip { public float Velocity; }
    public struct ArcTrack : IBlend<ArcClip>
    {
        public float Scale;
        public void Blend(in ArcClip first, in ArcClip second, float factor, out ArcClip result) => result = first;
    }

    public struct HitClip { public int Amount; }
    public struct HitTrack : IBlend<HitClip>
    {
        public float Scale;
        public void Blend(in HitClip first, in HitClip second, float factor, out HitClip result) => result = first;
    }

    public struct DriftClip { public float Width; }
    public struct DriftTrack : IBlend<DriftClip>
    {
        public float Scale;
        public void Blend(in DriftClip first, in DriftClip second, float factor, out DriftClip result) => result = first;
    }

    [TimelineKind(Combine = KindCombine.Sum)]
    public struct Stride
    {
        public static void Combine(ref float total, in float next) => total += next;
        public static void Apply(in float total, ref Motion motion) => motion.X += total;
    }

    [TimelineKind(Combine = KindCombine.Sum)]
    public struct Rise
    {
        public static void Combine(ref float total, in float next) => total += next;
        public static void Apply(in float total, ref Motion motion) => motion.Y += total;
    }

    [TimelineKind(Combine = KindCombine.Sum)]
    public struct Sway
    {
        public static void Combine(ref float total, in float next) => total += next;
        public static void Apply(in float total, ref Motion motion) => motion.X = motion.X * 0.5f + total;
    }

    [TimelineKind(Combine = KindCombine.Sum)]
    public struct Yaw
    {
        public static void Combine(ref float total, in float next) => total += next;
        public static void Apply(in float total, ref Motion motion) => motion.X = motion.X * 0.75f + total;
    }

    [TimelineKind(Combine = KindCombine.Sum)]
    public struct Zoom
    {
        public static void Combine(ref float total, in float next) => total += next;
        public static void Apply(in float total, ref Motion motion) => motion.Y = motion.Y * 0.5f + total;
    }

    [TimelineKind(Accepts = KindEntries.Pulses)]
    public struct Wound
    {
        public static void Combine(ref int total, in int next) => total += next;
        public static void Apply(in int total, ref Health health) => health.Value -= total;
    }

    [TimelineSystemMember(typeof(Weave))]
    public struct Walk : ITrack<WalkTrack, WalkClip>
    {
        [Feeds(typeof(Stride))]
        public static float Evaluate(in Frame<WalkTrack, WalkClip> f) => f.Direction * f.Clip.Speed * f.Track.Scale;
    }

    [TimelineSystemMember(typeof(Weave))]
    public struct Jump : ITrack<ArcTrack, ArcClip>
    {
        public static void Fold(in Frame<ArcTrack, ArcClip> f, out float lift) => lift = f.Direction * f.Clip.Velocity * f.Track.Scale;

        [Feeds(typeof(Rise))]
        public static float Evaluate(in float lift) => lift;
    }

    [TimelineSystemMember(typeof(Weave))]
    public struct Hit : ITrack<HitTrack, HitClip>
    {
        [Pulse(typeof(Wound), On = ClipEvent.Start)]
        public static int Start(in Frame<HitTrack, HitClip> f) => f.Direction > 0 ? f.Clip.Amount : 0;
    }

    [TimelineSystemMember(typeof(Weave))]
    public struct Drift : ITrack<DriftTrack, DriftClip>
    {
        [Feeds(typeof(Sway))]
        public static float SwayAcross(in Frame<DriftTrack, DriftClip> f) => f.Direction * f.Clip.Width * f.Track.Scale;

        [Feeds(typeof(Yaw))]
        public static float YawAcross(in Frame<DriftTrack, DriftClip> f) => f.Direction * f.Clip.Width * 0.5f * f.Track.Scale;

        [Feeds(typeof(Zoom))]
        public static float ZoomAcross(in Frame<DriftTrack, DriftClip> f) => f.Direction * f.Clip.Width * 0.25f * f.Track.Scale;
    }

    [TimelineSystem]
    public ref partial struct Weave
    {
        public Span<Motion> Motion;
        public Span<Health> Health;
    }

    [BurstCompile]
    [DisableAutoCreation]
    public partial struct WeaveSystem : ISystem
    {
        TimelineJobs.Weave _jobs;

        [BurstCompile]
        public void OnCreate(ref SystemState state)
        {
            state.RequireForUpdate<TimelineLibrary>();
            state.RequireForUpdate<TimelineStep>();
            _jobs = TimelineJobs.Weave.Create(ref state);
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
    public partial struct WeaveFusedSystem : ISystem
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

    public sealed class ParamWorld : IDisposable
    {
        public readonly World World;
        public readonly EntityManager Entities;
        public readonly Entity[] Rows;
        readonly TlLibrary _library;
        readonly SystemHandle _reach;
        readonly SystemHandle _tick;
        readonly SystemHandle _weave;
        readonly EntityQuery _step;
        bool _forward = true;

        public ParamWorld(int count, byte[] library, bool fused = false, bool dense = false)
        {
            World = new World("TlParams");
            Entities = World.EntityManager;
            _library = TlLibrary.FromBytes(library);
            _library.Publish(Entities);
            _reach = World.CreateSystem<TlKindReachSystem>();
            _tick = World.CreateSystem<TimelineKindTickSystem>();
            if (fused)
            {
                _weave = World.CreateSystem<WeaveFusedSystem>();
                World.Unmanaged.GetUnsafeSystemRef<WeaveFusedSystem>(_weave).Jobs.DenseEnabled = dense;
            }
            else _weave = World.CreateSystem<WeaveSystem>();
            _step = Entities.CreateEntityQuery(typeof(TimelineStep));
            Rows = new Entity[count];
            for (var i = 0; i < count; i++)
                Rows[i] = Spawn();
        }

        Entity Spawn()
        {
            var types = new List<ComponentType> { typeof(global::Tl.Unity.Playback), typeof(TimelineRequest), typeof(TimelinePlaying), typeof(Weave_MotionData), typeof(Weave_HealthData) };
            types.AddRange(StrideKind.Types);
            types.AddRange(RiseKind.Types);
            types.AddRange(WoundKind.Types);
            types.AddRange(SwayKind.Types);
            types.AddRange(YawKind.Types);
            types.AddRange(ZoomKind.Types);
            var entity = Entities.CreateEntity(types.ToArray());
            Entities.SetComponentEnabled<TimelinePlaying>(entity, false);
            StrideKind.Init(Entities, entity);
            RiseKind.Init(Entities, entity);
            WoundKind.Init(Entities, entity);
            SwayKind.Init(Entities, entity);
            YawKind.Init(Entities, entity);
            ZoomKind.Init(Entities, entity);
            Entities.SetComponentData(entity, new Weave_HealthData { Value = new Health { Value = 1000 } });
            return entity;
        }

        public void Start(int row, ushort timeline) => Entities.GetBuffer<TimelineRequest>(Rows[row]).Add(TimelineRequest.Start(0, timeline, 0));

        public void Step(bool forward)
        {
            if (forward != _forward)
            {
                _step.SetSingleton(new TimelineStep { Forward = forward });
                _forward = forward;
            }
            _reach.Update(World.Unmanaged);
            _tick.Update(World.Unmanaged);
            _weave.Update(World.Unmanaged);
            Entities.CompleteAllTrackedJobs();
        }

        public KindIndex Index
        {
            get
            {
                using var query = Entities.CreateEntityQuery(typeof(TimelineLibrary));
                return query.GetSingleton<TimelineLibrary>().Kinds;
            }
        }

        public unsafe bool IsDense(int row)
        {
            var slots = Entities.GetBuffer<global::Tl.Unity.Playback>(Rows[row], true);
            return DenseSlots.IsDense((global::Tl.Playback*)slots.GetUnsafeReadOnlyPtr(), slots.Length);
        }

        public Motion Motion(int row) => Entities.GetComponentData<Weave_MotionData>(Rows[row]).Value;

        public int Health(int row) => Entities.GetComponentData<Weave_HealthData>(Rows[row]).Value.Value;

        public void Dispose()
        {
            Entities.CompleteAllTrackedJobs();
            if (World.IsCreated)
                World.Dispose();
            _library.Dispose();
        }
    }
}
