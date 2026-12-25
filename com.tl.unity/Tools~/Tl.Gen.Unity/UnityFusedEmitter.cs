using System.Text;
using Tl.Gen.CSharp.Model;

namespace Tl.Gen.Unity
{
    internal static partial class UnityKindJobEmitter
    {
        internal const string FusedFileName = "TlUnity.Fused.g.cs";

        internal sealed class FusedSystem
        {
            public UnitySystemModel Model = null!;
            public SystemAssignment Assignment = null!;
            public IReadOnlyList<UnityKindInfo> Kinds = null!;
        }

        internal static bool Fusable(UnitySystemModel model, SystemAssignment assignment, IReadOnlyList<UnityKindInfo> kinds) => WhyExact(model, assignment, kinds).Length == 0;

        internal static string WhyExact(UnitySystemModel model, SystemAssignment assignment, IReadOnlyList<UnityKindInfo> kinds)
        {
            if (kinds.Count == 0) return "it has no kinds of its own";
            if (model.Contexts.Count != 0) return "it takes a context";
            if (EventConsumers(assignment).Count != 0) return "it has event methods";
            var shape = ShapeOf(model, assignment, kinds);
            var values = 0;
            foreach (var info in kinds)
            {
                var kind = info.Decl;
                var name = "its kind " + kind.Id + " ";
                if (kind.Group.Length != 0) return name + "is in a group";
                if (kind.IdleParams is not null) return name + "has Idle";
                if (kind.Derived != DerivedKind.None) return name + "is derived";
                if (BindsContext(shape, kind.ApplyParams)) return name + "takes a context";
                if (kind.Accepts > 1) return name + "accepts both spans and pulses";
                foreach (var feeder in FeedersOf(assignment, kind))
                    if (NeedsLiveFeeder(shape, feeder.feeder)) return name + "is fed by " + feeder.feeder.MethodName + ", which reads the entity's own data";
                if (!(kind.Accepts == 0 ? kind.Precombined : kind.PrecombinedPulses)) return name + (kind.Accepts == 0 && !kind.Associative ? "takes spans and declares no Combine" : "has values that depend on the entity");
                if (kind.Precombined && ++values > 10) return "it has more than 10 kinds that take spans";
            }
            return "";
        }

        static int LaneType(string type) => type switch { "sbyte" => 0, "byte" => 1, "short" => 2, "ushort" => 3, "int" => 4, "uint" => 5, "long" => 6, "ulong" => 7, "float" => 8, "double" => 9, _ => 10 };

        static List<List<int>> Groups(IReadOnlyList<FusedSystem> systems)
        {
            var groups = new List<List<int>>();
            var written = new Dictionary<string, bool>(StringComparer.Ordinal);
            for (var s = 0; s < systems.Count; s++)
            {
                var model = systems[s].Model;
                var own = new Dictionary<string, bool>(StringComparer.Ordinal);
                foreach (var column in model.Columns)
                {
                    own[PublicColumnType(model, column)] = !column.ReadOnly;
                    if (HasWrapperFallback(model, column)) own[column.ElementTypeName] = !column.ReadOnly;
                }
                if (groups.Count == 0 || own.Any(pair => written.TryGetValue(pair.Key, out var writes) && (writes || pair.Value)))
                {
                    groups.Add(new List<int>());
                    written.Clear();
                }
                groups[groups.Count - 1].Add(s);
                foreach (var pair in own) written[pair.Key] = pair.Value || written.TryGetValue(pair.Key, out var writes) && writes;
            }
            return groups;
        }

        internal static string EmitFused(IReadOnlyList<FusedSystem> systems, bool schedules)
        {
            var first = systems[0].Model;
            var ns = first.Namespace.StartsWith("global::") ? first.Namespace.Substring(8) : first.Namespace;
            var kinds = new List<KindDecl>();
            foreach (var system in systems)
                foreach (var info in system.Kinds)
                    kinds.Add(info.Decl);
            var writer = new StringBuilder();
            W(writer, "using Unity.Burst;");
            W(writer, "using Unity.Collections;");
            W(writer, "using Unity.Entities;");
            W(writer, "using Unity.Jobs;");
            if (schedules) W(writer, "[assembly: global::System.Reflection.AssemblyMetadata(\"" + PlaybackTickAnalyzer.PacksRows + "\", \"1\")]");
            W(writer, "namespace " + ns);
            W(writer, "{");
            var groups = Groups(systems);
            Func<List<int>, List<PulseGroup>> pulsesOf = group => PulseGroups(group.ConvertAll(s => new PulseSystem { Model = systems[s].Model, Shape = ShapeOf(systems[s].Model, systems[s].Assignment, systems[s].Kinds), Kinds = systems[s].Kinds }));
            foreach (var group in groups)
            {
                if (group.Count == 1) continue;
                W(writer, "[BurstCompile(FloatMode = FloatMode.Strict, FloatPrecision = FloatPrecision.Standard)]");
                W(writer, "public unsafe struct TlFusedChunkJob" + group[0] + " : IJobChunk");
                W(writer, "{");
                foreach (var s in group) W(writer, "public " + systems[s].Model.SystemTypeName + "ChunkJob System" + s + ";");
                EmitChunkEntry(writer, "System" + group[0] + ".", group.ConvertAll(static s => "System" + s + "."));
                W(writer, "}");
                var pulses = pulsesOf(group);
                for (var g = 0; g < pulses.Count; g++)
                    EmitPulsesJob(writer, "TlFusedPulsesJob" + group[0] + "_" + g, pulses[g], s => systems[group[s]].Model.SystemTypeName);
            }
            W(writer, (first.Namespace == TlGenUnityGenerator.AutoNamespace ? "internal" : "public") + " static partial class TimelineJobs");
            W(writer, "{");
            W(writer, "public unsafe struct Fused : global::Tl.Unity.ITlKindJobs");
            W(writer, "{");
            W(writer, "public bool DenseEnabled;");
            W(writer, "public ulong Skip;");
            for (var s = 0; s < systems.Count; s++)
                W(writer, "TimelineJobs." + systems[s].Model.SystemTypeName + " _system" + s + ";");
            foreach (var group in groups)
                if (group.Count > 1) W(writer, "EntityQuery _rows" + group[0] + ";");
            W(writer, "public void Create(ref SystemState state)");
            W(writer, "{");
            W(writer, "DenseEnabled = true;");
            for (var s = 0; s < systems.Count; s++)
                W(writer, "_system" + s + " = TimelineJobs." + systems[s].Model.SystemTypeName + ".Create(ref state);");
            foreach (var group in groups)
            {
                if (group.Count == 1) continue;
                W(writer, "{");
                W(writer, "var any = new NativeList<ComponentType>(8, Allocator.Temp);");
                foreach (var s in group)
                    foreach (var info in systems[s].Kinds)
                        W(writer, "any.Add(ComponentType.ReadWrite<" + info.Entry + ">());");
                W(writer, "var builder = new EntityQueryBuilder(Allocator.Temp).WithAll<global::Tl.Unity.Playback>();");
                W(writer, "builder.WithAny(ref any);");
                W(writer, "_rows" + group[0] + " = builder.Build(ref state);");
                W(writer, "any.Dispose();");
                W(writer, "}");
            }
            W(writer, "}");
            W(writer, "public JobHandle Schedule(ref SystemState state, global::Tl.LibraryView view, global::Tl.Unity.KindIndex index, bool forward, JobHandle dependsOn)");
            W(writer, "{");
            for (var s = 0; s < systems.Count; s++)
                W(writer, "if ((Skip >> " + s + " & 1) == 0) _system" + s + ".Tables(ref index, dependsOn);");
            W(writer, "Register(in index);");
            foreach (var group in groups)
            {
                if (group.Count > 1)
                {
                    W(writer, "if ((Skip & " + ((1ul << group.Count) - 1 << group[0]) + "ul) == 0)");
                    W(writer, "{");
                    W(writer, "var job = new TlFusedChunkJob" + group[0] + " { " + string.Join(", ", group.ConvertAll(static s => "System" + s + " = _system" + s + ".Prepare(ref state, in view, ref index, forward, dependsOn)")) + " };");
                    W(writer, "dependsOn = job.ScheduleParallel(_rows" + group[0] + ", dependsOn);");
                    foreach (var s in group)
                        if (systems[s].Kinds.Any(static k => k.Pulses)) W(writer, "dependsOn = _system" + s + ".Away(in job.System" + s + ".Pack, ref index, dependsOn);");
                    var pulses = pulsesOf(group);
                    if (pulses.Count != 0) W(writer, "var __order = state.EntityManager.GetComponentOrderVersion<global::Tl.Unity.Playback>();");
                    for (var g = 0; g < pulses.Count; g++)
                        EmitPulsesSchedule(writer, "TlFusedPulsesJob" + group[0] + "_" + g, "__pulses" + g, pulses[g], s => "_system" + group[s] + ".");
                    W(writer, "}");
                    W(writer, "else");
                    W(writer, "{");
                }
                foreach (var s in group)
                    W(writer, "if ((Skip >> " + s + " & 1) == 0) dependsOn = _system" + s + ".Schedule(ref state, view, index, forward, dependsOn);");
                if (group.Count > 1) W(writer, "}");
            }
            W(writer, "return dependsOn;");
            W(writer, "}");
            EmitRegister(writer, kinds);
            W(writer, "}");
            W(writer, "}");
            W(writer, "}");
            return writer.ToString();
        }

        static void EmitRegister(StringBuilder writer, IReadOnlyList<KindDecl> kinds)
        {
            W(writer, "void Register(in global::Tl.Unity.KindIndex index)");
            W(writer, "{");
            W(writer, "ulong spans = 0, pulses = 0;");
            for (var k = 0; k < kinds.Count; k++)
            {
                var span = kinds[k].Accepts == 0;
                W(writer, "var kind" + k + " = index.KindOf(" + KindId(kinds[k].Id) + ");");
                W(writer, "if ((uint)kind" + k + " < 64u && !index.PerEntity(kind" + k + ")" + (span ? "" : " && (*index.TablePulses >> kind" + k + " & 1) != 0") + ")");
                W(writer, "{");
                W(writer, (span ? "spans" : "pulses") + " |= 1ul << kind" + k + ";");
                if (Packs(kinds[k])) W(writer, "Lanes_" + k + "(index.Dense, kind" + k + ");");
                W(writer, "}");
            }
            W(writer, "global::Tl.Unity.KindDense.Register(index.Dense, DenseEnabled ? spans : 0ul, DenseEnabled ? pulses : 0ul);");
            W(writer, "}");
            for (var k = 0; k < kinds.Count; k++)
            {
                if (!Packs(kinds[k])) continue;
                var value = kinds[k].ValueTypeName;
                W(writer, "static void Lanes_" + k + "(global::Tl.Unity.KindDense* dense, int kind)");
                W(writer, "{");
                W(writer, "if (!global::Tl.Unity.KindDense.NeedsLanes(dense, kind)) return;");
                W(writer, value + " value = default;");
                W(writer, "var lanes = new global::Tl.KindLanes(" + (kinds[k].Monoid != 0 ? kinds[k].Monoid : 1) + ", " + (kinds[k].Linear ? "true" : "false") + ", sizeof(" + value + "));");
                if (kinds[k].Monoid == 0) W(writer, "lanes.Add(&value, &value, " + LaneType(value) + ");");
                else
                    foreach (var field in kinds[k].LaneFields)
                        W(writer, "lanes.Add(&value, &" + LanePath("value", field.Path) + ", " + LaneType(field.Type) + ");");
                W(writer, "global::Tl.Unity.KindDense.Lanes(dense, kind, lanes, " + (kinds[k].Accepts == 0 ? "false" : "true") + ");");
                W(writer, "}");
            }
        }
    }
}
