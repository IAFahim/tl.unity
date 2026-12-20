using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using Tl.Generated;
using ForceContract;
using Tl.Unity.Editor;
using Unity.Burst;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.TestTools;
using System.Text.RegularExpressions;
using UnityEngine.Timeline;

namespace Tl.Unity.Tracks.Tests
{
    public class TlTimelineTests
    {
        readonly List<UnityEngine.Object> _made = new List<UnityEngine.Object>();

        [TearDown]
        public void TearDown()
        {
            foreach (var made in _made)
                if (made != null)
                    UnityEngine.Object.DestroyImmediate(made);
            _made.Clear();
        }

        [Test]
        public void TheMenuStubBecomesARealForceTrackInOneUndoStep()
        {
            var timeline = Timeline("Push");
            Undo.IncrementCurrentGroup();
            var stub = timeline.CreateTrack<TestForceMenu>(null, "Force");
            new TlMenuTrackEditor().OnCreate(stub, null);
            var tracks = timeline.GetOutputTracks().ToList();
            Assert.AreEqual(1, tracks.Count);
            var track = tracks[0] as TlTrack;
            Assert.IsNotNull(track, "the stub was replaced by a TlTrack");
            Assert.AreEqual("Force", track.name);
            Assert.IsInstanceOf<ForceContract_ForceClip_TlData>(track.Template);
            Undo.PerformUndo();
            Assert.AreEqual(0, timeline.GetOutputTracks().Count(), "one undo removes the whole add");
        }

        [Test]
        public void ANewClipGetsForceValuesAndTheForceLabel()
        {
            var track = ForceTrack(Timeline("Push"));
            var clip = track.CreateClip<TlClip>();
            Assert.AreEqual("Force", clip.displayName);
            var data = ((TlClip)clip.asset).Data as ForceContract_ForceClip_TlData;
            Assert.IsNotNull(data);
            Assert.AreEqual(1f, data.Falloff.Evaluate(0f), 1e-5f);
            Assert.AreEqual(0f, data.Falloff.Evaluate(1f), 1e-5f);
        }

        [Test]
        public void TheClipInspectorDrawsThePlainFieldsOfTheClip()
        {
            var track = ForceTrack(Timeline("Push"));
            var clip = track.CreateClip<TlClip>();
            var serialized = new SerializedObject(clip.asset);
            var data = serialized.FindProperty(nameof(TlClip.Data));
            var names = new List<string>();
            var end = data.GetEndProperty();
            var field = data.Copy();
            var enter = true;
            while (field.NextVisible(enter) && !SerializedProperty.EqualContents(field, end))
            {
                enter = false;
                names.Add(field.displayName);
            }
            CollectionAssert.AreEqual(new[] { "Direction", "Strength", "Falloff" }, names);
            Assert.AreEqual(typeof(TlClipEditor), EditorTypeFor(clip.asset));
        }

        [Test]
        public void TheDirectorBakerAddsEverythingTheForceTrackNeeds()
        {
            var timeline = Timeline("Push");
            Clip(ForceTrack(timeline), 0, 2, 4f);
            var director = Director("Cube", timeline);
            using var baked = new Baked(director.gameObject);
            var entities = baked.World.EntityManager;
            var entity = baked.Single<TlTimelineSet>();
            Assert.IsTrue(entities.HasComponent<Force>(entity), "Force (ForceKind.Apply writes it)");
            Assert.IsTrue(entities.HasBuffer<ForceLog>(entity), "ForceLog (ForceBaking)");
            Assert.IsTrue(entities.HasComponent<ForceFalloff>(entity), "ForceFalloff (ForceBaking)");
            var falloff = entities.GetComponentData<ForceFalloff>(entity).Curve;
            ref var curve = ref falloff.Value;
            Assert.AreEqual(TlCurve.Samples, curve.Samples.Length);
            Assert.AreEqual(1f, curve.Samples[0], 1e-5f);
            Assert.AreEqual(0f, curve.Samples[TlCurve.Samples - 1], 1e-5f);
            var kind = TimelineKindSets.Registry[TimelineKindSets.Registry.IndexOf("ForceContract.ForceKind")];
            CollectionAssert.Contains(kind.Columns, typeof(Force), "the kind bake adds Force even without ForceBaking");
            Assert.IsTrue(entities.HasComponent(entity, ComponentType.ReadWrite(kind.Entry)), "ForceKind entry buffer");
            Assert.IsFalse(entities.IsComponentEnabled(entity, ComponentType.ReadWrite(kind.Active)), "ForceKind starts inactive");
            Assert.IsTrue(entities.HasBuffer<Playback>(entity));
            Assert.IsTrue(entities.HasBuffer<TimelineRequest>(entity));
            Assert.IsFalse(entities.IsComponentEnabled<TimelinePlaying>(entity));
            Assert.IsTrue(entities.IsComponentEnabled<TlUnregistered>(entity));
            Assert.IsTrue(entities.IsComponentEnabled<TlPlayOnAwake>(entity));
            var set = entities.GetBuffer<TlTimelineSet>(entity);
            Assert.AreEqual(1, set.Length);
            var reference = set[0].Blob;
            ref var blob = ref reference.Value;
            Assert.AreEqual("Push", TlTimelineBlobs.NameOf(ref blob));
            Assert.AreEqual(TlProjectSettings.instance.TicksPerSecond, blob.TickRate);
            Assert.AreEqual(60u, blob.TickRate, "the default project setting is 60 ticks per second");
            Assert.Greater(blob.Tlb.Length, 0);
            Assert.Greater(blob.Kinds.Length, 0);
        }

        [Test]
        public void TheTimelineKindsFitTlsLimitAndKeepEveryPackKind()
        {
            var registry = TimelineKindSets.Registry;
            var timelineKinds = TlTimelinePacker.Catalog.Names;
            Assert.LessOrEqual(timelineKinds.Count, 64, "Tl allows 64 kinds");
            for (var k = 0; k < registry.Count; k++)
                if (registry.SourceOf(k).Contains(".Pack."))
                    CollectionAssert.Contains(timelineKinds, registry[k].Name, "a pack kind is always a timeline kind");
            if (registry.Count <= 64)
                Assert.AreEqual(registry.Count, timelineKinds.Count, "while every kind fits, the test fixtures' kinds are timeline kinds too");
        }

        [Test]
        public void EachAutoKindAddsOnlyTheColumnsItsOwnApplyWrites()
        {
            var registry = TimelineKindSets.Registry;
            var glow = registry[registry.IndexOf("AutoKinds.GlowKind")];
            var chime = registry[registry.IndexOf("AutoKinds.ChimeKind")];
            CollectionAssert.AreEqual(new[] { typeof(AutoKinds.Glow) }, glow.Columns);
            CollectionAssert.AreEqual(new[] { typeof(AutoKinds.Chime) }, chime.Columns);
            var timeline = Timeline("GlowOnly");
            var track = timeline.CreateTrack<TlTrack>(null, "Glow");
            track.Template = new AutoKinds_GlowClip_TlData();
            var clip = track.CreateClip<TlClip>();
            clip.start = 0;
            clip.duration = 1;
            using var baked = new Baked(Director("Lamp", timeline).gameObject);
            var entities = baked.World.EntityManager;
            var entity = baked.Single<TlTimelineSet>();
            Assert.IsTrue(entities.HasComponent<AutoKinds.Glow>(entity), "the Glow kind adds Glow");
            Assert.IsTrue(entities.HasComponent(entity, ComponentType.ReadWrite(glow.Entry)));
            Assert.IsFalse(entities.HasComponent<AutoKinds.Chime>(entity), "an unrelated kind adds nothing");
            Assert.IsFalse(entities.HasComponent(entity, ComponentType.ReadWrite(chime.Entry)));
        }

        [Test]
        public void ClipStartEventsOfAnAutoTrackReachTheTimelineEventBuffer()
        {
            var registry = TimelineKindSets.Registry;
            CollectionAssert.Contains(registry.EventBuffers, typeof(TimelineEvent<AutoKinds.Ding>));
            var system = Type.GetType("Tl.Generated.TlAuto_Tl_Unity_AutoKinds_Jobs, Tl.Unity.AutoKinds");
            Assert.IsNotNull(system, "the auto kind system of the fixture");
            var timeline = Timeline("Chimes");
            var track = timeline.CreateTrack<TlTrack>(null, "Chime");
            track.Template = new AutoKinds_ChimeClip_TlData();
            var clip = track.CreateClip<TlClip>();
            clip.start = 0;
            clip.duration = 1;
            using var baked = new Baked(Director("Bell", timeline).gameObject);
            var entity = baked.Single<TlTimelineSet>();
            Assert.IsTrue(baked.World.EntityManager.HasBuffer<TimelineEvent<AutoKinds.Ding>>(entity), "the bell gets the Ding event buffer");
        }

        [TestCase(false)]
        [TestCase(true)]
        public void OnlyEditorBakesIncludeEventPayloadsFromTestAssemblies(bool forPlayer)
        {
            var timeline = Timeline("BuildEvents");
            timeline.CreateTrack<TlTrack>(null, "Clock");
            timeline.durationMode = TimelineAsset.DurationMode.FixedLength;
            timeline.fixedDuration = 1;
            using var baked = new Baked(forPlayer, Director("Clock", timeline).gameObject);
            var entity = baked.Single<TlTimelineSet>();
            Assert.AreEqual(!forPlayer, baked.World.EntityManager.HasBuffer<TimelineEvent<AutoKinds.Ding>>(entity));
        }

        [Test]
        public void KindFreeSceneRowsAdvanceAndRaiseClipEvents()
        {
            var timeline = Timeline("KindFree");
            var track = timeline.CreateTrack<TlTrack>(null, "Toll");
            track.Template = new AutoKinds_TollClip_TlData();
            var clip = track.CreateClip<TlClip>();
            clip.start = 2 / 60.0;
            clip.duration = 3 / 60.0;
            ((AutoKinds_TollClip_TlData)((TlClip)clip.asset).Data).Rings = 17;
            using var library = PackTestLibrary(timeline);
            Assert.AreEqual(0, library.Component.Kinds.KindCount);

            using var world = new World("KindFreeScene");
            var entities = world.EntityManager;
            library.Publish(entities);
            var scene = new TlSceneData();
            scene.Entities.Add(new TlSceneData.EntityData());
            var row = TlSceneRun.Spawn(entities, scene)[0];
            Assert.IsTrue(entities.HasComponent<TimelinePlaying>(row));
            entities.AddBuffer<TimelineEvent<AutoKinds.Ding>>(row);
            entities.GetBuffer<TimelineRequest>(row).Add(TimelineRequest.Start(0, library.Find("KindFree")));

            var requests = world.CreateSystem<TimelineRequestSystem>();
            var advance = world.CreateSystem<TimelineAdvanceSystem>();
            var kinds = world.CreateSystem<TimelineKindTickSystem>();
            var jobs = typeof(AutoKinds.TollTrack).Assembly.GetType("Tl.Generated.TlAuto_Tl_Unity_AutoKinds_Jobs", true);
            var events = world.CreateSystem(typeof(TlKindSystem<>).MakeGenericType(jobs));
            for (var tick = 1; tick <= 3; tick++)
            {
                requests.Update(world.Unmanaged);
                advance.Update(world.Unmanaged);
                kinds.Update(world.Unmanaged);
                events.Update(world.Unmanaged);
                entities.CompleteAllTrackedJobs();
                Assert.AreEqual(tick, entities.GetBuffer<Playback>(row)[0].Tick);
                Assert.AreEqual(tick == 2 ? "17" : "", Rings(entities.GetBuffer<TimelineEvent<AutoKinds.Ding>>(row), static ding => ding.Rings));
            }
        }

        [Test]
        public void ADeferredLocalInterruptionKeepsTheDirectionOfTheStop()
        {
            var timeline = Timeline("ReversedFade");
            var track = timeline.CreateTrack<TlTrack>(null, "Fade");
            track.Template = new AutoKinds_FadeClip_TlData();
            var clip = track.CreateClip<TlClip>();
            clip.start = 0;
            clip.duration = 1;
            using var library = PackTestLibrary(timeline, typeof(AutoKinds.FadeTrack).Assembly);
            using var world = new World("LocalInterruption");
            var entities = world.EntityManager;
            library.Publish(entities);
            var row = entities.CreateEntity(typeof(Playback), typeof(TimelineRequest), typeof(TimelinePlaying), typeof(AutoKinds.Lamp));
            var reach = world.CreateSystem<TlKindReachSystem>();
            var tick = world.CreateSystem<TimelineKindTickSystem>();
            var jobs = typeof(AutoKinds.FadeTrack).Assembly.GetType("Tl.Generated.TlAuto_Tl_Unity_AutoKinds_Jobs", true);
            var apply = world.CreateSystem(typeof(TlKindSystem<>).MakeGenericType(jobs));
            void Step(bool dispatch)
            {
                reach.Update(world.Unmanaged);
                tick.Update(world.Unmanaged);
                if (dispatch) apply.Update(world.Unmanaged);
                entities.CompleteAllTrackedJobs();
            }
            var timelineId = library.Find("ReversedFade");
            entities.GetBuffer<TimelineRequest>(row).Add(TimelineRequest.Start(0, timelineId, 4));
            Step(true);
            entities.GetBuffer<TimelineRequest>(row).Add(TimelineRequest.Reverse(0, timelineId, true));
            Step(true);
            entities.GetBuffer<TimelineRequest>(row).Add(TimelineRequest.Stop(0, timelineId));
            Step(false);
            Assert.AreEqual(0, entities.GetComponentData<AutoKinds.Lamp>(row).Ends);
            using var step = entities.CreateEntityQuery(typeof(TimelineStep));
            step.SetSingleton(new TimelineStep { Forward = false });
            Step(true);
            Assert.AreEqual(-1, entities.GetComponentData<AutoKinds.Lamp>(row).Ends);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void EachPendingPulseUsesItsOriginalFrameAndTheCurrentRow(bool publish)
        {
            var timeline = Timeline("Echo");
            var clips = new List<AutoKinds_EchoClip_TlData>();
            for (var i = 0; i < 2; i++)
            {
                var track = timeline.CreateTrack<TlTrack>(null, "Echo" + i);
                track.Template = new AutoKinds_EchoClip_TlData();
                var clip = track.CreateClip<TlClip>();
                clip.start = 0;
                clip.duration = 1;
                var data = (AutoKinds_EchoClip_TlData)((TlClip)clip.asset).Data;
                data.Factor = 1;
                clips.Add(data);
            }
            var assembly = typeof(AutoKinds.EchoTrack).Assembly;
            using var original = PackTestLibrary(timeline, assembly);
            foreach (var clip in clips) clip.Factor = 9;
            using var changed = PackTestLibrary(timeline, assembly);
            using var world = new World("RowPulse");
            var entities = world.EntityManager;
            original.Publish(entities);
            var row = entities.CreateEntity(typeof(Playback), typeof(TimelineRequest), typeof(TimelinePlaying), typeof(AutoKinds.Chime));
            entities.SetComponentData(row, new AutoKinds.Chime { Count = 1 });
            var reach = world.CreateSystem<TlKindReachSystem>();
            var tick = world.CreateSystem<TimelineKindTickSystem>();
            var jobs = assembly.GetType("Tl.Generated.TlAuto_Tl_Unity_AutoKinds_Jobs", true);
            var apply = world.CreateSystem(typeof(TlKindSystem<>).MakeGenericType(jobs));
            entities.GetBuffer<TimelineRequest>(row).Add(TimelineRequest.Start(0, original.Find("Echo")));
            reach.Update(world.Unmanaged);
            tick.Update(world.Unmanaged);
            entities.CompleteAllTrackedJobs();
            Assert.AreEqual(2, entities.GetBuffer<AutoKinds.ChimeKindEntry>(row, true).Length);
            if (publish) changed.Publish(entities);
            Assert.AreEqual(1, entities.GetComponentData<AutoKinds.Chime>(row).Count);
            apply.Update(world.Unmanaged);
            entities.CompleteAllTrackedJobs();
            Assert.AreEqual(4, entities.GetComponentData<AutoKinds.Chime>(row).Count);
            Assert.AreEqual(0, entities.GetBuffer<AutoKinds.ChimeKindEntry>(row, true).Length);
            Assert.AreEqual(0, entities.GetBuffer<KindEntryProvenance>(row, true).Length);
        }

        static TlLibrary PackTestLibrary(TimelineAsset timeline, params Assembly[] kindSources)
        {
            var catalog = global::Tl.Gen.Tlb.LibraryBake.Kinds(kindSources);
            var baker = new TlBaker(null, Entity.Null, new HashSet<ComponentType>(), null);
            using var blob = TlTimelinePacker.Pack(timeline, 60, catalog, ref baker, timeline, out _);
            using var library = new TlLibrary();
            var errors = new List<string>();
            Assert.IsTrue(library.Add(new[] { blob }, errors), string.Join("\n", errors));
            return TlLibrary.FromBytes(library.Bytes);
        }

        [Test]
        public void TheMarkerMenuStubBecomesATlMarkerInOneUndoStep()
        {
            var timeline = Timeline("Bells");
            timeline.CreateMarkerTrack();
            Undo.IncrementCurrentGroup();
            var stub = timeline.markerTrack.CreateMarker<TestBellMenu>(0.5);
            new TlMenuMarkerEditor().OnCreate(stub, null);
            var markers = timeline.markerTrack.GetMarkers().ToList();
            Assert.AreEqual(1, markers.Count);
            var marker = markers[0] as TlMarker;
            Assert.IsNotNull(marker, "the stub was replaced by a TlMarker");
            Assert.AreEqual(0.5, marker.time, 1e-9);
            Assert.AreEqual("Bell", marker.name);
            Assert.IsInstanceOf<AutoKinds_Bell_TlMarkerData>(marker.Data);
            Undo.PerformUndo();
            Assert.AreEqual(0, timeline.markerTrack.GetMarkers().Count(), "one undo removes the whole add");
        }

        [Test]
        public void MarkersPlacedInTheTimelineReachTheKindJobAtTheirTicks()
        {
            var timeline = Timeline("Bells");
            timeline.CreateMarkerTrack();
            var stub = timeline.markerTrack.CreateMarker<TestBellMenu>(0.5);
            new TlMenuMarkerEditor().OnCreate(stub, null);
            ((AutoKinds_Bell_TlMarkerData)timeline.markerTrack.GetMarkers().OfType<TlMarker>().Single().Data).Rings = 3;
            var track = timeline.CreateTrack<TlTrack>(null, "Chime");
            track.Template = new AutoKinds_ChimeClip_TlData();
            var onTrack = track.CreateMarker<TlMarker>(1.0);
            onTrack.Data = new AutoKinds_Bell_TlMarkerData { Rings = 4 };
            using var baked = new Baked(Director("Bell", timeline).gameObject);
            var entities = baked.World.EntityManager;
            var entity = baked.Single<TlTimelineSet>();
            Assert.IsTrue(entities.HasComponent<AutoKinds.Chime>(entity), "a timeline with only markers still adds the kind they pulse");
            var live = new LiveWorld(baked.World, false, typeof(TlKindSystem<>).MakeGenericType(Type.GetType("Tl.Generated.TlAuto_Tl_Unity_AutoKinds_Jobs, Tl.Unity.AutoKinds", true)));
            var rang = new List<string>();
            var last = 0;
            for (var step = 0; step < 90; step++)
            {
                live.Step(1);
                var count = entities.GetComponentData<AutoKinds.Chime>(entity).Count;
                if (count != last)
                    rang.Add(entities.GetBuffer<Playback>(entity)[0].Tick + ":" + count);
                last = count;
            }
            CollectionAssert.AreEqual(new[] { "30:3", "60:7" }, rang, string.Join(", ", rang));
        }

        [Test]
        public void APausedBothKindKeepsItsLastValueWhenReenabledAsInDotNet()
        {
            var timeline = Timeline("PausedDoubleJump");
            var track = timeline.CreateTrack<TlTrack>(null, "DoubleJump");
            track.Template = new AutoKinds_DoubleJumpClip_TlData();
            var window = track.CreateClip<TlClip>();
            window.start = 0;
            window.duration = 1;
            ((AutoKinds_DoubleJumpClip_TlData)((TlClip)window.asset).Data).Allowed = true;
            using var baked = new Baked(Director("Player", timeline).gameObject);
            var entities = baked.World.EntityManager;
            var player = baked.Single<TlTimelineSet>();
            var live = new LiveWorld(baked.World, false, typeof(TlKindSystem<>).MakeGenericType(Type.GetType("Tl.Generated.TlAuto_Tl_Unity_AutoKinds_Jobs, Tl.Unity.AutoKinds", true)));
            var trace = new bool[5];

            live.Step(1);
            trace[0] = Allowed();
            Assert.AreEqual(0, entities.GetBuffer<AutoKinds.DoubleJumpWithIdleKindEntry>(player, true).Length);
            Assert.IsTrue(entities.IsComponentEnabled<AutoKinds.DoubleJumpWithIdleKindActive>(player));
            var id = entities.GetBuffer<TlTimelineSet>(player, true)[0].Id;
            entities.GetBuffer<TimelineRequest>(player).Add(TimelineRequest.Pause(0, id));
            live.Step(1);
            trace[1] = Allowed();
            Assert.IsFalse(entities.IsComponentEnabled<TimelinePlaying>(player));
            entities.SetComponentEnabled<AutoKinds.DoubleJumpWithIdleKindEnabled>(player, false);
            live.Step(1);
            trace[2] = Allowed();
            entities.SetComponentEnabled<AutoKinds.DoubleJumpWithIdleKindEnabled>(player, true);
            live.Step(1);
            trace[3] = Allowed();
            entities.GetBuffer<TimelineRequest>(player).Add(TimelineRequest.Stop(0, id));
            live.Step(1);
            trace[4] = Allowed();

            CollectionAssert.AreEqual(new[] { true, true, true, true, false }, trace);

            bool Allowed() => entities.GetComponentData<AutoKinds.Abilities>(player).CanDoubleJumpWithIdle;
        }

        [Test]
        public void AKindsIdleRunsOnTicksNoClipFeedsItAndAKindWithoutOneKeepsItsLastValue()
        {
            var timeline = Timeline("DoubleJump");
            var track = timeline.CreateTrack<TlTrack>(null, "DoubleJump");
            track.Template = new AutoKinds_DoubleJumpClip_TlData();
            var windowClip = track.CreateClip<TlClip>();
            windowClip.start = 0.5;
            windowClip.duration = 0.5;
            ((AutoKinds_DoubleJumpClip_TlData)((TlClip)windowClip.asset).Data).Allowed = true;
            using var baked = new Baked(Director("Player", timeline).gameObject);
            var entities = baked.World.EntityManager;
            var player = baked.Single<TlTimelineSet>();
            var live = new LiveWorld(baked.World, false, typeof(TlKindSystem<>).MakeGenericType(Type.GetType("Tl.Generated.TlAuto_Tl_Unity_AutoKinds_Jobs, Tl.Unity.AutoKinds", true)));
            const int ticks = 120;
            var canDoubleJumpWithIdle = new bool[ticks];
            var canDoubleJumpWithoutIdle = new bool[ticks];
            for (var tick = 0; tick < ticks; tick++)
            {
                live.Step(1);
                var abilities = entities.GetComponentData<AutoKinds.Abilities>(player);
                canDoubleJumpWithIdle[tick] = abilities.CanDoubleJumpWithIdle;
                canDoubleJumpWithoutIdle[tick] = abilities.CanDoubleJumpWithoutIdle;
            }
            foreach (var tick in new[] { 0, 29 })
            {
                Assert.IsFalse(canDoubleJumpWithIdle[tick], "with Idle, tick " + tick + " is before the window");
                Assert.IsFalse(canDoubleJumpWithoutIdle[tick], "without Idle, tick " + tick + " is before the window");
            }
            foreach (var tick in new[] { 30, 45, 59 })
            {
                Assert.IsTrue(canDoubleJumpWithIdle[tick], "with Idle, tick " + tick + " is inside the window");
                Assert.IsTrue(canDoubleJumpWithoutIdle[tick], "without Idle, tick " + tick + " is inside the window");
            }
            foreach (var tick in new[] { 60, 61, 90, 119 })
            {
                Assert.IsFalse(canDoubleJumpWithIdle[tick], "with Idle, tick " + tick + " is after the window: Idle switched the flag off");
                Assert.IsTrue(canDoubleJumpWithoutIdle[tick], "without Idle, tick " + tick + " keeps the last clip value");
            }
        }

        [Test]
        public void TwoOverlappingClipsOfABlendingClipCrossfadeAndAClipWithoutBlendKeepsTheFirst()
        {
            var timeline = Timeline("Crossfade");
            var fade = timeline.CreateTrack<TlTrack>(null, "Fade");
            fade.Template = new AutoKinds_FadeClip_TlData();
            var stay = timeline.CreateTrack<TlTrack>(null, "Stay");
            stay.Template = new AutoKinds_StayClip_TlData();
            foreach (var (clipStart, clipBrightness) in new[] { (0.5, 10f), (0.75, 100f) })
            {
                var fadeClip = fade.CreateClip<TlClip>();
                fadeClip.start = clipStart;
                fadeClip.duration = 0.5;
                ((AutoKinds_FadeClip_TlData)((TlClip)fadeClip.asset).Data).Brightness = clipBrightness;
                var stayClip = stay.CreateClip<TlClip>();
                stayClip.start = clipStart;
                stayClip.duration = 0.5;
                ((AutoKinds_StayClip_TlData)((TlClip)stayClip.asset).Data).Brightness = clipBrightness;
            }
            using var baked = new Baked(Director("Lamp", timeline).gameObject);
            var entities = baked.World.EntityManager;
            var lampEntity = baked.Single<TlTimelineSet>();
            var live = new LiveWorld(baked.World, false, typeof(TlKindSystem<>).MakeGenericType(Type.GetType("Tl.Generated.TlAuto_Tl_Unity_AutoKinds_Jobs, Tl.Unity.AutoKinds", true)));
            const int ticks = 90;
            var lamp = new AutoKinds.Lamp[ticks];
            for (var tick = 0; tick < ticks; tick++)
            {
                live.Step(1);
                lamp[tick] = entities.GetComponentData<AutoKinds.Lamp>(lampEntity);
            }
            for (var tick = 30; tick < 45; tick++)
            {
                Assert.AreEqual(10f, lamp[tick].Brightness, "tick " + tick + ": only the first clip plays");
                Assert.AreEqual(10f, lamp[tick].StayingBrightness, "tick " + tick + ": only the first clip plays");
            }
            for (var tick = 45; tick < 60; tick++)
            {
                Assert.AreEqual(10f + (100f - 10f) * ((tick - 45) / 14f), lamp[tick].Brightness, "tick " + tick + ": the overlap crossfades from the first clip to the second");
                Assert.AreEqual(10f, lamp[tick].StayingBrightness, "tick " + tick + ": a clip without Blend keeps the first clip in the overlap");
            }
            for (var tick = 60; tick < 75; tick++)
            {
                Assert.AreEqual(100f, lamp[tick].Brightness, "tick " + tick + ": only the second clip plays");
                Assert.AreEqual(100f, lamp[tick].StayingBrightness, "tick " + tick + ": only the second clip plays");
            }
            for (var tick = 0; tick < ticks; tick++)
            {
                Assert.AreEqual(tick >= 30 ? 1 : 0, lamp[tick].Starts, "tick " + tick + ": the overlapping clips fire one Start, the first clip's");
                Assert.AreEqual(tick >= 74 ? 1 : 0, lamp[tick].Ends, "tick " + tick + ": the overlapping clips fire one End, the second clip's");
            }
        }

        TimelineAsset GlowTimeline(string name, float amount)
        {
            var timeline = Timeline(name);
            var track = timeline.CreateTrack<TlTrack>(null, "Glow");
            track.Template = new AutoKinds_GlowClip_TlData();
            var clip = track.CreateClip<TlClip>();
            clip.start = 0;
            clip.duration = 1;
            ((AutoKinds_GlowClip_TlData)((TlClip)clip.asset).Data).Amount = amount;
            return timeline;
        }

        (float Glow, int Playing) PlayTenTicks(PlayableDirector director)
        {
            using var baked = new Baked(director.gameObject);
            var entities = baked.World.EntityManager;
            var entity = baked.Single<TlTimelineSet>();
            var live = new LiveWorld(baked.World, false, typeof(TlKindSystem<>).MakeGenericType(Type.GetType("Tl.Generated.TlAuto_Tl_Unity_AutoKinds_Jobs, Tl.Unity.AutoKinds", true)));
            live.Step(10);
            var playing = 0;
            foreach (var playback in entities.GetBuffer<Playback>(entity))
                if (playback.Timeline != 0)
                    playing++;
            return (entities.GetComponentData<AutoKinds.Glow>(entity).Value, playing);
        }

        [Test]
        public void TimelinesTickedPlayOnAwakeInAlsoPlaysStartWithThePlayableAndTheOthersWaitForCode()
        {
            var director = Director("Sky", GlowTimeline("Sky", 1f));
            var also = director.gameObject.AddComponent<TlAlsoPlays>();
            var flash = GlowTimeline("Flash", 2f);
            also.Timelines.Add(flash);
            also.Timelines.Add(GlowTimeline("Thunder", 4f));
            also.PlayOnAwake.Add(flash);
            var (glow, playing) = PlayTenTicks(director);
            Assert.AreEqual(2, playing, "the Playable and Flash play; Thunder waits for code");
            Assert.AreEqual(10f * (1f + 2f), glow, "both playing timelines feed the kind every tick and Combine adds them");
        }

        [Test]
        public void ATimelineTickedPlayOnAwakeOnThePlayablesChannelReplacesIt()
        {
            var sky = GlowTimeline("Sky", 1f);
            var flash = GlowTimeline("Flash", 2f);
            TlInspectorModel.SetSettings(sky, TlEnd.Stop, null, 1);
            TlInspectorModel.SetSettings(flash, TlEnd.Stop, null, 1);
            var director = Director("Sky", sky);
            var also = director.gameObject.AddComponent<TlAlsoPlays>();
            also.Timelines.Add(flash);
            also.PlayOnAwake.Add(flash);
            var (glow, playing) = PlayTenTicks(director);
            Assert.AreEqual(1, playing, "one timeline per channel: Flash starts after the Playable and replaces it");
            Assert.AreEqual(10f * 2f, glow);
        }

        [Test]
        public void ADirectorWithoutPlayOnAwakeStillStartsTheTimelinesTickedPlayOnAwakeInAlsoPlays()
        {
            var director = Director("Sky", GlowTimeline("Sky", 1f));
            director.playOnAwake = false;
            var also = director.gameObject.AddComponent<TlAlsoPlays>();
            var flash = GlowTimeline("Flash", 2f);
            also.PlayOnAwake.Add(flash);
            var (glow, playing) = PlayTenTicks(director);
            Assert.AreEqual(1, playing);
            Assert.AreEqual(10f * 2f, glow);
        }

        (List<(ushort Timeline, ushort At)> Starts, ushort[] SetIds) StartsQueuedAtLoad(PlayableDirector director)
        {
            using var baked = new Baked(director.gameObject);
            var world = baked.World;
            world.CreateSystem<TlLibrarySystem>().Update(world.Unmanaged);
            world.CreateSystem<TlTimelineRegisterSystem>().Update(world.Unmanaged);
            world.CreateSystem<TlPlayOnAwakeSystem>().Update(world.Unmanaged);
            var entities = world.EntityManager;
            var entity = baked.Single<TlTimelineSet>();
            var starts = new List<(ushort Timeline, ushort At)>();
            foreach (var request in entities.GetBuffer<TimelineRequest>(entity))
            {
                Assert.AreEqual(RequestOp.Start, request.Op);
                starts.Add((request.Timeline, request.At));
            }
            var set = entities.GetBuffer<TlTimelineSet>(entity);
            var ids = new ushort[set.Length];
            for (var i = 0; i < ids.Length; i++)
                ids[i] = set[i].Id;
            return (starts, ids);
        }

        [Test]
        public void AlsoPlaysTimelinesTickedPlayOnAwakeStartInAlsoPlaysOrderWhateverOrderTheyWereTicked()
        {
            var director = Director("Sky", GlowTimeline("Sky", 1f));
            var also = director.gameObject.AddComponent<TlAlsoPlays>();
            var flash = GlowTimeline("Flash", 2f);
            var thunder = GlowTimeline("Thunder", 4f);
            also.Timelines.Add(flash);
            also.Timelines.Add(thunder);
            also.PlayOnAwake.Add(thunder);
            also.PlayOnAwake.Add(flash);
            var (starts, ids) = StartsQueuedAtLoad(director);
            CollectionAssert.AreEqual(new[] { ids[0], ids[1], ids[2] }, starts.ConvertAll(start => start.Timeline), "the Playable, then Flash and Thunder in Also Plays order");
            CollectionAssert.AreEqual(new ushort[] { 0, 0, 0 }, starts.ConvertAll(start => start.At));
        }

        [Test]
        public void ThePlayableTickedPlayOnAwakeInAlsoPlaysStartsAtTheDirectorsInitialTimeLikeTheDirectorsOwnPlayOnAwake()
        {
            var sky = GlowTimeline("Sky", 1f);
            var byDirector = Director("ByDirector", sky);
            byDirector.initialTime = 0.5;
            var byAlsoPlays = Director("ByAlsoPlays", sky);
            byAlsoPlays.initialTime = 0.5;
            byAlsoPlays.playOnAwake = false;
            var also = byAlsoPlays.gameObject.AddComponent<TlAlsoPlays>();
            also.Timelines.Add(sky);
            also.PlayOnAwake.Add(sky);
            var (directorStarts, _) = StartsQueuedAtLoad(byDirector);
            var (alsoStarts, _) = StartsQueuedAtLoad(byAlsoPlays);
            CollectionAssert.AreEqual(new ushort[] { 30 }, directorStarts.ConvertAll(start => start.At));
            CollectionAssert.AreEqual(directorStarts, alsoStarts, "one start of the Playable at Initial Time, not a second start at tick 0");
        }

        [Test]
        public void ThePreviewFollowsOnlyTheDirectorsOwnTimeline()
        {
            FixtureKinds.Require();
            var sky = GlowTimeline("Sky", 1f);
            sky.GetOutputTracks().OfType<TlTrack>().Single().GetClips().Single().duration = 2;
            var flash = GlowTimeline("Flash", 2f);
            flash.GetOutputTracks().OfType<TlTrack>().Single().GetClips().Single().duration = 0.25;
            var stacked = Director("Stacked", sky);
            var stackedAlso = stacked.gameObject.AddComponent<TlAlsoPlays>();
            stackedAlso.Timelines.Add(flash);
            stackedAlso.PlayOnAwake.Add(flash);
            Assert.AreEqual(60u, TlPreview.Evaluate(stacked, 1.0).Tick, "the preview keeps following the Playable after Flash ends");
            var notPlaying = Director("NotPlaying", sky);
            notPlaying.playOnAwake = false;
            var notPlayingAlso = notPlaying.gameObject.AddComponent<TlAlsoPlays>();
            notPlayingAlso.Timelines.Add(flash);
            notPlayingAlso.PlayOnAwake.Add(flash);
            Assert.AreEqual(0u, TlPreview.Evaluate(notPlaying, 1.0).Tick, "the Playable never starts, so there is nothing to follow; Flash is not followed");
            TlPreview.Clear();
        }

        [Test]
        public void RecordReadsEveryTickOfThePlayableAndTheStateAfterItEnds()
        {
            FixtureKinds.Require();
            var director = Director("Recorded", GlowTimeline("Sky", 1f));
            var ticks = new List<uint>();
            var glows = new List<float>();
            var recorded = TlPreview.Record(director, (entities, entity, tick) =>
            {
                ticks.Add(tick);
                glows.Add(entities.GetComponentData<AutoKinds.Glow>(entity).Value);
            });
            TlPreview.Clear();
            Assert.IsTrue(recorded, "the director plays its Playable");
            Assert.AreEqual(61, ticks.Count, "60 ticks of the 1 s clip at 60 Hz, then once more for the state after the end");
            for (var tick = 0; tick < 60; tick++)
            {
                Assert.AreEqual((uint)tick, ticks[tick]);
                Assert.AreEqual(tick + 1, glows[tick], 1e-4f, "tick " + tick + ": Glow adds the clip's Amount once per tick");
            }
            Assert.AreEqual(60u, ticks[60], "the state after the end comes as the tick after the last");
            Assert.AreEqual(60f, glows[60], 1e-4f, "after the end nothing feeds Glow, so it keeps its last value");
        }

        [Test]
        public void TheVersionChangesWhenAClipMoves()
        {
            var timeline = GlowTimeline("Sky", 1f);
            var director = Director("Versioned", timeline);
            var before = TlPreview.Version(director);
            Assert.AreEqual(before, TlPreview.Version(director), "nothing changed, so the version is the same");
            timeline.GetOutputTracks().OfType<TlTrack>().Single().GetClips().Single().start = 0.5;
            Assert.AreNotEqual(before, TlPreview.Version(director), "moving a clip changes the version, so a package knows to record again");
        }

        [Test]
        public void MultipleTracksEvaluateTheSceneOncePerGraphEvaluationEvenAtTheSameTick()
        {
            var timeline = GlowTimeline("Scene", 1f);
            for (int i = 1; i < 4; i++)
            {
                var track = timeline.CreateTrack<TlTrack>(null, "Glow" + i);
                track.Template = new AutoKinds_GlowClip_TlData();
                track.CreateClip<TlClip>().duration = 1;
            }
            var director = Director("First", timeline);
            var other = Director("Second", timeline);
            int first = 0;
            int second = 0;
            bool Count(PlayableDirector current, uint tick, bool show, out TlPreview.Result result)
            {
                result = new TlPreview.Result { Tick = tick, Ran = true };
                if (!show) return false;
                if (current == director) first++;
                else if (current == other) second++;
                else return false;
                return true;
            }
            TlPreview.ScenePreview += Count;
            AnimationMode.StartAnimationMode();
            try
            {
                director.time = other.time = 0.5;
                director.Evaluate();
                Assert.AreEqual(1, first);
                director.Evaluate();
                Assert.AreEqual(2, first);
                other.Evaluate();
                Assert.AreEqual(1, second);
                director.time = 0.25;
                director.Evaluate();
                Assert.AreEqual(3, first);
                director.RebuildGraph();
                int before = first;
                director.Evaluate();
                Assert.AreEqual(before + 1, first);
                for (int i = 0; i < 16; i++) director.Evaluate();
                before = first;
                long bytes = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 100; i++) director.Evaluate();
                long allocated = GC.GetAllocatedBytesForCurrentThread() - bytes;
                Assert.AreEqual(before + 100, first);
                Assert.AreEqual(0L, allocated);
            }
            finally
            {
                AnimationMode.StopAnimationMode();
                TlPreview.ScenePreview -= Count;
                TlPreview.Clear();
            }
        }

        [UnityTest]
        public System.Collections.IEnumerator MutingTheFinalMixerEndsOnlyItsScenePreview()
        {
            var timeline = GlowTimeline("First", 1f);
            var director = Director("First", timeline);
            var other = Director("Second", GlowTimeline("Second", 1f));
            var ended = new List<PlayableDirector>();
            bool Handle(PlayableDirector current, uint tick, bool show, out TlPreview.Result result)
            {
                result = new TlPreview.Result { Tick = tick, Ran = true };
                return current == director || current == other;
            }
            TlPreview.ScenePreview += Handle;
            TlPreview.PreviewEnded += ended.Add;
            AnimationMode.StartAnimationMode();
            try
            {
                director.Evaluate();
                other.Evaluate();
                timeline.GetOutputTrack(0).muted = true;
                director.RebuildGraph();
                director.Evaluate();
                for (int i = 0; i < 5 && ended.Count == 0; i++) yield return null;
                Assert.IsTrue(AnimationMode.InAnimationMode());
                CollectionAssert.AreEqual(new[] { director }, ended);
                TlPreview.Clear();
                CollectionAssert.AreEqual(new[] { director, other }, ended);
            }
            finally
            {
                AnimationMode.StopAnimationMode();
                TlPreview.PreviewEnded -= ended.Add;
                TlPreview.ScenePreview -= Handle;
                TlPreview.Clear();
            }
        }

        [Test]
        public void EvaluatedIsRaisedForADirectorTheTimelineWindowPreviews()
        {
            var director = Director("Previewed", GlowTimeline("Sky", 1f));
            var raised = new List<PlayableDirector>();
            Action<PlayableDirector> onEvaluated = previewed => raised.Add(previewed);
            TlPreview.Evaluated += onEvaluated;
            AnimationMode.StartAnimationMode();
            try
            {
                director.time = 0.5;
                director.Evaluate();
            }
            finally
            {
                AnimationMode.StopAnimationMode();
                TlPreview.Evaluated -= onEvaluated;
                TlPreview.Clear();
            }
            CollectionAssert.Contains(raised, director, "a Tl track's mixer raises Evaluated for its director while preview is on");
        }

        [Test]
        public void ASceneBakeIdentifiesActorsByEntityIdEvenWithDuplicateNames()
        {
            var first = Director("Actor", GlowTimeline("First", 1f));
            var second = Director("Actor", GlowTimeline("Second", 1f));
            second.transform.SetParent(first.transform, false);
            using var blobs = new BlobAssetStore(64);
            using var baked = new World("Tl actor IDs", WorldFlags.Editor);
            TlPreview.Bake(baked, first.gameObject, blobs, true);
            using var query = baked.EntityManager.CreateEntityQuery(typeof(EntityGuid), typeof(TlTimelineSet));
            using var ids = query.ToComponentDataArray<EntityGuid>(Allocator.Temp);
            CollectionAssert.AreEquivalent(new[] { first.gameObject.GetEntityId(), second.gameObject.GetEntityId() },
                ids.ToArray().Select(id => id.OriginatingEntityId).ToArray());
        }

        [Test]
        public void ASceneEvaluatorCanOwnOneDirectorAndReleasesOnce()
        {
            var director = Director("Scoped", GlowTimeline("Scope", 1f));
            var other = Director("Plain", GlowTimeline("Plain", 1f));
            var writes = 0;
            var reads = 0;
            var ended = 0;
            bool Handle(PlayableDirector current, uint tick, bool show, out TlPreview.Result result)
            {
                result = default;
                if (current != director)
                    return false;
                if (show) writes++;
                else reads++;
                result = new TlPreview.Result { Tick = tick, Steps = 37, Ran = true };
                return true;
            }
            void Ended(PlayableDirector current)
            {
                if (current == director) ended++;
            }
            TlPreview.ScenePreview += Handle;
            TlPreview.PreviewEnded += Ended;
            try
            {
                var sample = TlPreview.Evaluate(director, 0.5);
                Assert.AreEqual(37, sample.Steps);
                Assert.AreEqual(30u, sample.Tick);
                Assert.AreEqual(1, reads);
                Assert.AreEqual(0, writes);
                Assert.AreEqual(15u, TlPreview.Evaluate(other, 0.25).Tick);
                AnimationMode.StartAnimationMode();
                try
                {
                    director.time = 0.5;
                    director.Evaluate();
                }
                finally
                {
                    AnimationMode.StopAnimationMode();
                }
                Assert.Greater(writes, 0);
                TlPreview.Clear();
                TlPreview.Clear();
                Assert.AreEqual(1, ended);
            }
            finally
            {
                TlPreview.ScenePreview -= Handle;
                TlPreview.PreviewEnded -= Ended;
                TlPreview.Clear();
            }
        }

        [Test]
        public void AnAssemblyThatOptsInGetsTimelineMenuStubsForItsClips()
        {
            var wanted = TlMenuStubFiles.Wanted();
            Assert.IsTrue(wanted.ContainsKey("MenuEntries_BeepClip_TlMenu.cs"), "an assembly with [assembly: TlMenuEntries] gets a + menu stub for each clip, wherever its sources live");
            StringAssert.Contains("MenuEntries/Beep", wanted["MenuEntries_BeepClip_TlMenu.cs"]);
            Assert.IsFalse(wanted.ContainsKey("AutoKinds_GlowClip_TlMenu.cs"), "a package assembly that does not opt in still gets none");
        }

        [Test]
        public void TlDeletesOnlyMenuStubsShapedExactlyAsItWritesThem()
        {
            var folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "TlMenuStubShape" + System.Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(folder);
            try
            {
                bool Owned(string file, string body)
                {
                    var path = System.IO.Path.Combine(folder, file);
                    System.IO.File.WriteAllText(path, body);
                    return TlMenuStubFiles.WrittenByTl(path, file);
                }
                var track = TlMenuStubFiles.Text("Game_BeepClip_TlMenu", "Game/Be\\ep \"x\"", "Game.BeepClip_TlData");
                var marker = TlMenuStubFiles.MarkerText("Game_HitMarker_TlMarkerMenu", "Game/Hit", "Game.HitMarker_TlMarkerData");
                const string olderHeader = "// <auto-generated by Tl: one menu entry for the Timeline + menu; Tl rewrites or deletes this file>\n";
                Assert.IsTrue(Owned("Game_BeepClip_TlMenu.cs", track), "a track stub Tl wrote is Tl's");
                Assert.IsTrue(Owned("Game_HitMarker_TlMarkerMenu.cs", marker), "a marker stub Tl wrote is Tl's");
                Assert.IsTrue(Owned("Game_BeepClip_TlMenu.cs", olderHeader + track), "a stub an older Tl wrote with its header is still Tl's");
                Assert.IsTrue(Owned("Game_BeepClip_TlMenu.cs", track.Replace("\n", "\r\n")), "line endings do not change ownership");
                Assert.IsFalse(Owned("Other_TlMenu.cs", track), "a stub whose class is not its file name is not Tl's");
                Assert.IsFalse(Owned("Game_BeepClip_TlMenu.cs", track + "class Mine { }\n"), "a stub someone added code to is not Tl's");
                Assert.IsFalse(Owned("Game_BeepClip_TlMenu.cs", track.Replace("TlMenuTrack", "TlMenuMarker")), "a track stub turned into a marker is not Tl's");
                Assert.IsFalse(Owned("Game_BeepClip_TlMenu.cs", "namespace Mine { class Game_BeepClip_TlMenu { } }\n"), "a hand-written file with a stub's name is not Tl's");
            }
            finally
            {
                System.IO.Directory.Delete(folder, true);
            }
        }

        [Test]
        public void ADirectorWithoutTlTracksBakesNothingOfTl()
        {
            var timeline = Timeline("Plain");
            timeline.CreateTrack<ActivationTrack>(null, "Activation");
            using var baked = new Baked(Director("Cube", timeline).gameObject);
            Assert.AreEqual(0, baked.Count<TlTimelineSet>());
        }

        [Test]
        public void TheSettingsMarkerAddsTheNextTimelineToTheSet()
        {
            var run = Timeline("Run");
            Clip(ForceTrack(run), 0, 1, 2f);
            var push = Timeline("Push");
            Clip(ForceTrack(push), 0, 1, 4f);
            push.CreateMarkerTrack();
            var settings = push.markerTrack.CreateMarker<TlTimelineSettings>(0);
            settings.End = TlEnd.Next;
            settings.Next = run;
            settings.Channel = 2;
            using var baked = new Baked(Director("Cube", push).gameObject);
            var entities = baked.World.EntityManager;
            var set = entities.GetBuffer<TlTimelineSet>(baked.Single<TlTimelineSet>());
            Assert.AreEqual(2, set.Length);
            var push0 = set[0].Blob;
            var run1 = set[1].Blob;
            Assert.AreEqual("Push", TlTimelineBlobs.NameOf(ref push0.Value));
            Assert.AreEqual("Run", TlTimelineBlobs.NameOf(ref run1.Value));
            Assert.AreEqual(1, push0.Value.NextAssets.Length);
            Assert.AreEqual(run1.Value.Asset, push0.Value.NextAssets[0]);
        }

        [Test]
        public void TheRuntimeRegistersTheBlobAndStartsThePlayOnAwakeTimeline()
        {
            var timeline = Timeline("Push");
            Clip(ForceTrack(timeline), 0, 2, 4f);
            var director = Director("Cube", timeline);
            director.initialTime = 0.5;
            using var baked = new Baked(director.gameObject);
            var world = baked.World;
            var library = world.CreateSystem<TlLibrarySystem>();
            var register = world.CreateSystem<TlTimelineRegisterSystem>();
            var start = world.CreateSystem<TlPlayOnAwakeSystem>();
            library.Update(world.Unmanaged);
            register.Update(world.Unmanaged);
            start.Update(world.Unmanaged);
            var entities = world.EntityManager;
            var entity = baked.Single<TlTimelineSet>();
            Assert.IsFalse(entities.IsComponentEnabled<TlUnregistered>(entity));
            Assert.IsFalse(entities.IsComponentEnabled<TlPlayOnAwake>(entity));
            var id = entities.GetBuffer<TlTimelineSet>(entity)[0].Id;
            Assert.AreNotEqual(0, id);
            var requests = entities.GetBuffer<TimelineRequest>(entity);
            Assert.AreEqual(1, requests.Length);
            Assert.AreEqual(RequestOp.Start, requests[0].Op);
            Assert.AreEqual(id, requests[0].Timeline);
            Assert.AreEqual(30, requests[0].At);
            start.Update(world.Unmanaged);
            Assert.AreEqual(1, entities.GetBuffer<TimelineRequest>(entity).Length, "Play On Awake starts once");
        }

        [Test]
        public void TwoClipsWithTheSameCurveBakeWithoutAWarning()
        {
            var timeline = Timeline("Push");
            var track = ForceTrack(timeline);
            Clip(track, 0, 1, 4f);
            Clip(track, 1, 1, 2f);
            using var baked = new Baked(Director("Cube", timeline).gameObject);
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void AMarkerWithNoValuesIsSkippedWithAWarning()
        {
            var timeline = Timeline("Push");
            var track = ForceTrack(timeline);
            Clip(track, 0, 1, 4f);
            track.CreateMarker<TlMarker>(0.5);
            LogAssert.Expect(LogType.Warning, new Regex("^The marker at .* has no values\\. The marker is skipped\\.$"));
            using var baked = new Baked(Director("Cube", timeline).gameObject);
            LogAssert.NoUnexpectedReceived();
            Assert.AreEqual(1, baked.Count<TlTimelineSet>(), "the timeline still bakes");
        }

        [Test]
        public void AnEmptyTrackNextToAFilledOneBakesWithoutALog()
        {
            var timeline = Timeline("Push");
            Clip(ForceTrack(timeline), 0, 1, 4f);
            ForceTrack(timeline);
            using var baked = new Baked(Director("Cube", timeline).gameObject);
            LogAssert.NoUnexpectedReceived();
            Assert.AreEqual(1, baked.Count<TlTimelineSet>(), "the timeline still bakes");
        }

        [Test]
        public void OnlyEmptyTracksBakeWithoutALog()
        {
            var timeline = Timeline("Push");
            ForceTrack(timeline);
            using var baked = new Baked(Director("Cube", timeline).gameObject);
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void TwoClipsWithDifferentCurvesWarnOnce()
        {
            var timeline = Timeline("Push");
            var track = ForceTrack(timeline);
            Clip(track, 0, 1, 4f);
            Clip(track, 1, 1, 2f).Falloff = AnimationCurve.Constant(0f, 1f, 0.5f);
            LogAssert.Expect(LogType.Warning, new Regex("already sets ForceFalloff with a different value"));
            using var baked = new Baked(Director("Cube", timeline).gameObject);
        }

        [Test]
        public void AlsoPlaysAddsItsTimelinesAfterThePlayable()
        {
            var push = Timeline("Push");
            Clip(ForceTrack(push), 0, 1, 4f);
            var dash = Timeline("Dash");
            Clip(ForceTrack(dash), 0, 1, 8f);
            var director = Director("Cube", push);
            var also = director.gameObject.AddComponent<TlAlsoPlays>();
            also.Timelines.Add(dash);
            also.Timelines.Add(null);
            using var baked = new Baked(director.gameObject);
            var set = baked.World.EntityManager.GetBuffer<TlTimelineSet>(baked.Single<TlTimelineSet>());
            Assert.AreEqual(2, set.Length);
            var first = set[0].Blob;
            var second = set[1].Blob;
            Assert.AreEqual("Push", TlTimelineBlobs.NameOf(ref first.Value));
            Assert.AreEqual("Dash", TlTimelineBlobs.NameOf(ref second.Value));
            CollectionAssert.AreEqual(new[] { push, dash }, TlInspectorModel.Plays(director, also));
        }

        [Test]
        public void TheTimelineSectionWritesTheSettingsMarkerOnTheFirstChange()
        {
            var push = Timeline("Push");
            Assert.AreEqual(TlInspectorModel.NoTlTracks, TlInspectorModel.Status(push));
            TlInspectorModel.SetSettings(push, TlEnd.Stop, null, 0);
            Assert.IsNull(TlDirectorTimelines.Settings(push), "no change, no marker");
            var run = Timeline("Run");
            TlInspectorModel.SetSettings(push, TlEnd.Next, run, 3);
            var settings = TlDirectorTimelines.Settings(push);
            Assert.IsNotNull(settings);
            Assert.AreEqual(TlEnd.Next, settings.End);
            Assert.AreEqual(run, settings.Next);
            Assert.AreEqual(3, settings.Channel);
            TlInspectorModel.SetSettings(push, TlEnd.Loop, null, 0);
            Assert.AreEqual(1, push.markerTrack.GetMarkers().Count(), "the marker is reused");
            Assert.AreEqual(TlEnd.Loop, TlDirectorTimelines.Settings(push).End);
            Clip(ForceTrack(push), 0, 1, 4f);
            Assert.AreEqual("OK. 1 Tl track, 1 clip.", TlInspectorModel.Status(push));
            var sixty = TlTimelines.CreateAsset();
            _made.Add(sixty);
            Assert.IsNull(TlInspectorModel.FrameRateHint(sixty, 60));
            Assert.IsNotNull(TlInspectorModel.FrameRateHint(sixty, 50));
        }

        [Test]
        public void TheDirectorFoldoutSaysWhatIsMissing()
        {
            var director = Director("Cube", null);
            CollectionAssert.AreEqual(new[] { TlInspectorModel.NoTimeline }, TlInspectorModel.DirectorMessages(director, null));
            var push = Timeline("Push");
            Clip(ForceTrack(push), 0, 1, 4f);
            director.playableAsset = push;
            CollectionAssert.Contains(TlInspectorModel.DirectorMessages(director, null), TlInspectorModel.NotInSubScene);
        }

        [Test]
        public void ALiveEditSwapsTheTimelineAndKeepsEachPlaybacksTick()
        {
            var timeline = Timeline("Push");
            var track = ForceTrack(timeline);
            var data = Clip(track, 0, 2, 4f);
            var director = Director("Cube", timeline);
            using var baked = new Baked(director.gameObject);
            var live = new LiveWorld(baked.World);
            live.Step(10);
            var entities = baked.World.EntityManager;
            var entity = baked.Single<TlTimelineSet>();
            var id = entities.GetBuffer<TlTimelineSet>(entity)[0].Id;
            var before = entities.GetBuffer<Playback>(entity)[0];
            Assert.AreEqual(id, before.Timeline);
            Assert.Greater(before.Tick, 0);
            var generation = live.Generation;

            data.Strength = 9f;
            using var edited = new Baked(director.gameObject);
            Patch(entities, entity, edited.World.EntityManager.GetBuffer<TlTimelineSet>(edited.Single<TlTimelineSet>())[0].Blob);
            live.Step(1);

            Assert.AreEqual(id, entities.GetBuffer<TlTimelineSet>(entity)[0].Id, "the edited timeline keeps its id");
            var swappedGeneration = live.Generation;
            Assert.AreNotEqual(generation, swappedGeneration, "the edit was published");
            var after = entities.GetBuffer<Playback>(entity)[0];
            Assert.AreEqual(id, after.Timeline);
            Assert.AreEqual(before.Tick, after.Tick, "the playback keeps its tick across the swap");
            Assert.AreEqual(0, entities.GetBuffer<ForceKindEntry>(entity).Length, "no stale Force entry");
            Assert.AreEqual(1, ListedSpans(entities, after), "one Force span");
            live.Step(1);
            Assert.AreEqual(before.Tick + 1, entities.GetBuffer<Playback>(entity)[0].Tick, "and keeps playing");
            Assert.AreEqual(swappedGeneration, live.Generation, "the published generation stays current");
        }

        static int ListedSpans(EntityManager entities, Playback slot)
        {
            using var query = entities.CreateEntityQuery(typeof(TimelineLibrary));
            var index = query.GetSingleton<TimelineLibrary>().Kinds;
            var spans = 0;
            for (var kind = 0; kind < index.KindCount; kind++)
                spans += index.SpanCount(slot.Timeline, slot.Tick, kind);
            return spans;
        }

        [Test]
        public void ALiveEditThatChangesTheTrackTypesIsRejectedWithAMessage()
        {
            var timeline = Timeline("Push");
            var track = ForceTrack(timeline);
            Clip(track, 0, 2, 4f);
            var director = Director("Cube", timeline);
            using var baked = new Baked(director.gameObject);
            var live = new LiveWorld(baked.World);
            live.Step(10);
            var entities = baked.World.EntityManager;
            var entity = baked.Single<TlTimelineSet>();
            var id = entities.GetBuffer<TlTimelineSet>(entity)[0].Id;
            var tick = entities.GetBuffer<Playback>(entity)[0].Tick;
            var generation = live.Generation;

            foreach (var clip in track.GetClips().ToList())
                timeline.DeleteClip(clip);
            using var edited = new Baked(director.gameObject);
            Patch(entities, entity, edited.World.EntityManager.GetBuffer<TlTimelineSet>(edited.Single<TlTimelineSet>())[0].Blob);
            LogAssert.Expect(LogType.Error, new Regex("adds or removes a type of track.*earlier version of 'Push' keeps playing"));
            live.Step(1);

            Assert.AreEqual(id, entities.GetBuffer<TlTimelineSet>(entity)[0].Id, "the old version stays registered");
            Assert.AreEqual(generation, live.Generation, "no reload");
            Assert.AreEqual(tick + 1, entities.GetBuffer<Playback>(entity)[0].Tick, "the old version keeps playing");
        }

        static void Patch(EntityManager entities, Entity entity, BlobAssetReference<TlTimelineBlob> blob)
        {
            var set = entities.GetBuffer<TlTimelineSet>(entity);
            set[0] = new TlTimelineSet { Blob = blob };
        }

        static void WarmBurst(LiveWorld live)
        {
            if (BurstCompiler.IsEnabled)
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                var clean = 0;
                while (clean < 2 && clock.Elapsed.TotalSeconds < 10)
                {
                    ControlProbe.RanManaged = false;
                    live.Step(1);
                    if (ControlProbe.RanManaged) { clean = 0; System.Threading.Thread.Sleep(20); }
                    else clean++;
                }
            }
        }

        sealed class LiveWorld
        {
            readonly World _world;
            readonly SystemHandle[] _systems;

            public LiveWorld(World world, bool control = false, Type apply = null)
            {
                _world = world;
                var systems = new List<SystemHandle>
                {
                    world.CreateSystem<TlLibrarySystem>(),
                    world.CreateSystem<TlTimelineRegisterSystem>(),
                    world.CreateSystem<TlPlayOnAwakeSystem>(),
                };
                if (control)
                {
                    systems.Add(world.CreateSystem<ThenPlaySystem>());
                    systems.Add(world.CreateSystem<TlRequestResolveSystem>());
                }
                systems.Add(world.CreateSystem<TimelineKindTickSystem>());
                if (apply != null)
                    systems.Add(world.CreateSystem(apply));
                _systems = systems.ToArray();
            }

            public uint Generation
            {
                get
                {
                    using var query = _world.EntityManager.CreateEntityQuery(ComponentType.ReadOnly<TimelineLibrary>());
                    return query.GetSingleton<TimelineLibrary>().Generation;
                }
            }

            public void Step(int count)
            {
                for (var i = 0; i < count; i++)
                {
                    foreach (var system in _systems)
                        system.Update(_world.Unmanaged);
                    _world.EntityManager.CompleteAllTrackedJobs();
                }
            }
        }

        [Test]
        public void ClipTimelineFieldsJoinTheSetAndTimelineIdsArePatchedToLibraryIds()
        {
            var push = Timeline("Push");
            Clip(ForceTrack(push), 0, 2, 4f);
            var dash = Timeline("Dash");
            Clip(ForceTrack(dash), 0, 1, 8f);
            var kick = Timeline("Kick");
            Clip(ForceTrack(kick), 0, 1, 2f);
            ThenPlayClipOn(push, dash, kick);
            using var baked = new Baked(Director("Cube", push).gameObject);
            var entities = baked.World.EntityManager;
            var entity = baked.Single<TlTimelineSet>();
            var set = entities.GetBuffer<TlTimelineSet>(entity);
            Assert.AreEqual(3, set.Length);
            var pushBlob = set[0].Blob;
            Assert.AreEqual("Push", TlTimelineBlobs.NameOf(ref pushBlob.Value));
            var names = new List<string>();
            for (var i = 0; i < set.Length; i++)
                names.Add(TlTimelineBlobs.NameOf(ref set[i].Blob.Value));
            CollectionAssert.AreEquivalent(new[] { "Push", "Dash", "Kick" }, names);
            Assert.AreEqual(2, pushBlob.Value.RefSites.Length, "one TimelineId field");
            Assert.AreEqual(1u, pushBlob.Value.RefSites[1], "it holds local id 1");
            var tlb = TlTimelineBlobs.ToArray(ref pushBlob.Value.Tlb);
            var site = (int)pushBlob.Value.RefSites[0];
            Assert.AreEqual(1, tlb[site] | (tlb[site + 1] << 8));
            Assert.IsTrue(entities.HasComponent<ThenPlay>(entity));
            Assert.AreEqual(TlTimelinePacker.AssetOf(dash).ToAssetId(), entities.GetComponentData<ThenPlay>(entity).Timeline.Asset, "the TlTimeline field bakes to the Dash asset");

            var live = new LiveWorld(baked.World);
            live.Step(1);
            var library = Library(baked.World);
            var kickId = library.IdOf(TlTimelinePacker.AssetOf(kick));
            Assert.AreNotEqual(0, kickId);
            tlb[site] = (byte)kickId;
            tlb[site + 1] = (byte)(kickId >> 8);
            Assert.GreaterOrEqual(IndexOf(library.Bytes, tlb), 0, "the library holds Push with Kick's library id in the clip");
        }

        [Test]
        public void AJobStartsPausesAndResumesATimelineFromItsTlTimelineField()
        {
            var push = Timeline("Push");
            Clip(ForceTrack(push), 0, 2, 4f);
            var dash = Timeline("Dash");
            Clip(ForceTrack(dash), 0, 1, 8f);
            ThenPlayClipOn(push, dash, null);
            using var baked = new Baked(Director("Cube", push).gameObject);
            var entities = baked.World.EntityManager;
            var entity = baked.Single<TlTimelineSet>();
            var live = new LiveWorld(baked.World, true);
            WarmBurst(live);
            ControlProbe.RanManaged = false;
            live.Step(3);
            var dashId = Library(baked.World).IdOf(TlTimelinePacker.AssetOf(dash));
            Assert.AreNotEqual(0, dashId);
            Assert.IsFalse(Playing(entities, entity, dashId, out _), "Dash waits for the gameplay condition");

            entities.SetComponentData(entity, new Trigger { Fire = 1 });
            live.Step(3);
            Assert.IsTrue(Playing(entities, entity, dashId, out var started), "the job started Dash");
            if (BurstCompiler.IsEnabled)
                Assert.IsFalse(ControlProbe.RanManaged, "the job ran as Burst code");

            entities.SetComponentData(entity, new Trigger { Hold = 1 });
            live.Step(1);
            Playing(entities, entity, dashId, out var held);
            Assert.AreNotEqual(0, (int)(held.Flags & global::Tl.PlaybackFlags.Paused), "Pause sets the flag");
            live.Step(5);
            Playing(entities, entity, dashId, out var still);
            Assert.AreEqual(held.Tick, still.Tick, "a paused timeline holds its tick");

            entities.SetComponentData(entity, new Trigger { Release = 1 });
            live.Step(3);
            Playing(entities, entity, dashId, out var resumed);
            Assert.AreEqual(0, (int)(resumed.Flags & global::Tl.PlaybackFlags.Paused));
            Assert.Greater(resumed.Tick, still.Tick, "Resume continues");
        }

        [Test]
        public void AJobChangesTheSpeedOfATimelineFromItsTlTimelineField()
        {
            var push = Timeline("Push");
            Clip(ForceTrack(push), 0, 2, 4f);
            var dash = Timeline("Dash");
            Clip(ForceTrack(dash), 0, 40, 8f);
            ThenPlayClipOn(push, dash, null);
            using var baked = new Baked(Director("Cube", push).gameObject);
            var entities = baked.World.EntityManager;
            var entity = baked.Single<TlTimelineSet>();
            var live = new LiveWorld(baked.World, true);
            WarmBurst(live);
            ControlProbe.RanManaged = false;
            live.Step(1);
            var dashId = Library(baked.World).IdOf(TlTimelinePacker.AssetOf(dash));
            entities.SetComponentData(entity, new Trigger { Fire = 1 });
            live.Step(3);
            Assert.IsTrue(Playing(entities, entity, dashId, out var before), "the job started Dash");
            entities.SetComponentData(entity, new Trigger { Speed = 48 });
            live.Step(1);
            Playing(entities, entity, dashId, out var fast);
            Assert.AreEqual(48, fast.Rate, "SetSpeed stores sixteenths");
            Assert.AreEqual(before.Tick + 3, fast.Tick, "3x crosses three ticks per step");
            if (BurstCompiler.IsEnabled)
                Assert.IsFalse(ControlProbe.RanManaged, "the job ran as Burst code");
            entities.SetComponentData(entity, new Trigger { Speed = 8 });
            live.Step(2);
            Playing(entities, entity, dashId, out var slow);
            Assert.AreEqual(fast.Tick + 1, slow.Tick, "half speed crosses one tick in two steps");
            entities.SetComponentData(entity, new Trigger { Speed = 16 });
            live.Step(1);
            Playing(entities, entity, dashId, out var normal);
            Assert.AreEqual(0, normal.Rate, "1x stores zero");
            Assert.AreEqual(slow.Tick + 1, normal.Tick);
        }

        [Test]
        public void ThePanelButtonsPlayPauseSeekReverseAndChangeSpeed()
        {
            var push = Timeline("Push");
            Clip(ForceTrack(push), 0, 20, 4f);
            using var baked = new Baked(Director("Cube", push).gameObject);
            var live = new LiveWorld(baked.World, true);
            var host = new GameObject("Panel");
            try
            {
                var panel = host.AddComponent<TlPanel>();
                panel.TargetWorld = baked.World;
                live.Step(2);
                Assert.AreEqual(1, panel.TargetCount);
                Assert.AreEqual(1, panel.TimelineCount);
                Assert.AreEqual("Push", panel.TimelineName(0));
                Assert.IsTrue(panel.State().Live, "the director starts Push");

                Assert.IsTrue(panel.Pause());
                live.Step(1);
                var parked = panel.State();
                Assert.IsTrue(parked.Paused);
                live.Step(5);
                Assert.AreEqual(parked.Tick, panel.State().Tick, "a paused timeline does not move");
                Assert.IsTrue(panel.Resume());
                live.Step(3);
                Assert.AreEqual(parked.Tick + 3, panel.State().Tick);

                Assert.IsTrue(panel.SeekTo(100));
                live.Step(1);
                Assert.AreEqual(100, panel.State().Tick, "seek lands on the tick");
                panel.TicksPerSecond = 120;
                Assert.IsTrue(panel.SeekBy(1f));
                live.Step(1);
                Assert.AreEqual(160, panel.State().Tick, "+1 s is 60 ticks");

                Assert.IsTrue(panel.SetSpeed(2f));
                live.Step(1);
                var fast = panel.State();
                Assert.AreEqual(32, fast.Sixteenths);
                live.Step(1);
                Assert.AreEqual(fast.Tick + 2, panel.State().Tick, "2x crosses two ticks per step");
                Assert.IsTrue(panel.SetSpeed(1f));
                live.Step(1);
                Assert.AreEqual(16, panel.State().Sixteenths);

                var before = panel.State().Tick;
                Assert.IsTrue(panel.ToggleReverse());
                live.Step(3);
                var back = panel.State();
                Assert.IsTrue(back.Reverse);
                Assert.AreEqual(before - 3, back.Tick, "reverse walks backward");
                Assert.IsTrue(panel.ToggleReverse());
                live.Step(2);
                Assert.IsFalse(panel.State().Reverse);

                Assert.IsTrue(panel.WorldForward);
                panel.WorldForward = false;
                Assert.IsFalse(panel.WorldForward);
                var rewound = panel.State().Tick;
                live.Step(2);
                Assert.AreEqual(rewound - 2, panel.State().Tick, "the world rewinds every timeline");
                panel.WorldForward = true;

                Assert.IsTrue(panel.Stop());
                live.Step(4);
                Assert.IsFalse(panel.State().Live, "stopped");
                Assert.IsTrue(panel.Play());
                live.Step(2);
                Assert.IsTrue(panel.State().Live, "play starts it again");
                Assert.IsTrue(panel.StopAll());
                live.Step(4);
                Assert.IsFalse(panel.State().Live, "stop all");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(host);
            }
        }

        [Test]
        public void StartingATimelineThatIsNotInTheLibraryWarnsAndStartsNothing()
        {
            var push = Timeline("Push");
            Clip(ForceTrack(push), 0, 2, 4f);
            using var baked = new Baked(Director("Cube", push).gameObject);
            var entities = baked.World.EntityManager;
            var entity = baked.Single<TlTimelineSet>();
            var live = new LiveWorld(baked.World, true);
            live.Step(2);
            var stranger = new TlTimeline { Asset = new TlAssetId(9, 9, 9, 9) };
            entities.GetBuffer<TimelineRequest>(entity).Start(stranger);
            LogAssert.Expect(LogType.Warning, new Regex("not in the loaded library\\. Get it in a baker with TlBaking\\.GetTimeline, drag it into Also Plays"));
            live.Step(2);
            Assert.AreEqual(1, entities.GetBuffer<Playback>(entity).AsNativeArray().ToArray().Count(p => p.Timeline != 0));
        }

        static TlLibrary Library(World world)
        {
            using var query = world.EntityManager.CreateEntityQuery(ComponentType.ReadOnly<TlLibraryHandle>());
            return query.GetSingleton<TlLibraryHandle>().Library;
        }

        static bool Playing(EntityManager entities, Entity entity, ushort id, out Playback playback)
        {
            foreach (var slot in entities.GetBuffer<Playback>(entity))
                if (slot.Timeline == id)
                {
                    playback = slot;
                    return true;
                }
            playback = default;
            return false;
        }

        static int IndexOf(byte[] haystack, byte[] needle)
        {
            for (var i = 0; i + needle.Length <= haystack.Length; i++)
            {
                var j = 0;
                while (j < needle.Length && haystack[i + j] == needle[j])
                    j++;
                if (j == needle.Length)
                    return i;
            }
            return -1;
        }

        static void ThenPlayClipOn(TimelineAsset timeline, TimelineAsset then, TimelineAsset fallback)
        {
            var track = timeline.CreateTrack<TlTrack>(null, "Then Play");
            track.Template = new ThenPlayClip_TlData();
            var clip = track.CreateClip<TlClip>();
            clip.start = 0;
            clip.duration = 2;
            var data = (ThenPlayClip_TlData)((TlClip)clip.asset).Data;
            data.Timeline = then;
            data.Fallback = fallback;
            data.Gain = 1f;
        }

        [Test]
        public void ClipTextFieldsBakeTheirStringsIntoTheLibrary()
        {
            var push = Timeline("Push");
            var track = push.CreateTrack<TlTrack>(null, "Say");
            track.Template = new SayClip_TlData();
            foreach (var (start, line) in new[] { (0.0, "Hello there"), (1.0, "Jump"), (2.0, "") })
            {
                var clip = track.CreateClip<TlClip>();
                clip.start = start;
                clip.duration = 1;
                var data = (SayClip_TlData)((TlClip)clip.asset).Data;
                data.Line = line;
                data.Gain = 1f;
            }
            using var baked = new Baked(Director("Cube", push).gameObject);
            new LiveWorld(baked.World).Step(1);
            var library = Library(baked.World);
            Assert.AreEqual("Hello there", library.Text(TlText.Of("Hello there")));
            Assert.AreEqual("Jump", library.Text(TlText.Of("Jump")));
            Assert.AreEqual("", library.Text(TlText.Of("Not baked")));
            Assert.AreEqual(2, library.Component.View.TextCount, "the empty line stores no string");
            var baker = new TlBaker(null, Entity.Null, new HashSet<ComponentType>(), null);
            var json = TlTimelinePacker.Json(push, 60, ref baker, out _);
            StringAssert.Contains("\"Hello there\"", json);
        }

        [Test]
        public void ExportLibraryWritesATlibThatLoads()
        {
            var push = Timeline("Push");
            Clip(ForceTrack(push), 0, 2, 4f);
            var dash = Timeline("Dash");
            Clip(ForceTrack(dash), 0, 1, 8f);
            ThenPlayClipOn(push, dash, null);
            var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "tl-export-test.tlib");
            try
            {
                var names = TlExport.Export(new[] { push }, path);
                CollectionAssert.AreEquivalent(new[] { "Push", "Dash" }, names, "the clip's Dash comes along");
                using var library = TlLibrary.FromBytes(System.IO.File.ReadAllBytes(path));
                Assert.IsTrue(library.IsLoaded);
            }
            finally
            {
                System.IO.File.Delete(path);
            }
        }

        static readonly (int Start, int End)[] TollClips = { (5, 7), (7, 8), (8, 11), (12, 13), (13, 16) };

        [Test]
        public void ClipEventsAtEachSpeedRaiseWhatTheDotNetHostRaisesOnTheSameSteps()
        {
            var pinned = new Dictionary<ushort, string[]>
            {
                { 8, new[]
                    {
                        "10: start 5 end  active 5 chime 5",
                        "12: start  end 5 active 5 chime 5",
                        "14: start 7 end 7 active 7 chime 12",
                        "16: start 8 end  active 8 chime 20",
                        "18: start  end  active 8 chime 20",
                        "20: start  end 8 active 8 chime 20"
                    }
                },
                { 16, new[]
                    {
                        "5: start 5 end  active 5 chime 5",
                        "6: start  end 5 active 5 chime 5",
                        "7: start 7 end 7 active 7 chime 12",
                        "8: start 8 end  active 8 chime 20",
                        "9: start  end  active 8 chime 20",
                        "10: start  end 8 active 8 chime 20",
                        "12: start 12 end 12 active 12 chime 32",
                        "13: start 13 end  active 13 chime 45",
                        "14: start  end  active 13 chime 45",
                        "15: start  end 13 active 13 chime 45"
                    }
                },
                { 24, new[]
                    {
                        "4: start 5 end 5 active 5,5 chime 5",
                        "5: start 7 end 7 active 7 chime 12",
                        "6: start 8 end  active 8,8 chime 20",
                        "7: start  end 8 active 8 chime 20",
                        "8: start 12 end 12 active 12 chime 32",
                        "9: start 13 end  active 13 chime 45",
                        "10: start  end 13 active 13,13 chime 45"
                    }
                },
                { 32, new[]
                    {
                        "3: start 5 end 5 active 5,5 chime 5",
                        "4: start 7,8 end 7 active 7,8 chime 20",
                        "5: start  end 8 active 8,8 chime 20",
                        "6: start 12 end 12 active 12 chime 32",
                        "7: start 13 end  active 13,13 chime 45",
                        "8: start  end 13 active 13 chime 45"
                    }
                },
                { 40, new[]
                    {
                        "2: start 5 end  active 5 chime 5",
                        "3: start 7 end 5,7 active 5,7 chime 12",
                        "4: start 8 end 8 active 8,8,8 chime 20",
                        "5: start 12 end 12 active 12 chime 32",
                        "6: start 13 end 13 active 13,13,13 chime 45"
                    }
                },
                { 48, new[]
                    {
                        "2: start 5 end 5 active 5,5 chime 5",
                        "3: start 7,8 end 7 active 7,8,8 chime 20",
                        "4: start 12 end 8,12 active 8,12 chime 32",
                        "5: start 13 end 13 active 13,13,13 chime 45"
                    }
                },
                { 64, new[]
                    {
                        "2: start 5,7,8 end 5,7 active 5,5,7,8 chime 20",
                        "3: start 12 end 8,12 active 8,8,12 chime 32",
                        "4: start 13 end 13 active 13,13,13 chime 45"
                    }
                },
            };
            foreach (var pair in pinned)
            {
                var trace = PlayTolls(pair.Key);
                CollectionAssert.AreEqual(pair.Value, trace, "rate " + pair.Key + ": " + string.Join(" | ", trace));
            }
        }

        string[] PlayTolls(ushort rate)
        {
            var timeline = Timeline("Tolls");
            timeline.durationMode = TimelineAsset.DurationMode.FixedLength;
            timeline.fixedDuration = 20 / 60.0;
            var track = timeline.CreateTrack<TlTrack>(null, "Toll");
            track.Template = new AutoKinds_TollClip_TlData();
            foreach (var (start, end) in TollClips)
            {
                var clip = track.CreateClip<TlClip>();
                clip.start = start / 60.0;
                clip.duration = (end - start) / 60.0;
                ((AutoKinds_TollClip_TlData)((TlClip)clip.asset).Data).Rings = start;
            }
            using var baked = new Baked(Director("Bell", timeline).gameObject);
            var entities = baked.World.EntityManager;
            var entity = baked.Single<TlTimelineSet>();
            var live = new LiveWorld(baked.World, true, typeof(TlKindSystem<>).MakeGenericType(Type.GetType("Tl.Generated.TlAuto_Tl_Unity_AutoKinds_Jobs, Tl.Unity.AutoKinds", true)));
            var asset = new TlTimeline { Asset = TlTimelinePacker.AssetOf(timeline).ToAssetId() };
            var trace = new List<string>();
            var before = 0;
            for (var step = 0; step < 24; step++)
            {
                if (step == 1 && rate != 16)
                    entities.GetBuffer<TimelineRequest>(entity).SetSpeed(asset, rate);
                live.Step(1);
                var starts = Rings(entities.GetBuffer<TimelineEvent<AutoKinds.Ding>>(entity), static d => d.Rings);
                var ends = Rings(entities.GetBuffer<TimelineEvent<AutoKinds.Dong>>(entity), static d => d.Rings);
                var active = Rings(entities.GetBuffer<TimelineEvent<AutoKinds.Hum>>(entity), static h => h.Rings);
                var chime = entities.GetComponentData<AutoKinds.Chime>(entity).Count;
                if (starts.Length + ends.Length + active.Length != 0 || chime != before)
                    trace.Add(step + ": start " + starts + " end " + ends + " active " + active + " chime " + chime);
                before = chime;
            }
            return trace.ToArray();
        }

        static string Rings<T>(DynamicBuffer<TimelineEvent<T>> events, Func<T, int> rings) where T : unmanaged
        {
            var all = new List<int>();
            foreach (var record in events)
                all.Add(rings(record.Record.Value));
            all.Sort();
            return string.Join(",", all);
        }

        [Test]
        public void ATimelineABakerGetsJoinsTheLibraryWithoutADirectorAndStartsByName()
        {
            var push = Timeline("Push");
            Clip(ForceTrack(push), 0, 2, 4f);
            var dash = Timeline("Dash");
            Clip(ForceTrack(dash), 0, 1, 8f);
            var cube = Director("Cube", push).gameObject;
            var caster = new GameObject("Caster");
            _made.Add(caster);
            caster.AddComponent<StartByCode.TlStartByCodeAuthoring>().TimelineCodeStarts = dash;
            using var baked = new Baked(cube, caster);
            var entities = baked.World.EntityManager;
            var live = new LiveWorld(baked.World);
            live.Step(1);
            using var indexQuery = entities.CreateEntityQuery(ComponentType.ReadOnly<TlLibraryIndex>());
            var index = indexQuery.GetSingleton<TlLibraryIndex>();
            var dashId = index.IdOf(TlTimelinePacker.AssetOf(dash));
            Assert.AreNotEqual(0, (int)dashId, "Dash is in the library though no director plays it");
            Assert.AreEqual((int)dashId, (int)index.IdOf(new FixedString64Bytes("Dash")), "the name finds the same timeline");
            Assert.AreEqual(0, (int)index.IdOf(new FixedString64Bytes("Nowhere")), "an unknown name finds nothing");
            using var casterQuery = entities.CreateEntityQuery(ComponentType.ReadOnly<StartByCode.TimelineCodeStarts>());
            Assert.AreEqual(TlTimelinePacker.AssetOf(dash).ToAssetId(), casterQuery.GetSingleton<StartByCode.TimelineCodeStarts>().Timeline.Asset);
            using var directors = entities.CreateEntityQuery(ComponentType.ReadOnly<Playback>(), ComponentType.ReadOnly<TlTimelineSet>());
            var cubeEntity = directors.GetSingletonEntity();
            Assert.IsFalse(entities.GetBuffer<TimelineRequest>(cubeEntity).Start(in index, "Nowhere"), "an unknown name starts nothing");
            Assert.IsTrue(entities.GetBuffer<TimelineRequest>(cubeEntity).Start(in index, "Dash"));
            live.Step(1);
            var playsDash = false;
            foreach (var playback in entities.GetBuffer<Playback>(cubeEntity))
                playsDash |= playback.Timeline == dashId;
            Assert.IsTrue(playsDash, "the cube plays Dash, started by its name");
        }

        [Test]
        public void EaseOnATlClipIsFlaggedAndWarnsWhenBakedBecauseTlHasNoEase()
        {
            var push = Timeline("Push");
            var track = ForceTrack(push);
            Clip(track, 0, 2, 4f);
            var clip = track.GetClips().First();
            Assert.IsNull(TlClipTimelineEditor.IgnoredByTl(clip), "a plain clip is not flagged");
            clip.easeInDuration = 0.25;
            Assert.AreEqual(TlClipTimelineEditor.EaseDoesNothing, TlClipTimelineEditor.IgnoredByTl(clip));
            Assert.IsFalse(TlClipTimelineEditor.Blends(typeof(ForceClip)), "the test Force clip has no IBlend");
            LogAssert.Expect(LogType.Warning, new Regex("^The clip at 0\\.00 s in Push \\(Cube\\): Ease In and Ease Out do nothing in Tl"));
            using var baked = new Baked(Director("Cube", push).gameObject);
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void AdjacentClipsWarnOnlyWhenAnOverlapSurvivesTickRounding()
        {
            var track = ForceTrack(Timeline("Strike"));
            Clip(track, 1d, 70 / 60d, 4f);
            Clip(track, 130 / 60d, 83 / 60d, 0f);
            var first = track.GetClips().First();
            var next = track.GetClips().Last();
            double excess = first.end - next.start;
            Assert.Greater(excess, 0d);
            first.blendOutDuration = next.blendInDuration = excess;
            first.blendOutCurveMode = next.blendInCurveMode = TimelineClip.BlendCurveMode.Manual;
            Assert.IsTrue(first.hasBlendOut && next.hasBlendIn);
            Assert.IsNull(TlClipTimelineEditor.OverlapKeepsTheFirstClip(first));
            Assert.IsNull(TlClipTimelineEditor.OverlapKeepsTheFirstClip(next));
            Assert.IsNull(TlClipTimelineEditor.IgnoredByTl(first));
            Assert.IsNull(TlClipTimelineEditor.IgnoredByTl(next));
            first.blendOutDuration = next.blendInDuration = 1 / 60d;
            StringAssert.EndsWith(TlClipTimelineEditor.KeepsTheFirstClip, TlClipTimelineEditor.OverlapKeepsTheFirstClip(first));
            StringAssert.EndsWith(TlClipTimelineEditor.KeepsTheFirstClip, TlClipTimelineEditor.OverlapKeepsTheFirstClip(next));
            Assert.AreEqual(TlClipTimelineEditor.BlendCurveDoesNothing, TlClipTimelineEditor.IgnoredByTl(first));
            Assert.AreEqual(TlClipTimelineEditor.BlendCurveDoesNothing, TlClipTimelineEditor.IgnoredByTl(next));
        }

        [Test]
        public void ARatedPlaybackHandsOverToTheNextTimelineLikeOneXOverTheCrossedTicks()
        {
            var push = Timeline("Push");
            Clip(ForceTrack(push), 0, 0.5, 4f);
            var dash = Timeline("Dash");
            Clip(ForceTrack(dash), 0, 3, 8f);
            TlInspectorModel.SetSettings(push, TlEnd.Next, dash, 0);
            var cube = Director("Cube", push).gameObject;
            using var fast = new Baked(cube);
            using var slow = new Baked(cube);
            var fastLive = new LiveWorld(fast.World, true);
            var slowLive = new LiveWorld(slow.World, true);
            fastLive.Step(1);
            slowLive.Step(1);
            var fastEntities = fast.World.EntityManager;
            var slowEntities = slow.World.EntityManager;
            var fastEntity = fast.Single<TlTimelineSet>();
            var slowEntity = slow.Single<TlTimelineSet>();
            var pushAsset = new TlTimeline { Asset = TlTimelinePacker.AssetOf(push).ToAssetId() };
            fastEntities.GetBuffer<TimelineRequest>(fastEntity).SetSpeed(pushAsset, 40);
            var handedOver = false;
            for (var step = 1; step <= 40; step++)
            {
                fastLive.Step(1);
                var crossed = (step * 40 >> 4) - ((step - 1) * 40 >> 4);
                slowLive.Step(crossed);
                var a = fastEntities.GetBuffer<Playback>(fastEntity)[0];
                var b = slowEntities.GetBuffer<Playback>(slowEntity)[0];
                Assert.AreEqual(b.Timeline, a.Timeline, "step " + step + " timeline");
                Assert.AreEqual(b.Tick, a.Tick, "step " + step + " tick");
                handedOver |= a.Timeline != fastEntities.GetBuffer<TlTimelineSet>(fastEntity)[0].Id;
            }
            Assert.IsTrue(handedOver, "the run crossed the handover to Dash");
        }

        [Test]
        public void ExportedSceneNamesTheDirectorsTimelineAndRunsInTheSceneRunner()
        {
            var push = Timeline("Push");
            Clip(ForceTrack(push), 0, 2, 4f);
            var cube = Director("Cube", push).gameObject;
            var directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "tl-export-scene-" + Guid.NewGuid().ToString("N"));
            try
            {
                var path = TlSceneExport.Export(new[] { cube }, directory);
                var text = System.IO.File.ReadAllText(path);
                StringAssert.Contains("\"project\": \"tl.project.json\"", text);
                StringAssert.Contains("\"name\": \"Cube\"", text);
                StringAssert.Contains("\"timeline\": \"Push\"", text);
                Assert.AreEqual(text, System.IO.File.ReadAllText(TlSceneExport.Export(new[] { cube }, directory)), "exporting twice writes the same scene");
                var libraryPath = System.IO.Path.Combine(directory, "game.tlib");
                TlExport.Export(new[] { push }, libraryPath);
                var library = System.IO.File.ReadAllBytes(libraryPath);
                var scene = TlSceneRunner.Read(System.IO.File.ReadAllBytes(path), library);
                Assert.AreEqual(1, scene.Entities.Count);
                Assert.AreEqual(1, scene.Entities[0].Play.Count, "the director plays Push on awake");
                var early = TlSceneRunner.Run(scene, library, 10);
                Assert.AreEqual(early, TlSceneRunner.Run(scene, library, 10), "the same scene gives the same hash");
                Assert.AreNotEqual(early, TlSceneRunner.Run(scene, library, 20), "the playback moves");
            }
            finally
            {
                if (System.IO.Directory.Exists(directory))
                    System.IO.Directory.Delete(directory, true);
            }
        }

        [TestCase(true)]
        [TestCase(false)]
        public void SceneExportIncludesAnIndependentAlsoPlaysTimeline(bool mainPlaysOnAwake)
        {
            var ride = Timeline("Ride");
            Clip(ForceTrack(ride), 0, 2, 4f);
            var shake = Timeline("Shake");
            Clip(ForceTrack(shake), 0, 1, 8f);
            var director = Director("Platform", ride);
            director.playOnAwake = mainPlaysOnAwake;
            var alsoPlays = director.gameObject.AddComponent<TlAlsoPlays>();
            alsoPlays.Timelines.Add(shake);
            alsoPlays.PlayOnAwake.Add(shake);
            var directory = Path.Combine(Path.GetTempPath(), "tl-export-also-" + Guid.NewGuid().ToString("N"));
            try
            {
                var path = TlSceneExport.Export(new[] { director.gameObject }, directory);
                using var scene = Tl.Gen.Tlb.TlJson.ReadScene(File.ReadAllBytes(path));
                var starts = scene.RootElement.GetProperty("entities")[0].GetProperty("play").EnumerateArray().Select(play => play.GetProperty("timeline").GetString()).ToArray();
                CollectionAssert.AreEqual(mainPlaysOnAwake ? new[] { "Ride", "Shake" } : new[] { "Shake" }, starts);
                Assert.IsTrue(File.Exists(Path.Combine(directory, "Shake.json")));
            }
            finally
            {
                if (Directory.Exists(directory))
                    Directory.Delete(directory, true);
            }
        }

        [Test]
        public void MarkerOnlyTimelinesAreValidAndBothExportsAcceptThem()
        {
            var timeline = Timeline("Bells");
            timeline.CreateMarkerTrack();
            timeline.markerTrack.CreateMarker<TlMarker>(0.5).Data = new AutoKinds_Bell_TlMarkerData { Rings = 3 };
            Assert.AreEqual("OK. 1 Tl marker.", TlInspectorModel.Status(timeline));
            var directory = Path.Combine(Path.GetTempPath(), "tl-export-marker-" + Guid.NewGuid().ToString("N"));
            try
            {
                CollectionAssert.AreEqual(new[] { "Bells" }, TlExport.ExportJson(new[] { timeline }, directory));
                var path = Path.Combine(directory, "Bells.tlib");
                CollectionAssert.AreEqual(new[] { "Bells" }, TlExport.Export(new[] { timeline }, path));
                using var baked = new Baked(Director("Bell", timeline).gameObject);
                var packed = baked.World.EntityManager.GetBuffer<TlTimelineSet>(baked.Single<TlTimelineSet>())[0].Blob;
                var manifest = Tl.Gen.Tlb.LibraryBake.Manifest(new string[0], new string[0], packed.Value.TickRate);
                var resolver = Tl.Gen.Tlb.BakerAssemblyResolver.FromAssemblies(new[] { typeof(AutoKinds.Bell).Assembly });
                var json = File.ReadAllText(Path.Combine(directory, "Bells.json"));
                CollectionAssert.AreEqual(packed.Value.Tlb.ToArray(), Tl.Gen.Tlb.TimelineBaker.BakeJson(json, resolver, manifest: manifest));
            }
            finally
            {
                if (Directory.Exists(directory))
                    Directory.Delete(directory, true);
            }
        }

        [TestCase("Push", "edited Push")]
        [TestCase("tl.project", null)]
        public void JsonExportLeavesTheFolderUntouchedWhenFilesCollide(string name, string existing)
        {
            var first = Timeline("Dash");
            Clip(ForceTrack(first), 0, 1, 4f);
            var second = Timeline(name);
            Clip(ForceTrack(second), 0, 1, 8f);
            var directory = Path.Combine(Path.GetTempPath(), "tl-export-collision-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                var path = Path.Combine(directory, name + ".json");
                if (existing != null)
                    File.WriteAllText(path, existing);
                var error = Assert.Throws<InvalidOperationException>(() => TlExport.ExportJson(new[] { first, second }, directory));
                StringAssert.Contains(name + ".json", error.Message);
                CollectionAssert.AreEqual(existing == null ? new string[0] : new[] { path }, Directory.GetFiles(directory));
                if (existing != null)
                    Assert.AreEqual(existing, File.ReadAllText(path));
            }
            finally
            {
                Directory.Delete(directory, true);
            }
        }

        [Test]
        public void JsonExportUsesTheDestinationFoldersCaseRules()
        {
            var upper = Timeline("Push");
            Clip(ForceTrack(upper), 0, 1, 4f);
            var lower = Timeline("push");
            Clip(ForceTrack(lower), 0, 1, 8f);
            var directory = Path.Combine(Path.GetTempPath(), "tl-export-case-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                var probe = Path.Combine(directory, "CaseProbe");
                File.WriteAllText(probe, "");
                var ignoresCase = File.Exists(Path.Combine(directory, "caseprobe"));
                File.Delete(probe);
                if (ignoresCase)
                {
                    Assert.Throws<InvalidOperationException>(() => TlExport.ExportJson(new[] { upper, lower }, directory));
                    Assert.IsEmpty(Directory.GetFileSystemEntries(directory));
                }
                else
                {
                    CollectionAssert.AreEqual(new[] { "Push", "push" }, TlExport.ExportJson(new[] { upper, lower }, directory));
                    Assert.AreEqual(3, Directory.GetFiles(directory).Length);
                }
            }
            finally
            {
                Directory.Delete(directory, true);
            }
        }

        [Test]
        public void MissingImportFileLeavesProjectParamsUntouched()
        {
            var name = "test_" + Guid.NewGuid().ToString("N");
            var directory = Path.Combine(Path.GetTempPath(), "tl-import-missing-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                var project = Path.Combine(directory, "tl.project.json");
                var json = Tl.Gen.Tlb.TlJson.ExportProject(new[] { "Jump.json" }, new string[0], 60);
                var document = System.Text.Json.Nodes.JsonNode.Parse(json);
                document["params"] = new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonObject { ["name"] = name, ["type"] = "float" });
                File.WriteAllText(project, document.ToJsonString());
                var error = Assert.Throws<InvalidOperationException>(() => TlExport.ImportJson(project, "Assets"));
                Assert.AreEqual("Import stopped. The project lists Jump.json, but that file is missing.", error.Message);
                Assert.IsFalse(TlProjectSettings.instance.TryParamType(name, out _));
            }
            finally
            {
                TlProjectSettings.instance.RemoveParam(name);
                Directory.Delete(directory, true);
            }
        }

        [Test]
        public void MissingPlayNextWarnsAndPacksTheSameBytesAsStop()
        {
            var timeline = Timeline("Push");
            Clip(ForceTrack(timeline), 0, 2, 4f);
            var baker = new TlBaker(null, Entity.Null, new HashSet<ComponentType>(), null);
            var rate = TlProjectSettings.instance.TicksPerSecond;
            var catalog = TlTimelinePacker.Catalog;
            using var stop = TlTimelinePacker.Pack(timeline, rate, catalog, ref baker, timeline, out _);
            TlInspectorModel.SetSettings(timeline, TlEnd.Next, null, 0);
            const string warning = "Choose a Timeline in Play next, or change When it ends to Stop.";
            Assert.AreEqual(warning, TlInspectorModel.Status(timeline));
            LogAssert.Expect(LogType.Warning, "Push: " + warning);
            using var next = TlTimelinePacker.Pack(timeline, rate, catalog, ref baker, timeline, out _);
            CollectionAssert.AreEqual(stop.Value.Tlb.ToArray(), next.Value.Tlb.ToArray());
        }

        [Test]
        public void NamedChannelsExportAsNamesAndBakeToThePackedBytes()
        {
            var settings = TlProjectSettings.instance;
            var push = Timeline("Push");
            Clip(ForceTrack(push), 0, 2, 4f);
            TlInspectorModel.SetSettings(push, TlEnd.Stop, null, 2);
            var directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "tl-export-channels-" + Guid.NewGuid().ToString("N"));
            try
            {
                Assert.IsTrue(settings.TrySetChannelName(1, "body", out _));
                Assert.IsTrue(settings.TrySetChannelName(2, "voice", out _));
                Assert.IsFalse(settings.TrySetChannelName(3, "voice", out var clash));
                StringAssert.Contains("Channel 2", clash);
                Assert.AreEqual("3", settings.ChannelName(3), "an unnamed channel is its number");
                TlExport.ExportJson(new[] { push }, directory);
                var json = System.IO.File.ReadAllText(System.IO.Path.Combine(directory, "Push.json"));
                StringAssert.Contains("\"channel\": \"voice\"", json);
                using (var project = Tl.Gen.Tlb.TlJson.ReadProject(System.IO.File.ReadAllBytes(System.IO.Path.Combine(directory, "tl.project.json"))))
                    CollectionAssert.AreEqual(new[] { "body", "voice" }, project.RootElement.GetProperty("channels").EnumerateArray().Select(e => e.GetString()).ToArray());
                var rate = settings.TicksPerSecond;
                var resolver = Tl.Gen.Tlb.BakerAssemblyResolver.FromAssemblies(new[] { push.GetOutputTracks().OfType<TlTrack>().First().Template.ClipType.Assembly, typeof(TlNoSettings<>).Assembly });
                var manifest = Tl.Gen.Tlb.LibraryBake.Manifest(new string[0], new[] { "body", "voice" }, rate);
                var baker = new TlBaker(null, Entity.Null, new HashSet<ComponentType>(), null);
                var blob = TlTimelinePacker.Pack(push, rate, TlTimelinePacker.Catalog, ref baker, push, out _);
                try
                {
                    var packed = blob.Value.Tlb.ToArray();
                    CollectionAssert.AreEqual(packed, Tl.Gen.Tlb.TimelineBaker.BakeJson(json, resolver, manifest: manifest), "JSON with named channels bakes to the packed bytes");
                    Assert.AreEqual(json, Tl.Gen.Tlb.TimelineJson.Decode(packed, resolver, manifest));
                }
                finally
                {
                    blob.Dispose();
                }
            }
            finally
            {
                settings.ResetChannelNames();
                if (System.IO.Directory.Exists(directory))
                    System.IO.Directory.Delete(directory, true);
            }
        }

        [Test]
        public void ExportWritesJsonThatBakesToTheSamePackedBytes()
        {
            var push = Timeline("Push");
            Clip(ForceTrack(push), 0, 2, 4f);
            Clip(ForceTrack(push), 1, 2, 6f);
            var dash = Timeline("Dash");
            Clip(ForceTrack(dash), 0, 1, 8f);
            ThenPlayClipOn(push, dash, null);
            var directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "tl-export-json-" + Guid.NewGuid().ToString("N"));
            try
            {
                var names = TlExport.ExportJson(new[] { push }, directory);
                CollectionAssert.AreEquivalent(new[] { "Push", "Dash" }, names);
                using (var project = Tl.Gen.Tlb.TlJson.ReadProject(System.IO.File.ReadAllBytes(System.IO.Path.Combine(directory, "tl.project.json"))))
                    Assert.AreEqual(2, project.RootElement.GetProperty("timelines").GetArrayLength());
                var rate = TlProjectSettings.instance.TicksPerSecond;
                var assemblies = push.GetOutputTracks().OfType<TlTrack>().Select(t => t.Template.ClipType.Assembly).Append(typeof(TlNoSettings<>).Assembly).Distinct().ToArray();
                var resolver = Tl.Gen.Tlb.BakerAssemblyResolver.FromAssemblies(assemblies);
                foreach (var (timeline, refs) in new[] { (push, new[] { "Dash" }), (dash, new string[0]) })
                {
                    var baker = new TlBaker(null, Entity.Null, new HashSet<ComponentType>(), null);
                    var blob = TlTimelinePacker.Pack(timeline, rate, TlTimelinePacker.Catalog, ref baker, timeline, out _);
                    try
                    {
                        var packed = blob.Value.Tlb.ToArray();
                        var json = System.IO.File.ReadAllText(System.IO.Path.Combine(directory, timeline.name + ".json"));
                        var manifest = Tl.Gen.Tlb.LibraryBake.Manifest(refs, new string[0], rate);
                        CollectionAssert.AreEqual(packed, Tl.Gen.Tlb.TimelineBaker.BakeJson(json, resolver, manifest: manifest), timeline.name + " JSON bakes to the packed bytes");
                        Assert.AreEqual(json, Tl.Gen.Tlb.TimelineJson.Decode(packed, resolver, manifest), timeline.name + " decodes to the exported JSON");
                    }
                    finally
                    {
                        blob.Dispose();
                    }
                }
            }
            finally
            {
                if (System.IO.Directory.Exists(directory))
                    System.IO.Directory.Delete(directory, true);
            }
        }

        [Test]
        public void ImportBuildsTimelinesThatExportToTheSameJson()
        {
            var push = Timeline("Push");
            Clip(ForceTrack(push), 0, 2, 4f).Falloff = AnimationCurve.EaseInOut(0f, 0f, 1f, 1f);
            Clip(ForceTrack(push), 1, 2, 6f);
            var dash = Timeline("Dash");
            Clip(ForceTrack(dash), 0, 1, 8f);
            ThenPlayClipOn(push, dash, dash);
            TlInspectorModel.SetSettings(push, TlEnd.Next, dash, 0);
            TlInspectorModel.SetSettings(dash, TlEnd.Loop, null, 0);
            var first = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "tl-import-" + Guid.NewGuid().ToString("N"));
            var second = first + "-again";
            try
            {
                TlExport.ExportJson(new[] { push }, first);
                var imported = TlExport.ImportJson(System.IO.Path.Combine(first, "tl.project.json"));
                _made.AddRange(imported);
                CollectionAssert.AreEquivalent(new[] { "Push", "Dash" }, imported.Select(t => t.name));
                TlExport.ExportJson(imported, second);
                var files = System.IO.Directory.GetFiles(first).Select(f => System.IO.Path.GetFileName(f)).OrderBy(n => n, StringComparer.Ordinal).ToArray();
                CollectionAssert.AreEqual(files, System.IO.Directory.GetFiles(second).Select(f => System.IO.Path.GetFileName(f)).OrderBy(n => n, StringComparer.Ordinal).ToArray());
                foreach (var file in files)
                    Assert.AreEqual(System.IO.File.ReadAllText(System.IO.Path.Combine(first, file)), System.IO.File.ReadAllText(System.IO.Path.Combine(second, file)), file + " exports the same after an import");
            }
            finally
            {
                foreach (var directory in new[] { first, second })
                    if (System.IO.Directory.Exists(directory))
                        System.IO.Directory.Delete(directory, true);
            }
        }

        [Test]
        public void UnityAuthoringStaysAtSixtyTicksPerSecond()
        {
            Assert.AreEqual(60, TlProjectSettings.DefaultTicksPerSecond);
            var timeline = TlTimelines.CreateAsset();
            _made.Add(timeline);
            Assert.AreEqual(60.0, timeline.editorSettings.frameRate, 1e-9);
            var settings = TlProjectSettings.instance;
            Assert.Throws<ArgumentOutOfRangeException>(() => settings.SetTicksPerSecond(0));
            Assert.Throws<ArgumentException>(() => settings.SetTicksPerSecond(120));
            Assert.DoesNotThrow(() => settings.SetTicksPerSecond(60));
            Assert.AreEqual(60u, settings.TicksPerSecond);
            Assert.AreEqual(settings.TicksPerSecond, TlBaking.TicksPerSecond);
            Assert.AreEqual(60, TlBaking.Ticks(1.0));
        }

        TimelineAsset Timeline(string name)
        {
            var timeline = ScriptableObject.CreateInstance<TimelineAsset>();
            timeline.name = name;
            _made.Add(timeline);
            return timeline;
        }

        static TlTrack ForceTrack(TimelineAsset timeline)
        {
            return TlTrackSwap.Replace(timeline.CreateTrack<TestForceMenu>(null, "Force"));
        }

        static ForceContract_ForceClip_TlData Clip(TlTrack track, double start, double duration, float strength)
        {
            var clip = track.CreateClip<TlClip>();
            clip.start = start;
            clip.duration = duration;
            var data = (ForceContract_ForceClip_TlData)((TlClip)clip.asset).Data;
            data.Direction = new float3(1f, 0f, 0f);
            data.Strength = strength;
            return data;
        }

        PlayableDirector Director(string name, TimelineAsset timeline)
        {
            var gameObject = new GameObject(name);
            _made.Add(gameObject);
            var director = gameObject.AddComponent<PlayableDirector>();
            director.playableAsset = timeline;
            director.playOnAwake = true;
            return director;
        }

        static Type EditorTypeFor(UnityEngine.Object target)
        {
            var editor = UnityEditor.Editor.CreateEditor(target);
            try
            {
                return editor.GetType();
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(editor);
            }
        }

        sealed class Baked : IDisposable
        {
            public readonly World World;
            readonly BlobAssetStore _blobs;

            public Baked(params GameObject[] roots) : this(false, RequireKinds(roots)) { }

            static GameObject[] RequireKinds(GameObject[] roots)
            {
                FixtureKinds.Require();
                return roots;
            }

            public Baked(bool forPlayer, params GameObject[] roots)
            {
                var hybrid = typeof(Baker<>).Assembly;
                var utility = hybrid.GetType("Unity.Entities.BakingUtility", true);
                var flags = Enum.Parse(utility.GetNestedType("BakingFlags", BindingFlags.Public | BindingFlags.NonPublic), forPlayer ? "AssignName, IsBuildingForPlayer" : "AssignName");
                World = new World("TlTimelineBakingTest");
                _blobs = new BlobAssetStore(128);
                var settings = Activator.CreateInstance(hybrid.GetType("Unity.Entities.BakingSettings", true), flags, _blobs);
                utility.GetMethod("BakeGameObjects", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, new object[] { World, roots, settings });
            }

            public int Count<T>() where T : unmanaged, IBufferElementData
            {
                using var query = World.EntityManager.CreateEntityQuery(new EntityQueryDesc { All = new[] { ComponentType.ReadOnly<T>() }, Options = EntityQueryOptions.IncludeDisabledEntities | EntityQueryOptions.IncludePrefab });
                return query.CalculateEntityCount();
            }

            public Entity Single<T>() where T : unmanaged, IBufferElementData
            {
                using var query = World.EntityManager.CreateEntityQuery(ComponentType.ReadOnly<T>());
                using var found = query.ToEntityArray(Allocator.Temp);
                Assert.AreEqual(1, found.Length, typeof(T).Name + " entities");
                return found[0];
            }

            public void Dispose()
            {
                World.Dispose();
                _blobs.Dispose();
            }
        }
    }

    static class FixtureKinds
    {
        public static void Require()
        {
            if (TlTimelinePacker.Catalog.Names.Count < TimelineKindSets.Registry.Count)
                Assert.Ignore("This project has more kinds than Tl allows, so tl.unity's test kinds are left out of the timeline kinds (IAFahim/tl.unity#75). This test runs in tl.unity's own project.");
        }
    }
}
