using System;
using System.IO;
using System.Linq;
using Tl.Generated;
using Tl.Unity;
using Tl.Unity.Editor;
using Unity.Scenes;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using UnityEngine.Timeline;

public static class HelloTlBuilder
{
    const string TimelineFile = "Teleport.playable";
    const string MaterialFile = "Player.mat";
    const string ObjectsFile = "Hello Objects.unity";
    const string SceneFile = "Hello.unity";

    [MenuItem("Tl Hello/Build Scene")]
    public static void BuildAndOpen()
    {
        if (SceneManager.GetActiveScene().path == Folder() + "/" + SceneFile)
            return;
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
            return;
        var scene = Build();
        if (SceneManager.GetActiveScene().path != scene)
            EditorSceneManager.OpenScene(scene);
    }

    [MenuItem("Tl Hello/Rebuild Scene…")]
    static void RebuildScene(MenuCommand command)
    {
        var folder = Folder();
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
            return;
        var scenes = new[] { ObjectsFile, SceneFile }.Select(file => folder + "/" + file).Where(File.Exists).ToArray();
        if (scenes.Length != 0 && !EditorUtility.DisplayDialog("Rebuild Hello Tl Scene", "Replace these saved scenes?\n\n" + string.Join("\n", scenes), "Rebuild", "Cancel"))
            return;
        BuildScenes(folder, rebuild: true);
    }

    [MenuItem("Tl Hello/Reset Hello Tl Assets…")]
    static void ResetAssets(MenuCommand command)
    {
        var folder = Folder();
        var timeline = AssetDatabase.LoadAssetAtPath<TimelineAsset>(folder + "/" + TimelineFile);
        var material = AssetDatabase.LoadAssetAtPath<Material>(folder + "/" + MaterialFile);
        if (timeline == null || material == null)
        {
            EditorUtility.DisplayDialog("Reset Hello Tl Assets", "Run Tl Hello > Build Scene first.", "OK");
            return;
        }
        if (!EditorUtility.DisplayDialog("Reset Hello Tl Assets", "Replace the saved contents of " + folder + "/" + TimelineFile + " and " + folder + "/" + MaterialFile + " with the Hello Tl defaults?", "Reset", "Cancel"))
            return;
        var source = GraphicsSettings.currentRenderPipeline?.defaultMaterial ?? AssetDatabase.GetBuiltinExtraResource<Material>("Default-Material.mat");
        var defaults = DefaultMaterial(source);
        Undo.IncrementCurrentGroup();
        var group = Undo.GetCurrentGroup();
        const string undo = "Reset Hello Tl Assets";
        try
        {
            Undo.RegisterCompleteObjectUndo(timeline, undo);
            if (timeline.markerTrack != null)
                foreach (var marker in timeline.markerTrack.GetMarkers().ToArray())
                    timeline.markerTrack.DeleteMarker(marker);
            foreach (var track in timeline.GetRootTracks().ToArray())
                if (track != timeline.markerTrack)
                    timeline.DeleteTrack(track);
            SetTimelineDefaults(timeline);
            Undo.RegisterCompleteObjectUndo(material, undo);
            EditorUtility.CopySerialized(defaults, material);
            EditorUtility.SetDirty(material);
            Undo.SetCurrentGroupName(undo);
            Undo.CollapseUndoOperations(group);
        }
        catch
        {
            Undo.RevertAllDownToGroup(group);
            throw;
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(defaults);
        }
    }

    [MenuItem("Tl Hello/Export Library (HelloTl.tlib)")]
    public static void ExportLibrary()
    {
        var timeline = AssetDatabase.LoadAssetAtPath<TimelineAsset>(Folder() + "/" + TimelineFile);
        if (timeline == null)
            throw new InvalidOperationException("Run Tl Hello > Build Scene first.");
        var path = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "HelloTl.tlib"));
        if (File.Exists(path) && !EditorUtility.DisplayDialog("Export Hello Tl Library", "Replace " + path + "?", "Replace", "Cancel"))
            return;
        TlExport.Export(new[] { timeline }, path);
        Debug.Log("Hello Tl: exported the library to " + path + ". Copy it next to the .NET program as HelloTl.tlib.");
    }

    public static string Build()
    {
        var folder = Folder();
        var scene = folder + "/" + SceneFile;
        return File.Exists(scene) ? scene : BuildScenes(folder, rebuild: false);
    }

    static void BuildObjects(string folder, string path)
    {
        var timeline = LoadOrCreateTimeline(folder + "/" + TimelineFile);
        var objects = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        var player = GameObject.CreatePrimitive(PrimitiveType.Cube);
        player.name = "Player";
        UnityEngine.Object.DestroyImmediate(player.GetComponent<Collider>());
        player.transform.position = new Vector3(0f, 0.5f, 0f);
        var renderer = player.GetComponent<MeshRenderer>();
        var materialPath = folder + "/" + MaterialFile;
        var material = AssetDatabase.LoadAssetAtPath<Material>(materialPath);
        if (material == null)
        {
            CheckAvailable(materialPath);
            material = DefaultMaterial(renderer.sharedMaterial);
            AssetDatabase.CreateAsset(material, materialPath);
        }
        renderer.sharedMaterial = material;
        var director = player.AddComponent<PlayableDirector>();
        director.playableAsset = timeline;
        director.playOnAwake = true;
        if (!EditorSceneManager.SaveScene(objects, path))
            throw new InvalidOperationException("Could not save " + path + ".");
    }

    static string BuildScenes(string folder, bool rebuild)
    {
        var objects = folder + "/" + ObjectsFile;
        if (rebuild || !File.Exists(objects))
            BuildObjects(folder, objects);
        var main = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);
        var camera = Camera.main;
        camera.transform.position = new Vector3(6.5f, 6f, -13f);
        camera.transform.LookAt(new Vector3(6.5f, 0.5f, 0f));
        var ground = GameObject.CreatePrimitive(PrimitiveType.Plane);
        ground.name = "Ground";
        ground.transform.position = new Vector3(6.5f, 0f, 0f);
        ground.transform.localScale = new Vector3(2f, 1f, 0.6f);
        new GameObject("Readout").AddComponent<PlayerReadout>();
        var host = new GameObject("Hello Objects");
        var subScene = host.AddComponent<SubScene>();
        subScene.SceneAsset = AssetDatabase.LoadAssetAtPath<SceneAsset>(objects);
        subScene.AutoLoadScene = true;
        var scene = folder + "/" + SceneFile;
        if (!EditorSceneManager.SaveScene(main, scene))
            throw new InvalidOperationException("Could not save " + scene + ".");
        if (GraphicsSettings.currentRenderPipeline == null)
            Debug.LogWarning("This project uses the Built-in render pipeline, so the SubScene cube stays invisible. Create the project from the Universal 3D template.");
        return scene;
    }

    static Material DefaultMaterial(Material source) => new Material(source) { name = "Player", color = new Color(0.2f, 0.45f, 0.9f) };

    static void CheckAvailable(string path)
    {
        if (File.Exists(path) || Directory.Exists(path))
            throw new InvalidOperationException("Cannot create the Hello Tl asset because " + path + " already exists.");
    }

    static TimelineAsset LoadOrCreateTimeline(string path)
    {
        var timeline = AssetDatabase.LoadAssetAtPath<TimelineAsset>(path);
        if (timeline != null)
            return timeline;
        CheckAvailable(path);
        timeline = TlTimelines.CreateAsset();
        AssetDatabase.CreateAsset(timeline, path);
        SetTimelineDefaults(timeline);
        AssetDatabase.SaveAssetIfDirty(timeline);
        return timeline;
    }

    static void SetTimelineDefaults(TimelineAsset timeline)
    {
        timeline.editorSettings.frameRate = TlProjectSettings.instance.TicksPerSecond;
        timeline.durationMode = TimelineAsset.DurationMode.FixedLength;
        timeline.fixedDuration = 2.5;
        var track = timeline.CreateTrack<TlTrack>(null, "Teleport");
        track.Template = new HelloTl_TeleportClip_TlData();
        Add(track, "Jump and stay", 0.5, 5f, false);
        Add(track, "Jump and come back", 1.5, 8f, true);
        EditorUtility.SetDirty(track);
        EditorUtility.SetDirty(timeline);
    }

    static void Add(TlTrack track, string name, double start, float distance, bool comeBack)
    {
        var clip = track.CreateClip<TlClip>();
        clip.displayName = name;
        clip.start = start;
        clip.duration = 0.5;
        var data = (HelloTl_TeleportClip_TlData)((TlClip)clip.asset).Data;
        data.Distance = distance;
        data.ComeBack = comeBack;
        EditorUtility.SetDirty(clip.asset);
    }

    static string Folder()
    {
        foreach (var guid in AssetDatabase.FindAssets("HelloTlBuilder t:MonoScript"))
        {
            var path = AssetDatabase.GUIDToAssetPath(guid);
            if (Path.GetFileNameWithoutExtension(path) == nameof(HelloTlBuilder))
                return Path.GetDirectoryName(Path.GetDirectoryName(path)).Replace(Path.DirectorySeparatorChar, '/');
        }
        throw new InvalidOperationException("HelloTlBuilder.cs was not found under Assets.");
    }
}
