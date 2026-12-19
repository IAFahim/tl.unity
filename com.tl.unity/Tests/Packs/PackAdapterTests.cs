using System;
using System.Reflection;
using NUnit.Framework;
using Tl.Generated;
using Tl.Pack.Motion;
using Tl.Pack.Stats;
using Tl.Unity;
using Tl.Unity.Editor;
using Pose = Tl.Pack.Motion.Pose;
using TlPacks.Stats;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
#if TL_URP
using Unity.Rendering;
#endif
using Unity.Transforms;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;

namespace TlPacks.Tests
{
    public class PackAdapterTests
    {
        GameObject _made;
        TimelineAsset _timeline;

        [TearDown]
        public void TearDown()
        {
            if (_made != null)
                UnityEngine.Object.DestroyImmediate(_made);
            if (_timeline != null)
                UnityEngine.Object.DestroyImmediate(_timeline);
        }

        [Test]
        public void EveryPackClipGetsATimelineMenuEntry()
        {
            var wanted = TlMenuStubFiles.Wanted();
            foreach (var stub in new[] { "Tl_Pack_Motion_MoveClip_TlMenu.cs", "Tl_Pack_Motion_ScaleClip_TlMenu.cs", "Tl_Pack_Motion_SpinClip_TlMenu.cs", "Tl_Pack_Motion_TintClip_TlMenu.cs", "Tl_Pack_Stats_HitClip_TlMenu.cs", "Tl_Pack_Stats_HealClip_TlMenu.cs", "Tl_Pack_Stats_PoisonClip_TlMenu.cs", "Tl_Pack_Stats_BuffClip_TlMenu.cs", "Tl_Pack_Inventory_GiveClip_TlMenu.cs", "Tl_Pack_Inventory_CraftClip_TlMenu.cs", "Tl_Pack_Force_ForceClip_TlMenu.cs" })
                Assert.IsTrue(wanted.ContainsKey(stub), stub);
            StringAssert.Contains("\"Motion/Tint\"", wanted["Tl_Pack_Motion_TintClip_TlMenu.cs"]);
            StringAssert.Contains("TlMenuMarker", wanted["Tl_Pack_Inventory_PickupMarker_TlMarkerMenu.cs"]);
        }

        [Test]
        public void SameNamedClipsInTwoNamespacesGetTwoMirrors()
        {
            var pack = Type.GetType("Tl.Generated.Tl_Pack_Force_ForceClip_TlData, Tl.Pack.Force", true);
            var game = Type.GetType("Tl.Generated.ForceContract_ForceClip_TlData, Tl.Unity.ForceContract", true);
            Assert.AreEqual("Tl.Pack.Force.ForceClip", ((TlClipData)Activator.CreateInstance(pack)).ClipType.FullName);
            Assert.AreEqual("ForceContract.ForceClip", ((TlClipData)Activator.CreateInstance(game)).ClipType.FullName);
        }

        [Test]
        public void AScaleAndTintTimelineBakesPoseTintIdentityScaleAndWhite()
        {
            _timeline = ScriptableObject.CreateInstance<TimelineAsset>();
            _timeline.name = "Breathe";
            var scale = _timeline.CreateTrack<TlTrack>(null, "Scale");
            scale.Template = new Tl_Pack_Motion_ScaleClip_TlData();
            var clip = scale.CreateClip<TlClip>();
            clip.start = 0;
            clip.duration = 1;
            var tint = _timeline.CreateTrack<TlTrack>(null, "Tint");
            tint.Template = new Tl_Pack_Motion_TintClip_TlData();
            clip = tint.CreateClip<TlClip>();
            clip.start = 0;
            clip.duration = 1;
            _made = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            var director = _made.AddComponent<PlayableDirector>();
            director.playableAsset = _timeline;
            using var baked = new Baked(_made);
            var entities = baked.World.EntityManager;
            var entity = baked.Single<TlTimelineSet>();
            Assert.IsTrue(entities.HasComponent<Pose>(entity));
            Assert.IsTrue(entities.HasComponent<Tint>(entity));
            Assert.AreEqual(float4x4.identity, entities.GetComponentData<PostTransformMatrix>(entity).Value);
#if TL_URP
            Assert.AreEqual(new float4(1f, 1f, 1f, 1f), entities.GetComponentData<URPMaterialPropertyBaseColor>(entity).Value);
#endif
        }

        [Test]
        public void ScrubbingAScaleClipPreviewsItsStretch()
        {
            _timeline = ScriptableObject.CreateInstance<TimelineAsset>();
            _timeline.name = "Stretch";
            var scale = _timeline.CreateTrack<TlTrack>(null, "Scale");
            scale.Template = new Tl_Pack_Motion_ScaleClip_TlData();
            var clip = scale.CreateClip<TlClip>();
            clip.start = 0;
            clip.duration = 1;
            var stretch = (Tl_Pack_Motion_ScaleClip_TlData)((TlClip)clip.asset).Data;
            stretch.From = new Tl.Mathematics.float3(2f, 3f, 4f);
            stretch.To = new Tl.Mathematics.float3(2f, 3f, 4f);
            _made = GameObject.CreatePrimitive(PrimitiveType.Cube);
            var director = _made.AddComponent<PlayableDirector>();
            director.playableAsset = _timeline;
            director.playOnAwake = true;
            try
            {
                var shown = TlPreview.Evaluate(director, 0.5);
                Assert.IsTrue(shown.Ran);
                Assert.AreEqual(new float3(2f, 3f, 4f), shown.LocalScale, "the preview shows the Scale clip's stretch");
            }
            finally
            {
                TlPreview.Clear();
            }
        }

        [Test]
        public void SpinTurnsOnTopOfTheRestRotationAndLeavesOtherTurnsAloneWhileTheYawHolds()
        {
            using var world = new World("TlSpinTest");
            var entities = world.EntityManager;
            var tilted = quaternion.RotateX(math.radians(90f));
            var spinner = entities.CreateEntity(typeof(LocalTransform), typeof(Pose));
            entities.SetComponentData(spinner, LocalTransform.FromRotation(tilted));
            entities.SetComponentData(spinner, new Pose { Yaw = 90f, Has = 4 });
            var presentation = world.CreateSystem<TlPacks.Motion.MotionPresentationSystem>();
            presentation.Update(world.Unmanaged);
            entities.CompleteAllTrackedJobs();
            var expected = math.mul(quaternion.RotateY(math.radians(90f)), tilted);
            Assert.Greater(math.abs(math.dot(expected.value, entities.GetComponentData<LocalTransform>(spinner).Rotation.value)), 1f - 1e-5f, "the yaw turns the tilted object, it does not replace the tilt");
            var turnedByGameplay = quaternion.RotateZ(math.radians(30f));
            entities.SetComponentData(spinner, LocalTransform.FromRotation(turnedByGameplay));
            presentation.Update(world.Unmanaged);
            entities.CompleteAllTrackedJobs();
            Assert.AreEqual(turnedByGameplay, entities.GetComponentData<LocalTransform>(spinner).Rotation, "a yaw that does not move leaves other rotations alone");
        }

#if TL_URP
        [Test]
        public void ATintClipAlsoReachesRenderersOnChildObjects()
        {
            _timeline = ScriptableObject.CreateInstance<TimelineAsset>();
            _timeline.name = "Blush";
            var tint = _timeline.CreateTrack<TlTrack>(null, "Tint");
            tint.Template = new Tl_Pack_Motion_TintClip_TlData();
            var clip = tint.CreateClip<TlClip>();
            clip.start = 0;
            clip.duration = 1;
            _made = new GameObject("Hero");
            var director = _made.AddComponent<PlayableDirector>();
            director.playableAsset = _timeline;
            var body = GameObject.CreatePrimitive(PrimitiveType.Capsule);
            body.transform.SetParent(_made.transform);
            CollectionAssert.AreEqual(new[] { body.GetComponent<Renderer>() }, TlPacks.Motion.Editor.MotionTintPreview.RenderersTintedBy(director));
            using var baked = new Baked(_made);
            var entities = baked.World.EntityManager;
            var hero = baked.Single<TlTimelineSet>();
            var children = entities.GetBuffer<TlPacks.Motion.TintedChildRenderer>(hero);
            Assert.AreEqual(1, children.Length, "the capsule under the hero is tinted with it");
            Assert.IsTrue(entities.HasComponent<URPMaterialPropertyBaseColor>(children[0].Renderer));
        }
#endif

        [Test]
        public void TlStatsKeepsTheDesignersStartingValues()
        {
            _timeline = ScriptableObject.CreateInstance<TimelineAsset>();
            _timeline.name = "Duel";
            var hits = _timeline.CreateTrack<TlTrack>(null, "Hit");
            hits.Template = new Tl_Pack_Stats_HitClip_TlData();
            var clip = hits.CreateClip<TlClip>();
            clip.start = 0;
            clip.duration = 1;
            _made = new GameObject("Hero");
            var director = _made.AddComponent<PlayableDirector>();
            director.playableAsset = _timeline;
            var stats = _made.AddComponent<TlStatsAuthoring>();
            stats.Health = 80;
            stats.MaxHealth = 120;
            stats.Attack = 7;
            using var baked = new Baked(_made);
            var entities = baked.World.EntityManager;
            var entity = baked.Single<TlTimelineSet>();
            var health = entities.GetComponentData<Health>(entity);
            Assert.AreEqual(80, health.Value);
            Assert.AreEqual(120, health.Max);
            Assert.AreEqual(7, entities.GetComponentData<Attack>(entity).Base);
        }

        [Test]
        public void TlBagKeepsTheDesignersStartingItemsAndAPickupMarkerReachesTheBag()
        {
            _timeline = ScriptableObject.CreateInstance<TimelineAsset>();
            _timeline.name = "Loot";
            _timeline.CreateMarkerTrack();
            var pickup = _timeline.markerTrack.CreateMarker<TlMarker>(0.5);
            pickup.Data = new Tl_Pack_Inventory_PickupMarker_TlMarkerData { Item = Tl.Pack.Inventory.Item.Coin, Count = 10 };
            _made = new GameObject("Backpack");
            var director = _made.AddComponent<PlayableDirector>();
            director.playableAsset = _timeline;
            var bag = _made.AddComponent<TlPacks.Inventory.TlBagAuthoring>();
            bag.Stone = 2;
            bag.Key = 1;
            using var baked = new Baked(_made);
            var entities = baked.World.EntityManager;
            var entity = baked.Single<TlTimelineSet>();
            var start = entities.GetComponentData<Tl.Pack.Inventory.Bag>(entity);
            Assert.AreEqual(2, start.Stone);
            Assert.AreEqual(1, start.Key);
            Assert.AreEqual(0, start.Coin);
            Assert.IsTrue(entities.HasComponent(entity, ComponentType.ReadWrite(TimelineKindSets.Registry[TimelineKindSets.Registry.IndexOf("Tl.Pack.Inventory.InventoryItems")].Entry)), "the pickup marker reaches the InventoryItems kind");
        }

        [Test]
        public void AForceClipBakesAPushThatMovesTheObjectForOneTickThenClears()
        {
            _timeline = ScriptableObject.CreateInstance<TimelineAsset>();
            _timeline.name = "Shove";
            var shove = _timeline.CreateTrack<TlTrack>(null, "Force");
            shove.Template = new Tl_Pack_Force_ForceClip_TlData();
            var clip = shove.CreateClip<TlClip>();
            clip.start = 0;
            clip.duration = 1;
            _made = new GameObject("Crate");
            var director = _made.AddComponent<PlayableDirector>();
            director.playableAsset = _timeline;
            using var baked = new Baked(_made);
            var entities = baked.World.EntityManager;
            var crate = baked.Single<TlTimelineSet>();
            Assert.IsTrue(entities.HasComponent<Tl.Pack.Force.Force>(crate), "the Force clip reaches the pushed object");
            Assert.IsTrue(entities.HasComponent<LocalTransform>(crate), "the pushed object can move");
            entities.SetComponentData(crate, LocalTransform.Identity);
            entities.SetComponentData(crate, new Tl.Pack.Force.Force { Value = new Tl.Mathematics.float3(3f, 0f, -1f) });
            const float secondsPerTick = 0.5f;
            baked.World.SetTime(new Unity.Core.TimeData(secondsPerTick, secondsPerTick));
            var push = baked.World.CreateSystem<TlPacks.Force.ForcePushSystem>();
            push.Update(baked.World.Unmanaged);
            entities.CompleteAllTrackedJobs();
            Assert.AreEqual(new float3(1.5f, 0f, -0.5f), entities.GetComponentData<LocalTransform>(crate).Position);
            Assert.AreEqual(0f, entities.GetComponentData<Tl.Pack.Force.Force>(crate).Value.x);
            Assert.AreEqual(0f, entities.GetComponentData<Tl.Pack.Force.Force>(crate).Value.z);
            push.Update(baked.World.Unmanaged);
            entities.CompleteAllTrackedJobs();
            Assert.AreEqual(new float3(1.5f, 0f, -0.5f), entities.GetComponentData<LocalTransform>(crate).Position, "a push that no clip renews moves nothing on the next tick");
        }

        sealed class Baked : IDisposable
        {
            public readonly World World;
            readonly BlobAssetStore _blobs;

            public Baked(params GameObject[] roots)
            {
                var hybrid = typeof(Baker<>).Assembly;
                var utility = hybrid.GetType("Unity.Entities.BakingUtility", true);
                var flags = Enum.Parse(utility.GetNestedType("BakingFlags", BindingFlags.Public | BindingFlags.NonPublic), "AssignName");
                World = new World("TlPackBakingTest");
                _blobs = new BlobAssetStore(128);
                var settings = Activator.CreateInstance(hybrid.GetType("Unity.Entities.BakingSettings", true), flags, _blobs);
                utility.GetMethod("BakeGameObjects", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, new object[] { World, roots, settings });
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
}
