# Tl kinds in Unity (`com.tl.unity`)

How game-defined per-step work runs on the Unity host: the kind model, the step order, sizing, the Kind Report and presentation events.
Authoring (Timeline window, director, clips) is in [USING-ECS.md](USING-ECS.md) and [UNITY-TIMELINE.md](UNITY-TIMELINE.md).

## Kind model

A kind is a value type plus a `Combine` rule (or `Each`) plus an `Apply`
method. A clip feeds a kind through a `[Feeds]` method evaluated every step
while the clip is active; a `[Pulse]` method fires a one-step value at clip
start, clip end, or a marker. Game code sends one-step values through
`<Kind>Kind.Pulses(writer).To(entity, value)`. One step back undoes exactly what the last step played, tick zero included.

The test game (`Tests/Kinds/Game`) defines:

| Kind | Value | Combine | Apply target | Fed / pulsed by |
|---|---|---|---|---|
| Locomotion | `Speed` (`Value`, `Priority`) | highest priority wins | `Motion.X` | `Walk.Evaluate` (reads `WalkStat`, `Target`, `AnchorLookup`) |
| Lift | `float` | sum | `Motion.Y` | `Jump` fold + `Evaluate` (reads `JumpPower`) |
| Damage | `int` | sum | `Health` | `Hit` start pulse; game code via `DamageKind.Pulses(writer).To` |
| StatChange | `int` | each applied once | `Stamina` | `ChangeStat` start pulse, `Steps` marker pulse |

`Locomotion` shows overriding by priority (a faster high-priority entry
shadows the walk until its clip ends). `Lift` shows stacking (jump plus two
potion hops sum into one value per step). `Damage` shows game-code pulses
summed with timeline hit pulses into one `Health` write per step. `StatChange`
shows `Each` mode: every pulse applies exactly once, in a fixed merge order.
`Whistle` raises a `Cue` presentation event (see Presentation events).

A kind is named by its type name (`Damage`). New code writes `[TlKind]`; the test game keeps the older `[TimelineKind]` and
`[TimelineSystem]` spelling, which still works.

Explicit Unity systems can share an ECS component by declaring the same `[TlState]` type in their span columns. Each column's span type defines whether the system reads or writes the component.

## Precombined spans (`Associative = true`)

A kind that declares `Associative = true` on `[TimelineKind]`/`[TlKind]`, or names its rule (`Combine = KindCombine.Sum`, `Max`, `Min`, `Or` or `Pick`), reads one precombined value per playback slot instead of evaluating every live span, when every `[Feeds]` method of the kind in that system takes only the frame and its own fold results and none reads `Synthetic` or `Interrupted` (the same rules as tl, IAFahim/tl#655; `TLGEN115` is an info diagnostic naming why an opted-in kind keeps the per-span walk). Move per-entity inputs into `Apply`.

- The generated `TimelineJobs.<System>.Schedule` builds each precombined table on the main thread the first time it runs after a library is published (`KindIndex.SpanValues`, `UnsafeUtility` memory, so it runs under Burst); `KindIndex.Dispose` frees it with the library. When a system owns multiple consecutive precombined kinds with no `Group`, `Idle`, or context bindings, they fuse into one shared table (`KindValues`) and walk each entity's playbacks once per step with word-level `Active` mask updates (up to 10 kinds per table).
- `PrecombinedPulses` kinds (`Accepts = KindEntries.Pulses` with no `Group` and no `Idle`, fed only by clip start and end pulses that read the frame and folds) also build a precombined pulse table (`KindIndex.PulseValues`) once per library and route unpaused 1x stepping pulses into per-thread hit lanes (`KindPulseLane`). When no structural change occurs (`EntityManager.GetComponentOrderVersion<Playback>()`), `PulseJob` applies them in parallel straight to the chunk and `FinishJob` spills hits for enabled rows with missing columns back to `<Kind>Entry` buffers, allowing chunks with no active rows to skip `<Kind>Entry` buffers. A buffered game pulse stays active while its entity is disabled and is read on its first eligible consumer update. Both `Precombined` and `PrecombinedPulses` kinds default to `[InternalBufferCapacity(0)]` when not pinned by `Inline` in the kind attribute or a `KindCapacity` constant, which fits more entities in a chunk, while `KindIndex.WorkerCache` caches per-thread archetype metadata inside `KindTickJob`.
- `Tests/KindsPure` runs tl's `benchmarks/KindShape` pure domain: `PureHashTests` checks that both opted-in kinds read precombined tables and that the state hash equals the .NET host's for the same library and script. `KindPure.PureShapeBench.RunBatch` (`-pureRows`, `-pureActive`, `-pureRuns`, `-pureLog`) times it; `-define:TL_BASELINE` in a `csc.rsp` next to `Tl.Unity.KindsPure.asmdef` drops the opt-in for the per-span arm.
- On the exact path a kind that accepts only pulses does not walk playback slots. On a packed row it walks them at most on a tick where one of its pulses fires.

## Step order

Each step runs `TimelineKindTickSystem` first, then the kind loops inside each
system (`Movement` runs Locomotion, Lift, StatChange; `Vitals` runs Damage):

1. `Tick`: apply start/stop requests, advance playback ticks, append pulse
   entries (clip start, clip end, marker, synthetic and interrupted pulses),
   merge queued game pulses in a deterministic order, handle
   end/next/hold/finish, write each row's rated copy count
   (`TimelinePlaying.Copies`), maintain the `Active`/`Enabled` row state.
2. Kind loops: one loop per kind per chunk. A row's live spans are not stored
   on the row: the loop walks its playback slots (a rated playback's
   per-crossing copies by substep) and evaluates the spans that
   `KindIndex.Score` lists for each slot's (timeline, tick), then the pulses and
   ready values in that kind's entry buffer. A kind's `Active` bit means "lists
   spans or holds entries"; rows are visited when `Active` or playing and
   `Enabled`. Rows whose kind row is disabled contribute nothing but keep their
   entries.
3. `Apply`: each kind writes its owner's data (`Motion`, `Health`, `Stamina`).

Every Tl system on the step path (`TimelineRequestSystem`,
`TimelineAdvanceSystem`, `TimelineKindTickSystem`, `TimelineEventSystem`) is a
Burst `ISystem`. Everything a step needs is in unmanaged singletons:
`TimelineLibrary` (`View`, the `KindIndex` in `Kinds`, and `Generation`, which
changes on a hot reload) and `TimelineStep` (`Forward`, the step direction;
set it with `SystemAPI.SetSingleton`). Your kind systems run after the Tick,
also as Burst `ISystem`s:

```csharp
[BurstCompile]
[UpdateInGroup(typeof(TimelineSimulationGroup))]
[UpdateAfter(typeof(TimelineKindTickSystem))]
public partial struct VitalsSystem : ISystem
{
    TimelineJobs.Vitals _jobs;

    [BurstCompile]
    public void OnCreate(ref SystemState state)
    {
        state.RequireForUpdate<TimelineLibrary>();
        state.RequireForUpdate<TimelineStep>();
        _jobs = TimelineJobs.Vitals.Create(ref state);
    }

    [BurstCompile]
    public void OnUpdate(ref SystemState state)
    {
        var library = SystemAPI.GetSingleton<TimelineLibrary>();
        var step = SystemAPI.GetSingleton<TimelineStep>();
        state.Dependency = _jobs.Schedule(ref state, library.View, library.Kinds, step.Forward, state.Dependency);
    }
}
```

`Tests/Kinds/Harness/KindWorld.cs` has the full `Movement` and `Vitals` pair.

When the library has kinds, the kind Tick steps every entity that has
`Playback`, `TimelineRequest` and `TimelinePlaying`, and
`TimelineRequestSystem` and `TimelineAdvanceSystem` do nothing. They step a
library without kinds. The director
baker adds `TimelinePlaying` (disabled); the Tick enables it when it applies a
request. With `[TlKind]` you do not write these systems: the generator writes
one Burst `TlKindSystem<...>` per assembly for every kind whose `Apply` writes
your own `IComponentData`.

Send game pulses before the step; they merge during that step's Tick. Take
the `TimelineKindTick` singleton (`SystemAPI.GetSingleton<TimelineKindTick>()`,
it lives on the Tick system's entity), call `BeginPulses(n)`, write with
`DamageKind.Pulses(sender.Writer).To(target, value)` (from Burst code or a
job; pass the job's handle to `AddPulseWriter`). Pulses to an entity without
the kind are counted in `DroppedPulses` and dropped. Starts that can't run are
dropped and counted in `DroppedStarts`: an id the library does not have, a
timeline that feeds a kind no system runs, or an entity that already plays 256
timelines. Both counters are on `TimelineKindTick`; reading either completes
the Tick's last jobs first, so read them on the main thread.
A dropped start changes nothing on the entity: a playback on the same channel
keeps playing. The plain .NET host does the same (`DamageKind.Pulses(kinds)`
is generated there too; `PlaybackTable.DroppedStarts` counts dropped starts).
With the scripting define `TL_CHECKED`, `TlCheckedStartsSystem` throws at the
end of a step that dropped a start (Unity logs the exception), as checked .NET
builds throw. `DroppedPulses` above zero usually means the object has not played
a timeline that feeds the kind: let one of its timelines reach the kind, or add
the kind's entry buffer in an `ITlBaker`.

## Sizing

- Kind sets: the director baker adds a kind's entry buffer (and the components its `Apply` writes) only when a timeline of the object
  reaches it, so objects that play different timelines land in different archetypes with nothing unused. When code starts a timeline
  that needs other kinds, `TlKindReachSystem` adds them to the entity before the tick.
- The default inline capacity divides 128 bytes by the entry size before adding firing coordinates to ungrouped kinds. `[TlKind(Inline = n)]` sets the capacity explicitly. Additional entries move to the heap. The Kind Report shows the inline bytes each entity pays. A smaller inline capacity
  that still holds the usual entry count makes rows smaller and chunks fuller: 4 instead of 10 for a kind with at most 4 entries cut a
  4M-row tick by 14 % and 370 MB (measured at `aeb87e90`, when spans were still entries).
- Game pulses: `[TlKind(GamePulses = n)]` is written into the library and sizes the .NET host's rows. In Unity only `Inline` sizes the
  buffer, and a pulse that does not fit moves the entries to the heap.
- Requests: `TimelineRequest` keeps no inline capacity; a queued request lives on the heap until the tick drains the queue and trims
  it, so a row pays 16 B of chunk instead of 128 B. At 1M rows this took a chunk from 51 to 80 rows and every kind job with it.
- None of this is generated into a file and editing a timeline never recompiles.

## Horizon glide

The kind tick skips per-row rule work between kind edges. Each row keeps one byte, `TimelineHorizon.Steps`: how many coming ticks
are proven ordinary (the tick moves by one, no kind event bit fires, no request is pending). While it is above zero the tick job only
moves the tick; at zero it runs the full rules and computes the next horizon from the library's kind calm tables (`KindIndex.Calm`,
built once per library bind). Results are byte-identical to the full rules on every tick. A packed row (below) does not use its horizon.

- On by default: baked directors (`TlDirectorBaker`) and rows spawned by `TlSceneRun` get `TimelineHorizon` in the same archetype.
- Entities you create in code glide only when `TimelineHorizon` is in the same type set as `Playback`, `TimelineRequest` and
  `TimelinePlaying`; without it the row takes the full rules every tick (still correct).
- Limit: `TimelineGlide { Limit }` sits on the `TimelineKindTickSystem` system entity, default 255. `Limit = 0` turns glide off for the
  world: `EntityManager.SetComponentData(world.GetExistingSystem<TimelineKindTickSystem>(), new TimelineGlide { Limit = 0 })`.
- Invalidation: a chunk's horizons are cleared when its `Playback` buffer changed since the system's last update
  (`ArchetypeChunk.DidChange`), and for the whole world on a library rebind, a step-direction change or a limit change. Requests
  through `TimelineRequest`/`TlRequests` and any RW access to `Playback` (`GetBuffer<Playback>`, an RW `BufferTypeHandle`, `RefRW`)
  bump the change version, so they are safe.
- Caveat: writing `Playback` bytes through a raw pointer kept from an earlier frame does not bump the change version; such a writer
  must take RW access in the frame it writes, or set the row's `TimelineHorizon.Steps` to 0.
- Memory: +1 B per row in the chunk, plus the calm tables: one forward and one backward byte per library timeline tick (6 MB for
  1000 timelines x 3000 ticks) and one start index per timeline, built at bind and freed with the library.
- `TimelineKindTick.ManagedRuns` and `KindCounter.ManagedRuns` count managed (non-Burst) executions of the tick job; 0 in a warm
  Burst world.

## Lazy rows

A row with `TimelineHorizon`, `TimelineClock` and a `PlaybackDue` buffer in its archetype is stepped lazily: the kind tick only touches the slots that change this tick. Opt in per entity; rows without the two extra types are unchanged.

- Each ordinary slot (a timeline, Rate 0, no flag but Reverse) stores `tick - clock` (`tick + clock` when Reverse is set), where `clock` is the row's `TimelineClock.Value`. The tick job moves the clock by the world direction every tick, so a calm slot's bytes never change. The stored bytes do not depend on the world direction, so reversing time needs no re-encoding. Every other slot stores its real tick.
- `PlaybackDue` holds, per slot, the tick on which it must really be stepped: the next kind event or timeline boundary from `KindIndex.Calm`, every tick for a slot that is not ordinary, never for a paused or ended one. `TimelineHorizon.Steps` is the number of ticks until the row's next due slot; a row with nothing due only moves its clock. A due row finds its due slots with a SIMD scan of `PlaybackDue` (AVX2 or SSE2, scalar elsewhere) and steps them with `KindRules.TickSlot` in slot order, so pulse entries are appended in the same order as the full rules. A row with a rated slot runs the full rules for the whole row.
- Span reads: a generated kind or feed job reads each slot's real tick with `TimelineTicks.Real(slot, clock)` and looks its live spans up in `KindIndex.Score`. No per-entry copy of the slot is kept (the earlier `KindEntryCache`, `KindIndex.TickStamp` and `WindowSteps` were removed with IAFahim/tl#652, when spans left the entry buffers), so a decoded `Playback` write by any system is seen by the next kind job. A rated row keeps its per-crossing copies in its own `PlaybackCrossing` buffer (`TimelinePlaying.Copies` counts them).
- Reading a tick: `TimelineTicks.Real(in playback, clock)` (or the pointer overload) returns the real tick for any slot; generated kind and feed jobs, `TlPanel` and the library swap do this already. Code that reads `Playback.Tick` of a lazy row directly sees the stored value.
- Writing: change playbacks through `TimelineRequest`/`TlRequests`. A system that writes `Playback` of a lazy row itself must decode with `TimelineTicks.Decode` and encode again with `TimelineTicks.Encode` using the row clock; the write marks the chunk changed, which makes every slot of the chunk due on the next tick.
- `TimelineGlide { Limit = 0 }` or removing `TimelineHorizon` turns a row eager again: the tick job decodes its slots and sets its clock to 0, which makes the stored and real ticks equal.
- Memory: 2 B per slot (`PlaybackDue`, 4 inline in the chunk) and 2 B per row.

## Packed rows

There are two ways to turn it on. The kind tick then packs every row it can, and the generated jobs read a whole chunk with a few vector
loads instead of walking each row's playbacks.

- **Kinds without a system of your own:** write `[assembly: Tl.Unity.TlPackedRows]` in the assembly that holds them. The system Tl
  generates then schedules the packed jobs. Nothing else changes.
- **Your own `[TimelineSystem]` structs:** schedule one generated `TimelineJobs.Fused` job set per library.

It is not on by itself, because packing changes what a raw `Playback.Tick` holds: read ticks with `TimelineTicks.Read`. A read of
`Playback.Tick` warns `TLUNITY9112` in an assembly that packs its rows and in every assembly that references one. Without the
attribute, the generated `TlKindSystem` and a system's own `TimelineJobs.<System>` jobs keep the exact path.

Your own system looks like `VitalsSystem` above, with a `TimelineJobs.Fused` field in place of the one job set: `_jobs.Create(ref state)` in
`OnCreate`, the same `_jobs.Schedule(...)` call in `OnUpdate`. It replaces the systems that schedule the assembly's own job sets.
`KindPure.PureFusedSystem` in `Tests/KindsPure/Harness/PureWorld.cs` is the tested one.

- **What a row stores.** A packed row's playbacks hold their phase against one world clock per timeline, so a calm row's bytes never
  change and the tick skips its chunk. Slot 0's `Phase` byte marks the row.
- **Where values come from.** The values of every `Precombined` kind at every tick of every timeline are encoded as bit fields in 16-bit
  words. A job builds these tables after the first step, and again after a library swap or the first reversed playback. Rows take the
  exact path until the tables are ready, so no step waits for them. The values of several playbacks combine with plain integer adds, and a lookup turns the sum back into
  the kind's value. Rows with 12 or more playbacks read 32 ticks ahead into a window per 64 rows. Rows with fewer remember where each
  playback's values start in the tables, look that up again only when a playback starts, ends or loops and once every 32 ticks, and
  gather the values from there each step.
- **Which rows pack.** All live playbacks run at 1x, nothing is sampled more than once a step, and the row is an eager or glide row. Every kind that takes spans from its timelines must be in a `Fused` job set, and each timeline must be
  shorter than 65,535 ticks. Rows with `TimelineClock` use the lazy path. Rows with their own parameter values (`TimelineParamRow`) stay on
  the exact path when the library connects a parameter to a kind. A kind whose values do not fit the words is read per playback as before;
  the rest of the row still packs.
- **What unpacks a row.** An end that does not loop, a request, a library change, or a write to its `Playback` buffer. The row takes that
  step with the full rules and is packed again at the end of it when it fits.
- **Skipped consumers.** A kind system that did not run gets the pulses it missed on its next run. If every kind system skips a step, the
  next tick hands out that step's pulses first. They come before newer entries already in the buffer.
- **Reading and writing.** Read slots with `TimelineTicks.Read`, which decodes packed and lazy playbacks. Change playbacks through
  `TimelineRequest` or `TlRequests`.
- **When there is no `Fused`.** It holds the kinds of the assembly's `[TimelineSystem]` structs, and all of these systems have to join. One that
  can't is enough for the generator to make no `TimelineJobs.Fused`: a system with a context, event methods, more than 10 span kinds or
  another namespace than the first, or a kind with `Idle`, a group, both spans and pulses, spans without `Associative` or a named `Combine`,
  values that depend on the entity, or a kind made by tl (`Sum<T>` and the like). Code that names `TimelineJobs.Fused` then gets warning
  `TLUNITY9110`, which says which system and why. The same rules and the same warning hold for the system Tl generates when the assembly
  has `TlPackedRows`; it then keeps the exact path. The attribute does nothing in an assembly whose `[TimelineSystem]` structs run its kinds.
- **How fast it is.** At a million rows most of what remains of a step is reading and writing the game's own components. [Performance and memory](https://github.com/IAFahim/tl/blob/main/docs/performance.md#unity) in tl has the figures, with the commit, machine and command of each.
- With no worker threads (`JobsUtility.JobWorkerCount` 0) the tables are built inside the second step and the first reversed one, 1 to 11 and 3 to 43 ms longer, once.
- **Two Burst faults to know** when you write `System.Runtime.Intrinsics` code that Burst compiles, seen with Burst 1.8.25 in Unity 7000.0.0a23 and
  7000.0.0b2. `~` on a `Vector256` returns all bits set, without a warning: compare, or use `Avx2.AndNot`. A C# operator on the direct result of
  an `Avx2` call stops an ARM64 build with "Both operands to a binary operator are not of the same type!", also behind `Avx2.IsSupported`: write
  `Avx2.Or`, `Avx2.Subtract` and the like for the whole expression. tl's `BurstTests` finds both in `Tl.Core`, and `eng/kernel-parity` compares
  the packed loops in a player with .NET.
- `KindPure.DenseOracleTests` compares packed and explicit worlds through controls, rewinds, library swaps, wide rows, skipped schedules
  and moved, copied and disabled entities, and checks the control digests against the .NET host.

## What was tried and didn't help

Measured on the exact path in November 2026, on 20,000 rows with 200 playbacks each. The reasons still hold for rows that can't pack.

- Fetching playback slots or entries ahead of time in the kind jobs: no difference beyond the noise.
- Kind entries inside the chunk (`InternalBufferCapacity` 32 instead of 2): 3 % with timelines of 120 ticks, nothing with 3,000.
- `[NoAlias]` on the column pointers of generated jobs: nothing.
- Entities internals through an `.asmref`, for bulk enable masks and writes without a version bump: about 0.01 ms, and it ties the package to Unity's internals.
- Skipping whole chunks when nothing in them is due: with 100 to 200 playbacks on each row, every chunk has something due on every frame.

What did help there: one lookup of a clip's step per clip instead of per frame, `EnabledMask` instead of `SetComponentEnabled` on each row, and an AVX2 or SSE2 scan for the slots that are due. A tick that visits every row is held back by memory, not by cores: 11 workers made it about 2.4 times faster than one.

`eng/worker-scaling.sh` compares two builds on 1, 5 and 11 workers. One build can differ up to 3 times from itself between runs on the project's runner, so only large differences count.

What Unity itself costs a packed step, measured in December 2026 in a Linux player (IL2CPP, release, Unity 7000.0.0b2, Ryzen 5 8500G, one worker). A step of 10,000 rows with 14 playbacks each takes 46 µs there.

- A system that schedules jobs pays 1 µs after its `OnUpdate`, whatever the jobs do. So one system that schedules all kinds beats one system per kind.
- One more job in a chain costs 0.05 µs to schedule and 0.2 µs to run. An `IJobChunk` visit of an empty job takes 2.4 ns per chunk, and a kept list of chunks in place of the query saves nothing worth having.
- A call on a chunk takes 1 to 5 ns: `Has` 1, `GetComponentDataPtrRO`, `GetChangeVersion` and `GetEnableableBits` 3, `GetBufferAccessor` 5. `HasChunkComponent` with `GetChunkComponentData` takes 7.
- With 50,000 rows a step waits for memory. Fetching the totals of a chunk just before they are read makes the step 16 to 21% shorter, and fetching the playbacks of the row 8 places ahead up to 12%. With 10,000 rows each changes 2% or less.
- The Editor makes the scheduling code two to three times slower, also with Burst's safety checks and the job debugger off. Compare engines in a player: `TL_COMPARE_PLAYER=1 bash eng/compare-engines.sh`.

## Kind Report

`Tools > Tl > Kind Report` logs what the kinds cost in the entities that
exist. To use it:

1. Open a scene whose SubScene has a Playable Director with Tl tracks, or enter Play mode.
2. Run the menu item.
3. Read the Console. There is one block per world that has entities with
   kinds. A block that has warnings is logged as a warning.

Each row is one archetype that carries at least one kind:

```
<kinds>: <entities> entities in <chunks> chunks of <chunk capacity>, <n> kinds, <bytes> B kind storage per entity
```

`<kinds>` are the kind names joined with `+`. Kind storage is the size the
kind entry buffers take in the chunk, per entity. Compare `entities` with
`chunks` times `chunk capacity`: many mostly empty chunks mean too many
archetypes.

Three warnings:

- More than 32 kinds on one archetype. Give the entity fewer kinds, or split
  the entity.
- More than 1024 B of kind storage per entity. Lower `[TlKind(Inline = n)]`,
  or give rare kinds `Inline = 1` (Unity reads `Inline = 0` as not set).
- Fewer than 16 entities per chunk. Per-entity storage is large; fix it as
  for the 1024 B warning.

With no entities that carry kinds, the menu logs: no world has entities with
kinds.

The report logic is in the runtime assembly, so game code can call it:
`KindReport.Capture(entityManager, KindRegistry.Discover())` returns the
rows, `KindReport.Warnings(rows)` the warning strings, and
`KindReport.Text(worldName, rows)` the text above. The limits are
`KindReport.MaxKinds`, `MaxKindBytes` and `MinChunkCapacity`.

## Presentation events (`Events<T>`)

A consumer that raises presentation events declares `OnClipStart`,
`OnClipEnd` or `ExecuteActive` with a Frame and `ref Events<T>` parameters
only, and its system declares an `Events<T>` field (the test game's
`Whistle` and `Movement.Cues`):

```csharp
public struct Whistle : ITrack<CueTrack, CueClip>
{
    public static void OnClipStart(in Frame<CueTrack, CueClip> f, ref Events<Cue> cues)
    {
        if (f.Direction > 0)
            cues.Raise(new Cue { Voice = f.Clip.Voice });
    }
}
```

On Unity the generated kind job of that system dispatches these methods in
Burst, with the same firing rules as the .NET host (`OnClipStart` on the
clip's first tick, `OnClipEnd` on its last tick and when the timeline is
stopped inside the clip, `ExecuteActive` on every tick inside it). Each
owner entity gets a `DynamicBuffer<TimelineEvent<T>>` (`Tl.Unity`); the
director baker adds one for every event type the game declares. Every
step clears the buffer and refills it with the events that entity raised in
that step, ordered by playback slot, then by raise order: the same run the
.NET host's `drained.Of(entity)` returns after `Events<T>.Drain()`.
`TimelineEvent<T>.Record` holds `Slot`, `Sequence` and `Value`;
`Record.Entity` is not used on Unity, and `Sequence` restarts for every entity
and step (on .NET it counts across the whole drain), so compare events by
slot, value and position. Read the buffer in `TlSimulationGroup` with
`OrderLast = true`: it is refilled every tick, so a reader at frame rate misses
ticks. A reader that starts timelines on other entities writes their
`TimelineRequest` buffers; those requests apply on the next tick (README 8.4).

The job writes the events straight into the owner's buffer: `Events<T>` is
built over the buffer's memory (`Events<T>(header, items, capacity)`), and a
step that raises more events than the buffer holds grows the buffer and runs
that entity's dispatch again, so no event is lost and the result is the same.
The system's dispatch only runs for chunks that carry the buffer.

The test `EventScriptRaisesTheSameCuesAsThePlainHost` plays a 600-step
script that starts and stops `whistle` among the other timelines and hashes
every entity's cues per step: `11390137040212972464`, equal to the plain C#
host (the .NET `Tl.Core` host) running the same script on the plain sample.
That script exercises `OnClipStart`. `ClipEventsAtEachSpeedRaiseWhatTheDotNetHostRaisesOnTheSameSteps`
in `Tests/Timeline/TlTimelineTests.cs` covers `OnClipEnd` and `ExecuteActive` at several speeds.

Unity snapshots now write format 8. Readers still accept released formats 4 to 7. Format 8 stores packed rows with their real ticks, and portable return-point side records. Old readers cannot restore a format 8 snapshot; update snapshot producers and consumers together.

A restore puts back what an entity had when the snapshot was taken, also when it got a `TimelineClock` or a `TimelineHorizon` since: its playbacks return to the captured ticks. An entity that was made after the snapshot, or moved in from another world after it, is not in the snapshot. It keeps its tick, and a pulse that still waits for its kinds is still delivered. Every entity in the snapshot has to exist when you restore, or the restore returns `false` and changes nothing.
