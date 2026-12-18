using System.Collections.Generic;
using Unity.Collections;
using Unity.Entities;

namespace Tl.Unity
{
    [UpdateInGroup(typeof(InitializationSystemGroup))]
    [UpdateAfter(typeof(TlLibrarySystem))]
    public partial struct TlTimelineRegisterSystem : ISystem
    {
        EntityQuery _pending;
        EntityQuery _changed;
        EntityQuery _store;
        EntityQuery _published;

        public void OnCreate(ref SystemState state)
        {
            _pending = TlTimelineQueries.Pending(ref state);
            _changed = new EntityQueryBuilder(Allocator.Temp).WithAllRW<TlTimelineSet>().WithOptions(EntityQueryOptions.IgnoreComponentEnabledState).Build(ref state);
            _changed.SetChangedVersionFilter(ComponentType.ReadWrite<TlTimelineSet>());
            _store = state.GetEntityQuery(ComponentType.ReadOnly<TlLibraryHandle>());
            _published = state.GetEntityQuery(ComponentType.ReadOnly<TimelineLibrary>());
            state.RequireForUpdate(_store);
            state.RequireForUpdate<TlTimelineSet>();
        }

        public void OnUpdate(ref SystemState state)
        {
            if (_pending.IsEmpty && _changed.IsEmpty)
                return;
            var manager = state.EntityManager;
            manager.CompleteAllTrackedJobs();
            var entities = Collect(manager);
            if (entities.Length == 0)
                return;
            var holder = _store.GetSingletonEntity();
            var library = manager.GetComponentData<TlLibraryHandle>(holder).Library;
            var blobs = new List<BlobAssetReference<TlTimelineBlob>>();
            foreach (var entity in entities)
            {
                var set = manager.GetBuffer<TlTimelineSet>(entity);
                for (var i = 0; i < set.Length; i++)
                    blobs.Add(set[i].Blob);
            }
            var errors = new List<string>();
            if (library.Add(blobs, errors) || library.HasUnpublishedRevision)
                Publish(manager, holder, library, errors);
            foreach (var error in errors)
                UnityEngine.Debug.LogError(error);
            foreach (var entity in entities)
            {
                var set = manager.GetBuffer<TlTimelineSet>(entity);
                for (var i = 0; i < set.Length; i++)
                {
                    var element = set[i];
                    element.Id = element.Blob.IsCreated ? library.IdOf(element.Blob.Value.Asset) : (ushort)0;
                    set[i] = element;
                }
                manager.SetComponentEnabled<TlUnregistered>(entity, false);
            }
        }

        NativeList<Entity> Collect(EntityManager manager)
        {
            var result = new NativeList<Entity>(Allocator.Temp);
            var pending = _pending.ToEntityArray(Allocator.Temp);
            result.AddRange(pending);
            var changed = _changed.ToEntityArray(Allocator.Temp);
            foreach (var entity in changed)
            {
                if (pending.Contains(entity))
                    continue;
                var set = manager.GetBuffer<TlTimelineSet>(entity, true);
                for (var i = 0; i < set.Length; i++)
                {
                    if (set[i].Id == 0 && set[i].Blob.IsCreated)
                    {
                        result.Add(entity);
                        break;
                    }
                }
            }
            return result;
        }

        void Publish(EntityManager manager, Entity holder, TlLibrary library, List<string> errors)
        {
            if (!manager.HasComponent<TimelineLibrary>(holder) && !_published.IsEmptyIgnoreFilter)
            {
                errors.Add("Tl: this world already has a timeline library made by other code; the timelines baked into SubScenes are not used.");
                return;
            }
            library.Publish(manager, holder);
            var index = manager.GetComponentData<TlLibraryIndex>(holder);
            index.Ids.Clear();
            foreach (var pair in library.Ids)
                index.Ids[pair.Key] = pair.Value;
            index.Names.Clear();
            for (var id = 1; id <= library.Count && id <= ushort.MaxValue; id++)
            {
                var name = library.NameOf((ushort)id);
                if (string.IsNullOrEmpty(name))
                    continue;
                if (System.Text.Encoding.UTF8.GetByteCount(name) > FixedString64Bytes.UTF8MaxLengthInBytes)
                {
                    UnityEngine.Debug.LogWarning("Tl: timeline '" + name + "' has a name longer than " + FixedString64Bytes.UTF8MaxLengthInBytes + " bytes, so code cannot start it by name. Shorten the name, or start it by its asset (TlBaking.GetTimeline).");
                    continue;
                }
                var key = new FixedString64Bytes(name);
                if (!index.Names.ContainsKey(key))
                    index.Names[key] = (ushort)id;
            }
        }
    }
}
