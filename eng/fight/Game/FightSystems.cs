using Tl.Unity;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Entities;
using Unity.Jobs;

#if FIGHT_FUSED
namespace FightFused
#else
namespace Fight
#endif
{
    public unsafe struct FightState
    {
        public Brain Brain;
        public Orders Orders;
        public Entity* Fighters;
        public int Step;
    }

    public unsafe struct Rows : IRows
    {
        [NativeDisableUnsafePtrRestriction] public Entity* Fighters;
        ComponentLookup<Animated> _animated;
        ComponentLookup<Body> _body;
        ComponentLookup<Weapon> _weapon;
        ComponentLookup<Combo> _combo;
        ComponentLookup<Guarded> _guarded;
        ComponentLookup<Health> _health;
        ComponentLookup<Boons> _boons;
        ComponentLookup<Purse> _purse;
        ComponentLookup<Glow> _glow;
        ComponentLookup<Heard> _heard;

        public static Rows Create(ref SystemState state) => new Rows
        {
            _animated = state.GetComponentLookup<Animated>(),
            _body = state.GetComponentLookup<Body>(),
            _weapon = state.GetComponentLookup<Weapon>(),
            _combo = state.GetComponentLookup<Combo>(),
            _guarded = state.GetComponentLookup<Guarded>(),
            _health = state.GetComponentLookup<Health>(),
            _boons = state.GetComponentLookup<Boons>(),
            _purse = state.GetComponentLookup<Purse>(),
            _glow = state.GetComponentLookup<Glow>(),
            _heard = state.GetComponentLookup<Heard>(),
        };

        public void Update(ref SystemState state, Entity* fighters)
        {
            Fighters = fighters;
            _animated.Update(ref state);
            _body.Update(ref state);
            _weapon.Update(ref state);
            _combo.Update(ref state);
            _guarded.Update(ref state);
            _health.Update(ref state);
            _boons.Update(ref state);
            _purse.Update(ref state);
            _glow.Update(ref state);
            _heard.Update(ref state);
        }

        public ref Animated Animated(int fighter) => ref _animated.GetRefRW(Fighters[fighter]).ValueRW;
        public ref Body Body(int fighter) => ref _body.GetRefRW(Fighters[fighter]).ValueRW;
        public ref Weapon Weapon(int fighter) => ref _weapon.GetRefRW(Fighters[fighter]).ValueRW;
        public ref Combo Combo(int fighter) => ref _combo.GetRefRW(Fighters[fighter]).ValueRW;
        public ref Guarded Guarded(int fighter) => ref _guarded.GetRefRW(Fighters[fighter]).ValueRW;
        public ref Health Health(int fighter) => ref _health.GetRefRW(Fighters[fighter]).ValueRW;
        public ref Boons Boons(int fighter) => ref _boons.GetRefRW(Fighters[fighter]).ValueRW;
        public ref Purse Purse(int fighter) => ref _purse.GetRefRW(Fighters[fighter]).ValueRW;
        public ref Glow Glow(int fighter) => ref _glow.GetRefRW(Fighters[fighter]).ValueRW;
        public ref Heard Heard(int fighter) => ref _heard.GetRefRW(Fighters[fighter]).ValueRW;
    }

    [BurstCompile(FloatMode = FloatMode.Strict, FloatPrecision = FloatPrecision.Standard)]
    public unsafe struct FightDecideJob : IJob
    {
        public Rows Rows;
        [NativeDisableUnsafePtrRestriction] public FightState* State;

        public void Execute()
        {
            State->Orders.Count = 0;
            if (State->Step < 0)
            {
                State->Brain.Enter(ref Rows, ref State->Orders);
                return;
            }
            State->Brain.Decide(ref Rows, ref State->Orders, State->Step);
            State->Brain.Resolve(ref Rows, ref State->Orders);
#if FIGHT_FUSED
            State->Brain.Clear(ref Rows);
#endif
        }
    }

    [BurstCompile]
    [DisableAutoCreation]
    public unsafe partial struct FightDecideSystem : ISystem
    {
        public FightState* State;
        Rows _rows;

        public void OnCreate(ref SystemState state) => _rows = Rows.Create(ref state);

        [BurstCompile]
        public void OnUpdate(ref SystemState state)
        {
            state.CompleteDependency();
            _rows.Update(ref state, State->Fighters);
            new FightDecideJob { Rows = _rows, State = State }.Run();
        }
    }

    [BurstCompile]
    [DisableAutoCreation]
    public unsafe partial struct FightSendSystem : ISystem
    {
        public FightState* State;
        BufferLookup<TimelineRequest> _requests;

        public void OnCreate(ref SystemState state) => _requests = state.GetBufferLookup<TimelineRequest>();

        [BurstCompile]
        public void OnUpdate(ref SystemState state)
        {
            state.CompleteDependency();
            _requests.Update(ref state);
            var harms = 0;
            for (var i = 0; i < State->Orders.Count; i++)
            {
                ref var order = ref State->Orders.Items[i];
                if (order.Kind == OrderKind.Harm)
                {
                    harms++;
                    continue;
                }
                var requests = _requests[State->Fighters[order.Fighter]];
                switch (order.Kind)
                {
                    case OrderKind.Start: requests.Add(TimelineRequest.Start(0, (ushort)order.Value, order.At)); break;
                    case OrderKind.StopAll: requests.Add(TimelineRequest.StopAll(0)); break;
                    case OrderKind.Reset: requests.Add(TimelineRequest.Reset(0)); break;
                    case OrderKind.Freeze: requests.Add(TimelineRequest.PauseChannel(0, Brain.Action)); break;
                    case OrderKind.Unfreeze: requests.Add(TimelineRequest.ResumeChannel(0, Brain.Action)); break;
                    case OrderKind.Hurry: requests.Add(TimelineRequest.SetChannelSpeed(0, Brain.Action, (ushort)order.Value)); break;
                }
            }
            if (harms == 0) return;
            var sender = SystemAPI.GetSingleton<TimelineKindTick>().BeginPulses(1);
            var writer = sender.Writer;
            writer.Begin(0);
            var harm = HarmKind.Pulses(writer);
            for (var i = 0; i < State->Orders.Count; i++)
                if (State->Orders.Items[i].Kind == OrderKind.Harm) harm.To(State->Fighters[State->Orders.Items[i].Fighter], State->Orders.Items[i].Value);
            writer.End();
        }
    }

    [BurstCompile(FloatMode = FloatMode.Strict, FloatPrecision = FloatPrecision.Standard)]
    public unsafe struct FightMoveJob : IJob
    {
        public Rows Rows;
        [NativeDisableUnsafePtrRestriction] public FightState* State;
#if !FIGHT_FUSED
        [ReadOnly] public BufferLookup<TimelineEvent<Cue>> Cues;
        [ReadOnly] public BufferLookup<TimelineEvent<Openings>> Windows;
#endif

        public void Execute()
        {
#if !FIGHT_FUSED
            for (var e = 0; e < State->Brain.Arena.Fighters; e++)
            {
                if (State->Brain.Fighters[e].Frozen == 0) Rows.Combo(e) = default;
                var windows = Windows[State->Fighters[e]];
                if (windows.Length != 0) Rows.Combo(e).Open = windows[windows.Length - 1].Record.Value;
                var cues = Cues[State->Fighters[e]];
                for (var i = 0; i < cues.Length; i++)
                {
                    var cue = cues[i].Record.Value;
                    ref var heard = ref Rows.Heard(e);
                    heard.Count++;
                    heard.Sum += cue.Sound * 31 + cue.Effect * 7 + cue.Socket;
                    heard.Shake += cue.Shake;
                }
            }
#endif
            State->Brain.Move(ref Rows);
        }
    }

    [BurstCompile]
    [DisableAutoCreation]
    public unsafe partial struct FightMoveSystem : ISystem
    {
        public FightState* State;
        Rows _rows;
#if !FIGHT_FUSED
        BufferLookup<TimelineEvent<Cue>> _cues;
        BufferLookup<TimelineEvent<Openings>> _windows;
#endif

        public void OnCreate(ref SystemState state)
        {
            _rows = Rows.Create(ref state);
#if !FIGHT_FUSED
            _cues = state.GetBufferLookup<TimelineEvent<Cue>>(true);
            _windows = state.GetBufferLookup<TimelineEvent<Openings>>(true);
#endif
        }

        [BurstCompile]
        public void OnUpdate(ref SystemState state)
        {
            state.CompleteDependency();
            _rows.Update(ref state, State->Fighters);
#if FIGHT_FUSED
            new FightMoveJob { Rows = _rows, State = State }.Run();
#else
            _cues.Update(ref state);
            _windows.Update(ref state);
            new FightMoveJob { Rows = _rows, State = State, Cues = _cues, Windows = _windows }.Run();
#endif
        }
    }

#if FIGHT_FUSED
    [BurstCompile]
    [DisableAutoCreation]
    public partial struct FightFusedSystem : ISystem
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
#endif
}
