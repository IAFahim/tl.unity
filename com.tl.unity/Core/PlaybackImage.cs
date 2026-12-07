using System.ComponentModel;

namespace Tl;

public sealed unsafe class PlaybackImage : IDisposable
{
    byte* _data;
    long _capacity, _at;
    internal ulong StoreEpoch;
    internal bool Saving;

    public long Length { get; private set; }

    internal void Begin(bool saving)
    {
        if (!saving && Length == 0) throw new InvalidOperationException("The image holds no saved table.");
        Saving = saving;
        _at = 0;
    }

    internal void Io(void* p, long bytes)
    {
        if (bytes <= 0) return;
        if (Saving && _at + bytes > _capacity)
        {
            var capacity = Math.Max(_at + bytes, _capacity * 2);
            var data = (byte*)NativeMemory.AlignedAlloc((nuint)capacity, 64);
            if (_data != null) Buffer.MemoryCopy(_data, data, capacity, _at);
            NativeMemory.AlignedFree(_data);
            _data = data;
            _capacity = capacity;
        }
        if (Saving) Buffer.MemoryCopy(p, _data + _at, bytes, bytes);
        else Buffer.MemoryCopy(_data + _at, p, bytes, bytes);
        _at += bytes;
    }

    internal T Of<T>(T value) where T : unmanaged
    {
        Io(&value, sizeof(T));
        return value;
    }

    internal void Same(long value, bool valid = true)
    {
        if (Of(value) != value || !valid) Mismatch();
    }

    internal void Same(ulong* values, int count)
    {
        if (Saving) Io(values, count * 8L);
        else
        {
            var bytes = count * 8L;
            if (bytes > Length - _at || !new ReadOnlySpan<ulong>(values, count).SequenceEqual(new ReadOnlySpan<ulong>(_data + _at, count))) Mismatch();
            _at += bytes;
        }
    }

    static void Mismatch() => throw new InvalidOperationException("The image was saved from a table of another shape or library.");

    internal void End()
    {
        if (Saving) Length = _at;
    }

    public void Dispose()
    {
        NativeMemory.AlignedFree(_data);
        _data = null;
        _capacity = Length = 0;
        GC.SuppressFinalize(this);
    }

    ~PlaybackImage() => NativeMemory.AlignedFree(_data);
}

[EditorBrowsable(EditorBrowsableState.Never)]
[StructLayout(LayoutKind.Explicit, Size = 112)]
public struct MotionHistory
{
    internal const int Depth = 4;
    [FieldOffset(0)] ulong _mask;
    [FieldOffset(8)] uint _count;
    [FieldOffset(12)] uint _truncated;
    [FieldOffset(36)] public uint Generation;
    [FieldOffset(16)] Record _first;
    [FieldOffset(40)] Record _second;
    [FieldOffset(64)] Record _third;
    [FieldOffset(88)] Record _fourth;
    [FieldOffset(84)] public uint Binding;
    [FieldOffset(108)] public int ParamRow;

    [StructLayout(LayoutKind.Sequential)]
    struct Record
    {
        internal ulong Mask, Wraps;
        internal ushort Timeline, Tick;
    }

    public bool Empty => (_count | _mask | _truncated) == 0;
    internal bool AtLimit => _count == 0 && _truncated != 0;
    public ushort Predecessor => _first.Timeline;
    internal ulong Mask { readonly get => _mask; set => _mask = value; }

    internal void Hand(in Playback slot) => Push(new Record { Timeline = slot.Timeline, Tick = slot.Tick, Mask = _mask });

    internal unsafe bool Return(ref Playback slot, LibraryTimeline* timelines, int count)
    {
        if (_first.Timeline == 0) return false;
        if (_first.Timeline > count || _first.Tick >= timelines[_first.Timeline - 1].Duration)
        {
            this = default;
            return false;
        }
        slot.Timeline = _first.Timeline;
        slot.Tick = _first.Tick;
        Pop();
        return true;
    }

    internal void Wrap(bool forward, ulong count = 1)
    {
        if (!forward)
        {
            if (_first.Wraps == 0) _mask = 0;
            else if (--_first.Wraps == 0) Pop();
            else _mask = _first.Mask;
        }
        else if (_first.Wraps == 0 || _first.Mask != _mask)
            Push(new Record { Mask = _mask, Wraps = count });
        else
        {
            _first.Wraps += Math.Min(count, ulong.MaxValue - _first.Wraps);
            _mask = 0;
        }
    }

    void Push(Record record)
    {
        _fourth = _third;
        _third = _second;
        _second = _first;
        _first = record;
        if (_count == Depth) _truncated = 1;
        else _count++;
        _mask = 0;
    }

    void Pop()
    {
        _mask = _first.Mask;
        _first = _second;
        _second = _third;
        _third = _fourth;
        _fourth = default;
        _count--;
    }

    internal readonly void Hash(ref TlStateHash hash)
    {
        hash.Lane(_mask);
        hash.Word(_count | _truncated << 8);
        Hash(ref hash, _first);
        Hash(ref hash, _second);
        Hash(ref hash, _third);
        Hash(ref hash, _fourth);
    }

    static void Hash(ref TlStateHash hash, Record record)
    {
        hash.Word((uint)record.Tick << 16 | record.Timeline);
        hash.Lane(record.Wraps);
        hash.Lane(record.Mask);
    }
}
