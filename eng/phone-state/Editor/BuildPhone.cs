using System;
using System.IO;
using TlPhone;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class BuildPhone
{
    static readonly NamedBuildTarget Target = NamedBuildTarget.Android;

    public static void Configure()
    {
        PlayerSettings.SetScriptingDefineSymbols(Target, "UNITY_DISABLE_AUTOMATIC_SYSTEM_BOOTSTRAP");
        PlayerSettings.SetScriptingBackend(Target, ScriptingImplementation.IL2CPP);
        PlayerSettings.SetManagedStrippingLevel(Target, ManagedStrippingLevel.Minimal);
        PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;
        AssetDatabase.SaveAssets();
    }

    public static void Android()
    {
        var name = Argument("-phoneName");
        PlayerSettings.companyName = "iafahim";
        PlayerSettings.productName = name;
        PlayerSettings.SetApplicationIdentifier(Target, "com.iafahim." + name);
        Bake();
        const string scene = "Assets/Phone.unity";
        var made = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        new GameObject("Phone").AddComponent<PhoneRunner>();
        EditorSceneManager.SaveScene(made, scene);
        Directory.CreateDirectory("Builds");
        var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions { scenes = new[] { scene }, locationPathName = "Builds/" + name + ".apk", target = BuildTarget.Android, options = BuildOptions.IncludeTestAssemblies });
        Debug.Log("TLPHONE BUILD " + report.summary.result + " errors=" + report.summary.totalErrors);
        EditorApplication.Exit(report.summary.result == UnityEditor.Build.Reporting.BuildResult.Succeeded ? 0 : 1);
    }

    static void Bake()
    {
        Write("shape", KindPure.PureShapeBench.Library(KindPure.PureShapeBench.LiveTracks));
        Write("controls-first", KindPure.PureControls.Library(false));
        Write("controls-second", KindPure.PureControls.Library(true));
        Write("looping", KindPure.PureControls.LoopingLibrary());
        Write("promotion", KindPure.PureControls.PromotionLibrary());
        AssetDatabase.Refresh();
    }

    static void Write(string name, byte[] bytes)
    {
        Directory.CreateDirectory("Assets/Resources/Baked");
        File.WriteAllBytes("Assets/Resources/Baked/" + name + ".bytes", bytes);
        using (var sha = System.Security.Cryptography.SHA256.Create())
            Debug.Log("TLPHONE BAKED " + name + " " + bytes.Length + " " + BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").Substring(0, 16));
    }

    static string Argument(string name)
    {
        var args = Environment.GetCommandLineArgs();
        return args[Array.IndexOf(args, name) + 1];
    }
}
