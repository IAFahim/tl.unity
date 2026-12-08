#if NET
using System.Runtime.Intrinsics;
#endif

using static Tl.PlaybackFlags;

namespace Tl;

public sealed unsafe partial class KindStore
{
    internal const MethodImplOptions Optimized = (MethodImplOptions)512, Inline = MethodImplOptions.AggressiveInlining;
    const ulong WrapBoundary = 1ul << 63;
    const int WordSlots = 8192;
    byte* _eligible;
    int* _rowBase;
    int _rowHalf = -1;
    ushort* _gap;
    ulong* _leave;
    KindPulseBuffer* _lanes;
    int _laneCount;
    int _denseEpoch;
    int _eligibleEpoch = -1;
    int _denseDir;
    ulong _pulseKinds;
    bool _directWraps, _denseReady, _denseValues;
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
        var rows = 1 + 2 * _rowHalf;
        _gap = Zeroed<ushort>(2 * _rowHalf);
        _leave = Zeroed<ulong>(2 * rows);
        _leave[0] = 0xFFFF0001ul;
        _leave[rows] = 0x10001ul;
        for (var t = 0; t < _timelineCount; t++)
        {
            var duration = Duration(t);
            var loops = (_spanMeta[t] & 0x8000_0000u) != 0;
            if (!loops && duration != 0) _pulseKinds = ulong.MaxValue;
            for (var d = 0; d < 2; d++)
            {
                var dir = 1 - 2 * d;
                var row = _rowBase[t];
                var gap = _gap + d * _rowHalf + row - 1;
                var front = _leave + d * rows + row;
                var back = _leave + (1 - d) * rows + row + _rowHalf + duration - 1;
                for (var tick = dir > 0 ? duration - 1 : 0; (uint)tick < (uint)duration; tick -= dir)
                {
                    var next = tick + dir;
                    var wraps = (uint)next >= (uint)duration;
                    if (wraps && !loops) { gap[tick] = 1; continue; }
                    if (wraps) next = dir > 0 ? 0 : duration - 1;
                    var cell = 1 + _t.PulseCell(t, next, d);
                    gap[tick] = wraps || cell != 0 ? (ushort)1 : (ushort)(1 + gap[next]);
                    var kinds = cell == 0 ? 0 : _pulseMasks[cell - 1];
                    _pulseKinds |= kinds;
                    var shift = next - tick - dir;
                    var boundary = wraps ? WrapBoundary : 0;
                    var record = Math.Min(kinds, 0x3FFFul) << 48 | (ulong)cell << 32 | boundary | (wraps ? 0ul : gap[next]);
                    front[tick] = record | (ulong)(ushort)shift << 16;
                    back[-tick] = record | (ulong)(ushort)-shift << 16;
                }
                if (!loops) continue;
                var closing = dir > 0 ? duration - 1 : 0;
                var incoming = gap[duration - 1 - closing];
                front[closing] |= incoming;
                back[-closing] |= incoming;
            }
        }
    }

    void ReleaseRows()
    {
        Free4(_rowBase, _gap, _leave, _eligible);
        for (var i = 0; i < _laneCount; i++) _lanes[i].Free();
        NativeMemory.AlignedFree(_lanes);
        _pulseKinds = 0;
        _directWraps = false;
        _lanes = null;
        _laneCount = 0;
        _rowBase = null;
        _gap = null;
        _leave = null;
        _eligible = null;
        _rowHalf = -1;
        _denseReady = _denseValues = false;
    }

    void DenseBegin(int step)
    {
        _denseReady = DenseEnabled && _rowHalf > 0 && _players.RawView.SlotsPerEntity <= WordSlots / 64;
        if (_denseReady && _eligibleEpoch != _denseEpoch)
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
        _denseReady &= _denseValues;
        if (_denseReady && _leave == null) BuildLeave();
        var direct = _denseReady && step > 0 && _pulseKinds != ulong.MaxValue && (_pulseKinds & ~_t.FastPulseMask) == 0 && (_pulseKinds & _t.DisabledPulses) == 0;
        if (!_denseReady || step != _denseDir || direct != _directWraps) UndenseAll();
        _directWraps = direct;
        if (_denseReady) _players.EnsureDense();
    }

    [MethodImpl(Inline)]
    int Duration(int t) => (int)(_spanMeta[t] & 0x3FFF_FFFFu);

    [MethodImpl(Inline)]
    int RowOf(int t, bool reverse, int tick) => _rowBase[t] + (reverse ? _rowHalf + Duration(t) - 1 - tick : tick);

    ushort GapOf(int t, int direction, int tick) => _gap[(direction > 0 ? 0 : _rowHalf) + _rowBase[t] - 1 + tick];

    internal void Settle(int entity)
    {
        var slots = _players.SlotsOf(entity);
        var origins = _players.OriginsOf(entity);
        var n = _players.CountOf(entity);
        var clock = _players.DenseClock;
        for (var i = 0; i < n; i++)
        {
            ref var slot = ref slots[i];
            if (slot.Timeline == 0) continue;
            var t = slot.Timeline - 1;
            var row = (ushort)(origins[i] + clock) - _rowBase[t];
            slot.Tick = (ushort)((slot.Flags & Reverse) != 0 ? _rowHalf + Duration(t) - 1 - row : row);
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

    void Densify(int entity, ushort clock, int step)
    {
        var h = _players.Params.Header;
        if (_sampled && SamplesOf(entity) != 0 || _boundKinds != 0 && h != null && (uint)entity < (uint)h->Count && h->Layouts[entity] != 0) return;
        var slots = _players.SlotsOf(entity);
        var n = _players.CountOf(entity);
        var origins = _players.OriginsOf(entity);
        var dues = _players.DenseDuesOf(entity);
        var allowed = _directWraps ? 0 : Reverse | HasSideState;
        var live = false;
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
            if ((s->Flags & ~allowed) != 0 || s->Rate != 0 || _eligible[t] == 0) return;
            var reverse = (s->Flags & Reverse) != 0;
            origins[i] = (ushort)(RowOf(t, reverse, s->Tick) - clock);
            dues[i] = (ushort)(clock + step * GapOf(t, reverse ? -step : step, s->Tick));
            live = true;
        }
        if (!live) return;
        for (var kinds = _mask[entity]; kinds != 0; kinds &= kinds - 1)
        {
            var kind = Tz(kinds);
            var table = _tables[kind];
            if (table != null && table->IsActive(RowOf(entity, kind))) return;
        }
        _players.SetDense(entity, true);
    }

    struct Landing
    {
        internal ulong Record;
        internal ushort At;
        internal byte Row, Slot;
    }

    void DenseRange(int step, int first, int end, KindPulseBuffer* buffers)
    {
        if (_directWraps && _t.EntryPulse == null && _t.DisabledPulses == 0)
        {
            var view = _players.RawView;
            var remaining = view.EntityCount - (first << 6);
            for (var w = first; w < end; w++, remaining -= 64)
                if (view.Dense[w] != ~0ul >> Math.Max(0, 64 - remaining) || view.Spilled[w] != 0) goto exact;
            DenseRange<byte>(step, first, end, buffers);
            return;
        }
    exact:
        if (_t.DisabledPulses == 0) DenseRange<int>(step, first, end, buffers);
        else DenseRange<bool>(step, first, end, buffers);
    }

    [MethodImpl(Optimized)]
    void DenseRange<T>(int step, int first, int end, KindPulseBuffer* buffers)
    {
        var direct = typeof(T) == typeof(byte);
        var playing = _players.PlayingBits;
        var view = _players.RawView;
        var stride = view.SlotsPerEntity;
        var from = _players.DenseClock;
        var to = (ushort)(from + step);
        var leave = _leave + (step > 0 ? 0 : 1 + 2 * _rowHalf);
        var fastPulse = _t.FastPulseMask;
        var landings = stackalloc Landing[WordSlots];
        var map = stackalloc ulong[WordSlots / 64];
        var magic = (ulong)uint.MaxValue / (ulong)stride + 1;
        for (var w = first; w < end; w++)
        {
            var bits = playing[w];
            if (!direct && bits == 0) continue;
            var entity = w << 6;
            var fast = direct ? bits : view.Dense[w] & bits & ~view.Spilled[w];
            var offset = (nuint)entity * (nuint)stride;
            var due = _players.InlineDues + offset;
            var origins = view.Origins + offset;
            var count = 0;
            var bad = 0ul;
            if (direct || fast != 0)
            {
                var closed = _t.EntryPulse == null ? 0 : _t.EntryPulse[w];
                var words = DueMap(due, Math.Min(64, view.EntityCount - entity) * stride, to, map);
                for (var m = 0; m < words; m++)
                    for (var hits = map[m]; hits != 0; hits &= hits - 1)
                    {
                        var at = (m << 6) + Tz(hits);
                        var row = (int)((ulong)(uint)at * magic >> 32);
                        var slot = at - row * stride;
                        if (slot >= view.Counts[entity + row] || !direct && (fast >> row & 1) == 0) continue;
                        var record = leave[(ushort)(origins[at] + from)];
                        if (direct)
                        {
                            Land<T>(entity + row, slot, record, step, to, origins + at, due + at, buffers);
                            continue;
                        }
                        if (!CanLand(record, (closed >> row & 1) == 0 ? fastPulse : 0, entity + row, slot)) bad |= 1ul << row;
                        ref var hit = ref landings[count++];
                        hit.Record = record;
                        hit.At = (ushort)at;
                        hit.Row = (byte)row;
                        hit.Slot = (byte)slot;
                    }
            }
            if (direct) continue;
            var pending = (bits & ~fast) | bad;
            for (var h = 0; h < count;)
            {
                var next = pending == 0 ? 64 : Tz(pending);
                for (; h < count && landings[h].Row < next; h++)
                {
                    ref var hit = ref landings[h];
                    Land<T>(entity + hit.Row, hit.Slot, hit.Record, step, to, origins + hit.At, due + hit.At, buffers);
                }
                if (h == count) break;
                AdvanceRow<T>(entity + next, step, to, buffers);
                pending &= pending - 1;
                while (h < count && landings[h].Row == next) h++;
            }
            for (; pending != 0; pending &= pending - 1) AdvanceRow<T>(entity + Tz(pending), step, to, buffers);
        }
    }

    void AdvanceRow<T>(int entity, int step, ushort to, KindPulseBuffer* buffers)
    {
        if (_players.IsDense(entity) && _players.IsSpilled(entity) && StepSpill<T>(entity, step, to, buffers)) return;
        if (buffers != _pulseHits)
        {
            buffers[_kindCount].Push(entity, 0);
            return;
        }
        Exact(entity, step, to);
    }

    bool StepSpill<T>(int entity, int step, ushort to, KindPulseBuffer* buffers)
    {
        var from = _players.DenseClock;
        var origins = _players.OriginsOf(entity);
        var dues = _players.DenseDuesOf(entity);
        var leave = _leave + (step > 0 ? 0 : 1 + 2 * _rowHalf);
        var available = _t.EntryPulse != null && (_t.EntryPulse[entity >> 6] >> entity & 1) != 0 ? 0ul : _t.FastPulseMask;
        var map = stackalloc ulong[PlaybackTable.MaxSlots / 64];
        var words = DueMap(dues, _players.CountOf(entity), to, map);
        for (var w = 0; w < words; w++)
            for (var hits = map[w]; hits != 0; hits &= hits - 1)
            {
                var slot = (w << 6) + Tz(hits);
                if (!CanLand(leave[(ushort)(origins[slot] + from)], available, entity, slot)) return false;
            }
        for (var w = 0; w < words; w++)
            for (var hits = map[w]; hits != 0; hits &= hits - 1)
            {
                var slot = (w << 6) + Tz(hits);
                Land<T>(entity, slot, leave[(ushort)(origins[slot] + from)], step, to, origins + slot, dues + slot, buffers);
            }
        return true;
    }

    void Exact(int entity, int step, ushort to)
    {
        if (_players.IsDense(entity)) Undense(entity);
        var sink = default(BufferPulseSink);
        if (KindRules.TickEntity(in _t, _players.SlotsOf(entity), _players.CountOf(entity), ref _kindRows, entity, step, ref sink))
            Densify(entity, to, step);
        else _players.PlayingBits[entity >> 6] &= ~(1ul << entity);
    }

    bool CanLand(ulong record, ulong available, int entity, int slot)
    {
        var kinds = KindsOf(record);
        return (ushort)record != 0 && (kinds & ~available) == 0 &&
            ((record & WrapBoundary) == 0 || (_players.SlotsOf(entity)[slot].Flags & HasSideState) == 0);
    }

    [MethodImpl(Inline)]
    void Land<T>(int entity, int slot, ulong record, int step, ushort clock, ushort* origin, ushort* due, KindPulseBuffer* buffers)
    {
        var cell = (ushort)(record >> 32) - 1;
        var kinds = KindsOf(record);
        for (var m = typeof(T) == typeof(bool) ? kinds & _t.DisabledPulses : 0; m != 0; m &= m - 1)
        {
            var k = Tz(m);
            if (!_tables[k]->IsEnabled(entity)) kinds &= ~(1ul << k);
        }
        for (; kinds != 0; kinds &= kinds - 1) buffers[Tz(kinds)].Push(entity, cell, slot);
        if ((ushort)(record >> 16) != 0) *origin += (ushort)(record >> 16);
        *due = (ushort)(clock + step * (ushort)record);
    }

    [MethodImpl(Inline)]
    ulong KindsOf(ulong record)
    {
        var mask = record >> 48 & 0x3FFF;
        return mask == 0x3FFF ? _pulseMasks[(ushort)(record >> 32) - 1] : mask;
    }

    [MethodImpl(Inline)]
    static int DueMap(ushort* dues, int n, ushort at, ulong* map)
    {
        var words = (n + 63) >> 6;
        for (var m = 0; m < words; m++) map[m] = 0;
        var i = 0;
#if NET
        if (BitConverter.IsLittleEndian && Vector256.IsHardwareAccelerated)
            for (var target = Vector256.Create(at); i + 16 <= n; i += 16)
                ((ushort*)map)[i >> 4] = (ushort)Vector256.Equals(Vector256.Load(dues + i), target).ExtractMostSignificantBits();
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
            var from = _players.DenseClock;
            for (var i = 0; i < _lanes[c].Count; i++)
                Exact(_lanes[c].Items[i].Entity, step, (ushort)(from + step));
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
