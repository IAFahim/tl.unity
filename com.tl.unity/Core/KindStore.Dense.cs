#if NET
using System.Numerics;
using System.Runtime.Intrinsics;
#endif

using static Tl.PlaybackFlags;

namespace Tl;

public sealed unsafe partial class KindStore
{
    internal const MethodImplOptions Optimized = (MethodImplOptions)512, Inline = MethodImplOptions.AggressiveInlining;
    const ulong BackwardBoundary = 1ul << 63, ForwardWrap = 1ul << 62;
    const int WordSlots = 4096, ExactAt = WordSlots * 2 + WordSlots / 64 + WordSlots * 3 / 8;
    int* _rowBase;
    int _rowHalf = -1;
    ushort* _gap;
    ulong* _leave;
    ulong* _leaveKinds;
    KindPulseBuffer* _lanes;
    int _laneCount;
    byte* _eligible;
    int _denseEpoch;
    int _eligibleEpoch = -1;
    int _denseDir;
    bool _denseReady;
    bool _denseValues;
    internal bool DenseEnabled = true;
    internal bool PulseHitsEnabled = true;
    internal bool SpanValuesEnabled = true;

    void BuildRows()
    {
        var count = Math.Max(1, _timelineCount);
        _rowBase = Zeroed<int>(count);
        _eligible = Zeroed<byte>(count);
        _rowHalf = KindBuild.RowSpace(_tls, _timelineCount, _rowBase);
        _eligibleEpoch = -1;
    }

    void BuildLeave()
    {
        _gap = Zeroed<ushort>(Math.Max(1, 2 * _rowHalf));
        for (var t = 0; t < _timelineCount; t++)
        {
            var dur = (int)(_spanMeta[t] & 0x3FFF_FFFFu);
            var pb = _pulseBase[t];
            for (var d = 0; d < 2; d++)
            {
                var dir = d == 0 ? 1 : -1;
                var gap = _gap + d * _rowHalf + _rowBase[t] - 1;
                for (var n = 0; n < dur; n++)
                {
                    var k = dir > 0 ? dur - 1 - n : n;
                    var next = k + dir;
                    var stop = (uint)next >= (uint)dur || next == 0 && dir < 0 || (pb >= 0 && (_pulseBits[pb + next] & (1 << d)) != 0);
                    gap[k] = stop ? (ushort)1 : (ushort)(1 + gap[next]);
                }
            }
        }
        var rows = 1 + 2 * _rowHalf;
        _leave = Zeroed<ulong>(2 * rows);
        _leaveKinds = Zeroed<ulong>(256);
        var distinct = 1;
        for (var w = 0; w < 2; w++)
        {
            var step = w == 0 ? 1 : -1;
            _leave[w * rows] = 1ul | (ulong)(ushort)(-step) << 16;
            for (var t = 0; t < _timelineCount; t++)
                for (var j = 0; j < Duration(t); j++)
                    for (var reverse = 0; reverse < 2; reverse++)
                    {
                        var tick = reverse != 0 ? Duration(t) - 1 - j : j;
                        var row = RowOf(t, reverse != 0, tick);
                        var dir = reverse != 0 ? -step : step;
                        var next = tick + dir;
                        var wraps = (uint)next >= (uint)Duration(t);
                        if (wraps)
                        {
                            if ((_spanMeta[t] & 0x8000_0000u) == 0) continue;
                            next = next < 0 ? Duration(t) - 1 : 0;
                        }
                        var d = dir > 0 ? 0 : 1;
                        var pb = _pulseBase[t];
                        var pulse = pb >= 0 && (_pulseBits[pb + next] & (1 << d)) != 0;
                        pulse &= next != 0 || dir > 0;
                        var cell = pulse ? ((pb + next) << 1) + d : 0;
                        var kinds = 0;
                        if (pulse)
                        {
                            while (kinds < distinct && _leaveKinds[kinds] != _pulseMasks[cell]) kinds++;
                            if (kinds == 256 || cell > 0xFFFF) { _rowHalf = -1; return; }
                            if (kinds == distinct) _leaveKinds[distinct++] = _pulseMasks[cell];
                        }
                        _leave[w * rows + row] = GapOf(t, dir, next) | (ulong)(ushort)(RowOf(t, reverse != 0, next) - row - step) << 16 | (ulong)(uint)cell << 32 | (ulong)(uint)kinds << 48 | (dir > 0 ? (wraps ? ForwardWrap : 0) : (wraps || next == 0 ? BackwardBoundary : 0));
                    }
        }
    }

    void ReleaseRows()
    {
        Free4(_rowBase, _gap, _eligible, _leave);
        for (var i = 0; i < _laneCount; i++) _lanes[i].Free();
        Free4(_leaveKinds, _lanes, null, null);
        _leaveKinds = null;
        _lanes = null;
        _laneCount = 0;
        _rowBase = null;
        _gap = null;
        _leave = null;
        _eligible = null;
        _rowHalf = -1;
        _denseReady = _denseValues = false;
        _denseDir = 0;
    }

    void DenseBegin(int step)
    {
        if (DenseEnabled && _rowHalf > 0 && _eligibleEpoch != _denseEpoch)
        {
            _eligibleEpoch = _denseEpoch;
            _denseValues = false;
            for (var k = 0; k < _kindCount; k++) _denseValues |= _values[k].Data != null;
            for (var t = 0; t < _timelineCount; t++)
            {
                var ok = _spanMeta[t] != 0;
                for (var p = _pairStart[t]; ok && p < _pairStart[t + 1]; p++)
                {
                    var feeder = _sec.Feeders + (_pairs[p] & 0xffff);
                    if (feeder->Trigger == 0 && (_values[feeder->Kind].Data == null || _feeding.Contains(_kindNames[feeder->Kind]))) ok = false;
                }
                _eligible[t] = ok ? (byte)1 : (byte)0;
            }
        }
        if (DenseEnabled && _rowHalf > 0 && _denseValues && _leave == null) BuildLeave();
        _denseReady = DenseEnabled && _rowHalf > 0 && _denseValues;
        if (!_denseReady || step != _denseDir) UndenseAll();
        if (_denseReady) _players.EnsureDense();
    }

    void DenseEnd(int step)
    {
        _players.DenseClock = (ushort)(_players.DenseClock + step);
        _players.Settled = false;
        _denseDir = step;
    }

    [MethodImpl(Inline)]
    int Duration(int t) => (int)(_spanMeta[t] & 0x3FFF_FFFFu);

    [MethodImpl(Inline)]
    int RowOf(int t, bool reverse, int tick) => _rowBase[t] + (reverse ? _rowHalf + Duration(t) - 1 - tick : tick);

    [MethodImpl(Inline)]
    int TickAt(int t, bool reverse, int row)
    {
        var j = row - _rowBase[t] - (reverse ? _rowHalf : 0);
        return reverse ? Duration(t) - 1 - j : j;
    }

    [MethodImpl(Inline)]
    ushort GapOf(int t, int direction, int tick) => _gap[(direction > 0 ? 0 : _rowHalf) + _rowBase[t] - 1 + tick];

    [MethodImpl(Optimized)]
    internal void Settle(int entity)
    {
        var slots = _players.SlotsOf(entity);
        var origins = _players.OriginsOf(entity);
        var n = _players.CountOf(entity);
        var clock = _players.DenseClock;
        for (var i = 0; i < n; i++)
        {
            var id = slots[i].Timeline;
            if (id != 0) slots[i].Tick = (ushort)TickAt(id - 1, (slots[i].Flags & Reverse) != 0, (ushort)(origins[i] + clock));
        }
    }

    internal void Undense(int entity)
    {
        Settle(entity);
        _players.SetDense(entity, false);
    }

    internal void UndenseAll()
    {
        var dense = _players.DenseBits;
        if (dense == null) return;
        for (var w = 0; w < _players.PlayingWords; w++)
            for (var bits = dense[w]; bits != 0; bits &= bits - 1) Undense((w << 6) + Tz(bits));
    }

    [MethodImpl(Optimized)]
    void Densify(int entity, ushort clock, int step)
    {
        var h = _players.Params.Header;
        if (_sampled && SamplesOf(entity) != 0 || _boundKinds != 0 && h != null && (uint)entity < (uint)h->Count && h->Layouts[entity] != 0) return;
        var slots = _players.SlotsOf(entity);
        var n = _players.CountOf(entity);
        var live = false;
        for (var i = 0; i < n; i++)
        {
            var s = slots + i;
            if (s->Timeline == 0) continue;
            if ((s->Flags & ~(Reverse | HasSideState)) != 0 || s->Rate != 0 || _eligible[s->Timeline - 1] == 0) return;
            live = true;
        }
        if (!live) return;
        for (var kinds = _mask[entity]; kinds != 0; kinds &= kinds - 1)
        {
            var table = _tables[Tz(kinds)];
            var row = RowOf(entity, Tz(kinds));
            if (table != null && table->IsActive(row)) return;
        }
        var origins = _players.OriginsOf(entity);
        var dues = _players.DuesOf(entity);
        for (var i = 0; i < n; i++)
        {
            var s = slots + i;
            if (s->Timeline == 0)
            {
                origins[i] = (ushort)(0 - clock);
                dues[i] = (ushort)(clock + step);
                continue;
            }
            var t = s->Timeline - 1;
            var reverse = (s->Flags & Reverse) != 0;
            origins[i] = (ushort)(RowOf(t, reverse, s->Tick) - clock);
            dues[i] = (ushort)(clock + step * GapOf(t, reverse ? -step : step, s->Tick));
        }
        _players.SetDense(entity, true);
    }

    [MethodImpl(Optimized)]
    void DenseRange(int stepDir, int firstWord, int endWord, KindPulseBuffer* buffers)
    {
        var playing = _players.PlayingBits;
        var p = _players.RawView;
        var counts = p.Counts;
        var spilled = p.Spilled;
        var stride = p.SlotsPerEntity;
        var dense = _players.DenseBits;
        var orgBase = p.Origins;
        var dueBase = _players.InlineDues;
        var from = _players.DenseClock;
        var to = (ushort)(from + stepDir);
        var leave = _leave + (stepDir > 0 ? 0 : 1 + 2 * _rowHalf);
        var kindsOf = _leaveKinds;
        var ep = _t.EntryPulse;
        var fastPulse = _t.FastPulseMask;
        var recs = stackalloc ulong[ExactAt];
        var cap = 64 * Math.Min(stride, WordSlots / 64);
        var map = recs + cap;
        var pulses = map + cap / 64;
        var ents = (byte*)(pulses + cap);
        var ats = (ushort*)(ents + cap);
        var magic = (ulong)uint.MaxValue / (ulong)stride + 1;
        for (var w = firstWord; w < endWord; w++)
        {
            var bits = playing[w];
            if (bits == 0) continue;
            var baseE = w << 6;
            var fast = stride > WordSlots / 64 ? 0 : dense[w] & bits & ~spilled[w];
            var rest = bits & ~fast;
            var held = 0;
            var bad = 0ul;
            var closed = ep == null ? 0ul : ep[w];
            var words = fast == 0 ? 0 : DueMap(dueBase + (nuint)baseE * (nuint)stride, Math.Min(64, p.EntityCount - baseE) * stride, to, map);
            var org = orgBase + (nuint)baseE * (nuint)stride;
            var due = dueBase + (nuint)baseE * (nuint)stride;
            var slots = p.Slots + (nuint)baseE * (nuint)stride;
            for (var m = 0; m < words; m++)
                for (var hits = map[m]; hits != 0; hits &= hits - 1)
                {
                    var at = (m << 6) + Tz(hits);
                    var el = (int)((ulong)(uint)at * magic >> 32);
                    if ((fast >> el & 1) == 0 || at - el * stride >= counts[baseE + el]) continue;
                    var record = leave[(ushort)(org[at] + from)];
                    var kinds = kindsOf[(byte)(record >> 48)];
                    var available = (closed >> el & 1) != 0 ? 0ul : fastPulse;
                    if ((ushort)record == 0 || (kinds & ~available) != 0 || NeedsExact(record, kinds, slots + at, buffers)) bad |= 1ul << el;
                    recs[held] = record;
                    pulses[held] = kinds;
                    ents[held] = (byte)el;
                    ats[held++] = (ushort)at;
                }
            for (var h = 0; h < held;)
            {
                var stop = rest | bad;
                for (; h < held; h++)
                {
                    int el = ents[h];
                    if ((stop & (2ul << el) - 1) != 0) break;
                    var at = ats[h];
                    LandDense(baseE + el, at - el * stride, slots + at, recs[h], pulses[h], stepDir, to, org + at, due + at, buffers);
                }
                if (h == held) break;
                int next = ents[h];
                for (var r = rest & ((1ul << next) - 1); r != 0; r &= r - 1) Exact(baseE + Tz(r), stepDir, from, to, playing, w, dense[w], spilled[w], dueBase, stride, counts, buffers);
                rest &= ~0ul << next;
                if ((bad >> next & 1) == 0) continue;
                bad &= ~(1ul << next);
                Exact(baseE + next, stepDir, from, to, playing, w, dense[w], spilled[w], dueBase, stride, counts, buffers);
                while (h < held && ents[h] == next) h++;
            }
            for (; rest != 0; rest &= rest - 1) Exact(baseE + Tz(rest), stepDir, from, to, playing, w, dense[w], spilled[w], dueBase, stride, counts, buffers);
        }
    }

    [MethodImpl(Optimized)]
    void Exact(int e, int stepDir, ushort from, ushort to, ulong* playing, int w, ulong dense, ulong spilled, ushort* dueBase, int stride, int* counts, KindPulseBuffer* buffers)
    {
        if ((dense >> e & 1) != 0)
        {
            var dues = (spilled >> e & 1) == 0 ? dueBase + (nuint)e * (nuint)stride : _players.DuesOf(e);
            var records = stackalloc ulong[PlaybackTable.MaxSlots + PlaybackTable.MaxSlots / 8];
            var due = (byte*)(records + PlaybackTable.MaxSlots);
            var held = 0;
            var map = stackalloc ulong[4];
            for (int m = 0, words = DueMap(dues, counts[e], to, map); m < words; m++)
                for (var bits = map[m]; bits != 0; bits &= bits - 1) due[held++] = (byte)((m << 6) + Tz(bits));
            var origins = _players.OriginsOf(e);
            var leave = _leave + (stepDir > 0 ? 0 : 1 + 2 * _rowHalf);
            var fast = _t.EntryPulse != null && (_t.EntryPulse[w] >> (e & 63) & 1) != 0 ? 0ul : _t.FastPulseMask;
            var slots = _players.SlotsOf(e);
            var ok = true;
            for (var h = 0; h < held; h++)
            {
                var record = records[h] = leave[(ushort)(origins[due[h]] + from)];
                var kinds = _leaveKinds[(byte)(record >> 48)];
                ok &= (ushort)record != 0 && (kinds & ~fast) == 0 && !NeedsExact(record, kinds, slots + due[h], buffers);
            }
            if (ok)
            {
                for (var h = 0; h < held; h++)
                {
                    var record = records[h];
                    var at = due[h];
                    LandDense(e, at, slots + at, record, _leaveKinds[(byte)(record >> 48)], stepDir, to, origins + at, dues + at, buffers);
                }
                return;
            }
            if (buffers == _pulseHits) Undense(e);
        }
        Tick(e, stepDir, to, playing, w, buffers);
    }

    [MethodImpl(Inline)]
    bool NeedsExact(ulong record, ulong kinds, Playback* slot, KindPulseBuffer* buffers)
        => (record & BackwardBoundary) != 0 && (slot->Flags & HasSideState) != 0
            || (record & ForwardWrap) != 0 && buffers != _pulseHits && (kinds != 0 || (slot->Flags & HasSideState) != 0);

    [MethodImpl(Inline)]
    void LandDense(int entity, int slot, Playback* playback, ulong record, ulong kinds, int step, ushort clock, ushort* origin, ushort* due, KindPulseBuffer* buffers)
    {
        var cell = (ushort)(record >> 32);
        if ((record & ForwardWrap) != 0 && (kinds != 0 || (playback->Flags & HasSideState) != 0)) LandWrap(entity, slot, kinds, cell);
        else for (; kinds != 0; kinds &= kinds - 1) buffers[Tz(kinds)].Push(entity, cell, slot);
        if ((ushort)(record >> 16) != 0) *origin += (ushort)(record >> 16);
        *due = (ushort)(clock + step * (ushort)record);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    void LandWrap(int entity, int slot, ulong kinds, ushort cell)
    {
        var history = _players.HistoryOf(entity, slot);
        if (!history.Empty) history.Wrap(true);
        var sink = default(BufferPulseSink);
        ulong fired = 0;
        for (; kinds != 0; kinds &= kinds - 1)
            if (sink.Push(in _t, Tz(kinds), entity, cell, slot, default, true)) fired |= kinds & (0ul - kinds);
        history.Mask = fired;
        _players.SetHistory(entity, slot, history);
    }

    void Tick(int e, int stepDir, ushort to, ulong* playing, int w, KindPulseBuffer* buffers)
    {
        if (buffers != _pulseHits)
        {
            buffers[_kindCount].Push(e, 0);
            return;
        }
        var pulse = default(BufferPulseSink);
        if (!KindRules.TickEntity(in _t, _players.SlotsOf(e), _players.CountOf(e), ref _kindRows, e, stepDir, ref pulse)) playing[w] &= ~(1ul << (e & 63));
        else Densify(e, to, stepDir);
    }

    [MethodImpl(Inline)]
    static int DueMap(ushort* dues, int n, ushort at, ulong* map)
    {
        var words = (n + 63) >> 6;
        for (var m = 0; m < words; m++) map[m] = 0;
        var i = 0;
#if NET
        if (Vector256.IsHardwareAccelerated)
            for (var target = Vector256.Create(at); i + 16 <= n; i += 16)
                map[i >> 6] |= (ulong)Vector256.Equals(Vector256.Load(dues + i), target).ExtractMostSignificantBits() << (i & 63);
#endif
        for (; i < n; i++)
            if (dues[i] == at) map[i >> 6] |= 1ul << (i & 63);
        return words;
    }

    void Lanes(int step, int words, TlWorkers workers)
    {
        int chunks = Math.Min(workers.WorkerCount * 4, words), per = _kindCount + 1, n = chunks * per;
        if (_laneCount < n)
        {
            var lanes = Zeroed<KindPulseBuffer>(n);
            Buffer.MemoryCopy(_lanes, lanes, n * sizeof(KindPulseBuffer), _laneCount * sizeof(KindPulseBuffer));
            NativeMemory.AlignedFree(_lanes);
            _lanes = lanes;
            _laneCount = n;
        }
        var ends = stackalloc int[chunks];
        var start = stackalloc int[per];
        TlWorkers.Split(_players.PlayingBits, words, ends, chunks);
        var state = stackalloc IntPtr[] { TlWorkers.Pin(this), (IntPtr)step };
        try { workers.Run(&Lane, state, ends, chunks); }
        finally { TlWorkers.Free(state[0]); }
        for (var k = 0; k < _kindCount; k++) start[k] = _pulseHits[k].Count;
        for (var c = _kindCount; c < n; c += per)
        {
            var view = _players.RawView;
            var from = _players.DenseClock;
            for (var i = 0; i < _lanes[c].Count; i++)
            {
                var e = _lanes[c].Items[i].Entity;
                var w = e >> 6;
                Exact(e, step, from, (ushort)(from + step), _players.PlayingBits, w, view.Dense[w], view.Spilled[w], _players.InlineDues, view.SlotsPerEntity, view.Counts, _pulseHits);
            }
            _lanes[c].Count = 0;
        }
        for (var k = 0; k < _kindCount; k++)
        {
            var dst = _pulseHits + k;
            int a = dst->Count, o = a;
            for (var c = k; c < n; c += per) o += _lanes[c].Count;
            dst->Room(o - a--);
            dst->Count = o;
            for (var c = n - per + k; c >= 0; c -= per)
            {
                for (var b = _lanes[c].Count - 1; b >= 0; b--)
                {
                    var hit = _lanes[c].Items[b];
                    while (a >= start[k] && dst->Items[a].Entity > hit.Entity) dst->Items[--o] = dst->Items[a--];
                    dst->Items[--o] = hit;
                }
                _lanes[c].Count = 0;
            }
        }
    }

    static void Lane(void* state, int first, int end, int chunk)
    {
        var store = (KindStore)TlWorkers.Target(*(IntPtr*)state)!;
        store.DenseRange((int)((IntPtr*)state)[1], first, end, store._lanes + chunk * (store._kindCount + 1));
    }
}
