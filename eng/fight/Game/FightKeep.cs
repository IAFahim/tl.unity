using System;
using System.Diagnostics;
using FightHost;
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
    public struct KeptFighter : IComponentData
    {
        public Fighter Value;
    }

    [BurstCompile]
    public unsafe struct FightKeepJob : IJob
    {
        public ComponentLookup<KeptFighter> Kept;
        [NativeDisableUnsafePtrRestriction] public FightState* State;
        public bool Restores;

        public void Execute()
        {
            for (var e = 0; e < State->Brain.Arena.Fighters; e++)
            {
                ref var kept = ref Kept.GetRefRW(State->Fighters[e]).ValueRW;
                if (Restores) State->Brain.Fighters[e] = kept.Value;
                else kept.Value = State->Brain.Fighters[e];
            }
        }
    }

    [BurstCompile]
    [DisableAutoCreation]
    public unsafe partial struct FightKeepSystem : ISystem
    {
        public FightState* State;
        public bool Restores;
        ComponentLookup<KeptFighter> _kept;

        public void OnCreate(ref SystemState state) => _kept = state.GetComponentLookup<KeptFighter>();

        [BurstCompile]
        public void OnUpdate(ref SystemState state)
        {
            state.CompleteDependency();
            _kept.Update(ref state);
            new FightKeepJob { Kept = _kept, State = State, Restores = Restores }.Run();
        }
    }

    public sealed unsafe partial class FightWorld
    {
        const int ChunkBytes = 16384;

        SystemHandle _keep, _record;
        TlRewindBuffer _kept;

        public int KeptSteps => (int)(_kept.Latest - _kept.Oldest);
        public long KeptBytes => _kept.NativeBytes;

        public void Keep(int steps)
        {
            _entities.CompleteAllTrackedJobs();
            for (var e = 0; e < _fighters; e++) _entities.AddComponent<KeptFighter>(_state->Fighters[e]);
            _keep = _world.CreateSystem<FightKeepSystem>();
            _world.Unmanaged.GetUnsafeSystemRef<FightKeepSystem>(_keep).State = _state;
            _record = _world.CreateSystem<TlRewindRecordSystem>();
            _kept = TlRewindBuffer.Create(_entities, steps)
                .Keep<Animated>().Keep<Body>().Keep<Weapon>().Keep<Combo>().Keep<Guarded>().Keep<Health>().Keep<Boons>().Keep<Purse>().Keep<Glow>().Keep<Heard>().Keep<KeptFighter>();
            Record();
        }

        void Copy(bool restores)
        {
            _world.Unmanaged.GetUnsafeSystemRef<FightKeepSystem>(_keep).Restores = restores;
            _keep.Update(_world.Unmanaged);
        }

        public double Record()
        {
            Copy(false);
            var from = Stopwatch.GetTimestamp();
            _record.Update(_world.Unmanaged);
            _entities.CompleteAllTrackedJobs();
            return (Stopwatch.GetTimestamp() - from) * 1000d / Stopwatch.Frequency;
        }

        public bool Back(int steps) => _kept.Back(_entities, steps);

        public void Return() => _kept.Return(_entities);

        public bool Replay(int steps, long[] at)
        {
            var arrived = false;
            return _kept.Again(_entities, _kept.Latest - steps, () =>
            {
                if (!arrived)
                {
                    Copy(true);
                    _state->Step -= steps;
                    arrived = true;
                }
                Run(at, false);
                Record();
            });
        }

        public void Memory(out double chunk, out double buffers, out int game)
        {
            _entities.CompleteAllTrackedJobs();
            game = sizeof(Animated) + sizeof(Body) + sizeof(Weapon) + sizeof(Combo) + sizeof(Guarded) + sizeof(Health) + sizeof(Boons) + sizeof(Purse) + sizeof(Glow) + sizeof(Heard);
            chunk = ChunkBytes / (double)ChunkCapacity;
            var bytes = 0L;
            using var query = new EntityQueryBuilder(Allocator.Temp).WithAll<Playback, Body>().WithOptions(EntityQueryOptions.IgnoreComponentEnabledState).Build(_entities);
            using var chunks = query.ToArchetypeChunkArray(Allocator.Temp);
            foreach (var part in chunks)
            {
                using var types = part.Archetype.GetComponentTypes(Allocator.Temp);
                foreach (var type in types)
                {
                    if (!type.IsBuffer) continue;
                    var info = TypeManager.GetTypeInfo(type.TypeIndex);
                    var handle = _entities.GetDynamicComponentTypeHandle(ComponentType.ReadOnly(type.TypeIndex));
                    var rows = part.GetUntypedBufferAccessor(ref handle);
                    for (var e = 0; e < rows.Length; e++)
                    {
                        var room = rows.GetBufferCapacity(e);
                        if (room > info.BufferCapacity) bytes += (long)room * rows.ElementSize;
                    }
                }
            }
            buffers = bytes / (double)_fighters;
        }
    }
}
