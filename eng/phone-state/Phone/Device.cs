using System;
using System.Reflection;
using Unity.Jobs.LowLevel.Unsafe;
using UnityEngine;

namespace TlPhone
{
    public static class Device
    {
#if ENABLE_IL2CPP
        const bool Il2Cpp = true;
#else
        const bool Il2Cpp = false;
#endif

        public static string Describe() => "burst=" + (BurstWitness.Compiled() != 0) + " il2cpp=" + Il2Cpp + " workers=" + JobsUtility.JobWorkerCount + " cores=" + SystemInfo.processorCount + " cpu=" + SystemInfo.processorType + " memoryMb=" + SystemInfo.systemMemorySize + " device=" + SystemInfo.deviceModel + " engine=" + Application.productName + " unity=" + Application.unityVersion;

        public static bool PackTablesWait(bool wait)
        {
            var hook = typeof(Tl.Unity.TimelineKindTickSystem).Assembly.GetType("Tl.Unity.KindPackHook");
            var field = hook?.GetField("Waits", BindingFlags.Static | BindingFlags.NonPublic);
            if (field == null) return false;
            field.SetValue(null, wait);
            return true;
        }

        public static string Extra(string name, string fallback)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
            using (var activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
            using (var intent = activity.Call<AndroidJavaObject>("getIntent"))
                return intent.Call<string>("getStringExtra", name) ?? fallback;
#else
            var args = Environment.GetCommandLineArgs();
            var at = Array.IndexOf(args, "-" + name);
            return at >= 0 && at + 1 < args.Length ? args[at + 1] : fallback;
#endif
        }
    }
}
