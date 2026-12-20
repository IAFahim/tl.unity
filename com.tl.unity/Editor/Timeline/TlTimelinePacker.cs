using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Tl.Gen.Tlb;
using Unity.Entities;
using UnityEditor;
using UnityEngine;
using UnityEngine.Timeline;
using EntitiesHash = Unity.Entities.Hash128;

namespace Tl.Unity.Editor
{
#if UNITY_7000_0_OR_NEWER
    [global::Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup]
#endif
    public static class TlTimelinePacker
    {
        static BakeKinds s_Catalog;
        static Type[] s_PlayerEventBuffers;

        internal static IReadOnlyList<Type> PlayerEventBuffers => s_PlayerEventBuffers ??= CollectPlayerEventBuffers();

        static Type[] CollectPlayerEventBuffers()
        {
            var buffers = TimelineKindSets.Registry.EventBuffers;
            if (buffers.Count == 0)
                return Array.Empty<Type>();

            static string PayloadAssembly(Type buffer) =>
                (buffer.IsGenericType ? buffer.GetGenericArguments()[0] : buffer).Assembly.GetName().Name;

            var tests = TestAssemblyPaths(new HashSet<string>(buffers.Select(PayloadAssembly), StringComparer.Ordinal));
            return buffers.Where(buffer => !tests.ContainsKey(PayloadAssembly(buffer))).ToArray();
        }

        public static BakeKinds Catalog => s_Catalog ??= LibraryBake.Kinds(KindAssemblies());

        [InitializeOnLoadMethod]
        static void InstallResolvers()
        {
            TlClipData.AssetResolver = AssetResolver;
            TlBaking.TickRateResolver = () => TlProjectSettings.instance.TicksPerSecond;
            TlBaking.AddToLibrary = AddToLibrary;
        }

        static void AddToLibrary(IBaker baker, UnityEngine.Object asset)
        {
            if (!(asset is TimelineAsset started))
                return;
            var director = baker.GetComponent<UnityEngine.Playables.PlayableDirector>();
            if (director != null && TlDirectorTimelines.Closure(TlDirectorTimelines.Roots(director, baker.GetComponent<TlAlsoPlays>())).Contains(started))
                return;
            var timelines = TlDirectorTimelines.Closure(new[] { started }, baker).Where(TlDirectorTimelines.HasTl).ToList();
            if (timelines.Count == 0)
                return;
            BakeKinds catalog;
            try
            {
                catalog = Catalog;
            }
            catch (Exception error)
            {
                Debug.LogError("Tl could not prepare " + started.name + " for code to start: " + error.Message, started);
                return;
            }
            var rate = TlProjectSettings.instance.TicksPerSecond;
            var noClipBakers = default(TlBaker);
            var blobs = new List<BlobAssetReference<TlTimelineBlob>>();
            foreach (var timeline in timelines)
            {
                try
                {
                    var blob = Pack(timeline, rate, catalog, ref noClipBakers, timeline, out _);
                    baker.AddBlobAsset(ref blob, out _);
                    blobs.Add(blob);
                }
                catch (Exception error)
                {
                    Debug.LogError("Tl could not prepare " + timeline.name + " for code to start: " + error.Message, timeline);
                }
            }
            if (blobs.Count == 0)
                return;
            var holder = baker.CreateAdditionalEntity(TransformUsageFlags.None, false, started.name + " (Tl library)");
            var set = baker.AddBuffer<TlTimelineSet>(holder);
            foreach (var blob in blobs)
                set.Add(new TlTimelineSet { Blob = blob });
            baker.AddComponent<TlUnregistered>(holder);
        }

        public static BlobAssetReference<TlTimelineBlob> Pack(TimelineAsset timeline, uint tickRate, BakeKinds catalog, ref TlBaker baker, UnityEngine.Object context, out ulong kindMask)
        {
            var name = timeline.name;
            var typed = Typed(timeline, tickRate, ref baker, context, out var refs, out var channels, out var written);
            var names = new string[refs.Count];
            for (var i = 0; i < names.Length; i++)
                names[i] = i == 0 && typed.Next != null ? typed.Next : "~" + i;
            var manifest = LibraryBake.Manifest(names, channels, tickRate);
            var timelineBytes = Bake(typed, manifest, written, refs, 0);
            uint[] sites = null;
            if (written.Any(w => TlDirectorTimelines.IdFields(w.data).Any()))
                sites = Sites(timelineBytes, Bake(typed, manifest, written, refs, Marker), refs.Count);
            kindMask = LibraryBake.KindMask(name, timelineBytes, catalog);
            return TlTimelineBlobs.Create(AssetOf(timeline), tickRate, name, timelineBytes, LibraryBake.KindPayload(name, timelineBytes, catalog), refs.Select(AssetOf).ToArray(), sites, Params(typed, written, context));
        }

        public static TlTimelineParam[] Params(TypedTimeline typed, List<(object item, TlClipData data)> written, UnityEngine.Object context)
        {
            var result = new List<TlTimelineParam>();
            var chains = new List<TlClipChain>();
            for (var track = 0; track < typed.Tracks.Count; track++)
                foreach (var clip in typed.Tracks[track].Clips)
                {
                    var data = written.FirstOrDefault(w => ReferenceEquals(w.item, clip)).data;
                    if (data == null)
                        continue;
                    chains.Clear();
                    data.Chains(chains);
                    foreach (var chain in chains)
                    {
                        var where = TlMenu.ShortName(data.MenuName) + "." + chain.Field + " on the clip at tick " + clip.Start + " in " + typed.Name + " (" + NameOf(context) + ")";
                        var problem = ChainProblem(data.ClipType, chain, track, out var param);
                        if (problem != null)
                        {
                            Debug.LogWarning(where + " " + problem + " It plays its baked value.", context);
                            continue;
                        }
                        param.ClipStart = clip.Start;
                        result.Add(param);
                    }
                }
            return result.ToArray();
        }

        public static string ChainProblem(Type clipType, TlClipChain chain, int track, out TlTimelineParam param)
        {
            param = default;
            if (!TlProjectSettings.instance.TryParamType(chain.Param, out var type))
                return "is chained to '" + chain.Param + "', which is not a param in Project Settings > Tl.";
            var field = clipType.GetField(chain.Field);
            if (field == null)
                return "is chained to '" + chain.Param + "' but the field is gone.";
            var fieldType = field.FieldType.IsEnum ? Enum.GetUnderlyingType(field.FieldType) : field.FieldType;
            var fits = type == global::Tl.ParamType.Float ? fieldType == typeof(float)
                : type == global::Tl.ParamType.Bool ? fieldType == typeof(bool)
                : fieldType == typeof(int) || fieldType == typeof(uint) || fieldType == typeof(short) || fieldType == typeof(ushort) || fieldType == typeof(sbyte) || fieldType == typeof(byte);
            if (!fits)
                return "is a " + field.FieldType.Name + " but '" + chain.Param + "' is a " + type + " param.";
            var offset = global::Unity.Collections.LowLevel.Unsafe.UnsafeUtility.GetFieldOffset(field);
            if (track > byte.MaxValue || offset > ushort.MaxValue)
                return "is too far into the timeline or the clip to chain.";
            param = new TlTimelineParam
            {
                Name = new global::Unity.Collections.FixedString64Bytes(chain.Param),
                Type = type,
                Track = (byte)track,
                Width = (byte)global::Unity.Collections.LowLevel.Unsafe.UnsafeUtility.SizeOf(fieldType),
                FieldOffset = (ushort)offset,
            };
            return null;
        }

        public static string Json(TimelineAsset timeline, uint tickRate, ref TlBaker baker, out int channelCount)
            => Json(timeline, tickRate, ref baker, out channelCount, null);

        public static string Json(TimelineAsset timeline, uint tickRate, ref TlBaker baker, out int channelCount, ICollection<string> chained)
        {
            var typed = Typed(timeline, tickRate, ref baker, timeline, out var refs, out var channels, out var written);
            channelCount = channels.Length;
            var manifest = LibraryBake.Manifest(refs.Select(r => r.name).ToArray(), channels, tickRate);
            Fill(written, refs, 0, typed.Texts);
            return WithChains(TimelineJson.Export(typed, manifest), typed, written, timeline, chained);
        }

        public static readonly System.Text.Json.JsonSerializerOptions JsonLayout = new System.Text.Json.JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        static string WithChains(string json, TypedTimeline typed, List<(object item, TlClipData data)> written, UnityEngine.Object context, ICollection<string> chained)
        {
            System.Text.Json.Nodes.JsonObject root = null;
            var chains = new List<TlClipChain>();
            for (var track = 0; track < typed.Tracks.Count; track++)
                for (var clip = 0; clip < typed.Tracks[track].Clips.Count; clip++)
                {
                    var item = typed.Tracks[track].Clips[clip];
                    var data = written.FirstOrDefault(w => ReferenceEquals(w.item, item)).data;
                    if (data == null)
                        continue;
                    chains.Clear();
                    data.Chains(chains);
                    foreach (var chain in chains)
                    {
                        var problem = ChainProblem(data.ClipType, chain, track, out _);
                        if (problem != null)
                        {
                            Debug.LogWarning(TlMenu.ShortName(data.MenuName) + "." + chain.Field + " on the clip at tick " + item.Start + " in " + typed.Name + " (" + NameOf(context) + ") " + problem + " It exports its baked value.", context);
                            continue;
                        }
                        root ??= (System.Text.Json.Nodes.JsonObject)System.Text.Json.Nodes.JsonNode.Parse(json);
                        var fields = (System.Text.Json.Nodes.JsonObject)root["tracks"][track]["clips"][clip]["data"];
                        var link = new System.Text.Json.Nodes.JsonObject { ["param"] = chain.Param };
                        if (fields[chain.Field] is System.Text.Json.Nodes.JsonNode value)
                            link["default"] = value.DeepClone();
                        fields[chain.Field] = link;
                        chained?.Add(chain.Param);
                    }
                }
            return root == null ? json : root.ToJsonString(JsonLayout);
        }

        static TypedTimeline Typed(TimelineAsset timeline, uint tickRate, ref TlBaker baker, UnityEngine.Object context, out List<TimelineAsset> refs, out string[] channels, out List<(object item, TlClipData data)> written)
        {
            var name = timeline.name;
            var typed = new TypedTimeline { Name = name, Duration = Ticks(timeline.duration, tickRate) };
            refs = new List<TimelineAsset>();
            channels = Array.Empty<string>();
            var settings = TlDirectorTimelines.Settings(timeline);
            if (settings != null)
            {
                var problem = TlInspectorModel.EndProblem(settings);
                if (problem != null)
                    Debug.LogWarning(name + ": " + problem, timeline);
                typed.Loops = settings.End == TlEnd.Loop;
                typed.Hold = settings.End == TlEnd.Hold;
                if (settings.End == TlEnd.Next && settings.Next != null)
                {
                    typed.Next = settings.Next.name;
                    refs.Add(settings.Next);
                }
                if (settings.Channel > 0)
                {
                    channels = Enumerable.Range(1, settings.Channel).Select(c => TlProjectSettings.instance.ChannelName(c)).ToArray();
                    typed.Channel = channels[channels.Length - 1];
                }
            }
            written = new List<(object item, TlClipData data)>();
            TlClipData.AssetResolver = AssetResolver;
            foreach (var track in timeline.GetOutputTracks())
            {
                if (!(track is TlTrack tl) || tl.mutedInHierarchy || tl.Template == null)
                    continue;
                var clipType = tl.Template.ClipType;
                var typedTrack = new TypedTrack { Name = tl.name, Type = typeof(TlNoSettings<>).MakeGenericType(clipType) };
                foreach (var clip in tl.GetClips().OrderBy(c => c.start))
                {
                    var data = (clip.asset as TlClip)?.Data;
                    if (data == null || data.ClipType != clipType)
                    {
                        Debug.LogWarning("The clip at " + Seconds(clip.start) + " in " + name + " (" + NameOf(context) + ") has no " + TlMenu.ShortName(tl.Template.MenuName) + " values. The clip is skipped.", clip.asset);
                        continue;
                    }
                    var ignored = TlClipTimelineEditor.IgnoredByTl(clip, tickRate);
                    if (ignored != null)
                        Debug.LogWarning("The clip at " + Seconds(clip.start) + " in " + name + " (" + NameOf(context) + "): " + ignored, clip.asset);
                    var start = Ticks(clip.start, tickRate);
                    var end = Math.Max(start + 1, Ticks(clip.end, tickRate));
                    try
                    {
                        if (baker.IsActive)
                            data.Bake(ref baker);
                    }
                    catch (Exception error)
                    {
                        Debug.LogWarning(TlMenu.ShortName(data.MenuName) + " baking failed on the clip at " + Seconds(clip.start) + " in " + name + " (" + NameOf(context) + "): " + error.Message + " The clip is skipped.", clip.asset);
                        continue;
                    }
                    foreach (var target in TlDirectorTimelines.IdFields(data))
                        if (!refs.Contains(target))
                            refs.Add(target);
                    var typedClip = new TypedClip { Name = clip.displayName, Type = clipType, Start = start, End = end };
                    typedTrack.Clips.Add(typedClip);
                    written.Add((typedClip, data));
                    typed.Duration = Math.Max(typed.Duration, end);
                }
                if (typedTrack.Clips.Count > 0)
                    typed.Tracks.Add(typedTrack);
            }
            foreach (var marker in TlDirectorTimelines.AllMarkers(timeline).OrderBy(m => m.time))
            {
                var data = marker.Data;
                if (data == null)
                {
                    Debug.LogWarning("The marker at " + Seconds(marker.time) + " in " + name + " (" + NameOf(context) + ") has no values. The marker is skipped.", marker);
                    continue;
                }
                try
                {
                    if (baker.IsActive)
                        data.Bake(ref baker);
                }
                catch (Exception error)
                {
                    Debug.LogWarning(TlMenu.ShortName(data.MenuName) + " baking failed on the marker at " + Seconds(marker.time) + " in " + name + " (" + NameOf(context) + "): " + error.Message + " The marker is skipped.", marker);
                    continue;
                }
                foreach (var target in TlDirectorTimelines.IdFields(data))
                    if (!refs.Contains(target))
                        refs.Add(target);
                var tick = Ticks(marker.time, tickRate);
                var typedMarker = new TypedMarker { Type = data.ClipType, Tick = tick };
                typed.Markers.Add(typedMarker);
                written.Add((typedMarker, data));
                typed.Duration = Math.Max(typed.Duration, tick + 1);
            }
            return typed;
        }

        const ushort Marker = 0x8000;

        static byte[] Bake(TypedTimeline typed, LibraryManifest manifest, List<(object item, TlClipData data)> written, List<TimelineAsset> refs, ushort marker)
        {
            Fill(written, refs, marker, typed.Texts);
            return LibraryBake.BakeTyped(typed, manifest);
        }

        static void Fill(List<(object item, TlClipData data)> written, List<TimelineAsset> refs, ushort marker, List<string> texts)
        {
            TlClipData.LocalIdResolver = asset => asset is TimelineAsset target && refs.IndexOf(target) is var index && index >= 0 ? (ushort)((index + 1) | marker) : (ushort)0;
            texts.Clear();
            TlClipData.TextCollector = text => { if (!texts.Contains(text)) texts.Add(text); };
            try
            {
                foreach (var (item, data) in written)
                {
                    var bytes = new byte[data.ClipSize];
                    data.WriteClip(bytes, 0);
                    if (item is TypedClip clip)
                        clip.Data = bytes;
                    else
                        ((TypedMarker)item).Data = bytes;
                }
            }
            finally
            {
                TlClipData.LocalIdResolver = null;
                TlClipData.TextCollector = null;
            }
        }

        static uint[] Sites(byte[] plain, byte[] marked, int count)
        {
            var sites = new List<uint>();
            if (plain.Length != marked.Length)
                throw new InvalidOperationException("the timeline references could not be located");
            for (var i = 0; i + 1 < plain.Length; i++)
            {
                var a = plain[i] | (plain[i + 1] << 8);
                var b = marked[i] | (marked[i + 1] << 8);
                if (a == b || a < 1 || a > count || b != (a | Marker))
                    continue;
                sites.Add((uint)i);
                sites.Add((uint)a);
                i++;
            }
            return sites.ToArray();
        }

        static EntitiesHash AssetResolver(UnityEngine.Object asset) => asset is TimelineAsset timeline ? AssetOf(timeline) : default;

        public static uint Ticks(double seconds, uint tickRate)
        {
            return seconds <= 0 ? 0u : (uint)Math.Round(seconds * tickRate);
        }

        public static EntitiesHash AssetOf(TimelineAsset timeline)
        {
            if (AssetDatabase.TryGetGUIDAndLocalFileIdentifier(timeline, out string guid, out long _) && !string.IsNullOrEmpty(guid))
                return new EntitiesHash(guid);
            return new EntitiesHash(UnityEngine.Hash128.Compute(timeline.name).ToString());
        }

        static IEnumerable<Assembly> KindAssemblies()
        {
            var registry = TimelineKindSets.Registry;
            var names = new HashSet<string>(StringComparer.Ordinal);
            for (var k = 0; k < registry.Count; k++)
                names.Add(registry.SourceOf(k));
            for (var f = 0; f < registry.Feeds.Count; f++)
                names.Add(registry.FeedSourceOf(f));
            if (registry.Count > MostKinds)
                names.ExceptWith(TestKindAssembliesThatDoNotFit(registry, names));
            return TlAssemblies.Loaded()
                .Where(a => names.Contains(a.GetName().Name))
                .OrderBy(a => a.GetName().Name, StringComparer.Ordinal)
                .ToList();
        }

        const int MostKinds = 64;

        static HashSet<string> TestKindAssembliesThatDoNotFit(KindRegistry registry, HashSet<string> kindAssemblies)
        {
            var tests = TestAssemblyPaths(kindAssemblies);
            var leftOut = WithWholeFeeds(registry, tests.Where(entry => entry.Value.StartsWith("Packages/com.tl.unity/", StringComparison.Ordinal))
                .Select(entry => entry.Key));
            if (registry.Count - KindsFrom(registry, leftOut) > MostKinds)
                leftOut = WithWholeFeeds(registry, tests.Keys);
            var testKinds = KindsFrom(registry, leftOut);
            if (testKinds > 0)
                Debug.Log("Tl: " + testKinds + " test-only kinds from " + string.Join(", ", leftOut.OrderBy(a => a, StringComparer.Ordinal)) + " are left out of the timeline kinds, because with them this project has " + registry.Count + " kinds and Tl allows " + MostKinds + ". Timelines that use them play without those kinds; tests that need them are skipped.");
            return leftOut;
        }

        static HashSet<string> WithWholeFeeds(KindRegistry registry, IEnumerable<string> candidates)
        {
            var leftOut = new HashSet<string>(candidates, StringComparer.Ordinal);
            var changed = true;
            while (changed)
            {
                changed = false;
                for (var f = 0; f < registry.Feeds.Count; f++)
                {
                    var feeder = registry.FeedSourceOf(f);
                    var kind = registry.IndexOf(registry.Feeds[f].Name);
                    if (kind < 0)
                        continue;
                    var owner = registry.SourceOf(kind);
                    if (leftOut.Contains(feeder) == leftOut.Contains(owner))
                        continue;
                    leftOut.Remove(feeder);
                    leftOut.Remove(owner);
                    changed = true;
                }
            }
            return leftOut;
        }

        static int KindsFrom(KindRegistry registry, HashSet<string> assemblies)
        {
            var count = 0;
            for (var k = 0; k < registry.Count; k++)
                if (assemblies.Contains(registry.SourceOf(k)))
                    count++;
            return count;
        }

        static Dictionary<string, string> TestAssemblyPaths(HashSet<string> assemblyNames)
        {
            var tests = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var asset in AssetDatabase.GetAllAssetPaths())
            {
                if (!asset.EndsWith(".asmdef", StringComparison.Ordinal)) continue;
                var file = FileUtil.GetPhysicalPath(asset);
                if (!System.IO.File.Exists(file)) continue;
                var definition = JsonUtility.FromJson<AsmdefTestMarks>(System.IO.File.ReadAllText(file));
                if (definition == null || !assemblyNames.Contains(definition.name)) continue;
                if (definition.defineConstraints != null && definition.defineConstraints.Contains("UNITY_INCLUDE_TESTS")
                    || definition.optionalUnityReferences != null && definition.optionalUnityReferences.Contains("TestAssemblies"))
                    tests[definition.name] = asset;
            }
            return tests;
        }

        [Serializable]
        sealed class AsmdefTestMarks
        {
            public string name = "";
            public string[] defineConstraints;
            public string[] optionalUnityReferences;
        }

        static string Seconds(double seconds) => seconds.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + " s";

        static string NameOf(UnityEngine.Object context) => context == null ? "no object" : context.name;
    }
}
