using Unity.Burst;
using Unity.Collections;
using Unity.Entities;
namespace KindGame
{
[BurstCompile(FloatMode = FloatMode.Strict, FloatPrecision = FloatPrecision.Standard)]
internal unsafe struct TlPendingPulseJob_Tl_Unity_Kinds_0 : IJobChunk
{
[global::Unity.Collections.LowLevel.Unsafe.NativeDisableUnsafePtrRestriction] public global::Tl.Unity.KindIndex Index;
[global::Unity.Collections.LowLevel.Unsafe.NativeDisableUnsafePtrRestriction] public global::Tl.ParamRows Params;
[ReadOnly] public ComponentTypeHandle<global::Tl.Unity.TimelineParamRow> ParamRowHandle;
public BufferTypeHandle<global::Tl.Unity.KindEntryProvenance> ProvenanceHandle;
[ReadOnly] public ComponentTypeHandle<global::KindGame.StatChangeActive> Active;
public BufferTypeHandle<global::KindGame.StatChangeEntry> Entry;
public int Kind, Owner;
internal static void Run(EntityManager manager, global::Tl.Unity.KindIndex index, ulong kinds, global::Tl.ParamRows parameters)
{
var kind = index.KindOf(-1931731205);
if (kind < 0 || (kinds >> kind & 1) == 0) return;
var owner = 0;
using var builder = new EntityQueryBuilder(Allocator.Temp).WithAllRW<global::KindGame.StatChangeEntry>().WithAll<global::KindGame.StatChangeActive>().WithOptions(EntityQueryOptions.IncludeDisabledEntities | EntityQueryOptions.IgnoreComponentEnabledState);
using var query = builder.Build(manager);
if (query.IsEmptyIgnoreFilter) return;
var job = new TlPendingPulseJob_Tl_Unity_Kinds_0 { Index = index, Params = parameters, Kind = kind, Owner = owner,
ParamRowHandle = manager.GetComponentTypeHandle<global::Tl.Unity.TimelineParamRow>(true),
ProvenanceHandle = manager.GetBufferTypeHandle<global::Tl.Unity.KindEntryProvenance>(false),
Active = manager.GetComponentTypeHandle<global::KindGame.StatChangeActive>(true),
Entry = manager.GetBufferTypeHandle<global::KindGame.StatChangeEntry>(false),
};
job.Run(query);
}
public void Execute(in ArchetypeChunk chunk, int unfilteredChunkIndex, bool useEnabledMask, in global::Unity.Burst.Intrinsics.v128 chunkEnabledMask)
{
var active = chunk.GetEnableableBits(ref Active);
var count = chunk.Count;
var low = active.ULong0 & (count >= 64 ? ~0ul : (1ul << count) - 1);
var high = active.ULong1 & (count <= 64 ? 0ul : count >= 128 ? ~0ul : (1ul << (count - 64)) - 1);
if ((low | high) == 0) return;
var read = chunk.GetBufferAccessorRO(ref Entry);
var write = default(BufferAccessor<global::KindGame.StatChangeEntry>);
var savedFrames = default(BufferAccessor<global::Tl.Unity.KindEntryProvenance>);
var stride = sizeof(global::KindGame.StatChangeEntry);
for (var word = 0; word < 2; word++)
for (var bits = word == 0 ? low : high; bits != 0; bits &= bits - 1)
{
var __row = (word << 6) + (int)global::Unity.Mathematics.math.tzcnt(bits);
var entries = read[__row];
var data = (byte*)entries.GetUnsafeReadOnlyPtr();
var first = 0;
while (first < entries.Length && !IsUnevaluated((global::Tl.KindEntry*)(data + (long)first * stride))) first++;
if (first == entries.Length) continue;
if (savedFrames.Length == 0) savedFrames = chunk.GetBufferAccessor(ref ProvenanceHandle);
var __frameSides = savedFrames[__row];
var __side = new global::Tl.Unity.KindEntrySides(__frameSides, Kind);
var __kid = Kind;
for (var __j = first; __j < entries.Length; __j++)
{
var __en = (global::Tl.KindEntry*)(data + (long)__j * stride);
if (!IsUnevaluated(__en)) continue;
var __prov = __side.Read(__j, __en, Index.FiringOffset(Kind));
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
var __word = 0;
var __def = Index.StepInWindow(__en->Timeline, __en->Step, __tick);
if (__def == null) break;
byte* __row0 = (byte*)__def->FrameRow;
byte* __first0 = __row0 + sizeof(global::KindGame.StatTrack);
byte* __second0 = __def->FactorSpan == 0 ? null : __first0 + sizeof(global::KindGame.StatClip);
float __blend0 = __def->FactorSpan == 0 ? 0f : (__def->FactorSpan <= 1 ? 0.5f : (__tick - __def->FactorStart) / (float)(__def->FactorSpan - 1));
ushort __len0 = (ushort)(__def->WindowEnd - __def->WindowStart);
ushort __within0 = (ushort)(__tick - __def->WindowStart);
sbyte __dir0 = __backward ? (sbyte)-1 : (sbyte)1;
global::KindGame.StatClip __pf0, __ps0;
if ((__def->FirstBind | __def->SecondBind) != 0 && Params.Header != null) { var __pe0 = global::Tl.Unity.TimelineParamRow.Of(in chunk, ref ParamRowHandle, __row); __first0 = Params.Copy(__first0, (byte*)&__pf0, sizeof(global::KindGame.StatClip), __tl->Binds, __def->FirstBind, __pe0); if (__second0 != null) __second0 = Params.Copy(__second0, (byte*)&__ps0, sizeof(global::KindGame.StatClip), __tl->Binds, __def->SecondBind, __pe0); }
global::TlUnityGenerated.TlUnityFrames.Frame_0_0(__row0, __first0, __second0, __blend0, __tick, __len0, __within0, (ushort)__def->TrackIndex, (ushort)__tl->Duration, __dir0, __kflags, out var __t0, out var __cc0, out var __f0);
global::TlUnityGenerated.TlPendingPulseFrames_Tl_Unity_Kinds.Save(__frameSides, __kid, __j, ref __word, __f0);
__ok = true;
break;
}
case 1:
{
var __word = 0;
byte* __mptr2 = Index.MarkerOf(__en->Timeline, __en->Step);
if (__mptr2 == null) break;
global::KindGame.StepMarker __m2 = *(global::KindGame.StepMarker*)__mptr2;
var __mf2 = new global::Tl.MarkerFrame<global::KindGame.StepMarker>(in __m2, __tick, 0, __kflags);
global::TlUnityGenerated.TlPendingPulseFrames_Tl_Unity_Kinds.Save(__frameSides, __kid, __j, ref __word, __mf2);
__ok = true;
break;
}
}
if (!__ok) continue;
if (write.Length == 0) write = chunk.GetBufferAccessor(ref Entry);
var entry = (global::Tl.KindEntry*)((byte*)write[__row].GetUnsafePtr() + (long)__j * stride);
entry->Flags |= global::TlUnityGenerated.TlPendingPulseFrames_Tl_Unity_Kinds.Captured;
}
}
}
bool IsUnevaluated(global::Tl.KindEntry* entry)
{
const global::Tl.KindEntryFlags flags = global::Tl.KindEntryFlags.Pulse | global::Tl.KindEntryFlags.Ready | global::Tl.KindEntryFlags.Span | global::TlUnityGenerated.TlPendingPulseFrames_Tl_Unity_Kinds.Captured;
return entry->Timeline != 0 && entry->Timeline <= Index.TimelineCount && entry->Owner == Owner && (entry->Flags & flags) == global::Tl.KindEntryFlags.Pulse;
}
}
}
namespace KindGame
{
[BurstCompile(FloatMode = FloatMode.Strict, FloatPrecision = FloatPrecision.Standard)]
internal unsafe struct TlPendingPulseJob_Tl_Unity_Kinds_1 : IJobChunk
{
[global::Unity.Collections.LowLevel.Unsafe.NativeDisableUnsafePtrRestriction] public global::Tl.Unity.KindIndex Index;
[global::Unity.Collections.LowLevel.Unsafe.NativeDisableUnsafePtrRestriction] public global::Tl.ParamRows Params;
[ReadOnly] public ComponentTypeHandle<global::Tl.Unity.TimelineParamRow> ParamRowHandle;
[ReadOnly] public BufferTypeHandle<global::Tl.Unity.KindEntryProvenance> ProvenanceHandle;
[ReadOnly] public ComponentTypeHandle<global::KindGame.DamageActive> Active;
public BufferTypeHandle<global::KindGame.DamageEntry> Entry;
public int Kind, Owner;
internal static void Run(EntityManager manager, global::Tl.Unity.KindIndex index, ulong kinds, global::Tl.ParamRows parameters)
{
var kind = index.KindOf(804387256);
if (kind < 0 || (kinds >> kind & 1) == 0) return;
var owner = 0;
using var builder = new EntityQueryBuilder(Allocator.Temp).WithAllRW<global::KindGame.DamageEntry>().WithAll<global::KindGame.DamageActive>().WithOptions(EntityQueryOptions.IncludeDisabledEntities | EntityQueryOptions.IgnoreComponentEnabledState);
using var query = builder.Build(manager);
if (query.IsEmptyIgnoreFilter) return;
var job = new TlPendingPulseJob_Tl_Unity_Kinds_1 { Index = index, Params = parameters, Kind = kind, Owner = owner,
ParamRowHandle = manager.GetComponentTypeHandle<global::Tl.Unity.TimelineParamRow>(true),
ProvenanceHandle = manager.GetBufferTypeHandle<global::Tl.Unity.KindEntryProvenance>(true),
Active = manager.GetComponentTypeHandle<global::KindGame.DamageActive>(true),
Entry = manager.GetBufferTypeHandle<global::KindGame.DamageEntry>(false),
};
job.Run(query);
}
public void Execute(in ArchetypeChunk chunk, int unfilteredChunkIndex, bool useEnabledMask, in global::Unity.Burst.Intrinsics.v128 chunkEnabledMask)
{
var active = chunk.GetEnableableBits(ref Active);
var count = chunk.Count;
var low = active.ULong0 & (count >= 64 ? ~0ul : (1ul << count) - 1);
var high = active.ULong1 & (count <= 64 ? 0ul : count >= 128 ? ~0ul : (1ul << (count - 64)) - 1);
if ((low | high) == 0) return;
var read = chunk.GetBufferAccessorRO(ref Entry);
var write = default(BufferAccessor<global::KindGame.DamageEntry>);
var provenance = chunk.Has(ref ProvenanceHandle) ? chunk.GetBufferAccessorRO(ref ProvenanceHandle) : default;
var stride = sizeof(global::KindGame.DamageEntry);
for (var word = 0; word < 2; word++)
for (var bits = word == 0 ? low : high; bits != 0; bits &= bits - 1)
{
var __row = (word << 6) + (int)global::Unity.Mathematics.math.tzcnt(bits);
var entries = read[__row];
var data = (byte*)entries.GetUnsafeReadOnlyPtr();
var first = 0;
while (first < entries.Length && !IsUnevaluated((global::Tl.KindEntry*)(data + (long)first * stride))) first++;
if (first == entries.Length) continue;
var __side = new global::Tl.Unity.KindEntrySides(provenance.Length == 0 ? default : provenance[__row], Kind);
for (var __j = first; __j < entries.Length; __j++)
{
var __en = (global::Tl.KindEntry*)(data + (long)__j * stride);
if (!IsUnevaluated(__en)) continue;
var __prov = __side.Read(__j, __en, Index.FiringOffset(Kind));
var __tl = Index.Timelines + (__en->Timeline - 1);
var __tick = __prov.Tick;
var __backward = __prov.Direction < 0;
var __kflags = (__backward ? global::Tl.FrameFlags.Reverse : global::Tl.FrameFlags.None)
| ((__en->Flags & global::Tl.KindEntryFlags.Synthetic) != 0 ? global::Tl.FrameFlags.Synthetic : global::Tl.FrameFlags.None)
| ((__en->Flags & global::Tl.KindEntryFlags.Interrupted) != 0 ? global::Tl.FrameFlags.Interrupted : global::Tl.FrameFlags.None);
if (__tick == 0) __kflags |= global::Tl.FrameFlags.TimelineStart;
if (__tick == (ushort)(__tl->Duration - 1)) __kflags |= global::Tl.FrameFlags.TimelineEnd;
int __v = default;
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
if (write.Length == 0) write = chunk.GetBufferAccessor(ref Entry);
var entry = (global::Tl.KindEntry*)((byte*)write[__row].GetUnsafePtr() + (long)__j * stride);
*(int*)((byte*)entry + Index.ValueOffset(Kind)) = __v;
entry->Flags |= global::Tl.KindEntryFlags.Ready;
}
}
}
bool IsUnevaluated(global::Tl.KindEntry* entry)
{
const global::Tl.KindEntryFlags flags = global::Tl.KindEntryFlags.Pulse | global::Tl.KindEntryFlags.Ready | global::Tl.KindEntryFlags.Span;
return entry->Timeline != 0 && entry->Timeline <= Index.TimelineCount && entry->Owner == Owner && (entry->Flags & flags) == global::Tl.KindEntryFlags.Pulse;
}
}
}
namespace TlUnityGenerated
{
internal static unsafe class TlPendingPulseFrames_Tl_Unity_Kinds
{
internal const global::Tl.KindEntryFlags Captured = (global::Tl.KindEntryFlags)128;
internal static void Save<T>(DynamicBuffer<global::Tl.Unity.KindEntryProvenance> sides, int kind, int entry, ref int word, T value) where T : unmanaged
{
if (sides.Length == 0) sides.Add(new global::Tl.Unity.KindEntryProvenance { Kind = -1 });
for (var offset = 0; offset < sizeof(T); offset += sizeof(ulong))
{
var part = new global::Tl.Unity.KindEntryProvenance { Kind = (++word << 6) | kind, Index = entry };
global::Unity.Collections.LowLevel.Unsafe.UnsafeUtility.MemCpy(&part.DeferredKinds, (byte*)&value + offset, global::System.Math.Min(sizeof(ulong), sizeof(T) - offset));
sides.Add(part);
}
}
internal static T Read<T>(DynamicBuffer<global::Tl.Unity.KindEntryProvenance> sides, int kind, int entry, ref int word) where T : unmanaged
{
var value = default(T);
var words = (sizeof(T) + sizeof(ulong) - 1) / sizeof(ulong);
var first = word + 1;
word += words;
for (var i = sides.Length - 1; i > 0 && words != 0; i--)
{
var part = sides[i];
var partWord = part.Kind >> 6;
if (part.Index != entry || (part.Kind & 63) != kind || partWord < first || partWord > word) continue;
var offset = (partWord - first) * sizeof(ulong);
global::Unity.Collections.LowLevel.Unsafe.UnsafeUtility.MemCpy((byte*)&value + offset, &part.DeferredKinds, global::System.Math.Min(sizeof(ulong), sizeof(T) - offset));
words--;
}
return value;
}
}
public sealed partial class TlUnityModule_Tl_Unity_Kinds
{
[global::UnityEngine.Scripting.Preserve]
internal static void MaterializePendingPulses(EntityManager manager, global::Tl.Unity.KindIndex index, ulong kinds, global::Tl.ParamRows parameters)
{
global::KindGame.TlPendingPulseJob_Tl_Unity_Kinds_0.Run(manager, index, kinds, parameters);
global::KindGame.TlPendingPulseJob_Tl_Unity_Kinds_1.Run(manager, index, kinds, parameters);
}
}
}
