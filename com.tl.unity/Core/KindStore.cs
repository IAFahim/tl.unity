using System.ComponentModel;
using static Tl.KindEntryFlags;

#if NET
using static System.Runtime.InteropServices.NativeMemory;
#else
using static Tl.NativeAlloc;
#endif

namespace Tl;

public readonly struct KindStats(int rows, int maxLength, int overflows, long bytesPerRow)
{
    public readonly int Rows = rows;
    public readonly int MaxLength = maxLength;
    public readonly int Overflows = overflows;
    public readonly long BytesPerRow = bytesPerRow;
}

public readonly unsafe struct KindPulses<T> where T : unmanaged
{
    readonly KindStore.PulseHandle _handle;

    internal KindPulses(KindStore.PulseHandle handle) { _handle = handle; }

    public void To(int entity, T value) => _handle.Send(entity, &value);
}

public readonly unsafe struct KindPulses<T, TFold> where T : unmanaged where TFold : struct, IPulseFold<T>
{
    readonly KindStore.PulseHandle _handle;

    internal KindPulses(KindStore.PulseHandle handle) { _handle = handle; }

    public void To(int entity, T value) => _handle.Send<T, TFold>(entity, value);
}

internal unsafe struct PulseQueue
{
    public byte* Items;
    public int Count;
    public int Capacity;
    public int Stride;
}

public sealed unsafe partial class KindStore : IDisposable
{
    readonly TimelineWorld _world;
    readonly PlaybackTable _players;
    readonly string[]? _names;
    readonly ulong[]? _reach;
    ulong _generation;
    KindSectionView _sec;
    LibraryTimeline* _tls;
    int _timelineCount;
    int _kindCount;
    KindTable** _tables;
    PulseQueue* _queues;
    ulong* _mask;
    int* _offset;
    int* _rows;
    ulong* _closure;
    uint* _pairs;
    int* _pairStart;
    int* _windowBase;
    [StructLayout(LayoutKind.Sequential, Size = 16)]
    internal readonly unsafe struct WindowSteps(LibraryStep** steps, int firstStage, int stageCount)
    {
        public readonly LibraryStep** Steps = steps;
        public readonly int FirstStage = firstStage, StageCount = stageCount;
    }

    WindowSteps* _windows;
    int _windowTotal;
    KindTables _t;
    Rows _kindRows;
    KindScore _score;
    SparseRows<KindCrossingRow> _crossings;
    KindCrossingRow* _crossingPool;
    bool _sampled;
    ulong** _listed;
    KindValues* _values;
    uint* _spanMeta;
    int* _pulseBase;
    byte* _pulseBits;
    ulong* _pulseMasks;
    KindPulseBuffer* _pulseHits;
    KindPulseValues* _pulseValues;
    KindPulseValues* _capturedPulses;
    ulong _capturedPulseMask;
    ulong* _closedEntity;
    ulong _tablePulses;
    ulong _boundKinds, _reachable;
    ulong _tickTablePulses;
    ulong _slowPulseMask;
    bool _hasClosed;
    readonly Dictionary<(string, int), (nint Routes, int Part)> _joined = new();
    readonly HashSet<string> _feeding = new(StringComparer.Ordinal);
    readonly object _joinGate = new();
    ushort*[] _routes = [];
    List<int>?[] _parts = [];
    bool _disposed;
    string[] _kindNames = [];
    Dictionary<string, int> _kindIndex = new(StringComparer.Ordinal);
    readonly Dictionary<Type, nint> _columns = new();
    int[] _valueBytes = [];
    byte[] _pulseModes = [];
    int[] _owner = [];
    ulong _epoch;

    internal sealed class PulseHandle
    {
        readonly KindStore _store;
        readonly string _name;
        int _kind;
        ulong _epoch;
        bool _folds;

        internal PulseHandle(KindStore store, string name, int kind)
        {
            _store = store;
            _name = name;
            _kind = kind;
            _epoch = store._epoch;
            _folds = store._pulseModes[kind] == 2;
        }

        internal void Send(int entity, void* value)
        {
            Refresh();
            if (_kind < 0) _store.DroppedPulses++;
            else _store.Send(_kind, entity, value);
        }

        internal void Send<T, TFold>(int entity, T value) where T : unmanaged where TFold : struct, IPulseFold<T>
        {
            Refresh();
            if (_kind < 0) _store.DroppedPulses++;
            else if (_folds) _store.SendFolded<T, TFold>(_kind, entity, value);
            else _store.Send(_kind, entity, &value);
        }

        void Refresh()
        {
            if (_epoch == _store._epoch) return;
            _kind = _store.IndexOf(_name);
            _folds = _kind >= 0 && _store._pulseModes[_kind] == 2;
            _epoch = _store._epoch;
        }
    }

    public KindStore(TimelineWorld world, PlaybackTable players, string[]? kindNames = null, ulong[]? reach = null)
    {
        _world = world ?? throw new ArgumentNullException(nameof(world));
        _players = players ?? throw new ArgumentNullException(nameof(players));
        if (kindNames != null && (kindNames.Length > 64 || reach == null || reach.Length != players.EntityCapacity))
            throw new ArgumentException("kindNames holds at most 64 names and reach needs one mask per entity.");
        _names = kindNames;
        _reach = reach;
        players.AttachKinds(this);
        try { Build(); }
        catch { Dispose(); throw; }
    }

    public int KindCount => _kindCount;

    public long DroppedPulses { get; private set; }

    public string NameOf(int kind) => _kindNames[kind];

    public int IndexOf(string name) => _kindIndex.TryGetValue(name, out var kind) ? kind : -1;

    public KindStats GetStats(int kind)
    {
        var t = _tables[kind];
        return t == null ? default : t->Stats();
    }

    public Span<T> Column<T>() where T : unmanaged
    {
        if (_disposed) throw new ObjectDisposedException(nameof(KindStore));
        if (!_columns.TryGetValue(typeof(T), out var at)) _columns.Add(typeof(T), at = (nint)Zeroed((nuint)(sizeof(T) * _players.EntityCapacity)));
        return new Span<T>((void*)at, _players.EntityCapacity);
    }

    public KindPulses<T> Pulses<T>(string kind) where T : unmanaged
    {
        var k = IndexOf(kind);
        if (k < 0) throw new ArgumentException($"The loaded library has no kind '{kind}'.");
        if (_pulseModes[k] == 0) throw new ArgumentException($"Kind '{kind}' accepts spans only; game code cannot send it pulses.");
        if (_valueBytes[k] != sizeof(T)) throw new ArgumentException($"Kind '{kind}' takes {_valueBytes[k]}-byte values; {typeof(T).Name} is {sizeof(T)}.");
        return new KindPulses<T>(new PulseHandle(this, kind, k));
    }

    public KindPulses<T, TFold> Pulses<T, TFold>(string kind) where T : unmanaged where TFold : struct, IPulseFold<T>
    {
        _ = Pulses<T>(kind);
        var k = IndexOf(kind);
        if (_pulseModes[k] != 2) throw new ArgumentException($"Kind '{kind}' does not set FoldsPulses; set it on the kind, or send with Pulses<T>.");
        return new KindPulses<T, TFold>(new PulseHandle(this, kind, k));
    }

    internal void SendFolded<T, TFold>(int kind, int entity, T value) where T : unmanaged where TFold : struct, IPulseFold<T>
    {
        var q = _queues + kind;
        if (q->Count > 0)
        {
            var last = q->Items + (nuint)(q->Count - 1) * (nuint)q->Stride;
            if (*(int*)last == entity)
            {
                var total = Unsafe.ReadUnaligned<T>(last + 4);
                default(TFold).Fold(ref total, in value);
                CopyValue(last + 4, (byte*)&total, sizeof(T));
                return;
            }
        }
        Send(kind, entity, &value);
    }

    internal void Send(int kind, int entity, void* value)
    {
        if ((uint)entity >= (uint)_players.EntityCapacity) throw new ArgumentOutOfRangeException(nameof(entity));
        var q = _queues + kind;
        Reserve(ref q->Items, ref q->Capacity, q->Count + 1, q->Count * q->Stride, 16, null, q->Stride);
        var at = q->Items + (nuint)q->Count * (nuint)q->Stride;
        *(int*)at = entity;
        CopyValue(at + 4, (byte*)value, _valueBytes[kind]);
        q->Count++;
    }

    public KindTable* Table(int kind) => (uint)kind < (uint)_kindCount && (_reachable >> kind & 1) != 0 ? _tables[kind] : null;

    public KindScore Score => _score;

    public KindValues* SpanValues<TFill>(int kind, int part, ref TFill fill) where TFill : struct, IKindFill
    {
        if ((uint)kind >= (uint)_kindCount || !SpanValuesEnabled) return null;
        var v = _values + kind;
        var ptr = Volatile.Read(ref *(nint*)&v->Data);
        if (ptr == default)
            lock (_joinGate)
            {
                if (v->Data == null) BuildSpans(ref fill);
                ptr = (nint)v->Data;
            }
        return ptr != default && v->Part == part ? v : null;
    }

    void BuildSpans<T>(ref T fill) where T : struct, IKindFill
    {
        var views = stackalloc KindValues[64];
        new Span<KindValues>(views, 64).Clear();
        var row = Zeroed<int>(Math.Max(1, _score.TimelineCount));
        byte* data = null;
        try
        {
            var b = KindBuild.Of(in _score, _tls, views, row, false, ref fill, true);
            if (b.Kinds == 0) return;
            if (_kindCount < 64 && b.Kinds >> _kindCount != 0) throw new InvalidOperationException("Tl: kind out of range.");
            for (var kinds = b.Kinds; kinds != 0; kinds &= kinds - 1)
                if (_values[Tz(kinds)].Data != null) throw new InvalidOperationException("Tl: overlapping span table.");
            var half = (nuint)b.Rows * (nuint)b.Stride;
            data = (byte*)Zeroed(half * (b.Split ? 2u : 1u));
            b.Fill(data, ref fill);
            for (var r = 0; b.Split && r < b.Rows; r++) *(uint*)(data + half + (nuint)r * (nuint)b.Stride) = *(uint*)(data + (nuint)r * (nuint)b.Stride);
            for (var kinds = b.Kinds; kinds != 0; kinds &= kinds - 1)
            {
                var k = Tz(kinds);
                views[k].Data = null;
                _values[k] = views[k];
                Volatile.Write(ref *(nint*)&_values[k].Data, (nint)data);
            }
            row = null;
            data = null;
            _denseEpoch++;
        }
        finally { Free4(row, data); }
    }

    public long SpanValueBytes(int kind) => (uint)kind < (uint)_kindCount && _values[kind].Data != null ? _values[kind].Bytes : 0;

    public KindPulseValues* PulseValues<T, TEval>(int kind, int part, ref TEval eval)
        where T : unmanaged where TEval : struct, IKindSpanValues<T>
        => PulseValues<T, TEval>(kind, part, ref eval, false);

    public KindPulseValues* DispatchPulseValues<T, TEval>(int kind, int part, ref TEval eval)
        where T : unmanaged where TEval : struct, IKindSpanValues<T>
        => PulseValues<T, TEval>(kind, part, ref eval, true);

    KindPulseValues* PulseValues<T, TEval>(int kind, int part, ref TEval eval, bool dispatch)
        where T : unmanaged where TEval : struct, IKindSpanValues<T>
    {
        if ((uint)kind >= (uint)_kindCount) return null;
        var capture = Captured(kind);
        if (capture != null && (!dispatch || (_parts[kind] is { } parts
            ? (uint)part >= (uint)parts.Count || parts[part] != 0 : capture->Part != part))) return null;
        var v = _pulseValues + kind;
        var ptr = Volatile.Read(ref *(nint*)&v->Data);
        if (ptr == default && Volatile.Read(ref v->Cells) >= 0)
        {
            lock (_joinGate)
            {
                if (v->Data == null && v->Cells >= 0)
                {
                    if (PulseHitsEnabled && _routes[kind] != null && RowsAreEntities(kind) && !_feeding.Contains(_kindNames[kind]))
                    {
                        var steps = new Steps { Store = this };
                        var built = KindPulseValues.Build<T, TEval, Steps>(in _t, kind, part, _routes[kind], ref eval, ref steps);
                        var data = built.Data;
                        built.Data = null;
                        *v = built;
                        Volatile.Write(ref *(nint*)&v->Data, (nint)data);
                        _tablePulses |= 1ul << kind;
                    }
                    else Volatile.Write(ref v->Cells, -1);
                }
                ptr = (nint)v->Data;
            }
        }
        return capture != null ? capture : ptr != default && v->Part == part && (!dispatch || (_tickTablePulses >> kind & 1) != 0) ? v : null;
    }

    public KindPulseBuffer* PulseHitsOf(int kind) => (uint)kind < (uint)_kindCount ? _pulseHits + kind : null;

    public void ClearPulseHits(int kind, int limit)
    {
        var buf = PulseHitsOf(kind);
        if (buf == null) return;
        var first = limit < _players.EntityCapacity ? buf->LowerBound(limit) : buf->Count;
        var kept = buf->Count - first;
        if (kept != 0) Copy(buf->Items + first, buf->Items, kept);
        if (kept == 0 && buf->Capacity > Math.Max(4096, buf->Count * 8)) buf->Free();
        buf->Count = kept;
        if (_capturedPulseMask != 0 && kept == 0) _capturedPulseMask &= ~(1ul << kind);
    }

    public long PulseValueBytes(int kind) => (uint)kind < (uint)_kindCount && (_tablePulses >> kind & 1) != 0 && _pulseValues[kind].Data != null ? _pulseValues[kind].Bytes : 0;

    public bool HasSamples => _sampled;

    public ulong* Playing => _players.PlayingBits;

    public int SamplesOf(int entity) => _sampled ? _crossings.Get((uint)entity + 1).Count : 0;

    [EditorBrowsable(EditorBrowsableState.Never)]
    public KindCrossing* CrossingsOf(int entity) => _crossings.Get((uint)entity + 1).Items;

    public ulong* ListedOf(int kind) => _listed[kind];

    public bool RowsAreEntities(int kind) => _tables[kind] != null && _tables[kind]->Rows == _players.EntityCapacity;

    public static int TrailingZeros(ulong value) => Tz(value);

    struct Steps : IKindSteps
    {
        public KindStore Store;

        public LibraryStep* StepOf(ushort timeline, int window, ushort tick) => Store.StepOf(timeline, window, tick);
    }

    public LibraryStep* StepOf(ushort timeline, int window, ushort tick)
    {
        var t = timeline - 1;
        if (!HasWindow(t, window)) return null;
        var w = _windows[_windowBase[t] + window];
        var arr = w.Steps;
        if (arr == null) return null;
        if (w.StageCount == 1) return arr[0];
        var tl = _tls + t;
        var stage = LibraryViewReader.StageAt(tl, tick);
        if (stage == null) return null;
        var s = (int)(stage - tl->Stages) - w.FirstStage;
        return (uint)s < (uint)w.StageCount ? arr[s] : null;
    }

    bool HasWindow(int t, int w) => (uint)t < (uint)_timelineCount && (uint)w < (uint)(_windowBase[t + 1] - _windowBase[t]);

    public uint MarkerOf(ushort timeline, int window) => HasWindow(timeline - 1, window)
        ? _sec.Windows(_sec.Timelines + timeline - 1)[window].Pair : uint.MaxValue;

    public ushort* Join(string kind, int valueBytes, string signature, int key, out int part)
    {
        lock (_joinGate)
        {
            part = 0;
            if (_joined.TryGetValue((kind, key), out var cached))
            {
                part = cached.Part;
                return (ushort*)cached.Routes;
            }
            var k = IndexOf(kind);
            if (k < 0) return null;
            if (_valueBytes[k] != valueBytes) throw new InvalidOperationException($"Kind '{kind}' is {valueBytes} bytes in code but {_valueBytes[k]} in the loaded library; rebake the library with tl.");
            var library = new List<string>();
            var ordinals = new List<int>();
            for (var f = 0; f < _sec.FeederCount; f++)
            {
                if (_sec.Feeders[f].Kind != k) continue;
                library.Add(_sec.Text(_sec.Feeders[f].ConsumerOffset, _sec.Feeders[f].ConsumerLength) + "." + _sec.Text(_sec.Feeders[f].MethodOffset, _sec.Feeders[f].MethodLength) + ":" + _sec.Feeders[f].Trigger);
                ordinals.Add(_sec.Feeders[f].Ordinal);
            }
            var group = _sec.Kinds[k].GroupNameLength != 0 ? "@" + _sec.GroupOf(k) : null;
            var lines = signature.Length == 0 ? new List<string>() : new List<string>(signature.Split('\n'));
            var routes = _routes[k];
            if (routes == null)
            {
                routes = Zeroed<ushort>(256);
                for (var i = 0; i < 256; i++) routes[i] = 0xFFFF;
                _routes[k] = routes;
            }
            var parts = _parts[k] ??= new List<int>();
            var differs = group != null && (lines.Count == 0 || lines[0] != group);
            if (group != null && !differs) lines.RemoveAt(0);
            var at = new int[lines.Count];
            for (var i = 0; i < lines.Count && !differs; i++)
            {
                at[i] = library.IndexOf(lines[i]);
                differs = at[i] < 0 || routes[ordinals[at[i]]] != 0xFFFF;
            }
            if (differs || key == 0 && parts.Count == 0 && lines.Count != library.Count && !_feeding.Contains(kind))
            {
                var have = (group == null ? "" : group + " ") + string.Join(" ", library);
                throw new InvalidOperationException($"Kind '{kind}' feeders in the loaded library differ from the compiled game; rebake the library with tl.\nlibrary: {have}\ncode:    {signature.Replace('\n', ' ')}");
            }
            part = parts.Count;
            parts.Add(key);
            for (var i = 0; i < lines.Count; i++) routes[ordinals[at[i]]] = (ushort)((part << 8) | i);
            if (key != 0) { _feeding.Add(kind); _tablePulses &= ~(1ul << k); }
            _denseEpoch++;
            _joined[(kind, key)] = ((nint)routes, part);
            return routes;
        }
    }

    internal int RowOf(int entity, int kind)
    {
        var mask = _mask[entity];
        if ((mask & (1ul << kind)) == 0) return -1;
        return _rows[_offset[entity] + Pop(mask & ((1ul << kind) - 1))];
    }

    internal void ValidateStart(int entity, ushort timeline)
    {
        if (Unreachable(entity, timeline) is { } bad) throw bad;
    }

    internal bool Reaches(int entity, ushort timeline) => (_closure[timeline - 1] & ~_mask[entity]) == 0;

    internal ArgumentException? Unreachable(int entity, ushort timeline)
    {
        var missing = _closure[timeline - 1] & ~_mask[entity];
        return missing == 0 ? null : new ArgumentException($"Entity {entity} cannot reach kind '{_kindNames[Tz(missing)]}' fed by timeline {timeline} or its next chain; add the kind to the entity's reach.");
    }

    internal void Purge(int entity, int slot) => _kindRows.Purge(entity, (byte)slot);

    KindCrossing* ReserveCrossings(int entity, ushort length)
    {
        ref var row = ref _crossings.GetOrAdd((uint)entity + 1);
        if (row.Capacity >= length) return row.Items;
        var previous = row;
        var capacity = 1;
        while (capacity < length) capacity *= 2;
        if (_crossingPool == null) _crossingPool = Zeroed<KindCrossingRow>(13);
        ref var pooled = ref _crossingPool[Tz((uint)capacity)];
        row.Items = pooled.Items == null ? Zeroed<KindCrossing>(capacity) : pooled.Items;
        row.Capacity = (ushort)capacity;
        pooled = default;
        Copy(previous.Items, row.Items, previous.Count);
        ReturnCrossings(previous);
        return row.Items;
    }

    void ReturnCrossings(KindCrossingRow row)
    {
        if (row.Items == null) return;
        if (_crossingPool != null && (row.Capacity & (row.Capacity - 1)) == 0)
        {
            ref var pooled = ref _crossingPool[Tz(row.Capacity)];
            if (pooled.Items == null) { pooled = row; return; }
        }
        AlignedFree(row.Items);
    }

    internal void ResetEntity(int entity)
    {
        var key = (uint)entity + 1;
        ReturnCrossings(_crossings.Get(key));
        _crossings.Remove(key);
        var w = entity >> 6;
        var b = ~(1ul << (entity & 63));
        if (_closedEntity != null) _closedEntity[w] &= b;
        for (var k = 0; k < _kindCount; k++)
        {
            if (_pulseHits != null && _pulseHits[k].Count > 0) StripPulseHits(k, entity);
            var row = RowOf(entity, k);
            if (row >= 0 && _tables[k] != null)
            {
                _tables[k]->Clear(row);
                _listed[k][row >> 6] &= ~(1ul << (row & 63));
            }
            var q = _queues + k;
            var kept = 0;
            for (var n = 0; n < q->Count; n++)
            {
                var at = q->Items + (nuint)n * (nuint)q->Stride;
                if (*(int*)at == entity) continue;
                if (kept != n) Copy(at, q->Items + (nuint)kept * (nuint)q->Stride, q->Stride);
                kept++;
            }
            q->Count = kept;
        }
    }

    void StripPulseHits(int kind, int entity, int slot = -1)
    {
        var buf = _pulseHits + kind;
        var kept = 0;
        var items = buf->Items;
        var count = buf->Count;
        for (var i = 0; i < count; i++)
        {
            if (items[i].Entity == entity && (slot < 0 || items[i].Slot == slot)) continue;
            if (kept != i) items[kept] = items[i];
            kept++;
        }
        buf->Count = kept;
        if (_capturedPulseMask != 0 && kept == 0) _capturedPulseMask &= ~(1ul << kind);
    }

    internal void Close(int entity, int slot, ref Playback playback, bool forward)
    {
        _players.SetPlaying(entity, true);
        if (_closedEntity != null) { _closedEntity[entity >> 6] |= 1ul << (entity & 63); _hasClosed = true; }
        KindRules.Close(in _t, ref _kindRows, entity, ref playback, slot, forward ? 1 : -1);
    }

    internal struct Rows : IKindRows
    {
        public KindStore Store;

        public KindEntry* Append(int entity, LibraryFeeder* feeder, KindProvenance provenance)
        {
            var kind = feeder->Kind;
            var table = Store._tables[kind];
            var row = Store.RowOf(entity, kind);
            if (table == null || row < 0 || !table->IsEnabled(row)) return null;
            Store._slowPulseMask |= 1ul << kind;
            var entry = table->Append(row);
            entry->Feeder = feeder->Ordinal;
            entry->Owner = 0;
            table->SetProvenance(row, table->Length[row] - 1, provenance);
            if (table->Grouped) *(ushort*)((byte*)entry + KindEntry.Bytes) = (ushort)kind;
            return entry;
        }

        public void Sampled(int entity, ushort samples)
        {
            if (samples == 0) return;
            Store._crossings.GetOrAdd((uint)entity + 1).Count = samples;
            Store._sampled = true;
        }

        public void ClearSlot(int row, int slot) => Store._players.ClearSlot(row, slot);

        public MotionHistory HistoryOf(int entity, int slot)
        {
            var history = Store._players.HistoryOf(entity, slot);
            var id = history.Predecessor;
            return id == 0 || id <= Store._timelineCount && Store.Reaches(entity, id) ? history : default;
        }

        public void SetHistory(int entity, int slot, in MotionHistory history) => Store._players.SetHistory(entity, slot, history);

        public void Purge(int entity, byte slot)
        {
            for (var kinds = Store._mask[entity]; kinds != 0; kinds &= kinds - 1)
            {
                var kind = Tz(kinds);
                var row = Store.RowOf(entity, kind);
                if (Store._pulseHits != null) Store.StripPulseHits(kind, entity, slot);
                Store._tables[kind]->Purge(row, slot, 0);
            }
            var key = (uint)entity + 1;
            if (Store.SamplesOf(entity) == 0) return;
            ref var samples = ref Store._crossings.GetOrAdd(key);
            ushort kept = 0;
            for (var i = 0; i < samples.Count; i++)
                if (samples.Items[i].Slot != slot) samples.Items[kept++] = samples.Items[i];
            samples.Count = kept;
        }

        public KindCrossing* ReserveCrossings(int entity, ushort length) => Store.ReserveCrossings(entity, length);
    }

    internal long Shape => (long)_generation << 8 | (uint)_kindCount;
    internal void MatchRows(PlaybackImage m) => m.Same(_mask, _players.EntityCapacity);

    internal void Image(PlaybackImage m)
    {
        var install = m.Installing;
        if (install)
        {
            ClearSamples();
            for (var k = 0; k < _kindCount; k++) _pulseHits[k].Count = 0;
            _capturedPulseMask = 0;
        }
        var sampled = m.Of(_sampled);
        if (sampled)
            for (var i = 0; i < _players.EntityCapacity; i++)
            {
                var count = m.Of((ushort)SamplesOf(i));
                if (count == 0) continue;
                var crossings = m.Saving ? CrossingsOf(i) : ReserveCrossings(i, count);
                m.Io(crossings, (long)count * sizeof(KindCrossing));
                if (install) _crossings.GetOrAdd((uint)i + 1).Count = count;
            }
        m.Io(_closedEntity, _players.PlayingWords * 8L);
        m.Io(ref _hasClosed);
        m.Io(ref _slowPulseMask);
        var dropped = m.Of(DroppedPulses);
        for (var k = 0; k < _kindCount; k++)
        {
            var t = _tables[k];
            if (t != null && _owner[k] == k) t->Image(m);
            m.Io(_listed[k], t == null ? 8 : t->Words * 8L);
            var q = _queues + k;
            var n = m.Of(q->Count);
            Reserve(ref q->Items, ref q->Capacity, n, 0, 16, m, q->Stride);
            m.Io(q->Items, (long)n * q->Stride);
            if (install) q->Count = n;
        }
        ImagePendingPulses(m, m.Saving ? PendingPulseMask() : 0);
        if (install)
        {
            _sampled = sampled;
            _t.FastPulseMask = _tickTablePulses = _tablePulses;
            DroppedPulses = dropped;
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    readonly struct PulseFiring(ushort timeline, ushort tick, sbyte direction)
    {
        internal readonly ushort Timeline = timeline, Tick = tick;
        internal readonly sbyte Direction = direction;
    }

    static PulseFiring* Firings(KindPulseValues* capture) => (PulseFiring*)(capture->Start + capture->Cells + 1);

    KindPulseValues* Captured(int kind) => (_capturedPulseMask >> kind & 1) != 0 ? _capturedPulses + kind : null;

    PulseFiring Firing(KindPulseValues* capture, int cell)
    {
        if (capture != null) return Firings(capture)[cell];
        var tick = cell >> 1;
        int lo = 0, hi = _timelineCount;
        while (lo + 1 < hi)
        {
            var mid = (int)(((uint)lo + (uint)hi) >> 1);
            if ((_pulseBase[mid] & int.MaxValue) <= tick) lo = mid;
            else hi = mid;
        }
        return new((ushort)(lo + 1), (ushort)(tick - _pulseBase[lo]), (sbyte)(1 - 2 * (cell & 1)));
    }

    void ImagePulseHits(PlaybackImage m, int kind, int count, int stride)
    {
        if (m.Saving)
        {
            var hits = _pulseHits[kind].Items;
            var captured = Captured(kind);
            var values = captured != null ? captured : _pulseValues + kind;
            var total = 0;
            for (var i = 0; i < count; i++)
                total = checked(total + (values->Start[hits[i].Cell + 1] - values->Start[hits[i].Cell]));
            m.Of(values->Part);
            m.Of(total);
            for (var i = 0; i < count; i++)
            {
                var hit = hits[i];
                var cell = hit.Cell;
                m.Of(hit.Entity);
                m.Of(hit.Slot);
                m.Of(Firing(captured, cell));
                var start = values->Start[cell];
                var length = values->Start[cell + 1] - start;
                m.Of(length);
                m.Io(values->Data + (nuint)start * (nuint)stride, (long)length * stride);
            }
            return;
        }

        var part = m.Of(0);
        var valueCount = m.Of(0);
        if (count <= 0 || valueCount < 0) PlaybackImage.Mismatch();
        if (kind < 0)
        {
            m.Read((long)count * (2 * sizeof(int) + sizeof(byte) + sizeof(PulseFiring)) + (long)valueCount * stride);
            if (m.Installing) DroppedPulses += valueCount;
            return;
        }
        if (_capturedPulses == null) _capturedPulses = Zeroed<KindPulseValues>(_kindCount);
        var capture = _capturedPulses + kind;
        var buffer = _pulseHits + kind;
        Reserve(ref buffer->Items, ref buffer->Capacity, count, 0, 64, m);
        var offset = ((long)count * (sizeof(int) + sizeof(PulseFiring)) + sizeof(int) + 63) & ~63L;
        var bytes = offset + (long)valueCount * stride;
        var install = m.Installing;
        if (capture->Bytes < bytes)
        {
            var start = (int*)m.Acquire((nuint)bytes);
            if (install)
            {
                AlignedFree(capture->Start);
                capture->Start = start;
                capture->Bytes = bytes;
            }
        }
        if (install)
        {
            capture->Cells = count;
            capture->Data = (byte*)capture->Start + offset;
            capture->Stride = stride;
            capture->Part = part;
            capture->Start[0] = 0;
            buffer->Count = count;
            _capturedPulseMask |= 1ul << kind;
        }
        var at = 0;
        for (var i = 0; i < count; i++)
        {
            var entity = m.Of(0);
            var slot = m.Of((byte)0);
            var firing = m.Of(default(PulseFiring));
            var length = m.Of(0);
            if (length < 0 || length > valueCount - at) PlaybackImage.Mismatch();
            m.Io(install ? capture->Data + (long)at * stride : null, (long)length * stride);
            at += length;
            if (install)
            {
                Firings(capture)[i] = firing;
                buffer->Items[i] = new() { Entity = entity, Cell = i, Slot = slot };
                capture->Start[i + 1] = at;
            }
        }
        if (at != valueCount) PlaybackImage.Mismatch();
    }

    ulong PendingPulseMask()
    {
        ulong pending = 0;
        for (var bits = _tickTablePulses | _capturedPulseMask; bits != 0; bits &= bits - 1)
        {
            var kind = Tz(bits);
            if (_pulseHits[kind].Count != 0) pending |= 1ul << kind;
        }
        return pending;
    }

    void ImagePendingPulses(PlaybackImage m, ulong pending, int[]? kinds = null, int[]? sizes = null)
    {
        for (var bits = m.Of(pending); bits != 0; bits &= bits - 1)
        {
            var kind = Tz(bits);
            var count = m.Of(m.Saving ? _pulseHits[kind].Count : 0);
            var stride = (sizes ?? _valueBytes)[kind];
            var next = kinds?[kind] ?? kind;
            ImagePulseHits(m, AcceptsPulse(next, stride) ? next : -1, count, stride);
        }
    }

    bool AcceptsPulse(int kind, int bytes) => kind >= 0 && _valueBytes[kind] == bytes && _pulseModes[kind] != 0;

    public void Sync(TimelineWorld world)
    {
        if (world != _world) throw new InvalidOperationException("Attach a KindStore for this world before running playback.");
        Sync();
    }

    internal void Sync()
    {
        if (_generation != _world.PlaybackEpoch) Rebuild();
    }

    static bool HasActive(KindTable* t)
    {
        if (t == null) return false;
        for (var w = 0; w < t->Words; w++)
            if (t->Active[w] != 0) return true;
        return false;
    }

    void FlushPulseHits(int kind)
    {
        _slowPulseMask |= 1ul << kind;
        var captured = Captured(kind);
        _capturedPulseMask &= ~(1ul << kind);
        var values = captured != null ? captured : _pulseValues + kind;
        var hits = _pulseHits + kind;
        var table = _tables[kind];
        var bytes = _valueBytes[kind];
        var items = hits->Items;
        var starts = values->Start;
        for (var i = 0; i < hits->Count;)
        {
            var entity = items[i].Entity;
            var end = i + 1;
            while (end < hits->Count && items[end].Entity == entity) end++;
            var row = RowOf(entity, kind);
            if (row < 0 || !table->IsEnabled(row)) { i = end; continue; }
            var added = 0;
            for (var h = i; h < end; h++)
                added += starts[items[h].Cell + 1] - starts[items[h].Cell];
            var old = table->Length[row];
            for (var n = 0; n < added; n++) table->Append(row);
            for (var n = old - 1; n >= 0; n--) table->CopyEntry(row, n, n + added);
            var index = 0;
            for (var h = i; h < end; h++)
            {
                var hit = items[h];
                var cell = hit.Cell;
                var firing = Firing(captured, cell);
                for (var n = starts[cell]; n < starts[cell + 1]; n++)
                {
                    var entry = WritePulse(table, table->At(row, index), kind, values->Data + (nuint)n * (nuint)bytes, bytes);
                    entry->Timeline = firing.Timeline;
                    entry->Slot = hit.Slot;
                    entry->Flags |= Ready;
                    table->SetProvenance(row, index++, new KindProvenance(firing.Tick, firing.Direction, 0) { Batch = 1 });
                }
            }
            i = end;
        }
        hits->Count = 0;
    }

    void ClearSamples()
    {
        if (!_sampled) return;
        for (var i = 0; i < _crossings.Capacity; i++) _crossings.Items[i].Value.Count = 0;
        _sampled = false;
    }

    internal void Defer()
    {
        for (var k = 0; k < _kindCount; k++)
            if (_owner[k] == k && HasActive(_tables[k]))
            {
                _slowPulseMask |= 1ul << k;
                _tables[k]->Defer();
            }
    }

    internal void TickPass(bool forward, TlWorkers? workers)
    {
        var words = _players.PlayingWords;
        ClearSamples();
        var h = _players.Params.Header;
        if (_boundKinds != 0 && h != null && h->Bound != 0)
        {
#if TL_CHECKED
            for (var e = 0; e < h->Count; e++)
                if ((h->Words[e >> 6] >> e & 1) != 0 != (h->Layouts[e] != 0)) throw new InvalidOperationException("Tl: set param layouts through ParamTable.SetLayout.");
#endif
            for (int w = 0, n = Math.Min(words, h->Count + 63 >> 6); w < n; w++) _closedEntity[w] |= h->Words[w];
            _hasClosed = true;
        }
        _t.EntryPulse = _hasClosed ? _closedEntity : null;
        ulong fast = _tablePulses, disabled = 0;
        for (var m = fast | _tickTablePulses | _capturedPulseMask; m != 0; m &= m - 1)
        {
            var k = Tz(m);
            if (_tables[k] != null && _tables[k]->Disabled != 0) disabled |= 1ul << k;
            if (_pulseHits[k].Count != 0) { FlushPulseHits(k); fast &= ~(1ul << k); }
            else if ((_slowPulseMask >> k & 1) != 0)
            {
                if (HasActive(_tables[k])) fast &= ~(1ul << k);
                else _slowPulseMask &= ~(1ul << k);
            }
        }
        _tickTablePulses = fast;
        _t.FastPulseMask = fast;
        _t.DisabledPulses = disabled;
        var step = forward ? 1 : -1;
        DenseBegin(step);
        if (_denseReady && workers?.WorkerCount > 1 && words > 1) Lanes(step, words, workers);
        else if (_denseReady) DenseRange(step, 0, words, _pulseHits);
        else if (_players.RawView.SlotsPerEntity <= 4) TickRows<byte>(step, words);
        else TickRows<int>(step, words);
        _players.DenseClock = (ushort)(_players.DenseClock + step);
        _players.Settled = false;
        _denseDir = step;
        if (_hasClosed)
        {
            Clear(_closedEntity, (nuint)words * 8);
            _hasClosed = false;
        }
        _t.EntryPulse = null;
        MergePulses();
    }

    void TickRows<T>(int step, int words)
    {
        var playing = _players.PlayingBits;
        var view = _players.RawView;
        var pulse = default(BufferPulseSink);
        for (var w = 0; w < words; w++)
            for (var bits = playing[w]; bits != 0; bits &= bits - 1)
            {
                var bit = Tz(bits);
                var e = (w << 6) | bit;
                var run = view.RunOf(e);
                var count = view.CountOf(e);
                if (typeof(T) == typeof(byte) && count == 1 && ((byte)run->Flags | run->Rate) == 0 && run->Timeline != 0 &&
                    _pulseBase[run->Timeline - 1] < 0 && PlaybackRules.TryAdvance(ref *run, _tls, _timelineCount, step > 0)) continue;
                if (!KindRules.TickEntity(in _t, run, count, ref _kindRows, e, step, ref pulse)) playing[w] &= ~(1ul << bit);
            }
    }

    void MergePulses()
    {
        for (var k = 0; k < _kindCount; k++)
        {
            var q = _queues + k;
            if (q->Count == 0) continue;
            _slowPulseMask |= 1ul << k;
            var table = _tables[k];
            var count = q->Count;
            q->Count = 0;
            for (var n = 0; n < count; n++)
            {
                var at = q->Items + (nuint)n * (nuint)q->Stride;
                var entity = *(int*)at;
                var row = table == null ? -1 : RowOf(entity, k);
                if (row < 0)
                {
                    DroppedPulses++;
                    continue;
                }
                if (!table->IsEnabled(row)) continue;
                WritePulse(table, table->Append(row), k, at + 4, _valueBytes[k]);
            }
        }
    }

    void Rebuild()
    {
        var clips = _generation >= _world.ClipEpoch;
        if (clips && _sampled)
            for (var k = 0; k < _kindCount; k++)
            {
                var t = _tables[k];
                if (_owner[k] != k || t == null) continue;
                for (var r = 0; r < t->Rows; r++)
                    if (t->IsActive(r) && SamplesOf(t->Entity[r]) != 0) t->Defer(r);
            }
        var pending = PendingPulseMask();
        using var hits = pending == 0 ? null : new PlaybackImage();
        if (hits != null)
        {
            hits.Begin(true);
            ImagePendingPulses(hits, pending);
            hits.End();
        }
        var queues = _queues;
        var tables = _tables;
        var owners = _owner;
        var names = _kindNames;
        var sizes = _valueBytes;
        _queues = null;
        _tables = null;
        try
        {
            Build();
            var kinds = Array.ConvertAll(names, IndexOf);
            if (hits != null)
            {
                hits.Begin(false, true);
                ImagePendingPulses(hits, 0, kinds, sizes);
                hits.End();
                hits.Begin(false);
                ImagePendingPulses(hits, 0, kinds, sizes);
            }
            for (var k = 0; k < names.Length; k++)
            {
                var next = kinds[k];
                if (tables[k] != null) CarryRows(tables[k], k, kinds, sizes, clips);
                if (!AcceptsPulse(next, sizes[k])) DroppedPulses += queues[k].Count;
                else (_queues[next], queues[k]) = (queues[k], default(PulseQueue));
            }
        }
        catch
        {
            _generation = 0;
            throw;
        }
        finally
        {
            FreeTables(tables, owners);
            FreeQueues(queues, names.Length);
        }
    }

    void CarryRows(KindTable* src, int owner, int[] kinds, int[] sizes, bool clips)
    {
        var next = kinds[owner];
        var copy = src->Kind == owner && HasActive(src);
        var disabled = next >= 0 && src->Disabled != 0;
        if (!copy && !disabled) return;
        for (var j = 0; j < src->Rows; j++)
        {
            var e = src->Entity[j];
            if (disabled && !src->IsEnabled(j) && RowOf(e, next) is >= 0 and var map)
                _tables[next]->SetEnabled(map, false);
            if (!copy) continue;
            for (var i = 0; i < src->Length[j]; i++)
            {
                var at = src->At(j, i);
                var flags = at->Flags;
                var id = at->Timeline;
                var cold = id != 0 && (flags & Ready) == 0;
                if ((flags & (Pulse | Span)) != Pulse || cold && !clips) continue;
                var old = src->KindOf(at);
                var k = kinds[old];
                var size = sizes[old];
                if (!AcceptsPulse(k, size) || RowOf(e, k) is not (>= 0 and var r))
                {
                    if (!cold) DroppedPulses++;
                    continue;
                }
                if (cold && (_sec.Windows(_sec.Timelines + id - 1)[at->Step].Flags & 1) != 0) continue;
                var t = _tables[k];
                var dst = WritePulse(t, t->Append(r), k, (byte*)at + src->ValueAt, size);
                *dst = cold ? *at : new() { Timeline = id, Slot = at->Slot };
                dst->Flags = flags & (cold ? ~Deferred : Pulse | Ready);
                if ((flags & HasProvenance) != 0 || id != 0) t->SetProvenance(r, t->Length[r] - 1, src->Provenance(j, i));
                _slowPulseMask |= 1ul << k;
            }
        }
    }

    [MethodImpl(Inline)]
    static KindEntry* WritePulse(KindTable* table, KindEntry* entry, int kind, byte* value, int bytes)
    {
        *entry = new() { Flags = Pulse };
        if (table->Grouped) *(ushort*)((byte*)entry + KindEntry.Bytes) = (ushort)kind;
        CopyValue((byte*)entry + table->ValueAt, value, bytes);
        return entry;
    }

    void Build()
    {
        Release();
        var view = _world._view;
        _generation = _world.PlaybackEpoch;
        _sec = view.Kinds;
        _tls = view.Timelines;
        _timelineCount = view.TimelineCount;
        _kindCount = _sec.IsEmpty ? 0 : _sec.KindCount;
        var kindCap = Math.Max(1, _kindCount);
        _epoch = TimelineWorld.NextPlaybackEpoch();
        _kindNames = new string[_kindCount];
        _valueBytes = new int[_kindCount];
        _pulseModes = new byte[_kindCount];
        _routes = new ushort*[_kindCount];
        _parts = new List<int>?[_kindCount];
        _kindIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var k = 0; k < _kindCount; k++)
        {
            var kind = _sec.Kinds[k];
            _kindIndex[_kindNames[k] = _sec.NameOf(k)] = k;
            _valueBytes[k] = (int)kind.ValueBytes;
            _pulseModes[k] = kind.Accepts == 0 ? (byte)0 : kind.Flags == 0 ? (byte)1 : (byte)2;
        }
        var entities = _players.EntityCapacity;
        _owner = new int[_kindCount];
        var firstOf = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var k = 0; k < _kindCount; k++)
        {
            _owner[k] = k;
            if (_sec.Kinds[k].GroupNameLength == 0) continue;
            var group = _sec.GroupOf(k);
            if (firstOf.TryGetValue(group, out var first)) _owner[k] = first;
            else firstOf[group] = k;
        }
        _mask = Zeroed<ulong>(entities);
        var all = _kindCount == 64 ? ~0ul : (1ul << _kindCount) - 1;
        if (_names == null) for (var e = 0; e < entities; e++) _mask[e] = all;
        else
        {
            var map = new int[_names.Length];
            for (var n = 0; n < map.Length; n++) map[n] = IndexOf(_names[n]);
            for (var e = 0; e < entities; e++)
                for (var n = 0; n < map.Length; n++)
                    if (map[n] >= 0 && (_reach![e] & (1ul << n)) != 0) _mask[e] |= 1ul << map[n];
        }
        _offset = Zeroed<int>(entities);
        var refs = 0;
        _reachable = 0;
        for (var e = 0; e < entities; e++)
        {
            _offset[e] = refs;
            refs += Pop(_mask[e]);
            _reachable |= _mask[e];
        }
        _rows = Zeroed<int>(Math.Max(1, refs));
        _tables = (KindTable**)Zeroed((nuint)kindCap * (nuint)sizeof(nint));
        _queues = Zeroed<PulseQueue>(kindCap);
        for (var o = 0; o < _kindCount; o++)
        {
            ref var row = ref _sec.Kinds[o];
            _queues[o].Stride = 4 + (int)((row.ValueBytes + 3u) & ~3u);
            if (_owner[o] != o) continue;
            var bits = 0ul;
            var largest = 0u;
            for (var k = o; k < _kindCount; k++)
                if (_owner[k] == o)
                {
                    bits |= 1ul << k;
                    largest = Math.Max(largest, _sec.Kinds[k].ValueBytes);
                }
            var count = 0;
            for (var e = 0; e < entities; e++)
                if ((_mask[e] & bits) != 0) count++;
            if (count == 0) continue;
            var members = Zeroed<int>(count);
            var member = 0;
            for (var e = 0; e < entities; e++)
            {
                var found = _mask[e] & bits;
                if (found == 0) continue;
                for (; found != 0; found &= found - 1)
                    _rows[_offset[e] + Pop(_mask[e] & ((1ul << Tz(found)) - 1))] = member;
                members[member++] = e;
            }
            var grouped = row.GroupNameLength != 0;
            var inline = grouped ? row.GroupCapacity : row.Accepts == 0 ? 0 : row.Capacity;
            var stride = (grouped ? KindEntry.GroupBytes : KindEntry.Bytes) + (int)((largest + 3u) & ~3u);
            var table = KindTable.Create(o, new ReadOnlySpan<int>(members, count), (int)inline, stride, grouped);
            AlignedFree(members);
            for (; bits != 0; bits &= bits - 1) _tables[Tz(bits)] = table;
        }
        var tlCap = Math.Max(1, _timelineCount);
        _closure = Zeroed<ulong>(tlCap);
        _spanMeta = Zeroed<uint>(tlCap);
        _pulseBase = Zeroed<int>(tlCap);
        _pairStart = Zeroed<int>(_timelineCount + 2);
        var pairs = new List<uint>();
        var pulseTicks = 0;
        for (var t = 0; t < _timelineCount; t++)
        {
            var at = t;
            for (var hop = 0; hop <= _timelineCount; hop++)
            {
                if (_kindCount != 0) _closure[t] |= _sec.Timelines[at].KindMask;
                if (_tls[at].Next == 0) break;
                at = _tls[at].Next - 1;
            }
            _pairStart[t] = pairs.Count;
            var dur = _tls[t].Duration;
            _spanMeta[t] = dur is > 0 and <= 65536u ? dur | (_tls[t].Loop != 0 ? 0x8000_0000u : 0u) : 0;
            _pulseBase[t] = pulseTicks | int.MinValue;
            if (_kindCount == 0 || _sec.Timelines[t].KindMask == 0) continue;
            var tk = _sec.Timelines + t;
            var events = _sec.Events(tk);
            var set = new SortedSet<uint>();
            var next = pulseTicks;
            foreach (var ev in new ReadOnlySpan<LibraryKindEvent>(events, (int)tk->EventCount))
            {
                if (ev.Op == 0) continue;
                set.Add((uint)ev.Window << 16 | ev.Feeder);
                if (ev.Op >= (byte)KindEventOp.PulseStart) next = pulseTicks + (int)dur;
            }
            if (next != pulseTicks) _pulseBase[t] = pulseTicks;
            pulseTicks = next;
            pairs.AddRange(set);
        }
        _pairStart[_timelineCount] = pairs.Count;
        BuildSteps();
        _boundKinds = BoundKinds();
        _pairs = Zeroed<uint>(Math.Max(1, pairs.Count));
        for (var n = 0; n < pairs.Count; n++) _pairs[n] = pairs[n];
        _pulseBits = Zeroed<byte>(Math.Max(1, pulseTicks));
        _pulseMasks = (ulong*)Zeroed((nuint)Math.Max(1, pulseTicks) * 16);
        for (var t = 0; t < _timelineCount; t++)
        {
            var start = _pulseBase[t];
            if (start < 0) continue;
            var tk = _sec.Timelines + t;
            var events = _sec.Events(tk);
            for (var tick = 0; tick < _tls[t].Duration; tick++)
                for (var d = 0; d < 2; d++)
                {
                    var cell = ((start + tick) << 1) + d;
                    var end = _sec.EventEnd(tk, tick, d);
                    for (var n = _sec.EventStart(tk, tick, d); n < end; n++)
                        if (events[n].Op >= (byte)KindEventOp.PulseStart)
                            _pulseMasks[cell] |= 1ul << _sec.Feeders[events[n].Feeder].Kind;
                    if (_pulseMasks[cell] != 0) _pulseBits[start + tick] |= (byte)(1 << d);
                }
        }
        BuildRows();
        _listed = (ulong**)Zeroed((nuint)kindCap * (nuint)sizeof(nint));
        for (var k = 0; k < _kindCount; k++) _listed[k] = Zeroed<ulong>(_tables[k] == null ? 1 : _tables[k]->Words);
        _values = Zeroed<KindValues>(kindCap);
        _pulseHits = Zeroed<KindPulseBuffer>(kindCap);
        _pulseValues = Zeroed<KindPulseValues>(kindCap);
        var words = _players.PlayingWords;
        _closedEntity = Zeroed<ulong>(words);
        _t = new KindTables
        {
            Timelines = _tls,
            TimelineCount = _timelineCount,
            Sec = _sec,
            KindCount = _kindCount,
            Closure = _closure,
            Pairs = _pairs,
            PairStart = _pairStart,
            SpanMeta = _spanMeta,
            PulseBase = _pulseBase,
            PulseBits = _pulseBits,
            PulseMasks = _pulseMasks,
            PulseHits = _pulseHits,
        };
        var steps = new Steps { Store = this };
        _score = KindScore.Build(in _t, ref steps);
        _t.Tables = _tables;
        _kindRows = new Rows { Store = this };
        if (_players.LibraryEpoch != 0) _world.RebindPlaybacks(_players, this);
        else _world.BindPlaybacks(_players);
    }

    ulong BoundKinds()
    {
        var bound = 0ul;
        for (var f = 0; f < _sec.FeederCount; f++)
            if (_world.Chains(_sec.Feeders[f].SourceKey)) bound |= 1ul << _sec.Feeders[f].Kind;
        return bound;
    }

    public bool FedByParams(int kind) => (uint)kind < (uint)_kindCount && (_boundKinds >> kind & 1) != 0;

    void BuildSteps()
    {
        _windowBase = Zeroed<int>(_timelineCount + 1);
        if (_kindCount == 0) return;
        for (var t = 0; t < _timelineCount; t++)
            _windowBase[t + 1] = _windowBase[t] + (_sec.Timelines[t].KindMask == 0 ? 0 : (int)_sec.Timelines[t].WindowCount);
        _windowTotal = _windowBase[_timelineCount];
        _windows = Zeroed<WindowSteps>(_windowTotal);
        for (var t = 0; t < _timelineCount; t++)
        {
            if (_windowBase[t] == _windowBase[t + 1]) continue;
            var tk = _sec.Timelines + t;
            var tl = _tls + t;
            var windows = _sec.Windows(tk);
            for (var w = 0; w < tk->WindowCount; w++)
            {
                var win = windows[w];
                if ((win.Flags & 1u) != 0) continue;
                var first = LibraryViewReader.StageAt(tl, win.Start);
                var last = LibraryViewReader.StageAt(tl, (ushort)(win.End - 1));
                if (first == null || last < first) continue;
                var count = (int)(last - first + 1);
                var steps = (LibraryStep**)Zeroed((nuint)count * (nuint)sizeof(nint));
                for (var stage = first; stage <= last; stage++)
                {
                    var step = stage->Steps;
                    var end = step + stage->StepCount;
                    while (step < end && (step->TrackIndex != win.Track || step->Pair != win.Pair || step->WindowStart != win.Start || step->WindowEnd != win.End)) step++;
                    if (step < end) steps[stage - first] = step;
                }
                _windows[_windowBase[t] + w] = new WindowSteps(steps, (int)(first - tl->Stages), count);
            }
        }
    }

    static void CopyValue(byte* to, byte* from, int bytes)
    {
        if (bytes == 4) *(int*)to = *(int*)from;
        else if (bytes == 8) *(long*)to = *(long*)from;
        else Buffer.MemoryCopy(from, to, bytes, bytes);
    }

    internal static T* Zeroed<T>(int count) where T : unmanaged => (T*)Zeroed((nuint)count * (nuint)sizeof(T));

    internal static void Reserve<T>(ref T* items, ref int capacity, int needed, int used, int minimum, PlaybackImage? image = null, int stride = 1)
        where T : unmanaged
    {
        if (needed <= capacity) return;
        var size = Math.Max(needed, Math.Max(minimum, capacity * 2));
        var resized = Resize(items, used, size * stride, image);
        if (image?.Reserving == true) return;
        items = resized;
        capacity = size;
    }

    internal static T* Resize<T>(T* items, int used, int count, PlaybackImage? image = null) where T : unmanaged
    {
        var result = image == null ? Zeroed<T>(count) : (T*)image.Acquire((nuint)count * (nuint)sizeof(T));
        if (image?.Reserving == true) return null;
        if (image == null) Copy(items, result, used);
        AlignedFree(items);
        return result;
    }

    internal static void Copy<T>(T* source, T* target, int count) where T : unmanaged
        => new ReadOnlySpan<T>(source, count).CopyTo(new Span<T>(target, count));

    internal static void* Zeroed(nuint bytes)
    {
        var p = AlignedAlloc(bytes == 0 ? 1 : bytes, 64);
        Clear(p, bytes);
        return p;
    }

    void Release()
    {
        UndenseAll();
        ReleaseRows();
        FreeTables(_tables, _owner);
        FreeQueues(_queues, _kindCount);
        if (_windows != null)
            for (var g = 0; g < _windowTotal; g++) AlignedFree(_windows[g].Steps);
        _joined.Clear();
        _feeding.Clear();
        for (var r = 0; r < _routes.Length; r++) AlignedFree(_routes[r]);
        _routes = [];
        _parts = [];
        _score.Free();
        for (var k = 0; k < _kindCount; k++)
        {
            if (_listed != null) AlignedFree(_listed[k]);
            if (_values != null) _values[k].Free();
            if (_pulseHits != null) _pulseHits[k].Free();
            if (_pulseValues != null) _pulseValues[k].Free();
            if (_capturedPulses != null) AlignedFree(_capturedPulses[k].Start);
        }
        Free4(_mask, _offset, _capturedPulses);
        _capturedPulses = null;
        _capturedPulseMask = 0;
        Free4(_rows, _closure, _pairs, _pairStart);
        for (var i = 0; i < _crossings.Capacity; i++) AlignedFree(_crossings.Items[i].Value.Items);
        if (_crossingPool != null)
            for (var i = 0; i < 13; i++) AlignedFree(_crossingPool[i].Items);
        AlignedFree(_crossingPool);
        _crossingPool = null;
        _crossings.Dispose();
        _crossings = default;
        Free4(_windowBase, _windows, _listed);
        _sampled = false;
        Free4(_values, _spanMeta, _pulseBase, _pulseBits);
        Free4(_pulseMasks, _pulseHits, _pulseValues, _closedEntity);
        _pulseBits = null;
        _pulseMasks = _closedEntity = _mask = _closure = null;
        _offset = _rows = _pairStart = _windowBase = _pulseBase = null;
        _pairs = _spanMeta = null;
        _listed = null;
        _tables = null;
        _queues = null;
        _values = null;
        _pulseHits = null;
        _pulseValues = null;
        _windows = null;
        _tablePulses = _tickTablePulses = _slowPulseMask = 0;
        _hasClosed = false;
        _windowTotal = 0;
    }

    static void FreeTables(KindTable** tables, int[] owners)
    {
        if (tables == null) return;
        for (var k = 0; k < owners.Length; k++) if (owners[k] == k) KindTable.Free(tables[k]);
        AlignedFree(tables);
    }

    static void FreeQueues(PulseQueue* queues, int count)
    {
        if (queues == null) return;
        for (var k = 0; k < count; k++) AlignedFree(queues[k].Items);
        AlignedFree(queues);
    }

    internal static void SetBit(ulong* words, int row, bool value)
    {
        var bit = 1ul << row;
        if (value) words[row >> 6] |= bit;
        else words[row >> 6] &= ~bit;
    }

    internal static void Free4(void* a, void* b, void* c = null, void* d = null)
    {
        AlignedFree(a);
        AlignedFree(b);
        AlignedFree(c);
        AlignedFree(d);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Release();
        foreach (var column in _columns.Values) AlignedFree((void*)column);
        _columns.Clear();
        _players.AttachKinds(null);
        GC.SuppressFinalize(this);
    }

    internal static int Pop(ulong v)
    {
#if NET
        return System.Numerics.BitOperations.PopCount(v);
#else
        v -= (v >> 1) & 0x5555555555555555ul;
        v = (v & 0x3333333333333333ul) + ((v >> 2) & 0x3333333333333333ul);
        return (int)((((v + (v >> 4)) & 0x0F0F0F0F0F0F0F0Ful) * 0x0101010101010101ul) >> 56);
#endif
    }

    internal static int Tz(ulong v)
    {
#if NET
        return System.Numerics.BitOperations.TrailingZeroCount(v);
#else
        return Pop((v & (ulong)-(long)v) - 1);
#endif
    }
}
