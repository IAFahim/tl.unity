using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class BuildFight
{
    public static void Android()
    {
        PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;
        PlayerSettings.SetApplicationIdentifier(NamedBuildTarget.Android, "tl.fight");
        Build(BuildTarget.Android, NamedBuildTarget.Android, "Builds/Fight.apk", ScriptingImplementation.IL2CPP);
    }

    public static void Windows() => Build(BuildTarget.StandaloneWindows64, NamedBuildTarget.Standalone, "Builds/Windows/Fight.exe", ScriptingImplementation.IL2CPP);

    public static void WindowsCoreClr() => Build(BuildTarget.StandaloneWindows64, NamedBuildTarget.Standalone, "Builds/WindowsCoreClr/Fight.exe", CoreClr());

    public static void Linux() => Build(BuildTarget.StandaloneLinux64, NamedBuildTarget.Standalone, "Builds/Linux/Fight.x86_64", ScriptingImplementation.IL2CPP);

    static ScriptingImplementation CoreClr()
        => Enum.GetValues(typeof(ScriptingImplementation)).Cast<ScriptingImplementation>().First(static b => b.ToString().IndexOf("CoreCLR", StringComparison.OrdinalIgnoreCase) >= 0);

    static void Build(BuildTarget target, NamedBuildTarget named, string output, ScriptingImplementation backend)
    {
        const string scene = "Assets/Fight.unity";
        var made = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        new GameObject("Fight").AddComponent<FightHost.FightRunner>();
        new GameObject("Camera").AddComponent<Camera>();
        EditorSceneManager.SaveScene(made, scene);
        PlayerSettings.SetScriptingBackend(named, backend);
        if (backend == ScriptingImplementation.IL2CPP) PlayerSettings.SetIl2CppCompilerConfiguration(named, Il2CppCompilerConfiguration.Release);
        PlayerSettings.fullScreenMode = FullScreenMode.Windowed;
        PlayerSettings.defaultScreenWidth = 640;
        PlayerSettings.defaultScreenHeight = 360;
        Directory.CreateDirectory(Path.GetDirectoryName(output));
        var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions { scenes = new[] { scene }, locationPathName = output, target = target });
        Debug.Log("FIGHT BUILD " + report.summary.result + " " + output);
        if (report.summary.result != UnityEditor.Build.Reporting.BuildResult.Succeeded) EditorApplication.Exit(1);
    }
}
