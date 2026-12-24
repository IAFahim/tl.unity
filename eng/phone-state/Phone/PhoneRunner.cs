using System;
using System.Collections;
using System.Globalization;
using UnityEngine;

namespace TlPhone
{
    public sealed class PhoneRunner : MonoBehaviour
    {
        IEnumerator Start()
        {
            Application.runInBackground = true;
            Screen.sleepTimeout = SleepTimeout.NeverSleep;
            Application.targetFrameRate = 60;
            yield return null;
            if (Device.Extra("mode", "hash") == "hash")
            {
                Log.Line("env.txt", "waits=" + Device.PackTablesWait(true));
                HashChecks.Run();
            }
            else
            {
                Device.PackTablesWait(Device.Extra("waits", "0") == "1");
                var run = SpeedRun.Run(Device.Extra("cells", "2000x40"), double.Parse(Device.Extra("seconds", "20"), CultureInfo.InvariantCulture), double.Parse(Device.Extra("hz", "0"), CultureInfo.InvariantCulture));
                while (true)
                {
                    try
                    {
                        if (!run.MoveNext()) break;
                    }
                    catch (Exception exception)
                    {
                        Log.Line("speed.txt", "SPEED RESULT failed " + exception);
                        break;
                    }
                    yield return run.Current;
                }
            }
            Application.Quit(0);
        }
    }
}
