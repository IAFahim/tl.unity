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
[ReadOnly] public BufferTypeHandle<global::Tl.Unity.KindEntryProvenance> ProvenanceHandle;
public BufferTypeHandle<global::KindGame.StatChangeEntry> Entry;
public int Kind, Owner;
internal static void Run(EntityManager manager, global::Tl.Unity.KindIndex index, ulong kinds, global::Tl.ParamRows parameters)
{
var kind = index.KindOf(-1931731205);
if (kind < 0 || (kinds >> kind & 1) == 0) return;
var owner = 0;
using var builder = new EntityQueryBuilder(Allocator.Temp).WithAllRW<global::KindGame.StatChangeEntry>().WithOptions(EntityQueryOptions.IncludeDisabledEntities | EntityQueryOptions.IgnoreComponentEnabledState);
using var query = builder.Build(manager);
if (query.IsEmptyIgnoreFilter) return;
var job = new TlPendingPulseJob_Tl_Unity_Kinds_0 { Index = index, Params = parameters, Kind = kind, Owner = owner,
ParamRowHandle = manager.GetComponentTypeHandle<global::Tl.Unity.TimelineParamRow>(true),
ProvenanceHandle = manager.GetBufferTypeHandle<global::Tl.Unity.KindEntryProvenance>(true),
Entry = manager.GetBufferTypeHandle<global::KindGame.StatChangeEntry>(false),
};
job.Run(query);
}
public void Execute(in ArchetypeChunk chunk, int unfilteredChunkIndex, bool useEnabledMask, in global::Unity.Burst.Intrinsics.v128 chunkEnabledMask)
{
var read = chunk.GetBufferAccessorRO(ref Entry);
var write = default(BufferAccessor<global::KindGame.StatChangeEntry>);
var provenance = chunk.Has(ref ProvenanceHandle) ? chunk.GetBufferAccessor(ref ProvenanceHandle) : default;
const global::Tl.KindEntryFlags flags = global::Tl.KindEntryFlags.Pulse | global::Tl.KindEntryFlags.Ready | global::Tl.KindEntryFlags.Span;
for (var __row = 0; __row < read.Length; __row++)
{
var entries = read[__row];
if (entries.Length == 0) continue;
var __side = new global::Tl.Unity.KindEntrySides(provenance.Length == 0 ? default : provenance[__row], Kind);
var data = (global::KindGame.StatChangeEntry*)entries.GetUnsafeReadOnlyPtr();
for (var __j = 0; __j < entries.Length; __j++)
{
var __en = (global::Tl.KindEntry*)(data + __j);
if (__en->Timeline == 0 || __en->Timeline > Index.TimelineCount || __en->Owner != Owner || (__en->Flags & flags) != global::Tl.KindEntryFlags.Pulse) continue;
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
byte* __first0 = __row0 + sizeof(global::KindGame.StatTrack);
byte* __second0 = __def->FactorSpan == 0 ? null : __first0 + sizeof(global::KindGame.StatClip);
float __blend0 = __def->FactorSpan == 0 ? 0f : (__def->FactorSpan <= 1 ? 0.5f : (__tick - __def->FactorStart) / (float)(__def->FactorSpan - 1));
ushort __len0 = (ushort)(__def->WindowEnd - __def->WindowStart);
ushort __within0 = (ushort)(__tick - __def->WindowStart);
sbyte __dir0 = __backward ? (sbyte)-1 : (sbyte)1;
global::KindGame.StatClip __pf0, __ps0;
if ((__def->FirstBind | __def->SecondBind) != 0 && Params.Header != null) { var __pe0 = global::Tl.Unity.TimelineParamRow.Of(in chunk, ref ParamRowHandle, __row); __first0 = Params.Copy(__first0, (byte*)&__pf0, sizeof(global::KindGame.StatClip), __tl->Binds, __def->FirstBind, __pe0); if (__second0 != null) __second0 = Params.Copy(__second0, (byte*)&__ps0, sizeof(global::KindGame.StatClip), __tl->Binds, __def->SecondBind, __pe0); }
global::TlUnityGenerated.TlUnityFrames.Frame_0_0(__row0, __first0, __second0, __blend0, __tick, __len0, __within0, (ushort)__def->TrackIndex, (ushort)__tl->Duration, __dir0, __kflags, out var __t0, out var __cc0, out var __f0);
__v = global::KindGame.ChangeStat.Start(in __f0);
__ok = true;
break;
}
case 1:
{
byte* __mptr2 = Index.MarkerOf(__en->Timeline, __en->Step);
if (__mptr2 == null) break;
global::KindGame.StepMarker __m2 = *(global::KindGame.StepMarker*)__mptr2;
var __mf2 = new global::Tl.MarkerFrame<global::KindGame.StepMarker>(in __m2, __tick, 0, __kflags);
__v = global::KindGame.Steps.OnStep(in __mf2);
__ok = true;
break;
}
}
if (!__ok) continue;
if (write.Length == 0) write = chunk.GetBufferAccessor(ref Entry);
var entry = (global::Tl.KindEntry*)((global::KindGame.StatChangeEntry*)write[__row].GetUnsafePtr() + __j);
*(int*)((byte*)entry + Index.ValueOffset(Kind)) = __v;
entry->Flags |= global::Tl.KindEntryFlags.Ready;
}
}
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
public BufferTypeHandle<global::KindGame.DamageEntry> Entry;
public int Kind, Owner;
internal static void Run(EntityManager manager, global::Tl.Unity.KindIndex index, ulong kinds, global::Tl.ParamRows parameters)
{
var kind = index.KindOf(804387256);
if (kind < 0 || (kinds >> kind & 1) == 0) return;
var owner = 0;
using var builder = new EntityQueryBuilder(Allocator.Temp).WithAllRW<global::KindGame.DamageEntry>().WithOptions(EntityQueryOptions.IncludeDisabledEntities | EntityQueryOptions.IgnoreComponentEnabledState);
using var query = builder.Build(manager);
if (query.IsEmptyIgnoreFilter) return;
var job = new TlPendingPulseJob_Tl_Unity_Kinds_1 { Index = index, Params = parameters, Kind = kind, Owner = owner,
ParamRowHandle = manager.GetComponentTypeHandle<global::Tl.Unity.TimelineParamRow>(true),
ProvenanceHandle = manager.GetBufferTypeHandle<global::Tl.Unity.KindEntryProvenance>(true),
Entry = manager.GetBufferTypeHandle<global::KindGame.DamageEntry>(false),
};
job.Run(query);
}
public void Execute(in ArchetypeChunk chunk, int unfilteredChunkIndex, bool useEnabledMask, in global::Unity.Burst.Intrinsics.v128 chunkEnabledMask)
{
var read = chunk.GetBufferAccessorRO(ref Entry);
var write = default(BufferAccessor<global::KindGame.DamageEntry>);
var provenance = chunk.Has(ref ProvenanceHandle) ? chunk.GetBufferAccessor(ref ProvenanceHandle) : default;
const global::Tl.KindEntryFlags flags = global::Tl.KindEntryFlags.Pulse | global::Tl.KindEntryFlags.Ready | global::Tl.KindEntryFlags.Span;
for (var __row = 0; __row < read.Length; __row++)
{
var entries = read[__row];
if (entries.Length == 0) continue;
var __side = new global::Tl.Unity.KindEntrySides(provenance.Length == 0 ? default : provenance[__row], Kind);
var data = (global::KindGame.DamageEntry*)entries.GetUnsafeReadOnlyPtr();
for (var __j = 0; __j < entries.Length; __j++)
{
var __en = (global::Tl.KindEntry*)(data + __j);
if (__en->Timeline == 0 || __en->Timeline > Index.TimelineCount || __en->Owner != Owner || (__en->Flags & flags) != global::Tl.KindEntryFlags.Pulse) continue;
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
var entry = (global::Tl.KindEntry*)((global::KindGame.DamageEntry*)write[__row].GetUnsafePtr() + __j);
*(int*)((byte*)entry + Index.ValueOffset(Kind)) = __v;
entry->Flags |= global::Tl.KindEntryFlags.Ready;
}
}
}
}
}
namespace TlUnityGenerated
{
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
