using System.ComponentModel;

using static Tl.KindEntryFlags;
using static Tl.KindStore;

namespace Tl;

[Flags]
public enum KindEntryFlags : byte
{
    Span = 1,
    Pulse = 2,
    Synthetic = 4,
    Interrupted = 8,
    Ready = 16,
    Deferred = 32,
    HasProvenance = 64,
}

[StructLayout(LayoutKind.Sequential, Size = 8)]
public struct KindEntry
{
    public ushort Timeline;
    public ushort Step;
    public byte Slot;
    public byte Feeder;
    public KindEntryFlags Flags;
    public byte Owner;
    internal const int Bytes = 8, GroupBytes = 12;
}

[EditorBrowsable(EditorBrowsableState.Never)]
public struct KindProvenance(ushort tick, sbyte direction, byte substep)
{
    public readonly ushort Tick = tick;
    public readonly sbyte Direction = direction;
    public readonly byte Substep = substep;
    public int Batch;
}

[EditorBrowsable(EditorBrowsableState.Never)]
public struct KindBatch(int entries)
{
    int _batch = entries == 0 ? 0 : 1;
    int _next;
    public readonly int Substep => Math.Max(-1, -_batch);

    public bool Includes(KindProvenance value)
    {
        if (_batch <= 0) return value.Batch == 0 && value.Substep == -_batch;
        if (value.Batch > _batch && (_next == 0 || value.Batch < _next)) _next = value.Batch;
        return value.Batch == _batch;
    }

    public void Advance()
    {
        _batch = _batch > 0 ? _next : _batch - 1;
        _next = 0;
    }
}

public unsafe struct KindTable
{
    public int Kind;
    public int ValueAt;
    public bool Grouped;
    public int Rows;
    public int Inline;
    public int Stride;
    public int Words;
    public int* Entity;
    byte* _inline;
    int _rowBytes;
    public ushort* Length;
    public ushort* Deferred;
    public ulong* Spilled;
    byte** _heap;
    KindProvenance** _provenance;
    public ulong* Active;
    public ulong* Enabled;
    internal int Disabled;
    public int MaxLength;
    public int Overflows;

    internal static KindTable* Create(int kind, ReadOnlySpan<int> entities, int inlineCapacity, int entryBytes, bool grouped = false)
    {
        var t = Zeroed<KindTable>(1);
        t->Kind = kind;
        t->Grouped = grouped;
        t->ValueAt = grouped ? KindEntry.GroupBytes : KindEntry.Bytes;
        t->Rows = entities.Length;
        t->Inline = inlineCapacity;
        t->Stride = entryBytes;
        t->Words = (t->Rows + 63) >> 6;
        t->Entity = Zeroed<int>(t->Rows);
        entities.CopyTo(new Span<int>(t->Entity, t->Rows));
        t->_rowBytes = inlineCapacity * (entryBytes + 4);
        t->_inline = (byte*)Zeroed((nuint)t->Rows * (nuint)t->_rowBytes);
        t->Length = Zeroed<ushort>(2 * t->Rows);
        t->Deferred = t->Length + t->Rows;
        t->Spilled = Zeroed<ulong>(t->Words);
        if (inlineCapacity == 0) t->_heap = (byte**)Zeroed((nuint)t->Rows * (nuint)sizeof(nint));
        t->Active = Zeroed<ulong>(t->Words);
        t->Enabled = Zeroed<ulong>(t->Words);
        for (var w = 0; w < t->Words; w++) t->Enabled[w] = ~0ul;
        if ((t->Rows & 63) != 0) t->Enabled[t->Words - 1] = (1ul << (t->Rows & 63)) - 1;
        return t;
    }

    internal static void Free(KindTable* t)
    {
        if (t == null) return;
        for (var r = 0; r < t->Rows; r++)
        {
            if (t->IsSpilled(r)) NativeMemory.AlignedFree(t->HeapOf(r));
            NativeMemory.AlignedFree(t->_provenance == null ? null : t->_provenance[r]);
        }
        Free4(t->Entity, t->_inline, t->Length, t->_heap);
        Free4(t->Active, t->Enabled, t->_provenance, t->Spilled);
        NativeMemory.AlignedFree(t);
    }

    public long StorageBytesPerRow => 6L + _rowBytes;

    public bool IsActive(int row) => (Active[row >> 6] & (1ul << (row & 63))) != 0;

    bool IsSpilled(int row) => (Spilled[row >> 6] & (1ul << (row & 63))) != 0;

    internal bool IsEnabled(int row) => (Enabled[row >> 6] >> row & 1) != 0;

    byte* InlineRow(int row) => _inline + (nuint)row * (nuint)_rowBytes;
    byte* HeapOf(int row) => Inline == 0 ? _heap[row] : *(byte**)InlineRow(row);

    int Capacity(int row) => IsSpilled(row) ? *(int*)HeapOf(row) : Inline;

    public byte* Data(int row)
        => IsSpilled(row) ? HeapOf(row) + 8 : Inline == 0 ? null : InlineRow(row);

    public KindEntry* At(int row, int index) => (KindEntry*)(Data(row) + (nuint)index * (nuint)Stride);

    public KindEntry* Append(int row)
    {
        var length = Length[row];
        if (length == Capacity(row)) Grow(row, length + 1);
        Length[row] = (ushort)(length + 1);
        SetBit(Active, row, true);
        var entry = At(row, length);
        entry->Flags = default;
        return entry;
    }

    uint* Firing(int row) => (uint*)(Data(row) + (nuint)Capacity(row) * (nuint)Stride);

    [EditorBrowsable(EditorBrowsableState.Never)]
    public KindProvenance Provenance(int row, int index)
    {
        var flags = At(row, index)->Flags;
        if ((flags & HasProvenance) == 0) return default;
        if ((flags & KindEntryFlags.Deferred) != 0) return _provenance[row][index + 1];
        var firing = (byte*)(Firing(row) + index);
        return new(*(ushort*)firing, (sbyte)firing[2], firing[3]);
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public void SetProvenance(int row, int index, KindProvenance value)
    {
        var entry = At(row, index);
        var deferred = value.Batch != 0;
        entry->Flags |= HasProvenance;
        if (deferred != ((entry->Flags & KindEntryFlags.Deferred) != 0))
        {
            entry->Flags ^= KindEntryFlags.Deferred;
            Deferred[row] = (ushort)(Deferred[row] + (deferred ? 1 : -1));
        }
        if (deferred) WriteProvenance(row, index, value);
        else Firing(row)[index] = *(uint*)&value;
    }

    void WriteProvenance(int row, int index, KindProvenance value)
        => ReserveProvenance(row, index + 1)[index + 1] = value;

    KindProvenance* ReserveProvenance(int row, int needed, PlaybackImage? image = null)
    {
        if (_provenance == null) _provenance = (KindProvenance**)Zeroed((nuint)Rows * (nuint)sizeof(nint));
        var values = _provenance[row];
        var capacity = values == null ? 0 : *(int*)values;
        if (needed <= capacity) return values;
        var size = Math.Max(needed, Math.Max(4, capacity * 2));
        values = Resize(values, capacity == 0 ? 0 : capacity + 1, size + 1, image);
        if (image?.Reserving == true) return null;
        _provenance[row] = values;
        *(int*)values = size;
        return values;
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public void CopyEntry(int row, int from, int to)
    {
        var entry = At(row, from);
        if ((entry->Flags & KindEntryFlags.Deferred) != 0) WriteProvenance(row, to, _provenance[row][from + 1]);
        else if ((entry->Flags & HasProvenance) != 0) Firing(row)[to] = Firing(row)[from];
        Copy((byte*)entry, (byte*)At(row, to), Stride);
    }

    void Grow(int row, int needed)
    {
        var capacity = Capacity(row);
        if (needed <= capacity) return;
        if (needed > ushort.MaxValue) throw new InvalidOperationException($"kind {Kind} row {row} holds more than 65,535 entries.");
        capacity = Math.Min(Math.Max(needed, Math.Max(4, capacity * 2)), ushort.MaxValue);
        var raw = (byte*)Zeroed(8u + (nuint)capacity * (nuint)(Stride + 4));
        var length = Length[row];
        Copy(Data(row), raw + 8, length * Stride);
        Copy(Firing(row), (uint*)(raw + 8 + (long)capacity * Stride), length);
        *(int*)raw = capacity;
        if (IsSpilled(row)) NativeMemory.AlignedFree(HeapOf(row));
        if (Inline == 0) _heap[row] = raw;
        else *(byte**)InlineRow(row) = raw;
        SetBit(Spilled, row, true);
    }

    internal void Image(PlaybackImage m)
    {
        m.Io(Active, Words * 8L);
        m.Io(Enabled, Words * 8L);
        var install = m.Installing;
        if (install)
        {
            Disabled = Rows;
            for (var w = 0; w < Words; w++) Disabled -= Pop(Enabled[w]);
        }
        var deferred = m.Reserving ? m.Read(Rows * 2L) : null;
        if (!m.Reserving) m.Io(Deferred, Rows * 2L);
        for (var r = 0; r < Rows; r++)
        {
            var n = m.RowLength(Length[r]);
            if (install) Length[r] = n;
            if (n == 0) continue;
            if (m.Reserving) Grow(r, n);
            m.Io(Data(r), (long)n * Stride);
            m.Io(Firing(r), n * 4L);
            if ((m.Reserving ? Unsafe.ReadUnaligned<ushort>(deferred + r * 2L) : Deferred[r]) == 0) continue;
            var count = m.Of(m.Saving ? Math.Min(n, *(int*)_provenance[r]) : 0);
            var row = ReserveProvenance(r, count, m);
            m.Io(row + 1, (long)count * sizeof(KindProvenance));
        }
    }

    internal KindStats Stats()
    {
        int max = 0, spilled = 0;
        for (var w = 0; w < Words; w++) spilled += Pop(Spilled[w]);
        for (var r = 0; r < Rows; r++) max = Math.Max(max, Length[r]);
        return new(Rows, max, spilled, StorageBytesPerRow);
    }

    public ushort KindOf(KindEntry* entry) => Grouped ? *(ushort*)((byte*)entry + KindEntry.Bytes) : (ushort)Kind;

    public void Purge(int row, byte slot, ushort timeline)
    {
        var length = Length[row];
        var data = Data(row);
        var kept = 0;
        for (var i = 0; i < length; i++)
        {
            var entry = (KindEntry*)(data + (nuint)i * (nuint)Stride);
            if (entry->Slot == slot && entry->Timeline != 0 && (timeline == 0 || entry->Timeline == timeline))
            {
                if ((entry->Flags & KindEntryFlags.Deferred) != 0) Deferred[row]--;
                continue;
            }
            if (kept != i) CopyEntry(row, i, kept);
            kept++;
        }
        Length[row] = (ushort)kept;
        if (kept == 0) SetBit(Active, row, false);
    }

    internal void Defer()
    {
        for (var w = 0; w < Words; w++)
            for (var active = Active[w]; active != 0; active &= active - 1)
            {
                var row = (w << 6) + Tz(active);
                var length = Length[row];
                var first = 1;
                if (Deferred[row] != 0)
                    for (var j = 0; j < length; j++)
                        if ((At(row, j)->Flags & KindEntryFlags.Deferred) != 0) first = Math.Max(first, Provenance(row, j).Batch + 1);
                for (var j = 0; j < length; j++)
                {
                    var flags = At(row, j)->Flags;
                    if ((flags & (Pulse | KindEntryFlags.Deferred)) != Pulse) continue;
                    var provenance = Provenance(row, j);
                    provenance.Batch = first + provenance.Substep;
                    SetProvenance(row, j, provenance);
                }
            }
    }

    public void Clear(int row)
    {
        if (Length[row] > 32 && IsSpilled(row))
        {
            NativeMemory.AlignedFree(HeapOf(row));
            if (Inline == 0) _heap[row] = null;
            SetBit(Spilled, row, false);
        }
        Length[row] = Deferred[row] = 0;
        SetBit(Active, row, false);
    }

    public void SetEnabled(int row, bool value)
    {
        if (IsEnabled(row) == value) return;
        SetBit(Enabled, row, value);
        Interlocked.Add(ref Disabled, value ? -1 : 1);
    }
}
