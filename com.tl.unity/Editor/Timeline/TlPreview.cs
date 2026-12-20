using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Unity.Collections;
using Unity.Core;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;
using UnityEditor;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;

namespace Tl.Unity.Editor
{
    [InitializeOnLoad]
#if UNITY_7000_0_OR_NEWER
    [global::Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup]
#endif
    public static class TlPreview
    {
        sealed class Session : IDisposable
        {
            public World Baked;
            public BlobAssetStore Blobs;
            public long Version;
            public Vector3 Position;
            public Quaternion Rotation;
            public Vector3 Scale;
            public uint LastTick = uint.MaxValue;
            public bool PlayableHandsOver;

            public void Dispose()
            {
                if (Baked != null && Baked.IsCreated)
                    Baked.Dispose();
                if (Blobs.IsCreated)
                    Blobs.Dispose();
            }
        }

        public struct Result
        {
            public bool Ran;
            public int Steps;
            public uint Tick;
            public float3 Position;
            public quaternion Rotation;
            public float Scale;
            public float3 LocalScale;
        }

        public delegate void TickReader(EntityManager entities, Entity director, uint tick);

        public delegate IDisposable ParamsPreview(World world, Entity entity, PlayableDirector director);

        public delegate void PreviewedTick(EntityManager entities, Entity director, PlayableDirector directorObject);

        public static event PreviewedTick Previewed;

        public static event Action<PlayableDirector> PreviewEnded;

        public static ParamsPreview PreviewParams;

        sealed class PreviewScope : IDisposable
        {
            public IDisposable Value;

            public void Dispose()
            {
                Value?.Dispose();
                Value = null;
            }
        }

        public static event Action<PlayableDirector> Evaluated;

        public delegate bool SceneEvaluator(PlayableDirector director, uint tick, bool showOnObject, out Result result);

        public static event SceneEvaluator ScenePreview
        {
            add
            {
                if (value != null && !s_Evaluators.Contains(value))
                    s_Evaluators.Add(value);
            }
            remove => s_Evaluators.Remove(value);
        }

        static readonly List<SceneEvaluator> s_Evaluators = new List<SceneEvaluator>();
        static readonly HashSet<PlayableDirector> s_SceneSessions = new HashSet<PlayableDirector>();
        static readonly HashSet<PlayableDirector> s_Disconnected = new HashSet<PlayableDirector>();
        static readonly Dictionary<PlayableDirector, Session> s_Sessions = new Dictionary<PlayableDirector, Session>();
        static List<Type> s_Systems;

        static TlPreview()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess())
                return;
            TlPreviewHook.Evaluate = OnEvaluate;
            TlPreviewHook.MixerDestroyed = MixerDestroyed;
            AssemblyReloadEvents.beforeAssemblyReload += Release;
            EditorApplication.playModeStateChanged += OnPlayMode;
            EditorApplication.update += ForgetStopped;
        }

        static void OnPlayMode(PlayModeStateChange change) => Clear();

        static void Release()
        {
            Clear();
            TlPreviewHook.Evaluate = null;
            TlPreviewHook.MixerDestroyed = null;
            AssemblyReloadEvents.beforeAssemblyReload -= Release;
            EditorApplication.playModeStateChanged -= OnPlayMode;
            EditorApplication.update -= ForgetStopped;
        }

        public static int TickOf(PlayableDirector director) => (int)TlTimelinePacker.Ticks(director.time, TlProjectSettings.instance.TicksPerSecond);

        static void OnEvaluate(PlayableDirector director)
        {
            if (director == null || EditorApplication.isPlayingOrWillChangePlaymode || !AnimationMode.InAnimationMode())
                return;
            if (s_Disconnected.Count != 0) s_Disconnected.Remove(director);
            Evaluated?.Invoke(director);
            var tick = (uint)TickOf(director);
            if (TryScene(director, tick, true, out _))
                return;
            var session = SessionOf(director, out var rebaked);
            if (session == null)
                return;
            if (!rebaked && tick == session.LastTick)
                return;
            session.LastTick = tick;
            var result = Simulate(session, tick, director, true);
            if (result.Ran)
                Write(director.transform, result);
        }

        public static Result Evaluate(PlayableDirector director, double time)
        {
            if (director == null)
                return default;
            var tick = TlTimelinePacker.Ticks(time, TlProjectSettings.instance.TicksPerSecond);
            if (TryScene(director, tick, false, out var result))
                return result;
            var session = SessionOf(director, out _);
            if (session == null)
                return default;
            return Simulate(session, tick, director, false);
        }

        static bool TryScene(PlayableDirector director, uint tick, bool show, out Result result)
        {
            for (var i = 0; i < s_Evaluators.Count; i++)
            {
                if (!s_Evaluators[i](director, tick, show, out result))
                    continue;
                if (s_Sessions.TryGetValue(director, out var previous))
                {
                    previous.Dispose();
                    s_Sessions.Remove(director);
                }
                s_SceneSessions.Add(director);
                return true;
            }
            if (s_SceneSessions.Remove(director))
                PreviewEnded?.Invoke(director);
            result = default;
            return false;
        }

        public static long Version(PlayableDirector director) => director == null ? 0 : VersionOf(director);

        public static bool Record(PlayableDirector director, TickReader readTick)
        {
            if (director == null || readTick == null)
                return false;
            var session = SessionOf(director, out _);
            if (session == null)
                return false;
            using var world = new World("Tl Preview Record", WorldFlags.Editor);
            DefaultWorldInitialization.AddSystemsToRootLevelSystemGroups(world, Systems());
            var source = session.Baked.EntityManager;
            using (var all = source.UniversalQuery.ToEntityArray(Allocator.Temp))
                TimelineTicks.CopyEntitiesFrom(world.EntityManager, source, all);
            var entities = world.EntityManager;
            using var query = entities.CreateEntityQuery(ComponentType.ReadOnly<TlTimelineSet>(), ComponentType.ReadOnly<Playback>());
            if (query.IsEmpty)
                return false;
            var entity = query.GetSingletonEntity();
            if (entities.HasComponent<LocalTransform>(entity))
                StartFromRest(entities, entity, session);
            var init = world.GetExistingSystemManaged<InitializationSystemGroup>();
            var group = world.GetExistingSystemManaged<TlSimulationGroup>();
            var ticksPerSecond = TlProjectSettings.instance.TicksPerSecond;
            var delta = 1f / ticksPerSecond;
            var limit = (int)TlTimelinePacker.Ticks(director.playableAsset is TimelineAsset timeline ? timeline.duration : 0, ticksPerSecond) + 64;
            ushort playable = 0;
            var started = false;
            var lastTick = 0u;
            var read = false;
            using var preview = new PreviewScope();
            for (var step = 0; step < limit; step++)
            {
                world.SetTime(new TimeData(step * (double)delta, delta));
                init.Update();
                if (step == 0 && PreviewParams != null)
                    preview.Value = PreviewParams(world, entity, director);
                group?.Update();
                entities.CompleteAllTrackedJobs();
                if (playable == 0)
                {
                    var set = entities.GetBuffer<TlTimelineSet>(entity, true);
                    playable = set.Length > 0 ? set[0].Id : (ushort)0;
                }
                var playbacks = entities.GetBuffer<Playback>(entity, true);
                var followed = -1;
                for (var i = 0; i < playbacks.Length && playable != 0; i++)
                    if (playbacks[i].Timeline == playable)
                    {
                        followed = i;
                        break;
                    }
                if (followed < 0)
                {
                    if (!started)
                        continue;
                    readTick(entities, entity, read ? lastTick + 1 : 0);
                    return true;
                }
                started = true;
                var playback = playbacks[followed];
                if ((playback.Flags & global::Tl.PlaybackFlags.StartPending) != 0 || (read && playback.Tick == lastTick))
                    continue;
                lastTick = playback.Tick;
                read = true;
                readTick(entities, entity, lastTick);
            }
            return started;
        }

        public static void Clear()
        {
            var ended = new HashSet<PlayableDirector>(s_Sessions.Keys);
            s_Disconnected.Clear();
            ended.UnionWith(s_SceneSessions);
            s_SceneSessions.Clear();
            foreach (var session in s_Sessions.Values)
                session.Dispose();
            s_Sessions.Clear();
            foreach (var director in ended)
                PreviewEnded?.Invoke(director);
        }

        static void MixerDestroyed(PlayableDirector director)
        {
            if (s_SceneSessions.Contains(director) || s_Sessions.ContainsKey(director))
                s_Disconnected.Add(director);
        }

        static bool CanPreview(PlayableDirector director)
        {
            if (director == null || !director.isActiveAndEnabled || !(director.playableAsset is TimelineAsset timeline)) return false;
            foreach (var track in timeline.GetOutputTracks())
                if (track is TlTrack && track.hasClips && !track.mutedInHierarchy) return true;
            return false;
        }

        static void ForgetStopped()
        {
            if ((s_Sessions.Count > 0 || s_SceneSessions.Count > 0) && !AnimationMode.InAnimationMode())
                Clear();
            if (s_Disconnected.Count == 0) return;
            var disconnected = s_Disconnected.ToArray();
            s_Disconnected.Clear();
            foreach (var director in disconnected)
            {
                if (CanPreview(director)) continue;
                bool ended = s_SceneSessions.Remove(director);
                if (s_Sessions.TryGetValue(director, out var session))
                {
                    session.Dispose();
                    s_Sessions.Remove(director);
                    ended = true;
                }
                if (ended) PreviewEnded?.Invoke(director);
            }
        }

        static Session SessionOf(PlayableDirector director, out bool rebaked)
        {
            rebaked = false;
            var version = VersionOf(director);
            if (s_Sessions.TryGetValue(director, out var session) && session.Version == version)
                return session;
            var rest = session;
            var position = rest != null ? rest.Position : director.transform.localPosition;
            var rotation = rest != null ? rest.Rotation : director.transform.localRotation;
            var scale = rest != null ? rest.Scale : director.transform.localScale;
            session?.Dispose();
            s_Sessions.Remove(director);
            var settings = TlDirectorTimelines.Settings(director.playableAsset as TimelineAsset);
            var fresh = new Session { Version = version, Position = position, Rotation = rotation, Scale = scale, PlayableHandsOver = settings != null && settings.End == TlEnd.Next && settings.Next != null };
            try
            {
                fresh.Blobs = new BlobAssetStore(128);
                fresh.Baked = new World("Tl Preview Bake", WorldFlags.Editor);
                Bake(fresh.Baked, director.gameObject, fresh.Blobs);
            }
            catch (Exception error)
            {
                fresh.Dispose();
                Debug.LogWarning("Tl could not preview " + director.name + ": " + (error.InnerException ?? error).Message, director);
                return null;
            }
            s_Sessions[director] = fresh;
            rebaked = true;
            return fresh;
        }

        static long VersionOf(PlayableDirector director)
        {
            long version = EditorUtility.GetDirtyCount(director) + EditorUtility.GetDirtyCount(TlProjectSettings.instance);
            var also = director.GetComponent<TlAlsoPlays>();
            if (also != null)
                version += EditorUtility.GetDirtyCount(also);
            foreach (var timeline in TlInspectorModel.Plays(director, also))
            {
                version = version * 31 + EditorUtility.GetDirtyCount(timeline) + timeline.GetHashCode();
                var settings = TlDirectorTimelines.Settings(timeline);
                if (settings != null)
                    version = version * 31 + EditorUtility.GetDirtyCount(settings);
                foreach (var track in timeline.GetOutputTracks())
                {
                    if (!(track is TlTrack))
                        continue;
                    version = version * 31 + EditorUtility.GetDirtyCount(track) + (track.mutedInHierarchy ? 1 : 0);
                    foreach (var clip in track.GetClips())
                        version = version * 31 + EditorUtility.GetDirtyCount(clip.asset) + Mathf.RoundToInt((float)(clip.start * 1000.0)) * 7 + Mathf.RoundToInt((float)(clip.duration * 1000.0));
                }
            }
            return version;
        }

        static void StartFromRest(EntityManager entities, Entity entity, Session session)
        {
            var rest = session.Scale;
            var uniform = rest.x == rest.y && rest.y == rest.z;
            var hasStretch = entities.HasComponent<PostTransformMatrix>(entity);
            entities.SetComponentData(entity, LocalTransform.FromPositionRotationScale(session.Position, session.Rotation, uniform || !hasStretch ? rest.x : 1f));
            if (hasStretch)
                entities.SetComponentData(entity, new PostTransformMatrix { Value = uniform ? float4x4.identity : float4x4.Scale(rest.x, rest.y, rest.z) });
        }

        static float3 LocalScaleOf(EntityManager entities, Entity entity)
        {
            var uniform = entities.GetComponentData<LocalTransform>(entity).Scale;
            if (!entities.HasComponent<PostTransformMatrix>(entity))
                return new float3(uniform);
            var stretch = entities.GetComponentData<PostTransformMatrix>(entity).Value;
            return uniform * new float3(stretch.c0.x, stretch.c1.y, stretch.c2.z);
        }

        static Result Simulate(Session session, uint tick, PlayableDirector director, bool showOnObject)
        {
            using var world = new World("Tl Preview", WorldFlags.Editor);
            DefaultWorldInitialization.AddSystemsToRootLevelSystemGroups(world, Systems());
            var source = session.Baked.EntityManager;
            using (var all = source.UniversalQuery.ToEntityArray(Allocator.Temp))
                TimelineTicks.CopyEntitiesFrom(world.EntityManager, source, all);
            var entities = world.EntityManager;
            using var query = entities.CreateEntityQuery(ComponentType.ReadOnly<TlTimelineSet>(), ComponentType.ReadWrite<LocalTransform>(), ComponentType.ReadOnly<Playback>());
            if (query.IsEmpty)
                return default;
            var entity = query.GetSingletonEntity();
            StartFromRest(entities, entity, session);
            var init = world.GetExistingSystemManaged<InitializationSystemGroup>();
            var group = world.GetExistingSystemManaged<TlSimulationGroup>();
            var delta = 1f / TlProjectSettings.instance.TicksPerSecond;
            var result = new Result { Ran = true };
            var started = false;
            ushort playable = 0;
            var handedOver = false;
            var held = entities.GetComponentData<LocalTransform>(entity);
            var heldScale = LocalScaleOf(entities, entity);
            var limit = (int)tick + 64;
            using var preview = new PreviewScope();
            for (var step = 0; step < limit; step++)
            {
                world.SetTime(new TimeData(step * (double)delta, delta));
                init.Update();
                if (step == 0 && PreviewParams != null)
                    preview.Value = PreviewParams(world, entity, director);
                group?.Update();
                entities.CompleteAllTrackedJobs();
                result.Steps = step + 1;
                if (playable == 0)
                {
                    var set = entities.GetBuffer<TlTimelineSet>(entity, true);
                    playable = set.Length > 0 ? set[0].Id : (ushort)0;
                }
                var playbacks = entities.GetBuffer<Playback>(entity);
                var followed = -1;
                for (var i = 0; i < playbacks.Length && playable != 0; i++)
                    if (playbacks[i].Timeline == playable)
                    {
                        followed = i;
                        break;
                    }
                if (followed < 0)
                {
                    if (!started)
                        continue;
                    handedOver = session.PlayableHandsOver;
                    break;
                }
                started = true;
                var playback = playbacks[followed];
                if ((playback.Flags & global::Tl.PlaybackFlags.StartPending) != 0)
                    continue;
                result.Tick = playback.Tick;
                held = entities.GetComponentData<LocalTransform>(entity);
                heldScale = LocalScaleOf(entities, entity);
                if (playback.Tick >= tick)
                    break;
            }
            var transform = handedOver ? held : entities.GetComponentData<LocalTransform>(entity);
            result.Position = transform.Position;
            result.Rotation = transform.Rotation;
            result.Scale = transform.Scale;
            result.LocalScale = handedOver ? heldScale : LocalScaleOf(entities, entity);
            if (showOnObject)
                Previewed?.Invoke(entities, entity, director);
            return result;
        }

        public static void Write(Transform target, Result result)
        {
            Set(target, "m_LocalPosition.x", result.Position.x);
            Set(target, "m_LocalPosition.y", result.Position.y);
            Set(target, "m_LocalPosition.z", result.Position.z);
            Set(target, "m_LocalRotation.x", result.Rotation.value.x);
            Set(target, "m_LocalRotation.y", result.Rotation.value.y);
            Set(target, "m_LocalRotation.z", result.Rotation.value.z);
            Set(target, "m_LocalRotation.w", result.Rotation.value.w);
            Set(target, "m_LocalScale.x", result.LocalScale.x);
            Set(target, "m_LocalScale.y", result.LocalScale.y);
            Set(target, "m_LocalScale.z", result.LocalScale.z);
            target.localPosition = result.Position;
            target.localRotation = result.Rotation;
            target.localScale = result.LocalScale;
        }

        static void Set(Transform target, string property, float value)
        {
            var binding = EditorCurveBinding.FloatCurve("", typeof(Transform), property);
            if (AnimationMode.IsPropertyAnimated(target, property))
                return;
            var serialized = new SerializedObject(target).FindProperty(property);
            var modification = new PropertyModification { target = target, propertyPath = property, value = serialized == null ? value.ToString(CultureInfo.InvariantCulture) : serialized.floatValue.ToString("R", CultureInfo.InvariantCulture) };
            AnimationMode.AddPropertyModification(binding, modification, true);
        }

        static List<Type> Systems()
        {
            if (s_Systems != null)
                return s_Systems;
            var always = new HashSet<Type> { typeof(TlLibrarySystem), typeof(TlTimelineRegisterSystem), typeof(TlPlayOnAwakeSystem), typeof(TlSimulationGroup), typeof(FixedStepSimulationSystemGroup), typeof(SimulationSystemGroup), typeof(InitializationSystemGroup) };
            var result = new List<Type>();
            var indices = DefaultWorldInitialization.GetAllSystemTypeIndices(WorldSystemFilterFlags.Default);
            for (var i = 0; i < indices.Length; i++)
            {
                var type = TypeManager.GetSystemType(indices[i]);
                if (type != null && (always.Contains(type) || UnderTl(type)))
                    result.Add(type);
            }
            foreach (var type in always)
                if (!result.Contains(type))
                    result.Add(type);
            s_Systems = result;
            return result;
        }

        static bool UnderTl(Type type)
        {
            for (var depth = 0; depth < 16 && type != null; depth++)
            {
                var groups = type.GetCustomAttributes(typeof(UpdateInGroupAttribute), true);
                if (groups.Length == 0)
                    return false;
                type = ((UpdateInGroupAttribute)groups[0]).GroupType;
                if (type == typeof(TlSimulationGroup))
                    return true;
            }
            return false;
        }

        public static void InstallSystems(World world, params Type[] additional)
        {
            var systems = new List<Type>(Systems());
            foreach (var type in additional)
                if (!systems.Contains(type))
                    systems.Add(type);
            DefaultWorldInitialization.AddSystemsToRootLevelSystemGroups(world, systems);
        }

        public static void Bake(World world, GameObject root, BlobAssetStore blobs, bool includeEntityGuids = false)
        {
            var hybrid = typeof(Baker<>).Assembly;
            var utility = hybrid.GetType("Unity.Entities.BakingUtility", true);
            var flags = Enum.Parse(utility.GetNestedType("BakingFlags", BindingFlags.Public | BindingFlags.NonPublic),
                includeEntityGuids ? "AssignName, AddEntityGUID" : "AssignName");
            var settings = Activator.CreateInstance(hybrid.GetType("Unity.Entities.BakingSettings", true), flags, blobs);
            utility.GetMethod("BakeGameObjects", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, new object[] { world, new[] { root }, settings });
        }
    }
}
