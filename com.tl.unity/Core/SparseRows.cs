namespace Tl;

internal static class SparseRows
{
    internal static ulong Key(int entity, int slot) => ((ulong)(uint)entity << 8 | (uint)slot) + 1;
}

internal unsafe struct SparseRows<T> where T : unmanaged
{
    internal struct Record
    {
        internal ulong Key;
        internal T Value;
    }

    internal Record* Items;
    internal int Capacity;
    int _count;

    static int Find(Record* items, int mask, ulong key)
    {
        var index = (int)(key * 11400714819323198485ul >> 32) & mask;
        while (items[index].Key != 0 && items[index].Key != key) index = (index + 1) & mask;
        return index;
    }

    internal T Get(ulong key) => _count == 0 ? default : Items[Find(Items, Capacity - 1, key)].Value;

    internal ref T GetOrAdd(ulong key)
    {
        if (Capacity != 0)
        {
            ref var existing = ref Items[Find(Items, Capacity - 1, key)];
            if (existing.Key != 0) return ref existing.Value;
        }
        if (_count >= Capacity / 2)
        {
            var capacity = Math.Max(16, Capacity * 2);
            var items = KindStore.Zeroed<Record>(capacity);
            for (var i = 0; i < Capacity; i++)
                if (Items[i].Key != 0) items[Find(items, capacity - 1, Items[i].Key)] = Items[i];
            NativeMemory.AlignedFree(Items);
            Items = items;
            Capacity = capacity;
        }
        ref var item = ref Items[Find(Items, Capacity - 1, key)];
        if (item.Key == 0) { item.Key = key; _count++; }
        return ref item.Value;
    }

    internal void Set(ulong key, T value) => GetOrAdd(key) = value;

    internal void Remove(ulong key)
    {
        if (_count == 0) return;
        var mask = Capacity - 1;
        var index = Find(Items, mask, key);
        if (Items[index].Key == 0) return;
        _count--;
        Items[index] = default;
        for (var next = (index + 1) & mask; Items[next].Key != 0; next = (next + 1) & mask)
        {
            var item = Items[next];
            Items[next] = default;
            Items[Find(Items, mask, item.Key)] = item;
        }
    }

    internal void Image(PlaybackImage image)
    {
        var count = image.Of(_count);
        var capacity = image.Of(Capacity);
        var items = Capacity == capacity ? Items : KindStore.Resize(Items, 0, capacity, image);
        image.Io(items, (long)capacity * sizeof(Record));
        if (image.Installing)
        {
            _count = count;
            Capacity = capacity;
            Items = items;
        }
    }

    internal void Dispose() => NativeMemory.AlignedFree(Items);
}
