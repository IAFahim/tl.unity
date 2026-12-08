using System;
using System.Runtime.InteropServices;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Entities;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Tl.Unity.KindsPure.Tests")]

namespace Tl.Unity
{
    public unsafe struct TimelineSnapshot : IDisposable
    {
        public NativeList<byte> Data;

        public bool IsCreated => Data.IsCreated;

        public int Length => Data.IsCreated ? Data.Length : 0;

        public static TimelineSnapshot Create(Allocator allocator = Allocator.Persistent, int initialCapacity = 4096)
        {
            return new TimelineSnapshot
            {
                Data = new NativeList<byte>(initialCapacity, allocator),
            };
        }

        public void Dispose()
        {
            if (Data.IsCreated)
                Data.Dispose();
            Data = default;
        }
    }

    public unsafe struct TimelineSnapshotter : IDisposable
    {
        private const uint Magic = 0x544C534Eu;
        private const ushort FormatVersion = 6, Version5 = 5, LegacyFormatVersion = 4;
        private const byte FlagZeroSized = 1;
        private const byte FlagEnableable = 2;

        [StructLayout(LayoutKind.Sequential)]
        private struct DenseChunkSnapshot
        {
            public ulong Dense0;
            public ulong Dense1;
            public uint WalkSequence;
            public byte State;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Header
        {
            public uint Magic;
            public ushort Version;
            public ushort KindCount;
            public ushort ColumnCount;
            public ushort EventCount;
            public uint Generation;
            public int EntityCount;
            public byte HasStep;
            public byte Forward;
            public byte HasClock;
            public byte HasKind;
            public ushort Now;
            public int GlideStepDir;
            public int GlideLimit;
            public byte HasDense;
            public sbyte DenseDirection;
            public ushort DenseClock;
            public uint DenseSequence;
            public int IndexKindCount;
        }

        private struct SnapshotType
        {
            public TypeIndex TypeIndex;
            public int ElementSize, LegacyElementSize;
            public byte Flags;

            public bool IsZeroSized => (Flags & FlagZeroSized) != 0;
            public bool IsEnableable => (Flags & FlagEnableable) != 0;
            public bool Valid => TypeIndex != TypeIndex.Null;
        }

        private byte _queriesCreated;
        private byte _schemaBuilt;
        private uint _builtGeneration;
        private EntityQuery _playbacks;
        private EntityQuery _library;
        private EntityQuery _step;
        private EntityQuery _dense;
        private EntityQuery _clock;
        private EntityQuery _closed;
        private NativeList<SnapshotType> _entries;
        private NativeList<SnapshotType> _actives;
        private NativeList<SnapshotType> _enableds;
        private NativeList<SnapshotType> _columns;
        private NativeList<SnapshotType> _events;

        public bool Capture(EntityManager manager, ref TimelineSnapshot into)
        {
            manager.CompleteAllTrackedJobs();
            EnsureSchema(manager);

            if (!into.IsCreated)
                into = TimelineSnapshot.Create(Allocator.Persistent);

            var data = into.Data;
            data.Clear();

            var header = new Header
            {
                Magic = Magic,
                Version = FormatVersion,
                KindCount = (ushort)_entries.Length,
                ColumnCount = (ushort)_columns.Length,
                EventCount = (ushort)_events.Length,
                Generation = _builtGeneration,
            };

            if (!_step.IsEmptyIgnoreFilter)
            {
                header.HasStep = 1;
                header.Forward = _step.GetSingleton<TimelineStep>().Forward ? (byte)1 : (byte)0;
            }

            if (!_clock.IsEmptyIgnoreFilter)
            {
                var clockValue = _clock.GetSingleton<TimelineKindClock>();
                header.HasClock = 1;
                header.Now = clockValue.Now;
                header.GlideStepDir = clockValue.GlideStepDir;
                header.GlideLimit = clockValue.GlideLimit;
            }

            var hasDense = !_dense.IsEmptyIgnoreFilter;
            var dense = default(TimelineDense);
            if (hasDense)
            {
                dense = _dense.GetSingleton<TimelineDense>();
                header.HasDense = 1;
                header.DenseClock = dense.Clock;
                header.DenseDirection = dense.Direction;
                header.DenseSequence = dense.Sequence;
            }

            var kindIndex = default(KindIndex);
            var hasKind = false;
            if (!_library.IsEmptyIgnoreFilter)
            {
                kindIndex = _library.GetSingleton<TimelineLibrary>().Kinds;
                hasKind = kindIndex.KindCount > 0 && kindIndex.HeldBufferKinds != null && kindIndex.SlowCount != null;
                if (hasKind)
                {
                    header.HasKind = 1;
                    header.IndexKindCount = kindIndex.KindCount;
                }
            }

            WriteStruct(ref data, in header);
            if (hasKind)
                WriteKindState(ref data, in kindIndex);

            var entityHandle = manager.GetEntityTypeHandle();
            var playbackHandle = manager.GetBufferTypeHandle<Playback>(true);
            var requestHandle = manager.GetBufferTypeHandle<TimelineRequest>(true);
            var playingHandle = manager.GetComponentTypeHandle<TimelinePlaying>(true);
            var horizonHandle = manager.GetComponentTypeHandle<TimelineHorizon>(true);
            var clockHandle = manager.GetComponentTypeHandle<TimelineClock>(true);
            var dueHandle = manager.GetBufferTypeHandle<PlaybackDue>(true);
            var sideHandle = manager.GetBufferTypeHandle<PlaybackSideState>(true);
            var crossingHandle = manager.GetBufferTypeHandle<PlaybackCrossing>(true);
            var deferredHandle = manager.GetBufferTypeHandle<DeferredKindPulse>(true);
            var denseChunkHandle = manager.GetComponentTypeHandle<TimelineDenseChunk>(true);

            var entityCount = 0;
            using var chunks = _playbacks.ToArchetypeChunkArray(Allocator.Temp);

            for (var c = 0; c < chunks.Length; c++)
            {
                var chunk = chunks[c];
                var entities = chunk.GetNativeArray(entityHandle);
                var playbacks = chunk.GetBufferAccessor(ref playbackHandle);
                var hasDenseChunk = chunk.HasChunkComponent(ref denseChunkHandle);
                var denseChunk = hasDenseChunk ? chunk.GetChunkComponentData(ref denseChunkHandle) : default;
                var hasRequests = chunk.Has(ref requestHandle);
                var requests = hasRequests ? chunk.GetBufferAccessor(ref requestHandle) : default;
                var hasPlaying = chunk.Has(ref playingHandle);
                var playings = hasPlaying ? chunk.GetNativeArray(ref playingHandle) : default;
                var playingBits = hasPlaying ? chunk.GetEnableableBits(ref playingHandle) : default;
                var hasHorizon = chunk.Has(ref horizonHandle);
                var horizons = hasHorizon ? chunk.GetNativeArray(ref horizonHandle) : default;
                var hasClock = chunk.Has(ref clockHandle);
                var clocks = hasClock ? chunk.GetNativeArray(ref clockHandle) : default;
                var hasDue = chunk.Has(ref dueHandle);
                var dues = hasDue ? chunk.GetBufferAccessor(ref dueHandle) : default;

                for (var row = 0; row < chunk.Count; row++)
                {
                    entityCount++;
                    var entity = entities[row];
                    WriteStruct(ref data, in entity);

                    WriteByte(ref data, hasDenseChunk ? (byte)1 : (byte)0);
                    if (hasDenseChunk)
                    {
                        var chunkSnapshot = new DenseChunkSnapshot
                        {
                            Dense0 = denseChunk.Dense0,
                            Dense1 = denseChunk.Dense1,
                            WalkSequence = denseChunk.WalkSequence,
                            State = (byte)(denseChunk.State & unchecked((byte)~TimelineDenseChunk.OrderValid)),
                        };
                        WriteStruct(ref data, in chunkSnapshot);
                    }

                    var pb = playbacks[row];
                    WriteValue(ref data, pb.Length);
                    if (pb.Length > 0)
                        WriteBytes(ref data, pb.GetUnsafeReadOnlyPtr(), pb.Length * sizeof(Playback));

                    if (hasRequests)
                    {
                        WriteByte(ref data, 1);
                        var req = requests[row];
                        WriteValue(ref data, req.Length);
                        if (req.Length > 0)
                            WriteBytes(ref data, req.GetUnsafeReadOnlyPtr(), req.Length * sizeof(TimelineRequest));
                    }
                    else
                    {
                        WriteByte(ref data, 0);
                    }

                    if (hasPlaying)
                    {
                        WriteByte(ref data, 1);
                        WriteByte(ref data, BitAt(playingBits, row) ? (byte)1 : (byte)0);
                        var val = playings[row];
                        WriteStruct(ref data, in val);
                    }
                    else
                    {
                        WriteByte(ref data, 0);
                    }

                    if (hasHorizon)
                    {
                        WriteByte(ref data, 1);
                        var val = horizons[row];
                        WriteStruct(ref data, in val);
                    }
                    else
                    {
                        WriteByte(ref data, 0);
                    }

                    if (hasClock)
                    {
                        WriteByte(ref data, 1);
                        var val = clocks[row];
                        WriteStruct(ref data, in val);
                    }
                    else
                    {
                        WriteByte(ref data, 0);
                    }

                    if (hasDue)
                    {
                        WriteByte(ref data, 1);
                        var due = dues[row];
                        WriteValue(ref data, due.Length);
                        if (due.Length > 0)
                            WriteBytes(ref data, due.GetUnsafeReadOnlyPtr(), due.Length * sizeof(PlaybackDue));
                    }
                    else
                    {
                        WriteByte(ref data, 0);
                    }

                    CaptureOptionalBuffer(in chunk, row, ref sideHandle, ref data);
                    CaptureOptionalBuffer(in chunk, row, ref crossingHandle, ref data);
                    CaptureOptionalBuffer(in chunk, row, ref deferredHandle, ref data);

                    for (var k = 0; k < _entries.Length; k++)
                    {
                        var st = _entries[k];
                        var handle = manager.GetDynamicComponentTypeHandle(ComponentType.ReadOnly(st.TypeIndex));
                        if (!chunk.Has(ref handle))
                        {
                            WriteByte(ref data, 0);
                        }
                        else
                        {
                            WriteByte(ref data, 1);
                            var acc = chunk.GetUntypedBufferAccessor(ref handle);
                            var len = acc.GetBufferLength(row);
                            WriteValue(ref data, len);
                            if (len > 0)
                                WriteBytes(ref data, acc.GetUnsafeReadOnlyPtr(row), len * acc.ElementSize);
                        }
                    }

                    for (var k = 0; k < _actives.Length; k++)
                        CaptureDynamicComponent(manager, in chunk, row, _actives[k], ref data);

                    for (var k = 0; k < _enableds.Length; k++)
                        CaptureDynamicComponent(manager, in chunk, row, _enableds[k], ref data);

                    for (var i = 0; i < _columns.Length; i++)
                        CaptureDynamicComponent(manager, in chunk, row, _columns[i], ref data);

                    for (var i = 0; i < _events.Length; i++)
                    {
                        var st = _events[i];
                        var handle = manager.GetDynamicComponentTypeHandle(ComponentType.ReadOnly(st.TypeIndex));
                        if (!chunk.Has(ref handle))
                        {
                            WriteByte(ref data, 0);
                        }
                        else
                        {
                            WriteByte(ref data, 1);
                            var acc = chunk.GetUntypedBufferAccessor(ref handle);
                            var len = acc.GetBufferLength(row);
                            WriteValue(ref data, len);
                            if (len > 0)
                                WriteBytes(ref data, acc.GetUnsafeReadOnlyPtr(row), len * acc.ElementSize);
                        }
                    }
                }
            }

            ((Header*)data.GetUnsafePtr())->EntityCount = entityCount;
            into.Data = data;
            return true;
        }

        public bool Restore(EntityManager manager, in TimelineSnapshot from)
        {
            if (!from.IsCreated || from.Length < sizeof(Header))
                return false;

            manager.CompleteAllTrackedJobs();
            EnsureSchema(manager);

            var reader = new SnapshotReader((byte*)from.Data.GetUnsafeReadOnlyPtr(), from.Length);
            if (!reader.TryRead(out Header header) || header.Magic != Magic ||
                header.Version is not (FormatVersion or Version5 or LegacyFormatVersion))
                return false;
            if (header.Generation != _builtGeneration)
                return false;
            if (header.KindCount != _entries.Length || header.ColumnCount != _columns.Length || header.EventCount != _events.Length)
                return false;
            if (header.EntityCount < 0 || header.HasStep > 1 || header.Forward > 1 || header.HasClock > 1 || header.HasDense > 1 || header.HasKind > 1)
                return false;
            if ((header.HasStep != 0 && _step.CalculateEntityCount() != 1) ||
                (header.HasClock != 0 && _clock.CalculateEntityCount() != 1) ||
                (header.HasDense != 0 && _dense.CalculateEntityCount() != 1))
                return false;

            var currentDense = header.HasDense != 0 ? _dense.GetSingleton<TimelineDense>() : default;
            var denseSpace = currentDense.Space;
            var index = _library.IsEmptyIgnoreFilter ? default : _library.GetSingleton<TimelineLibrary>().Kinds;
            var kindReader = reader;
            if (header.HasKind != 0 &&
                (index.KindCount <= 0 || index.KindCount != header.IndexKindCount ||
                 index.HeldBufferKinds == null || index.SlowCount == null || index.SpillCount == null || index.HeldSeen == null ||
                 !ReadKindState(ref reader, in index, header.Version, header.HasDense, header.DenseSequence, apply: false)))
                return false;
            if (!ReadEntities(manager, reader, header.EntityCount, header.Version, denseSpace, apply: false))
                return false;

            if (header.HasKind != 0 && !ReadKindState(ref kindReader, in index, header.Version, header.HasDense, header.DenseSequence, apply: true))
                return false;

            if (header.HasStep != 0)
                _step.SetSingleton(new TimelineStep { Forward = header.Forward != 0 });

            if (header.HasClock != 0)
                _clock.SetSingleton(new TimelineKindClock { Now = header.Now, GlideStepDir = header.GlideStepDir, GlideLimit = header.GlideLimit });

            if (header.HasDense != 0)
            {
                _dense.SetSingleton(new TimelineDense
                {
                    Clock = header.DenseClock,
                    Direction = header.DenseDirection,
                    Sequence = header.DenseSequence,
                    Space = denseSpace,
                });
            }

            ClearKindTransients(ref index);

            if (!_closed.IsEmptyIgnoreFilter)
            {
                using var closedEntities = _closed.ToEntityArray(Allocator.Temp);
                for (var i = 0; i < closedEntities.Length; i++)
                    manager.GetBuffer<ClosedPlayback>(closedEntities[i]).Clear();
            }

            return ReadEntities(manager, reader, header.EntityCount, header.Version, denseSpace, apply: true);
        }

        private bool ReadEntities(EntityManager manager, SnapshotReader reader, int entityCount, ushort version, DenseSpace* denseSpace, bool apply)
        {
            var legacy = version == LegacyFormatVersion;
            var denseChunkHandle = manager.GetComponentTypeHandle<TimelineDenseChunk>(!apply);
            var entityHandle = manager.GetEntityTypeHandle();
            var playbackHandle = manager.GetBufferTypeHandle<Playback>(!apply);
            var requestHandle = manager.GetBufferTypeHandle<TimelineRequest>(!apply);
            var playingHandle = manager.GetComponentTypeHandle<TimelinePlaying>(!apply);
            var horizonHandle = manager.GetComponentTypeHandle<TimelineHorizon>(!apply);
            var clockHandle = manager.GetComponentTypeHandle<TimelineClock>(!apply);
            var dueHandle = manager.GetBufferTypeHandle<PlaybackDue>(!apply);
            var sideHandle = manager.GetBufferTypeHandle<PlaybackSideState>(!apply);
            var crossingHandle = manager.GetBufferTypeHandle<PlaybackCrossing>(!apply);
            var deferredHandle = manager.GetBufferTypeHandle<DeferredKindPulse>(!apply);

            var cachedChunk = default(ArchetypeChunk);
            var cachedEntities = default(NativeArray<Entity>);

            for (var e = 0; e < entityCount; e++)
            {
                if (!reader.TryRead(out Entity entity) || entity.Index < 0 || !manager.Exists(entity))
                    return false;

                var chunk = manager.GetChunk(entity);
                if (!chunk.Equals(cachedChunk))
                {
                    cachedChunk = chunk;
                    cachedEntities = chunk.GetNativeArray(entityHandle);
                }

                var row = FindRow(cachedEntities, entity);
                if (row < 0)
                    return false;

                if (!reader.TryReadFlag(out var hasDenseChunk))
                    return false;
                if (hasDenseChunk)
                {
                    if (!chunk.HasChunkComponent(ref denseChunkHandle) || !reader.TryRead(out DenseChunkSnapshot chunkSnapshot))
                        return false;
                    var denseChunk = new TimelineDenseChunk
                    {
                        Dense0 = chunkSnapshot.Dense0,
                        Dense1 = chunkSnapshot.Dense1,
                        WalkSequence = chunkSnapshot.WalkSequence,
                        OrderVersion = 0,
                        State = (byte)(chunkSnapshot.State & unchecked((byte)~TimelineDenseChunk.OrderValid)),
                    };
                    if (denseSpace == null && (denseChunk.Dense0 != 0 || denseChunk.Dense1 != 0))
                        return false;
                    if (apply)
                        chunk.GetChunkComponentDataRW(ref denseChunkHandle) = denseChunk;
                }

                if (!ReadPlayback(in chunk, row, ref playbackHandle, ref reader, denseSpace, apply) ||
                    !ReadOptionalBuffer(in chunk, row, ref requestHandle, ref reader, apply))
                    return false;

                if (!reader.TryReadFlag(out var hasPlaying))
                    return false;
                if (hasPlaying)
                {
                    if (!chunk.Has(ref playingHandle) || !reader.TryReadFlag(out var enabled) || !reader.TryRead(out TimelinePlaying playing))
                        return false;
                    if (apply)
                    {
                        var column = chunk.GetNativeArray(ref playingHandle);
                        column[row] = playing;
                        chunk.SetComponentEnabled(ref playingHandle, row, enabled);
                    }
                }

                if (!ReadOptionalComponent(in chunk, row, ref horizonHandle, ref reader, apply) ||
                    !ReadOptionalComponent(in chunk, row, ref clockHandle, ref reader, apply) ||
                    !ReadOptionalBuffer(in chunk, row, ref dueHandle, ref reader, apply) ||
                    !ReadOptionalBuffer(in chunk, row, ref sideHandle, ref reader, apply) ||
                    !ReadOptionalBuffer(in chunk, row, ref crossingHandle, ref reader, apply) ||
                    !ReadOptionalBuffer(in chunk, row, ref deferredHandle, ref reader, apply))
                    return false;

                for (var k = 0; k < _entries.Length; k++)
                    if (!ReadDynamicBuffer(manager, in chunk, row, _entries[k], ref reader, apply, legacy))
                        return false;
                for (var k = 0; k < _actives.Length; k++)
                    if (!ReadDynamicComponent(manager, in chunk, row, _actives[k], ref reader, apply))
                        return false;
                for (var k = 0; k < _enableds.Length; k++)
                    if (!ReadDynamicComponent(manager, in chunk, row, _enableds[k], ref reader, apply))
                        return false;
                for (var i = 0; i < _columns.Length; i++)
                    if (!ReadDynamicComponent(manager, in chunk, row, _columns[i], ref reader, apply))
                        return false;
                for (var i = 0; i < _events.Length; i++)
                    if (!ReadDynamicBuffer(manager, in chunk, row, _events[i], ref reader, apply))
                        return false;
            }

            return reader.AtEnd;
        }

        private static bool ReadOptionalComponent<T>(in ArchetypeChunk chunk, int row, ref ComponentTypeHandle<T> handle, ref SnapshotReader reader, bool apply)
            where T : unmanaged, IComponentData
        {
            if (!reader.TryReadFlag(out var present))
                return false;
            if (!present)
                return true;
            if (!chunk.Has(ref handle) || !reader.TryRead(out T value))
                return false;
            if (apply)
            {
                var column = chunk.GetNativeArray(ref handle);
                column[row] = value;
            }
            return true;
        }

        private static void CaptureOptionalBuffer<T>(in ArchetypeChunk chunk, int row, ref BufferTypeHandle<T> handle, ref NativeList<byte> data)
            where T : unmanaged, IBufferElementData
        {
            var present = chunk.Has(ref handle);
            WriteByte(ref data, present ? (byte)1 : (byte)0);
            if (!present) return;
            var buffer = chunk.GetBufferAccessor(ref handle)[row];
            WriteValue(ref data, buffer.Length);
            if (buffer.Length != 0) WriteBytes(ref data, buffer.GetUnsafeReadOnlyPtr(), buffer.Length * sizeof(T));
        }

        private static bool ReadOptionalBuffer<T>(in ArchetypeChunk chunk, int row, ref BufferTypeHandle<T> handle, ref SnapshotReader reader, bool apply)
            where T : unmanaged, IBufferElementData
        {
            if (!reader.TryReadFlag(out var present)) return false;
            if (present) return ReadBuffer(in chunk, row, ref handle, ref reader, apply);
            if (apply && chunk.Has(ref handle)) chunk.GetBufferAccessor(ref handle)[row].Clear();
            return true;
        }

        private static bool ReadPlayback(in ArchetypeChunk chunk, int row, ref BufferTypeHandle<Playback> handle, ref SnapshotReader reader, DenseSpace* denseSpace, bool apply)
        {
            if (!chunk.Has(ref handle) || !reader.TryRead(out int count) || !reader.TryTake(count, sizeof(Playback), out var bytes))
                return false;
            if (denseSpace == null && count > 0 && DenseSlots.IsDense((global::Tl.Playback*)bytes, count))
                return false;
            if (apply)
            {
                var buffer = chunk.GetBufferAccessor(ref handle)[row];
                buffer.ResizeUninitialized(count);
                if (count > 0)
                    UnsafeUtility.MemCpy(buffer.GetUnsafePtr(), bytes, (long)count * sizeof(Playback));
            }
            return true;
        }

        private static bool ReadBuffer<T>(in ArchetypeChunk chunk, int row, ref BufferTypeHandle<T> handle, ref SnapshotReader reader, bool apply)
            where T : unmanaged, IBufferElementData
        {
            if (!chunk.Has(ref handle) || !reader.TryRead(out int count) || !reader.TryTake(count, sizeof(T), out var bytes))
                return false;
            if (apply)
            {
                var buffer = chunk.GetBufferAccessor(ref handle)[row];
                buffer.ResizeUninitialized(count);
                if (count > 0)
                    UnsafeUtility.MemCpy(buffer.GetUnsafePtr(), bytes, (long)count * sizeof(T));
            }
            return true;
        }

        public void Dispose()
        {
            if (_queriesCreated == 0)
                return;

            _playbacks.Dispose();
            _library.Dispose();
            _step.Dispose();
            _dense.Dispose();
            _clock.Dispose();
            _closed.Dispose();

            if (_entries.IsCreated) _entries.Dispose();
            if (_actives.IsCreated) _actives.Dispose();
            if (_enableds.IsCreated) _enableds.Dispose();
            if (_columns.IsCreated) _columns.Dispose();
            if (_events.IsCreated) _events.Dispose();

            this = default;
        }

        private void EnsureSchema(EntityManager manager)
        {
            if (_queriesCreated == 0)
            {
                _queriesCreated = 1;
                const EntityQueryOptions every = EntityQueryOptions.IncludeDisabledEntities | EntityQueryOptions.IncludePrefab;
                _playbacks = new EntityQueryBuilder(Allocator.Temp).WithAll<Playback>().WithOptions(every).Build(manager);
                _library = new EntityQueryBuilder(Allocator.Temp).WithAll<TimelineLibrary>().Build(manager);
                _step = new EntityQueryBuilder(Allocator.Temp).WithAllRW<TimelineStep>().Build(manager);
                _dense = new EntityQueryBuilder(Allocator.Temp).WithAllRW<TimelineDense>().WithOptions(EntityQueryOptions.IncludeSystems).Build(manager);
                _clock = new EntityQueryBuilder(Allocator.Temp).WithAllRW<TimelineKindClock>().WithOptions(EntityQueryOptions.IncludeSystems).Build(manager);
                _closed = new EntityQueryBuilder(Allocator.Temp).WithAll<TimelineLibrary, ClosedPlayback>().Build(manager);
                _entries = new NativeList<SnapshotType>(8, Allocator.Persistent);
                _actives = new NativeList<SnapshotType>(8, Allocator.Persistent);
                _enableds = new NativeList<SnapshotType>(8, Allocator.Persistent);
                _columns = new NativeList<SnapshotType>(16, Allocator.Persistent);
                _events = new NativeList<SnapshotType>(8, Allocator.Persistent);
            }

            var library = _library.IsEmptyIgnoreFilter ? default : _library.GetSingleton<TimelineLibrary>();
            library.Validate();
            var currentGen = library.Generation;
            if (_schemaBuilt != 0 && currentGen == _builtGeneration)
                return;

            _schemaBuilt = 1;
            _builtGeneration = currentGen;

            _entries.Clear();
            _entries.Add(DescribeBuffer(typeof(KindEntryProvenance)));
            _actives.Clear();
            _enableds.Clear();
            _columns.Clear();
            _events.Clear();

            var registry = KindRegistry.Discover();
            for (var k = 0; k < registry.Count; k++)
            {
                var d = registry[k];
                var entry = DescribeBuffer(d.Entry);
                if (d.FiringOffset > 8) entry.LegacyElementSize = entry.ElementSize - 4;
                _entries.Add(entry);
                _actives.Add(DescribeComponent(d.Active, true));
                _enableds.Add(d.Enabled != null ? DescribeComponent(d.Enabled, true) : default);

                for (var c = 0; c < d.Columns.Length; c++)
                {
                    var col = d.Columns[c];
                    var st = DescribeComponent(col, typeof(IEnableableComponent).IsAssignableFrom(col));
                    if (!ContainsType(_columns, st.TypeIndex))
                        _columns.Add(st);
                }
            }

            for (var e = 0; e < registry.EventBuffers.Count; e++)
            {
                var st = DescribeBuffer(registry.EventBuffers[e]);
                if (!ContainsType(_events, st.TypeIndex))
                    _events.Add(st);
            }
        }

        private static SnapshotType DescribeBuffer(Type type)
        {
            var ct = ComponentType.ReadWrite(type);
            var info = TypeManager.GetTypeInfo(ct.TypeIndex);
            return new SnapshotType
            {
                TypeIndex = ct.TypeIndex,
                ElementSize = info.ElementSize,
                Flags = 0,
            };
        }

        private static SnapshotType DescribeComponent(Type type, bool enableable)
        {
            var ct = ComponentType.ReadWrite(type);
            var info = TypeManager.GetTypeInfo(ct.TypeIndex);
            byte flags = 0;
            if (info.IsZeroSized)
                flags |= FlagZeroSized;
            if (enableable)
                flags |= FlagEnableable;
            return new SnapshotType
            {
                TypeIndex = ct.TypeIndex,
                ElementSize = info.IsZeroSized ? 0 : info.TypeSize,
                Flags = flags,
            };
        }

        private static bool ContainsType(NativeList<SnapshotType> list, TypeIndex typeIndex)
        {
            for (var i = 0; i < list.Length; i++)
                if (list[i].TypeIndex == typeIndex)
                    return true;
            return false;
        }

        private static void WriteKindState(ref NativeList<byte> data, in KindIndex index)
        {
            var kinds = index.KindCount;
            WriteByte(ref data, index.Dense != null ? (byte)1 : (byte)0);
            WriteValue(ref data, index.Dense != null ? (int)index.Dense->WalkSequence : 0);
            WriteValue(ref data, index.Dense != null ? (int)index.Dense->WalkedLanes : 0);
            WriteValue(ref data, index.Dense != null ? (int)(index.Dense->WalkedLanes >> 32) : 0);
            WriteValue(ref data, index.TickFastPulses != null ? (int)*index.TickFastPulses : 0);
            WriteValue(ref data, index.TickFastPulses != null ? (int)(*index.TickFastPulses >> 32) : 0);
            WriteValue(ref data, index.TickOrderVersion != null ? *index.TickOrderVersion : 0);
            WriteValue(ref data, index.SampledCount != null ? *index.SampledCount : 0);
            WriteValue(ref data, index.PrevSampledCount != null ? *index.PrevSampledCount : 0);
            WriteBytes(ref data, index.HeldBufferKinds, kinds);
            WriteBytes(ref data, index.SlowCount, kinds * sizeof(int));
            WriteBytes(ref data, index.SpillCount, kinds * sizeof(int));
            WriteBytes(ref data, index.HeldSeen, kinds * sizeof(int));
            for (var i = 0; i < kinds * index.ThreadCount; i++)
            {
                var lane = index.PulseLanes[i];
                WriteValue(ref data, lane.Count);
                if (lane.Count != 0) WriteBytes(ref data, lane.Items, lane.Count * sizeof(KindPulseHit));
            }
        }

        private static bool ReadKindState(ref SnapshotReader reader, in KindIndex index, ushort version, byte hasHeaderDense, uint headerDenseSequence, bool apply)
        {
            var kinds = index.KindCount;
            uint walkedLo = 0, walkedHi = 0;
            if (!reader.TryReadFlag(out var hasDense) || (hasDense && index.Dense == null) ||
                !reader.TryRead(out uint walk) ||
                (version >= FormatVersion && (!reader.TryRead(out walkedLo) || !reader.TryRead(out walkedHi))) ||
                !reader.TryRead(out uint fastLo) || !reader.TryRead(out uint fastHi) ||
                !reader.TryRead(out int orderVersion) || !reader.TryRead(out int sampled) || !reader.TryRead(out int prevSampled) ||
                !reader.TryTake(kinds, 1, out var heldKinds) ||
                !reader.TryTake(kinds, sizeof(int), out var slowCounts) ||
                !reader.TryTake(kinds, sizeof(int), out var spillCounts) ||
                !reader.TryTake(kinds, sizeof(int), out var heldSeen))
                return false;
            for (var i = 0; i < kinds * index.ThreadCount; i++)
            {
                if (!reader.TryRead(out int count) || !reader.TryTake(count, sizeof(KindPulseHit), out var bytes))
                    return false;
                if (!apply) continue;
                var lane = index.PulseLanes + i;
                lane->Count = 0;
                var items = (KindPulseHit*)bytes;
                for (var h = 0; h < count; h++)
                {
                    var hit = items[h];
                    lane->Push(in hit.Chunk, hit.Entity, hit.Row, hit.Cell, hit.Timeline, hit.Slot, hit.Provenance);
                }
            }
            if (!apply) return true;

            if (hasDense)
            {
                index.Dense->WalkSequence = walk;
                index.Dense->WalkedLanes = version >= FormatVersion
                    ? ((ulong)walkedHi << 32) | walkedLo
                    : hasHeaderDense != 0 && walk == headerDenseSequence ? index.Dense->Lanes : 0ul;
            }
            if (index.TickFastPulses != null)
                *index.TickFastPulses = ((ulong)fastHi << 32) | fastLo;
            if (index.TickOrderVersion != null)
                *index.TickOrderVersion = orderVersion;
            if (index.SampledCount != null)
                *index.SampledCount = sampled;
            if (index.PrevSampledCount != null)
                *index.PrevSampledCount = prevSampled;

            UnsafeUtility.MemCpy(index.HeldBufferKinds, heldKinds, kinds);
            UnsafeUtility.MemCpy(index.SlowCount, slowCounts, (long)kinds * sizeof(int));
            UnsafeUtility.MemCpy(index.SpillCount, spillCounts, (long)kinds * sizeof(int));
            UnsafeUtility.MemCpy(index.HeldSeen, heldSeen, (long)kinds * sizeof(int));
            return true;
        }

        private static void ClearKindTransients(ref KindIndex index)
        {
            if (index.KindCount <= 0)
                return;

            if (index.WorkerCache != null)
                for (var t = 0; t < index.ThreadCount; t++)
                    index.WorkerCache[t].Flags = 0;
        }

        private static void CaptureDynamicComponent(EntityManager manager, in ArchetypeChunk chunk, int row, in SnapshotType st, ref NativeList<byte> data)
        {
            if (!st.Valid)
            {
                WriteByte(ref data, 0);
                return;
            }

            var handle = manager.GetDynamicComponentTypeHandle(ComponentType.ReadOnly(st.TypeIndex));
            if (!chunk.Has(ref handle))
            {
                WriteByte(ref data, 0);
                return;
            }

            WriteByte(ref data, 1);
            if (st.IsEnableable)
            {
                var bits = chunk.GetEnableableBits(ref handle);
                WriteByte(ref data, BitAt(bits, row) ? (byte)1 : (byte)0);
            }

            if (!st.IsZeroSized && st.ElementSize > 0)
            {
                var col = chunk.GetDynamicComponentDataArrayReinterpret<byte>(ref handle, st.ElementSize);
                var origin = (byte*)NativeArrayUnsafeUtility.GetUnsafeReadOnlyPtr(col);
                WriteBytes(ref data, origin + (long)row * st.ElementSize, st.ElementSize);
            }
        }

        private static bool ReadDynamicComponent(EntityManager manager, in ArchetypeChunk chunk, int row, in SnapshotType st, ref SnapshotReader reader, bool apply)
        {
            if (!reader.TryReadFlag(out var present))
                return false;
            if (!present)
                return true;
            if (!st.Valid)
                return false;

            var type = apply ? ComponentType.ReadWrite(st.TypeIndex) : ComponentType.ReadOnly(st.TypeIndex);
            var handle = manager.GetDynamicComponentTypeHandle(type);
            var enabled = false;
            if (!chunk.Has(ref handle) || (st.IsEnableable && !reader.TryReadFlag(out enabled)) ||
                !reader.TryTake(1, st.ElementSize, out var bytes))
                return false;
            if (!apply)
                return true;

            if (st.IsEnableable)
                chunk.SetComponentEnabled(ref handle, row, enabled);
            if (!st.IsZeroSized && st.ElementSize > 0)
            {
                var col = chunk.GetDynamicComponentDataArrayReinterpret<byte>(ref handle, st.ElementSize);
                var origin = (byte*)NativeArrayUnsafeUtility.GetUnsafePtr(col);
                UnsafeUtility.MemCpy(origin + (long)row * st.ElementSize, bytes, st.ElementSize);
            }
            return true;
        }

        private static bool ReadDynamicBuffer(EntityManager manager, in ArchetypeChunk chunk, int row, in SnapshotType st, ref SnapshotReader reader, bool apply, bool legacy = false)
        {
            if (!reader.TryReadFlag(out var present))
                return false;
            if (!present)
            {
                if (apply && st.TypeIndex == TypeManager.GetTypeIndex<KindEntryProvenance>())
                {
                    var provenance = manager.GetBufferTypeHandle<KindEntryProvenance>(false);
                    if (chunk.Has(ref provenance)) chunk.GetBufferAccessor(ref provenance)[row].Clear();
                }
                return true;
            }
            if (!st.Valid)
                return false;

            var type = apply ? ComponentType.ReadWrite(st.TypeIndex) : ComponentType.ReadOnly(st.TypeIndex);
            var handle = manager.GetDynamicComponentTypeHandle(type);
            var stride = legacy && st.LegacyElementSize != 0 ? st.LegacyElementSize : st.ElementSize;
            if (!chunk.Has(ref handle) || !reader.TryRead(out int count) || !reader.TryTake(count, stride, out var bytes))
                return false;
            if (apply)
            {
                var buffer = chunk.GetUntypedBufferAccessor(ref handle);
                buffer.ResizeUninitialized(row, count);
                if (count == 0) return true;
                var target = (byte*)buffer.GetUnsafePtr(row);
                if (stride == st.ElementSize)
                    UnsafeUtility.MemCpy(target, bytes, (long)count * stride);
                else
                    for (var i = 0; i < count; i++)
                    {
                        var entry = target + (long)i * st.ElementSize;
                        UnsafeUtility.MemClear(entry, st.ElementSize);
                        UnsafeUtility.MemCpy(entry, bytes + (long)i * stride, stride);
                    }
            }
            return true;
        }

        private static int FindRow(NativeArray<Entity> entities, Entity target)
        {
            for (var i = 0; i < entities.Length; i++)
                if (entities[i] == target)
                    return i;
            return -1;
        }

        private static bool BitAt(global::Unity.Burst.Intrinsics.v128 bits, int row)
        {
            return row < 64
                ? ((bits.ULong0 >> row) & 1ul) != 0ul
                : ((bits.ULong1 >> (row - 64)) & 1ul) != 0ul;
        }

        private static void WriteByte(ref NativeList<byte> dst, byte value)
        {
            dst.Add(value);
        }

        private static void WriteValue(ref NativeList<byte> dst, int value)
        {
            dst.AddRange(&value, sizeof(int));
        }

        private static void WriteStruct<T>(ref NativeList<byte> dst, in T value) where T : unmanaged
        {
            fixed (T* p = &value)
                dst.AddRange(p, sizeof(T));
        }

        private static void WriteBytes(ref NativeList<byte> dst, void* src, int bytes)
        {
            dst.AddRange(src, bytes);
        }

        private struct SnapshotReader
        {
            private byte* _next;
            private readonly byte* _end;

            public SnapshotReader(byte* start, int length)
            {
                _next = start;
                _end = start + length;
            }

            public bool AtEnd => _next == _end;

            public bool TryReadFlag(out bool value)
            {
                var read = TryRead(out byte flag);
                value = flag == 1;
                return read && flag <= 1;
            }

            public bool TryRead<T>(out T value) where T : unmanaged
            {
                if (!TryTake(1, sizeof(T), out var bytes))
                {
                    value = default;
                    return false;
                }

                value = *(T*)bytes;
                return true;
            }

            public bool TryTake(int count, int elementSize, out byte* bytes)
            {
                var size = (long)count * elementSize;
                if (count < 0 || elementSize < 0 || size > _end - _next)
                {
                    bytes = null;
                    return false;
                }

                bytes = _next;
                _next += size;
                return true;
            }
        }
    }
    public unsafe struct FixtureSnapshotterV4 : IDisposable
    {
        private const uint Magic = 0x544C534Eu;
        private const ushort FormatVersion = 4;
        private const byte FlagZeroSized = 1;
        private const byte FlagEnableable = 2;

        [StructLayout(LayoutKind.Sequential)]
        private struct Header
        {
            public uint Magic;
            public ushort Version;
            public ushort KindCount;
            public ushort ColumnCount;
            public ushort EventCount;
            public uint Generation;
            public int EntityCount;
            public byte HasStep;
            public byte Forward;
            public byte HasClock;
            public byte HasKind;
            public ushort Now;
            public int GlideStepDir;
            public int GlideLimit;
            public byte HasDense;
            public sbyte DenseDirection;
            public ushort DenseClock;
            public uint DenseSequence;
            public int IndexKindCount;
        }

        private struct SnapshotType
        {
            public TypeIndex TypeIndex;
            public int ElementSize;
            public byte Flags;

            public bool IsZeroSized => (Flags & FlagZeroSized) != 0;
            public bool IsEnableable => (Flags & FlagEnableable) != 0;
            public bool Valid => TypeIndex != TypeIndex.Null;
        }

        private byte _queriesCreated;
        private byte _schemaBuilt;
        private uint _builtGeneration;
        private EntityQuery _playbacks;
        private EntityQuery _library;
        private EntityQuery _step;
        private EntityQuery _dense;
        private EntityQuery _clock;
        private EntityQuery _closed;
        private NativeList<SnapshotType> _entries;
        private NativeList<SnapshotType> _actives;
        private NativeList<SnapshotType> _enableds;
        private NativeList<SnapshotType> _columns;
        private NativeList<SnapshotType> _events;

        public bool Capture(EntityManager manager, ref TimelineSnapshot into)
        {
            manager.CompleteAllTrackedJobs();
            EnsureSchema(manager);

            if (!into.IsCreated)
                into = TimelineSnapshot.Create(Allocator.Persistent);

            var data = into.Data;
            data.Clear();

            var header = new Header
            {
                Magic = Magic,
                Version = FormatVersion,
                KindCount = (ushort)_entries.Length,
                ColumnCount = (ushort)_columns.Length,
                EventCount = (ushort)_events.Length,
                Generation = _builtGeneration,
            };

            if (!_step.IsEmptyIgnoreFilter)
            {
                header.HasStep = 1;
                header.Forward = _step.GetSingleton<TimelineStep>().Forward ? (byte)1 : (byte)0;
            }

            if (!_clock.IsEmptyIgnoreFilter)
            {
                var clockValue = _clock.GetSingleton<TimelineKindClock>();
                header.HasClock = 1;
                header.Now = clockValue.Now;
                header.GlideStepDir = clockValue.GlideStepDir;
                header.GlideLimit = clockValue.GlideLimit;
            }

            var hasDense = !_dense.IsEmptyIgnoreFilter;
            var dense = default(TimelineDense);
            if (hasDense)
            {
                dense = _dense.GetSingleton<TimelineDense>();
                header.HasDense = 1;
                header.DenseClock = dense.Clock;
                header.DenseDirection = dense.Direction;
                header.DenseSequence = dense.Sequence;
            }

            var kindIndex = default(KindIndex);
            var hasKind = false;
            if (!_library.IsEmptyIgnoreFilter)
            {
                kindIndex = _library.GetSingleton<TimelineLibrary>().Kinds;
                hasKind = kindIndex.KindCount > 0 && kindIndex.HeldBufferKinds != null && kindIndex.SlowCount != null;
                if (hasKind)
                {
                    header.HasKind = 1;
                    header.IndexKindCount = kindIndex.KindCount;
                }
            }

            WriteStruct(ref data, in header);
            if (hasKind)
                WriteKindState(ref data, in kindIndex);

            var entityHandle = manager.GetEntityTypeHandle();
            var playbackHandle = manager.GetBufferTypeHandle<Playback>(true);
            var requestHandle = manager.GetBufferTypeHandle<TimelineRequest>(true);
            var playingHandle = manager.GetComponentTypeHandle<TimelinePlaying>(true);
            var horizonHandle = manager.GetComponentTypeHandle<TimelineHorizon>(true);
            var clockHandle = manager.GetComponentTypeHandle<TimelineClock>(true);
            var dueHandle = manager.GetBufferTypeHandle<PlaybackDue>(true);
            var sideHandle = manager.GetBufferTypeHandle<PlaybackSideState>(true);
            var crossingHandle = manager.GetBufferTypeHandle<PlaybackCrossing>(true);
            var deferredHandle = manager.GetBufferTypeHandle<DeferredKindPulse>(true);
            var denseChunkHandle = manager.GetComponentTypeHandle<TimelineDenseChunk>(true);

            var entityCount = 0;
            using var chunks = _playbacks.ToArchetypeChunkArray(Allocator.Temp);

            for (var c = 0; c < chunks.Length; c++)
            {
                var chunk = chunks[c];
                var entities = chunk.GetNativeArray(entityHandle);
                var playbacks = chunk.GetBufferAccessor(ref playbackHandle);
                var hasDenseChunk = chunk.HasChunkComponent(ref denseChunkHandle);
                var denseChunk = hasDenseChunk ? chunk.GetChunkComponentData(ref denseChunkHandle) : default;
                var hasRequests = chunk.Has(ref requestHandle);
                var requests = hasRequests ? chunk.GetBufferAccessor(ref requestHandle) : default;
                var hasPlaying = chunk.Has(ref playingHandle);
                var playings = hasPlaying ? chunk.GetNativeArray(ref playingHandle) : default;
                var playingBits = hasPlaying ? chunk.GetEnableableBits(ref playingHandle) : default;
                var hasHorizon = chunk.Has(ref horizonHandle);
                var horizons = hasHorizon ? chunk.GetNativeArray(ref horizonHandle) : default;
                var hasClock = chunk.Has(ref clockHandle);
                var clocks = hasClock ? chunk.GetNativeArray(ref clockHandle) : default;
                var hasDue = chunk.Has(ref dueHandle);
                var dues = hasDue ? chunk.GetBufferAccessor(ref dueHandle) : default;

                for (var row = 0; row < chunk.Count; row++)
                {
                    entityCount++;
                    var entity = entities[row];
                    WriteStruct(ref data, in entity);

                    WriteByte(ref data, hasDenseChunk ? (byte)1 : (byte)0);
                    if (hasDenseChunk)
                        WriteStruct(ref data, in denseChunk);

                    var pb = playbacks[row];
                    WriteValue(ref data, pb.Length);
                    if (pb.Length > 0)
                        WriteBytes(ref data, pb.GetUnsafeReadOnlyPtr(), pb.Length * sizeof(Playback));

                    if (hasRequests)
                    {
                        WriteByte(ref data, 1);
                        var req = requests[row];
                        WriteValue(ref data, req.Length);
                        if (req.Length > 0)
                            WriteBytes(ref data, req.GetUnsafeReadOnlyPtr(), req.Length * sizeof(TimelineRequest));
                    }
                    else
                    {
                        WriteByte(ref data, 0);
                    }

                    if (hasPlaying)
                    {
                        WriteByte(ref data, 1);
                        WriteByte(ref data, BitAt(playingBits, row) ? (byte)1 : (byte)0);
                        var val = playings[row];
                        WriteStruct(ref data, in val);
                    }
                    else
                    {
                        WriteByte(ref data, 0);
                    }

                    if (hasHorizon)
                    {
                        WriteByte(ref data, 1);
                        var val = horizons[row];
                        WriteStruct(ref data, in val);
                    }
                    else
                    {
                        WriteByte(ref data, 0);
                    }

                    if (hasClock)
                    {
                        WriteByte(ref data, 1);
                        var val = clocks[row];
                        WriteStruct(ref data, in val);
                    }
                    else
                    {
                        WriteByte(ref data, 0);
                    }

                    if (hasDue)
                    {
                        WriteByte(ref data, 1);
                        var due = dues[row];
                        WriteValue(ref data, due.Length);
                        if (due.Length > 0)
                            WriteBytes(ref data, due.GetUnsafeReadOnlyPtr(), due.Length * sizeof(PlaybackDue));
                    }
                    else
                    {
                        WriteByte(ref data, 0);
                    }

                    CaptureOptionalBuffer(in chunk, row, ref sideHandle, ref data);
                    CaptureOptionalBuffer(in chunk, row, ref crossingHandle, ref data);
                    CaptureOptionalBuffer(in chunk, row, ref deferredHandle, ref data);

                    for (var k = 0; k < _entries.Length; k++)
                    {
                        var st = _entries[k];
                        var handle = manager.GetDynamicComponentTypeHandle(ComponentType.ReadOnly(st.TypeIndex));
                        if (!chunk.Has(ref handle))
                        {
                            WriteByte(ref data, 0);
                        }
                        else
                        {
                            WriteByte(ref data, 1);
                            var acc = chunk.GetUntypedBufferAccessor(ref handle);
                            var len = acc.GetBufferLength(row);
                            WriteValue(ref data, len);
                            if (len > 0)
                                WriteBytes(ref data, acc.GetUnsafeReadOnlyPtr(row), len * acc.ElementSize);
                        }
                    }

                    for (var k = 0; k < _actives.Length; k++)
                        CaptureDynamicComponent(manager, in chunk, row, _actives[k], ref data);

                    for (var k = 0; k < _enableds.Length; k++)
                        CaptureDynamicComponent(manager, in chunk, row, _enableds[k], ref data);

                    for (var i = 0; i < _columns.Length; i++)
                        CaptureDynamicComponent(manager, in chunk, row, _columns[i], ref data);

                    for (var i = 0; i < _events.Length; i++)
                    {
                        var st = _events[i];
                        var handle = manager.GetDynamicComponentTypeHandle(ComponentType.ReadOnly(st.TypeIndex));
                        if (!chunk.Has(ref handle))
                        {
                            WriteByte(ref data, 0);
                        }
                        else
                        {
                            WriteByte(ref data, 1);
                            var acc = chunk.GetUntypedBufferAccessor(ref handle);
                            var len = acc.GetBufferLength(row);
                            WriteValue(ref data, len);
                            if (len > 0)
                                WriteBytes(ref data, acc.GetUnsafeReadOnlyPtr(row), len * acc.ElementSize);
                        }
                    }
                }
            }

            ((Header*)data.GetUnsafePtr())->EntityCount = entityCount;
            into.Data = data;
            return true;
        }

        public bool Restore(EntityManager manager, in TimelineSnapshot from)
        {
            if (!from.IsCreated || from.Length < sizeof(Header))
                return false;

            manager.CompleteAllTrackedJobs();
            EnsureSchema(manager);

            var reader = new SnapshotReader((byte*)from.Data.GetUnsafeReadOnlyPtr(), from.Length);
            if (!reader.TryRead(out Header header) || header.Magic != Magic || header.Version != FormatVersion)
                return false;
            if (header.Generation != _builtGeneration)
                return false;
            if (header.KindCount != _entries.Length || header.ColumnCount != _columns.Length || header.EventCount != _events.Length)
                return false;
            if (header.EntityCount < 0 || header.HasStep > 1 || header.Forward > 1 || header.HasClock > 1 || header.HasDense > 1 || header.HasKind > 1)
                return false;
            if ((header.HasStep != 0 && _step.CalculateEntityCount() != 1) ||
                (header.HasClock != 0 && _clock.CalculateEntityCount() != 1) ||
                (header.HasDense != 0 && _dense.CalculateEntityCount() != 1))
                return false;

            var index = _library.IsEmptyIgnoreFilter ? default : _library.GetSingleton<TimelineLibrary>().Kinds;
            var kindReader = reader;
            if (header.HasKind != 0 &&
                (index.KindCount <= 0 || index.KindCount != header.IndexKindCount ||
                 index.HeldBufferKinds == null || index.SlowCount == null || index.SpillCount == null || index.HeldSeen == null ||
                 !ReadKindState(ref reader, in index, apply: false)))
                return false;
            if (!ReadEntities(manager, reader, header.EntityCount, apply: false))
                return false;

            if (header.HasKind != 0 && !ReadKindState(ref kindReader, in index, apply: true))
                return false;

            if (header.HasStep != 0)
                _step.SetSingleton(new TimelineStep { Forward = header.Forward != 0 });

            if (header.HasClock != 0)
                _clock.SetSingleton(new TimelineKindClock { Now = header.Now, GlideStepDir = header.GlideStepDir, GlideLimit = header.GlideLimit });

            if (header.HasDense != 0)
            {
                var currentDense = _dense.GetSingleton<TimelineDense>();
                _dense.SetSingleton(new TimelineDense
                {
                    Clock = header.DenseClock,
                    Direction = header.DenseDirection,
                    Sequence = header.DenseSequence,
                    Space = currentDense.Space,
                });
            }

            ClearKindTransients(ref index);

            if (!_closed.IsEmptyIgnoreFilter)
            {
                using var closedEntities = _closed.ToEntityArray(Allocator.Temp);
                for (var i = 0; i < closedEntities.Length; i++)
                    manager.GetBuffer<ClosedPlayback>(closedEntities[i]).Clear();
            }

            return ReadEntities(manager, reader, header.EntityCount, apply: true);
        }

        private bool ReadEntities(EntityManager manager, SnapshotReader reader, int entityCount, bool apply)
        {
            var denseChunkHandle = manager.GetComponentTypeHandle<TimelineDenseChunk>(!apply);
            var entityHandle = manager.GetEntityTypeHandle();
            var playbackHandle = manager.GetBufferTypeHandle<Playback>(!apply);
            var requestHandle = manager.GetBufferTypeHandle<TimelineRequest>(!apply);
            var playingHandle = manager.GetComponentTypeHandle<TimelinePlaying>(!apply);
            var horizonHandle = manager.GetComponentTypeHandle<TimelineHorizon>(!apply);
            var clockHandle = manager.GetComponentTypeHandle<TimelineClock>(!apply);
            var dueHandle = manager.GetBufferTypeHandle<PlaybackDue>(!apply);
            var sideHandle = manager.GetBufferTypeHandle<PlaybackSideState>(!apply);
            var crossingHandle = manager.GetBufferTypeHandle<PlaybackCrossing>(!apply);
            var deferredHandle = manager.GetBufferTypeHandle<DeferredKindPulse>(!apply);

            var cachedChunk = default(ArchetypeChunk);
            var cachedEntities = default(NativeArray<Entity>);

            for (var e = 0; e < entityCount; e++)
            {
                if (!reader.TryRead(out Entity entity) || entity.Index < 0 || !manager.Exists(entity))
                    return false;

                var chunk = manager.GetChunk(entity);
                if (!chunk.Equals(cachedChunk))
                {
                    cachedChunk = chunk;
                    cachedEntities = chunk.GetNativeArray(entityHandle);
                }

                var row = FindRow(cachedEntities, entity);
                if (row < 0)
                    return false;

                if (!reader.TryReadFlag(out var hasDenseChunk))
                    return false;
                if (hasDenseChunk)
                {
                    if (!chunk.HasChunkComponent(ref denseChunkHandle) || !reader.TryRead(out TimelineDenseChunk denseChunk))
                        return false;
                    if (apply)
                        chunk.GetChunkComponentDataRW(ref denseChunkHandle) = denseChunk;
                }

                if (!ReadBuffer(in chunk, row, ref playbackHandle, ref reader, apply) ||
                    !ReadOptionalBuffer(in chunk, row, ref requestHandle, ref reader, apply))
                    return false;

                if (!reader.TryReadFlag(out var hasPlaying))
                    return false;
                if (hasPlaying)
                {
                    if (!chunk.Has(ref playingHandle) || !reader.TryReadFlag(out var enabled) || !reader.TryRead(out TimelinePlaying playing))
                        return false;
                    if (apply)
                    {
                        var column = chunk.GetNativeArray(ref playingHandle);
                        column[row] = playing;
                        chunk.SetComponentEnabled(ref playingHandle, row, enabled);
                    }
                }

                if (!ReadOptionalComponent(in chunk, row, ref horizonHandle, ref reader, apply) ||
                    !ReadOptionalComponent(in chunk, row, ref clockHandle, ref reader, apply) ||
                    !ReadOptionalBuffer(in chunk, row, ref dueHandle, ref reader, apply) ||
                    !ReadOptionalBuffer(in chunk, row, ref sideHandle, ref reader, apply) ||
                    !ReadOptionalBuffer(in chunk, row, ref crossingHandle, ref reader, apply) ||
                    !ReadOptionalBuffer(in chunk, row, ref deferredHandle, ref reader, apply))
                    return false;

                for (var k = 0; k < _entries.Length; k++)
                    if (!ReadDynamicBuffer(manager, in chunk, row, _entries[k], ref reader, apply))
                        return false;
                for (var k = 0; k < _actives.Length; k++)
                    if (!ReadDynamicComponent(manager, in chunk, row, _actives[k], ref reader, apply))
                        return false;
                for (var k = 0; k < _enableds.Length; k++)
                    if (!ReadDynamicComponent(manager, in chunk, row, _enableds[k], ref reader, apply))
                        return false;
                for (var i = 0; i < _columns.Length; i++)
                    if (!ReadDynamicComponent(manager, in chunk, row, _columns[i], ref reader, apply))
                        return false;
                for (var i = 0; i < _events.Length; i++)
                    if (!ReadDynamicBuffer(manager, in chunk, row, _events[i], ref reader, apply))
                        return false;
            }

            return reader.AtEnd;
        }

        private static bool ReadOptionalComponent<T>(in ArchetypeChunk chunk, int row, ref ComponentTypeHandle<T> handle, ref SnapshotReader reader, bool apply)
            where T : unmanaged, IComponentData
        {
            if (!reader.TryReadFlag(out var present))
                return false;
            if (!present)
                return true;
            if (!chunk.Has(ref handle) || !reader.TryRead(out T value))
                return false;
            if (apply)
            {
                var column = chunk.GetNativeArray(ref handle);
                column[row] = value;
            }
            return true;
        }

        private static void CaptureOptionalBuffer<T>(in ArchetypeChunk chunk, int row, ref BufferTypeHandle<T> handle, ref NativeList<byte> data)
            where T : unmanaged, IBufferElementData
        {
            var present = chunk.Has(ref handle);
            WriteByte(ref data, present ? (byte)1 : (byte)0);
            if (!present) return;
            var buffer = chunk.GetBufferAccessor(ref handle)[row];
            WriteValue(ref data, buffer.Length);
            if (buffer.Length != 0) WriteBytes(ref data, buffer.GetUnsafeReadOnlyPtr(), buffer.Length * sizeof(T));
        }

        private static bool ReadOptionalBuffer<T>(in ArchetypeChunk chunk, int row, ref BufferTypeHandle<T> handle, ref SnapshotReader reader, bool apply)
            where T : unmanaged, IBufferElementData
        {
            if (!reader.TryReadFlag(out var present)) return false;
            if (present) return ReadBuffer(in chunk, row, ref handle, ref reader, apply);
            if (apply && chunk.Has(ref handle)) chunk.GetBufferAccessor(ref handle)[row].Clear();
            return true;
        }

        private static bool ReadBuffer<T>(in ArchetypeChunk chunk, int row, ref BufferTypeHandle<T> handle, ref SnapshotReader reader, bool apply)
            where T : unmanaged, IBufferElementData
        {
            if (!chunk.Has(ref handle) || !reader.TryRead(out int count) || !reader.TryTake(count, sizeof(T), out var bytes))
                return false;
            if (apply)
            {
                var buffer = chunk.GetBufferAccessor(ref handle)[row];
                buffer.ResizeUninitialized(count);
                if (count > 0)
                    UnsafeUtility.MemCpy(buffer.GetUnsafePtr(), bytes, (long)count * sizeof(T));
            }
            return true;
        }

        public void Dispose()
        {
            if (_queriesCreated == 0)
                return;

            _playbacks.Dispose();
            _library.Dispose();
            _step.Dispose();
            _dense.Dispose();
            _clock.Dispose();
            _closed.Dispose();

            if (_entries.IsCreated) _entries.Dispose();
            if (_actives.IsCreated) _actives.Dispose();
            if (_enableds.IsCreated) _enableds.Dispose();
            if (_columns.IsCreated) _columns.Dispose();
            if (_events.IsCreated) _events.Dispose();

            this = default;
        }

        private void EnsureSchema(EntityManager manager)
        {
            if (_queriesCreated == 0)
            {
                _queriesCreated = 1;
                const EntityQueryOptions every = EntityQueryOptions.IncludeDisabledEntities | EntityQueryOptions.IncludePrefab;
                _playbacks = new EntityQueryBuilder(Allocator.Temp).WithAll<Playback>().WithOptions(every).Build(manager);
                _library = new EntityQueryBuilder(Allocator.Temp).WithAll<TimelineLibrary>().Build(manager);
                _step = new EntityQueryBuilder(Allocator.Temp).WithAllRW<TimelineStep>().Build(manager);
                _dense = new EntityQueryBuilder(Allocator.Temp).WithAllRW<TimelineDense>().WithOptions(EntityQueryOptions.IncludeSystems).Build(manager);
                _clock = new EntityQueryBuilder(Allocator.Temp).WithAllRW<TimelineKindClock>().WithOptions(EntityQueryOptions.IncludeSystems).Build(manager);
                _closed = new EntityQueryBuilder(Allocator.Temp).WithAll<TimelineLibrary, ClosedPlayback>().Build(manager);
                _entries = new NativeList<SnapshotType>(8, Allocator.Persistent);
                _actives = new NativeList<SnapshotType>(8, Allocator.Persistent);
                _enableds = new NativeList<SnapshotType>(8, Allocator.Persistent);
                _columns = new NativeList<SnapshotType>(16, Allocator.Persistent);
                _events = new NativeList<SnapshotType>(8, Allocator.Persistent);
            }

            var currentGen = _library.IsEmptyIgnoreFilter ? 0u : _library.GetSingleton<TimelineLibrary>().Generation;
            if (_schemaBuilt != 0 && currentGen == _builtGeneration)
                return;

            _schemaBuilt = 1;
            _builtGeneration = currentGen;

            _entries.Clear();
            _entries.Add(DescribeBuffer(typeof(KindEntryProvenance)));
            _actives.Clear();
            _enableds.Clear();
            _columns.Clear();
            _events.Clear();

            var discovered = KindRegistry.Discover();
            var registry = new KindRegistry();
            for (var kind = 0; kind < discovered.Count; kind++)
                if (discovered[kind].Name.StartsWith("KindPureDispatch.", StringComparison.Ordinal))
                    registry.Add(discovered[kind]);
            for (var k = 0; k < registry.Count; k++)
            {
                var d = registry[k];
                _entries.Add(DescribeBuffer(d.Entry));
                _actives.Add(DescribeComponent(d.Active, true));
                _enableds.Add(d.Enabled != null ? DescribeComponent(d.Enabled, true) : default);

                for (var c = 0; c < d.Columns.Length; c++)
                {
                    var col = d.Columns[c];
                    var st = DescribeComponent(col, typeof(IEnableableComponent).IsAssignableFrom(col));
                    if (!ContainsType(_columns, st.TypeIndex))
                        _columns.Add(st);
                }
            }

            for (var e = 0; e < registry.EventBuffers.Count; e++)
            {
                var st = DescribeBuffer(registry.EventBuffers[e]);
                if (!ContainsType(_events, st.TypeIndex))
                    _events.Add(st);
            }
        }

        private static SnapshotType DescribeBuffer(Type type)
        {
            var ct = ComponentType.ReadWrite(type);
            var info = TypeManager.GetTypeInfo(ct.TypeIndex);
            return new SnapshotType
            {
                TypeIndex = ct.TypeIndex,
                ElementSize = info.ElementSize,
                Flags = 0,
            };
        }

        private static SnapshotType DescribeComponent(Type type, bool enableable)
        {
            var ct = ComponentType.ReadWrite(type);
            var info = TypeManager.GetTypeInfo(ct.TypeIndex);
            byte flags = 0;
            if (info.IsZeroSized)
                flags |= FlagZeroSized;
            if (enableable)
                flags |= FlagEnableable;
            return new SnapshotType
            {
                TypeIndex = ct.TypeIndex,
                ElementSize = info.IsZeroSized ? 0 : info.TypeSize,
                Flags = flags,
            };
        }

        private static bool ContainsType(NativeList<SnapshotType> list, TypeIndex typeIndex)
        {
            for (var i = 0; i < list.Length; i++)
                if (list[i].TypeIndex == typeIndex)
                    return true;
            return false;
        }

        private static void WriteKindState(ref NativeList<byte> data, in KindIndex index)
        {
            var kinds = index.KindCount;
            WriteByte(ref data, index.Dense != null ? (byte)1 : (byte)0);
            WriteValue(ref data, index.Dense != null ? (int)index.Dense->WalkSequence : 0);
            WriteValue(ref data, index.TickFastPulses != null ? (int)*index.TickFastPulses : 0);
            WriteValue(ref data, index.TickFastPulses != null ? (int)(*index.TickFastPulses >> 32) : 0);
            WriteValue(ref data, index.TickOrderVersion != null ? *index.TickOrderVersion : 0);
            WriteValue(ref data, index.SampledCount != null ? *index.SampledCount : 0);
            WriteValue(ref data, index.PrevSampledCount != null ? *index.PrevSampledCount : 0);
            WriteBytes(ref data, index.HeldBufferKinds, kinds);
            WriteBytes(ref data, index.SlowCount, kinds * sizeof(int));
            WriteBytes(ref data, index.SpillCount, kinds * sizeof(int));
            WriteBytes(ref data, index.HeldSeen, kinds * sizeof(int));
            for (var i = 0; i < kinds * index.ThreadCount; i++)
            {
                var lane = index.PulseLanes[i];
                WriteValue(ref data, lane.Count);
                if (lane.Count != 0) WriteBytes(ref data, lane.Items, lane.Count * sizeof(KindPulseHit));
            }
        }

        private static bool ReadKindState(ref SnapshotReader reader, in KindIndex index, bool apply)
        {
            var kinds = index.KindCount;
            if (!reader.TryReadFlag(out var hasDense) || (hasDense && index.Dense == null) ||
                !reader.TryRead(out uint walk) || !reader.TryRead(out uint fastLo) || !reader.TryRead(out uint fastHi) ||
                !reader.TryRead(out int orderVersion) || !reader.TryRead(out int sampled) || !reader.TryRead(out int prevSampled) ||
                !reader.TryTake(kinds, 1, out var heldKinds) ||
                !reader.TryTake(kinds, sizeof(int), out var slowCounts) ||
                !reader.TryTake(kinds, sizeof(int), out var spillCounts) ||
                !reader.TryTake(kinds, sizeof(int), out var heldSeen))
                return false;
            for (var i = 0; i < kinds * index.ThreadCount; i++)
            {
                if (!reader.TryRead(out int count) || !reader.TryTake(count, sizeof(KindPulseHit), out var bytes))
                    return false;
                if (!apply) continue;
                var lane = index.PulseLanes + i;
                lane->Count = 0;
                var items = (KindPulseHit*)bytes;
                for (var h = 0; h < count; h++)
                {
                    var hit = items[h];
                    lane->Push(in hit.Chunk, hit.Entity, hit.Row, hit.Cell, hit.Timeline, hit.Slot, hit.Provenance);
                }
            }
            if (!apply) return true;

            if (hasDense)
                index.Dense->WalkSequence = walk;
            if (index.TickFastPulses != null)
                *index.TickFastPulses = ((ulong)fastHi << 32) | fastLo;
            if (index.TickOrderVersion != null)
                *index.TickOrderVersion = orderVersion;
            if (index.SampledCount != null)
                *index.SampledCount = sampled;
            if (index.PrevSampledCount != null)
                *index.PrevSampledCount = prevSampled;

            UnsafeUtility.MemCpy(index.HeldBufferKinds, heldKinds, kinds);
            UnsafeUtility.MemCpy(index.SlowCount, slowCounts, (long)kinds * sizeof(int));
            UnsafeUtility.MemCpy(index.SpillCount, spillCounts, (long)kinds * sizeof(int));
            UnsafeUtility.MemCpy(index.HeldSeen, heldSeen, (long)kinds * sizeof(int));
            return true;
        }

        private static void ClearKindTransients(ref KindIndex index)
        {
            if (index.KindCount <= 0)
                return;

            if (index.WorkerCache != null)
                for (var t = 0; t < index.ThreadCount; t++)
                    index.WorkerCache[t].Flags = 0;
        }

        private static void CaptureDynamicComponent(EntityManager manager, in ArchetypeChunk chunk, int row, in SnapshotType st, ref NativeList<byte> data)
        {
            if (!st.Valid)
            {
                WriteByte(ref data, 0);
                return;
            }

            var handle = manager.GetDynamicComponentTypeHandle(ComponentType.ReadOnly(st.TypeIndex));
            if (!chunk.Has(ref handle))
            {
                WriteByte(ref data, 0);
                return;
            }

            WriteByte(ref data, 1);
            if (st.IsEnableable)
            {
                var bits = chunk.GetEnableableBits(ref handle);
                WriteByte(ref data, BitAt(bits, row) ? (byte)1 : (byte)0);
            }

            if (!st.IsZeroSized && st.ElementSize > 0)
            {
                var col = chunk.GetDynamicComponentDataArrayReinterpret<byte>(ref handle, st.ElementSize);
                var origin = (byte*)NativeArrayUnsafeUtility.GetUnsafeReadOnlyPtr(col);
                WriteBytes(ref data, origin + (long)row * st.ElementSize, st.ElementSize);
            }
        }

        private static bool ReadDynamicComponent(EntityManager manager, in ArchetypeChunk chunk, int row, in SnapshotType st, ref SnapshotReader reader, bool apply)
        {
            if (!reader.TryReadFlag(out var present))
                return false;
            if (!present)
                return true;
            if (!st.Valid)
                return false;

            var type = apply ? ComponentType.ReadWrite(st.TypeIndex) : ComponentType.ReadOnly(st.TypeIndex);
            var handle = manager.GetDynamicComponentTypeHandle(type);
            var enabled = false;
            if (!chunk.Has(ref handle) || (st.IsEnableable && !reader.TryReadFlag(out enabled)) ||
                !reader.TryTake(1, st.ElementSize, out var bytes))
                return false;
            if (!apply)
                return true;

            if (st.IsEnableable)
                chunk.SetComponentEnabled(ref handle, row, enabled);
            if (!st.IsZeroSized && st.ElementSize > 0)
            {
                var col = chunk.GetDynamicComponentDataArrayReinterpret<byte>(ref handle, st.ElementSize);
                var origin = (byte*)NativeArrayUnsafeUtility.GetUnsafePtr(col);
                UnsafeUtility.MemCpy(origin + (long)row * st.ElementSize, bytes, st.ElementSize);
            }
            return true;
        }

        private static bool ReadDynamicBuffer(EntityManager manager, in ArchetypeChunk chunk, int row, in SnapshotType st, ref SnapshotReader reader, bool apply)
        {
            if (!reader.TryReadFlag(out var present))
                return false;
            if (!present)
                return true;
            if (!st.Valid)
                return false;

            var type = apply ? ComponentType.ReadWrite(st.TypeIndex) : ComponentType.ReadOnly(st.TypeIndex);
            var handle = manager.GetDynamicComponentTypeHandle(type);
            if (!chunk.Has(ref handle) || !reader.TryRead(out int count) || !reader.TryTake(count, st.ElementSize, out var bytes))
                return false;
            if (apply)
            {
                var buffer = chunk.GetUntypedBufferAccessor(ref handle);
                buffer.ResizeUninitialized(row, count);
                if (count > 0)
                    UnsafeUtility.MemCpy(buffer.GetUnsafePtr(row), bytes, (long)count * st.ElementSize);
            }
            return true;
        }

        private static int FindRow(NativeArray<Entity> entities, Entity target)
        {
            for (var i = 0; i < entities.Length; i++)
                if (entities[i] == target)
                    return i;
            return -1;
        }

        private static bool BitAt(global::Unity.Burst.Intrinsics.v128 bits, int row)
        {
            return row < 64
                ? ((bits.ULong0 >> row) & 1ul) != 0ul
                : ((bits.ULong1 >> (row - 64)) & 1ul) != 0ul;
        }

        private static void WriteByte(ref NativeList<byte> dst, byte value)
        {
            dst.Add(value);
        }

        private static void WriteValue(ref NativeList<byte> dst, int value)
        {
            dst.AddRange(&value, sizeof(int));
        }

        private static void WriteStruct<T>(ref NativeList<byte> dst, in T value) where T : unmanaged
        {
            fixed (T* p = &value)
                dst.AddRange(p, sizeof(T));
        }

        private static void WriteBytes(ref NativeList<byte> dst, void* src, int bytes)
        {
            dst.AddRange(src, bytes);
        }

        private struct SnapshotReader
        {
            private byte* _next;
            private readonly byte* _end;

            public SnapshotReader(byte* start, int length)
            {
                _next = start;
                _end = start + length;
            }

            public bool AtEnd => _next == _end;

            public bool TryReadFlag(out bool value)
            {
                var read = TryRead(out byte flag);
                value = flag == 1;
                return read && flag <= 1;
            }

            public bool TryRead<T>(out T value) where T : unmanaged
            {
                if (!TryTake(1, sizeof(T), out var bytes))
                {
                    value = default;
                    return false;
                }

                value = *(T*)bytes;
                return true;
            }

            public bool TryTake(int count, int elementSize, out byte* bytes)
            {
                var size = (long)count * elementSize;
                if (count < 0 || elementSize < 0 || size > _end - _next)
                {
                    bytes = null;
                    return false;
                }

                bytes = _next;
                _next += size;
                return true;
            }
        }
    }
    public unsafe struct FixtureSnapshotterV5 : IDisposable
    {
        private const uint Magic = 0x544C534Eu;
        private const ushort FormatVersion = 5, LegacyFormatVersion = 4;
        private const byte FlagZeroSized = 1;
        private const byte FlagEnableable = 2;

        [StructLayout(LayoutKind.Sequential)]
        private struct Header
        {
            public uint Magic;
            public ushort Version;
            public ushort KindCount;
            public ushort ColumnCount;
            public ushort EventCount;
            public uint Generation;
            public int EntityCount;
            public byte HasStep;
            public byte Forward;
            public byte HasClock;
            public byte HasKind;
            public ushort Now;
            public int GlideStepDir;
            public int GlideLimit;
            public byte HasDense;
            public sbyte DenseDirection;
            public ushort DenseClock;
            public uint DenseSequence;
            public int IndexKindCount;
        }

        private struct SnapshotType
        {
            public TypeIndex TypeIndex;
            public int ElementSize, LegacyElementSize;
            public byte Flags;

            public bool IsZeroSized => (Flags & FlagZeroSized) != 0;
            public bool IsEnableable => (Flags & FlagEnableable) != 0;
            public bool Valid => TypeIndex != TypeIndex.Null;
        }

        private byte _queriesCreated;
        private byte _schemaBuilt;
        private uint _builtGeneration;
        private EntityQuery _playbacks;
        private EntityQuery _library;
        private EntityQuery _step;
        private EntityQuery _dense;
        private EntityQuery _clock;
        private EntityQuery _closed;
        private NativeList<SnapshotType> _entries;
        private NativeList<SnapshotType> _actives;
        private NativeList<SnapshotType> _enableds;
        private NativeList<SnapshotType> _columns;
        private NativeList<SnapshotType> _events;

        public bool Capture(EntityManager manager, ref TimelineSnapshot into)
        {
            manager.CompleteAllTrackedJobs();
            EnsureSchema(manager);

            if (!into.IsCreated)
                into = TimelineSnapshot.Create(Allocator.Persistent);

            var data = into.Data;
            data.Clear();

            var header = new Header
            {
                Magic = Magic,
                Version = FormatVersion,
                KindCount = (ushort)_entries.Length,
                ColumnCount = (ushort)_columns.Length,
                EventCount = (ushort)_events.Length,
                Generation = _builtGeneration,
            };

            if (!_step.IsEmptyIgnoreFilter)
            {
                header.HasStep = 1;
                header.Forward = _step.GetSingleton<TimelineStep>().Forward ? (byte)1 : (byte)0;
            }

            if (!_clock.IsEmptyIgnoreFilter)
            {
                var clockValue = _clock.GetSingleton<TimelineKindClock>();
                header.HasClock = 1;
                header.Now = clockValue.Now;
                header.GlideStepDir = clockValue.GlideStepDir;
                header.GlideLimit = clockValue.GlideLimit;
            }

            var hasDense = !_dense.IsEmptyIgnoreFilter;
            var dense = default(TimelineDense);
            if (hasDense)
            {
                dense = _dense.GetSingleton<TimelineDense>();
                header.HasDense = 1;
                header.DenseClock = dense.Clock;
                header.DenseDirection = dense.Direction;
                header.DenseSequence = dense.Sequence;
            }

            var kindIndex = default(KindIndex);
            var hasKind = false;
            if (!_library.IsEmptyIgnoreFilter)
            {
                kindIndex = _library.GetSingleton<TimelineLibrary>().Kinds;
                hasKind = kindIndex.KindCount > 0 && kindIndex.HeldBufferKinds != null && kindIndex.SlowCount != null;
                if (hasKind)
                {
                    header.HasKind = 1;
                    header.IndexKindCount = kindIndex.KindCount;
                }
            }

            WriteStruct(ref data, in header);
            if (hasKind)
                WriteKindState(ref data, in kindIndex);

            var entityHandle = manager.GetEntityTypeHandle();
            var playbackHandle = manager.GetBufferTypeHandle<Playback>(true);
            var requestHandle = manager.GetBufferTypeHandle<TimelineRequest>(true);
            var playingHandle = manager.GetComponentTypeHandle<TimelinePlaying>(true);
            var horizonHandle = manager.GetComponentTypeHandle<TimelineHorizon>(true);
            var clockHandle = manager.GetComponentTypeHandle<TimelineClock>(true);
            var dueHandle = manager.GetBufferTypeHandle<PlaybackDue>(true);
            var sideHandle = manager.GetBufferTypeHandle<PlaybackSideState>(true);
            var crossingHandle = manager.GetBufferTypeHandle<PlaybackCrossing>(true);
            var deferredHandle = manager.GetBufferTypeHandle<DeferredKindPulse>(true);
            var denseChunkHandle = manager.GetComponentTypeHandle<TimelineDenseChunk>(true);

            var entityCount = 0;
            using var chunks = _playbacks.ToArchetypeChunkArray(Allocator.Temp);

            for (var c = 0; c < chunks.Length; c++)
            {
                var chunk = chunks[c];
                var entities = chunk.GetNativeArray(entityHandle);
                var playbacks = chunk.GetBufferAccessor(ref playbackHandle);
                var hasDenseChunk = chunk.HasChunkComponent(ref denseChunkHandle);
                var denseChunk = hasDenseChunk ? chunk.GetChunkComponentData(ref denseChunkHandle) : default;
                var hasRequests = chunk.Has(ref requestHandle);
                var requests = hasRequests ? chunk.GetBufferAccessor(ref requestHandle) : default;
                var hasPlaying = chunk.Has(ref playingHandle);
                var playings = hasPlaying ? chunk.GetNativeArray(ref playingHandle) : default;
                var playingBits = hasPlaying ? chunk.GetEnableableBits(ref playingHandle) : default;
                var hasHorizon = chunk.Has(ref horizonHandle);
                var horizons = hasHorizon ? chunk.GetNativeArray(ref horizonHandle) : default;
                var hasClock = chunk.Has(ref clockHandle);
                var clocks = hasClock ? chunk.GetNativeArray(ref clockHandle) : default;
                var hasDue = chunk.Has(ref dueHandle);
                var dues = hasDue ? chunk.GetBufferAccessor(ref dueHandle) : default;

                for (var row = 0; row < chunk.Count; row++)
                {
                    entityCount++;
                    var entity = entities[row];
                    WriteStruct(ref data, in entity);

                    WriteByte(ref data, hasDenseChunk ? (byte)1 : (byte)0);
                    if (hasDenseChunk)
                        WriteStruct(ref data, in denseChunk);

                    var pb = playbacks[row];
                    WriteValue(ref data, pb.Length);
                    if (pb.Length > 0)
                        WriteBytes(ref data, pb.GetUnsafeReadOnlyPtr(), pb.Length * sizeof(Playback));

                    if (hasRequests)
                    {
                        WriteByte(ref data, 1);
                        var req = requests[row];
                        WriteValue(ref data, req.Length);
                        if (req.Length > 0)
                            WriteBytes(ref data, req.GetUnsafeReadOnlyPtr(), req.Length * sizeof(TimelineRequest));
                    }
                    else
                    {
                        WriteByte(ref data, 0);
                    }

                    if (hasPlaying)
                    {
                        WriteByte(ref data, 1);
                        WriteByte(ref data, BitAt(playingBits, row) ? (byte)1 : (byte)0);
                        var val = playings[row];
                        WriteStruct(ref data, in val);
                    }
                    else
                    {
                        WriteByte(ref data, 0);
                    }

                    if (hasHorizon)
                    {
                        WriteByte(ref data, 1);
                        var val = horizons[row];
                        WriteStruct(ref data, in val);
                    }
                    else
                    {
                        WriteByte(ref data, 0);
                    }

                    if (hasClock)
                    {
                        WriteByte(ref data, 1);
                        var val = clocks[row];
                        WriteStruct(ref data, in val);
                    }
                    else
                    {
                        WriteByte(ref data, 0);
                    }

                    if (hasDue)
                    {
                        WriteByte(ref data, 1);
                        var due = dues[row];
                        WriteValue(ref data, due.Length);
                        if (due.Length > 0)
                            WriteBytes(ref data, due.GetUnsafeReadOnlyPtr(), due.Length * sizeof(PlaybackDue));
                    }
                    else
                    {
                        WriteByte(ref data, 0);
                    }

                    CaptureOptionalBuffer(in chunk, row, ref sideHandle, ref data);
                    CaptureOptionalBuffer(in chunk, row, ref crossingHandle, ref data);
                    CaptureOptionalBuffer(in chunk, row, ref deferredHandle, ref data);

                    for (var k = 0; k < _entries.Length; k++)
                    {
                        var st = _entries[k];
                        var handle = manager.GetDynamicComponentTypeHandle(ComponentType.ReadOnly(st.TypeIndex));
                        if (!chunk.Has(ref handle))
                        {
                            WriteByte(ref data, 0);
                        }
                        else
                        {
                            WriteByte(ref data, 1);
                            var acc = chunk.GetUntypedBufferAccessor(ref handle);
                            var len = acc.GetBufferLength(row);
                            WriteValue(ref data, len);
                            if (len > 0)
                                WriteBytes(ref data, acc.GetUnsafeReadOnlyPtr(row), len * acc.ElementSize);
                        }
                    }

                    for (var k = 0; k < _actives.Length; k++)
                        CaptureDynamicComponent(manager, in chunk, row, _actives[k], ref data);

                    for (var k = 0; k < _enableds.Length; k++)
                        CaptureDynamicComponent(manager, in chunk, row, _enableds[k], ref data);

                    for (var i = 0; i < _columns.Length; i++)
                        CaptureDynamicComponent(manager, in chunk, row, _columns[i], ref data);

                    for (var i = 0; i < _events.Length; i++)
                    {
                        var st = _events[i];
                        var handle = manager.GetDynamicComponentTypeHandle(ComponentType.ReadOnly(st.TypeIndex));
                        if (!chunk.Has(ref handle))
                        {
                            WriteByte(ref data, 0);
                        }
                        else
                        {
                            WriteByte(ref data, 1);
                            var acc = chunk.GetUntypedBufferAccessor(ref handle);
                            var len = acc.GetBufferLength(row);
                            WriteValue(ref data, len);
                            if (len > 0)
                                WriteBytes(ref data, acc.GetUnsafeReadOnlyPtr(row), len * acc.ElementSize);
                        }
                    }
                }
            }

            ((Header*)data.GetUnsafePtr())->EntityCount = entityCount;
            into.Data = data;
            return true;
        }

        public bool Restore(EntityManager manager, in TimelineSnapshot from)
        {
            if (!from.IsCreated || from.Length < sizeof(Header))
                return false;

            manager.CompleteAllTrackedJobs();
            EnsureSchema(manager);

            var reader = new SnapshotReader((byte*)from.Data.GetUnsafeReadOnlyPtr(), from.Length);
            if (!reader.TryRead(out Header header) || header.Magic != Magic || header.Version is not (FormatVersion or LegacyFormatVersion))
                return false;
            if (header.Generation != _builtGeneration)
                return false;
            if (header.KindCount != _entries.Length || header.ColumnCount != _columns.Length || header.EventCount != _events.Length)
                return false;
            if (header.EntityCount < 0 || header.HasStep > 1 || header.Forward > 1 || header.HasClock > 1 || header.HasDense > 1 || header.HasKind > 1)
                return false;
            if ((header.HasStep != 0 && _step.CalculateEntityCount() != 1) ||
                (header.HasClock != 0 && _clock.CalculateEntityCount() != 1) ||
                (header.HasDense != 0 && _dense.CalculateEntityCount() != 1))
                return false;

            var index = _library.IsEmptyIgnoreFilter ? default : _library.GetSingleton<TimelineLibrary>().Kinds;
            var kindReader = reader;
            if (header.HasKind != 0 &&
                (index.KindCount <= 0 || index.KindCount != header.IndexKindCount ||
                 index.HeldBufferKinds == null || index.SlowCount == null || index.SpillCount == null || index.HeldSeen == null ||
                 !ReadKindState(ref reader, in index, apply: false)))
                return false;
            if (!ReadEntities(manager, reader, header.EntityCount, header.Version == LegacyFormatVersion, apply: false))
                return false;

            if (header.HasKind != 0 && !ReadKindState(ref kindReader, in index, apply: true))
                return false;

            if (header.HasStep != 0)
                _step.SetSingleton(new TimelineStep { Forward = header.Forward != 0 });

            if (header.HasClock != 0)
                _clock.SetSingleton(new TimelineKindClock { Now = header.Now, GlideStepDir = header.GlideStepDir, GlideLimit = header.GlideLimit });

            if (header.HasDense != 0)
            {
                var currentDense = _dense.GetSingleton<TimelineDense>();
                _dense.SetSingleton(new TimelineDense
                {
                    Clock = header.DenseClock,
                    Direction = header.DenseDirection,
                    Sequence = header.DenseSequence,
                    Space = currentDense.Space,
                });
            }

            ClearKindTransients(ref index);

            if (!_closed.IsEmptyIgnoreFilter)
            {
                using var closedEntities = _closed.ToEntityArray(Allocator.Temp);
                for (var i = 0; i < closedEntities.Length; i++)
                    manager.GetBuffer<ClosedPlayback>(closedEntities[i]).Clear();
            }

            return ReadEntities(manager, reader, header.EntityCount, header.Version == LegacyFormatVersion, apply: true);
        }

        private bool ReadEntities(EntityManager manager, SnapshotReader reader, int entityCount, bool legacy, bool apply)
        {
            var denseChunkHandle = manager.GetComponentTypeHandle<TimelineDenseChunk>(!apply);
            var entityHandle = manager.GetEntityTypeHandle();
            var playbackHandle = manager.GetBufferTypeHandle<Playback>(!apply);
            var requestHandle = manager.GetBufferTypeHandle<TimelineRequest>(!apply);
            var playingHandle = manager.GetComponentTypeHandle<TimelinePlaying>(!apply);
            var horizonHandle = manager.GetComponentTypeHandle<TimelineHorizon>(!apply);
            var clockHandle = manager.GetComponentTypeHandle<TimelineClock>(!apply);
            var dueHandle = manager.GetBufferTypeHandle<PlaybackDue>(!apply);
            var sideHandle = manager.GetBufferTypeHandle<PlaybackSideState>(!apply);
            var crossingHandle = manager.GetBufferTypeHandle<PlaybackCrossing>(!apply);
            var deferredHandle = manager.GetBufferTypeHandle<DeferredKindPulse>(!apply);

            var cachedChunk = default(ArchetypeChunk);
            var cachedEntities = default(NativeArray<Entity>);

            for (var e = 0; e < entityCount; e++)
            {
                if (!reader.TryRead(out Entity entity) || entity.Index < 0 || !manager.Exists(entity))
                    return false;

                var chunk = manager.GetChunk(entity);
                if (!chunk.Equals(cachedChunk))
                {
                    cachedChunk = chunk;
                    cachedEntities = chunk.GetNativeArray(entityHandle);
                }

                var row = FindRow(cachedEntities, entity);
                if (row < 0)
                    return false;

                if (!reader.TryReadFlag(out var hasDenseChunk))
                    return false;
                if (hasDenseChunk)
                {
                    if (!chunk.HasChunkComponent(ref denseChunkHandle) || !reader.TryRead(out TimelineDenseChunk denseChunk))
                        return false;
                    if (apply)
                        chunk.GetChunkComponentDataRW(ref denseChunkHandle) = denseChunk;
                }

                if (!ReadBuffer(in chunk, row, ref playbackHandle, ref reader, apply) ||
                    !ReadOptionalBuffer(in chunk, row, ref requestHandle, ref reader, apply))
                    return false;

                if (!reader.TryReadFlag(out var hasPlaying))
                    return false;
                if (hasPlaying)
                {
                    if (!chunk.Has(ref playingHandle) || !reader.TryReadFlag(out var enabled) || !reader.TryRead(out TimelinePlaying playing))
                        return false;
                    if (apply)
                    {
                        var column = chunk.GetNativeArray(ref playingHandle);
                        column[row] = playing;
                        chunk.SetComponentEnabled(ref playingHandle, row, enabled);
                    }
                }

                if (!ReadOptionalComponent(in chunk, row, ref horizonHandle, ref reader, apply) ||
                    !ReadOptionalComponent(in chunk, row, ref clockHandle, ref reader, apply) ||
                    !ReadOptionalBuffer(in chunk, row, ref dueHandle, ref reader, apply) ||
                    !ReadOptionalBuffer(in chunk, row, ref sideHandle, ref reader, apply) ||
                    !ReadOptionalBuffer(in chunk, row, ref crossingHandle, ref reader, apply) ||
                    !ReadOptionalBuffer(in chunk, row, ref deferredHandle, ref reader, apply))
                    return false;

                for (var k = 0; k < _entries.Length; k++)
                    if (!ReadDynamicBuffer(manager, in chunk, row, _entries[k], ref reader, apply, legacy))
                        return false;
                for (var k = 0; k < _actives.Length; k++)
                    if (!ReadDynamicComponent(manager, in chunk, row, _actives[k], ref reader, apply))
                        return false;
                for (var k = 0; k < _enableds.Length; k++)
                    if (!ReadDynamicComponent(manager, in chunk, row, _enableds[k], ref reader, apply))
                        return false;
                for (var i = 0; i < _columns.Length; i++)
                    if (!ReadDynamicComponent(manager, in chunk, row, _columns[i], ref reader, apply))
                        return false;
                for (var i = 0; i < _events.Length; i++)
                    if (!ReadDynamicBuffer(manager, in chunk, row, _events[i], ref reader, apply))
                        return false;
            }

            return reader.AtEnd;
        }

        private static bool ReadOptionalComponent<T>(in ArchetypeChunk chunk, int row, ref ComponentTypeHandle<T> handle, ref SnapshotReader reader, bool apply)
            where T : unmanaged, IComponentData
        {
            if (!reader.TryReadFlag(out var present))
                return false;
            if (!present)
                return true;
            if (!chunk.Has(ref handle) || !reader.TryRead(out T value))
                return false;
            if (apply)
            {
                var column = chunk.GetNativeArray(ref handle);
                column[row] = value;
            }
            return true;
        }

        private static void CaptureOptionalBuffer<T>(in ArchetypeChunk chunk, int row, ref BufferTypeHandle<T> handle, ref NativeList<byte> data)
            where T : unmanaged, IBufferElementData
        {
            var present = chunk.Has(ref handle);
            WriteByte(ref data, present ? (byte)1 : (byte)0);
            if (!present) return;
            var buffer = chunk.GetBufferAccessor(ref handle)[row];
            WriteValue(ref data, buffer.Length);
            if (buffer.Length != 0) WriteBytes(ref data, buffer.GetUnsafeReadOnlyPtr(), buffer.Length * sizeof(T));
        }

        private static bool ReadOptionalBuffer<T>(in ArchetypeChunk chunk, int row, ref BufferTypeHandle<T> handle, ref SnapshotReader reader, bool apply)
            where T : unmanaged, IBufferElementData
        {
            if (!reader.TryReadFlag(out var present)) return false;
            if (present) return ReadBuffer(in chunk, row, ref handle, ref reader, apply);
            if (apply && chunk.Has(ref handle)) chunk.GetBufferAccessor(ref handle)[row].Clear();
            return true;
        }

        private static bool ReadBuffer<T>(in ArchetypeChunk chunk, int row, ref BufferTypeHandle<T> handle, ref SnapshotReader reader, bool apply)
            where T : unmanaged, IBufferElementData
        {
            if (!chunk.Has(ref handle) || !reader.TryRead(out int count) || !reader.TryTake(count, sizeof(T), out var bytes))
                return false;
            if (apply)
            {
                var buffer = chunk.GetBufferAccessor(ref handle)[row];
                buffer.ResizeUninitialized(count);
                if (count > 0)
                    UnsafeUtility.MemCpy(buffer.GetUnsafePtr(), bytes, (long)count * sizeof(T));
            }
            return true;
        }

        public void Dispose()
        {
            if (_queriesCreated == 0)
                return;

            _playbacks.Dispose();
            _library.Dispose();
            _step.Dispose();
            _dense.Dispose();
            _clock.Dispose();
            _closed.Dispose();

            if (_entries.IsCreated) _entries.Dispose();
            if (_actives.IsCreated) _actives.Dispose();
            if (_enableds.IsCreated) _enableds.Dispose();
            if (_columns.IsCreated) _columns.Dispose();
            if (_events.IsCreated) _events.Dispose();

            this = default;
        }

        private void EnsureSchema(EntityManager manager)
        {
            if (_queriesCreated == 0)
            {
                _queriesCreated = 1;
                const EntityQueryOptions every = EntityQueryOptions.IncludeDisabledEntities | EntityQueryOptions.IncludePrefab;
                _playbacks = new EntityQueryBuilder(Allocator.Temp).WithAll<Playback>().WithOptions(every).Build(manager);
                _library = new EntityQueryBuilder(Allocator.Temp).WithAll<TimelineLibrary>().Build(manager);
                _step = new EntityQueryBuilder(Allocator.Temp).WithAllRW<TimelineStep>().Build(manager);
                _dense = new EntityQueryBuilder(Allocator.Temp).WithAllRW<TimelineDense>().WithOptions(EntityQueryOptions.IncludeSystems).Build(manager);
                _clock = new EntityQueryBuilder(Allocator.Temp).WithAllRW<TimelineKindClock>().WithOptions(EntityQueryOptions.IncludeSystems).Build(manager);
                _closed = new EntityQueryBuilder(Allocator.Temp).WithAll<TimelineLibrary, ClosedPlayback>().Build(manager);
                _entries = new NativeList<SnapshotType>(8, Allocator.Persistent);
                _actives = new NativeList<SnapshotType>(8, Allocator.Persistent);
                _enableds = new NativeList<SnapshotType>(8, Allocator.Persistent);
                _columns = new NativeList<SnapshotType>(16, Allocator.Persistent);
                _events = new NativeList<SnapshotType>(8, Allocator.Persistent);
            }

            var library = _library.IsEmptyIgnoreFilter ? default : _library.GetSingleton<TimelineLibrary>();
            library.Validate();
            var currentGen = library.Generation;
            if (_schemaBuilt != 0 && currentGen == _builtGeneration)
                return;

            _schemaBuilt = 1;
            _builtGeneration = currentGen;

            _entries.Clear();
            _entries.Add(DescribeBuffer(typeof(KindEntryProvenance)));
            _actives.Clear();
            _enableds.Clear();
            _columns.Clear();
            _events.Clear();

            var discovered = KindRegistry.Discover();
            var registry = new KindRegistry();
            for (var kind = 0; kind < discovered.Count; kind++)
                if (discovered[kind].Name.StartsWith("KindPureDispatch.", StringComparison.Ordinal))
                    registry.Add(discovered[kind]);
            for (var k = 0; k < registry.Count; k++)
            {
                var d = registry[k];
                var entry = DescribeBuffer(d.Entry);
                if (d.FiringOffset > 8) entry.LegacyElementSize = entry.ElementSize - 4;
                _entries.Add(entry);
                _actives.Add(DescribeComponent(d.Active, true));
                _enableds.Add(d.Enabled != null ? DescribeComponent(d.Enabled, true) : default);

                for (var c = 0; c < d.Columns.Length; c++)
                {
                    var col = d.Columns[c];
                    var st = DescribeComponent(col, typeof(IEnableableComponent).IsAssignableFrom(col));
                    if (!ContainsType(_columns, st.TypeIndex))
                        _columns.Add(st);
                }
            }

            for (var e = 0; e < registry.EventBuffers.Count; e++)
            {
                var st = DescribeBuffer(registry.EventBuffers[e]);
                if (!ContainsType(_events, st.TypeIndex))
                    _events.Add(st);
            }
        }

        private static SnapshotType DescribeBuffer(Type type)
        {
            var ct = ComponentType.ReadWrite(type);
            var info = TypeManager.GetTypeInfo(ct.TypeIndex);
            return new SnapshotType
            {
                TypeIndex = ct.TypeIndex,
                ElementSize = info.ElementSize,
                Flags = 0,
            };
        }

        private static SnapshotType DescribeComponent(Type type, bool enableable)
        {
            var ct = ComponentType.ReadWrite(type);
            var info = TypeManager.GetTypeInfo(ct.TypeIndex);
            byte flags = 0;
            if (info.IsZeroSized)
                flags |= FlagZeroSized;
            if (enableable)
                flags |= FlagEnableable;
            return new SnapshotType
            {
                TypeIndex = ct.TypeIndex,
                ElementSize = info.IsZeroSized ? 0 : info.TypeSize,
                Flags = flags,
            };
        }

        private static bool ContainsType(NativeList<SnapshotType> list, TypeIndex typeIndex)
        {
            for (var i = 0; i < list.Length; i++)
                if (list[i].TypeIndex == typeIndex)
                    return true;
            return false;
        }

        private static void WriteKindState(ref NativeList<byte> data, in KindIndex index)
        {
            var kinds = index.KindCount;
            WriteByte(ref data, index.Dense != null ? (byte)1 : (byte)0);
            WriteValue(ref data, index.Dense != null ? (int)index.Dense->WalkSequence : 0);
            WriteValue(ref data, index.TickFastPulses != null ? (int)*index.TickFastPulses : 0);
            WriteValue(ref data, index.TickFastPulses != null ? (int)(*index.TickFastPulses >> 32) : 0);
            WriteValue(ref data, index.TickOrderVersion != null ? *index.TickOrderVersion : 0);
            WriteValue(ref data, index.SampledCount != null ? *index.SampledCount : 0);
            WriteValue(ref data, index.PrevSampledCount != null ? *index.PrevSampledCount : 0);
            WriteBytes(ref data, index.HeldBufferKinds, kinds);
            WriteBytes(ref data, index.SlowCount, kinds * sizeof(int));
            WriteBytes(ref data, index.SpillCount, kinds * sizeof(int));
            WriteBytes(ref data, index.HeldSeen, kinds * sizeof(int));
            for (var i = 0; i < kinds * index.ThreadCount; i++)
            {
                var lane = index.PulseLanes[i];
                WriteValue(ref data, lane.Count);
                if (lane.Count != 0) WriteBytes(ref data, lane.Items, lane.Count * sizeof(KindPulseHit));
            }
        }

        private static bool ReadKindState(ref SnapshotReader reader, in KindIndex index, bool apply)
        {
            var kinds = index.KindCount;
            if (!reader.TryReadFlag(out var hasDense) || (hasDense && index.Dense == null) ||
                !reader.TryRead(out uint walk) || !reader.TryRead(out uint fastLo) || !reader.TryRead(out uint fastHi) ||
                !reader.TryRead(out int orderVersion) || !reader.TryRead(out int sampled) || !reader.TryRead(out int prevSampled) ||
                !reader.TryTake(kinds, 1, out var heldKinds) ||
                !reader.TryTake(kinds, sizeof(int), out var slowCounts) ||
                !reader.TryTake(kinds, sizeof(int), out var spillCounts) ||
                !reader.TryTake(kinds, sizeof(int), out var heldSeen))
                return false;
            for (var i = 0; i < kinds * index.ThreadCount; i++)
            {
                if (!reader.TryRead(out int count) || !reader.TryTake(count, sizeof(KindPulseHit), out var bytes))
                    return false;
                if (!apply) continue;
                var lane = index.PulseLanes + i;
                lane->Count = 0;
                var items = (KindPulseHit*)bytes;
                for (var h = 0; h < count; h++)
                {
                    var hit = items[h];
                    lane->Push(in hit.Chunk, hit.Entity, hit.Row, hit.Cell, hit.Timeline, hit.Slot, hit.Provenance);
                }
            }
            if (!apply) return true;

            if (hasDense)
                index.Dense->WalkSequence = walk;
            if (index.TickFastPulses != null)
                *index.TickFastPulses = ((ulong)fastHi << 32) | fastLo;
            if (index.TickOrderVersion != null)
                *index.TickOrderVersion = orderVersion;
            if (index.SampledCount != null)
                *index.SampledCount = sampled;
            if (index.PrevSampledCount != null)
                *index.PrevSampledCount = prevSampled;

            UnsafeUtility.MemCpy(index.HeldBufferKinds, heldKinds, kinds);
            UnsafeUtility.MemCpy(index.SlowCount, slowCounts, (long)kinds * sizeof(int));
            UnsafeUtility.MemCpy(index.SpillCount, spillCounts, (long)kinds * sizeof(int));
            UnsafeUtility.MemCpy(index.HeldSeen, heldSeen, (long)kinds * sizeof(int));
            return true;
        }

        private static void ClearKindTransients(ref KindIndex index)
        {
            if (index.KindCount <= 0)
                return;

            if (index.WorkerCache != null)
                for (var t = 0; t < index.ThreadCount; t++)
                    index.WorkerCache[t].Flags = 0;
        }

        private static void CaptureDynamicComponent(EntityManager manager, in ArchetypeChunk chunk, int row, in SnapshotType st, ref NativeList<byte> data)
        {
            if (!st.Valid)
            {
                WriteByte(ref data, 0);
                return;
            }

            var handle = manager.GetDynamicComponentTypeHandle(ComponentType.ReadOnly(st.TypeIndex));
            if (!chunk.Has(ref handle))
            {
                WriteByte(ref data, 0);
                return;
            }

            WriteByte(ref data, 1);
            if (st.IsEnableable)
            {
                var bits = chunk.GetEnableableBits(ref handle);
                WriteByte(ref data, BitAt(bits, row) ? (byte)1 : (byte)0);
            }

            if (!st.IsZeroSized && st.ElementSize > 0)
            {
                var col = chunk.GetDynamicComponentDataArrayReinterpret<byte>(ref handle, st.ElementSize);
                var origin = (byte*)NativeArrayUnsafeUtility.GetUnsafeReadOnlyPtr(col);
                WriteBytes(ref data, origin + (long)row * st.ElementSize, st.ElementSize);
            }
        }

        private static bool ReadDynamicComponent(EntityManager manager, in ArchetypeChunk chunk, int row, in SnapshotType st, ref SnapshotReader reader, bool apply)
        {
            if (!reader.TryReadFlag(out var present))
                return false;
            if (!present)
                return true;
            if (!st.Valid)
                return false;

            var type = apply ? ComponentType.ReadWrite(st.TypeIndex) : ComponentType.ReadOnly(st.TypeIndex);
            var handle = manager.GetDynamicComponentTypeHandle(type);
            var enabled = false;
            if (!chunk.Has(ref handle) || (st.IsEnableable && !reader.TryReadFlag(out enabled)) ||
                !reader.TryTake(1, st.ElementSize, out var bytes))
                return false;
            if (!apply)
                return true;

            if (st.IsEnableable)
                chunk.SetComponentEnabled(ref handle, row, enabled);
            if (!st.IsZeroSized && st.ElementSize > 0)
            {
                var col = chunk.GetDynamicComponentDataArrayReinterpret<byte>(ref handle, st.ElementSize);
                var origin = (byte*)NativeArrayUnsafeUtility.GetUnsafePtr(col);
                UnsafeUtility.MemCpy(origin + (long)row * st.ElementSize, bytes, st.ElementSize);
            }
            return true;
        }

        private static bool ReadDynamicBuffer(EntityManager manager, in ArchetypeChunk chunk, int row, in SnapshotType st, ref SnapshotReader reader, bool apply, bool legacy = false)
        {
            if (!reader.TryReadFlag(out var present))
                return false;
            if (!present)
            {
                if (apply && st.TypeIndex == TypeManager.GetTypeIndex<KindEntryProvenance>())
                {
                    var provenance = manager.GetBufferTypeHandle<KindEntryProvenance>(false);
                    if (chunk.Has(ref provenance)) chunk.GetBufferAccessor(ref provenance)[row].Clear();
                }
                return true;
            }
            if (!st.Valid)
                return false;

            var type = apply ? ComponentType.ReadWrite(st.TypeIndex) : ComponentType.ReadOnly(st.TypeIndex);
            var handle = manager.GetDynamicComponentTypeHandle(type);
            var stride = legacy && st.LegacyElementSize != 0 ? st.LegacyElementSize : st.ElementSize;
            if (!chunk.Has(ref handle) || !reader.TryRead(out int count) || !reader.TryTake(count, stride, out var bytes))
                return false;
            if (apply)
            {
                var buffer = chunk.GetUntypedBufferAccessor(ref handle);
                buffer.ResizeUninitialized(row, count);
                if (count == 0) return true;
                var target = (byte*)buffer.GetUnsafePtr(row);
                if (stride == st.ElementSize)
                    UnsafeUtility.MemCpy(target, bytes, (long)count * stride);
                else
                    for (var i = 0; i < count; i++)
                    {
                        var entry = target + (long)i * st.ElementSize;
                        UnsafeUtility.MemClear(entry, st.ElementSize);
                        UnsafeUtility.MemCpy(entry, bytes + (long)i * stride, stride);
                    }
            }
            return true;
        }

        private static int FindRow(NativeArray<Entity> entities, Entity target)
        {
            for (var i = 0; i < entities.Length; i++)
                if (entities[i] == target)
                    return i;
            return -1;
        }

        private static bool BitAt(global::Unity.Burst.Intrinsics.v128 bits, int row)
        {
            return row < 64
                ? ((bits.ULong0 >> row) & 1ul) != 0ul
                : ((bits.ULong1 >> (row - 64)) & 1ul) != 0ul;
        }

        private static void WriteByte(ref NativeList<byte> dst, byte value)
        {
            dst.Add(value);
        }

        private static void WriteValue(ref NativeList<byte> dst, int value)
        {
            dst.AddRange(&value, sizeof(int));
        }

        private static void WriteStruct<T>(ref NativeList<byte> dst, in T value) where T : unmanaged
        {
            fixed (T* p = &value)
                dst.AddRange(p, sizeof(T));
        }

        private static void WriteBytes(ref NativeList<byte> dst, void* src, int bytes)
        {
            dst.AddRange(src, bytes);
        }

        private struct SnapshotReader
        {
            private byte* _next;
            private readonly byte* _end;

            public SnapshotReader(byte* start, int length)
            {
                _next = start;
                _end = start + length;
            }

            public bool AtEnd => _next == _end;

            public bool TryReadFlag(out bool value)
            {
                var read = TryRead(out byte flag);
                value = flag == 1;
                return read && flag <= 1;
            }

            public bool TryRead<T>(out T value) where T : unmanaged
            {
                if (!TryTake(1, sizeof(T), out var bytes))
                {
                    value = default;
                    return false;
                }

                value = *(T*)bytes;
                return true;
            }

            public bool TryTake(int count, int elementSize, out byte* bytes)
            {
                var size = (long)count * elementSize;
                if (count < 0 || elementSize < 0 || size > _end - _next)
                {
                    bytes = null;
                    return false;
                }

                bytes = _next;
                _next += size;
                return true;
            }
        }
    }
}
