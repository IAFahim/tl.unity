using System.Runtime.CompilerServices;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Entities;

namespace Tl.Unity
{
    public unsafe struct PlaybackSlots : global::Tl.IPlaybackSlots
    {
        DynamicBuffer<Playback> _buffer;
        global::Tl.Playback* _items;
        int _length;
        readonly int _entity;
        NativeList<ClosedPlayback> _closed;
        internal PlaybackSideRows Side;

        public PlaybackSlots(DynamicBuffer<Playback> buffer, int entity, NativeList<ClosedPlayback> closed, DynamicBuffer<PlaybackSideState> side)
        {
            _buffer = buffer;
            _items = (global::Tl.Playback*)buffer.GetUnsafePtr();
            _length = buffer.Length;
            _entity = entity;
            _closed = closed;
            Side = new PlaybackSideRows { Buffer = side };
        }

        public PlaybackSlots(DynamicBuffer<Playback> buffer, DynamicBuffer<PlaybackSideState> side) : this(buffer, -1, default, side)
        {
        }

        public int Length
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => _length;
        }

        public ref global::Tl.Playback this[int index]
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => ref _items[index];
        }

        public bool StartsPending => false;

        public bool TryAdd(in global::Tl.Playback playback)
        {
            if (_length >= TimelineKernel.MaxSlotsPerEntity) return false;
            var copy = playback;
            _buffer.Add(*(Playback*)&copy);
            _items = (global::Tl.Playback*)_buffer.GetUnsafePtr();
            _length++;
            return true;
        }

        public bool Admit(ushort timeline) => true;

        public void Close(int index)
        {
            if (_closed.IsCreated) _closed.Add(new ClosedPlayback { Entity = _entity, Slot = index, Value = *(Playback*)(_items + index) });
            if ((_items[index].Flags & global::Tl.PlaybackFlags.HasSideState) != 0) Side.Clear(index);
            _items[index] = default;
            while (_length > 0 && _items[_length - 1].Timeline == 0) _length--;
            _buffer.ResizeUninitialized(_length);
        }

        public uint InstanceKeyOf(int slot) => Side.Read(slot).InstanceKey;

        public void SetInstanceKey(int slot, uint key)
        {
            if (key != 0 || HasSide(slot)) Side.SetKey(slot, key);
        }

        public global::Tl.MotionHistory HistoryOf(int slot) => Side.Read(slot).History;

        public void SetHistory(int slot, in global::Tl.MotionHistory history)
        {
            if (HasSide(slot) || !history.Empty) Side.SetHistory(slot, ref _items[slot], history);
        }

        bool HasSide(int slot) => (_items[slot].Flags & global::Tl.PlaybackFlags.HasSideState) != 0;

        public void Purge(int index)
        {
        }
    }

    internal struct PlaybackSideRows
    {
        public DynamicBuffer<PlaybackSideState> Buffer;

        int Find(int slot)
        {
            if (Buffer.IsCreated)
                for (var i = 0; i < Buffer.Length; i++)
                    if (Buffer[i].Slot == slot) return i;
            return -1;
        }

        public PlaybackSideState Read(int slot)
        {
            var index = Find(slot);
            return index < 0 ? default : Buffer[index];
        }

        public void SetKey(int slot, uint key)
        {
            var index = Find(slot);
            var entry = index < 0 ? new PlaybackSideState { Slot = (byte)slot } : Buffer[index];
            entry.InstanceKey = key;
            Write(index, entry);
        }

        public unsafe global::Tl.MotionHistory HistoryOf(int slot, uint generation, in ArchetypeChunk chunk, EntityTypeHandle entities, int row, bool hasOwner = true)
        {
            var entry = Read(slot);
            if (entry.History.Empty || entry.History.Generation != generation) return default;
            var owner = hasOwner ? chunk.GetEntityDataPtrRO(entities)[row] : Entity.Null;
            return entry.HistoryFor(owner);
        }

        public unsafe void SetOwnedHistory(int slot, ref global::Tl.Playback playback, global::Tl.MotionHistory history,
            uint generation, in ArchetypeChunk chunk, EntityTypeHandle entities, int row, bool hasOwner = true)
        {
            history.Generation = generation;
            var owner = hasOwner && !history.Empty ? chunk.GetEntityDataPtrRO(entities)[row] : Entity.Null;
            SetHistory(slot, ref playback, in history, owner);
        }

        public void SetHistory(int slot, ref global::Tl.Playback playback, in global::Tl.MotionHistory history, Entity owner = default)
        {
            var index = Find(slot);
            var entry = index < 0 ? new PlaybackSideState { Slot = (byte)slot } : Buffer[index];
            entry.History = history;
            entry.Stamp(owner);
            Write(index, entry);
            if (history.Empty && entry.InstanceKey == 0) playback.Flags &= ~global::Tl.PlaybackFlags.HasSideState;
            else playback.Flags |= global::Tl.PlaybackFlags.HasSideState;
        }

        void Write(int index, PlaybackSideState entry)
        {
            if (entry.InstanceKey == 0 && entry.History.Empty)
            {
                if (index >= 0) Buffer.RemoveAtSwapBack(index);
            }
            else if (index >= 0) Buffer[index] = entry;
            else if (Buffer.IsCreated) Buffer.Add(entry);
        }

        public void Clear(int slot)
        {
            var index = Find(slot);
            if (index >= 0) Buffer.RemoveAtSwapBack(index);
        }
    }

    public static class TimelineSlots
    {
        public static unsafe void Hash(ref global::Tl.TlStateHash hash, EntityManager manager, Entity entity, global::Tl.Playback* slots, int count)
            => Hash(ref hash, manager, entity, slots, count, 0u, true);

        internal static uint PublishedGeneration(EntityManager manager)
        {
            using var builder = new EntityQueryBuilder(Allocator.Temp).WithAll<TimelineLibrary>();
            using var libraries = builder.Build(manager);
            return libraries.TryGetSingleton<TimelineLibrary>(out var library) ? library.Generation : 0u;
        }

        internal static unsafe void Hash(ref global::Tl.TlStateHash hash, EntityManager manager, Entity entity, global::Tl.Playback* slots, int count, uint generation)
            => Hash(ref hash, manager, entity, slots, count, generation, false);

        static unsafe void Hash(ref global::Tl.TlStateHash hash, EntityManager manager, Entity entity, global::Tl.Playback* slots, int count, uint generation, bool lookUpGeneration)
        {
            var side = manager.HasBuffer<PlaybackSideState>(entity) ? manager.GetBuffer<PlaybackSideState>(entity, true) : default;
            var state = new PlaybackSideRows { Buffer = side };
            hash.SlotWords(slots, count);
            var keys = 0;
            for (var slot = 0; slot < count; slot++)
                if (state.Read(slot).InstanceKey != 0) keys++;
            hash.Int(keys);
            for (var slot = 0; slot < count; slot++)
            {
                var key = state.Read(slot).InstanceKey;
                if (key == 0) continue;
                hash.Int(slot);
                hash.Word(key);
            }
            for (var slot = 0; slot < count; slot++)
            {
                var history = state.Read(slot).HistoryFor(entity);
                if (!history.Empty && lookUpGeneration)
                {
                    generation = PublishedGeneration(manager);
                    lookUpGeneration = false;
                }
                hash.History(history.Generation == generation ? history : default);
            }
        }

        public static bool TryGetTimeline(ref DynamicBuffer<TimelineSlot> slots, ushort key, out global::Tl.TimelineId timeline)
        {
            for (var i = 0; i < slots.Length; i++)
            {
                if (slots[i].Key == key)
                {
                    timeline = slots[i].Timeline;
                    return true;
                }
            }
            timeline = default;
            return false;
        }

        public static void Set(ref DynamicBuffer<TimelineSlot> slots, ushort key, global::Tl.TimelineId timeline)
        {
            for (var i = 0; i < slots.Length; i++)
            {
                if (slots[i].Key == key)
                {
                    slots[i] = new TimelineSlot { Key = key, Timeline = timeline };
                    return;
                }
            }
            slots.Add(new TimelineSlot { Key = key, Timeline = timeline });
        }

        public static unsafe bool StartFromSlot(ref PlaybackSlots playbacks, ref DynamicBuffer<TimelineSlot> slots, ushort key, ushort at, in global::Tl.LibraryView view)
        {
            if (!TryGetTimeline(ref slots, key, out var timeline) || timeline.IsNone)
                return false;
            return global::Tl.PlaybackRules.Start(ref playbacks, view.Timelines, view.TimelineCount, timeline.Value, at, out _);
        }
    }
}
