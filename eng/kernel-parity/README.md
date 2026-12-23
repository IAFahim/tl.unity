# Kernel parity

Runs the 13 packed-row kernels of tl's `src/Tl.Core/PackKernels.cs` in a Unity player, 20,000 rounds of random input each, once through Burst and once through the player's own C# compiler. It compares a hash of every output with `expected.txt`, which plain .NET wrote. It belongs to step 1 of IAFahim/tl#759.

Android phone (ARM64, IL2CPP), from a clone of this branch, with a clone of tl next to it:

```bash
unity=<path to the Unity 7 editor binary>
project=$HOME/kernel-parity
"$unity" -batchmode -nographics -quit -createProject "$project"
bash eng/kernel-parity/prepare.sh ../tl "$project"
"$unity" -batchmode -nographics -quit -projectPath "$project" -buildTarget Android -executeMethod BuildKernelParity.Android -logFile build.log
adb install -r "$project/Builds/KernelParity.apk"
adb logcat -c
timeout 60 adb logcat -s Unity > kernels.txt &
adb shell am start -W -n tl.kernelparity/com.unity3d.player.UnityPlayerGameActivity
wait
grep KERNEL kernels.txt
```

Start `adb logcat` before the app: a phone's log buffer can be as small as 64 KiB, and the lines are gone when the app has quit. The app shows over a locked screen, so the phone does not have to be unlocked. Without `com.unity.modules.androidjni` in the manifest the Android player ends with SIGTRAP before its first log line.

Passed on 2026-12-24 with tl `b7ac21c6` on an OPPO A6x (CPH2819, Snapdragon SM6225, Android 17): 13 of 13 through Burst and 13 of 13 through IL2CPP.

The last line must read `KERNEL RESULT PASS burst=True il2cpp=True`. A kernel that differs prints `DIFFERS from` and the expected hash. The numbers were made at tl `b7ac21c6`.

`BuildKernelParity.Linux` and `.Windows` build IL2CPP players for a PC, `.WindowsCoreClr` a CoreCLR player. The reference hashes come from:

```bash
dotnet run -c Release --project eng/kernel-parity/Net -p:Tl=$(realpath ../tl) > eng/kernel-parity/expected.txt
```

.NET gives the same hashes with AVX-512, AVX2, SSE and without vector instructions (`DOTNET_EnableAVX512=0`, `DOTNET_EnableAVX2=0`, `DOTNET_EnableHWIntrinsic=0`).
