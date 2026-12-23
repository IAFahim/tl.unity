using System;
using UnityEngine;

namespace Tl
{
    public sealed class KernelParity : MonoBehaviour
    {
        void Start()
        {
            var failed = 0;
            try
            {
                var expected = Resources.Load<TextAsset>("expected").text.Replace("\r", "").Trim().Split('\n');
                foreach (var burst in new[] { true, false })
                {
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    var hashes = Cases.Run(burst, Cases.Rounds);
                    for (var i = 0; i < hashes.Length; i++)
                    {
                        var line = Cases.Names[i] + " " + hashes[i].ToString("X16");
                        var same = line == expected[i];
                        if (!same) failed++;
                        Debug.Log("KERNEL " + (burst ? "burst " : "managed ") + line + (same ? " same" : " DIFFERS from " + expected[i]));
                    }
                    Debug.Log("KERNEL " + (burst ? "burst " : "managed ") + clock.ElapsedMilliseconds + " ms");
                }
                var compiled = Probe.Compiled();
                if (compiled == 0) failed++;
                Debug.Log("KERNEL RESULT " + (failed == 0 ? "PASS" : "FAIL " + failed) + " burst=" + (compiled != 0) + " il2cpp=" + Il2Cpp + " cpu=" + SystemInfo.processorType + " device=" + SystemInfo.deviceModel);
            }
            catch (Exception exception)
            {
                failed++;
                Debug.Log("KERNEL RESULT FAIL " + exception);
            }
            Application.Quit(failed == 0 ? 0 : 3);
        }

#if ENABLE_IL2CPP
        const bool Il2Cpp = true;
#else
        const bool Il2Cpp = false;
#endif
    }
}
