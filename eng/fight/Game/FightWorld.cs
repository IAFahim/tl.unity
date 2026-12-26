using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using FightHost;
using Tl.Unity;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Entities;

#if FIGHT_FUSED
namespace FightFused
#else
namespace Fight
#endif
{
    public sealed unsafe partial class FightWorld : IFight
    {
        const int OrdersPerFighter = 32;

        readonly int _fighters;
        readonly World _world;
        readonly EntityManager _entities;
        readonly TlLibrary _library;
        readonly SystemHandle _decide, _send, _tick, _kinds, _move;
        readonly List<IntPtr> _blocks = new List<IntPtr>();
        readonly FightState* _state;

        public int Step => _state->Step;
        public bool Full => _state->Orders.Full;
        public int ChunkCapacity => _entities.GetChunk(_state->Fighters[0]).Capacity;

        public long Dropped
        {
            get
            {
                var tick = _entities.GetComponentData<TimelineKindTick>(_tick);
                return (long)tick.DroppedPulses + tick.DroppedStarts;
            }
        }

        public FightWorld(byte[] library, byte[] rules, Shape shape, bool packs)
        {
            _fighters = shape.Fighters;
            _world = new World("Fight");
            _entities = _world.EntityManager;
            _library = TlLibrary.FromBytes(library);
            _library.Publish(_entities);
            _state = Block<FightState>(1);
            _state->Step = -1;
            _state->Fighters = Block<Entity>(_fighters);
            _state->Orders.Capacity = _fighters * OrdersPerFighter;
            _state->Orders.Items = Block<Order>(_state->Orders.Capacity);
            _state->Brain.Fighters = Block<Fighter>(_fighters);
            _state->Brain.ClassCount = (rules.Length - sizeof(Effects)) / sizeof(Moves);
            _state->Brain.Classes = Block<Moves>(_state->Brain.ClassCount);
            fixed (byte* from = rules)
            {
                _state->Brain.Effects = *(Effects*)from;
                UnsafeUtility.MemCpy(_state->Brain.Classes, from + sizeof(Effects), (long)_state->Brain.ClassCount * sizeof(Moves));
            }
            _state->Brain.Arena = new Arena
            {
                Fighters = _fighters, BrawlSize = shape.BrawlSize, Heroes = shape.Heroes, PassivesPerHero = shape.PassivesPerHero, PassivesPerFoe = shape.PassivesPerFoe,
            };
            Spawn();
            _tick = _world.CreateSystem<TimelineKindTickSystem>();
#if FIGHT_FUSED
            _kinds = _world.CreateSystem<FightFusedSystem>();
            _world.Unmanaged.GetUnsafeSystemRef<FightFusedSystem>(_kinds).Jobs.DenseEnabled = packs;
#else
            _kinds = _world.CreateSystem<TlKindSystem<global::Tl.Generated.TlAuto_FightWritten_Jobs>>();
#endif
            _decide = _world.CreateSystem<FightDecideSystem>();
            _send = _world.CreateSystem<FightSendSystem>();
            _move = _world.CreateSystem<FightMoveSystem>();
            _world.Unmanaged.GetUnsafeSystemRef<FightDecideSystem>(_decide).State = _state;
            _world.Unmanaged.GetUnsafeSystemRef<FightSendSystem>(_send).State = _state;
            _world.Unmanaged.GetUnsafeSystemRef<FightMoveSystem>(_move).State = _state;
            _decide.Update(_world.Unmanaged);
            _send.Update(_world.Unmanaged);
            _state->Step = 0;
        }

        T* Block<T>(int count) where T : unmanaged
        {
            var bytes = Math.Max(64, (long)count * sizeof(T));
            var block = UnsafeUtility.Malloc(bytes, 64, Allocator.Persistent);
            UnsafeUtility.MemClear(block, bytes);
            _blocks.Add((IntPtr)block);
            return (T*)block;
        }

        void Spawn()
        {
            var types = new List<ComponentType>
            {
                typeof(Playback), typeof(TimelineRequest), typeof(TimelinePlaying), typeof(TimelineHorizon),
                typeof(Animated), typeof(Body), typeof(Weapon), typeof(Combo), typeof(Guarded), typeof(Health), typeof(Boons), typeof(Purse), typeof(Glow), typeof(Heard),
            };
            types.AddRange(PlayLayerKind.Types);
            types.AddRange(DriveKind.Types);
            types.AddRange(KickKind.Types);
            types.AddRange(StrikeKind.Types);
            types.AddRange(GuardKind.Types);
            types.AddRange(HarmKind.Types);
            types.AddRange(BlessKind.Types);
            types.AddRange(SpendKind.Types);
            types.AddRange(ShineKind.Types);
#if FIGHT_FUSED
            types.AddRange(ChainKind.Types);
            types.AddRange(SoundKind.Types);
#else
            types.AddRange(FootstepKind.Types);
            types.Add(typeof(TimelineEvent<Cue>));
            types.Add(typeof(TimelineEvent<Openings>));
#endif
            var archetype = _entities.CreateArchetype(types.ToArray());
            using var made = _entities.CreateEntity(archetype, _fighters, Allocator.Temp);
            for (var e = 0; e < _fighters; e++)
            {
                var fighter = _state->Fighters[e] = made[e];
                _entities.SetComponentEnabled<TimelinePlaying>(fighter, false);
                PlayLayerKind.Init(_entities, fighter);
                DriveKind.Init(_entities, fighter);
                KickKind.Init(_entities, fighter);
                StrikeKind.Init(_entities, fighter);
                GuardKind.Init(_entities, fighter);
                HarmKind.Init(_entities, fighter);
                BlessKind.Init(_entities, fighter);
                SpendKind.Init(_entities, fighter);
                ShineKind.Init(_entities, fighter);
#if FIGHT_FUSED
                ChainKind.Init(_entities, fighter);
                SoundKind.Init(_entities, fighter);
#else
                FootstepKind.Init(_entities, fighter);
#endif
            }
        }

        public void Run(long[] at, bool split)
        {
            at[0] = Stopwatch.GetTimestamp();
            _decide.Update(_world.Unmanaged);
            at[1] = Stopwatch.GetTimestamp();
            _send.Update(_world.Unmanaged);
            at[2] = Stopwatch.GetTimestamp();
            _tick.Update(_world.Unmanaged);
            if (split) _entities.CompleteAllTrackedJobs();
            at[3] = Stopwatch.GetTimestamp();
            _kinds.Update(_world.Unmanaged);
            _entities.CompleteAllTrackedJobs();
            at[4] = Stopwatch.GetTimestamp();
            _move.Update(_world.Unmanaged);
            at[5] = Stopwatch.GetTimestamp();
            _state->Step++;
        }

        public int Packed()
        {
            var packed = 0;
            for (var e = 0; e < _fighters; e++)
            {
                var slots = _entities.GetBuffer<Playback>(_state->Fighters[e], true);
                if (DenseSlots.IsDense((global::Tl.Playback*)slots.GetUnsafeReadOnlyPtr(), slots.Length)) packed++;
            }
            return packed;
        }

        public int Live(out int most)
        {
            var all = 0;
            most = 0;
            for (var e = 0; e < _fighters; e++)
            {
                var live = 0;
                var slots = _entities.GetBuffer<Playback>(_state->Fighters[e], true);
                for (var i = 0; i < slots.Length; i++)
                    if (slots[i].Timeline != 0) live++;
                all += live;
                most = Math.Max(most, live);
            }
            return all;
        }

        public string Hashes()
        {
            var text = new StringBuilder();
            Column<Animated>(text, "Animated");
            Column<Body>(text, "Body");
            Column<Weapon>(text, "Weapon");
            Column<Combo>(text, "Combo");
            Column<Guarded>(text, "Guarded");
            Column<Health>(text, "Health");
            Column<Boons>(text, "Boons");
            Column<Purse>(text, "Purse");
            Column<Glow>(text, "Glow");
            Column<Heard>(text, "Heard");
            var hash = 2166136261u;
            Mix(ref hash, (byte*)_state->Brain.Fighters, (long)_fighters * sizeof(Fighter));
            return text.Append("Fighter=").Append(hash.ToString("X8", CultureInfo.InvariantCulture)).ToString();
        }

        void Column<T>(StringBuilder text, string name) where T : unmanaged, IComponentData
        {
            var hash = 2166136261u;
            for (var e = 0; e < _fighters; e++)
            {
                var value = _entities.GetComponentData<T>(_state->Fighters[e]);
                Mix(ref hash, (byte*)&value, sizeof(T));
            }
            text.Append(name).Append('=').Append(hash.ToString("X8", CultureInfo.InvariantCulture)).Append(' ');
        }

        static void Mix(ref uint hash, byte* bytes, long count)
        {
            for (var i = 0L; i < count; i++) hash = unchecked((hash ^ bytes[i]) * 16777619u);
        }

        public void Dispose()
        {
            _entities.CompleteAllTrackedJobs();
            if (_kept.IsCreated) _kept.Dispose(_entities);
            _world.Dispose();
            _library.Dispose();
            foreach (var block in _blocks) UnsafeUtility.Free((void*)block, Allocator.Persistent);
        }
    }
}
