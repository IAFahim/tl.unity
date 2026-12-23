using System.ComponentModel;
using static Tl.KindStore;
using static Tl.PlaybackFlags;

namespace Tl;

[Flags]
internal enum PackEdge : byte { Begins = 1, Reenters = 2, Outside = 4, Idles = 8, Fires = 16, Ties = 32, Extra = 64 }

public sealed unsafe partial class KindStore
{
    const int Near = 4, Histories = 16, Never = 1 << 20;
    KindTables _still;
    ulong _packBound;
    ulong* _tells;
    bool _shared;

    struct Slotted
    {
        internal MotionHistory History;
        internal int Slot;
        internal bool Clears;
    }

    struct Quiet : IKindRows
    {
        internal KindStore Store;
        internal Slotted* Items;
        internal int Count, Room, Samples;
        internal KindCrossing* Copies;
        internal byte* At;

        public KindEntry* Append(int row, LibraryFeeder* feeder, KindProvenance provenance) => null;
        public void Purge(int row, byte slot) { }

        public MotionHistory HistoryOf(int row, int slot)
        {
            var held = Store.Hold();
            try { return Store._kindRows.HistoryOf(row, At[slot]); }
            finally { Store.Release(held); }
        }

        void Push(int slot, in MotionHistory history, bool clears)
        {
            if (Count < Room) Items[Count] = new() { Slot = At[slot], History = history, Clears = clears };
            Count++;
        }

        public void SetHistory(int row, int slot, in MotionHistory history) => Push(slot, in history, false);
        public void ClearSlot(int row, int slot) => Push(slot, default, true);

        public KindCrossing* ReserveCrossings(int row, ushort length)
        {
            var held = Store.Hold();
            try { return Copies = Store.ReserveCrossings(row, length); }
            finally { Store.Release(held); }
        }

        public void Sampled(int row, ushort samples)
        {
            Samples = samples;
            for (var i = 0; i < samples; i++) Copies[i].Slot = At[Copies[i].Slot];
            var held = Store.Hold();
            try { Store._kindRows.Sampled(row, samples); }
            finally { Store.Release(held); }
        }

        internal readonly void Commit(int row)
        {
            if (Count == 0) return;
            var held = Store.Hold();
            try
            {
                for (var i = 0; i < Count; i++)
                {
                    if (Items[i].Clears) Store._players.ClearSlot(row, Items[i].Slot);
                    else Store._players.SetHistory(row, Items[i].Slot, Items[i].History);
                    var slot = Store._players.SlotsOf(row) + Items[i].Slot;
                    if (slot->Timeline == 0) *slot = default;
                }
            }
            finally { Store.Release(held); }
        }
    }

    bool Hold()
    {
        if (_shared) Monitor.Enter(_joinGate);
        return _shared;
    }

    void Release(bool held)
    {
        if (held) Monitor.Exit(_joinGate);
    }

    KindCrossing* Copies(int entity, out int samples)
    {
        samples = 0;
        if (!_sampled) return null;
        var held = Hold();
        try
        {
            samples = SamplesOf(entity);
            return samples == 0 ? null : CrossingsOf(entity);
        }
        finally { Release(held); }
    }

    internal void Touch(int entity)
    {
        if (_packed == null) return;
        if ((_packed[entity >> 6] >> entity & 1) != 0) Undense(entity);
        _tries[entity >> 6] |= 1ul << entity;
    }

    void Compare()
    {
        for (var w = 0; _packed != null && w < _players.PlayingWords; w++)
            for (var bits = _packed[w] & ~_sides[w].Fixed; bits != 0; bits &= bits - 1)
            {
                var e = (w << 6) + Tz(bits);
                var slots = _players.SlotsOf(e);
                for (int i = 0, n = _players.CountOf(e); i < n; i++)
                    if (CellOf(e, i) != Held(slots + i)) { Touch(e); break; }
            }
    }

    int Held(Playback* s)
    {
        if (!Shows(s)) return KindPack.Empty;
        var t = s->Timeline - 1;
        var reverse = (s->Flags & Reverse) != 0;
        return t < _pack->Timelines && s->Tick < _pack->Duration[t] && _pack->First[reverse ? t + _pack->Timelines : t] != 0 ? _pack->CellOf(t, reverse, s->Tick, 0) : -1;
    }

    static bool Shows(Playback* s) => s->Timeline != 0 && s->Rate == 0 && KindScore.Listed(s->Flags) && (s->Flags & Paused) == 0;

    ulong Bound => _players.Params.Bound == 0 ? 0 : _boundKinds;

    bool Bounds(int entity)
    {
        var h = _players.Params.Header;
        return _packBound != 0 && h != null && (uint)entity < (uint)h->Count && h->Layouts[entity] != 0;
    }

    bool Speaks(int entity)
    {
        for (var kinds = _mask[entity] & _pack->Ties; kinds != 0; kinds &= kinds - 1)
        {
            var row = RowOf(entity, Tz(kinds));
            if (row >= 0 && _tables[Tz(kinds)]->IsActive(row)) return true;
        }
        return false;
    }

    [MethodImpl(Inline)]
    int Wait(Playback* s, int step)
    {
        var f = s->Flags;
        if (s->Timeline == 0) return Never;
        if ((f & (Stopping | Began | ReenterPending)) != 0) return 1;
        if (PlaybackRules.IsParked(f)) return PlaybackRules.Resumes(f, step > 0) ? 1 : Never;
        if ((f & StartPending) != 0) return 1;
        if ((f & (Paused | Ended)) != 0) return Never;
        if (s->Rate != 0) return 1;
        var t = s->Timeline - 1;
        var reverse = (f & Reverse) != 0;
        int due = _pack->CalmOf(t, reverse, s->Tick, step < 0);
        if (due == ushort.MaxValue) due = Never;
        return (f & HasSideState) == 0 ? due : Math.Min(due, reverse != step < 0 ? s->Tick + 1 : _pack->Duration[t] - s->Tick);
    }

    [MethodImpl(Inline)]
    void SetDue(PackChunk* c, int entity, int due, int step)
    {
        var bit = 1ul << entity;
        if (due > ushort.MaxValue) { c->Finite &= ~bit; return; }
        c->Finite |= bit;
        c->Due[entity & 63] = (ushort)(_players.DenseClock + step * due);
    }

    bool Redue(int entity, int step)
    {
        var slots = _players.SlotsOf(entity);
        var due = (_sides[entity >> 6].Fixed >> entity & 1) != 0 ? 1 : Never;
        Settle(entity);
        for (int i = 0, n = _players.CountOf(entity); i < n; i++) due = Math.Min(due, Wait(slots + i, step));
        SetDue(_chunks + (entity >> 6), entity, due, step);
        return due == 1;
    }

    [MethodImpl(Inline)]
    int Seat(ushort timeline, ushort tick, PlaybackFlags f, bool rated, bool back, ref PackEdge seen)
    {
        var p = _pack;
        var t = timeline - 1;
        if (p->Duration[t] == 0) return -1;
        var reverse = (f & Reverse) != 0;
        var shown = (f & Paused) == 0;
        var edge = p->EdgeOf(t, reverse, tick, back);
        if ((edge & PackEdge.Idles) != 0 && (rated || !shown)) return -1;
        if ((f & ReenterPending) != 0)
        {
            if (shown && (edge & PackEdge.Reenters) != 0) return -1;
        }
        else if ((f & Began) != 0 && (edge & (shown ? PackEdge.Begins : PackEdge.Fires)) != 0) return -1;
        else if (shown) seen |= (f & Began) != 0 ? edge : edge & ~PackEdge.Extra;
        if (!shown) return KindPack.Empty;
        if (p->First[reverse ? t + p->Timelines : t] == 0)
        {
            _mixes = true;
            return -1;
        }
        return Take(p, t, reverse, tick);
    }

    [MethodImpl(Inline)]
    int Take(KindPack* p, int t, bool reverse, int tick)
    {
        if (Volatile.Read(ref p->Used[t]) == 0) lock (_joinGate) p->Set(t);
        int cell = p->CellOf(t, reverse, tick, 0), v = reverse ? t + p->Timelines : t;
        if (!p->Marks(v, cell)) lock (_joinGate) p->Mark(v, cell);
        return cell;
    }

    [MethodImpl(Optimized)]
    bool Seats(int count, Playback* hot, byte* at, int n, Playback* slots, int* cells, bool back, KindCrossing* copies, int samples, ref PackEdge seen)
    {
        var tie = n;
        for (var i = 0; samples != 0 && _pack->Ties != 0 && i < n; i++)
        {
            var s = slots + i;
            if (cells[i] != KindPack.Empty && (_pack->EdgeOf(s->Timeline - 1, s->Flags != 0, s->Tick, back) & PackEdge.Ties) != 0) tie = Math.Min(tie, i);
        }
        for (var h = 0; h < count; h++)
        {
            var s = hot + h;
            int i = at[h];
            if (s->Timeline == 0 || !KindScore.Listed(s->Flags)) continue;
            PackEdge edge = 0;
            if (s->Rate == 0) cells[i] = Seat(s->Timeline, s->Tick, s->Flags, false, back, ref edge);
            else if ((s->Flags & (Began | Paused)) == (Began | Paused) || _pack->Duration[s->Timeline - 1] == 0 || (_pack->EdgeOf(s->Timeline - 1, (s->Flags & Reverse) != 0, s->Tick, back) & PackEdge.Idles) != 0) return false;
            if (cells[i] < 0) return false;
            if ((edge & PackEdge.Ties) != 0) tie = Math.Min(tie, i);
            seen |= edge;
        }
        if (samples == 0) return true;
        var room = stackalloc int[n];
        int first = 0, last = 0;
        for (var i = 0; i < samples; i++)
        {
            ref var copy = ref copies[i];
            if (copy.Timeline == 0 || !KindScore.Listed(copy.Flags)) continue;
            PackEdge edge = 0;
            var cell = Seat(copy.Timeline, copy.Tick, copy.Flags, true, back, ref edge);
            if (cell < 0 || copy.Substep == 0 && (edge & PackEdge.Ties) != 0 && copy.Slot > tie) return false;
            if (copy.Substep == 0) room[first++] = cell;
            seen |= edge;
        }
        for (var i = 0; i < n; i++)
            if (cells[i] != KindPack.Empty) room[first++] = cells[i];
        for (; last < n; last++) cells[last] = last < first ? room[last] : KindPack.Empty;
        return true;
    }

    [MethodImpl(Optimized)]
    bool Adopt(int entity, int step)
    {
        var w = entity >> 6;
        var bit = 1ul << entity;
        var packed = (_packed[w] & bit) != 0;
        if (!packed && _hasClosed && (_closedEntity[w] & bit) != 0 && Speaks(entity)) return false;
        var slots = _players.SlotsOf(entity);
        var n = _players.CountOf(entity);
        var saved = stackalloc Playback[n];
        var hot = stackalloc Playback[n];
        var at = stackalloc byte[n];
        var cells = stackalloc int[n];
        int count = 0, due = Never;
        var lazy = packed && !_players.Settled && (_sides[w].Fixed & bit) == 0;
        bool rated = false, edge = false, live = false, back = step < 0, fits = true;
        for (var i = 0; i < n; i++)
        {
            var s = slots + i;
            var cell = KindPack.Empty;
            cells[i] = cell;
            saved[i] = *s;
            if (s->Timeline == 0) continue;
            var t = s->Timeline - 1;
            if (lazy && Shows(s)) saved[i].Tick = s->Tick = (ushort)_pack->TickOf(t, (s->Flags & Reverse) != 0, cell = CellOf(entity, i), _packLead);
            if ((s->Flags & ~Reverse) == 0 && s->Rate == 0 && _pack->Duration[t] != 0)
            {
                var reverse = s->Flags != 0;
                int calm = _pack->CalmOf(t, reverse, s->Tick, back);
                if (calm > 1 && _pack->First[reverse ? t + _pack->Timelines : t] != 0)
                {
                    int tick = s->Tick + (reverse != back ? -1 : 1), duration = _pack->Duration[t];
                    s->Tick = (ushort)(tick < 0 ? duration - 1 : tick == duration ? 0 : tick);
                    cells[i] = cell != KindPack.Empty ? cell : Take(_pack, t, reverse, s->Tick);
                    if (calm != ushort.MaxValue) due = Math.Min(due, calm - 1);
                    live = true;
                    continue;
                }
            }
            hot[count] = *s;
            at[count++] = (byte)i;
            rated |= s->Rate != 0;
            var side = (s->Flags & HasSideState) != 0;
            if (!side && _tls[t].Next == 0) continue;
            fits &= !side || s->Tick != 0 || (s->Flags & Reverse) != 0 == back;
            edge |= s->Tick + 1 >= _tls[t].Duration || s->Tick == 0;
        }
        var kept = edge && !rated ? Histories : 0;
        var items = stackalloc Slotted[kept];
        var rows = new Quiet { Store = this, Items = items, Room = kept, At = at };
        var none = default(NoPulseSink);
        PackEdge seen = 0;
        if (fits) live |= KindRules.TickEntity(in _still, hot, count, ref rows, entity, step, ref none);
        if (!fits || rows.Count > kept || !Seats(count, hot, at, n, slots, cells, back, rows.Copies, rows.Samples, ref seen))
        {
            Copy(saved, slots, n);
            return false;
        }
        for (var h = 0; h < count; h++) slots[at[h]] = hot[h];
        rows.Commit(entity);
        if (!live)
        {
            _players.PlayingBits[w] &= ~bit;
            if (packed) Leave(entity);
            return true;
        }
        var c = _chunks + w;
        Widen(c, n, _packed[w] == 0);
        var lane = entity & 63;
        for (var i = 0; i < c->Columns; i++)
        {
            var cell = i < n ? cells[i] : KindPack.Empty;
            if (_pack->Wide) ((int*)c->Cells)[i * 64 + lane] = cell;
            else ((ushort*)c->Cells)[i * 64 + lane] = (ushort)cell;
        }
        if (rows.Samples != 0) due = 1;
        for (var h = 0; h < count; h++) due = Math.Min(due, Wait(slots + at[h], step));
        SetDue(c, entity, due + 1, step);
        if (!packed) c->Load += (ushort)n;
        if (due < Near) c->Near |= bit;
        else (c->Near, c->Dirty) = (c->Near & ~bit, c->Dirty | bit);
        var d = _sides + w;
        if (rows.Samples != 0)
        {
            d->Fixed |= bit;
            if (KindRules.Depth(rows.Copies, rows.Samples) > 1) (d->Deep, _deep) = (d->Deep | bit, true);
        }
        else d->Fixed &= ~bit;
        if ((seen & (PackEdge.Outside | PackEdge.Extra)) != 0) _tells[w] |= bit;
        _packed[w] |= bit;
        return true;
    }

    [MethodImpl(Inline)]
    void Leave(int entity)
    {
        var c = _chunks + (entity >> 6);
        var bit = 1ul << entity;
        _packed[entity >> 6] &= ~bit;
        c->Finite &= ~bit;
        c->Near &= ~bit;
        _sides[entity >> 6].Deep &= ~bit;
        _sides[entity >> 6].Fixed &= ~bit;
        c->Load -= (ushort)_players.CountOf(entity);
    }

    int Crossed(int entity, KindCrossing* into, out bool cold)
    {
        var slots = _players.SlotsOf(entity);
        int n = _players.CountOf(entity), from = n, count = 0, depth = 1;
        var copies = Copies(entity, out var samples);
        cold = samples != 0 || Bounds(entity);
        for (var i = 0; i < n; i++)
        {
            if (slots[i].Timeline == 0) continue;
            if (slots[i].Rate != 0) (cold, from) = (true, Math.Min(from, i));
            cold |= (slots[i].Flags & (Began | ReenterPending)) == Began;
        }
        if (samples != 0) (from, depth) = (Math.Min(from, copies[0].Slot), KindRules.Depth(copies, samples));
        for (var i = 0; i < from; i++) Push(slots, i);
        for (var j = 0; j < depth; j++)
            for (int i = from, at = 0; i < n; i++)
            {
                if (j == 0) Push(slots, i);
                for (; at < samples && copies[at].Slot <= i; at++)
                    if (copies[at].Timeline != 0 && copies[at].Substep == j && KindScore.Listed(copies[at].Flags) && (copies[at].Flags & ReenterPending) == 0) into[count++] = copies[at];
            }
        return count;

        void Push(Playback* slots, int i)
        {
            var s = slots + i;
            if (Shows(s) && (s->Flags & ReenterPending) == 0)
                into[count++] = new() { Timeline = s->Timeline, Tick = s->Tick, Flags = s->Flags, Slot = (byte)i };
        }
    }

    void Tell(int entity, int step)
    {
        var fired = stackalloc KindCrossing[_players.CountOf(entity) + SamplesOf(entity)];
        var count = Crossed(entity, fired, out var cold);
        for (var i = 0; i < count; i++)
        {
            ref var at = ref fired[i];
            var d = (at.Flags & Reverse) != 0 != step < 0 ? 1 : 0;
            if ((at.Flags & Began) != 0)
            {
                var begun = at.AsPlayback();
                KindRules.Boundary(in _t, ref _kindRows, entity, at.Slot, ref begun, 1 - 2 * d, at.Substep, false, ~_pack->Pulses);
                continue;
            }
            var cell = _t.PulseCell(at.Timeline - 1, at.Tick, d);
            if (cell < 0) continue;
            var kinds = _pulseMasks[cell] & ~_pack->Pulses;
            var fast = cold ? 0 : kinds & _t.FastPulseMask;
            for (var m = fast; m != 0; m &= m - 1)
                if (_tables[Tz(m)]->IsEnabled(entity)) _pulseHits[Tz(m)].Push(entity, cell, at.Slot);
            if ((kinds & ~fast) != 0) KindRules.ApplyEventsFiltered(in _t, ref _kindRows, entity, at.Slot, at.Timeline, at.Tick, 1 - 2 * d, at.Substep, kinds & ~fast);
        }
    }

    void Deepen(PackChunk* c, int word)
    {
        var d = _sides + word;
        d->Depth = 0;
        var rows = stackalloc KindCrossingRow[64];
        var held = Hold();
        for (var bits = d->Deep; bits != 0; bits &= bits - 1) rows[Tz(bits)] = _crossings.Get((uint)((word << 6) + Tz(bits)) + 1);
        Release(held);
        for (var bits = d->Deep; bits != 0; bits &= bits - 1) d->Depth = Math.Max(d->Depth, KindRules.Depth(rows[Tz(bits)].Items, rows[Tz(bits)].Count) - 1);
        if (d->Depth == 0) return;
        var wide = _pack->Wide;
        int size = wide ? 256 : 128, need = d->Depth * c->Columns * size;
        if (need > d->Room)
        {
            NativeMemory.AlignedFree(d->Below);
            Interlocked.Add(ref _packBytes, need - d->Room);
            d->Below = (byte*)NativeMemory.AlignedAlloc((nuint)need, 64);
            d->Room = need;
        }
        if (wide) new Span<int>(d->Below, need / 4).Fill(KindPack.Empty);
        else new Span<ushort>(d->Below, need / 2).Fill(KindPack.Empty);
        for (var bits = d->Deep; bits != 0; bits &= bits - 1)
        {
            var e = Tz(bits);
            for (var i = 0; i < rows[e].Count; i++)
            {
                ref var copy = ref rows[e].Items[i];
                if (copy.Timeline == 0 || copy.Substep == 0 || !KindScore.Listed(copy.Flags) || (copy.Flags & Paused) != 0) continue;
                var cell = _pack->CellOf(copy.Timeline - 1, (copy.Flags & Reverse) != 0, copy.Tick, 0);
                var at = ((copy.Substep - 1) * c->Columns + copy.Slot) * 64 + e;
                if (wide) ((int*)d->Below)[at] = cell;
                else ((ushort*)d->Below)[at] = (ushort)cell;
            }
        }
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public bool Deepens => _deep;

    [EditorBrowsable(EditorBrowsableState.Never)]
    public ulong DeepRows(int word) => _sides[word].Deep & _packed[word];

    [EditorBrowsable(EditorBrowsableState.Never)]
    public byte* PackDeep(int word, int level, byte* scratch)
    {
        var c = _chunks + word;
        var d = _sides + word;
        var rows = d->Deep & _packed[word];
        if (rows == 0 || level > d->Depth) return null;
        var p = _pack;
        scratch += p->Record;
        var mark = (long*)(scratch + p->Record);
        var here = (long)word << 5 | (uint)level;
        if (*mark == here) return scratch;
        *mark = here;
        var cells = d->Below + (nint)(level - 1) * c->Columns * (p->Wide ? 256 : 128);
        if (Pop(rows) > 15)
        {
            if (p->Wide) Gather((int*)cells, c->Columns, scratch);
            else Gather((ushort*)cells, c->Columns, scratch);
            return scratch;
        }
        NativeMemory.Clear(scratch, (nuint)p->Words * 512);
        new Span<float>(scratch + p->Words * 512, 64 * p->Floats).Fill(-0f);
        Now(cells, c->Columns, scratch, rows);
        return scratch;
    }

    void Now(byte* cells, int columns, byte* into, ulong rows)
    {
        var p = _pack;
        for (; rows != 0; rows &= rows - 1)
        {
            var e = Tz(rows);
            for (var w = 0; w < p->Words; w++)
                if (p->Wide) PackKernels.One((int*)cells + e, columns, in p->Word[w], p->Frame + (nint)w * p->Cells, (ushort*)into + w * 256 + e);
                else PackKernels.One((ushort*)cells + e, columns, in p->Word[w], p->Frame + (nint)w * p->Cells, (ushort*)into + w * 256 + e);
            for (var f = 0; f < p->Floats; f++)
            {
                var sum = -0f;
                for (var i = 0; i < columns; i++) sum += p->Rise[(nint)f * p->Cells + (p->Wide ? ((int*)cells)[i * 64 + e] : ((ushort*)cells)[i * 64 + e])];
                ((float*)(into + p->Words * 512))[f * 64 + e] = sum;
            }
        }
    }
}

internal unsafe partial struct KindPackBuild
{
    [MethodImpl(Optimized)]
    void Edges(KindPack* p)
    {
        p->Edges = Zeroed<byte>(2 * _half);
        ulong cues = 0, idles = 0;
        for (var m = _kinds; m != 0; m &= m - 1)
        {
            if ((lanes[Tz(m)].Lists & KindLists.Cues) != 0) cues |= m & (0ul - m);
            if (lanes[Tz(m)].Idles) idles |= m & (0ul - m);
        }
        var sec = tables.Sec;
        var ties = 0ul;
        for (var m = _pulseKinds; m != 0; m &= m - 1)
        {
            ref var l = ref lanes[Tz(m)];
            var plain = l.Pulses && (_listed & m & (0ul - m)) == 0 && l.Combine != 5;
            for (var i = 0; plain && i < l.Count; i++) plain = l.List.Type[i] is not (KindLanes.Float or KindLanes.Double);
            if (!plain) ties |= m & (0ul - m);
        }
        p->Ties = ties;
        var fires = new PackBag<uint>();
        for (var t = 0; t < tables.TimelineCount; t++)
        {
            if (!_fits[t] || tables.KindCount == 0 || sec.Timelines[t].KindMask == 0) continue;
            var tk = sec.Timelines + t;
            var windows = sec.Windows(tk);
            var events = sec.Events(tk);
            fires.Count = 0;
            for (var k = tables.PairStart[t]; k < tables.PairStart[t + 1]; k++)
                if (sec.Feeders[tables.Pairs[k] & 0xffff].Trigger != 0) fires.Add(tables.Pairs[k]);
            var duration = (int)tables.Timelines[t].Duration;
            for (var tick = 0; tick < duration; tick++)
                for (var d = 0; d < 2; d++)
                {
                    PackEdge edge = 0;
                    var cell = tables.PulseCell(t, tick, d);
                    int n = 0, to = 0;
                    if (cell >= 0)
                    {
                        (n, to) = ((int)sec.EventStart(tk, tick, d), (int)sec.EventEnd(tk, tick, d));
                        edge |= PackEdge.Fires;
                        if ((tables.PulseMasks[cell] & _pulseKinds) != 0) edge |= PackEdge.Reenters;
                        if ((tables.PulseMasks[cell] & ~_pulseKinds) != 0) edge |= PackEdge.Outside;
                        if ((tables.PulseMasks[cell] & ties) != 0) edge |= PackEdge.Ties;
                    }
                    for (var f = 0; f < fires.Count; f++)
                    {
                        var pair = fires[f];
                        var window = windows[pair >> 16];
                        var trigger = sec.Feeders[pair & 0xffff].Trigger;
                        if (!(trigger == 1 ? tick >= window.Start && tick < window.End : tick == (trigger == 2 ? window.End - 1 : window.Start))) continue;
                        if (trigger == 1 && tick != window.Start)
                        {
                            edge |= PackEdge.Fires | ((ties >> sec.Feeders[pair & 0xffff].Kind & 1) != 0 ? PackEdge.Begins : PackEdge.Extra);
                            continue;
                        }
                        while (n < to && events[n].Op < (byte)KindEventOp.PulseStart) n++;
                        if (n >= to || events[n].Window != pair >> 16 || events[n].Feeder != (pair & 0xffff)) edge |= PackEdge.Begins | PackEdge.Fires;
                        else n++;
                    }
                    for (; n < to; n++)
                        if (events[n].Op >= (byte)KindEventOp.PulseStart) edge |= PackEdge.Begins;
                    for (var m = cues | idles; m != 0; m &= m - 1)
                    {
                        var at = score.CellOf((ushort)(t + 1), tick, Tz(m));
                        if (at < 0 || score.Start[at] == score.Start[at + 1]) continue;
                        if ((idles >> Tz(m) & 1) != 0) edge |= PackEdge.Idles;
                        if ((cues >> Tz(m) & 1) == 0) continue;
                        edge |= PackEdge.Reenters;
                        for (var s = score.Start[at]; s < score.Start[at + 1]; s++)
                            if (score.Spans[s].Step != null && tick != (d != 0 ? score.Spans[s].Step->WindowEnd - 1 : score.Spans[s].Step->WindowStart)) edge |= PackEdge.Begins;
                    }
                    p->Edges[Row(_half, _at[t], duration, tick, d)] = (byte)edge;
                }
        }
        fires.Free();
    }
}
