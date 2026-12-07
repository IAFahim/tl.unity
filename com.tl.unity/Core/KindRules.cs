using System.ComponentModel;

using static Tl.PlaybackFlags;
using static Tl.PlaybackMotion;
using static Tl.KindEntryFlags;
using static Tl.KindStore;
using static System.Runtime.CompilerServices.MethodImplOptions;

namespace Tl;

[StructLayout(LayoutKind.Sequential, Size = 12)]
public struct KindPulseHit
{
    public int Entity;
    public int Cell;
    internal byte Slot;
}

public unsafe struct KindPulseBuffer
{
    public KindPulseHit* Items;
    public int Count;
    internal int Capacity;

    [MethodImpl(Inline)]
    internal void Push(int entity, int cell, int slot = 0)
    {
        if (Count == Capacity) Grow(1);
        Items[Count++] = new KindPulseHit { Entity = entity, Cell = cell, Slot = (byte)slot };
    }

    [MethodImpl(Inline)]
    internal void Room(int count)
    {
        if (Capacity - Count < count) Grow(count);
    }

    [MethodImpl(NoInlining)]
    void Grow(int count)
    {
        var next = Math.Max(Capacity == 0 ? 64 : Capacity * 2, Count + count);
        Items = Resize(Items, Count, next);
        Capacity = next;
    }

    internal void Rewind(int entity)
    {
        while (Count > 0 && Items[Count - 1].Entity == entity) Count--;
    }

    public int LowerBound(int entity)
    {
        int lo = 0, hi = Count;
        while (lo < hi)
        {
            var mid = (int)(((uint)lo + (uint)hi) >> 1);
            if (Items[mid].Entity < entity) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    internal void Free()
    {
        NativeMemory.AlignedFree(Items);
        this = default;
    }
}

public unsafe struct KindTables
{
    public LibraryTimeline* Timelines;
    public int TimelineCount;
    public KindSectionView Sec;
    public int KindCount;
    public ulong* Closure;
    public uint* Pairs;
    public int* PairStart;
    public uint* SpanMeta;
    public int* PulseBase;
    public byte* PulseBits;
    public ulong* PulseMasks;
    internal KindPulseBuffer* PulseHits;
    internal KindTable** Tables;
    internal ulong* EntryPulse;
    internal ulong DisabledPulses;
    public ulong FastPulseMask;
    internal bool HasPulseLookup => PulseBase != null && PulseBits != null && PulseMasks != null;

    [MethodImpl(Inline)]
    internal int PulseCell(int timeline, int tick, int dir)
    {
        var start = PulseBase[timeline];
        return start < 0 || (PulseBits[start + tick] & (1 << dir)) == 0 ? -1 : ((start + tick) << 1) + dir;
    }

    [MethodImpl(Inline)]
    public bool Reaches(ushort timeline, ulong reach) => KindCount == 0 || (Closure[timeline - 1] & ~reach) == 0;
}

public unsafe interface IKindRows
{
    KindEntry* Append(int row, LibraryFeeder* feeder, KindProvenance provenance);
    void Purge(int row, byte slot);
    MotionHistory HistoryOf(int row, int slot);
    void SetHistory(int row, int slot, in MotionHistory history);
    KindCrossing* ReserveCrossings(int row, ushort length);
    void Sampled(int row, ushort samples);
    void ClearSlot(int row, int slot);
}

public unsafe interface IKindPulseSink
{
    bool Active { get; }
    bool Push(in KindTables t, int kind, int row, int cell, int slot, KindProvenance provenance);
    void Rewind(in KindTables t, int kind, int row);
}

internal unsafe struct NoPulseSink : IKindPulseSink
{
    public bool Active => false;
    public bool Push(in KindTables t, int kind, int row, int cell, int slot, KindProvenance provenance) => false;
    public void Rewind(in KindTables t, int kind, int row) { }
}

internal unsafe struct BufferPulseSink : IKindPulseSink
{
    public bool Active => true;
    public bool Push(in KindTables t, int kind, int row, int cell, int slot, KindProvenance provenance)
    {
        if ((t.DisabledPulses >> kind & 1) != 0 && !t.Tables[kind]->IsEnabled(row)) return false;
        t.PulseHits[kind].Push(row, cell, slot);
        return true;
    }
    public void Rewind(in KindTables t, int kind, int row) => t.PulseHits[kind].Rewind(row);
}

public static unsafe class KindRules
{
    [Unity.Burst.BurstDiscard]
    internal static void CountManagedRun(ref int count) => Interlocked.Increment(ref count);

    public static bool Rebind<TRows>(in KindTables t, ref TRows rows, int row, ref Playback s, int slot) where TRows : struct, IKindRows
    {
        if (s.Timeline == 0) return false;
        rows.Purge(row, (byte)slot);
        if ((s.Flags & HasSideState) != 0) rows.ClearSlot(row, slot);
        s.Flags &= ~HasSideState;
        return PlaybackRules.Rebind(ref s, t.Timelines, t.TimelineCount);
    }

    public static void Close<TRows>(in KindTables t, ref TRows rows, int row, ref Playback s, int slot, int stepDir = 1) where TRows : struct, IKindRows
    {
        if ((s.Flags & (StartPending | Ended)) == 0)
            Boundary(in t, ref rows, row, slot, ref s, Direction(s.Flags, stepDir), 0, true);
        if ((s.Flags & HasSideState) != 0) rows.ClearSlot(row, slot);
        s.Flags = (s.Flags & (Reverse | Paused | Ended | StartPending)) | Stopping;
    }

    static int Direction(PlaybackFlags flags, int step) => (flags & Reverse) == 0 ? step : -step;

    public const int MaxSampleSlots = PlaybackTable.MaxSlots * 16;

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static int Depth(KindCrossing* copies, int samples)
    {
        var depth = 1;
        for (var i = 0; i < samples; i++) depth = Math.Max(depth, copies[i].Substep + 1);
        return depth;
    }

    public static bool TickEntity<TRows>(in KindTables t, Playback* slots, int count, ref TRows rows, int row, int stepDir) where TRows : struct, IKindRows
    {
        NoPulseSink none = default;
        return TickEntity(in t, slots, count, ref rows, row, stepDir, ref none);
    }

    struct FastHit
    {
        internal ulong Kinds;
        internal ushort Timeline, Tick;
        internal byte Slot, Substep;
        internal sbyte Direction;
    }

    struct FastHits
    {
        internal FastHit* First, Next;
    }

    public static bool TickEntity<TRows, TPulse>(in KindTables t, Playback* slots, int count, ref TRows rows, int row, int stepDir, ref TPulse pulse) where TRows : struct, IKindRows where TPulse : struct, IKindPulseSink
    {
        var fastMask = pulse.Active && (t.EntryPulse == null || (t.EntryPulse[row >> 6] >> row & 1) == 0) ? t.FastPulseMask : 0ul;
        var records = stackalloc FastHit[fastMask == 0 ? 0 : count];
        var hits = new FastHits { First = records, Next = records };
        var live = false;
        for (var i = 0; i < count; i++)
        {
            var s = slots + i;
            var id = s->Timeline;
            if (id == 0) continue;
            var flags = s->Flags;
            if ((flags & ~(Reverse | HasSideState)) == 0 && s->Rate == 0)
            {
                var tl = t.Timelines + (id - 1);
                var dir = Direction(flags, stepDir);
                var tick = s->Tick + dir;
                if ((uint)tick >= tl->Duration)
                {
                    if ((flags & HasSideState) != 0 || tl->Loop == 0 || tl->Duration == 0) goto slow;
                    tick = tick < 0 ? (int)tl->Duration - 1 : 0;
                }
                s->Tick = (ushort)tick;
                QueueCrossing(in t, ref rows, row, i, s, dir, 0, fastMask, ref hits, ref pulse);
                live = true;
                continue;
            }
            else if (s->Rate != 0)
            {
                if (fastMask != 0) Promote(in t, ref rows, row, ref fastMask, in hits, ref pulse);
                return TickRatedFrom(in t, slots, count, ref rows, row, i, stepDir, live);
            }
        slow:
            live |= TickSlotCore(in t, i, ref rows, row, s, stepDir, ref fastMask, ref hits, ref pulse);
        }
        return live;
    }

    [MethodImpl(NoInlining)]
    static bool TickRatedFrom<TRows>(in KindTables t, Playback* slots, int count, ref TRows rows, int row, int from, int stepDir, bool live) where TRows : struct, IKindRows
    {
        var limits = stackalloc byte[PlaybackTable.MaxSlots];
        var used = stackalloc byte[PlaybackTable.MaxSlots];
        var starts = stackalloc ushort[PlaybackTable.MaxSlots];
        ushort capacity = 0;
        var depth = 1;
        for (var i = from; i < count; i++)
        {
            var s = slots + i;
            used[i] = 0;
            starts[i] = capacity;
            var rated = s->Timeline != 0 && s->Rate != 0 && PlaybackRules.Moves(s->Flags, stepDir > 0);
            var crossings = rated ? PlaybackRules.Cross(ref *s) : 0;
            capacity += (ushort)crossings;
            limits[i] = rated ? (byte)crossings : byte.MaxValue;
            depth = Math.Max(depth, crossings);
        }
        var copies = capacity == 0 ? null : rows.ReserveCrossings(row, capacity);
        for (byte j = 0; j < depth; j++)
            for (var i = from; i < count; i++)
            {
                var s = slots + i;
                if (s->Timeline == 0) continue;
                var limit = limits[i];
                if (limit == byte.MaxValue)
                {
                    if (j == 0) live |= TickSlot(in t, ref rows, row, i, s, stepDir);
                    continue;
                }
                if (limit == 0) { live = true; continue; }
                if (j >= limit) continue;
                var moving = TickSlot(in t, ref rows, row, i, s, stepDir, j);
                copies[starts[i] + used[i]++] = new KindCrossing { Timeline = s->Timeline, Tick = s->Tick, Flags = s->Flags, Slot = (byte)i, Substep = j };
                if (!moving || (s->Flags & (Ended | Paused)) != 0) limits[i] = (byte)(j + 1);
                live |= moving;
            }
        ushort samples = 0;
        for (var i = from; i < count; i++)
            for (var j = 0; j < used[i]; j++)
                copies[samples++] = copies[starts[i] + j];
        rows.Sampled(row, samples);
        return live || samples != 0;
    }

    public static bool TickSlot<TRows>(in KindTables t, ref TRows rows, int row, int i, Playback* s, int stepDir) where TRows : struct, IKindRows
        => TickSlot(in t, ref rows, row, i, s, stepDir, 0);

    static bool TickSlot<TRows>(in KindTables t, ref TRows rows, int row, int i, Playback* s, int stepDir, byte substep) where TRows : struct, IKindRows
    {
        ulong zero = 0;
        NoPulseSink none = default;
        FastHits hits = default;
        return TickSlotCore(in t, i, ref rows, row, s, stepDir, ref zero, ref hits, ref none, substep);
    }

    static bool TickSlotCore<TRows, TPulse>(in KindTables t, int i, ref TRows rows, int row, Playback* s, int stepDir, ref ulong fastMask, ref FastHits hits, ref TPulse pulse, byte substep = 0) where TRows : struct, IKindRows where TPulse : struct, IKindPulseSink
    {
        if ((s->Flags & Stopping) != 0)
        {
            if ((s->Flags & Began) != 0)
            {
                *s = default;
                return false;
            }
            s->Flags |= Began;
            return true;
        }
        if ((s->Flags & (Began | ReenterPending)) == (Began | ReenterPending)) s->Flags &= ~ReenterPending;
        s->Flags &= ~Began;
        if (PlaybackRules.IsParked(s->Flags) && !PlaybackRules.Unpark(ref *s, stepDir > 0)) return true;
        var dir = Direction(s->Flags, stepDir);
        if ((s->Flags & StartPending) != 0)
        {
            if (fastMask != 0) Promote(in t, ref rows, row, ref fastMask, in hits, ref pulse);
            Begin(in t, ref rows, row, i, s, dir, substep);
            return true;
        }
        if ((s->Flags & ReenterPending) != 0)
        {
            s->Flags |= Began;
            return true;
        }
        if ((s->Flags & Paused) != 0) return false;
        if ((s->Flags & Ended) != 0) return false;
        var motion = PlaybackRules.NeedsHistory(in *s, t.Timelines, t.TimelineCount)
            ? MoveWithHistory(in t, ref rows, row, i, s, stepDir)
            : PlaybackRules.Move(ref *s, t.Timelines, t.TimelineCount, stepDir > 0);
        switch (motion)
        {
            case Stepped:
            case Wrapped:
                QueueCrossing(in t, ref rows, row, i, s, dir, substep, fastMask, ref hits, ref pulse);
                return true;
            case Handed:
                if (fastMask != 0) Promote(in t, ref rows, row, ref fastMask, in hits, ref pulse);
                Begin(in t, ref rows, row, i, s, dir, substep);
                return true;
            case Returned:
            case Parked:
                return true;
            case Removed:
            case Unknown:
                if ((s->Flags & HasSideState) != 0) rows.ClearSlot(row, i);
                *s = default;
                return false;
            default:
                return false;
        }
    }

    [MethodImpl(NoInlining)]
    static PlaybackMotion MoveWithHistory<TRows>(in KindTables t, ref TRows rows, int row, int slot, Playback* s, int stepDir) where TRows : struct, IKindRows
    {
        var history = rows.HistoryOf(row, slot);
        var motion = PlaybackRules.Move(ref *s, t.Timelines, t.TimelineCount, stepDir > 0, &history);
        if (!history.Empty) s->Flags |= HasSideState;
        rows.SetHistory(row, slot, history);
        return motion;
    }

    [MethodImpl(Inline)]
    static void QueueCrossing<TRows, TPulse>(in KindTables t, ref TRows rows, int row, int slot, Playback* s, int dir, byte substep, ulong fastMask, ref FastHits hits, ref TPulse pulse) where TRows : struct, IKindRows where TPulse : struct, IKindPulseSink
    {
        var id = s->Timeline;
        var tick = s->Tick;
        var d = dir > 0 ? 0 : 1;
        if (t.HasPulseLookup)
        {
            var cell = t.PulseCell(id - 1, tick, d);
            if (cell < 0) return;
            var mask = t.PulseMasks[cell];
            var fast = pulse.Active ? mask & fastMask : 0ul;
            ulong pushed = 0;
            for (; fast != 0; fast &= fast - 1)
                if (pulse.Push(in t, Tz(fast), row, cell, slot, new KindProvenance(tick, (sbyte)dir, substep))) pushed |= fast & (0ul - fast);
            if (pushed != 0)
                *hits.Next++ = new FastHit { Kinds = pushed, Timeline = id, Tick = tick, Slot = (byte)slot, Direction = (sbyte)dir, Substep = substep };
            var slow = mask & ~fastMask;
            if (slow != 0) ApplyEventsFiltered(in t, ref rows, row, slot, id, tick, dir, substep, slow);
        }
        else if (t.KindCount != 0 && t.Sec.Timelines[id - 1].KindMask != 0 &&
            (t.Sec.EventBitsAt(t.Sec.Timelines + (id - 1), tick) & (1 << d)) != 0)
            ApplyEventsFiltered(in t, ref rows, row, slot, id, tick, dir, substep, ~0ul);
    }

    [MethodImpl(NoInlining)]
    static void Promote<TRows, TPulse>(in KindTables t, ref TRows rows, int row, ref ulong fastMask, in FastHits hits, ref TPulse pulse) where TRows : struct, IKindRows where TPulse : struct, IKindPulseSink
    {
        fastMask = 0;
        ulong kinds = 0;
        for (var hit = hits.First; hit != hits.Next; hit++) kinds |= hit->Kinds;
        for (; kinds != 0; kinds &= kinds - 1) pulse.Rewind(in t, Tz(kinds), row);
        for (var hit = hits.First; hit != hits.Next; hit++)
            ApplyEventsFiltered(in t, ref rows, row, hit->Slot, hit->Timeline, hit->Tick, hit->Direction, hit->Substep, hit->Kinds);
    }

    static void Begin<TRows>(in KindTables t, ref TRows rows, int row, int i, Playback* s, int dir, byte substep) where TRows : struct, IKindRows
    {
        s->Flags = (s->Flags & ~StartPending) | Began;
        Boundary(in t, ref rows, row, i, ref *s, dir, substep, false);
    }

    static void Boundary<TRows>(in KindTables t, ref TRows rows, int row, int i, ref Playback s, int dir, byte substep, bool closing) where TRows : struct, IKindRows
    {
        var id = s.Timeline;
        if (t.KindCount == 0 || t.Sec.Timelines[id - 1].KindMask == 0) return;
        var windows = t.Sec.Windows(t.Sec.Timelines + (id - 1));
        int tick = s.Tick;
        for (var k = t.PairStart[id - 1]; k < t.PairStart[id]; k++)
        {
            var w = (int)(t.Pairs[k] >> 16);
            var window = windows[w];
            var feeder = t.Sec.Feeders + (t.Pairs[k] & 0xffff);
            var flags = Pulse;
            if (closing)
            {
                if (feeder->Trigger != 2 || tick < window.Start || tick >= window.End - 1) continue;
                flags |= Interrupted;
            }
            else if (!(feeder->Trigger switch
            {
                0 => false,
                1 => tick >= window.Start && tick < window.End,
                2 => tick == window.End - 1,
                _ => tick == window.Start,
            })) continue;
            else if (feeder->Trigger == 1 && tick != window.Start) flags |= Synthetic;
            Append(ref rows, row, feeder, i, id, w, flags, tick, dir, substep);
        }
    }

    static void ApplyEventsFiltered<TRows>(in KindTables t, ref TRows rows, int row, int i, ushort id, int tick, int dir, byte substep, ulong kindMask) where TRows : struct, IKindRows
    {
        var tk = t.Sec.TimelineOf(id);
        if (tk == null || id > t.TimelineCount) return;
        var events = t.Sec.Events(tk);
        var d = dir > 0 ? 0 : 1;
        var to = t.Sec.EventEnd(tk, tick, d);
        for (var n = t.Sec.EventStart(tk, tick, d); n < to; n++)
        {
            var ev = events[n];
            var feeder = t.Sec.Feeders + ev.Feeder;
            if (ev.Op >= (byte)KindEventOp.PulseStart && (kindMask >> feeder->Kind & 1) != 0)
                Append(ref rows, row, feeder, i, id, ev.Window, Pulse, tick, dir, substep);
        }
    }

    [MethodImpl(Inline)]
    static void Append<TRows>(ref TRows rows, int row, LibraryFeeder* feeder, int slot, ushort timeline, int window, KindEntryFlags flags, int tick, int dir, byte substep) where TRows : struct, IKindRows
    {
        var entry = rows.Append(row, feeder, new KindProvenance((ushort)tick, (sbyte)dir, substep));
        if (entry == null) return;
        entry->Timeline = timeline;
        entry->Step = (ushort)window;
        entry->Slot = (byte)slot;
        entry->Flags |= flags;
    }
}

[EditorBrowsable(EditorBrowsableState.Never)]
[StructLayout(LayoutKind.Sequential, Size = 8)]
public struct KindCrossing
{
    public ushort Timeline, Tick;
    public PlaybackFlags Flags;
    public byte Slot, Substep;

    public Playback AsPlayback() => new() { Timeline = Timeline, Tick = Tick, Flags = Flags };
}

internal unsafe struct KindCrossingRow
{
    internal KindCrossing* Items;
    internal ushort Count, Capacity;

}
