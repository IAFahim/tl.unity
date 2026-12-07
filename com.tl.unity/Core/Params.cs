namespace Tl;

public enum ParamType : byte { Float, Int, Bool }

public struct LibraryParamDecl
{
    public string Name;
    public ParamType Type;
}

public struct LibraryParam
{
    public string Name;
    public byte Track;
    public uint ClipStart;
    public ushort FieldOffset;
    public byte Width;
}

public unsafe struct ParamHeader
{
    public int* Layouts;
    public ulong* Words;
    public int* Values;
    public byte* Slots;
    public int Stride;
    public int ParamCount;
    public int Count;
    public int Bound;
}

public unsafe struct ParamRows
{
    public ParamHeader* Header;

    public int Bound => Header == null ? 0 : Header->Bound;

    public uint Revision(int row) => Header != null && (uint)row < (uint)Header->Count
        ? (uint)Header->Layouts[Header->Count + row] : 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public byte* Copy(byte* clip, byte* into, int size, ushort* binds, int bind, int entity)
    {
        var h = Header;
        if (bind == 0 || h == null || (uint)entity >= (uint)h->Count || h->Layouts[entity] == 0) return clip;
        Buffer.MemoryCopy(clip, into, size, size);
        var slotOfParam = h->Slots + (nint)h->Layouts[entity] * h->ParamCount;
        var values = h->Values + (nint)entity * h->Stride;
        binds += bind;
        for (int i = 0, n = binds[0]; i < n; i++)
        {
            var row = binds + 1 + i * 3;
            if (row[0] >= h->ParamCount || slotOfParam[row[0]] == 0xFF) continue;
            var value = values[slotOfParam[row[0]]];
            var field = into + row[1];
            if (row[2] == 1) *field = (byte)value;
            else if (row[2] == 2) *(short*)field = (short)value;
            else *(int*)field = value;
        }
        return into;
    }
}

public sealed unsafe class ParamTable : IDisposable
{
    ParamHeader* _h;
    int _layoutCount = 1;

    public ParamTable(int paramCount, int slotsPerEntity, int entities)
    {
        if (paramCount < 0 || paramCount > 65535) throw new ArgumentOutOfRangeException(nameof(paramCount));
        if (slotsPerEntity < 1 || slotsPerEntity > 255) throw new ArgumentOutOfRangeException(nameof(slotsPerEntity));
        _h = (ParamHeader*)NativeMemory.AllocZeroed((nuint)sizeof(ParamHeader));
        _h->ParamCount = paramCount;
        _h->Stride = slotsPerEntity;
        _h->Slots = (byte*)NativeMemory.Alloc((nuint)Math.Max(1, paramCount));
        new Span<byte>(_h->Slots, Math.Max(1, paramCount)).Fill(0xFF);
        Resize(entities);
    }

    public ParamRows Rows => new() { Header = _h };

    public int AddLayout(ReadOnlySpan<ushort> paramOfSlot)
    {
        if (paramOfSlot.Length > _h->Stride) throw new ArgumentException("Tl: layout exceeds slots per entity.");
        var count = _h->ParamCount;
        var grown = (byte*)NativeMemory.Alloc((nuint)Math.Max(1, (_layoutCount + 1) * count));
        new Span<byte>(_h->Slots, _layoutCount * count).CopyTo(new Span<byte>(grown, _layoutCount * count));
        var slotOfParam = new Span<byte>(grown + _layoutCount * count, count);
        slotOfParam.Fill(0xFF);
        for (var slot = 0; slot < paramOfSlot.Length; slot++)
        {
            if (paramOfSlot[slot] >= count) { NativeMemory.Free(grown); throw new ArgumentException("Tl: unknown param id " + paramOfSlot[slot]); }
            slotOfParam[paramOfSlot[slot]] = (byte)slot;
        }
        NativeMemory.Free(_h->Slots);
        _h->Slots = grown;
        return _layoutCount++;
    }

    public void SetLayout(int entity, int layout)
    {
        if ((uint)entity >= (uint)_h->Count) throw new ArgumentOutOfRangeException(nameof(entity));
        if ((uint)layout >= (uint)_layoutCount) throw new ArgumentOutOfRangeException(nameof(layout));
        if (_h->Layouts[entity] == layout) return;
        _h->Layouts[_h->Count + entity] = (int)TimelineWorld.NextPlaybackEpoch();
        if ((_h->Layouts[entity] == 0) != (layout == 0)) _h->Bound += layout == 0 ? -1 : 1;
        _h->Layouts[entity] = layout;
        if (layout == 0) _h->Words[entity >> 6] &= ~(1ul << entity);
        else _h->Words[entity >> 6] |= 1ul << entity;
    }

    public int* ValuesOf(int entity) => (uint)entity < (uint)_h->Count ? _h->Values + (nint)entity * _h->Stride : null;

    public void Resize(int entities)
    {
        if (entities < _h->Count) throw new ArgumentOutOfRangeException(nameof(entities));
        var layouts = (int*)NativeMemory.AllocZeroed((nuint)Math.Max(1, entities) * 8);
        var values = (int*)NativeMemory.AllocZeroed((nuint)Math.Max(1, entities) * (nuint)_h->Stride * 4);
        var words = (ulong*)NativeMemory.AllocZeroed((nuint)(entities + 64 >> 6) * 8);
        var old = _h->Count;
        if (old != 0)
        {
            var masks = (old + 63 >> 6) * 8L;
            var slots = (long)old * _h->Stride * 4;
            Buffer.MemoryCopy(_h->Words, words, masks, masks);
            Buffer.MemoryCopy(_h->Layouts, layouts, old * 4L, old * 4L);
            Buffer.MemoryCopy(_h->Layouts + old, layouts + entities, old * 4L, old * 4L);
            Buffer.MemoryCopy(_h->Values, values, slots, slots);
        }
        NativeMemory.Free(_h->Layouts);
        NativeMemory.Free(_h->Values);
        NativeMemory.Free(_h->Words);
        _h->Layouts = layouts;
        _h->Words = words;
        _h->Values = values;
        _h->Count = entities;
    }

    public void Dispose()
    {
        if (_h == null) return;
        NativeMemory.Free(_h->Layouts);
        NativeMemory.Free(_h->Values);
        NativeMemory.Free(_h->Words);
        NativeMemory.Free(_h->Slots);
        NativeMemory.Free(_h);
        _h = null;
    }
}
