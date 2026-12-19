using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Entities;

namespace Tl.Unity
{
    struct TlOwnedLibraryHolder : IComponentData { }

    public sealed class TlLibrary : IDisposable
    {
        const char Later = '～';

        sealed class Entry
        {
            public Hash128 Asset;
            public Hash128 Content;
            public string Name;
            public string Stored;
            public byte[] Tlb;
            public byte[] Kinds;
            public Hash128[] Next;
            public uint[] Sites;
            public uint TickRate;
            public global::Tl.LibraryParam[] Params;
            public global::Tl.LibraryParamDecl[] Decls;
        }

        sealed class PublishedTables
        {
            public global::Tl.TimelineWorld World;
            public KindIndex Kinds;
            public List<Entry> Entries;
        }

        List<Entry> _entries = new List<Entry>();
        readonly Dictionary<Hash128, ushort> _ids = new Dictionary<Hash128, ushort>();
        readonly global::Tl.LibrarySettings _settings;
        global::Tl.TimelineWorld _world;
        KindIndex _kinds;
        IReadOnlyList<Action<EntityManager, KindIndex, ulong, global::Tl.ParamRows>> _pulseMaterializers;
        PublishedTables _retired;
        World _publisher;
        Entity _publishedEntity;
        uint _publishedStamp;
        bool _disposed;

        public TlLibrary() : this(global::Tl.LibrarySettings.Default)
        {
        }

        public TlLibrary(global::Tl.LibrarySettings settings)
        {
            _settings = settings;
        }

        public uint TickRate { get; private set; }

        public uint Generation { get; private set; }

        public int Count => _entries.Count;

        public bool IsLoaded => _world != null;

        internal bool HasUnpublishedRevision => IsLoaded && _kinds.Stamp != _publishedStamp;

        public byte[] Bytes { get; private set; }

        public TimelineLibrary Component => new TimelineLibrary { View = _world.View, Kinds = _kinds, Generation = Generation };

        public ushort IdOf(Hash128 asset) => _ids.TryGetValue(asset, out var id) ? id : (ushort)0;

        public string Text(global::Tl.TlText text) => _world == null ? "" : _world.Text(text);

        public ushort Find(string name)
        {
            for (var i = 0; i < _entries.Count; i++)
                if (string.Equals(_entries[i].Name, name, StringComparison.Ordinal))
                    return (ushort)(i + 1);
            return _entries.Count == 0 && _world != null ? _world.Find(name) : (ushort)0;
        }

        public IEnumerable<KeyValuePair<Hash128, ushort>> Ids => _ids;

        public string NameOf(ushort id) => id >= 1 && id <= _entries.Count ? _entries[id - 1].Name : null;

        public List<ushort> Swapped { get; } = new List<ushort>();

        public static TlLibrary FromBytes(byte[] library)
        {
            var result = new TlLibrary();
            var errors = new List<string>();
            if (library == null || !result.Load(library, errors))
            {
                result.Dispose();
                throw new ArgumentException(errors.Count > 0 ? errors[0] : "Tl: no library bytes.");
            }
            result.Bytes = library;
            return result;
        }

        public Entity Publish(EntityManager manager) => PublishToWorld(manager, Entity.Null, null);

        internal void Publish(EntityManager manager, Entity entity, IReadOnlyList<ushort> swapped = null)
            => PublishToWorld(manager, entity, swapped);

        Entity PublishToWorld(EntityManager manager, Entity holder, IReadOnlyList<ushort> swapped)
        {
            if (!IsLoaded)
                throw new InvalidOperationException("Tl: the library is not loaded.");
            CheckPublisher(manager);
            using var libraries = manager.CreateEntityQuery(typeof(TimelineLibrary));
            var replacing = !libraries.IsEmptyIgnoreFilter;
            var entity = replacing ? libraries.GetSingletonEntity() : holder;
            manager.CompleteAllTrackedJobs();
            var previous = replacing ? manager.GetComponentData<TimelineLibrary>(entity) : default;
            var continuing = _publisher == manager.World && previous.Kinds.Stamp == _kinds.Stamp;
            if (_publisher != null && !continuing)
                ResetDispatch();
            var wasPublished = previous.Kinds.Publication != 0 && previous.Kinds.Publication == previous.Generation;
            var migrate = wasPublished && previous.Kinds.Stamp != _kinds.Stamp;
            using var deferredQuery = new EntityQueryBuilder(Allocator.Temp).WithAll<DeferredKindPulse>()
                .WithOptions(EntityQueryOptions.IncludeDisabledEntities).Build(manager);
            var pending = new KindIndex.PendingPulses(in previous.Kinds, in _kinds, migrate);
            try
            {
                pending.Prepare(manager, deferredQuery, previous.Generation);
                if (swapped == null && _publisher == manager.World && _publishedStamp != 0 && previous.Kinds.Stamp == _publishedStamp)
                    swapped = SwapsSincePublication();
                if (migrate)
                    MaterializePendingPulses(manager, in previous.Kinds, pending.NextKinds);
                TlTimelineSwapJob.Run(manager, _kinds, swapped, in previous.Kinds, pending.NextKinds);
                var component = Component;
                component.Generation = KindStamps.Next();
                component.Kinds.Publication = component.Generation;
                pending.RemapDeferred(manager, deferredQuery, wasPublished ? previous.Generation : 0, component.Generation, migrate);
                if (replacing)
                    manager.SetComponentData(entity, component);
                else
                {
                    if (entity == Entity.Null)
                        entity = manager.CreateEntity(typeof(TlOwnedLibraryHolder));
                    if (!manager.HasComponent<TimelineStep>(entity))
                        manager.AddComponentData(entity, new TimelineStep { Forward = true });
                    if (!manager.HasBuffer<ClosedPlayback>(entity))
                        manager.AddBuffer<ClosedPlayback>(entity);
                    manager.AddComponentData(entity, component);
                }
                pending.Commit();
                ReleaseRetired();
                _publisher = manager.World;
                _publishedEntity = entity;
                _publishedStamp = _kinds.Stamp;
                Generation = component.Generation;
                return entity;
            }
            finally { pending.Dispose(); }
        }

        void MaterializePendingPulses(EntityManager manager, in KindIndex previous, FixedList512Bytes<int> nextKinds)
        {
            var kinds = 0ul;
            for (var kind = 0; kind < nextKinds.Length; kind++)
                if (nextKinds[kind] >= 0 && (previous.Bound >> kind & 1) != 0)
                    kinds |= 1ul << kind;
            if (kinds == 0) return;
            using var query = manager.CreateEntityQuery(typeof(TimelineParams));
            var parameters = TimelineParams.Of(query, in previous);
            foreach (var materialize in _pulseMaterializers)
                materialize(manager, previous, kinds, parameters);
        }

        unsafe void ResetDispatch() => _kinds.ResetDispatch();

        void CheckPublisher(EntityManager manager)
        {
            if (_publisher != null && _publisher != manager.World && OwnsPublishedComponent())
                throw new InvalidOperationException("Tl: a library can be published in one world at a time.");
        }

        bool OwnsPublishedComponent()
        {
            if (_publisher == null || !_publisher.IsCreated)
                return false;
            var manager = _publisher.EntityManager;
            return manager.Exists(_publishedEntity) && manager.HasComponent<TimelineLibrary>(_publishedEntity) &&
                manager.GetComponentData<TimelineLibrary>(_publishedEntity).Kinds.Stamp == _publishedStamp;
        }

        IReadOnlyList<ushort> SwapsSincePublication()
        {
            if (_retired == null)
                return Array.Empty<ushort>();
            var published = _retired.Entries;
            if (published.Count == 0)
                return null;
            List<ushort> changed = null;
            for (var i = 0; i < published.Count; i++)
                if (published[i].Content != _entries[i].Content)
                    (changed ??= new List<ushort>()).Add((ushort)(i + 1));
            return changed == null ? Array.Empty<ushort>() : (IReadOnlyList<ushort>)changed;
        }

        void ReleaseRetired()
        {
            if (_retired == null)
                return;
            _retired.Kinds.Dispose();
            _retired.World.Dispose();
            _retired = null;
        }

        public bool Add(IReadOnlyList<BlobAssetReference<TlTimelineBlob>> blobs, List<string> errors)
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(TlLibrary));
            Swapped.Clear();
            var incoming = Collect(blobs, errors);
            if (incoming.Count == 0)
                return false;
            var entries = new List<Entry>(_entries);
            var tickRate = TickRate;
            var added = new List<Entry>();
            var replaced = false;
            var swapped = new List<ushort>();
            foreach (var entry in incoming)
            {
                if (tickRate == 0)
                    tickRate = entry.TickRate;
                if (entry.TickRate != tickRate)
                {
                    errors.Add("Tl: timeline '" + entry.Name + "' is baked at " + entry.TickRate + " ticks per second but the library runs at " + tickRate + "; use one tick rate for every timeline and rebake. It was not added.");
                    continue;
                }
                if (_ids.TryGetValue(entry.Asset, out var id))
                {
                    if (!SameLayout(entries[id - 1], entry))
                    {
                        errors.Add("Tl: the change to timeline '" + entry.Name + "' adds or removes a type of track, or a script changed. That cannot be swapped in while the game runs, so the earlier version of '" + entry.Name + "' keeps playing. Stop and press Play again to use the change.");
                        continue;
                    }
                    swapped.Add(id);
                    entry.Stored = entries[id - 1].Stored;
                    entries[id - 1] = entry;
                    replaced = true;
                }
                else
                    added.Add(entry);
            }
            added.Sort(Order);
            foreach (var entry in added)
            {
                entry.Stored = StoredName(entries.Count == 0 ? null : entries[entries.Count - 1].Stored, entry.Name);
                entries.Add(entry);
            }
            if (added.Count == 0 && !replaced)
                return false;
            byte[] bytes;
            try
            {
                bytes = global::Tl.LibraryAssembler.Assemble(Parts(entries), tickRate, SettingsFor(entries));
            }
            catch (InvalidOperationException e)
            {
                errors.Add(e.Message);
                return false;
            }
            if (!Load(bytes, errors))
                return false;
            _entries = entries;
            _ids.Clear();
            for (var i = 0; i < _entries.Count; i++)
                _ids[_entries[i].Asset] = (ushort)(i + 1);
            TickRate = tickRate;
            Bytes = bytes;
            Swapped.AddRange(swapped);
            return true;
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            if (OwnsPublishedComponent())
            {
                var manager = _publisher.EntityManager;
                manager.CompleteAllTrackedJobs();
                if (manager.HasComponent<TlOwnedLibraryHolder>(_publishedEntity))
                    manager.DestroyEntity(_publishedEntity);
                else
                {
                    manager.RemoveComponent<TimelineLibrary>(_publishedEntity);
                    manager.RemoveComponent<TimelineStep>(_publishedEntity);
                    manager.RemoveComponent<ClosedPlayback>(_publishedEntity);
                }
            }
            ReleaseRetired();
            _publisher = null;
            if (_world != null)
            {
                _kinds.Dispose();
                _world.Dispose();
                _world = null;
            }
            GC.SuppressFinalize(this);
        }

        List<Entry> Collect(IReadOnlyList<BlobAssetReference<TlTimelineBlob>> blobs, List<string> errors)
        {
            var seen = new Dictionary<Hash128, Entry>();
            foreach (var blob in blobs)
            {
                if (!blob.IsCreated)
                    continue;
                ref var value = ref blob.Value;
                if (seen.TryGetValue(value.Asset, out var twin))
                {
                    if (twin.Content != value.Content)
                        errors.Add("Tl: two different bakes of timeline '" + twin.Name + "' (" + value.Asset + ") are loaded; the first one is used. Rebake the SubScenes that hold it.");
                    continue;
                }
                if (_ids.TryGetValue(value.Asset, out var id) && _entries[id - 1].Content == value.Content)
                    continue;
                var next = new Hash128[value.NextAssets.Length];
                for (var i = 0; i < next.Length; i++)
                    next[i] = value.NextAssets[i];
                seen[value.Asset] = new Entry
                {
                    Asset = value.Asset,
                    Content = value.Content,
                    Name = TlTimelineBlobs.NameOf(ref value),
                    Tlb = TlTimelineBlobs.ToArray(ref value.Tlb),
                    Kinds = TlTimelineBlobs.ToArray(ref value.Kinds),
                    Next = next,
                    Sites = Sites(ref value.RefSites),
                    TickRate = value.TickRate,
                };
                ReadParams(ref value.Params, seen[value.Asset]);
            }
            var result = new List<Entry>(seen.Values);
            result.Sort(Order);
            return result;
        }

        List<global::Tl.LibraryPart> Parts(List<Entry> entries)
        {
            var ids = new Dictionary<Hash128, ushort>();
            for (var i = 0; i < entries.Count; i++)
                ids[entries[i].Asset] = (ushort)(i + 1);
            var parts = new List<global::Tl.LibraryPart>(entries.Count);
            foreach (var entry in entries)
                parts.Add(new global::Tl.LibraryPart { Name = entry.Stored, Tlb = entry.Tlb, Kinds = entry.Kinds, Next = NextId(entry, ids), Refs = RefIds(entry, ids), Params = entry.Params });
            return parts;
        }

        static void ReadParams(ref BlobArray<TlTimelineParam> chained, Entry entry)
        {
            if (chained.Length == 0)
                return;
            entry.Params = new global::Tl.LibraryParam[chained.Length];
            entry.Decls = new global::Tl.LibraryParamDecl[chained.Length];
            for (var i = 0; i < chained.Length; i++)
            {
                var name = chained[i].Name.ToString();
                entry.Params[i] = new global::Tl.LibraryParam { Name = name, Track = chained[i].Track, ClipStart = chained[i].ClipStart, FieldOffset = chained[i].FieldOffset, Width = chained[i].Width };
                entry.Decls[i] = new global::Tl.LibraryParamDecl { Name = name, Type = chained[i].Type };
            }
        }

        global::Tl.LibrarySettings SettingsFor(List<Entry> entries)
        {
            var types = new SortedDictionary<string, global::Tl.ParamType>(StringComparer.Ordinal);
            if (_settings.Params != null)
                foreach (var decl in _settings.Params)
                    types[decl.Name] = decl.Type;
            foreach (var entry in entries)
                if (entry.Decls != null)
                    foreach (var decl in entry.Decls)
                    {
                        if (types.TryGetValue(decl.Name, out var type) && type != decl.Type)
                            throw new InvalidOperationException("Tl: param '" + decl.Name + "' is a " + type + " in one timeline and a " + decl.Type + " in timeline '" + entry.Name + "'; give it one type in Project Settings > Tl and rebake.");
                        types[decl.Name] = decl.Type;
                    }
            if (types.Count == 0)
                return _settings;
            var settings = _settings;
            var decls = new List<global::Tl.LibraryParamDecl>(types.Count);
            foreach (var pair in types)
                decls.Add(new global::Tl.LibraryParamDecl { Name = pair.Key, Type = pair.Value });
            settings.Params = decls;
            return settings;
        }

        static uint[] Sites(ref BlobArray<uint> sites)
        {
            var result = new uint[sites.Length];
            for (var i = 0; i < result.Length; i++)
                result[i] = sites[i];
            return result;
        }

        static uint[] RefIds(Entry entry, Dictionary<Hash128, ushort> ids)
        {
            if (entry.Sites == null || entry.Sites.Length == 0)
                return null;
            var result = new uint[entry.Sites.Length];
            for (var i = 0; i + 1 < entry.Sites.Length; i += 2)
            {
                var local = entry.Sites[i + 1];
                result[i] = entry.Sites[i];
                result[i + 1] = local >= 1 && local <= entry.Next.Length && ids.TryGetValue(entry.Next[local - 1], out var id) ? id : 0u;
            }
            return result;
        }

        static ushort NextId(Entry entry, Dictionary<Hash128, ushort> ids)
        {
            var local = global::Tl.LibraryAssembler.NextOf(entry.Tlb);
            if (local == 0 || local > entry.Next.Length)
                return 0;
            return ids.TryGetValue(entry.Next[local - 1], out var id) ? id : (ushort)0;
        }

        bool Load(byte[] bytes, List<string> errors)
        {
            TlGeneratedBootstrap.InstallDiscoveredModules();
            global::Tl.TimelineWorld world = null;
            KindIndex kinds = default;
            var built = false;
            try
            {
                world = new global::Tl.TimelineWorld(bytes);
                kinds = KindIndex.Build(world.View, world);
                built = true;
                var registry = KindRegistry.Discover();
                kinds.Bind(registry);
                _pulseMaterializers = registry.PulseMaterializers;
            }
            catch (Exception e) when (e is ArgumentException || e is InvalidOperationException)
            {
                if (built)
                    kinds.Dispose();
                world?.Dispose();
                errors.Add("Tl: the timeline library could not be loaded: " + e.Message);
                return false;
            }
            if (_world != null)
            {
                if (_kinds.Stamp == _publishedStamp)
                    _retired = new PublishedTables { World = _world, Kinds = _kinds, Entries = _entries };
                else
                {
                    _kinds.Dispose();
                    _world.Dispose();
                }
            }
            _world = world;
            _kinds = kinds;
            Generation = kinds.Stamp;
            return true;
        }

        static bool SameLayout(Entry before, Entry after)
        {
            global::Tl.KindPayload a, b;
            try
            {
                a = global::Tl.KindPayload.Read(before.Kinds, before.Name);
                b = global::Tl.KindPayload.Read(after.Kinds, after.Name);
            }
            catch (InvalidOperationException)
            {
                return false;
            }
            if (a == null || b == null)
                return (a == null || a.KindMask == 0) && (b == null || b.KindMask == 0);
            return a.KindMask == b.KindMask && a.SameCatalog(b);
        }

        static string StoredName(string previous, string name)
        {
            var stored = name;
            var prefixLength = 0;
            while (previous != null && string.CompareOrdinal(stored, previous) <= 0)
            {
                if (prefixLength < previous.Length && previous[prefixLength] > Later)
                    return previous + Later;
                stored = Later + stored;
                prefixLength++;
            }
            return stored;
        }

        static int Order(Entry a, Entry b)
        {
            var byName = string.CompareOrdinal(a.Name, b.Name);
            return byName != 0 ? byName : Compare(a.Asset, b.Asset);
        }

        static int Compare(Hash128 a, Hash128 b)
        {
            var x = a.Value;
            var y = b.Value;
            if (x.x != y.x) return x.x.CompareTo(y.x);
            if (x.y != y.y) return x.y.CompareTo(y.y);
            if (x.z != y.z) return x.z.CompareTo(y.z);
            return x.w.CompareTo(y.w);
        }
    }
}
