using System;
using System.Collections.Generic;
using System.Linq;
using Tl.Gen.Tlb;
using Unity.Entities;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;

namespace Tl.Unity.Editor
{
    public sealed class TlDirectorBaker : Baker<PlayableDirector>
    {
        public override void Bake(PlayableDirector director)
        {
            var alsoPlays = GetComponent<TlAlsoPlays>();
            var timelines = TlDirectorTimelines.Collect(this, director, alsoPlays);
            if (timelines.Count == 0)
                return;
            var entity = GetEntity(TransformUsageFlags.Dynamic);
            var added = new HashSet<ComponentType>
            {
                ComponentType.ReadWrite<TlTimelineSet>(),
                ComponentType.ReadWrite<Playback>(),
                ComponentType.ReadWrite<PlaybackSideState>(),
                ComponentType.ReadWrite<PlaybackCrossing>(),
                ComponentType.ReadWrite<DeferredKindPulse>(),
                ComponentType.ReadWrite<TimelineRequest>(),
                ComponentType.ReadWrite<TimelinePlaying>(),
                ComponentType.ReadWrite<TimelineHorizon>(),
                ComponentType.ReadWrite<TlUnregistered>(),
                ComponentType.ReadWrite<TlPlayOnAwake>(),
                ComponentType.ReadWrite<TlAlsoPlayOnAwake>(),
            };
            var baker = new TlBaker(this, entity, added, director);
            var rate = TlProjectSettings.instance.TicksPerSecond;
            BakeKinds catalog;
            try
            {
                catalog = TlTimelinePacker.Catalog;
            }
            catch (Exception error)
            {
                Debug.LogError("Tl could not prepare the timelines on " + director.name + ": " + error.Message, director);
                return;
            }
            var blobs = new List<BlobAssetReference<TlTimelineBlob>>();
            var packed = new List<TimelineAsset>();
            var mask = 0UL;
            foreach (var timeline in timelines)
            {
                try
                {
                    var blob = TlTimelinePacker.Pack(timeline, rate, catalog, ref baker, director, out var reached);
                    AddBlobAsset(ref blob, out _);
                    blobs.Add(blob);
                    packed.Add(timeline);
                    mask |= reached;
                }
                catch (Exception error)
                {
                    Debug.LogError("Tl could not prepare " + timeline.name + " on " + director.name + ": " + error.Message, director);
                }
            }
            if (blobs.Count == 0)
                return;
            var set = AddBuffer<TlTimelineSet>(entity);
            foreach (var blob in blobs)
                set.Add(new TlTimelineSet { Blob = blob });
            AddBuffer<Playback>(entity);
            AddBuffer<PlaybackSideState>(entity);
            AddBuffer<PlaybackCrossing>(entity);
            AddBuffer<DeferredKindPulse>(entity);
            AddBuffer<TimelineRequest>(entity);
            AddComponent<TimelinePlaying>(entity);
            SetComponentEnabled<TimelinePlaying>(entity, false);
            AddComponent<TimelineHorizon>(entity);
            AddComponent<TlUnregistered>(entity);
            var playable = director.playableAsset as TimelineAsset;
            var playableOnAwake = director.playOnAwake || alsoPlays != null && playable != null && alsoPlays.PlayOnAwake.Contains(playable);
            var playableSlot = playableOnAwake ? packed.IndexOf(playable) : -1;
            var alsoSlots = new List<int>();
            if (alsoPlays != null)
                foreach (var alsoTimeline in alsoPlays.Timelines.Concat(alsoPlays.PlayOnAwake))
                {
                    var slot = alsoTimeline == null || !alsoPlays.PlayOnAwake.Contains(alsoTimeline) ? -1 : packed.IndexOf(alsoTimeline);
                    if (slot >= 0 && slot != playableSlot && !alsoSlots.Contains(slot))
                        alsoSlots.Add(slot);
                }
            if (playableSlot >= 0 || alsoSlots.Count > 0)
                AddComponent(entity, new TlPlayOnAwake { Slot = playableSlot, At = playableSlot >= 0 ? (ushort)Math.Min(ushort.MaxValue, TlTimelinePacker.Ticks(director.initialTime, rate)) : (ushort)0 });
            if (alsoSlots.Count > 0)
            {
                var alsoOnAwakeSlots = AddBuffer<TlAlsoPlayOnAwake>(entity);
                foreach (var slot in alsoSlots)
                    alsoOnAwakeSlots.Add(new TlAlsoPlayOnAwake { Slot = slot });
            }
            TlKindBaking.AddReached(this, entity, mask, catalog.Names, added, director.name);
        }
    }
}
