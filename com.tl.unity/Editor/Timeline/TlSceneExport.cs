using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Tl.Gen.Tlb;
using Unity.Collections;
using Unity.Entities;
using UnityEditor;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;

namespace Tl.Unity.Editor
{
    public static class TlSceneExport
    {
        public const string SceneFile = "export.scene.json";

        [MenuItem("Tl/Export Scene JSON")]
        static void ExportSelected()
        {
            var objects = Selection.GetFiltered<GameObject>(SelectionMode.Editable | SelectionMode.TopLevel);
            if (objects.Length == 0)
            {
                EditorUtility.DisplayDialog("Export Scene JSON", "Select one or more objects with a Playable Director that plays Tl timelines in the Hierarchy first.", "OK");
                return;
            }
            var directory = EditorUtility.SaveFolderPanel("Export Scene JSON", "", "");
            if (string.IsNullOrEmpty(directory))
                return;
            try
            {
                var path = Export(objects, directory, "Export Scene JSON");
                if (path != null)
                    Debug.Log("Tl exported the timelines, tl.project.json and the scene to " + path);
            }
            catch (Exception error)
            {
                EditorUtility.DisplayDialog("Export Scene JSON", error.Message, "OK");
            }
        }

        public static string Export(IReadOnlyList<GameObject> objects, string directory)
            => Export(objects, directory, null);

        static string Export(IReadOnlyList<GameObject> objects, string directory, string dialogTitle)
        {
            var roots = objects.SelectMany(o => o.GetComponentsInChildren<PlayableDirector>(true))
                .SelectMany(d => TlDirectorTimelines.Roots(d, d.GetComponent<TlAlsoPlays>())).ToList();
            if (roots.Count == 0)
                throw new InvalidOperationException("Tl: none of the objects has a Playable Director with a Timeline.");
            var files = TlExport.PrepareJson(roots, out var names, out var channels, out var rate);
            var sorted = names.OrderBy(n => n, StringComparer.Ordinal).ToList();
            var manifest = LibraryBake.Manifest(sorted, channels, rate);
            var scene = new TlScene { Project = TlExport.ProjectFile };
            var columns = KindColumns();
            var hybrid = typeof(Baker<>).Assembly;
            var utility = hybrid.GetType("Unity.Entities.BakingUtility", true);
            var flags = Enum.Parse(utility.GetNestedType("BakingFlags", BindingFlags.Public | BindingFlags.NonPublic), "AssignName");
            using var world = new World("TlSceneExport");
            using var blobs = new BlobAssetStore(128);
            var settings = Activator.CreateInstance(hybrid.GetType("Unity.Entities.BakingSettings", true), flags, blobs);
            utility.GetMethod("BakeGameObjects", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, new object[] { world, objects.ToArray(), settings });
            var manager = world.EntityManager;
            using var query = manager.CreateEntityQuery(ComponentType.ReadOnly<TlTimelineSet>(), ComponentType.ReadOnly<Playback>());
            using var entities = query.ToEntityArray(Allocator.Temp);
            foreach (var entity in entities)
            {
                var item = new TlScene.Entity { Name = manager.GetName(entity) };
                foreach (var type in columns)
                {
                    var bytes = TlSceneRun.ReadState(manager, entity, type);
                    if (bytes != null)
                        item.States.Add((type, bytes));
                }
                var set = manager.GetBuffer<TlTimelineSet>(entity, true);
                if (manager.HasComponent<TlPlayOnAwake>(entity))
                {
                    var start = manager.GetComponentData<TlPlayOnAwake>(entity);
                    if (start.Slot != -1)
                        item.Play.Add((AwakeId(item.Name, start.Slot, set, sorted), start.At));
                }
                if (manager.HasBuffer<TlAlsoPlayOnAwake>(entity))
                    foreach (var alsoOnAwake in manager.GetBuffer<TlAlsoPlayOnAwake>(entity, true))
                        item.Play.Add((AwakeId(item.Name, alsoOnAwake.Slot, set, sorted), (ushort)0));
                scene.Entities.Add(item);
            }
            files.Add((SceneFile, scene.ToJson(manifest)));
            return TlExport.WriteJson(directory, files, dialogTitle) ? Path.Combine(directory, SceneFile) : null;
        }

        static ushort AwakeId(string entity, int slot, DynamicBuffer<TlTimelineSet> set, List<string> names)
        {
            if (slot < 0 || slot >= set.Length || !set[slot].Blob.IsCreated)
                throw new InvalidOperationException("Tl: " + entity + " has an invalid Play On Awake timeline slot (" + slot + ").");
            var blob = set[slot].Blob;
            var name = TlTimelineBlobs.NameOf(ref blob.Value);
            var index = names.IndexOf(name);
            if (index < 0 || index >= ushort.MaxValue)
                throw new InvalidOperationException("Tl: " + entity + " plays " + name + " on awake, but that Timeline is missing from the export.");
            return (ushort)(index + 1);
        }

        static List<Type> KindColumns()
        {
            var registry = KindRegistry.Discover();
            var found = new Dictionary<string, Type>(StringComparer.Ordinal);
            for (var k = 0; k < registry.Count; k++)
                foreach (var column in registry[k].Columns)
                    found[(column.Namespace == null ? string.Empty : column.Namespace + ".") + column.Name] = column;
            return found.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Value).ToList();
        }
    }
}
