#if NET
using System.Runtime.Intrinsics;
#endif

using static Tl.PlaybackFlags;

namespace Tl;

public sealed unsafe partial class KindStore
{
    internal const MethodImplOptions Optimized = (MethodImplOptions)512, Inline = MethodImplOptions.AggressiveInlining;
    const ulong BackwardBoundary = 1ul << 63, ForwardWrap = 1ul << 62;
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
    ushort* _denseSince;
    ulong _zeroKinds, _pulseKinds;
    bool _deferWraps, _denseReady, _denseValues;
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
            var pb = _pulseBase[t];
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
                    var cell = pb >= 0 && (dir > 0 || next != 0) && (_pulseBits[pb + next] & (1 << d)) != 0 ? 1 + ((pb + next) << 1) + d : 0;
                    gap[tick] = wraps || cell != 0 || next == 0 && dir < 0 ? (ushort)1 : (ushort)(1 + gap[next]);
                    var kinds = cell == 0 ? 0 : _pulseMasks[cell - 1];
                    _pulseKinds |= kinds;
                    if (wraps && dir > 0) _zeroKinds |= kinds;
                    var shift = next - tick - dir;
                    var boundary = dir > 0 ? (wraps ? ForwardWrap : 0) : (wraps || next == 0 ? BackwardBoundary : 0);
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
        Free4(_lanes, _denseSince, null, null);
        _zeroKinds = _pulseKinds = 0;
        _deferWraps = false;
        _lanes = null;
        _laneCount = 0;
        _rowBase = null;
        _gap = _denseSince = null;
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
        var defer = _denseReady && step > 0 && _zeroKinds != 0 && CanDeferWraps();
        if (!_denseReady || step != _denseDir || defer != _deferWraps || defer && _players.DenseClock == ushort.MaxValue) UndenseAll();
        _deferWraps = defer;
        if (defer && _denseSince == null) _denseSince = Zeroed<ushort>(_players.EntityCapacity);
        if (_denseReady) _players.EnsureDense();
    }

    bool CanDeferWraps()
    {
        if (_pulseKinds == ulong.MaxValue || (_pulseKinds & ~_t.FastPulseMask) != 0) return false;
        for (var kinds = _zeroKinds; kinds != 0; kinds &= kinds - 1)
        {
            var table = _tables[Tz(kinds)];
            for (var row = 0; row < table->Rows; row += 64)
                if (table->Enabled[row >> 6] != ~0ul >> Math.Max(0, row + 64 - table->Rows)) return false;
        }
        return true;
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
        var elapsed = _deferWraps ? (clock - _denseSince[entity]) : 0;
        for (var i = 0; i < n; i++)
        {
            ref var slot = ref slots[i];
            if (slot.Timeline == 0) continue;
            var t = slot.Timeline - 1;
            var row = (ushort)(origins[i] + clock) - _rowBase[t];
            slot.Tick = (ushort)((slot.Flags & Reverse) != 0 ? _rowHalf + Duration(t) - 1 - row : row);
            if (elapsed > slot.Tick && ZeroPulseMask(t) != 0) slot.Flags |= HasSideState;
        }
    }

    ulong ZeroPulseMask(int t) => _pulseBase[t] < 0 ? 0 : _pulseMasks[_pulseBase[t] << 1];

    internal MotionHistory DenseHistory(int entity, in Playback slot, MotionHistory history)
    {
        if (!_deferWraps || (slot.Flags & HasSideState) == 0) return history;
        var distance = _players.DenseClock - _denseSince[entity] - slot.Tick;
        if (distance <= 0) return history;
        var t = slot.Timeline - 1;
        var wraps = 1 + (distance - 1) / Duration(t);
        var mask = ZeroPulseMask(t);
        history.Wrap(true);
        history.Mask = mask;
        if (wraps > 1) history.Wrap(true, (ulong)(wraps - 1));
        history.Mask = mask;
        return history;
    }

    internal void Undense(int entity)
    {
        Settle(entity);
        _players.SetDense(entity, false);
        if (!_deferWraps) return;
        var slots = _players.SlotsOf(entity);
        for (var i = 0; i < _players.CountOf(entity); i++)
        {
            ref var slot = ref slots[i];
            if ((slot.Flags & HasSideState) == 0) continue;
            _players.SetHistory(entity, i, DenseHistory(entity, in slot, _players.HistoryOf(entity, i)));
        }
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
        if (_players.IsSpilled(entity)) return;
        var h = _players.Params.Header;
        if (_sampled && SamplesOf(entity) != 0 || _boundKinds != 0 && h != null && (uint)entity < (uint)h->Count && h->Layouts[entity] != 0) return;
        var slots = _players.SlotsOf(entity);
        var n = _players.CountOf(entity);
        var origins = _players.OriginsOf(entity);
        var dues = _players.InlineDues + (nuint)entity * (nuint)_players.SlotsPerEntity;
        var allowed = _deferWraps ? HasSideState : Reverse | HasSideState;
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
        if (_deferWraps)
        {
            _denseSince[entity] = clock;
            new Span<ushort>(dues + n, _players.RawView.SlotsPerEntity - n).Fill(clock);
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
        if (_deferWraps && _t.EntryPulse == null)
        {
            var remaining = _players.EntityCapacity - (first << 6);
            for (var w = first; w < end; w++, remaining -= 64)
                if (_players.DenseBits[w] != ~0ul >> Math.Max(0, 64 - remaining)) goto exact;
            DenseRange<byte>(step, first, end, buffers);
            return;
        }
    exact:
        DenseRange<int>(step, first, end, buffers);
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
            var fast = view.Dense[w] & bits;
            var offset = (nuint)entity * (nuint)stride;
            var due = _players.InlineDues + offset;
            var origins = view.Origins + offset;
            var slots = view.Slots + offset;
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
                        if (!direct && ((fast >> row & 1) == 0 || slot >= view.Counts[entity + row])) continue;
                        var record = leave[(ushort)(origins[at] + from)];
                        if (direct)
                        {
                            Land(entity + row, slot, record, step, to, origins + at, due + at, buffers);
                            continue;
                        }
                        if (!CanLand(record, (closed >> row & 1) == 0 ? fastPulse : 0, slots + at)) bad |= 1ul << row;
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
                    Land(entity + hit.Row, hit.Slot, hit.Record, step, to, origins + hit.At, due + hit.At, buffers);
                }
                if (h == count) break;
                Exact(entity + next, step, to, buffers);
                pending &= pending - 1;
                while (h < count && landings[h].Row == next) h++;
            }
            for (; pending != 0; pending &= pending - 1) Exact(entity + Tz(pending), step, to, buffers);
        }
    }

    void Exact(int entity, int step, ushort to, KindPulseBuffer* buffers)
    {
        if (buffers != _pulseHits)
        {
            buffers[_kindCount].Push(entity, 0);
            return;
        }
        if (_players.IsDense(entity)) Undense(entity);
        var sink = default(BufferPulseSink);
        if (KindRules.TickEntity(in _t, _players.SlotsOf(entity), _players.CountOf(entity), ref _kindRows, entity, step, ref sink))
            Densify(entity, to, step);
        else _players.PlayingBits[entity >> 6] &= ~(1ul << entity);
    }

    bool CanLand(ulong record, ulong available, Playback* slot)
    {
        var kinds = KindsOf(record);
        return (ushort)record != 0 && (kinds & ~available) == 0 && (_deferWraps ||
            ((record & (BackwardBoundary | ForwardWrap)) == 0 ||
             (slot->Flags & HasSideState) == 0 && ((record & ForwardWrap) == 0 || kinds == 0)));
    }

    [MethodImpl(Inline)]
    void Land(int entity, int slot, ulong record, int step, ushort clock, ushort* origin, ushort* due, KindPulseBuffer* buffers)
    {
        var cell = (ushort)(record >> 32) - 1;
        for (var m = KindsOf(record); m != 0; m &= m - 1)
        {
            var k = Tz(m);
            if (_tables[k]->IsEnabled(entity)) buffers[k].Push(entity, cell, slot);
        }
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
                Exact(_lanes[c].Items[i].Entity, step, (ushort)(from + step), _pulseHits);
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
