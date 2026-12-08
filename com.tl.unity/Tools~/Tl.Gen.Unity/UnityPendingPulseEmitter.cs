using System.Text;
using Tl.Gen.CSharp.Model;

namespace Tl.Gen.Unity
{
    internal static partial class UnityKindJobEmitter
    {
        static string PulseContextName(UnitySystemModel model) => "TlPendingPulseContext_" + model.SystemTypeName;

        internal static string PulseContextType(UnitySystemModel model, SystemAssignment assignment, IReadOnlyList<UnityKindInfo> kinds)
            => FeedShapeOf(model, assignment, kinds, true).UsedContexts.Any(used => used)
                ? model.Namespace + "." + PulseContextName(model) : "";

        internal static string EmitPendingPulses(string id, int key,
            List<(UnitySystemModel model, SystemAssignment assignment, int index, List<UnityKindInfo> kinds)> models)
        {
            var writer = new StringBuilder();
            W(writer, "using Unity.Burst;");
            W(writer, "using Unity.Collections;");
            W(writer, "using Unity.Entities;");
            var calls = new List<string>();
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
                    EmitPendingPulseJob(writer, model, assignment, index, kind, feeders, shape, name, key);
                }
                W(writer, "}");
            }
            if (calls.Count == 0) return "";
            W(writer, "namespace TlUnityGenerated");
            W(writer, "{");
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
            UnityKindInfo kind, List<(int consumer, FeederDecl feeder)> feeders, Shape shape, string name, int key)
        {
            var usesContext = shape.UsedContexts.Any(used => used);
            var contextType = PulseContextName(model);
            var value = kind.Decl.ValueTypeName;
            W(writer, "[BurstCompile(FloatMode = FloatMode.Strict, FloatPrecision = FloatPrecision.Standard)]");
            W(writer, "internal unsafe struct " + name + " : IJobChunk");
            W(writer, "{");
            W(writer, "[global::Unity.Collections.LowLevel.Unsafe.NativeDisableUnsafePtrRestriction] public global::Tl.Unity.KindIndex Index;");
            W(writer, "[global::Unity.Collections.LowLevel.Unsafe.NativeDisableUnsafePtrRestriction] public global::Tl.ParamRows Params;");
            W(writer, "[ReadOnly] public ComponentTypeHandle<global::Tl.Unity.TimelineParamRow> ParamRowHandle;");
            W(writer, "[ReadOnly] public BufferTypeHandle<global::Tl.Unity.KindEntryProvenance> ProvenanceHandle;");
            W(writer, "public BufferTypeHandle<" + kind.Entry + "> Entry;");
            W(writer, "public int Kind, Owner;");
            if (usesContext)
            {
                W(writer, "[global::Unity.Collections.LowLevel.Unsafe.NativeDisableUnsafePtrRestriction] public bool* MissingContext;");
                W(writer, "public bool HasContext;");
            }
            for (var c = 0; c < shape.Contexts.Count; c++)
                if (shape.UsedContexts[c])
                    W(writer, "public " + shape.Contexts[c].TypeName + " " + shape.Contexts[c].Name + ";");
            for (var c = 0; c < shape.Columns.Count; c++)
            {
                if (!shape.UsedColumns[c]) continue;
                var column = shape.Columns[c];
                W(writer, (column.ReadOnly ? "[ReadOnly] " : "") + "public ComponentTypeHandle<" + ComponentName(model, column) + "> Column" + c + ";");
            }
            W(writer, "internal static void Run(EntityManager manager, global::Tl.Unity.KindIndex index, ulong kinds, global::Tl.ParamRows parameters)");
            W(writer, "{");
            W(writer, "var kind = index.KindOf(" + kind.Id + ");");
            W(writer, "if (kind < 0 || (kinds >> kind & 1) == 0) return;");
            W(writer, "var owner = " + (kind.Foreign ? "index.OwnerOf(" + kind.Id + ", " + key + ")" : "0") + ";");
            if (kind.Foreign) W(writer, "if (owner < 0) return;");
            W(writer, "using var builder = new EntityQueryBuilder(Allocator.Temp).WithAllRW<" + kind.Entry + ">().WithOptions(EntityQueryOptions.IncludeDisabledEntities | EntityQueryOptions.IgnoreComponentEnabledState);");
            for (var c = 0; c < shape.Columns.Count; c++)
                if (shape.UsedColumns[c])
                    W(writer, "builder.WithAll<" + ComponentName(model, shape.Columns[c]) + ">();");
            W(writer, "using var query = builder.Build(manager);");
            W(writer, "if (query.IsEmptyIgnoreFilter) return;");
            W(writer, "var job = new " + name + " { Index = index, Params = parameters, Kind = kind, Owner = owner,");
            W(writer, "ParamRowHandle = manager.GetComponentTypeHandle<global::Tl.Unity.TimelineParamRow>(true),");
            W(writer, "ProvenanceHandle = manager.GetBufferTypeHandle<global::Tl.Unity.KindEntryProvenance>(true),");
            W(writer, "Entry = manager.GetBufferTypeHandle<" + kind.Entry + ">(false),");
            for (var c = 0; c < shape.Columns.Count; c++)
            {
                if (!shape.UsedColumns[c]) continue;
                var column = shape.Columns[c];
                W(writer, "Column" + c + " = manager.GetComponentTypeHandle<" + ComponentName(model, column) + ">(" + (column.ReadOnly ? "true" : "false") + "),");
            }
            W(writer, "};");
            if (usesContext)
            {
                W(writer, "using var contextQuery = new EntityQueryBuilder(Allocator.Temp).WithAll<" + contextType + ">().WithOptions(EntityQueryOptions.IncludeSystems).Build(manager);");
                W(writer, "job.HasContext = contextQuery.TryGetSingleton<" + contextType + ">(out var context) && context.Available;");
                for (var c = 0; c < shape.Contexts.Count; c++)
                    if (shape.UsedContexts[c])
                        W(writer, "job." + shape.Contexts[c].Name + " = context." + shape.Contexts[c].Name + ";");
                W(writer, "var missing = false;");
                W(writer, "job.MissingContext = &missing;");
            }
            W(writer, "job.Run(query);");
            if (usesContext)
                W(writer, "if (missing) throw new global::System.InvalidOperationException(\"Tl: dispatch pending " + kind.Name + " pulses before publishing because their system context is unavailable.\");");
            W(writer, "}");
            W(writer, "public void Execute(in ArchetypeChunk chunk, int unfilteredChunkIndex, bool useEnabledMask, in global::Unity.Burst.Intrinsics.v128 chunkEnabledMask)");
            W(writer, "{");
            W(writer, "var read = chunk.GetBufferAccessorRO(ref Entry);");
            W(writer, "var write = default(BufferAccessor<" + kind.Entry + ">);");
            W(writer, "var provenance = chunk.Has(ref ProvenanceHandle) ? chunk.GetBufferAccessor(ref ProvenanceHandle) : default;");
            W(writer, "const global::Tl.KindEntryFlags flags = global::Tl.KindEntryFlags.Pulse | global::Tl.KindEntryFlags.Ready | global::Tl.KindEntryFlags.Span;");
            W(writer, "for (var __row = 0; __row < read.Length; __row++)");
            W(writer, "{");
            W(writer, "var entries = read[__row];");
            W(writer, "if (entries.Length == 0) continue;");
            W(writer, "var __side = new global::Tl.Unity.KindEntrySides(provenance.Length == 0 ? default : provenance[__row], Kind);");
            W(writer, "var data = (" + kind.Entry + "*)entries.GetUnsafeReadOnlyPtr();");
            W(writer, "for (var __j = 0; __j < entries.Length; __j++)");
            W(writer, "{");
            W(writer, "var __en = (global::Tl.KindEntry*)(data + __j);");
            W(writer, "if (__en->Timeline == 0 || __en->Timeline > Index.TimelineCount || __en->Owner != Owner || (__en->Flags & flags) != global::Tl.KindEntryFlags.Pulse) continue;");
            if (usesContext) W(writer, "if (!HasContext) { *MissingContext = true; return; }");
            for (var c = 0; c < shape.Columns.Count; c++)
            {
                if (!shape.UsedColumns[c]) continue;
                var column = shape.Columns[c];
                W(writer, "var __c" + c + " = (" + column.ElementTypeName + "*)chunk.GetRequiredComponentDataPtr" + (column.ReadOnly ? "RO" : "RW") + "(ref Column" + c + ");");
            }
            EmitEntryFrame(writer, "Index.FiringOffset(Kind)");
            W(writer, value + " __v = default;");
            W(writer, "var __ok = false;");
            EmitCases(writer, shape, assignment, assignmentIndex, feeders, "__en->Feeder", false, pulsesOnly: true);
            W(writer, "if (write.Length == 0) write = chunk.GetBufferAccessor(ref Entry);");
            W(writer, "var entry = (global::Tl.KindEntry*)((" + kind.Entry + "*)write[__row].GetUnsafePtr() + __j);");
            W(writer, "*(" + value + "*)((byte*)entry + Index.ValueOffset(Kind)) = __v;");
            W(writer, "entry->Flags |= global::Tl.KindEntryFlags.Ready;");
            W(writer, "}");
            W(writer, "}");
            W(writer, "}");
            W(writer, "}");
        }
    }
}
