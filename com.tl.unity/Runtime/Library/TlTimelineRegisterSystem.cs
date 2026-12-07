using System.Collections.Generic;
using Unity.Collections;
using Unity.Entities;

namespace Tl.Unity
{
    [UpdateInGroup(typeof(InitializationSystemGroup))]
    [UpdateAfter(typeof(TlLibrarySystem))]
    public unsafe partial struct TlTimelineRegisterSystem : ISystem
    {
        EntityQuery _pending;
        EntityQuery _changed;
        EntityQuery _store;
        EntityQuery _published;
        EntityQuery _playbacks;
        BufferTypeHandle<Playback> _playbackHandle;
        BufferTypeHandle<PlaybackSideState> _sideHandle;
        BufferTypeHandle<PlaybackCrossing> _crossingHandle;
        BufferTypeHandle<DeferredKindPulse> _deferredHandle;
        BufferTypeHandle<KindEntryProvenance> _provenanceHandle;
        ComponentTypeHandle<TimelinePlaying> _playingHandle;
        ComponentTypeHandle<TimelineClock> _clockHandle;

        public void OnCreate(ref SystemState state)
        {
            _pending = TlTimelineQueries.Pending(ref state);
            _changed = new EntityQueryBuilder(Allocator.Temp).WithAllRW<TlTimelineSet>().WithOptions(EntityQueryOptions.IgnoreComponentEnabledState).Build(ref state);
            _changed.SetChangedVersionFilter(ComponentType.ReadWrite<TlTimelineSet>());
            _store = state.GetEntityQuery(ComponentType.ReadOnly<TlLibraryHandle>());
            _published = state.GetEntityQuery(ComponentType.ReadOnly<TimelineLibrary>());
            _playbacks = new EntityQueryBuilder(Allocator.Temp).WithAllRW<Playback>().WithOptions(EntityQueryOptions.IgnoreComponentEnabledState).Build(ref state);
            _playbackHandle = state.GetBufferTypeHandle<Playback>(false);
            _sideHandle = state.GetBufferTypeHandle<PlaybackSideState>(false);
            _crossingHandle = state.GetBufferTypeHandle<PlaybackCrossing>(false);
            _deferredHandle = state.GetBufferTypeHandle<DeferredKindPulse>(false);
            _provenanceHandle = state.GetBufferTypeHandle<KindEntryProvenance>(false);
            _playingHandle = state.GetComponentTypeHandle<TimelinePlaying>(false);
            _clockHandle = state.GetComponentTypeHandle<TimelineClock>(true);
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
            var wasPublished = manager.HasComponent<TimelineLibrary>(holder);
            if (library.Add(blobs, errors) && Publish(manager, holder, library, errors) && wasPublished)
                Swap(ref state, manager.GetComponentData<TimelineLibrary>(holder), library);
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

        void Swap(ref SystemState state, TimelineLibrary published, TlLibrary library)
        {
            var ids = new NativeArray<ushort>(library.Swapped.Count, Allocator.Temp);
            for (var i = 0; i < ids.Length; i++)
                ids[i] = library.Swapped[i];
            var manager = state.EntityManager;
            var index = published.Kinds;
            var handles = default(KindHandleSet);
            for (var k = 0; k < index.KindCount; k++)
            {
                if ((index.Bound & (1ul << k)) == 0) continue;
                KindHandleSet.Put(ref handles, k, manager.GetDynamicComponentTypeHandle(index.EntryTypes[k]), manager.GetDynamicComponentTypeHandle(index.ActiveTypes[k]));
            }
            _playbackHandle.Update(ref state);
            _sideHandle.Update(ref state);
            _crossingHandle.Update(ref state);
            _deferredHandle.Update(ref state);
            _provenanceHandle.Update(ref state);
            _playingHandle.Update(ref state);
            _clockHandle.Update(ref state);
            var dense = TimelineTicks.Dense(manager);
            new TlTimelineSwapJob
            {
                Index = index,
                PlaybackHandle = _playbackHandle,
                PlayingHandle = _playingHandle,
                SideHandle = _sideHandle,
                CrossingHandle = _crossingHandle,
                DeferredHandle = _deferredHandle,
                ProvenanceHandle = _provenanceHandle,
                ClockHandle = _clockHandle,
                Space = dense.Space,
                DenseClock = dense.Clock,
                Handles = handles,
                Swapped = ids,
            }.Run(_playbacks);
        }

        bool Publish(EntityManager manager, Entity holder, TlLibrary library, List<string> errors)
        {
            if (!manager.HasComponent<TimelineLibrary>(holder))
            {
                if (!_published.IsEmptyIgnoreFilter)
                {
                    errors.Add("Tl: this world already has a timeline library made by other code; the timelines baked into SubScenes are not used.");
                    return false;
                }
                manager.AddComponentData(holder, new TimelineStep { Forward = true });
                manager.AddBuffer<ClosedPlayback>(holder);
                manager.AddComponentData(holder, library.Component);
            }
            else
                manager.SetComponentData(holder, library.Component);
            var index = manager.GetComponentData<TlLibraryIndex>(holder);
            index.Ids.Clear();
            foreach (var pair in library.Ids)
                index.Ids[pair.Key] = pair.Value;
            return true;
        }
    }
}
