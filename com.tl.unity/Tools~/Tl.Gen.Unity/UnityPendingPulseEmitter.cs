using System.Text;
using Tl.Gen.CSharp.Model;

namespace Tl.Gen.Unity
{
    internal static partial class UnityKindJobEmitter
    {
        static string PulseFrames(string id) => "global::TlUnityGenerated.TlPendingPulseFrames_" + id;

        static bool NeedsLiveFeeder(Shape shape, FeederDecl feeder, bool owned = true)
            => BindsContext(shape, feeder.Method.Params) || owned && feeder.Trigger != FeederTrigger.Span &&
                feeder.Method.Params.Any(p => p.Kind is ConsumerParamKind.Column or ConsumerParamKind.ColumnReadOnly);

        static bool CapturesPulseFrames(Shape shape, List<(int consumer, FeederDecl feeder)> feeders, bool owned = true)
            => feeders.Any(item => item.feeder.Trigger != FeederTrigger.Span && NeedsLiveFeeder(shape, item.feeder, owned));

        internal static string EmitPendingPulses(string id, int key,
            List<(UnitySystemModel model, SystemAssignment assignment, int index, List<UnityKindInfo> kinds)> models)
        {
            var writer = new StringBuilder();
            W(writer, "using Unity.Burst;");
            W(writer, "using Unity.Collections;");
            W(writer, "using Unity.Entities;");
            var calls = new List<string>();
            var savesFrames = false;
            foreach (var (model, assignment, index, kinds) in models)
            {
                var ns = model.Namespace.StartsWith("global::", StringComparison.Ordinal) ? model.Namespace.Substring(8) : model.Namespace;
                W(writer, "namespace " + ns);
                W(writer, "{");
                foreach (var kind in kinds)
                {
                    if (!kind.Pulses) continue;
                    var feeders = kind.Foreign ? FeedersOf(assignment, kind.Key) : FeedersOf(assignment, kind.Decl);
                    if (!feeders.Any(item => item.feeder.Trigger != FeederTrigger.Span)) continue;
                    var name = "TlPendingPulseJob_" + id + "_" + calls.Count;
                    calls.Add("global::" + ns + "." + name + ".Run(manager, index, kinds, parameters);");
                    var shape = FeedShapeOf(model, assignment, new[] { kind }, true);
                    var archive = CapturesPulseFrames(shape, feeders, !kind.Foreign) ? PulseFrames(id) : "";
                    savesFrames |= archive.Length != 0;
                    EmitPendingPulseJob(writer, model, assignment, index, kind, feeders, shape, name, key, archive);
                }
                W(writer, "}");
            }
            if (calls.Count == 0) return "";
            W(writer, "namespace TlUnityGenerated");
            W(writer, "{");
            if (savesFrames) EmitPulseFrames(writer, id);
            W(writer, "public sealed partial class TlUnityModule_" + id);
            W(writer, "{");
            W(writer, "[global::UnityEngine.Scripting.Preserve]");
            W(writer, "internal static void MaterializePendingPulses(EntityManager manager, global::Tl.Unity.KindIndex index, ulong kinds, global::Tl.ParamRows parameters)");
            W(writer, "{");
            foreach (var call in calls) W(writer, call);
            W(writer, "}");
            W(writer, "}");
            W(writer, "}");
            return writer.ToString();
        }

        static void EmitPendingPulseJob(StringBuilder writer, UnitySystemModel model, SystemAssignment assignment, int assignmentIndex,
            UnityKindInfo kind, List<(int consumer, FeederDecl feeder)> feeders, Shape shape, string name, int key, string archive)
        {
            var savesFrames = archive.Length != 0;
            var columns = new List<(int Index, UnityColumn Column, bool ReadOnly)>();
            if (!savesFrames)
                for (var c = 0; c < shape.Columns.Count; c++)
                {
                    if (!shape.UsedColumns[c]) continue;
                    var writable = feeders.Any(item => item.feeder.Trigger != FeederTrigger.Span && item.feeder.Method.Params.Any(parameter =>
                        parameter.Kind == ConsumerParamKind.Column && ColumnOf(shape, parameter.TypeName, true) == c));
                    columns.Add((c, shape.Columns[c], !writable));
                }
            var value = kind.Decl.ValueTypeName;
            W(writer, "[BurstCompile(FloatMode = FloatMode.Strict, FloatPrecision = FloatPrecision.Standard)]");
            W(writer, "internal unsafe struct " + name + " : IJobChunk");
            W(writer, "{");
            W(writer, "[global::Unity.Collections.LowLevel.Unsafe.NativeDisableUnsafePtrRestriction] public global::Tl.Unity.KindIndex Index;");
            W(writer, "[global::Unity.Collections.LowLevel.Unsafe.NativeDisableUnsafePtrRestriction] public global::Tl.ParamRows Params;");
            W(writer, "[ReadOnly] public ComponentTypeHandle<global::Tl.Unity.TimelineParamRow> ParamRowHandle;");
            W(writer, (savesFrames ? "" : "[ReadOnly] ") + "public BufferTypeHandle<global::Tl.Unity.KindEntryProvenance> ProvenanceHandle;");
            W(writer, "[ReadOnly] public ComponentTypeHandle<" + kind.Active + "> Active;");
            W(writer, "public BufferTypeHandle<" + kind.Entry + "> Entry;");
            W(writer, "public int Kind, Owner;");
            foreach (var (c, column, readOnly) in columns)
            {
                var access = readOnly ? "[ReadOnly] " : "";
                W(writer, access + "public ComponentTypeHandle<" + PublicColumnType(model, column) + "> Column" + c + ";");
                if (HasWrapperFallback(model, column))
                    W(writer, access + "public ComponentTypeHandle<" + column.ElementTypeName + "> Column" + c + "Direct;");
            }
            W(writer, "internal static void Run(EntityManager manager, global::Tl.Unity.KindIndex index, ulong kinds, global::Tl.ParamRows parameters)");
            W(writer, "{");
            W(writer, "var kind = index.KindOf(" + kind.Id + ");");
            W(writer, "if (kind < 0 || (kinds >> kind & 1) == 0) return;");
            W(writer, "var owner = " + (kind.Foreign ? "index.OwnerOf(" + kind.Id + ", " + key + ")" : "0") + ";");
            if (kind.Foreign) W(writer, "if (owner < 0) return;");
            W(writer, "using var builder = new EntityQueryBuilder(Allocator.Temp).WithAllRW<" + kind.Entry + ">().WithAll<" + kind.Active + ">().WithOptions(EntityQueryOptions.IncludeDisabledEntities | EntityQueryOptions.IgnoreComponentEnabledState);");
            foreach (var (_, column, readOnly) in columns)
                if (!HasWrapperFallback(model, column))
                    W(writer, "builder.WithAll" + (readOnly ? "" : "RW") + "<" + ComponentName(model, column) + ">();");
            W(writer, "using var query = builder.Build(manager);");
            W(writer, "if (query.IsEmptyIgnoreFilter) return;");
            W(writer, "var job = new " + name + " { Index = index, Params = parameters, Kind = kind, Owner = owner,");
            W(writer, "ParamRowHandle = manager.GetComponentTypeHandle<global::Tl.Unity.TimelineParamRow>(true),");
            W(writer, "ProvenanceHandle = manager.GetBufferTypeHandle<global::Tl.Unity.KindEntryProvenance>(" + (savesFrames ? "false" : "true") + "),");
            W(writer, "Active = manager.GetComponentTypeHandle<" + kind.Active + ">(true),");
            W(writer, "Entry = manager.GetBufferTypeHandle<" + kind.Entry + ">(false),");
            foreach (var (c, column, readOnly) in columns)
            {
                var access = readOnly ? "true" : "false";
                W(writer, "Column" + c + " = manager.GetComponentTypeHandle<" + PublicColumnType(model, column) + ">(" + access + "),");
                if (HasWrapperFallback(model, column))
                    W(writer, "Column" + c + "Direct = manager.GetComponentTypeHandle<" + column.ElementTypeName + ">(" + access + "),");
            }
            W(writer, "};");
            W(writer, "job.Run(query);");
            W(writer, "}");
            W(writer, "public void Execute(in ArchetypeChunk chunk, int unfilteredChunkIndex, bool useEnabledMask, in global::Unity.Burst.Intrinsics.v128 chunkEnabledMask)");
            W(writer, "{");
            W(writer, "var active = chunk.GetEnableableBits(ref Active);");
            W(writer, "var count = chunk.Count;");
            W(writer, "var low = active.ULong0 & (count >= 64 ? ~0ul : (1ul << count) - 1);");
            W(writer, "var high = active.ULong1 & (count <= 64 ? 0ul : count >= 128 ? ~0ul : (1ul << (count - 64)) - 1);");
            W(writer, "if ((low | high) == 0) return;");
            foreach (var (c, column, _) in columns)
                if (HasWrapperFallback(model, column))
                    W(writer, "if (!chunk.Has(ref Column" + c + ") && !chunk.Has(ref Column" + c + "Direct)) return;");
            W(writer, "var read = chunk.GetBufferAccessorRO(ref Entry);");
            W(writer, "var write = default(BufferAccessor<" + kind.Entry + ">);");
            if (savesFrames) W(writer, "var savedFrames = default(BufferAccessor<global::Tl.Unity.KindEntryProvenance>);");
            else W(writer, "var provenance = chunk.Has(ref ProvenanceHandle) ? chunk.GetBufferAccessorRO(ref ProvenanceHandle) : default;");
            W(writer, "var stride = sizeof(" + kind.Entry + ");");
            foreach (var (c, column, _) in columns)
                W(writer, column.ElementTypeName + "* __c" + c + " = null;");
            W(writer, "for (var word = 0; word < 2; word++)");
            W(writer, "for (var bits = word == 0 ? low : high; bits != 0; bits &= bits - 1)");
            W(writer, "{");
            W(writer, "var __row = (word << 6) + (int)global::Unity.Mathematics.math.tzcnt(bits);");
            W(writer, "var entries = read[__row];");
            W(writer, "var data = (byte*)entries.GetUnsafeReadOnlyPtr();");
            W(writer, "var first = 0;");
            W(writer, "while (first < entries.Length && !IsUnevaluated((global::Tl.KindEntry*)(data + (long)first * stride))) first++;");
            W(writer, "if (first == entries.Length) continue;");
            if (columns.Count != 0)
            {
                W(writer, "if (__c" + columns[0].Index + " == null)");
                W(writer, "{");
                foreach (var (c, column, readOnly) in columns)
                {
                    var pointer = "(" + column.ElementTypeName + "*)chunk.GetRequiredComponentDataPtr" + (readOnly ? "RO" : "RW");
                    var direct = pointer + "(ref Column" + c + ")";
                    if (HasWrapperFallback(model, column))
                        direct = "chunk.Has(ref Column" + c + ") ? " + direct + " : " + pointer + "(ref Column" + c + "Direct)";
                    W(writer, "__c" + c + " = " + direct + ";");
                }
                W(writer, "}");
            }
            if (savesFrames)
            {
                W(writer, "if (savedFrames.Length == 0) savedFrames = chunk.GetBufferAccessor(ref ProvenanceHandle);");
                W(writer, "var __frameSides = savedFrames[__row];");
                W(writer, "var __side = new global::Tl.Unity.KindEntrySides(__frameSides, Kind);");
                W(writer, "var __kid = Kind;");
            }
            else W(writer, "var __side = new global::Tl.Unity.KindEntrySides(provenance.Length == 0 ? default : provenance[__row], Kind);");
            W(writer, "for (var __j = first; __j < entries.Length; __j++)");
            W(writer, "{");
            W(writer, "var __en = (global::Tl.KindEntry*)(data + (long)__j * stride);");
            W(writer, "if (!IsUnevaluated(__en)) continue;");
            EmitEntryFrame(writer, "Index.FiringOffset(Kind)");
            if (!savesFrames) W(writer, value + " __v = default;");
            W(writer, "var __ok = false;");
            EmitCases(writer, shape, assignment, assignmentIndex, feeders, "__en->Feeder", false, pulsesOnly: true, frameArchive: archive, saveFrame: savesFrames);
            W(writer, "if (write.Length == 0) write = chunk.GetBufferAccessor(ref Entry);");
            W(writer, "var entry = (global::Tl.KindEntry*)((byte*)write[__row].GetUnsafePtr() + (long)__j * stride);");
            if (!savesFrames)
                W(writer, "*(" + value + "*)((byte*)entry + Index.ValueOffset(Kind)) = __v;");
            W(writer, "entry->Flags |= " + (savesFrames ? archive + ".Captured" : "global::Tl.KindEntryFlags.Ready") + ";");
            W(writer, "}");
            W(writer, "}");
            W(writer, "}");
            W(writer, "bool IsUnevaluated(global::Tl.KindEntry* entry)");
            W(writer, "{");
            W(writer, "const global::Tl.KindEntryFlags flags = global::Tl.KindEntryFlags.Pulse | global::Tl.KindEntryFlags.Ready | global::Tl.KindEntryFlags.Span" +
                (savesFrames ? " | " + archive + ".Captured" : "") + ";");
            W(writer, "return entry->Timeline != 0 && entry->Timeline <= Index.TimelineCount && entry->Owner == Owner && (entry->Flags & flags) == global::Tl.KindEntryFlags.Pulse;");
            W(writer, "}");
            W(writer, "}");
        }

        static void EmitPulseFrames(StringBuilder writer, string id)
        {
            W(writer, "internal static unsafe class TlPendingPulseFrames_" + id);
            W(writer, "{");
            W(writer, "internal const global::Tl.KindEntryFlags Captured = (global::Tl.KindEntryFlags)128;");
            W(writer, "internal static void Save<T>(DynamicBuffer<global::Tl.Unity.KindEntryProvenance> sides, int kind, int entry, ref int word, T value) where T : unmanaged");
            W(writer, "{");
            W(writer, "if (sides.Length == 0) sides.Add(new global::Tl.Unity.KindEntryProvenance { Kind = -1 });");
            W(writer, "for (var offset = 0; offset < sizeof(T); offset += sizeof(ulong))");
            W(writer, "{");
            W(writer, "var part = new global::Tl.Unity.KindEntryProvenance { Kind = (++word << 6) | kind, Index = entry };");
            W(writer, "global::Unity.Collections.LowLevel.Unsafe.UnsafeUtility.MemCpy(&part.DeferredKinds, (byte*)&value + offset, global::System.Math.Min(sizeof(ulong), sizeof(T) - offset));");
            W(writer, "sides.Add(part);");
            W(writer, "}");
            W(writer, "}");
            W(writer, "internal static T Read<T>(DynamicBuffer<global::Tl.Unity.KindEntryProvenance> sides, int kind, int entry, ref int word) where T : unmanaged");
            W(writer, "{");
            W(writer, "var value = default(T);");
            W(writer, "var words = (sizeof(T) + sizeof(ulong) - 1) / sizeof(ulong);");
            W(writer, "var first = word + 1;");
            W(writer, "word += words;");
            W(writer, "for (var i = sides.Length - 1; i > 0 && words != 0; i--)");
            W(writer, "{");
            W(writer, "var part = sides[i];");
            W(writer, "var partWord = part.Kind >> 6;");
            W(writer, "if (part.Index != entry || (part.Kind & 63) != kind || partWord < first || partWord > word) continue;");
            W(writer, "var offset = (partWord - first) * sizeof(ulong);");
            W(writer, "global::Unity.Collections.LowLevel.Unsafe.UnsafeUtility.MemCpy((byte*)&value + offset, &part.DeferredKinds, global::System.Math.Min(sizeof(ulong), sizeof(T) - offset));");
            W(writer, "words--;");
            W(writer, "}");
            W(writer, "return value;");
            W(writer, "}");
            W(writer, "}");
        }
    }
}
