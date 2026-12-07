# Rewind and speed: what comes back, and what does not

Three controls, all in the **Tl Panel** (`GameObject > Tl > Panel`) and in code (`TlRequests`):

- **Reverse** one timeline: that timeline runs backward, the others do not.
- **World rewind** (`World: rewinding`): the whole world runs backward, one tick per step.
- **Speed** per timeline or per channel, 0.25x to 4x (and up to 15.9x in code).

Tl runs the timeline backward for you. Whether *your game state* comes back depends on how you change it. This page is the rule, with what was measured.

## 1. Pulses and tick zero

A pulse delivered at tick zero stays applied when playback exits tick zero backward. Coupled snapshot restore is the way to recover earlier gameplay state. Backward exit itself calls neither the feeder nor `Apply` for that pulse. A game pulse sent through `KindPulses` applies once. A pulse whose kind is disabled at delivery is dropped. Re-enabling the kind does not replay it.

Save playback and gameplay state for the same step and restore them together. In ECS, `TimelineSnapshotter` captures playback and registered columns. Save any other gameplay state alongside it.

## 2. A value summed every tick goes back only if you sign it

A track that feeds a kind every tick (`[Feeds]`) is called with a `frame.Direction`: `+1` going forward, `-1` going backward. If your kind **adds** the value, multiply it by `frame.Direction` and rewind subtracts it again:

```csharp
[Feeds(typeof(PushKind))]
public static float3 Evaluate(in TlFrame<PushClip> frame)
    => frame.Clip.Direction * frame.Clip.Strength * frame.Clip.Falloff.Evaluate(frame.Progress) * frame.Direction;
```

Without `* frame.Direction` the value has the same sign both ways, so a rewind keeps adding. The Force demo track has that one factor; without it the cube kept walking forward when you pressed Reverse.

Measured (.NET host, a push clip, six steps forward then backward): the running sum walks back step by step, but after a full rewind to tick 0 it is **not zero**. What is left is the contribution of the tick where time turned around (X 0.5714 left of 7.714). So a per-tick sum comes back **one tick short**.

## 3. Things you integrate yourself do not come back exactly

`position += force * deltaTime` in your own system runs once per frame, and frame times differ, so going back does not retrace the same steps. The Force cube comes back close, not exact. Use a crossed-tick pulse for fixed effects and save state when you need exact rollback.

## 4. Clamping loses the amount needed to reverse a change

`Health = min(Health + heal, 100)` cannot be undone: after the clamp you no longer know how much was lost. Keep the raw sum in state and clamp when you draw (the Stats pack does this).

## 5. Values that are *set* follow the clip, not history

The Motion pack sets a position, scale, yaw or colour from the clip. Rewind plays each animation backward while the clip is active. It cannot restore the value from before the clip, because setting forgot it (measured: a 625-dancer crowd does not return to its earlier hashes after a rewind). Fine for animation, wrong for a bag.

## Speed

Speed is stored in sixteenths: 16 is 1x, 32 is 2x, 8 is half. A step crosses `(phase + n) / 16` ticks (1.5x crosses 1, 2, 1, 2).

- **Kinds and pulses match 1x:** A playback at any speed applies what 1x applies over the same ticks, forward and backward, across a handover, a loop and a foreign feeder (tests at 0.5x, 1.5x, 2x, 2.5x, 3x, 4x, and `tl run`, Unity and the IL2CPP and CoreCLR players give the same hashes for sped-up scenes).
- **Crossed boundaries in Unity:** `ITlTrack` event methods report the boundaries crossed within a step. A 2x step crossing ticks 7 and 8 reports starts at both ticks when both are authored.

## Quick check before you ship a kind

| Your change | Comes back on rewind? |
|---|---|
| Clip or marker pulse | A pulse delivered at tick zero stays applied on backward exit |
| Game pulse | Applies once on delivery |
| Per-tick sum signed with `frame.Direction` | yes, one tick short |
| Per-tick sum without `frame.Direction` | no, it keeps adding |
| Your own per-frame integration | close, not exact |
| Clamp, min, max in Apply | no |
| Set from the clip (Motion) | follows the clip, forgets what was before it |
