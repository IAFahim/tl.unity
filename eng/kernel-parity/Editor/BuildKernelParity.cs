using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class BuildKernelParity
{
    public static void Android()
    {
        PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;
        PlayerSettings.SetApplicationIdentifier(NamedBuildTarget.Android, "tl.kernelparity");
        Build(BuildTarget.Android, NamedBuildTarget.Android, "Builds/KernelParity.apk");
    }

    public static void Windows() => Build(BuildTarget.StandaloneWindows64, NamedBuildTarget.Standalone, "Builds/Windows/KernelParity.exe");

    public static void Linux() => Build(BuildTarget.StandaloneLinux64, NamedBuildTarget.Standalone, "Builds/Linux/KernelParity.x86_64");

    public static void WindowsCoreClr()
    {
        foreach (ScriptingImplementation backend in Enum.GetValues(typeof(ScriptingImplementation)))
            if (backend.ToString().IndexOf("CoreCLR", StringComparison.OrdinalIgnoreCase) >= 0)
                Build(BuildTarget.StandaloneWindows64, NamedBuildTarget.Standalone, "Builds/WindowsCoreClr/KernelParity.exe", backend);
    }

    static void Build(BuildTarget target, NamedBuildTarget named, string output, ScriptingImplementation backend = ScriptingImplementation.IL2CPP)
    {
        const string scene = "Assets/KernelParity.unity";
        var made = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        new GameObject("KernelParity").AddComponent<Tl.KernelParity>();
        EditorSceneManager.SaveScene(made, scene);
        PlayerSettings.SetScriptingBackend(named, backend);
        Directory.CreateDirectory(Path.GetDirectoryName(output));
        var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions { scenes = new[] { scene }, locationPathName = output, target = target });
        Debug.Log("KERNEL BUILD " + report.summary.result + " " + output);
        if (report.summary.result != UnityEditor.Build.Reporting.BuildResult.Succeeded) EditorApplication.Exit(1);
    }
}
