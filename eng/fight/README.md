# Fight

Plays the fight of tl's [`benchmarks/Fight`](https://github.com/IAFahim/tl/tree/main/benchmarks/Fight) in a Unity player, on a PC or an Android phone. The fighters attack, chain combos, dodge, block, steal life, freeze on a hit, speed up, die and come back. A fighter plays 2 to 13 timelines at once on average, depending on the shape. The rules, the clips and the baked library are the same files as in .NET, so a player first checks its state against the .NET states and only then measures.

`prepare.sh` fills an empty Unity project. It copies the rules from the clone of tl, and it bakes the libraries and the expected states with the engine commit that the chosen `com.tl.unity` was synced from.

## Routes

| Route | What runs | Who uses it |
|---|---|---|
| `automatic` | `TlKindSystem`, the system tl generates for kinds with no system of their own | the default for a library |
| `fused` | `TimelineJobs.Fused` with packed rows, for `[TimelineSystem]` structs | a game that writes its own systems |
| `fused-exact` | the same with `DenseEnabled = false`, so every row takes the exact path | shows what packing gains |

`fused` refuses a kind with `Idle`, a kind that takes both spans and pulses, and events. Its version of the fight has the same moves without those three.

## PC

From a clone of this branch, with a clone of tl next to it:

```bash
unity=<path to the Unity 7 editor binary>
project=$HOME/tl-fight
"$unity" -batchmode -nographics -quit -createProject "$project"
bash eng/fight/prepare.sh ../tl "$project"
"$unity" -batchmode -nographics -quit -projectPath "$project" -buildTarget Win64 -executeMethod BuildFight.Windows -logFile build.log
"$project/Builds/Windows/Fight.exe" -batchmode -nographics -logFile fight-pc.txt
grep FIGHT fight-pc.txt
```

`BuildFight.WindowsCoreClr` builds a CoreCLR player and `BuildFight.Linux` one for Linux. `prepare.sh ... --lean` gives the kinds of the automatic route an entry buffer of 1 (`KindCapacity`) in place of the generated 6 to 10, which puts more fighters in a chunk.

## Android phone

```bash
bash eng/fight/prepare.sh ../tl "$project" --package <clone of tl.unity at the commit to measure>
"$unity" -batchmode -nographics -quit -projectPath "$project" -buildTarget Android -executeMethod BuildFight.Android -logFile build.log
adb install -r "$project/Builds/Fight.apk"
adb logcat -c
adb logcat -s Unity > fight-phone.txt &
adb shell am start -W -n tl.fight/com.unity3d.player.UnityPlayerGameActivity
```

Stop `adb logcat` when the line `FIGHT DONE` is there. The log buffer of a phone can be as small as 64 KiB, so start `adb logcat` before the app. The app also writes every line to `/sdcard/Android/data/tl.fight/files/fight.log`. It shows over a locked screen. The manifest needs `com.unity.modules.androidjni`: without it the player ends with SIGTRAP before its first line.

A phone checks the states, plays 60 steps a second as a game does, times empty jobs, measures, and then steps without a pause so that the heat shows. This takes about 20 minutes.

## Options

On a PC pass `-fight "name=value name=value"`, on a phone `-e fight "'name=value name=value'"` at the end of `am start`.

| Option | PC | Phone | |
|---|---|---|---|
| `modes` | `check,frames,jobs,measure` | `check,frames,jobs,measure,nonstop` | run in this order. `trace` prints the state hashes of every step of the first shape, in the form of `trace` in .NET |
| `shapes` | all six | `duel,pack,arena,horde` | 2, 24, 120, 500, 2,000 and 10,000 fighters: `duel`, `pack`, `arena`, `horde`, `raid`, `battle` |
| `routes` | all three | all three | |
| `workers` | `0,all` | `0,all` | job workers beside the main thread |
| `runs`, `steps`, `warm` | 5, 1200, 300 | 3, 1200, 300 | for `measure`, the same steps as in .NET |
| `paced`, `seconds` | `duel,pack,horde,battle`, 30 | `duel,pack,horde`, 30 | for `frames`, which plays each shape, route and worker count this long |
| `hot`, `hotSeconds` | `horde`, 120 | `horde`, 120 | for `nonstop`, with all workers |
| `frames` | 300 | 300 | for `jobs` |

## Output

- `CHECK`: the state of every fighter against .NET after steps 1, 2, 10, 60, 300, 600, 900 and 1,200. The run fails when a column differs, or when tl dropped a request or a pulse.
- `RESULT`: `medianMs`, `p99Ms` and `slowestStepMs` are tl's cost for one step: sending the requests and hits, the tick, and the kind system. Each step's time is its median over the runs, and `slowestSeenMs` is the slowest single time. `gameMs` is the game's own code. `sendMs`, `tickMs` and `systemsMs` come from separate runs that wait for the jobs after each part. `packed` is the share of fighters whose row took the fast path. `managedBytes` is -1 where the player can't count allocations.
- `JOBS`: what a chain of jobs that do nothing costs once per frame, to tell how much of a small fight is the job system. An empty loop is an `IJobParallelFor` with one turn per thread, the way tl hands out hits.
- `FRAMES` and `NONSTOP`: one line for every 10 seconds. `tickScheduleMs` is only the time to hand the tick to the job system, and `systemsAndWaitMs` includes the wait for all jobs. Each line ends with Android's thermal status (0 is cool, -1 is unknown).
