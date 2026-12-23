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
adb shell monkey -p tl.kernelparity 1
adb logcat -s Unity | grep --line-buffered KERNEL
```

The last line must read `KERNEL RESULT PASS burst=True il2cpp=True`. A kernel that differs prints `DIFFERS from` and the expected hash. The numbers were made at tl `b7ac21c6`.

`BuildKernelParity.Linux` and `.Windows` build IL2CPP players for a PC, `.WindowsCoreClr` a CoreCLR player. The reference hashes come from:

```bash
dotnet run -c Release --project eng/kernel-parity/Net -p:Tl=$(realpath ../tl) > eng/kernel-parity/expected.txt
```

.NET gives the same hashes with AVX-512, AVX2, SSE and without vector instructions (`DOTNET_EnableAVX512=0`, `DOTNET_EnableAVX2=0`, `DOTNET_EnableHWIntrinsic=0`).
