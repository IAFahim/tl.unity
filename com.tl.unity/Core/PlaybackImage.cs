using System.ComponentModel;

namespace Tl;

public sealed unsafe class PlaybackImage : IDisposable
{
    byte* _data;
    long _capacity, _at;
    List<nint>? _allocations;
    int _allocation;
    internal bool Saving { get; private set; }
    internal bool Reserving { get; private set; }

    internal bool Installing => !Saving && !Reserving;

    public long Length { get; private set; }

    internal void Begin(bool saving, bool reserving = false)
    {
        if (saving) Length = 0;
        else if (Length == 0) throw new InvalidOperationException("The image holds no saved table.");
        Saving = saving;
        Reserving = reserving;
        _at = 0;
        _allocation = 0;
    }

    internal void* Acquire(nuint bytes)
    {
        if (Reserving)
        {
            var allocations = _allocations ??= new();
            allocations.Add(0);
            allocations[^1] = (nint)KindStore.Zeroed(bytes);
            return null;
        }
        var data = _allocations![_allocation];
        _allocations[_allocation++] = 0;
        return (void*)data;
    }

    internal void ReleaseReservations()
    {
        if (_allocations == null) return;
        foreach (var data in _allocations) NativeMemory.AlignedFree((void*)data);
        _allocations.Clear();
    }

    internal byte* Read(long bytes)
    {
        if (bytes < 0 || bytes > Length - _at) Mismatch();
        var data = _data + _at;
        _at += bytes;
        return data;
    }

    internal void Io(void* p, long bytes)
    {
        if (bytes <= 0) return;
        if (!Saving)
        {
            var data = Read(bytes);
            if (!Reserving) Buffer.MemoryCopy(data, p, bytes, bytes);
            return;
        }
        if (_at + bytes > _capacity)
        {
            var capacity = Math.Max(_at + bytes, _capacity * 2);
            var data = (byte*)NativeMemory.AlignedAlloc((nuint)capacity, 64);
            if (_data != null) Buffer.MemoryCopy(_data, data, capacity, _at);
            NativeMemory.AlignedFree(_data);
            _data = data;
            _capacity = capacity;
        }
        Buffer.MemoryCopy(p, _data + _at, bytes, bytes);
        _at += bytes;
    }

    internal T Of<T>(T value) where T : unmanaged
    {
        if (!Saving) return Unsafe.ReadUnaligned<T>(Read(sizeof(T)));
        Io(&value, sizeof(T));
        return value;
    }

    internal void Io<T>(ref T value) where T : unmanaged
    {
        fixed (T* p = &value) Io(p, sizeof(T));
    }

    [MethodImpl(KindStore.Inline)]
    internal ushort RowLength(ushort value)
    {
        if (!Saving || _at + 2 > _capacity) return Of(value);
        var data = _data + _at;
        var bytes = (byte*)&value;
        data[0] = bytes[0];
        data[1] = bytes[1];
        _at += 2;
        return value;
    }

    internal void Same(long value, bool valid = true)
    {
        if (Of(value) != value || !valid) Mismatch();
    }

    internal void Same(ulong* values, int count)
    {
        if (Saving) Io(values, count * 8L);
        else if (!new ReadOnlySpan<ulong>(values, count).SequenceEqual(new ReadOnlySpan<ulong>(Read(count * 8L), count))) Mismatch();
    }

    internal static void Mismatch() => throw new InvalidOperationException("The image version, table shape, or library does not match.");

    internal void End()
    {
        if (Saving) Length = _at;
        else if (Reserving && _at != Length) Mismatch();
    }

    public void Dispose()
    {
        Release();
        GC.SuppressFinalize(this);
    }

    ~PlaybackImage() => Release();

    void Release()
    {
        ReleaseReservations();
        NativeMemory.AlignedFree(_data);
        _data = null;
        _capacity = Length = 0;
    }
}

[EditorBrowsable(EditorBrowsableState.Never)]
[StructLayout(LayoutKind.Explicit, Size = 72)]
public struct MotionHistory
{
    internal const int Depth = 4;
    [FieldOffset(0)] byte _count;
    [FieldOffset(1)] byte _truncated;
    [FieldOffset(4)] public uint Generation;
    [FieldOffset(8)] Record _first;
    [FieldOffset(24)] Record _second;
    [FieldOffset(40)] Record _third;
    [FieldOffset(56)] Record _fourth;

    [StructLayout(LayoutKind.Sequential)]
    struct Record
    {
        internal ulong Wraps;
        internal ushort Timeline, Tick;
    }

    public bool Empty => (_count | _truncated) == 0;
    internal bool AtLimit => _count == 0 && _truncated != 0;
    public ushort Predecessor => _first.Timeline;

    internal void Hand(in Playback slot) => Push(new Record { Timeline = slot.Timeline, Tick = slot.Tick });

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

    internal void Wrap(bool forward)
    {
        if (!forward)
        {
            if (_first.Wraps != 0 && --_first.Wraps == 0) Pop();
        }
        else if (_first.Wraps == 0) Push(new Record { Wraps = 1 });
        else if (_first.Wraps < ulong.MaxValue) _first.Wraps++;
    }

    void Push(Record record)
    {
        _fourth = _third;
        _third = _second;
        _second = _first;
        _first = record;
        if (_count == Depth) _truncated = 1;
        else _count++;
    }

    void Pop()
    {
        _first = _second;
        _second = _third;
        _third = _fourth;
        _fourth = default;
        _count--;
    }

    internal readonly void Hash(ref TlStateHash hash)
    {
        hash.Word(_count | (uint)_truncated << 8);
        Hash(ref hash, _first);
        Hash(ref hash, _second);
        Hash(ref hash, _third);
        Hash(ref hash, _fourth);
    }

    static void Hash(ref TlStateHash hash, Record record)
    {
        hash.Word((uint)record.Tick << 16 | record.Timeline);
        hash.Lane(record.Wraps);
    }
}
