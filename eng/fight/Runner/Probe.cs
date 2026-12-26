using System;
using System.Globalization;
using System.IO;
using Unity.Burst;
#if UNITY_ANDROID && !UNITY_EDITOR
using UnityEngine;
#endif

namespace FightHost
{
    [BurstCompile]
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup]
    public static class Probe
    {
        static byte[] _kept;
        static bool _counts;

        [BurstCompile]
        public static int Compiled()
        {
            var burst = 1;
            Managed(ref burst);
            return burst;
        }

        [BurstDiscard]
        static void Managed(ref int burst) => burst = 0;

        public static void TryAllocationCounter()
        {
            try
            {
                var before = GC.GetAllocatedBytesForCurrentThread();
                _kept = new byte[1 << 20];
                _counts = GC.GetAllocatedBytesForCurrentThread() - before >= _kept.Length;
            }
            catch (Exception)
            {
                _counts = false;
            }
        }

        public static bool CountsAllocations => _counts;

        public static long Allocated() => _counts ? GC.GetAllocatedBytesForCurrentThread() : 0;

        public static long ProcessBytes()
        {
            const string status = "/proc/self/status", field = "VmRSS:";
            if (!File.Exists(status)) return -1;
            foreach (var line in File.ReadAllLines(status))
                if (line.StartsWith(field, StringComparison.Ordinal)) return long.Parse(line.Substring(field.Length).Replace("kB", "").Trim(), CultureInfo.InvariantCulture) * 1024;
            return -1;
        }

        public static int ThermalStatus()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
                using var activity = player.GetStatic<AndroidJavaObject>("currentActivity");
                using var power = activity.Call<AndroidJavaObject>("getSystemService", "power");
                return power.Call<int>("getCurrentThermalStatus");
            }
            catch (AndroidJavaException)
            {
                return -1;
            }
#else
            return -1;
#endif
        }
    }
}
