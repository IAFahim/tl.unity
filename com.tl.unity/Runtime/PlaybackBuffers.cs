using Unity.Entities;

namespace Tl.Unity
{
    [InternalBufferCapacity(4)]
    public struct Playback : IBufferElementData
    {
        public ushort Timeline;
        public ushort Tick;
        public byte Channel;
        public global::Tl.PlaybackFlags Flags;
        public byte Rate;
        public byte Phase;
    }

    [InternalBufferCapacity(0)]
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Explicit, Size = 80)]
    public struct PlaybackSideState : IBufferElementData
    {
        [System.Runtime.InteropServices.FieldOffset(0)] public global::Tl.MotionHistory History;
        [System.Runtime.InteropServices.FieldOffset(20)] int _ownerIndex;
        [System.Runtime.InteropServices.FieldOffset(36)] int _ownerVersion;
        [System.Runtime.InteropServices.FieldOffset(72)] public uint InstanceKey;
        [System.Runtime.InteropServices.FieldOffset(76)] public byte Slot;

        internal readonly bool BelongsTo(Entity entity) => _ownerIndex == entity.Index && _ownerVersion == entity.Version;

        internal readonly global::Tl.MotionHistory HistoryFor(Entity entity)
            => BelongsTo(entity) ? History : default;

        internal void Stamp(Entity entity)
        {
            _ownerIndex = entity.Index;
            _ownerVersion = entity.Version;
        }
    }

    [InternalBufferCapacity(0)]
    public struct PlaybackCrossing : IBufferElementData
    {
        public global::Tl.KindCrossing Value;
    }

    [InternalBufferCapacity(0)]
    public struct DeferredKindPulse : IBufferElementData
    {
        public global::Tl.KindProvenance Provenance;
        public int Cell;
        public ushort Timeline;
        public byte Kind, Slot;
    }

    [InternalBufferCapacity(0)]
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Explicit)]
    public struct KindEntryProvenance : IBufferElementData
    {
        [System.Runtime.InteropServices.FieldOffset(0)] public global::Tl.KindProvenance Value;
        [System.Runtime.InteropServices.FieldOffset(0)] public ulong DeferredKinds;
        [System.Runtime.InteropServices.FieldOffset(8)] public int Kind;
        [System.Runtime.InteropServices.FieldOffset(12)] public int Index;
    }

    public unsafe struct KindEntrySides
    {
        internal const global::Tl.KindEntryFlags CapturedFrame = (global::Tl.KindEntryFlags)128;
        internal const int KindMask = 63;
        DynamicBuffer<KindEntryProvenance> _items;
        readonly int _kind;

        public KindEntrySides(DynamicBuffer<KindEntryProvenance> items, int kind)
        {
            _items = items;
            _kind = kind;
        }

        int Find(int index)
        {
            if (_items.IsCreated)
                for (var i = 0; i < _items.Length; i++)
                    if (_items[i].Kind == _kind && _items[i].Index == index) return i;
            return -1;
        }

        public int DeferredCount => _items.IsCreated && _items.Length != 0 && (_items[0].DeferredKinds & (1ul << _kind)) != 0
            ? Read(-1).Batch : 0;

        public global::Tl.KindProvenance Read(int index)
        {
            var at = Find(index);
            return at < 0 ? default : _items[at].Value;
        }

        public global::Tl.KindProvenance Read(int index, global::Tl.KindEntry* entry, int firingAt)
        {
            if ((entry->Flags & global::Tl.KindEntryFlags.HasProvenance) != 0) return Read(index);
            if (entry->Timeline == 0) return default;
            var data = (byte*)entry + firingAt;
            return new global::Tl.KindProvenance(*(ushort*)data, (sbyte)data[2], data[3]);
        }

        public static void SetFiring(global::Tl.KindEntry* entry, int firingAt, global::Tl.KindProvenance provenance)
        {
            var data = (byte*)entry + firingAt;
            *(ushort*)data = provenance.Tick;
            data[2] = (byte)provenance.Direction;
            data[3] = provenance.Substep;
        }

        public void Set(int index, global::Tl.KindEntry* entry, int firingAt, global::Tl.KindProvenance provenance)
        {
            var flags = entry->Flags;
            if (provenance.Batch == 0)
            {
                Drop(index, flags & ~CapturedFrame);
                entry->Flags &= ~(global::Tl.KindEntryFlags.Deferred | global::Tl.KindEntryFlags.HasProvenance);
                if (entry->Timeline != 0) SetFiring(entry, firingAt, provenance);
                return;
            }
            if ((flags & global::Tl.KindEntryFlags.Deferred) == 0)
            {
                entry->Flags |= global::Tl.KindEntryFlags.Deferred;
                ChangeCount(1);
            }
            entry->Flags |= global::Tl.KindEntryFlags.HasProvenance;
            Write(index, provenance);
        }

        void Write(int index, global::Tl.KindProvenance value)
        {
            var at = Find(index);
            Write(at, new KindEntryProvenance { Kind = _kind, Index = index, Value = value });
        }

        void Write(int at, KindEntryProvenance item)
        {
            if (at < 0)
            {
                if (_items.Length == 0) _items.Add(new KindEntryProvenance { Kind = -1 });
                _items.Add(item);
            }
            else _items[at] = item;
        }

        void ChangeCount(int delta)
        {
            var count = DeferredCount + delta;
            if (count == 0) _items.RemoveAtSwapBack(Find(-1));
            else Write(-1, new global::Tl.KindProvenance { Batch = count });
            var header = _items[0];
            var bit = 1ul << _kind;
            header.DeferredKinds = count == 0 ? header.DeferredKinds & ~bit : header.DeferredKinds | bit;
            _items[0] = header;
        }

        public void Insert(int index, int length)
        {
            if (!_items.IsCreated) return;
            for (var i = 1; i < _items.Length; i++)
            {
                var item = _items[i];
                if ((item.Kind & KindMask) != _kind || item.Index < index) continue;
                item.Index += length;
                _items[i] = item;
            }
        }

        public void Move(int from, int to, global::Tl.KindEntryFlags flags)
        {
            if ((flags & CapturedFrame) != 0)
                for (var i = 1; i < _items.Length; i++)
                {
                    var item = _items[i];
                    if ((item.Kind & KindMask) != _kind || item.Index != from) continue;
                    item.Index = to;
                    _items[i] = item;
                }
            else if ((flags & global::Tl.KindEntryFlags.HasProvenance) != 0)
            {
                var at = Find(from);
                var item = _items[at];
                item.Index = to;
                _items[at] = item;
            }
        }

        public void Drop(int index, global::Tl.KindEntryFlags flags)
        {
            if ((flags & (CapturedFrame | global::Tl.KindEntryFlags.HasProvenance)) == 0) return;
            if ((flags & CapturedFrame) != 0)
                for (var i = _items.Length - 1; i > 0; i--)
                    if (_items[i].Kind > KindMask && (_items[i].Kind & KindMask) == _kind && _items[i].Index == index)
                        _items.RemoveAtSwapBack(i);
            if ((flags & global::Tl.KindEntryFlags.HasProvenance) != 0)
            {
                _items.RemoveAtSwapBack(Find(index));
                if ((flags & global::Tl.KindEntryFlags.Deferred) != 0) ChangeCount(-1);
            }
            if (_items.Length == 1) _items.Clear();
        }

        public void Clear()
        {
            if (!_items.IsCreated) return;
            for (var i = _items.Length - 1; i > 0; i--)
                if ((_items[i].Kind & KindMask) == _kind) _items.RemoveAtSwapBack(i);
            if (_items.Length == 1) _items.Clear();
            else if (_items.Length != 0)
            {
                var header = _items[0];
                header.DeferredKinds &= ~(1ul << _kind);
                _items[0] = header;
            }
        }

        internal void Defer(byte* data, int length, int stride, int firingAt)
        {
            var first = 1;
            if (DeferredCount != 0)
                for (var i = 0; i < _items.Length; i++)
                {
                    var item = _items[i];
                    if (item.Kind == _kind && item.Index >= 0) first = System.Math.Max(first, item.Value.Batch + 1);
                }
            for (var i = 0; i < length; i++)
            {
                var entry = (global::Tl.KindEntry*)(data + (long)i * stride);
                var flags = entry->Flags;
                const global::Tl.KindEntryFlags pulse = global::Tl.KindEntryFlags.Pulse;
                if ((flags & (pulse | global::Tl.KindEntryFlags.Deferred)) != pulse) continue;
                var provenance = Read(i, entry, firingAt);
                provenance.Batch = first + provenance.Substep;
                Set(i, entry, firingAt, provenance);
            }
        }
    }

    [InternalBufferCapacity(4)]
    public struct TimelineSlot : IBufferElementData
    {
        public ushort Key;
        public global::Tl.TimelineId Timeline;
    }

    [InternalBufferCapacity(0)]
    public struct TimelineRequest : IBufferElementData
    {
        public int Slot;
        public ushort Timeline;
        public ushort At;
        public global::Tl.RequestOp Op;
        public Hash128 Asset;
        public uint InstanceKey;

        public static TimelineRequest Start(int slot, ushort timeline, ushort at = 0, uint instanceKey = 0)
        {
            return new TimelineRequest { Slot = slot, Timeline = timeline, At = at, Op = global::Tl.RequestOp.Start, InstanceKey = instanceKey };
        }

        public static TimelineRequest Stop(int slot, ushort timeline)
        {
            return new TimelineRequest { Slot = slot, Timeline = timeline, Op = global::Tl.RequestOp.Stop };
        }

        public static TimelineRequest StopInstance(int slot, uint instanceKey)
        {
            return new TimelineRequest { Slot = slot, Op = global::Tl.RequestOp.StopInstance, InstanceKey = instanceKey };
        }

        public static TimelineRequest StopChannel(int slot, byte channel)
        {
            return new TimelineRequest { Slot = slot, Timeline = channel, Op = global::Tl.RequestOp.StopChannel };
        }

        public static TimelineRequest StopAll(int slot)
        {
            return new TimelineRequest { Slot = slot, Op = global::Tl.RequestOp.StopAll };
        }

        public static TimelineRequest Reset(int slot)
        {
            return new TimelineRequest { Slot = slot, Op = global::Tl.RequestOp.Reset };
        }

        public static TimelineRequest Pause(int slot, ushort timeline)
        {
            return new TimelineRequest { Slot = slot, Timeline = timeline, Op = global::Tl.RequestOp.Pause };
        }

        public static TimelineRequest Resume(int slot, ushort timeline)
        {
            return new TimelineRequest { Slot = slot, Timeline = timeline, Op = global::Tl.RequestOp.Resume };
        }

        public static TimelineRequest Seek(int slot, ushort timeline, ushort tick)
        {
            return new TimelineRequest { Slot = slot, Timeline = timeline, At = tick, Op = global::Tl.RequestOp.Seek };
        }

        public static TimelineRequest Reverse(int slot, ushort timeline, bool reverse)
        {
            return new TimelineRequest { Slot = slot, Timeline = timeline, At = reverse ? (ushort)1 : (ushort)0, Op = global::Tl.RequestOp.Reverse };
        }

        public static TimelineRequest PauseChannel(int slot, byte channel)
        {
            return new TimelineRequest { Slot = slot, Timeline = channel, Op = global::Tl.RequestOp.PauseChannel };
        }

        public static TimelineRequest ResumeChannel(int slot, byte channel)
        {
            return new TimelineRequest { Slot = slot, Timeline = channel, Op = global::Tl.RequestOp.ResumeChannel };
        }

        public static TimelineRequest SeekChannel(int slot, byte channel, ushort tick)
        {
            return new TimelineRequest { Slot = slot, Timeline = channel, At = tick, Op = global::Tl.RequestOp.SeekChannel };
        }

        public static TimelineRequest ReverseChannel(int slot, byte channel, bool reverse)
        {
            return new TimelineRequest { Slot = slot, Timeline = channel, At = reverse ? (ushort)1 : (ushort)0, Op = global::Tl.RequestOp.ReverseChannel };
        }

        public static TimelineRequest SetSpeed(int slot, ushort timeline, ushort sixteenths)
        {
            return new TimelineRequest { Slot = slot, Timeline = timeline, At = sixteenths, Op = global::Tl.RequestOp.Speed };
        }

        public static TimelineRequest SetChannelSpeed(int slot, byte channel, ushort sixteenths)
        {
            return new TimelineRequest { Slot = slot, Timeline = channel, At = sixteenths, Op = global::Tl.RequestOp.SpeedChannel };
        }
    }

    [InternalBufferCapacity(8)]
    public struct ClosedPlayback : IBufferElementData
    {
        public int Entity;
        public int Slot;
        public Playback Value;
    }
}
