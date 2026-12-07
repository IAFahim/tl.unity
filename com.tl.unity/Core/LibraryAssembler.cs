using Bin = System.Buffers.Binary.BinaryPrimitives;
using System.Security.Cryptography;
using System.Text;
using static Tl.LibraryLayout;

namespace Tl;

internal static class LibraryLayout
{
    internal const uint LibraryMagic = 0x42494C54u;
    internal const uint SectionMagic = 0x444E494Bu;
    internal const uint TlbVersionWithHeader = 6u;
    internal const int TlbHeaderBytes = 80;
    internal const int TlbNextAt = 52;
    internal const int TlbChannelAt = 56;
    internal const uint ManifestAt = 64;
    internal const uint ManifestRowBytes = 32;
    internal const int DigestBytes = 32;
    internal const int SectionHeaderBytes = 64;
    internal const int KindRowBytes = 40;
    internal const int FeederRowBytes = 32;
    internal const int KindTimelineRowBytes = 48;
    internal const uint ParamMagic = 0x4D415250u;
    internal const int ParamHead = 16, ParamDecl = 8, ParamRow = 12;
    internal static uint U32(ReadOnlySpan<byte> b, int o = 0) => Bin.ReadUInt32LittleEndian(b.Slice(o));
    internal static void Put(Span<byte> b, int o, uint v) => Bin.WriteUInt32LittleEndian(b.Slice(o), v);
}

public struct LibraryPart
{
    public string Name;
    public byte[] Tlb;
    public byte[]? Kinds;
    public LibraryParam[]? Params;
    public ushort Next;
    public uint[]? Refs;
}

public readonly struct KindOverride(int? inline = null, int? gamePulses = null, int? maxInlineBytes = null)
{
    public readonly int? Inline = inline;
    public readonly int? GamePulses = gamePulses;
    public readonly int? MaxInlineBytes = maxInlineBytes;
}

public struct LibrarySettings
{
    public int ChannelCount;
    public int StackDepth;
    public int MaxInlineBytes;
    public IReadOnlyDictionary<string, KindOverride>? Kinds;
    public IReadOnlyList<LibraryParamDecl>? Params;

    public static LibrarySettings Default => new() { StackDepth = 1, MaxInlineBytes = 64 };
}

public readonly struct KindCapacity(string name, bool group, int worst, int capacity, int entryBytes, string setBy)
{
    public readonly string Name = name;
    public readonly bool Group = group;
    public readonly int Worst = worst;
    public readonly int Capacity = capacity;
    public readonly int EntryBytes = entryBytes;
    public readonly string SetBy = setBy;

}

public static class LibraryAssembler
{
    public static byte[] Assemble(IReadOnlyList<LibraryPart> parts, uint tickRate, LibrarySettings settings)
        => Assemble(parts, tickRate, settings, out _);

    public static byte[] Assemble(IReadOnlyList<LibraryPart> parts, uint tickRate, LibrarySettings settings, out IReadOnlyList<KindCapacity> capacities)
    {
        var tlbs = new byte[parts.Count][];
        for (var i = 0; i < parts.Count; i++)
            tlbs[i] = Patched(parts[i], parts.Count);
        var payloads = Payloads(parts, out var catalog);
        capacities = catalog == null ? [] : Plan(parts, payloads, catalog, settings);
        byte[]? section = null;
        foreach (var payload in payloads)
            if (payload != null && payload.KindMask != 0)
            {
                section = Write(catalog!, payloads, capacities);
                break;
            }
        return Emit(parts, tlbs, tickRate, section, ParamSection(parts, tlbs, settings.Params));
    }

    static byte[]? ParamSection(IReadOnlyList<LibraryPart> parts, byte[][] tlbs, IReadOnlyList<LibraryParamDecl>? declared)
    {
        var rows = new List<((ushort Timeline, byte Track, uint Start, ushort Offset) Key, LibraryParam Binding)>();
        for (var i = 0; i < parts.Count; i++)
        {
            if (parts[i].Params is not { Length: > 0 } bindings) continue;
            TimelineRef.Validate(tlbs[i]);
            foreach (var p in bindings)
            {
                if (TimelineRef.ParameterClipBytes(tlbs[i], p.Track, p.ClipStart) < p.FieldOffset + p.Width)
                    throw new InvalidOperationException($"Tl: timeline '{parts[i].Name}' track {p.Track} tick {p.ClipStart}: param '{p.Name}' must fit a single clip; check the field range and use a distinct start or track.");
                rows.Add((((ushort)(i + 1), p.Track, p.ClipStart, p.FieldOffset), p));
            }
        }
        if (rows.Count == 0) return null;
        var decls = new List<LibraryParamDecl>(declared ?? Array.Empty<LibraryParamDecl>());
        decls.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
        var names = new byte[decls.Count][];
        var nameBytes = 0;
        for (var d = 0; d < decls.Count; d++)
        {
            if (string.IsNullOrEmpty(decls[d].Name) || decls[d].Type > ParamType.Bool || d > 0 && decls[d - 1].Name == decls[d].Name) throw new InvalidOperationException("Tl: param '" + decls[d].Name + "' is unnamed, mistyped or declared twice.");
            names[d] = Encoding.UTF8.GetBytes(decls[d].Name);
            nameBytes += names[d].Length;
        }
        rows.Sort((a, b) => a.Key.CompareTo(b.Key));
        var declAt = ParamHead;
        var entryAt = declAt + decls.Count * ParamDecl;
        var nameAt = entryAt + rows.Count * ParamRow;
        var section = new byte[(nameAt + nameBytes + 7) & ~7];
        var span = section.AsSpan();
        Put(span, 0, ParamMagic);
        Put(span, 4, (uint)decls.Count);
        Put(span, 8, (uint)rows.Count);
        Put(span, 12, (uint)nameBytes);
        var nameCursor = 0;
        for (var d = 0; d < decls.Count; d++)
        {
            var at = declAt + d * ParamDecl;
            Put(span, at, (uint)nameCursor);
            Bin.WriteUInt16LittleEndian(span.Slice(at + 4), (ushort)names[d].Length);
            section[at + 6] = (byte)decls[d].Type;
            names[d].CopyTo(section, nameAt + nameCursor);
            nameCursor += names[d].Length;
        }
        for (var r = 0; r < rows.Count; r++)
        {
            var (key, binding) = rows[r];
            var param = decls.FindIndex(d => d.Name == binding.Name);
            if (param < 0 || !ParamFits(decls[param].Type, binding.Width) || r > 0 && rows[r - 1].Key == key)
                throw new InvalidOperationException($"Tl: timeline '{parts[key.Timeline - 1].Name}' track {key.Track} tick {key.Start}: param '{binding.Name}' is undeclared, does not fit the field, or the field is chained twice.");
            var at = entryAt + r * ParamRow;
            Bin.WriteUInt16LittleEndian(span.Slice(at), key.Timeline);
            section[at + 2] = key.Track;
            section[at + 3] = binding.Width;
            Put(span, at + 4, key.Start);
            Bin.WriteUInt16LittleEndian(span.Slice(at + 8), key.Offset);
            Bin.WriteUInt16LittleEndian(span.Slice(at + 10), (ushort)param);
        }
        return section;
    }

    internal static bool ParamFits(ParamType type, int width) => type switch
    {
        ParamType.Float => width == 4,
        ParamType.Bool => width == 1,
        _ => width == 1 || width == 2 || width == 4,
    };

    public static IReadOnlyList<KindCapacity> Capacities(IReadOnlyList<LibraryPart> parts, LibrarySettings settings)
    {
        var payloads = Payloads(parts, out var catalog);
        return catalog == null ? [] : Plan(parts, payloads, catalog, settings);
    }

    public static uint ChannelOf(ReadOnlySpan<byte> timelineBytes)
        => HasHeader(timelineBytes) ? U32(timelineBytes, TlbChannelAt) : 0u;

    public static uint NextOf(ReadOnlySpan<byte> timelineBytes)
        => HasHeader(timelineBytes) ? U32(timelineBytes, TlbNextAt) : 0u;

    static bool HasHeader(ReadOnlySpan<byte> timelineBytes)
        => timelineBytes.Length >= TlbHeaderBytes && U32(timelineBytes, 4) == TlbVersionWithHeader;

    static byte[] Patched(LibraryPart part, int count)
    {
        if (part.Tlb == null || part.Tlb.Length == 0)
            throw new InvalidOperationException("Tl: timeline '" + part.Name + "' has no TLB bytes.");
        var bytes = part.Tlb;
        var next = part.Next <= count ? part.Next : 0u;
        if (HasHeader(bytes) && U32(bytes, TlbNextAt) is var old && old != 0 && old != next)
            Put(Writable(TlbNextAt), 0, next);
        var refs = part.Refs;
        for (var i = 0; refs != null && i + 1 < refs.Length; i += 2)
        {
            var at = (long)refs[i];
            if (at + 2 > bytes.Length)
                throw new InvalidOperationException("Tl: timeline '" + part.Name + "' has a timeline reference outside its data; rebake it.");
            var value = refs[i + 1] <= count ? (ushort)refs[i + 1] : (ushort)0;
            if (Bin.ReadUInt16LittleEndian(bytes.AsSpan((int)at)) != value)
                Bin.WriteUInt16LittleEndian(Writable((int)at), value);
        }
        return bytes;

        Span<byte> Writable(int at)
        {
            if (bytes == part.Tlb) bytes = (byte[])bytes.Clone();
            return bytes.AsSpan(at);
        }
    }

    static KindPayload?[] Payloads(IReadOnlyList<LibraryPart> parts, out KindPayload? catalog)
    {
        KindPayload?[] payloads = [];
        catalog = null;
        var catalogName = "";
        for (var i = 0; i < parts.Count; i++)
        {
            var payload = KindPayload.Read(parts[i].Kinds, parts[i].Name);
            if (payload == null)
                continue;
            if (catalog == null)
            {
                catalog = payload;
                catalogName = parts[i].Name;
                payloads = new KindPayload?[parts.Count];
            }
            else if (!catalog.SameCatalog(payload))
                throw new InvalidOperationException("Tl: timeline '" + parts[i].Name + "' was baked against different kinds than '" + catalogName + "'; rebake both after the compile.");
            payloads[i] = payload;
        }
        return payloads;
    }

    static KindCapacity[] Plan(IReadOnlyList<LibraryPart> parts, KindPayload?[] payloads, KindPayload catalog, LibrarySettings settings)
    {
        var kinds = catalog.KindCount;
        var overrides = settings.Kinds ?? new Dictionary<string, KindOverride>();
        foreach (var name in overrides.Keys)
        {
            var known = false;
            for (var k = 0; k < kinds && !known; k++)
                known = catalog.KindName(k) == name || catalog.GroupOf(k) == name;
            if (!known)
                throw new InvalidOperationException("Tl: library kinds: '" + name + "' is not a kind or kind group.");
        }
        var channels = new uint[parts.Count];
        var channelCount = Math.Max(0, settings.ChannelCount);
        for (var i = 0; i < parts.Count; i++)
        {
            channels[i] = ChannelOf(parts[i].Tlb);
            channelCount = Math.Max(channelCount, (int)channels[i]);
        }
        var rows = new List<KindCapacity>();
        var worst = new int[kinds];
        for (var k = 0; k < kinds; k++)
        {
            var name = catalog.KindName(k);
            overrides.TryGetValue(name, out var o);
            var gamePulses = o.GamePulses ?? catalog.GamePulses[k];
            var total = 0;
            for (var ch = 1; ch <= channelCount; ch++)
                total += Most(payloads, channels, (uint)ch, k, false);
            total += Most(payloads, channels, 0u, k, false) * settings.StackDepth;
            if (catalog.AcceptsPulses(k))
                total += Most(payloads, channels, uint.MaxValue, k, true) * (channelCount + settings.StackDepth) + gamePulses;
            worst[k] = total;
            var entry = catalog.EntryBytes(k);
            var capacity = o.Inline ?? (catalog.Inline[k] >= 0 ? catalog.Inline[k] : Math.Min(total, (o.MaxInlineBytes ?? settings.MaxInlineBytes) / entry));
            rows.Add(new KindCapacity(name, false, total, capacity, entry, SetBy(parts, payloads, k) ?? (gamePulses > 0 ? "gamePulses" : "-")));
        }
        var groups = new SortedDictionary<string, List<int>>(StringComparer.Ordinal);
        for (var k = 0; k < kinds; k++)
        {
            var group = catalog.GroupOf(k);
            if (group == null)
                continue;
            if (!groups.TryGetValue(group, out var members))
                groups[group] = members = new List<int>();
            members.Add(k);
        }
        foreach (var pair in groups)
        {
            overrides.TryGetValue(pair.Key, out var o);
            var total = 0;
            var largest = 0;
            var names = new List<string>();
            foreach (var k in pair.Value)
            {
                total += worst[k];
                if (catalog.AcceptsPulses(k))
                    largest = Math.Max(largest, catalog.ValueBytes(k));
                names.Add(catalog.KindName(k));
            }
            var entry = 12 + ((largest + 3) & ~3);
            var capacity = o.Inline ?? Math.Min(total, (o.MaxInlineBytes ?? settings.MaxInlineBytes) / entry);
            rows.Add(new KindCapacity(pair.Key, true, total, capacity, entry, string.Join("+", names)));
        }
        return rows.ToArray();
    }

    static string? SetBy(IReadOnlyList<LibraryPart> parts, KindPayload?[] payloads, int kind)
    {
        string? name = null;
        var most = 0;
        for (var i = 0; i < payloads.Length; i++)
        {
            var payload = payloads[i];
            if (payload == null)
                continue;
            var count = payload.MaxSpans[kind] + payload.MaxPulses[kind];
            if (count > most)
            {
                most = count;
                name = parts[i].Name;
            }
        }
        return name;
    }

    static int Most(KindPayload?[] payloads, uint[] channels, uint channel, int kind, bool pulses)
    {
        var most = 0;
        for (var i = 0; i < payloads.Length; i++)
        {
            var payload = payloads[i];
            if (payload == null || channel != uint.MaxValue && channels[i] != channel)
                continue;
            most = Math.Max(most, pulses ? payload.MaxPulses[kind] : payload.MaxSpans[kind]);
        }
        return most;
    }

    static byte[] Write(KindPayload catalog, KindPayload?[] payloads, IReadOnlyList<KindCapacity> capacities)
    {
        var kinds = catalog.KindCount;
        var feeders = catalog.FeederCount;
        var count = payloads.Length;
        var feederTable = SectionHeaderBytes + KindRowBytes * kinds;
        var timelineTable = feederTable + FeederRowBytes * feeders;
        var dataStart = timelineTable + KindTimelineRowBytes * count;
        var dataLength = 0;
        foreach (var payload in payloads)
            if (payload != null && payload.KindMask != 0)
                dataLength += payload.Data.Length;
        var stringsAt = dataStart + dataLength;
        var section = new byte[(stringsAt + catalog.StringsLength + 7) & ~7];
        var span = section.AsSpan();
        Put(span, 0, SectionMagic);
        Put(span, 4, 1u);
        Put(span, 8, (uint)kinds);
        Put(span, 12, (uint)feeders);
        Put(span, 16, (uint)count);
        Put(span, 20, SectionHeaderBytes);
        Put(span, 24, (uint)feederTable);
        Put(span, 28, (uint)timelineTable);
        Put(span, 32, (uint)stringsAt);
        Put(span, 36, (uint)catalog.StringsLength);
        catalog.Catalog.CopyTo(span.Slice(SectionHeaderBytes));
        var groups = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var row in capacities)
            if (row.Group)
                groups[row.Name] = row.Capacity;
        for (var k = 0; k < kinds; k++)
        {
            var row = SectionHeaderBytes + KindRowBytes * k;
            Put(span, row + 16, (uint)capacities[k].Capacity);
            var group = catalog.GroupOf(k);
            Put(span, row + 36, group == null ? 0u : (uint)groups[group]);
        }
        var cursor = dataStart;
        for (var i = 0; i < count; i++)
        {
            var payload = payloads[i];
            if (payload == null || payload.KindMask == 0)
                continue;
            var row = timelineTable + KindTimelineRowBytes * i;
            payload.Section.AsSpan(payload.TimelineRow, KindTimelineRowBytes).CopyTo(span.Slice(row));
            var delta = cursor - payload.DataStart;
            Shift(span, row + 8, delta);
            Shift(span, row + 16, delta);
            Shift(span, row + 20, delta);
            Shift(span, row + 24, delta);
            payload.Data.CopyTo(span.Slice(cursor));
            cursor += payload.Data.Length;
        }
        catalog.Strings.CopyTo(span.Slice(stringsAt));
        return section;
    }

    static void Shift(Span<byte> span, int at, int delta) => Put(span, at, (uint)((int)U32(span, at) + delta));

    static byte[] Emit(IReadOnlyList<LibraryPart> parts, byte[][] tlbs, uint tickRate, byte[]? kindSection, byte[]? paramSection)
    {
        var count = parts.Count;
        Dictionary<byte[], uint>? seen = null;
        var offsets = new uint[count];
        uint strings = 0, blobBytes = 0;
        for (var i = 0; i < count; i++)
        {
            strings += (uint)Encoding.UTF8.GetByteCount(parts[i].Name);
            var tlb = tlbs[i];
            if (i > 0 && (tlb == tlbs[i - 1] || seen == null && tlb.AsSpan().SequenceEqual(tlbs[0])))
            {
                offsets[i] = offsets[i - 1];
                continue;
            }
            if (i > 0)
            {
                seen ??= new(TlbContent.Instance) { [tlbs[0]] = 0 };
                if (seen.TryGetValue(tlb, out offsets[i])) continue;
                seen.Add(tlb, blobBytes);
            }
            offsets[i] = blobBytes;
            blobBytes += (uint)((tlb.Length + 7) & ~7);
        }
        var nameAt = ManifestAt + (uint)count * ManifestRowBytes;
        var blobAt = (nameAt + strings + 7u) & ~7u;
        var kindAt = blobAt + blobBytes;
        var kindLength = (uint)(kindSection?.Length ?? 0);
        var paramLength = (uint)(paramSection?.Length ?? 0);
        var kindEnd = kindAt + kindLength;
        var paramAt = (kindEnd + 7u) & ~7u;
        var end = paramSection == null ? kindEnd : paramAt + paramLength;
        var bytes = new byte[end + DigestBytes];
        var span = bytes.AsSpan();
        Put(span, 0, LibraryMagic);
        Put(span, 4, paramSection != null ? 3u : kindSection == null ? 1u : 2u);
        Put(span, 8, (uint)count);
        Put(span, 12, ManifestAt);
        Put(span, 16, blobAt);
        Put(span, 20, (uint)bytes.Length);
        Put(span, 24, tickRate);
        Put(span, 28, kindSection == null ? 0u : kindAt);
        Put(span, 32, kindLength);
        Put(span, 36, paramSection == null ? 0u : paramAt);
        Put(span, 40, paramLength);
        uint written = 0;
        for (var i = 0; i < count; i++)
        {
            var at = (int)(ManifestAt + (uint)i * ManifestRowBytes);
            Put(span, at, (uint)(i + 1));
            Put(span, at + 4, ChannelOf(tlbs[i]));
            Put(span, at + 8, nameAt);
            var length = (uint)Encoding.UTF8.GetBytes(parts[i].Name.AsSpan(), span.Slice((int)nameAt));
            Put(span, at + 12, length);
            Put(span, at + 16, blobAt + offsets[i]);
            Put(span, at + 20, (uint)tlbs[i].Length);
            nameAt += length;
            if (offsets[i] == written)
            {
                tlbs[i].CopyTo(bytes, (int)(blobAt + written));
                written += (uint)((tlbs[i].Length + 7) & ~7);
            }
        }
        kindSection?.CopyTo(bytes, (int)kindAt);
        paramSection?.CopyTo(bytes, (int)paramAt);
        using (var sha = SHA256.Create())
            sha.ComputeHash(bytes, 0, (int)end).CopyTo(bytes, (int)end);
        return bytes;
    }

    sealed class TlbContent : IEqualityComparer<byte[]>
    {
        internal static readonly TlbContent Instance = new();
        public bool Equals(byte[]? a, byte[]? b) => ReferenceEquals(a, b) || a.AsSpan().SequenceEqual(b);
        public int GetHashCode(byte[] bytes)
        {
            var hash = new HashCode();
#if NET
            hash.AddBytes(bytes);
#else
            foreach (var word in System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(bytes)) hash.Add(word);
            for (var i = bytes.Length & ~3; i < bytes.Length; i++) hash.Add(bytes[i]);
#endif
            return hash.ToHashCode();
        }
    }
}
