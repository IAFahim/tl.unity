using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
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
            public int AssignmentIndex;
            public IReadOnlyList<UnityKindInfo> Kinds = null!;
        }

        sealed class FusedKind
        {
            public int System;
            public int Local;
            public UnityKindInfo Info = null!;
            public KindDecl Decl => Info.Decl;
            public bool Span => Decl.Accepts == 0;
            public string? Lane;
            public string Priority = "";
            public bool Ordered;
        }

        sealed class FusedColumn
        {
            internal string Type = "";
            internal string Element = "";
            internal string Handle = "";
            internal bool Writable;
            internal bool Direct;
        }

        static readonly string Avx = "global::Unity.Burst.Intrinsics.X86.Avx";
        static readonly string Avx2 = "global::Unity.Burst.Intrinsics.X86.Avx2";
        static readonly string V256 = "global::Unity.Burst.Intrinsics.v256";

        internal static bool Fusable(UnitySystemModel model, SystemAssignment assignment, IReadOnlyList<UnityKindInfo> kinds)
        {
            if (kinds.Count == 0 || model.Contexts.Count != 0 || EventConsumers(assignment).Count != 0) return false;
            var shape = ShapeOf(model, assignment, kinds);
            foreach (var info in kinds)
            {
                var kind = info.Decl;
                if (kind.Group.Length != 0 || kind.IdleParams is not null || kind.Derived != DerivedKind.None || BindsContext(shape, kind.ApplyParams)) return false;
                if (kind.Accepts == 0 && !kind.Precombined) return false;
                if (kind.Accepts == 1 && !kind.PrecombinedPulses) return false;
                if (kind.Accepts > 1) return false;
                foreach (var feeder in FeedersOf(assignment, kind))
                    if (NeedsLiveFeeder(shape, feeder.feeder)) return false;
            }
            var values = 0;
            foreach (var info in kinds)
                if (info.Decl.Precombined) values++;
            return values <= 10;
        }

        internal static string EmitFused(IReadOnlyList<FusedSystem> systems)
        {
            var first = systems[0].Model;
            var ns = first.Namespace.StartsWith("global::") ? first.Namespace.Substring(8) : first.Namespace;
            var shapes = new List<Shape>();
            var kinds = new List<FusedKind>();
            for (var s = 0; s < systems.Count; s++)
            {
                shapes.Add(ShapeOf(systems[s].Model, systems[s].Assignment, systems[s].Kinds));
                for (var k = 0; k < systems[s].Kinds.Count; k++)
                {
                    var info = systems[s].Kinds[k];
                    var kind = new FusedKind { System = s, Local = k, Info = info };
                    if (kind.Span && kind.Decl.Monoid == 1 && kind.Decl.LaneFields.Count == 1 && kind.Decl.LaneFields[0].Path.Length == 0)
                        kind.Lane = kind.Decl.LaneFields[0].Type == "float" ? "float" : kind.Decl.LaneFields[0].Type is "int" or "uint" ? "int" : null;
                    if (kind.Span && kind.Decl.Monoid == 5 && kind.Decl.LaneFields.Count > 0 && kind.Decl.LaneFields[0].Type is "byte" or "sbyte" or "short" or "ushort")
                    {
                        kind.Lane = "pick";
                        kind.Priority = kind.Decl.LaneFields[0].Path.Replace("@", "");
                    }
                    kinds.Add(kind);
                }
            }
            var columns = new List<FusedColumn>();
            var directColumns = new List<FusedColumn>();
            var directOf = new Dictionary<string, int>(StringComparer.Ordinal);
            var columnOf = new List<Dictionary<int, int>>();
            var sourceColumns = new List<(FusedColumn Wrapper, int Direct, int System, int Column)>();
            for (var s = 0; s < systems.Count; s++)
            {
                var model = systems[s].Model;
                var sns = model.Namespace.StartsWith("global::") ? model.Namespace.Substring(8) : model.Namespace;
                var map = new Dictionary<int, int>();
                for (var c = 0; c < shapes[s].Columns.Count; c++)
                {
                    if (!shapes[s].UsedColumns[c]) continue;
                    var column = shapes[s].Columns[c];
                    var wrapper = new FusedColumn
                    {
                        Type = "global::" + sns + "." + UnitySystemEmitter.WrapperName(model, column),
                        Element = column.ElementTypeName,
                        Handle = "Column" + columns.Count,
                        Writable = !column.ReadOnly
                    };
                    var direct = -1;
                    if (column.Direct)
                    {
                        if (!directOf.TryGetValue(column.ElementTypeName, out direct))
                        {
                            direct = directColumns.Count;
                            directOf.Add(column.ElementTypeName, direct);
                            directColumns.Add(new FusedColumn
                            {
                                Type = column.ElementTypeName,
                                Element = column.ElementTypeName,
                                Handle = "DirectColumn" + direct,
                                Direct = true
                            });
                        }
                        directColumns[direct].Writable |= !column.ReadOnly;
                    }
                    map[c] = direct >= 0 ? ~direct : columns.Count;
                    columns.Add(wrapper);
                    sourceColumns.Add((wrapper, direct, s, c));
                }
                columnOf.Add(map);
            }
            columns.AddRange(directColumns);
            var reads = new HashSet<int>[kinds.Count];
            var writes = new HashSet<int>[kinds.Count];
            for (var g = 0; g < kinds.Count; g++)
            {
                reads[g] = new HashSet<int>();
                writes[g] = new HashSet<int>();
                KindColumns(shapes[kinds[g].System], columnOf[kinds[g].System], kinds[g].Decl.ApplyParams, reads[g], writes[g]);
            }
            for (var g = 0; g < kinds.Count; g++)
            {
                if (kinds[g].Span) continue;
                for (var h = 0; h < kinds.Count; h++)
                {
                    if (kinds[h].System <= kinds[g].System) continue;
                    if (writes[g].Overlaps(reads[h]) || writes[g].Overlaps(writes[h]) || reads[g].Overlaps(writes[h]))
                    {
                        kinds[g].Ordered = true;
                        break;
                    }
                }
            }
            var writer = new StringBuilder();
            W(writer, "// <auto-generated/>");
            W(writer, "using Unity.Burst;");
            W(writer, "using Unity.Collections;");
            W(writer, "using Unity.Entities;");
            W(writer, "using Unity.Jobs;");
            W(writer, "namespace " + ns);
            W(writer, "{");
            EmitFusedFill(writer, systems, kinds);
            EmitFusedJob(writer, systems, shapes, kinds, columns, sourceColumns);
            EmitFusedSettle(writer);
            EmitFusedEntry(writer, systems, kinds, columns);
            W(writer, "}");
            return writer.ToString().Replace("\r\n", "\n");
        }

        static string Spans(IReadOnlyList<FusedSystem> systems, FusedKind kind) => systems[kind.System].Model.SystemTypeName + "ChunkJob.KindSpans_" + kind.Local;

        static string Pulses(IReadOnlyList<FusedSystem> systems, FusedKind kind) => systems[kind.System].Model.SystemTypeName + "ChunkJob.KindPulses_" + kind.Local;

        static void EmitFusedFill(StringBuilder writer, IReadOnlyList<FusedSystem> systems, List<FusedKind> kinds)
        {
            W(writer, "public unsafe struct TlFusedFill : global::Tl.IKindFill, global::Tl.Unity.IKindDenseFill");
            W(writer, "{");
            W(writer, "[global::Unity.Collections.LowLevel.Unsafe.NativeDisableUnsafePtrRestriction] public global::Tl.Unity.KindIndex Index;");
            W(writer, "public void Add(ref global::Tl.KindBuild __b)");
            W(writer, "{");
            for (var g = 0; g < kinds.Count; g++)
            {
                if (!kinds[g].Span) continue;
                W(writer, "{ var __kid = Index.KindOf(" + KindId(kinds[g].Info.Key) + "); if (__kid >= 0) { var __s = default(" + Spans(systems, kinds[g]) + "); __b.Add<" + kinds[g].Decl.ValueTypeName + ", " + Spans(systems, kinds[g]) + ">(__kid, 0, Index.Routes, ref __s); } }");
            }
            W(writer, "}");
            W(writer, "public void Add(ref global::Tl.Unity.KindDenseBuild __b)");
            W(writer, "{");
            for (var g = 0; g < kinds.Count; g++)
            {
                if (!kinds[g].Span) continue;
                var t = kinds[g].Decl.ValueTypeName;
                W(writer, "{ var __kid = Index.KindOf(" + KindId(kinds[g].Info.Key) + "); if (__kid >= 0) { var __s = default(" + Spans(systems, kinds[g]) + "); " + t + " __id; " + Identity(kinds[g].Decl, "__id") + "__b.Add<" + t + ", " + Spans(systems, kinds[g]) + ">(__kid, 0, Index.Routes, ref __s, __id); } }");
            }
            for (var g = 0; g < kinds.Count; g++)
            {
                if (kinds[g].Lane != "pick") continue;
                var type = kinds[g].Decl.LaneFields[0].Type;
                W(writer, "{ var __kid = Index.KindOf(" + KindId(kinds[g].Info.Key) + "); if (__kid >= 0) { " + kinds[g].Decl.ValueTypeName + " __v = default; __b.Key(__kid, (int)((byte*)&__v.@" + kinds[g].Priority + " - (byte*)&__v), sizeof(" + type + "), " + (type is "sbyte" or "short" ? "true" : "false") + "); } }");
            }
            W(writer, "__b.Cells();");
            W(writer, "__b.Wide(32);");
            W(writer, "}");
            W(writer, "}");
        }

        static string BitOf(string bits) => "((__row < 64 ? " + bits + ".ULong0 >> __row : " + bits + ".ULong1 >> (__row - 64)) & 1) != 0";

        static string ApplyArgs(Shape shape, int system, IReadOnlyList<ConsumerParam> parameters)
        {
            var args = CallArgs(shape, parameters, "", "__row", "");
            args = Regex.Replace(args, @"__c(\d+)\[", m => "__x" + system + "_" + m.Groups[1].Value + "[");
            return args.Length == 0 ? "" : ", " + args;
        }

        static string ColumnsReady(Shape shape, int system, IReadOnlyList<ConsumerParam> parameters)
        {
            var checks = new List<string> { "__h" };
            foreach (var c in ApplyColumnIndices(shape, parameters))
                checks.Add("__x" + system + "_" + c + " != null");
            return string.Join(" && ", checks);
        }

        static void KindColumns(Shape shape, Dictionary<int, int> columnOf, IReadOnlyList<ConsumerParam> parameters, HashSet<int> reads, HashSet<int> writes)
        {
            foreach (var parameter in parameters)
            {
                if (parameter.Kind != ConsumerParamKind.Column && parameter.Kind != ConsumerParamKind.ColumnReadOnly) continue;
                var write = parameter.Kind == ConsumerParamKind.Column;
                var local = ColumnOf(shape, parameter.TypeName, write);
                if (local < 0 || !columnOf.TryGetValue(local, out var global)) continue;
                if (write) writes.Add(global);
                else reads.Add(global);
            }
        }

        static void EmitFusedJob(StringBuilder writer, IReadOnlyList<FusedSystem> systems, List<Shape> shapes, List<FusedKind> kinds, List<FusedColumn> columns, List<(FusedColumn Wrapper, int Direct, int System, int Column)> sourceColumns)
        {
            var anyFloat = kinds.Exists(k => k.Lane == "float");
            var anyInt = kinds.Exists(k => k.Lane == "int");
            var anyPick = kinds.Exists(k => k.Lane == "pick");
            var hasPulses = kinds.Exists(k => !k.Span);
            var scalarSpans = kinds.FindAll(k => k.Span && k.Lane == null);
            W(writer, "[BurstCompile(FloatMode = FloatMode.Strict, FloatPrecision = FloatPrecision.Standard)]");
            W(writer, "public unsafe struct TlFusedChunkJob : IJobChunk");
            W(writer, "{");
            W(writer, "[global::Unity.Collections.LowLevel.Unsafe.NativeDisableUnsafePtrRestriction] public global::Tl.Unity.KindIndex Index;");
            W(writer, "[global::Unity.Collections.LowLevel.Unsafe.NativeDisableUnsafePtrRestriction] public byte* Half;");
            W(writer, "public uint Stride;");
            W(writer, "public ushort Clock;");
            W(writer, "public uint Sequence;");
            W(writer, "public bool Vector;");
            W(writer, "public ulong Skip;");
            if (hasPulses) W(writer, "internal ulong HandledLanes;");
            W(writer, "[global::Unity.Collections.LowLevel.Unsafe.NativeDisableUnsafePtrRestriction] public uint* Leave;");
            W(writer, "public int Step;");
            W(writer, "public ushort From;");
            W(writer, "public ushort Next;");
            W(writer, "public ComponentTypeHandle<global::Tl.Unity.TimelineDenseChunk> DenseChunkHandle;");
            W(writer, "public int Cell;");
            W(writer, "public " + V256 + " CellIndex;");
            W(writer, "public " + V256 + " FloatLanes;");
            W(writer, "public " + V256 + " IntLanes;");
            W(writer, "[ReadOnly] public DynamicComponentTypeHandle PlaybackHandle;");
            W(writer, "[ReadOnly] public ComponentTypeHandle<global::Tl.Unity.TimelinePlaying> PlayingHandle;");
            W(writer, "[ReadOnly] public EntityTypeHandle EntityHandle;");
            W(writer, "public BufferTypeHandle<global::Tl.Unity.KindEntryProvenance> ProvenanceHandle;");
            W(writer, "[global::Unity.Collections.LowLevel.Unsafe.NativeSetThreadIndex] public int ThreadIndex;");
            W(writer, "[global::Unity.Collections.LowLevel.Unsafe.NativeDisableUnsafePtrRestriction] public global::Tl.Unity.FusedMixed* Mixed;");
            W(writer, "[global::Unity.Collections.LowLevel.Unsafe.NativeDisableUnsafePtrRestriction] public int* MixedCount;");
            foreach (var column in columns)
                W(writer, (column.Writable ? "" : "[ReadOnly] ") + (column.Direct ? "internal" : "public") + " ComponentTypeHandle<" + column.Type + "> " + column.Handle + ";");
            for (var g = 0; g < kinds.Count; g++)
            {
                var info = kinds[g].Info;
                W(writer, "public BufferTypeHandle<" + info.Entry + "> Entry" + g + ";");
                W(writer, "public ComponentTypeHandle<" + info.Active + "> Active" + g + ";");
                W(writer, "[ReadOnly] public ComponentTypeHandle<" + info.Enabled + "> Enabled" + g + ";");
                W(writer, "public int Kid" + g + ";");
                if (kinds[g].Span)
                {
                    W(writer, "public int Off" + g + ";");
                    W(writer, "public uint Lm" + g + ";");
                    W(writer, "public uint Vm" + g + ";");
                    if (kinds[g].Lane == "pick")
                    {
                        W(writer, "public int Key" + g + ";");
                        W(writer, "public " + V256 + " KeyIndex" + g + ";");
                    }
                }
                else
                {
                    W(writer, "[global::Unity.Collections.LowLevel.Unsafe.NativeDisableUnsafePtrRestriction] public int* Start" + g + ";");
                    W(writer, "[global::Unity.Collections.LowLevel.Unsafe.NativeDisableUnsafePtrRestriction] public byte* Values" + g + ";");
                }
            }
            W(writer, "public void Execute(in ArchetypeChunk chunk, int unfilteredChunkIndex, bool useEnabledMask, in global::Unity.Burst.Intrinsics.v128 chunkEnabledMask)");
            W(writer, "{");
            W(writer, "var __count = chunk.Count;");
            W(writer, "var __m0 = __count >= 64 ? ~0ul : (1ul << __count) - 1;");
            W(writer, "var __m1 = __count <= 64 ? 0ul : (__count >= 128 ? ~0ul : (1ul << (__count - 64)) - 1);");
            W(writer, "var __info = chunk.HasChunkComponent(ref DenseChunkHandle) ? (global::Tl.Unity.TimelineDenseChunk*)global::Unity.Collections.LowLevel.Unsafe.UnsafeUtility.AddressOf(ref chunk.GetChunkComponentDataRW(ref DenseChunkHandle)) : null;");
            W(writer, "var __chunkOrder = __info != null ? chunk.GetOrderVersion() : 0u;");
            W(writer, "var __pb = chunk.GetUntypedBufferAccessor(ref PlaybackHandle);");
            W(writer, "var __epl = chunk.GetEnableableBits(ref PlayingHandle);");
            W(writer, "var __l0 = __epl.ULong0;");
            W(writer, "var __l1 = __epl.ULong1;");
            for (var g = 0; g < kinds.Count; g++)
            {
                W(writer, "var __h" + g + " = Kid" + g + " >= 0 && chunk.Has(ref Entry" + g + ");");
                W(writer, "var __a" + g + " = __h" + g + " ? chunk.GetEnableableBits(ref Active" + g + ") : default;");
                W(writer, "var __e" + g + " = __h" + g + " ? chunk.GetEnableableBits(ref Enabled" + g + ") : default;");
                if (!kinds[g].Span)
                {
                    EmitDropDisabledPulses(writer, kinds[g].Info, "Kid" + g, "__a" + g, "__e" + g, "Entry" + g, "Active" + g,
                        "(Skip >> " + kinds[g].System + " & 1) == 0 && ");
                    W(writer, "if ((Skip >> " + kinds[g].System + " & 1) == 0) __a" + g + " = new global::Unity.Burst.Intrinsics.v128(__a" + g + ".ULong0 & __e" + g + ".ULong0, __a" + g + ".ULong1 & __e" + g + ".ULong1);");
                }
                W(writer, "__l0 |= __a" + g + ".ULong0;");
                W(writer, "__l1 |= __a" + g + ".ULong1;");
            }
            foreach (var column in columns)
            {
                var access = column.Writable ? "RW" : "RO";
                W(writer, "var __" + column.Handle + " = (" + column.Element + "*)chunk.GetComponentDataPtr" + access + "(ref " + column.Handle + ");");
            }
            foreach (var source in sourceColumns)
            {
                var wrapper = "__" + source.Wrapper.Handle;
                var pointer = source.Direct < 0 ? wrapper : wrapper + " != null ? " + wrapper + " : __DirectColumn" + source.Direct;
                W(writer, "var __x" + source.System + "_" + source.Column + " = " + pointer + ";");
            }
            var on = new List<string> { "Skip == 0" };
            for (var g = 0; g < kinds.Count; g++)
            {
                var kind = kinds[g];
                W(writer, "var __ok" + g + " = " + ColumnsReady(shapes[kind.System], kind.System, kind.Decl.ApplyParams).Replace("__h", "__h" + g) + ";");
                on.Add("__ok" + g);
                on.Add("(__e" + g + ".ULong0 & __m0) == __m0");
                on.Add("(__e" + g + ".ULong1 & __m1) == __m1");
                if (kind.Span) W(writer, "ulong __n" + g + "_0 = 0, __n" + g + "_1 = 0;");
                else
                {
                    W(writer, "var __acc" + g + " = default(BufferAccessor<" + kind.Info.Entry + ">); var __accReady" + g + " = false;");
                    W(writer, "var __act" + g + " = default(EnabledMask); var __actReady" + g + " = false;");
                    on.Add("((__a" + g + ".ULong0 & __m0) | (__a" + g + ".ULong1 & __m1)) == 0");
                    on.Add("(__fast >> Kid" + g + " & 1) != 0");
                }
            }
            if (hasPulses)
            {
                W(writer, "var __fast = Index.TickFastPulses != null ? *Index.TickFastPulses : 0ul;");
                W(writer, "Entity* __ents = null;");
                W(writer, "var __hits = stackalloc uint[256];");
                W(writer, "var __chunkExact = __info == null || (__info->State & global::Tl.Unity.TlGeneratedDenseDispatch.OrderValid) == 0 || global::Tl.Unity.TlGeneratedDenseDispatch.OrderVersion(ref *__info) != __chunkOrder || (__info->State & global::Tl.Unity.TlGeneratedDenseDispatch.ExactPulses) != 0;");
                W(writer, "var __sawExact = false;");
                on.Add("HandledLanes == 0");
                on.Add("!__chunkExact");
            }
            W(writer, "var __exactNext = false;");
            W(writer, "var __chunkOn = " + string.Join(" && ", on) + ";");
            W(writer, "ulong __d0 = 0, __d1 = 0;");
            W(writer, "var __first = (global::Tl.Playback*)__pb.GetUnsafeReadOnlyPtrAndLength(0, out var __firstCount);");
            W(writer, "if (!global::Tl.Unity.DenseSlots.IsDense(__first, __firstCount)) __firstCount = 0;");
            foreach (var n in new[] { "2", "4" })
            {
                W(writer, (n == "2" ? "if" : "else if") + " (__chunkOn && __firstCount == " + n + ")");
                W(writer, "{");
                W(writer, "for (var __row = 0; __row < __count; __row++)");
                W(writer, "{");
                W(writer, "var __s = (global::Tl.Playback*)__pb.GetUnsafeReadOnlyPtrAndLength(__row, out var __len0);");
                W(writer, "if (!global::Tl.Unity.DenseSlots.IsDense(__s, __len0)) continue;");
                W(writer, "if (__row < 64) __d0 |= 1ul << __row; else __d1 |= 1ul << (__row - 64);");
                W(writer, "if (__len0 == " + n + ")");
                W(writer, "{");
                W(writer, "var __n = " + n + ";");
                EmitFusedRow(writer, systems, shapes, kinds, anyFloat, anyInt, anyPick, scalarSpans, hasPulses, true);
                W(writer, "}");
                W(writer, "else");
                W(writer, "{");
                W(writer, "var __n = __len0;");
                EmitFusedRow(writer, systems, shapes, kinds, anyFloat, anyInt, anyPick, scalarSpans, hasPulses, false);
                W(writer, "}");
                W(writer, "}");
                W(writer, "}");
            }
            foreach (var fast in new[] { true, false })
            {
                W(writer, fast ? "else if (__chunkOn)" : "else");
                W(writer, "{");
                W(writer, "for (var __row = 0; __row < __count; __row++)");
                W(writer, "{");
                W(writer, "var __s = (global::Tl.Playback*)__pb.GetUnsafeReadOnlyPtrAndLength(__row, out var __len0);");
                W(writer, "if (!global::Tl.Unity.DenseSlots.IsDense(__s, __len0)) continue;");
                W(writer, "if (__row < 64) __d0 |= 1ul << __row; else __d1 |= 1ul << (__row - 64);");
                W(writer, "var __n = __len0;");
                EmitFusedRow(writer, systems, shapes, kinds, anyFloat, anyInt, anyPick, scalarSpans, hasPulses, fast, fast && hasPulses, !fast && hasPulses);
                W(writer, "}");
                W(writer, "}");
            }
            W(writer, "if (((__l0 & ~__d0 & __m0) | (__l1 & ~__d1 & __m1)) != 0) Mixed[global::System.Threading.Interlocked.Increment(ref *MixedCount) - 1] = new global::Tl.Unity.FusedMixed { Chunk = chunk, Dense = new global::Unity.Burst.Intrinsics.v128(__d0, __d1) };");
            W(writer, "if (__info != null)");
            W(writer, "{");
            W(writer, "__info->Dense0 = __d0;");
            W(writer, "__info->Dense1 = __d1;");
            W(writer, "__info->WalkSequence = Sequence;");
            W(writer, "global::Tl.Unity.TlGeneratedDenseDispatch.OrderVersion(ref *__info) = __chunkOrder;");
            W(writer, hasPulses
                ? "__info->State = (byte)(global::Tl.Unity.TlGeneratedDenseDispatch.OrderValid | (__sawExact ? global::Tl.Unity.TlGeneratedDenseDispatch.ExactPulses : 0) | (__exactNext ? 3 : 1));"
                : "__info->State = (byte)(global::Tl.Unity.TlGeneratedDenseDispatch.OrderValid | (__exactNext ? 3 : 1));");
            W(writer, "}");
            if (hasPulses)
            {
                W(writer, "if (!__chunkOn)");
                W(writer, "{");
                for (var g = 0; g < kinds.Count; g++)
                {
                    if (kinds[g].Span) continue;
                    W(writer, "if (__h" + g + " && (Skip >> " + kinds[g].System + " & 1) == 0 && (__ok" + g + " ? ((__a" + g + ".ULong0 & ~__e" + g + ".ULong0 & __d0) | (__a" + g + ".ULong1 & ~__e" + g + ".ULong1 & __d1)) : ((__a" + g + ".ULong0 & __d0) | (__a" + g + ".ULong1 & __d1))) != 0) global::System.Threading.Interlocked.Increment(ref Index.HeldSeen[Kid" + g + "]);");
                }
                W(writer, "}");
            }
            for (var g = 0; g < kinds.Count; g++)
            {
                if (!kinds[g].Span) continue;
                W(writer, "if (__ok" + g + " && (Skip >> " + kinds[g].System + " & 1) == 0)");
                W(writer, "{");
                W(writer, "var __z0 = (__n" + g + "_0 ^ __a" + g + ".ULong0) & __d0 & __e" + g + ".ULong0;");
                W(writer, "var __z1 = (__n" + g + "_1 ^ __a" + g + ".ULong1) & __d1 & __e" + g + ".ULong1;");
                W(writer, "if ((__z0 | __z1) != 0)");
                W(writer, "{");
                W(writer, "var __mask = chunk.GetEnabledMask(ref Active" + g + ");");
                W(writer, "while (__z0 != 0) { var __b = (int)global::Unity.Mathematics.math.tzcnt(__z0); __z0 &= __z0 - 1; __mask[__b] = (__n" + g + "_0 >> __b & 1) != 0; }");
                W(writer, "while (__z1 != 0) { var __b = (int)global::Unity.Mathematics.math.tzcnt(__z1); __z1 &= __z1 - 1; __mask[64 + __b] = (__n" + g + "_1 >> __b & 1) != 0; }");
                W(writer, "}");
                W(writer, "}");
            }
            W(writer, "}");
            W(writer, "}");
        }

        static void EmitFusedSettle(StringBuilder writer)
        {
            W(writer, "[BurstCompile]");
            W(writer, "internal unsafe struct TlFusedSettleJob : IJobChunk");
            W(writer, "{");
            W(writer, "[global::Unity.Collections.LowLevel.Unsafe.NativeDisableUnsafePtrRestriction] public global::Tl.Unity.DenseSpace* Space;");
            W(writer, "public ushort Clock;");
            W(writer, "public BufferTypeHandle<global::Tl.Unity.Playback> PlaybackHandle;");
            W(writer, "public ComponentTypeHandle<global::Tl.Unity.TimelineHorizon> HorizonHandle;");
            W(writer, "public ComponentTypeHandle<global::Tl.Unity.TimelineDenseChunk> SettleChunkHandle;");
            W(writer, "public void Execute(in ArchetypeChunk chunk, int unfilteredChunkIndex, bool useEnabledMask, in global::Unity.Burst.Intrinsics.v128 chunkEnabledMask)");
            W(writer, "{");
            W(writer, "var __pbro = chunk.GetBufferAccessorRO(ref PlaybackHandle);");
            W(writer, "var __count = chunk.Count;");
            W(writer, "ulong __s0 = 0, __s1 = 0;");
            W(writer, "for (var __row = 0; __row < __count; __row++)");
            W(writer, "{");
            W(writer, "var __b = __pbro[__row];");
            W(writer, "if (!global::Tl.Unity.DenseSlots.IsDense((global::Tl.Playback*)__b.GetUnsafeReadOnlyPtr(), __b.Length)) continue;");
            W(writer, "if (__row < 64) __s0 |= 1ul << __row; else __s1 |= 1ul << (__row - 64);");
            W(writer, "}");
            W(writer, "if ((__s0 | __s1) == 0) return;");
            W(writer, "var __pb = chunk.GetBufferAccessor(ref PlaybackHandle);");
            W(writer, "for (var __b = __s0; __b != 0; __b &= __b - 1) { var __row = (int)global::Unity.Mathematics.math.tzcnt(__b); var __buf = __pb[__row]; global::Tl.Unity.DenseSlots.Settle(Space, (global::Tl.Playback*)__buf.GetUnsafePtr(), __buf.Length, Clock); }");
            W(writer, "for (var __b = __s1; __b != 0; __b &= __b - 1) { var __row = 64 + (int)global::Unity.Mathematics.math.tzcnt(__b); var __buf = __pb[__row]; global::Tl.Unity.DenseSlots.Settle(Space, (global::Tl.Playback*)__buf.GetUnsafePtr(), __buf.Length, Clock); }");
            W(writer, "if (chunk.Has(ref HorizonHandle))");
            W(writer, "{");
            W(writer, "var __h = (byte*)chunk.GetComponentDataPtrRW(ref HorizonHandle);");
            W(writer, "for (var __b = __s0; __b != 0; __b &= __b - 1) __h[(int)global::Unity.Mathematics.math.tzcnt(__b)] = 0;");
            W(writer, "for (var __b = __s1; __b != 0; __b &= __b - 1) __h[64 + (int)global::Unity.Mathematics.math.tzcnt(__b)] = 0;");
            W(writer, "}");
            W(writer, "if (chunk.HasChunkComponent(ref SettleChunkHandle))");
            W(writer, "{");
            W(writer, "ref var __info = ref chunk.GetChunkComponentDataRW(ref SettleChunkHandle);");
            W(writer, "__info.Dense0 = 0;");
            W(writer, "__info.Dense1 = 0;");
            W(writer, "}");
            W(writer, "}");
            W(writer, "}");
        }

        static void SlotHead(StringBuilder writer, bool dues)
        {
            W(writer, "if (__s[__i].Timeline == 0) continue;");
            if (!dues) return;
            W(writer, "if (global::Tl.Unity.DenseSlots.DueOf(__s + __i) == Clock) global::Tl.Unity.DenseSlots.Wrap(__s + __i, Leave, From, Clock, Step);");
            W(writer, "if ((__s[__i].Phase & global::Tl.Unity.DenseSlots.ExactAtDue) != 0 && global::Tl.Unity.DenseSlots.DueOf(__s + __i) == Next) __exactNext = true;");
        }

        static string RowAt(string slot) => "(Half + (nuint)(ushort)(__s[" + slot + "].Tick + Clock) * Stride)";

        static void EmitScalarSpans(StringBuilder writer, List<FusedKind> scalar, List<FusedKind> kinds, bool hasPulses, bool full, bool hits)
        {
            foreach (var kind in scalar)
            {
                var g = kinds.IndexOf(kind);
                W(writer, Lanes(kind.Decl) ? Identity(kind.Decl, "__t" + g) + "__f" + g + " = false;" : "__t" + g + " = default; __f" + g + " = false;");
            }
            if (full) W(writer, hits ? "__any = 0; __cell = 0; __nh = 0;" : hasPulses ? "__any = 0; __cell = 0;" : "__any = 0;");
            W(writer, "for (var __i = 0; __i < __n; __i++)");
            W(writer, "{");
            SlotHead(writer, full);
            W(writer, "var __r = " + RowAt("__i") + ";");
            W(writer, "var __m = *(uint*)__r;");
            if (full && hits) W(writer, "__any |= __m; { var __cv = *(uint*)(__r + Cell); __cell |= __cv; __hits[__nh] = __cv; __nh += __cv != 0 ? 1 : 0; }");
            else if (full && hasPulses) W(writer, "__any |= __m; __cell |= *(uint*)(__r + Cell);");
            else if (full) W(writer, "__any |= __m;");
            foreach (var kind in scalar)
            {
                var g = kinds.IndexOf(kind);
                var t = kind.Decl.ValueTypeName;
                if (Lanes(kind.Decl))
                    W(writer, "{ var __rv = (" + t + "*)(__r + Off" + g + "); " + LaneOp(kind.Decl, "__t" + g, "(*__rv)") + "}");
                else
                    W(writer, "if ((__m & Vm" + g + ") != 0) { ref readonly var __sv = ref *(" + t + "*)(__r + Off" + g + "); if (__f" + g + ") " + kind.Decl.TypeName + ".Combine(ref __t" + g + ", in __sv); else { __t" + g + " = __sv; __f" + g + " = true; } }");
            }
            W(writer, "}");
            foreach (var kind in scalar)
                if (Lanes(kind.Decl))
                {
                    var g = kinds.IndexOf(kind);
                    W(writer, "__f" + g + " = (__any & Vm" + g + ") != 0;");
                }
        }

        static void EmitFusedRow(StringBuilder writer, IReadOnlyList<FusedSystem> systems, List<Shape> shapes, List<FusedKind> kinds, bool anyFloat, bool anyInt, bool anyPick, List<FusedKind> scalarSpans, bool hasPulses, bool fast, bool hits = false, bool exactCheck = false)
        {
            W(writer, "{");
            W(writer, hasPulses ? "uint __any = 0, __cell = 0;" : "uint __any = 0;");
            if (hits) W(writer, "var __nh = 0;");
            for (var g = 0; g < kinds.Count; g++)
                if (kinds[g].Span)
                    W(writer, kinds[g].Decl.ValueTypeName + " __t" + g + " = default; var __f" + g + " = false;");
            var all = kinds.FindAll(k => k.Span);
            W(writer, "if (" + Avx2 + ".IsAvx2Supported)");
            W(writer, "{");
            W(writer, "if (Vector)");
            W(writer, "{");
            W(writer, "var __hd = default(" + V256 + ");");
            if (anyFloat) W(writer, "var __fs = " + Avx + ".mm256_set1_ps(-0f);");
            if (anyInt) W(writer, "var __is = default(" + V256 + ");");
            foreach (var kind in kinds.FindAll(k => k.Lane == "pick"))
            {
                var g = kinds.IndexOf(kind);
                W(writer, "var __kk" + g + " = " + Avx + ".mm256_set1_epi32(-1);");
                W(writer, "var __br" + g + " = default(" + V256 + ");");
            }
            W(writer, "for (var __i = 0; __i < __n; __i++)");
            W(writer, "{");
            SlotHead(writer, true);
            W(writer, "var __w = " + Avx + ".mm256_load_si256(" + RowAt("__i") + ");");
            W(writer, "__hd = " + Avx2 + ".mm256_or_si256(__hd, __w);");
            if (hits) W(writer, "{ var __cv = " + Avx2 + ".mm256_permutevar8x32_epi32(__w, CellIndex).UInt0; __hits[__nh] = __cv; __nh += __cv != 0 ? 1 : 0; }");
            if (anyFloat) W(writer, "__fs = " + Avx + ".mm256_add_ps(__fs, " + Avx + ".mm256_and_ps(__w, FloatLanes));");
            if (anyInt) W(writer, "__is = " + Avx2 + ".mm256_add_epi32(__is, " + Avx2 + ".mm256_and_si256(__w, IntLanes));");
            foreach (var kind in kinds.FindAll(k => k.Lane == "pick"))
            {
                var g = kinds.IndexOf(kind);
                W(writer, "{");
                W(writer, "var __kb = " + Avx2 + ".mm256_or_si256(" + Avx2 + ".mm256_permutevar8x32_epi32(__w, KeyIndex" + g + "), " + Avx + ".mm256_set1_epi32(__i));");
                W(writer, "var __gt = " + Avx2 + ".mm256_cmpgt_epi32(__kb, __kk" + g + ");");
                W(writer, "__kk" + g + " = " + Avx2 + ".mm256_max_epi32(__kk" + g + ", __kb);");
                W(writer, "__br" + g + " = " + Avx2 + ".mm256_blendv_epi8(__br" + g + ", __w, __gt);");
                W(writer, "}");
            }
            W(writer, "}");
            W(writer, "__any = __hd.UInt0;");
            if (hasPulses) W(writer, "__cell = ((uint*)&__hd)[Cell >> 2];");
            for (var g = 0; g < kinds.Count; g++)
            {
                var kind = kinds[g];
                if (kind.Lane == "float")
                    W(writer, "__t" + g + " = ((float*)&__fs)[Off" + g + " >> 2]; __f" + g + " = (__any & Vm" + g + ") != 0;");
                else if (kind.Lane == "int")
                    W(writer, "__t" + g + " = ((" + kind.Decl.ValueTypeName + "*)&__is)[Off" + g + " >> 2]; __f" + g + " = (__any & Vm" + g + ") != 0;");
                else if (kind.Lane == "pick")
                {
                    W(writer, "__f" + g + " = __kk" + g + ".SInt0 >= 0;");
                    W(writer, "if (__f" + g + ") __t" + g + " = *(" + kind.Decl.ValueTypeName + "*)((byte*)&__br" + g + " + Off" + g + ");");
                }
            }
            if (scalarSpans.Count != 0) EmitScalarSpans(writer, scalarSpans, kinds, hasPulses, false, hits);
            W(writer, "}");
            W(writer, "else");
            W(writer, "{");
            EmitScalarSpans(writer, all, kinds, hasPulses, true, hits);
            W(writer, "}");
            W(writer, "}");
            W(writer, "else");
            W(writer, "{");
            EmitScalarSpans(writer, all, kinds, hasPulses, true, hits);
            W(writer, "}");
            if (exactCheck) W(writer, "if (__chunkExact && global::Tl.Unity.TlGeneratedDenseDispatch.HasExactPulses(__s)) { __sawExact = true; __exactNext = true; __cell = 0; }");
            if (fast)
            {
                for (var s = 0; s < systems.Count; s++)
                {
                    for (var g = 0; g < kinds.Count; g++)
                    {
                        var kind = kinds[g];
                        if (kind.System != s || !kind.Span) continue;
                        W(writer, "if (__f" + g + ") " + kind.Decl.TypeName + ".Apply(in __t" + g + ApplyArgs(shapes[s], s, kind.Decl.ApplyParams) + ");");
                        W(writer, "if ((__any & Lm" + g + ") != 0) { if (__row < 64) __n" + g + "_0 |= 1ul << __row; else __n" + g + "_1 |= 1ul << (__row - 64); }");
                    }
                    var pulses = kinds.FindAll(k => k.System == s && !k.Span);
                    if (pulses.Count == 0) continue;
                    W(writer, "if (__cell != 0)");
                    W(writer, "{");
                    foreach (var kind in pulses)
                    {
                        W(writer, "{");
                        if (hits) EmitHitApply(writer, kind, kinds.IndexOf(kind), ApplyArgs(shapes[s], s, kind.Decl.ApplyParams));
                        else EmitLaneApply(writer, kind, kinds.IndexOf(kind), ApplyArgs(shapes[s], s, kind.Decl.ApplyParams));
                        W(writer, "}");
                    }
                    W(writer, "}");
                }
                W(writer, "}");
                return;
            }
            for (var s = 0; s < systems.Count; s++)
            {
                var sysPulses = kinds.FindAll(k => k.System == s && !k.Span);
                if (sysPulses.Count != 0)
                {
                    W(writer, "if ((Skip >> " + s + " & 1) != 0)");
                    W(writer, "{");
                    foreach (var kind in sysPulses)
                    {
                        var g = kinds.IndexOf(kind);
                        W(writer, "if (__cell != 0 && __h" + g + " && (HandledLanes >> Kid" + g + " & 1) == 0)");
                        W(writer, "{");
                        W(writer, "if ((__fast >> Kid" + g + " & 1) != 0)");
                        W(writer, "{");
                        EmitLanePush(writer, g);
                        W(writer, "}");
                        W(writer, "else");
                        W(writer, "{");
                        EmitLaneSpill(writer, kind, g, false);
                        W(writer, "}");
                        W(writer, "}");
                    }
                    W(writer, "}");
                    W(writer, "else");
                }
                else W(writer, "if ((Skip >> " + s + " & 1) == 0)");
                W(writer, "{");
                for (var g = 0; g < kinds.Count; g++)
                {
                    var kind = kinds[g];
                    if (kind.System != s) continue;
                    var args = ApplyArgs(shapes[s], s, kind.Decl.ApplyParams);
                    if (kind.Span)
                    {
                        W(writer, "if (__ok" + g + " && " + BitOf("__e" + g) + ")");
                        W(writer, "{");
                        W(writer, "if (__f" + g + ") " + kind.Decl.TypeName + ".Apply(in __t" + g + args + ");");
                        W(writer, "if ((__any & Lm" + g + ") != 0) { if (__row < 64) __n" + g + "_0 |= 1ul << __row; else __n" + g + "_1 |= 1ul << (__row - 64); }");
                        W(writer, "}");
                    }
                    else EmitFusedEntries(writer, kind, g, args, Pulses(systems, kind));
                }
                for (var g = 0; g < kinds.Count; g++)
                {
                    var kind = kinds[g];
                    if (kind.System != s || kind.Span) continue;
                    var args = ApplyArgs(shapes[s], s, kind.Decl.ApplyParams);
                    W(writer, "if (__cell != 0 && __h" + g + " && (HandledLanes >> Kid" + g + " & 1) == 0 && " + BitOf("__e" + g) + ")");
                    W(writer, "{");
                    W(writer, "if ((__fast >> Kid" + g + " & 1) != 0)");
                    W(writer, "{");
                    W(writer, "if (__ok" + g + ")");
                    W(writer, "{");
                    EmitLaneApply(writer, kind, g, args);
                    W(writer, "}");
                    W(writer, "else");
                    W(writer, "{");
                    EmitLanePush(writer, g);
                    W(writer, "}");
                    W(writer, "}");
                    W(writer, "else if (!__ok" + g + ")");
                    W(writer, "{");
                    EmitLaneSpill(writer, kind, g, true);
                    W(writer, "}");
                    W(writer, "}");
                }
                W(writer, "}");
            }
            W(writer, "}");
        }

        static void EmitLaneWalk(StringBuilder writer, FusedKind kind, int g, string body)
        {
            W(writer, "for (var __i = 0; __i < __n; __i++)");
            W(writer, "{");
            SlotHead(writer, false);
            W(writer, "var __c = *(uint*)(" + RowAt("__i") + " + Cell);");
            W(writer, "if (__c == 0) continue;");
            W(writer, "var __st = Start" + g + " + (__c - 1);");
            W(writer, "for (var __p = __st[0]; __p < __st[1]; __p++)");
            W(writer, "{");
            W(writer, "ref readonly var __v = ref ((" + kind.Decl.ValueTypeName + "*)Values" + g + ")[__p];");
            W(writer, body);
            W(writer, "}");
            W(writer, "}");
        }

        static void EmitHitApply(StringBuilder writer, FusedKind kind, int g, string args)
        {
            var t = kind.Decl.ValueTypeName;
            if (!kind.Decl.Each) W(writer, t + " __pt = default; var __ph = false;");
            W(writer, "for (var __h = 0; __h < __nh; __h++)");
            W(writer, "{");
            W(writer, "var __st = Start" + g + " + (__hits[__h] - 1);");
            W(writer, "for (var __p = __st[0]; __p < __st[1]; __p++)");
            W(writer, "{");
            W(writer, "ref readonly var __v = ref ((" + t + "*)Values" + g + ")[__p];");
            W(writer, kind.Decl.Each ? kind.Decl.TypeName + ".Apply(in __v" + args + ");" : "if (__ph) " + kind.Decl.TypeName + ".Combine(ref __pt, in __v); else { __pt = __v; __ph = true; }");
            W(writer, "}");
            W(writer, "}");
            if (!kind.Decl.Each) W(writer, "if (__ph) " + kind.Decl.TypeName + ".Apply(in __pt" + args + ");");
        }

        static void EmitLaneApply(StringBuilder writer, FusedKind kind, int g, string args)
        {
            if (kind.Decl.Each)
            {
                EmitLaneWalk(writer, kind, g, kind.Decl.TypeName + ".Apply(in __v" + args + ");");
                return;
            }
            W(writer, kind.Decl.ValueTypeName + " __pt = default; var __ph = false;");
            EmitLaneWalk(writer, kind, g, "if (__ph) " + kind.Decl.TypeName + ".Combine(ref __pt, in __v); else { __pt = __v; __ph = true; }");
            W(writer, "if (__ph) " + kind.Decl.TypeName + ".Apply(in __pt" + args + ");");
        }

        static void EmitLanePush(StringBuilder writer, int g)
        {
            W(writer, "if (__ents == null) __ents = (Entity*)global::Unity.Collections.LowLevel.Unsafe.NativeArrayUnsafeUtility.GetUnsafeReadOnlyPtr(chunk.GetNativeArray(EntityHandle));");
            W(writer, "for (var __i = 0; __i < __n; __i++)");
            W(writer, "{");
            SlotHead(writer, false);
            W(writer, "var __c = *(uint*)(" + RowAt("__i") + " + Cell);");
            W(writer, "if (__c != 0) Index.PushDensePulse(Kid" + g + ", ThreadIndex, in chunk, __ents[__row], __row, (int)__c - 1, __s[__i].Timeline, (byte)__i);");
            W(writer, "}");
        }

        static void EmitLaneSpill(StringBuilder writer, FusedKind kind, int g, bool markHeld)
        {
            var entry = kind.Info.Entry;
            W(writer, "if (!__accReady" + g + ") { __acc" + g + " = chunk.GetBufferAccessor(ref Entry" + g + "); __accReady" + g + " = true; }");
            W(writer, "var __buf = __acc" + g + "[__row];");
            W(writer, "var __provenance = chunk.Has(ref ProvenanceHandle) ? chunk.GetBufferAccessor(ref ProvenanceHandle) : default;");
            W(writer, "var __side = new global::Tl.Unity.KindEntrySides(__provenance.Length == 0 ? default : __provenance[__row], Kid" + g + ");");
            W(writer, "var __at = 0;");
            W(writer, "var __was = __buf.Length;");
            W(writer, "for (var __i = 0; __i < __n; __i++)");
            W(writer, "{");
            SlotHead(writer, false);
            W(writer, "var __c = *(uint*)(" + RowAt("__i") + " + Cell);");
            W(writer, "if (__c == 0) continue;");
            W(writer, "var __st = Start" + g + " + (__c - 1);");
            W(writer, "var __cnt = __st[1] - __st[0];");
            W(writer, "if (__cnt <= 0) continue;");
            W(writer, "var __len = __buf.Length;");
            W(writer, "__buf.ResizeUninitialized(__len + __cnt);");
            W(writer, "__side.Insert(__at, __cnt);");
            W(writer, "var __data = (byte*)__buf.GetUnsafePtr();");
            W(writer, "global::Unity.Collections.LowLevel.Unsafe.UnsafeUtility.MemMove(__data + (long)(__at + __cnt) * sizeof(" + entry + "), __data + (long)__at * sizeof(" + entry + "), (long)(__len - __at) * sizeof(" + entry + "));");
            W(writer, "for (var __p = 0; __p < __cnt; __p++)");
            W(writer, "{");
            W(writer, "var __dst = __data + (long)(__at + __p) * sizeof(" + entry + ");");
            W(writer, "global::Unity.Collections.LowLevel.Unsafe.UnsafeUtility.MemClear(__dst, sizeof(" + entry + "));");
            W(writer, "*(global::Tl.KindEntry*)__dst = new global::Tl.KindEntry { Timeline = __s[__i].Timeline, Slot = (byte)__i, Flags = global::Tl.KindEntryFlags.Pulse | global::Tl.KindEntryFlags.Ready };");
            W(writer, "global::Tl.Unity.KindEntrySides.SetFiring((global::Tl.KindEntry*)__dst, " + kind.Info.FiringOffset + ", Index.PulseProvenance((int)__c - 1, __s[__i].Timeline));");
            W(writer, "*(" + kind.Decl.ValueTypeName + "*)(__dst + 8) = ((" + kind.Decl.ValueTypeName + "*)Values" + g + ")[__st[0] + __p];");
            W(writer, "}");
            W(writer, "__at += __cnt;");
            W(writer, "}");
            W(writer, "if (__at != 0)");
            W(writer, "{");
            W(writer, "Index.HeldBufferKinds[Kid" + g + "] = 1;");
            if (markHeld) W(writer, "global::System.Threading.Interlocked.Increment(ref Index.HeldSeen[Kid" + g + "]);");
            W(writer, "if (__was == 0) { if (!__actReady" + g + ") { __act" + g + " = chunk.GetEnabledMask(ref Active" + g + "); __actReady" + g + " = true; } __act" + g + "[__row] = true; }");
            W(writer, "}");
        }

        static void EmitFusedEntries(StringBuilder writer, FusedKind kind, int g, string args, string evaluator)
        {
            var t = kind.Decl.ValueTypeName;
            W(writer, "if (__ok" + g + " && " + BitOf("__e" + g) + ")");
            W(writer, "{");
            W(writer, "var __slow = (__fast >> Kid" + g + " & 1) == 0;");
            W(writer, "if (__slow || " + BitOf("__a" + g) + ")");
            W(writer, "{");
            W(writer, "if (!__accReady" + g + ") { __acc" + g + " = chunk.GetBufferAccessor(ref Entry" + g + "); __accReady" + g + " = true; }");
            W(writer, "var __buf = __acc" + g + "[__row];");
            W(writer, "var __provenance = chunk.Has(ref ProvenanceHandle) ? chunk.GetBufferAccessor(ref ProvenanceHandle) : default;");
            W(writer, "var __side = new global::Tl.Unity.KindEntrySides(__provenance.Length == 0 ? default : __provenance[__row], Kid" + g + ");");
            W(writer, "var __len = __buf.Length;");
            W(writer, "var __data = (byte*)__buf.GetUnsafePtr();");
            W(writer, "var __stride = sizeof(" + kind.Info.Entry + ");");
            W(writer, "for (var __batch = new global::Tl.KindBatch(__len == 0 ? 0 : __side.DeferredCount); __batch.Substep < 1; __batch.Advance())");
            W(writer, "{");
            if (!kind.Decl.Each) W(writer, t + " __pt = default; var __ph = false;");
            var apply = kind.Decl.Each
                ? kind.Decl.TypeName + ".Apply(in __v" + args + ");"
                : "if (__ph) " + kind.Decl.TypeName + ".Combine(ref __pt, in __v); else { __pt = __v; __ph = true; }";
            W(writer, "if (__batch.Substep == 0 && __slow && __cell != 0 && (HandledLanes >> Kid" + g + " & 1) == 0)");
            W(writer, "{");
            EmitLaneWalk(writer, kind, g, apply);
            W(writer, "}");
            W(writer, "for (var __j = 0; __j < __len; __j++)");
            W(writer, "{");
            W(writer, "var __en = (global::Tl.KindEntry*)(__data + (long)__j * __stride);");
            EmitBatchFilter(writer, "false");
            W(writer, t + " __v;");
            W(writer, "if (__en->Timeline == 0 || (__en->Flags & global::Tl.KindEntryFlags.Ready) != 0) __v = *(" + t + "*)((byte*)__en + 8);");
            W(writer, "else");
            W(writer, "{");
            W(writer, "if (__en->Owner != 0) continue;");
            W(writer, "var __prov = __side.Read(__j, __en, Index.FiringOffset(Kid" + g + "));");
            W(writer, "var __def = Index.StepInWindow(__en->Timeline, __en->Step, __prov.Tick);");
            W(writer, "if (__def == null || !default(" + evaluator + ").Evaluate(__en->Feeder, __def, Index.Timelines + (__en->Timeline - 1), __prov.Tick, __prov.Direction < 0, out __v)) continue;");
            W(writer, "}");
            W(writer, apply);
            W(writer, "}");
            if (!kind.Decl.Each) W(writer, "if (__ph) " + kind.Decl.TypeName + ".Apply(in __pt" + args + ");");
            W(writer, "}");
            W(writer, "if (__len != 0)");
            W(writer, "{");
            W(writer, "__buf.ResizeUninitialized(0);");
            W(writer, "__side.Clear();");
            W(writer, "if (!__actReady" + g + ") { __act" + g + " = chunk.GetEnabledMask(ref Active" + g + "); __actReady" + g + " = true; }");
            W(writer, "__act" + g + "[__row] = false;");
            W(writer, "}");
            W(writer, "if (__buf.Capacity > 0) __buf.TrimExcess();");
            W(writer, "}");
            W(writer, "}");
        }

        static void EmitFusedEntry(StringBuilder writer, IReadOnlyList<FusedSystem> systems, List<FusedKind> kinds, List<FusedColumn> columns)
        {
            var auto = systems[0].Model.Namespace == TlGenUnityGenerator.AutoNamespace;
            W(writer, (auto ? "internal" : "public") + " static partial class TimelineJobs");
            W(writer, "{");
            W(writer, "public unsafe struct Fused : global::Tl.Unity.ITlKindJobs");
            W(writer, "{");
            W(writer, "public bool DenseEnabled;");
            W(writer, "public ulong Skip;");
            for (var s = 0; s < systems.Count; s++)
                W(writer, "TimelineJobs." + systems[s].Model.SystemTypeName + " _system" + s + ";");
            W(writer, "EntityQuery _query;");
            W(writer, "EntityQuery _dense;");
            W(writer, "DynamicComponentTypeHandle _playback;");
            W(writer, "BufferTypeHandle<global::Tl.Unity.Playback> _playbackRW;");
            W(writer, "ComponentTypeHandle<global::Tl.Unity.TimelinePlaying> _playing;");
            W(writer, "EntityTypeHandle _entities;");
            W(writer, "BufferTypeHandle<global::Tl.Unity.KindEntryProvenance> _provenance;");
            W(writer, "ComponentTypeHandle<global::Tl.Unity.TimelineDenseChunk> _denseChunk;");
            W(writer, "ComponentTypeHandle<global::Tl.Unity.TimelineHorizon> _horizon;");
            foreach (var column in columns)
                W(writer, "ComponentTypeHandle<" + column.Type + "> _" + column.Handle + ";");
            for (var g = 0; g < kinds.Count; g++)
            {
                var info = kinds[g].Info;
                W(writer, "BufferTypeHandle<" + info.Entry + "> _entry" + g + ";");
                W(writer, "ComponentTypeHandle<" + info.Active + "> _active" + g + ";");
                W(writer, "ComponentTypeHandle<" + info.Enabled + "> _enabled" + g + ";");
            }
            W(writer, "public void Create(ref SystemState state)");
            W(writer, "{");
            W(writer, "DenseEnabled = true;");
            for (var s = 0; s < systems.Count; s++)
                W(writer, "_system" + s + " = TimelineJobs." + systems[s].Model.SystemTypeName + ".Create(ref state);");
            W(writer, "var builder = new EntityQueryBuilder(Allocator.Temp).WithAll<global::Tl.Unity.Playback>();");
            W(writer, "var any = new NativeList<ComponentType>(" + kinds.Count + ", Allocator.Temp);");
            foreach (var kind in kinds)
                W(writer, "any.Add(ComponentType.ReadWrite<" + kind.Info.Entry + ">());");
            W(writer, "builder.WithAny(ref any);");
            W(writer, "_query = builder.Build(ref state);");
            W(writer, "any.Dispose();");
            W(writer, "builder.Dispose();");
            W(writer, "_dense = new EntityQueryBuilder(Allocator.Temp).WithAll<global::Tl.Unity.TimelineDense>().WithOptions(EntityQueryOptions.IncludeSystems).Build(ref state);");
            W(writer, "_playback = state.GetDynamicComponentTypeHandle(ComponentType.ReadOnly<global::Tl.Unity.Playback>());");
            W(writer, "_playbackRW = state.GetBufferTypeHandle<global::Tl.Unity.Playback>(false);");
            W(writer, "_playing = state.GetComponentTypeHandle<global::Tl.Unity.TimelinePlaying>(true);");
            W(writer, "_entities = state.GetEntityTypeHandle();");
            W(writer, "_provenance = state.GetBufferTypeHandle<global::Tl.Unity.KindEntryProvenance>(false);");
            W(writer, "_denseChunk = state.GetComponentTypeHandle<global::Tl.Unity.TimelineDenseChunk>(false);");
            W(writer, "_horizon = state.GetComponentTypeHandle<global::Tl.Unity.TimelineHorizon>(false);");
            foreach (var column in columns)
                W(writer, "_" + column.Handle + " = state.GetComponentTypeHandle<" + column.Type + ">(" + (column.Writable ? "false" : "true") + ");");
            for (var g = 0; g < kinds.Count; g++)
            {
                var info = kinds[g].Info;
                W(writer, "_entry" + g + " = state.GetBufferTypeHandle<" + info.Entry + ">(false);");
                W(writer, "_active" + g + " = state.GetComponentTypeHandle<" + info.Active + ">(false);");
                W(writer, "_enabled" + g + " = state.GetComponentTypeHandle<" + info.Enabled + ">(true);");
            }
            W(writer, "}");
            W(writer, "public JobHandle Schedule(ref SystemState state, global::Tl.LibraryView view, global::Tl.Unity.KindIndex index, bool forward, JobHandle dependsOn)");
            W(writer, "{");
            W(writer, "var dense = index.Dense;");
            W(writer, "if (dense == null || !dense->Fits || (!DenseEnabled && !dense->Ready) || _dense.IsEmptyIgnoreFilter)");
            W(writer, "return ScheduleUnfused(ref state, view, index, forward, dependsOn);");
            W(writer, "var __dense = _dense.GetSingleton<global::Tl.Unity.TimelineDense>();");
            W(writer, "if (Skip == 0 && dense->WalkSequence == __dense.Sequence && (dense->Lanes & ~global::Tl.Unity.TlGeneratedDenseDispatch.Of(dense)->WalkedLanes) == 0) return ScheduleUnfused(ref state, view, index, forward, dependsOn);");
            for (var g = 0; g < kinds.Count; g++)
                W(writer, "var __kid" + g + " = index.KindOf(" + KindId(kinds[g].Info.Key) + ");");
            var spans = kinds.FindAll(k => k.Span);
            if (spans.Count != 0)
            {
                var needs = new List<string>();
                foreach (var kind in spans)
                    needs.Add("index.NeedsSpanValues(__kid" + kinds.IndexOf(kind) + ")");
                W(writer, "if (dense->Table == null && " + string.Join(" && ", needs) + ") { dependsOn.Complete(); var __fill = new TlFusedFill { Index = index }; index.SpanValues(__kid" + kinds.IndexOf(spans[0]) + ", ref __fill); }");
            }
            for (var s = 0; s < systems.Count; s++)
                W(writer, "var __job" + s + " = _system" + s + ".Prepare(ref state, view, index, forward, dependsOn);");
            var table = new List<string> { "dense->Table != null", "dense->CellLane >= 0", "dense->Stride == 32" };
            foreach (var kind in spans)
            {
                var g = kinds.IndexOf(kind);
                table.Add("(__kid" + g + " < 0 || index.Values[__kid" + g + "].Data == dense->Table)");
                if (kind.Lane == "pick") table.Add("(__kid" + g + " < 0 || dense->KeyLanes[__kid" + g + "] >= 0)");
            }
            for (var g = 0; g < kinds.Count; g++)
                if (!kinds[g].Span) table.Add("(__kid" + g + " < 0 || (*index.TablePulses >> __kid" + g + " & 1) != 0)");
            W(writer, "var __fits = " + string.Join(" && ", table) + ";");
            W(writer, "if (!__fits) return ScheduleUnfused(ref state, view, index, forward, dependsOn);");
            var hasOrdered = kinds.Exists(k => k.Ordered);
            W(writer, "var __spanKinds = 0ul;");
            W(writer, "var __laneKinds = 0ul;");
            if (hasOrdered) W(writer, "var __orderedLanes = 0ul;");
            for (var g = 0; g < kinds.Count; g++)
            {
                if (kinds[g].Span) W(writer, "if (__fits && __kid" + g + " >= 0 && __kid" + g + " < 64 && !index.PerEntity(__kid" + g + ")) __spanKinds |= 1ul << __kid" + g + ";");
                else W(writer, "if (__fits && __kid" + g + " >= 0 && __kid" + g + " < 64 && (*index.TablePulses >> __kid" + g + " & 1) != 0) { __laneKinds |= 1ul << __kid" + g + ";" + (kinds[g].Ordered ? " __orderedLanes |= 1ul << __kid" + g + ";" : "") + " }");
            }
            W(writer, "global::Tl.Unity.TlGeneratedDenseDispatch.Register(dense, DenseEnabled ? __spanKinds : 0ul, DenseEnabled ? __laneKinds : 0ul, " + (hasOrdered ? "DenseEnabled ? __orderedLanes : 0ul" : "0ul") + ");");
            W(writer, "var __items = global::Tl.Unity.FusedMixed.Allocate(_query.CalculateChunkCountWithoutFiltering(), out var __mixedCount);");
            W(writer, "_playback.Update(ref state);");
            W(writer, "_playing.Update(ref state);");
            W(writer, "_entities.Update(ref state);");
            W(writer, "_provenance.Update(ref state);");
            W(writer, "_denseChunk.Update(ref state);");
            foreach (var column in columns)
                W(writer, "_" + column.Handle + ".Update(ref state);");
            for (var g = 0; g < kinds.Count; g++)
            {
                W(writer, "_entry" + g + ".Update(ref state);");
                W(writer, "_active" + g + ".Update(ref state);");
                W(writer, "_enabled" + g + ".Update(ref state);");
            }
            W(writer, "var __floats = default(" + V256 + ");");
            W(writer, "var __ints = default(" + V256 + ");");
            for (var g = 0; g < kinds.Count; g++)
            {
                if (kinds[g].Lane == "float") W(writer, "if (__fits && __kid" + g + " >= 0) ((uint*)&__floats)[index.Values[__kid" + g + "].Front >> 2] = ~0u;");
                if (kinds[g].Lane == "int") W(writer, "if (__fits && __kid" + g + " >= 0) ((uint*)&__ints)[index.Values[__kid" + g + "].Front >> 2] = ~0u;");
            }
            var hasPulses = kinds.Exists(k => !k.Span);
            W(writer, "var __clock = __dense.Clock;");
            W(writer, "var __step = forward ? 1 : -1;");
            if (hasPulses) W(writer, "var __handledLanes = 0ul;");
            W(writer, "if (__fits)");
            W(writer, "{");
            W(writer, "var __dispatch = global::Tl.Unity.TlGeneratedDenseDispatch.Of(dense);");
            W(writer, "if (dense->WalkSequence != __dense.Sequence) { dense->WalkSequence = __dense.Sequence; __dispatch->WalkedLanes = 0; }");
            if (hasPulses)
            {
                W(writer, "__handledLanes = __dispatch->WalkedLanes;");
                W(writer, "var __allLanes = 0ul;");
                for (var g = 0; g < kinds.Count; g++)
                {
                    if (kinds[g].Span) continue;
                    W(writer, "if (__kid" + g + " >= 0 && __kid" + g + " < 64) __allLanes |= 1ul << __kid" + g + ";");
                }
                W(writer, "__dispatch->WalkedLanes |= __allLanes;");
            }
            W(writer, "}");
            W(writer, "var job = new TlFusedChunkJob");
            W(writer, "{");
            W(writer, "Index = index,");
            W(writer, "Half = __fits ? dense->Table + (forward ? 0 : (long)dense->Rows * dense->Stride) : null,");
            W(writer, "Stride = (uint)(__fits ? dense->Stride : 32),");
            W(writer, "Clock = __clock,");
            W(writer, "Sequence = __dense.Sequence,");
            W(writer, "Vector = __fits,");
            W(writer, "Skip = Skip,");
            if (hasPulses) W(writer, "HandledLanes = __handledLanes,");
            W(writer, "Leave = __fits && dense->Leave != null ? dense->Leave + (forward ? 0 : dense->Rows) : null,");
            W(writer, "Step = __step,");
            W(writer, "From = (ushort)(__clock - __step),");
            W(writer, "Next = (ushort)(__clock + __step),");
            W(writer, "DenseChunkHandle = _denseChunk,");
            W(writer, "Cell = __fits ? dense->CellLane : 0,");
            W(writer, "CellIndex = new " + V256 + "(__fits ? dense->CellLane >> 2 : 0),");
            W(writer, "FloatLanes = __floats,");
            W(writer, "IntLanes = __ints,");
            W(writer, "PlaybackHandle = _playback,");
            W(writer, "PlayingHandle = _playing,");
            W(writer, "EntityHandle = _entities,");
            W(writer, "ProvenanceHandle = _provenance,");
            W(writer, "Mixed = __items,");
            W(writer, "MixedCount = __mixedCount,");
            foreach (var column in columns)
                W(writer, column.Handle + " = _" + column.Handle + ",");
            for (var g = 0; g < kinds.Count; g++)
            {
                W(writer, "Entry" + g + " = _entry" + g + ",");
                W(writer, "Active" + g + " = _active" + g + ",");
                W(writer, "Enabled" + g + " = _enabled" + g + ",");
                W(writer, "Kid" + g + " = __fits ? __kid" + g + " : -1,");
                if (kinds[g].Span)
                {
                    W(writer, "Off" + g + " = __fits && __kid" + g + " >= 0 ? index.Values[__kid" + g + "].Front : 0,");
                    W(writer, "Lm" + g + " = __fits && __kid" + g + " >= 0 ? 1u << index.Values[__kid" + g + "].Shift : 0u,");
                    W(writer, "Vm" + g + " = __fits && __kid" + g + " >= 0 ? 1u << (index.Values[__kid" + g + "].Shift + (forward ? 1 : 2)) : 0u,");
                    if (kinds[g].Lane == "pick")
                    {
                        W(writer, "Key" + g + " = __fits && __kid" + g + " >= 0 ? dense->KeyLanes[__kid" + g + "] : 0,");
                        W(writer, "KeyIndex" + g + " = new " + V256 + "(__fits && __kid" + g + " >= 0 ? dense->KeyLanes[__kid" + g + "] >> 2 : 0),");
                    }
                }
                else
                {
                    W(writer, "Start" + g + " = __fits && __kid" + g + " >= 0 ? index.PulseValuesTable[__kid" + g + "].Start : null,");
                    W(writer, "Values" + g + " = __fits && __kid" + g + " >= 0 ? index.PulseValuesTable[__kid" + g + "].Data : null,");
                }
            }
            W(writer, "};");
            W(writer, "var __dep = job.ScheduleParallel(_query, dependsOn);");
            for (var s = 0; s < systems.Count; s++)
            {
                W(writer, "if ((Skip >> " + s + " & 1) == 0)");
                W(writer, "{");
                W(writer, "__dep = new " + systems[s].Model.SystemTypeName + "MixedJob { Job = __job" + s + ", Items = __items }.Schedule(__mixedCount, 1, __dep);");
                W(writer, "__dep = _system" + s + ".Pulses(ref state, index, __dep);");
                W(writer, "}");
            }
            W(writer, "return new global::Tl.Unity.FusedFreeJob { Items = __items, Count = __mixedCount }.Schedule(__dep);");
            W(writer, "}");
            W(writer, "JobHandle ScheduleUnfused(ref SystemState state, global::Tl.LibraryView view, global::Tl.Unity.KindIndex index, bool forward, JobHandle dependsOn)");
            W(writer, "{");
            W(writer, "var __space = _dense.IsEmptyIgnoreFilter ? default : _dense.GetSingleton<global::Tl.Unity.TimelineDense>();");
            W(writer, "if (__space.Space != null)");
            W(writer, "{");
            W(writer, "_playbackRW.Update(ref state);");
            W(writer, "_horizon.Update(ref state);");
            W(writer, "_denseChunk.Update(ref state);");
            W(writer, "dependsOn = new TlFusedSettleJob { Space = __space.Space, Clock = __space.Clock, PlaybackHandle = _playbackRW, HorizonHandle = _horizon, SettleChunkHandle = _denseChunk }.ScheduleParallel(_query, dependsOn);");
            W(writer, "}");
            for (var s = 0; s < systems.Count; s++)
                W(writer, "if ((Skip >> " + s + " & 1) == 0) dependsOn = _system" + s + ".Schedule(ref state, view, index, forward, dependsOn);");
            W(writer, "return dependsOn;");
            W(writer, "}");
            W(writer, "}");
            W(writer, "}");
        }
    }
}
