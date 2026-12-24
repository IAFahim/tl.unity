using Unity.Burst;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
namespace KindGame
{
public struct Vitals_HealthData : IComponentData { public global::KindGame.Health Value; }
[BurstCompile(FloatMode = FloatMode.Strict, FloatPrecision = FloatPrecision.Standard)]
public unsafe partial struct VitalsChunkJob : IJobChunk
{
[global::Unity.Collections.LowLevel.Unsafe.NativeDisableUnsafePtrRestriction] public global::Tl.LibraryView View;
[global::Unity.Collections.LowLevel.Unsafe.NativeDisableUnsafePtrRestriction] public global::Tl.Unity.KindIndex Index;
public bool Forward;
[ReadOnly] public BufferTypeHandle<global::Tl.Unity.Playback> PlaybackHandle;
[ReadOnly] public ComponentTypeHandle<global::Tl.Unity.TimelineClock> ClockHandle;
[ReadOnly] public BufferTypeHandle<global::Tl.Unity.PlaybackCrossing> CrossingHandle;
[global::Unity.Collections.LowLevel.Unsafe.NativeDisableContainerSafetyRestriction] public BufferTypeHandle<global::Tl.Unity.KindEntryProvenance> ProvenanceHandle;
[ReadOnly] public ComponentTypeHandle<global::Tl.Unity.TimelinePlaying> PlayingHandle;
[ReadOnly] public ComponentTypeHandle<global::Tl.Unity.TimelineParamRow> ParamRowHandle;
[global::Unity.Collections.LowLevel.Unsafe.NativeDisableUnsafePtrRestriction] public global::Tl.ParamRows Params;
public global::Tl.Unity.KindPackView Pack;
[ReadOnly] [global::Unity.Collections.LowLevel.Unsafe.NativeDisableContainerSafetyRestriction] public ComponentTypeHandle<global::Tl.Unity.TimelineDenseChunk> DenseChunkHandle;
[ReadOnly] [global::Unity.Collections.LowLevel.Unsafe.NativeDisableContainerSafetyRestriction] public EntityTypeHandle EntityHandle;
[global::Unity.Collections.LowLevel.Unsafe.NativeSetThreadIndex] public int ThreadIndex;
global::Unity.Burst.Intrinsics.v128 Skip;
public ComponentTypeHandle<Vitals_HealthData> HealthHandle;
public BufferTypeHandle<global::KindGame.DamageEntry> DamageEntryHandle;
public ComponentTypeHandle<global::KindGame.DamageActive> DamageActiveHandle;
[ReadOnly] public ComponentTypeHandle<global::KindGame.DamageEnabled> DamageEnabledHandle;
public int KindSlot_0;
[global::Unity.Burst.CompilerServices.SkipLocalsInit]
public void Execute(in ArchetypeChunk chunk, int unfilteredChunkIndex, bool useEnabledMask, in global::Unity.Burst.Intrinsics.v128 chunkEnabledMask)
{
var __packed = Pack.Begin(in chunk, ref DenseChunkHandle, ref PlaybackHandle, out var __pk);
var __room = stackalloc byte[__packed ? __pk.Room : 0];
if (__packed) __pk.Load(in chunk, ref PlaybackHandle, __room);
Run(in chunk, __packed, ref __pk);
}
[global::Unity.Burst.CompilerServices.SkipLocalsInit]
internal void Run(in ArchetypeChunk chunk, bool __packed, ref global::Tl.Unity.KindPackRows __pk)
{
var __count = chunk.Count;
var __m0 = __count >= 64 ? ~0ul : (1ul << __count) - 1;
var __m1 = __count <= 64 ? 0ul : (__count >= 128 ? ~0ul : (1ul << (__count - 64)) - 1);
var __epl = chunk.GetEnableableBits(ref PlayingHandle);
var __kid0 = KindSlot_0 != 0 ? KindSlot_0 - 2 : Index.KindOf(804387256);
var __has0 = __kid0 >= 0 && chunk.Has(ref DamageEntryHandle);
var __a0 = __has0 ? chunk.GetEnableableBits(ref DamageActiveHandle) : default;
var __e0 = __has0 ? chunk.GetEnableableBits(ref DamageEnabledHandle) : default;
if (((__a0.ULong0 & ~__e0.ULong0 & __m0) | (__a0.ULong1 & ~__e0.ULong1 & __m1)) != 0)
{
var __disabledKind = __kid0;
if (__disabledKind >= 0)
{
var __disabledRead = chunk.GetBufferAccessorRO(ref DamageEntryHandle);
var __disabledEntries = default(BufferAccessor<global::KindGame.DamageEntry>);
var __disabledActive = default(EnabledMask);
var __disabledProvenance = default(BufferAccessor<global::Tl.Unity.KindEntryProvenance>);
var __stride = sizeof(global::KindGame.DamageEntry);
for (var __word = 0; __word < 2; __word++)
for (var __bits = __word == 0 ? __a0.ULong0 & ~__e0.ULong0 & __m0 : __a0.ULong1 & ~__e0.ULong1 & __m1; __bits != 0; __bits &= __bits - 1)
{
var __row = (__word << 6) + (int)global::Unity.Mathematics.math.tzcnt(__bits);
var __read = __disabledRead[__row];
var __data = (byte*)__read.GetUnsafeReadOnlyPtr();
var __kept = 0;
while (__kept < __read.Length)
{
var __entry = (global::Tl.KindEntry*)(__data + (long)__kept * __stride);
if (__entry->Timeline != 0 && (__entry->Flags & global::Tl.KindEntryFlags.Pulse) != 0) break;
__kept++;
}
if (__kept == __read.Length)
{
if (__kept == 0) { var __mask = chunk.GetEnabledMask(ref DamageActiveHandle); __mask[__row] = false; }
else global::System.Threading.Interlocked.Increment(ref Index.HeldSeen[__disabledKind]);
continue;
}
if (__disabledEntries.Length == 0)
{
__disabledEntries = chunk.GetBufferAccessor(ref DamageEntryHandle);
__disabledProvenance = chunk.Has(ref ProvenanceHandle) ? chunk.GetBufferAccessor(ref ProvenanceHandle) : default;
__disabledActive = chunk.GetEnabledMask(ref DamageActiveHandle);
}
var __buffer = __disabledEntries[__row];
var __sides = new global::Tl.Unity.KindEntrySides(__disabledProvenance.Length == 0 ? default : __disabledProvenance[__row], __disabledKind);
var __entries = (byte*)__buffer.GetUnsafePtr();
for (var __i = __kept; __i < __buffer.Length; __i++)
{
var __entry = (global::Tl.KindEntry*)(__entries + (long)__i * __stride);
if (__entry->Timeline != 0 && (__entry->Flags & global::Tl.KindEntryFlags.Pulse) != 0) { __sides.Drop(__i, __entry->Flags); continue; }
if (__i != __kept)
{
__sides.Move(__i, __kept, __entry->Flags);
global::Unity.Collections.LowLevel.Unsafe.UnsafeUtility.MemCpy(__entries + (long)__kept * __stride, __entry, __stride);
}
__kept++;
}
__buffer.ResizeUninitialized(__kept);
if (__kept == 0) __disabledActive[__row] = false;
else global::System.Threading.Interlocked.Increment(ref Index.HeldSeen[__disabledKind]);
}
}
}
var __w0 = ((__a0.ULong0 | __epl.ULong0) & __e0.ULong0) & __m0;
var __w1 = ((__a0.ULong1 | __epl.ULong1) & __e0.ULong1) & __m1;
if (!__packed && (__w0 | __w1) == 0) return;
if (__packed && Params.Header != null && Index.ChainedKinds != 0 && chunk.Has(ref ParamRowHandle)) __pk.Walk();
Skip = __packed ? new global::Unity.Burst.Intrinsics.v128(__pk.Rows0 & __m0, __pk.Rows1 & __m1) : default;
var __p0 = Skip.ULong0;
var __p1 = Skip.ULong1;
var __l0 = ((__a0.ULong0 & __e0.ULong0 & __m0) | (__a0.ULong1 & __e0.ULong1 & __m1)) != 0;
var __playbacks = __packed ? chunk.GetBufferAccessor(ref PlaybackHandle) : default;
var __c0 = __l0 ? (global::KindGame.Health*)chunk.GetComponentDataPtrRW(ref HealthHandle) : null;
if (__l0 && (__c0 == null)) global::System.Threading.Interlocked.Increment(ref Index.HeldSeen[__kid0]);
if (!(__packed && __has0 && Packed_0(in chunk, ref __pk, __playbacks, __kid0, new global::Unity.Burst.Intrinsics.v128(__e0.ULong0 & __p0, __e0.ULong1 & __p1), __a0, __l0)) && __l0 && __c0 != null) Kind_0(chunk, default, null, __c0);
}
[global::Unity.Burst.CompilerServices.SkipLocalsInit]
static void Apply_0([NoAlias] int* __t, global::Unity.Burst.Intrinsics.v128 __hits, int __hit, int __count, [NoAlias] global::KindGame.Health* __c0)
{
if (__hit == __count)
{
for (var __row = 0; __row < __count; __row++) global::KindGame.Damage.Apply(in __t[__row], ref __c0[__row]);
return;
}
if (__hit * 8 > __count)
{
var __on = stackalloc int[128];
global::Tl.Unity.KindPackRows.Spread(__hits, __count, __on);
for (var __row = 0; __row < __count; __row++)
{
var __o0 = __c0[__row]; var __n0 = __o0;
global::KindGame.Damage.Apply(in __t[__row], ref __n0);
__c0[__row].@Value = __on[__row] != 0 ? __n0.@Value : __o0.@Value;
}
return;
}
for (var __w = 0; __w < 2; __w++)
for (var __b = __w == 0 ? __hits.ULong0 : __hits.ULong1; __b != 0; __b &= __b - 1)
{
var __row = (__w << 6) + (int)global::Unity.Mathematics.math.tzcnt(__b);
global::KindGame.Damage.Apply(in __t[__row], ref __c0[__row]);
}
}
bool Walk_0(DynamicBuffer<global::Tl.Unity.Playback> __slots, int __kid, out int __total)
{
__total = default;
var __has = false;
var __run = (global::Tl.Playback*)__slots.GetUnsafeReadOnlyPtr();
var __start = Index.PulseValuesTable[__kid].Start;
var __data = (int*)Index.PulseValuesTable[__kid].Data;
for (var __i = 0; __start != null && __i < __slots.Length; __i++)
{
if (__run[__i].Timeline == 0) continue;
var __cell = Pack.PulseCell(in Index, __run + __i);
if (__cell < 0 || (Index.PulseMasks[__cell] >> __kid & 1) == 0) continue;
for (var __p = __start[__cell]; __p < __start[__cell + 1]; __p++)
if (__has) global::KindGame.Damage.Combine(ref __total, in __data[__p]); else { __total = __data[__p]; __has = true; }
}
return __has;
}
[global::Unity.Burst.CompilerServices.SkipLocalsInit]
bool Packed_0(in ArchetypeChunk chunk, ref global::Tl.Unity.KindPackRows __pk, BufferAccessor<global::Tl.Unity.Playback> __playbacks, int __kid, global::Unity.Burst.Intrinsics.v128 __rows, global::Unity.Burst.Intrinsics.v128 __active, bool __live)
{
if ((uint)__kid >= 64u || (Pack.Lanes >> __kid & 1) == 0 || (__rows.ULong0 | __rows.ULong1) == 0) return false;
if (!(chunk.Has(ref HealthHandle)))
{
__pk.Owe(__kid, __rows, ref Index, ThreadIndex, in chunk, EntityHandle, ref PlaybackHandle);
return false;
}
var __hits = __pk.Hits(__kid, __rows);
var __hit = global::Unity.Mathematics.math.countbits(__hits.ULong0) + global::Unity.Mathematics.math.countbits(__hits.ULong1);
if (__hit == 0) return false;
var __c0 = (global::KindGame.Health*)chunk.GetComponentDataPtrRW(ref HealthHandle);
var __values = stackalloc int[128];
var __sums = __pk.Packs(__kid) ? __values : null;
if (__sums != null)
{
if (__hit != chunk.Count) global::Unity.Collections.LowLevel.Unsafe.UnsafeUtility.MemClear(__values, (long)chunk.Count * sizeof(int));
__pk.Read(__kid, __hits, __values);
}
else
{
global::Unity.Collections.LowLevel.Unsafe.UnsafeUtility.MemClear(__values, (long)chunk.Count * sizeof(int));
for (var __w = 0; __w < 2; __w++)
for (var __b = __w == 0 ? __hits.ULong0 : __hits.ULong1; __b != 0; __b &= __b - 1)
{
var __row = (__w << 6) + (int)global::Unity.Mathematics.math.tzcnt(__b);
if (!Walk_0(__playbacks[__row], __kid, out __values[__row])) __hits = new global::Unity.Burst.Intrinsics.v128(__hits.ULong0 & ~(__w == 0 ? 1ul << __row : 0ul), __hits.ULong1 & ~(__w == 0 ? 0ul : 1ul << (__row - 64)));
}
}
if (__live)
{
var __fast = Index.TickFastPulses != null && (*Index.TickFastPulses >> __kid & 1) != 0;
Kind_0(chunk, __fast ? default : __hits, __values, __c0);
if (!__fast) __hits = new global::Unity.Burst.Intrinsics.v128(__hits.ULong0 & ~__active.ULong0, __hits.ULong1 & ~__active.ULong1);
}
Apply_0(__values, __hits, global::Unity.Mathematics.math.countbits(__hits.ULong0) + global::Unity.Mathematics.math.countbits(__hits.ULong1), chunk.Count, __c0);
return true;
}
void Kind_0(in ArchetypeChunk chunk, global::Unity.Burst.Intrinsics.v128 __own, int* __sums, global::KindGame.Health* __c0)
{
if (!chunk.Has(ref DamageEntryHandle)) return;
var __kid = KindSlot_0 != 0 ? KindSlot_0 - 2 : Index.KindOf(804387256);
if (__kid < 0) return;
var __crossings = chunk.Has(ref CrossingHandle) ? chunk.GetBufferAccessor(ref CrossingHandle) : default;
var __provenance = chunk.Has(ref ProvenanceHandle) ? chunk.GetBufferAccessor(ref ProvenanceHandle) : default;
var __copies = (global::Tl.Unity.TimelinePlaying*)chunk.GetComponentDataPtrRO(ref PlayingHandle);
var __acc = chunk.GetBufferAccessor(ref DamageEntryHandle);
var __ema = chunk.GetEnableableBits(ref DamageActiveHandle);
var __eme = chunk.GetEnableableBits(ref DamageEnabledHandle);
var __stride = sizeof(global::KindGame.DamageEntry);
var __count = chunk.Count;
var __active = chunk.GetEnabledMask(ref DamageActiveHandle);
for (var __kw = 0; __kw < 2; __kw++)
{
if (__kw == 1 && __count <= 64) break;
var __kb = __kw == 0 ? __ema.ULong0 & __eme.ULong0 : __ema.ULong1 & __eme.ULong1;
while (__kb != 0)
{
var __row = (__kw << 6) + (int)global::Unity.Mathematics.math.tzcnt(__kb);
__kb &= __kb - 1;
if (__row >= __count) break;
var __buf = __acc[__row];
var __len = __buf.Length;
byte* __data = (byte*)__buf.GetUnsafePtr();
var __smp = __copies == null ? 0 : (int)__copies[__row].Copies;
var __cross = __smp == 0 || __crossings.Length == 0 ? null : (global::Tl.KindCrossing*)__crossings[__row].GetUnsafeReadOnlyPtr();
var __sampled = __cross != null;
var __sk = __sampled ? global::Tl.KindRules.Depth(__cross, __smp) : 1;
var __side = new global::Tl.Unity.KindEntrySides(__provenance.Length == 0 ? default : __provenance[__row], __kid);
for (var __batch = new global::Tl.KindBatch(__len == 0 ? 0 : __side.DeferredCount); __batch.Substep < __sk; __batch.Advance())
{
var __has = __batch.Substep == 0 && ((__row < 64 ? __own.ULong0 >> __row : __own.ULong1 >> (__row - 64)) & 1) != 0;
int __total = __has ? __sums[__row] : default;
for (var __j = 0; __j < __len; __j++)
{
var __en = (global::Tl.KindEntry*)(__data + (long)__j * __stride);
if ((__en->Flags & global::Tl.KindEntryFlags.Deferred) != 0) { if (!__batch.Includes(__side.Read(__j))) continue; }
else if (__batch.Substep != (__sampled ? __side.Read(__j, __en, __stride - 4).Substep : 0)) continue;
int __v = default;
if (__en->Timeline == 0 || (__en->Flags & global::Tl.KindEntryFlags.Ready) != 0)
__v = *(int*)((byte*)__en + 8);
else if (__en->Owner != 0 || __en->Timeline > Index.TimelineCount) continue;
else
{
var __prov = __side.Read(__j, __en, __stride - 4);
var __tl = Index.Timelines + (__en->Timeline - 1);
var __tick = __prov.Tick;
var __backward = __prov.Direction < 0;
var __kflags = (__backward ? global::Tl.FrameFlags.Reverse : global::Tl.FrameFlags.None)
| ((__en->Flags & global::Tl.KindEntryFlags.Synthetic) != 0 ? global::Tl.FrameFlags.Synthetic : global::Tl.FrameFlags.None)
| ((__en->Flags & global::Tl.KindEntryFlags.Interrupted) != 0 ? global::Tl.FrameFlags.Interrupted : global::Tl.FrameFlags.None);
if (__tick == 0) __kflags |= global::Tl.FrameFlags.TimelineStart;
if (__tick == (ushort)(__tl->Duration - 1)) __kflags |= global::Tl.FrameFlags.TimelineEnd;
var __ok = false;
switch (__en->Feeder)
{
case 0:
{
var __def = Index.StepInWindow(__en->Timeline, __en->Step, __tick);
if (__def == null) break;
byte* __row0 = (byte*)__def->FrameRow;
byte* __first0 = __row0 + sizeof(global::KindGame.HitTrack);
byte* __second0 = __def->FactorSpan == 0 ? null : __first0 + sizeof(global::KindGame.HitClip);
float __blend0 = __def->FactorSpan == 0 ? 0f : (__def->FactorSpan <= 1 ? 0.5f : (__tick - __def->FactorStart) / (float)(__def->FactorSpan - 1));
ushort __len0 = (ushort)(__def->WindowEnd - __def->WindowStart);
ushort __within0 = (ushort)(__tick - __def->WindowStart);
sbyte __dir0 = __backward ? (sbyte)-1 : (sbyte)1;
global::KindGame.HitClip __pf0, __ps0;
if ((__def->FirstBind | __def->SecondBind) != 0 && Params.Header != null) { var __pe0 = global::Tl.Unity.TimelineParamRow.Of(in chunk, ref ParamRowHandle, __row); __first0 = Params.Copy(__first0, (byte*)&__pf0, sizeof(global::KindGame.HitClip), __tl->Binds, __def->FirstBind, __pe0); if (__second0 != null) __second0 = Params.Copy(__second0, (byte*)&__ps0, sizeof(global::KindGame.HitClip), __tl->Binds, __def->SecondBind, __pe0); }
global::TlUnityGenerated.TlUnityFrames.Frame_1_0(__row0, __first0, __second0, __blend0, __tick, __len0, __within0, (ushort)__def->TrackIndex, (ushort)__tl->Duration, __dir0, __kflags, out var __t0, out var __cc0, out var __f0);
__v = global::KindGame.Hit.Start(in __f0);
__ok = true;
break;
}
}
if (!__ok) continue;
}
if (__has) global::KindGame.Damage.Combine(ref __total, in __v);
else { __total = __v; __has = true; }
}
if (__has) global::KindGame.Damage.Apply(in __total, ref __c0[__row]);
}
if (__len != 0) { __side.Clear(); __buf.ResizeUninitialized(0); }
__active[__row] = false;
if (__buf.Capacity > global::KindGame.KindCapacity.Damage) __buf.TrimExcess();
}
}
}
public struct KindPulses_0 : global::Tl.IKindSpanValues<int>
{
public bool Evaluate(int __r, global::Tl.LibraryStep* __def, global::Tl.LibraryTimeline* __tl, ushort __tick, bool __backward, out int __v)
{
__v = default;
if (__tick < __def->WindowStart || __tick >= __def->WindowEnd) return false;
var __kflags = __backward ? global::Tl.FrameFlags.Reverse : global::Tl.FrameFlags.None;
if (__tick == 0) __kflags |= global::Tl.FrameFlags.TimelineStart;
if (__tick == (ushort)(__tl->Duration - 1)) __kflags |= global::Tl.FrameFlags.TimelineEnd;
var __ok = false;
switch (__r)
{
case 0:
{
byte* __row0 = (byte*)__def->FrameRow;
byte* __first0 = __row0 + sizeof(global::KindGame.HitTrack);
byte* __second0 = __def->FactorSpan == 0 ? null : __first0 + sizeof(global::KindGame.HitClip);
float __blend0 = __def->FactorSpan == 0 ? 0f : (__def->FactorSpan <= 1 ? 0.5f : (__tick - __def->FactorStart) / (float)(__def->FactorSpan - 1));
ushort __len0 = (ushort)(__def->WindowEnd - __def->WindowStart);
ushort __within0 = (ushort)(__tick - __def->WindowStart);
sbyte __dir0 = __backward ? (sbyte)-1 : (sbyte)1;
global::TlUnityGenerated.TlUnityFrames.Frame_1_0(__row0, __first0, __second0, __blend0, __tick, __len0, __within0, (ushort)__def->TrackIndex, (ushort)__tl->Duration, __dir0, __kflags, out var __t0, out var __cc0, out var __f0);
__v = global::KindGame.Hit.Start(in __f0);
__ok = true;
break;
}
}
if (!__ok) return false;
return true;
}
public void Combine(ref int total, in int next) { }
}
}
[BurstCompile(FloatMode = FloatMode.Strict, FloatPrecision = FloatPrecision.Standard)]
public unsafe struct VitalsPulseJob_0 : IJobParallelFor
{
[global::Unity.Collections.LowLevel.Unsafe.NativeDisableUnsafePtrRestriction] public global::Tl.Unity.KindIndex Index;
public int OrderVersion;
public int Kind_0;
[ReadOnly] [global::Unity.Collections.LowLevel.Unsafe.NativeDisableContainerSafetyRestriction] public ComponentTypeHandle<global::KindGame.DamageEnabled> DamageEnabledHandle;
[global::Unity.Collections.LowLevel.Unsafe.NativeDisableContainerSafetyRestriction] public ComponentTypeHandle<Vitals_HealthData> HealthHandle;
public void Execute(int threadIndex)
{
Hits_0(threadIndex);
}
void Hits_0(int threadIndex)
{
var Kind = Kind_0;
if (Kind < 0 || Index.TickFastPulses == null || (*Index.TickFastPulses >> Kind & 1) == 0) return;
if (Index.TickOrderVersion == null || *Index.TickOrderVersion != OrderVersion) return;
var lane = Index.PulseLanes + (Kind * Index.ThreadCount + threadIndex);
var n = lane->Count;
if (n == 0) return;
var items = lane->Items;
var pv = Index.PulseValuesTable + Index.KindCount + Kind;
var starts = pv->Start;
var vals = (int*)pv->Data;
if (starts == null || vals == null) return;
var lastChunk = default(ArchetypeChunk);
var lastValid = false;
var lastEn = default(global::Unity.Burst.Intrinsics.v128);
global::KindGame.Health* __c0 = null;
var kept = 0;
var i = 0;
while (i < n)
{
var e = items[i].Entity;
var end = i + 1;
while (end < n && items[end].Entity == e) end++;
var chunk = items[i].Chunk;
var __row = items[i].Row;
if (!lastValid || !chunk.Equals(lastChunk))
{
lastChunk = chunk;
lastValid = true;
lastEn = lastChunk.GetEnableableBits(ref DamageEnabledHandle);
__c0 = (global::KindGame.Health*)lastChunk.GetComponentDataPtrRW(ref HealthHandle);
}
var enBit = (((__row < 64 ? lastEn.ULong0 : lastEn.ULong1) >> (__row & 63)) & 1) != 0;
if (!enBit) { i = end; continue; }
if (__c0 != null)
{
int __total = default;
var __has = false;
for (var j = i; j < end; j++)
{
var c = items[j].Cell;
for (var p = starts[c]; p < starts[c + 1]; p++)
{
if (__has) global::KindGame.Damage.Combine(ref __total, in vals[p]);
else { __total = vals[p]; __has = true; }
}
}
if (__has) global::KindGame.Damage.Apply(in __total, ref __c0[__row]);
}
else
{
for (var j = i; j < end; j++) items[kept++] = items[j];
}
i = end;
}
lane->Keep(kept);
if (kept > 0) global::System.Threading.Interlocked.Increment(ref Index.SpillCount[Kind]);
}
}
[BurstCompile(FloatMode = FloatMode.Strict, FloatPrecision = FloatPrecision.Standard)]
public unsafe struct VitalsFinishJob : IJob
{
[global::Unity.Collections.LowLevel.Unsafe.NativeDisableUnsafePtrRestriction] public global::Tl.Unity.KindIndex Index;
public int OrderVersion;
[ReadOnly] public EntityStorageInfoLookup Storage;
public BufferTypeHandle<global::Tl.Unity.KindEntryProvenance> ProvenanceHandle;
public int Kind_0;
public BufferTypeHandle<global::KindGame.DamageEntry> DamageEntryHandle;
public ComponentTypeHandle<global::KindGame.DamageActive> DamageActiveHandle;
[ReadOnly] public ComponentTypeHandle<global::KindGame.DamageEnabled> DamageEnabledHandle;
public ComponentTypeHandle<Vitals_HealthData> HealthHandle;
public void Execute()
{
Hits_0();
}
void Hits_0()
{
var Kind = Kind_0;
if (Kind < 0 || Index.HeldBufferKinds == null) return;
var fast = Index.TickFastPulses != null && (*Index.TickFastPulses >> Kind & 1) != 0;
var direct = Index.TickOrderVersion != null && *Index.TickOrderVersion == OrderVersion;
var spilled = false;
if (fast && !direct)
{
var pv = Index.PulseValuesTable + Index.KindCount + Kind;
var starts = pv->Start;
if (starts == null || pv->Data == null)
{
for (var th = 0; th < Index.ThreadCount; th++) (Index.PulseLanes + (Kind * Index.ThreadCount + th))->Clear();
}
else
{
var vbytes = pv->Stride;
var stride = sizeof(global::KindGame.DamageEntry);
var vals = (int*)pv->Data;
var lastChunk = default(ArchetypeChunk);
var lastValid = false;
var lastEn = default(global::Unity.Burst.Intrinsics.v128);
global::KindGame.Health* __c0 = null;
for (var th = 0; th < Index.ThreadCount; th++)
{
var lane = Index.PulseLanes + (Kind * Index.ThreadCount + th);
var n = lane->Count;
if (n == 0) continue;
var items = lane->Items;
var i = 0;
while (i < n)
{
var e = items[i].Entity;
var end = i + 1;
while (end < n && items[end].Entity == e) end++;
if (!Storage.Exists(e)) { i = end; continue; }
var info = Storage[e];
var chunk = info.Chunk;
if (!chunk.Has(ref DamageEnabledHandle)) { i = end; continue; }
var __row = info.IndexInChunk;
if (!lastValid || !chunk.Equals(lastChunk))
{
lastChunk = chunk;
lastValid = true;
lastEn = lastChunk.GetEnableableBits(ref DamageEnabledHandle);
__c0 = (global::KindGame.Health*)lastChunk.GetComponentDataPtrRW(ref HealthHandle);
}
var enBit = (((__row < 64 ? lastEn.ULong0 : lastEn.ULong1) >> (__row & 63)) & 1) != 0;
if (enBit && __c0 != null)
{
int __total = default;
var __has = false;
for (var j = i; j < end; j++)
{
var c = items[j].Cell;
for (var p = starts[c]; p < starts[c + 1]; p++)
{
if (__has) global::KindGame.Damage.Combine(ref __total, in vals[p]);
else { __total = vals[p]; __has = true; }
}
}
if (__has) global::KindGame.Damage.Apply(in __total, ref __c0[__row]);
}
else if (enBit && chunk.Has(ref DamageEntryHandle))
{
var added = 0;
for (var j = i; j < end; j++) { var c = items[j].Cell; var cnt = starts[c + 1] - starts[c]; if (cnt > 0) added += cnt; }
if (added > 0)
{
var acc = chunk.GetBufferAccessor(ref DamageEntryHandle);
var buf = acc[__row];
var sides = new global::Tl.Unity.KindEntrySides(chunk.GetBufferAccessor(ref ProvenanceHandle)[__row], Kind);
var len = buf.Length;
buf.ResizeUninitialized(len + added);
var dstBase = (byte*)buf.GetUnsafePtr() + (long)len * stride;
var at = 0;
for (var j = i; j < end; j++)
{
var c = items[j].Cell;
var s = starts[c];
var cnt = starts[c + 1] - s;
if (cnt <= 0) continue;
var src = pv->Data + (long)s * vbytes;
for (var p = 0; p < cnt; p++)
{
var dst = dstBase + (long)at * stride;
global::Unity.Collections.LowLevel.Unsafe.UnsafeUtility.MemClear(dst, stride);
*(global::Tl.KindEntry*)dst = new global::Tl.KindEntry { Timeline = items[j].Timeline, Slot = items[j].Slot, Flags = global::Tl.KindEntryFlags.Pulse | global::Tl.KindEntryFlags.Ready };
sides.Set(len + at, (global::Tl.KindEntry*)dst, 12, items[j].Provenance);
global::Unity.Collections.LowLevel.Unsafe.UnsafeUtility.MemCpy(dst + Index.ValueOffset(Kind), src + (long)p * vbytes, vbytes);
at++;
}
}
if (len == 0) chunk.SetComponentEnabled(ref DamageActiveHandle, __row, true);
spilled = true;
}
}
i = end;
}
lane->Clear();
}
}
Index.SpillCount[Kind] = 0;
}
else if (Index.SpillCount[Kind] > 0)
{
var pv = Index.PulseValuesTable + Index.KindCount + Kind;
var starts = pv->Start;
if (starts == null || pv->Data == null)
{
for (var th = 0; th < Index.ThreadCount; th++) (Index.PulseLanes + (Kind * Index.ThreadCount + th))->Clear();
}
else
{
var vbytes = pv->Stride;
var stride = sizeof(global::KindGame.DamageEntry);
for (var th = 0; th < Index.ThreadCount; th++)
{
var lane = Index.PulseLanes + (Kind * Index.ThreadCount + th);
var n = lane->Count;
if (n == 0) continue;
var items = lane->Items;
for (var i = 0; i < n; i++)
{
var e = items[i].Entity;
if (!Storage.Exists(e)) continue;
var info = Storage[e];
if (!info.Chunk.Has(ref DamageEntryHandle)) continue;
var c = items[i].Cell;
var s = starts[c];
var cnt = starts[c + 1] - s;
if (cnt <= 0) continue;
var acc = info.Chunk.GetBufferAccessor(ref DamageEntryHandle);
var buf = acc[info.IndexInChunk];
var sides = new global::Tl.Unity.KindEntrySides(info.Chunk.GetBufferAccessor(ref ProvenanceHandle)[info.IndexInChunk], Kind);
var len = buf.Length;
buf.ResizeUninitialized(len + cnt);
var dstBase = (byte*)buf.GetUnsafePtr() + (long)len * stride;
var src = pv->Data + (long)s * vbytes;
for (var p = 0; p < cnt; p++)
{
var dst = dstBase + (long)p * stride;
global::Unity.Collections.LowLevel.Unsafe.UnsafeUtility.MemClear(dst, stride);
*(global::Tl.KindEntry*)dst = new global::Tl.KindEntry { Timeline = items[i].Timeline, Slot = items[i].Slot, Flags = global::Tl.KindEntryFlags.Pulse | global::Tl.KindEntryFlags.Ready };
sides.Set(len + p, (global::Tl.KindEntry*)dst, 12, items[i].Provenance);
global::Unity.Collections.LowLevel.Unsafe.UnsafeUtility.MemCpy(dst + Index.ValueOffset(Kind), src + (long)p * vbytes, vbytes);
}
if (len == 0) info.Chunk.SetComponentEnabled(ref DamageActiveHandle, info.IndexInChunk, true);
spilled = true;
}
lane->Clear();
}
}
Index.SpillCount[Kind] = 0;
}
var held = (byte)(spilled || Index.HeldSeen[Kind] != 0 ? 1 : 0);
if (Index.HeldBufferKinds[Kind] != held) Index.HeldBufferKinds[Kind] = held;
Index.HeldSeen[Kind] = 0;
Index.SlowCount[Kind] = 0;
}
}
public static partial class TimelineJobs
{
public struct Vitals
{
EntityQuery _query;
EntityQuery _params;
EntityQuery _dense, _away;
EntityStorageInfoLookup _Storage;
BufferTypeHandle<global::Tl.Unity.Playback> _PlaybackHandle;
ComponentTypeHandle<global::Tl.Unity.TimelineClock> _ClockHandle;
BufferTypeHandle<global::Tl.Unity.PlaybackCrossing> _CrossingHandle;
BufferTypeHandle<global::Tl.Unity.KindEntryProvenance> _ProvenanceHandle;
ComponentTypeHandle<global::Tl.Unity.TimelinePlaying> _PlayingHandle;
ComponentTypeHandle<global::Tl.Unity.TimelineParamRow> _ParamRowHandle;
ComponentTypeHandle<global::Tl.Unity.TimelineDenseChunk> _DenseChunkHandle;
EntityTypeHandle _EntityHandle;
ComponentTypeHandle<Vitals_HealthData> _HealthHandle;
BufferTypeHandle<global::KindGame.DamageEntry> _DamageEntryHandle;
ComponentTypeHandle<global::KindGame.DamageActive> _DamageActiveHandle;
ComponentTypeHandle<global::KindGame.DamageEnabled> _DamageEnabledHandle;
public static Vitals Create(ref SystemState state)
{
var jobs = default(Vitals);
jobs._params = state.GetEntityQuery(ComponentType.ReadOnly<global::Tl.Unity.TimelineParams>());
jobs._Storage = state.GetEntityStorageInfoLookup();
jobs._dense = new EntityQueryBuilder(Allocator.Temp).WithAll<global::Tl.Unity.TimelineDense>().WithOptions(EntityQueryOptions.IncludeSystems).Build(ref state);
jobs._away = global::Tl.Unity.KindPackView.AwayRows(ref state);
var builder = new EntityQueryBuilder(Allocator.Temp).WithAll<global::Tl.Unity.Playback>();
var any = new NativeList<ComponentType>(1, Allocator.Temp);
any.Add(ComponentType.ReadWrite<global::KindGame.DamageEntry>());
builder.WithAny(ref any);
jobs._query = builder.Build(ref state);
any.Dispose();
builder.Dispose();
jobs._PlaybackHandle = state.GetBufferTypeHandle<global::Tl.Unity.Playback>(true);
jobs._ClockHandle = state.GetComponentTypeHandle<global::Tl.Unity.TimelineClock>(true);
jobs._CrossingHandle = state.GetBufferTypeHandle<global::Tl.Unity.PlaybackCrossing>(true);
jobs._ProvenanceHandle = state.GetBufferTypeHandle<global::Tl.Unity.KindEntryProvenance>(false);
jobs._PlayingHandle = state.GetComponentTypeHandle<global::Tl.Unity.TimelinePlaying>(true);
jobs._ParamRowHandle = state.GetComponentTypeHandle<global::Tl.Unity.TimelineParamRow>(true);
jobs._DenseChunkHandle = state.GetComponentTypeHandle<global::Tl.Unity.TimelineDenseChunk>(true);
jobs._EntityHandle = state.GetEntityTypeHandle();
jobs._HealthHandle = state.GetComponentTypeHandle<Vitals_HealthData>(false);
jobs._DamageEntryHandle = state.GetBufferTypeHandle<global::KindGame.DamageEntry>(false);
jobs._DamageActiveHandle = state.GetComponentTypeHandle<global::KindGame.DamageActive>(false);
jobs._DamageEnabledHandle = state.GetComponentTypeHandle<global::KindGame.DamageEnabled>(true);
return jobs;
}
public JobHandle Schedule(ref SystemState state, global::Tl.LibraryView view, global::Tl.Unity.KindIndex index, bool forward, JobHandle dependsOn)
{
var job = Prepare(ref state, view, index, forward, dependsOn);
return Pulses(ref state, index, Away(in job.Pack, index, job.ScheduleParallel(_query, dependsOn)));
}
public JobHandle Away(in global::Tl.Unity.KindPackView pack, global::Tl.Unity.KindIndex index, JobHandle dependsOn) => pack.Away(_away, _PlaybackHandle, _EntityHandle, in index, dependsOn);
public void Tables(global::Tl.Unity.KindIndex index, JobHandle dependsOn)
{
var __id0 = index.KindOf(804387256);
if (index.NeedsPulseValues(__id0)) { dependsOn.Complete(); var __kp0 = default(VitalsChunkJob.KindPulses_0); index.PulseValues<int, VitalsChunkJob.KindPulses_0>(__id0, ref __kp0); }
}
public VitalsChunkJob Prepare(ref SystemState state, global::Tl.LibraryView view, global::Tl.Unity.KindIndex index, bool forward, JobHandle dependsOn)
{
_PlaybackHandle.Update(ref state);
_ClockHandle.Update(ref state);
_CrossingHandle.Update(ref state);
_ProvenanceHandle.Update(ref state);
_PlayingHandle.Update(ref state);
_ParamRowHandle.Update(ref state);
_DenseChunkHandle.Update(ref state);
_EntityHandle.Update(ref state);
_HealthHandle.Update(ref state);
_DamageEntryHandle.Update(ref state);
_DamageActiveHandle.Update(ref state);
_DamageEnabledHandle.Update(ref state);
_Storage.Update(ref state);
var __id0 = index.KindOf(804387256);
Tables(index, dependsOn);
var job = new VitalsChunkJob { View = view, Index = index, Forward = forward, Params = global::Tl.Unity.TimelineParams.Of(_params, index)
, KindSlot_0 = __id0 + 2
, Pack = global::Tl.Unity.KindPackView.Of(in _dense, in index, forward, ((uint)__id0 < 64u ? 1ul << __id0 : 0ul))
, PlaybackHandle = _PlaybackHandle
, ClockHandle = _ClockHandle
, CrossingHandle = _CrossingHandle
, ProvenanceHandle = _ProvenanceHandle
, PlayingHandle = _PlayingHandle
, ParamRowHandle = _ParamRowHandle
, DenseChunkHandle = _DenseChunkHandle
, EntityHandle = _EntityHandle
, HealthHandle = _HealthHandle
, DamageEntryHandle = _DamageEntryHandle
, DamageActiveHandle = _DamageActiveHandle
, DamageEnabledHandle = _DamageEnabledHandle
 };
return job;
}
public JobHandle Pulses(ref SystemState state, global::Tl.Unity.KindIndex index, JobHandle __dep)
{
var __id0 = index.KindOf(804387256);
var __orderVer = state.EntityManager.GetComponentOrderVersion<global::Tl.Unity.Playback>();
__dep = new VitalsPulseJob_0 { Index = index, OrderVersion = __orderVer, Kind_0 = __id0, DamageEnabledHandle = _DamageEnabledHandle, HealthHandle = _HealthHandle }.Schedule(index.ThreadCount, 1, __dep);
__dep = new VitalsFinishJob { Index = index, OrderVersion = __orderVer, Storage = _Storage, ProvenanceHandle = _ProvenanceHandle, Kind_0 = __id0, DamageEntryHandle = _DamageEntryHandle, DamageActiveHandle = _DamageActiveHandle, DamageEnabledHandle = _DamageEnabledHandle, HealthHandle = _HealthHandle }.Schedule(__dep);
return __dep;
}
}
}
}
