# On-demand values in a job

Reads the values of tl's [`Tl.OnDemand`](https://github.com/IAFahim/tl/blob/main/docs/on-demand.md) in Burst jobs of a Unity player, and compares every value with plain .NET. It belongs to IAFahim/tl#755.

`prepare.sh` fills an empty Unity project. The rules are the ones of tl's own tests: kinds that replace a value, add to it, do both on one component, depend on each other or write something while nothing plays. .NET bakes four random libraries, plays them with starts, stops, seeks, speeds, turns and rewinds, and writes a hash of all values every 25 steps. The player plays the same games and reads the values with `OnDemandTable.Reader`, first in one Burst job, then in jobs on all workers. After that, C# on the main thread reads them from the table itself. Each time it also reads `Motion` and `Health` alone, for the entities in a mixed order, and compares them with the whole rows.

| Game | What it is for |
|---|---|
| `whole` | whole numbers, 4 timelines for each entity |
| `fractions` | the same with sevenths and ninths |
| `crowd` | 90 timelines for each entity, more than one page of the reader's memory |
| `chains` | 400 timelines that follow each other, and 5,000 steps that nobody reads |

From a clone of tl.unity, with a clone of tl next to it. `prepare.sh` needs a .NET 10 SDK.

```bash
unity=<path to the Unity 7 editor binary>
project=$HOME/tl-ondemand
"$unity" -batchmode -nographics -quit -createProject "$project"
bash eng/ondemand/prepare.sh ../tl "$project"
"$unity" -batchmode -nographics -quit -projectPath "$project" -buildTarget Linux64 -executeMethod BuildOnDemand.Linux -logFile build.log
"$project/Builds/Linux/OnDemand.x86_64" -batchmode -nographics -logFile ondemand.txt
grep ONDEMAND ondemand.txt
```

The build first plays the games in the editor, where Unity checks what a job may hold. `BuildOnDemand.Windows`, `.WindowsCoreClr` and `.Android` build the other players. The last line must be `ONDEMAND RESULT PASS`. The player also fails when Burst did not compile the jobs.

On an Android phone, with `OnDemand.apk` from the workflow "Android test apps" or from `BuildOnDemand.Android`:

```bash
adb install -r OnDemand.apk
adb logcat -c
adb logcat -s Unity > ondemand-phone.txt &
adb shell am start -W -n tl.ondemand/com.unity3d.player.UnityPlayerGameActivity
```

Stop `adb logcat` when the `ONDEMAND RESULT` line is there. A phone measures only the first two sizes below.

After the check it measures how long a tick and a read take, for `10000x40`, `100000x4` and `1000000x2` entities and timelines. `-shapes 10000x40` picks one, and `-shapes ""` only checks. The same measurement in .NET:

```bash
dotnet run -c Release --project eng/ondemand/Net/OnDemand.csproj -p:Tl=$(realpath ../tl) -p:Kinds="$project/Assets/OnDemand/Kinds" -- measure
```

## Results

A tick and then the read, the middle of three or seven samples. What a read costs depends on where the tick stands between two multiples of 64, so every sample is one or more whole blocks of 64 ticks. Ryzen 5 8500G with 6 cores and 12 threads, Unity 7000.0.0a23 IL2CPP with Burst, .NET 10, 26 December 2026. All three hosts pass the check.

| Entities x timelines | Read | .NET, one thread | Unity C#, one thread | Burst, one thread | Burst, 12 threads |
|---|---|---:|---:|---:|---:|
| 10,000 x 40 | `Health` of 1 % | 37.4 µs | 62.8 µs | 27.7 µs | 20.8 µs |
| 10,000 x 40 | `Motion` of 1 % | 91.9 µs | 103 µs | 50.7 µs | 34.3 µs |
| 10,000 x 40 | `Health` of all | 3.70 ms | 6.28 ms | 2.74 ms | 620 µs |
| 10,000 x 40 | `Motion` of all | 9.38 ms | 10.6 ms | 5.25 ms | 1.08 ms |
| 100,000 x 4 | `Health` of 1 % | 53.5 µs | 91.4 µs | 40.8 µs | 19.0 µs |
| 100,000 x 4 | `Motion` of 1 % | 227 µs | 291 µs | 167 µs | 44.9 µs |
| 100,000 x 4 | `Health` of all | 5.59 ms | 9.14 ms | 3.80 ms | 812 µs |
| 100,000 x 4 | `Motion` of all | 23.8 ms | 32.9 ms | 17.7 ms | 2.85 ms |
| 1,000,000 x 2 | `Health` of 1 % | 414 µs | 668 µs | 392 µs | 71.6 µs |
| 1,000,000 x 2 | `Motion` of 1 % | 2.05 ms | 2.68 ms | 1.69 ms | 273 µs |
| 1,000,000 x 2 | `Health` of all | 38.8 ms | 63.6 ms | 24.9 ms | 5.13 ms |
| 1,000,000 x 2 | `Motion` of all | 194 ms | 288 ms | 145 ms | 22.6 ms |

The table takes 588, 102 and 66 bytes for each entity. `Health` is a sum, the cheap case. `Motion` is a speed that the timeline with the highest priority sets, the slowest kind to read.
