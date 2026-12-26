# Fight

Plays the fight of tl's [`benchmarks/Fight`](https://github.com/IAFahim/tl/tree/main/benchmarks/Fight) in a Unity player, on a PC or an Android phone. The fighters attack, chain combos, dodge, block, steal life, freeze on a hit, speed up, die and come back. A fighter plays 2 to 13 timelines at once on average, depending on the shape. The rules, the clips and the baked library are the same files as in .NET, so a player first checks its state against the .NET states and only then measures.

`prepare.sh` fills an empty Unity project. It copies the rules from the clone of tl, and it bakes the libraries and the expected states with the engine commit that the chosen `com.tl.unity` was synced from.

## Routes

| Route | What runs | Who uses it |
|---|---|---|
| `automatic` | `TlKindSystem`, the system tl generates for kinds with no system of their own, with packed rows | the default for a library |
| `fused` | `TimelineJobs.Fused` with packed rows, for `[TimelineSystem]` structs | a game that writes its own systems |
| `fused-exact` | the same with `DenseEnabled = false`, so every row takes the exact path | shows what packing gains |

The version of the fight that `fused` plays has the same moves without `Idle`, without a kind that takes both spans and pulses, and without events, because `TimelineJobs.Fused` could not take those three before December 2026.

## PC

From a clone of tl.unity, with a clone of tl next to it. `prepare.sh` needs a .NET 10 SDK.

```bash
unity=<path to the Unity 7 editor binary>
project=$HOME/tl-fight
"$unity" -batchmode -nographics -quit -createProject "$project"
bash eng/fight/prepare.sh ../tl "$project"
"$unity" -batchmode -nographics -quit -projectPath "$project" -buildTarget Win64 -executeMethod BuildFight.Windows -logFile build.log
"$project/Builds/Windows/Fight.exe" -batchmode -nographics -logFile fight-pc.txt
grep FIGHT fight-pc.txt
```

`BuildFight.Windows` needs Unity's IL2CPP Windows module. Without it use `BuildFight.WindowsCoreClr`, which builds `Builds/WindowsCoreClr/Fight.exe`, a CoreCLR player, and `BuildFight.Linux` one for Linux. `prepare.sh ... --lean` gives the kinds of the automatic route an entry buffer of 1 (`KindCapacity`) in place of the generated ones: 10 for `Harm`, none for the others.

## Android phone

```bash
bash eng/fight/prepare.sh ../tl "$project" --package <clone of tl.unity at the commit to measure>
"$unity" -batchmode -nographics -quit -projectPath "$project" -buildTarget Android -executeMethod BuildFight.Android -logFile build.log
adb install -r "$project/Builds/Fight.apk"
adb logcat -c
adb logcat -s Unity > fight-phone.txt &
adb shell am start -W -n tl.fight/com.unity3d.player.UnityPlayerGameActivity
```

The workflow "Android test apps" builds `Fight.apk` on the project's machine, without a phone.

Stop `adb logcat` when the line `FIGHT DONE` is there. The log buffer of a phone can be as small as 64 KiB, so start `adb logcat` before the app. The app also writes every line to `/sdcard/Android/data/tl.fight/files/fight.log`. It shows over a locked screen. The manifest needs `com.unity.modules.androidjni`: without it the player ends with SIGTRAP before its first line.

A phone checks the states, plays 60 steps a second as a game does, times empty jobs, measures, and then steps without a pause so that the heat shows. This takes about 20 minutes.

A short run that only shows that the player is right takes `-fight "modes=check,measure runs=1 steps=300 warm=60"`. Every shape and route must print `same as .NET`, and the last line must be `FIGHT DONE failures=0`.

Memory and going back are measured only when you ask for them:

```bash
adb shell am start -W -n tl.fight/com.unity3d.player.UnityPlayerGameActivity -e fight "'modes=check,memory,rewind shapes=duel,pack,arena,horde,raid,battle'"
```

For 1,000 steps the rewind buffer took 1,117 MB in the `battle` and up to 290 MB in the `raid` on a PC (MB of 1,048,576 bytes, as in tl's docs). A phone with little memory may stop the app there. `kept=200` keeps fewer steps.

## What one track costs

`prepare.sh ... --tracks` also bakes the fight with one kind of track changed: `twice-glow` gives every timeline that has a glow track a second one that changes nothing in the fight, and `without-glow` leaves the glow tracks out. The kinds are those of `tracks` in tl's `benchmarks/Fight`.

```bash
Fight -batchmode -nographics -logFile tracks-1.txt -fight "modes=tracks shapes=arena,horde,battle routes=automatic"
```

It checks every changed fight against .NET, and then plays each of them in turns with the normal one. The change `same` is the normal fight against itself, which shows the noise. Start the player several times: a difference counts when all runs agree on its direction and it is larger than `same` ever got.

## Options

On a PC pass `-fight "name=value name=value"`, on a phone `-e fight "'name=value name=value'"` at the end of `am start`.

| Option | PC | Phone | |
|---|---|---|---|
| `modes` | `check,frames,jobs,measure` | `check,frames,jobs,measure,nonstop` | run in this order. `trace` prints the state hashes of every step of the first shape, in the form of `trace` in .NET. `tracks` is [above](#what-one-track-costs). `memory` and `rewind` run only when named |
| `shapes` | all six | `duel,pack,arena,horde` | 2, 24, 120, 500, 2,000 and 10,000 fighters: `duel`, `pack`, `arena`, `horde`, `raid`, `battle` |
| `sizes` | none | none | fights of your own for `measure`, as `name_fighters_brawl_heroes_heroPassives_foePassives`, such as `sizes=mid_250_25_2_6_0 shapes=mid`. There are no .NET states to `check` them against |
| `routes` | all three | all three | |
| `workers` | `0,all` | `0,all` | job workers beside the main thread |
| `runs`, `steps`, `warm` | 5, 1200, 300 | 3, 1200, 300 | for `measure`, the same steps as in .NET. `tracks` takes 3, 600, 300 |
| `changes` | all | all | for `tracks`, such as `twice-glow,without-cue`. The fused fight has no `footstep` |
| `paced`, `seconds` | `duel,pack,horde,battle`, 30 | `duel,pack,horde`, 30 | for `frames`, which plays each shape, route and worker count this long |
| `hot`, `hotSeconds` | `horde`, 120 | `horde`, 120 | for `nonstop`, with all workers |
| `frames` | 300 | 300 | for `jobs` |
| `kept` | 1000 | 1000 | for `rewind`, the steps that the buffer holds. `memory` counts after `steps`, 300 when not given |

## Output

- `CHECK`: the state of every fighter against .NET after steps 1, 2, 10, 60, 300, 600, 900 and 1,200. The run fails when a column differs, or when tl dropped a request or a pulse.
- `RESULT`: `medianMs`, `p99Ms` and `slowestStepMs` are tl's cost for one step: sending the requests and hits, the tick, and the kind system. Each step's time is its median over the runs, and `slowestSeenMs` is the slowest single time. `gameMs` is the game's own code. `sendMs`, `tickMs` and `systemsMs` come from separate runs that wait for the jobs after each part. `packed` is the share of fighters whose row took the fast path. `managedBytes` is -1 where the player can't count allocations.
- `JOBS`: what a chain of jobs that do nothing costs once per frame, to tell how much of a small fight is the job system. An empty loop is an `IJobParallelFor` with one turn per thread, the way tl hands out hits.
- `TRACK`: `ms` is one step of tl with the change and `msBefore` without it, each the mean of all steps, with every step the median over the runs. `packed` and `libraryBytes` come in the same pairs.
- `MEMORY`: `tlBytesPerFighter` is a fighter's share of its chunk (`inChunk`) and of the buffers that outgrew it (`inBuffers`), without the game's own components. Those are 166 bytes here and 222 in tl's docs, because the game keeps its `Fighter` of 56 bytes outside the entities. Empty places in half-full chunks, Unity's own notes about a chunk, the tables of the library and tl's lists for each thread are not in it. `processBytes` is the memory of the whole app, before and after.
- `REWIND`: `stepMs` is a whole step of the game without a `TlRewind` buffer, `stepKeptMs` one with it, and `recordMs` what the buffer itself takes after each step. `bytes` is the full buffer. `back40Ms`, `return40Ms` and `replay40Ms` go back 40 steps, return, and go back and play them again; 1, 500 and 1,000 steps in the same way. `eachBackMs` is one of 100 steps back in a row. It plays like tl's `benchmarks/Memory -- rollback`, with these differences: `recordMs` includes starting the jobs, which may run on workers, `openedBytes` includes the first record, and playing steps again also copies the game's `Fighter` in and out. Only the route `automatic` has the kinds of the .NET fight. `fused-exact` is not measured. `exact=1` says that the fight ended in the same state as one without a buffer, else the run fails.
- `FRAMES` and `NONSTOP`: one line for every 10 seconds. `tickScheduleMs` is only the time to hand the tick to the job system, and `systemsAndWaitMs` includes the wait for all jobs. Each line ends with Android's thermal status (0 is cool, -1 is unknown).

## The report in tl

tl's `benchmarks/report/player.py` turns a finished log into the receipt behind the tables of tl's performance page. The log must hold `check` and `measure`. It writes `benchmarks/report/results/unity-pc.json` in the clone of tl:

```bash
python3 ../tl/benchmarks/report/player.py pc fight-pc.txt <full tl commit of com.tl.unity> <yyyy-mm-dd>
```

Use `phone` in place of `pc` for a phone log, and `tracks` with all the logs of `modes=tracks` for `unity-tracks.json`. `--net` adds the same fight in .NET on the same machine, from the files that `measure --json` of `benchmarks/Fight` wrote.

## Before and after a change

`arms.sh` measures two commits of `com.tl.unity` and .NET, one after the other on the same machine:

```bash
bash eng/fight/arms.sh prepare artifacts/fight-files <commit to compare with>
bash eng/fight/arms.sh measure artifacts/fight-files <commit to compare with>
```

The oldest commit on `main` that it can compare with is `635e115`: the fight's sources need its engine.

`prepare` needs a .NET 10 SDK, and `measure` needs the newest Unity 7 and builds a Linux player for each commit. The workflow "fight in a built player" does both: `prepare` on GitHub's machine, `measure` on the project's.

## Without Unity

`check.sh` plays the fight in [`eng/standin`](../standin) and compares every state with .NET. It also goes back 1, 40 and 60 steps in the smaller fights, and plays them again. It has no Burst and measures nothing, but it is done in under a minute:

```bash
bash eng/fight/check.sh
```
