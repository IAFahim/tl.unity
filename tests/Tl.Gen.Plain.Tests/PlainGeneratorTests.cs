extern alias dotnetgen;

using System.Collections.Immutable;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Tl.Gen.Unity;
using Tl.Gen.Tlb;
using Xunit;

namespace Tl.Gen.Plain.Tests;

public sealed class PlainGeneratorTests
{
    const string ZeroConfig = """
        using Tl;

        namespace Hello
        {
            [TlClip("Hello/Teleport")]
            public struct TeleportClip
            {
                public float Distance;
                public bool ComeBack;
            }

            public struct TeleportTrack : ITlTrack<TeleportClip>
            {
                [Pulse(typeof(TeleportKind), On = ClipEvent.Start)]
                public static float JumpAtClipStart(in TlFrame<TeleportClip> frame) => frame.Direction * frame.Clip.Distance;

                [Pulse(typeof(TeleportKind), On = ClipEvent.End)]
                public static float ReturnAtClipEnd(in TlFrame<TeleportClip> frame) => frame.Clip.ComeBack ? -frame.Direction * frame.Clip.Distance : 0f;
            }

            [TlKind(Accepts = KindEntries.Pulses, Mode = KindMode.Each)]
            public struct TeleportKind
            {
                public static void Apply(in float jumpDistance, ref Teleported player) => player.Offset += jumpDistance;
            }

            [TlState]
            public partial struct Teleported
            {
                public float Offset;
            }
        }
        """;

    const string Trigger = """
        namespace Hello
        {
            [Tl.TimelineSystem]
            public ref partial struct HelloSystem
            {
            }
        }
        """;

    const string Plain = """
        namespace Hello
        {
            public struct Health
            {
                public float Value;
            }
        }
        """;

    [Fact]
    public void ZeroConfigAssemblyGetsTheSameSourcesAsTheDotNetGenerator()
    {
        var plain = Run(new TlGenPlainGenerator(), ZeroConfig);
        Assert.NotEmpty(plain);
        Assert.Contains(plain, source => source.Text.Contains("TlAuto_Hello_Game", StringComparison.Ordinal));
        Assert.Equal(Run(new dotnetgen::Tl.Gen.CSharp.TimelineIncrementalGenerator(), ZeroConfig), plain);
    }

    [Fact]
    public void AssemblyWithATimelineSystemGetsTheSameSourcesAsTheDotNetGenerator()
    {
        var plain = Run(new TlGenPlainGenerator(), ZeroConfig, Trigger);
        Assert.NotEmpty(plain);
        Assert.Equal(Run(new dotnetgen::Tl.Gen.CSharp.TimelineIncrementalGenerator(), ZeroConfig, Trigger), plain);
    }

    [Fact]
    public void AssemblyWithoutTimelineDeclarationsGetsNothing()
    {
        Assert.Empty(Run(new TlGenPlainGenerator(), Plain));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void APragmaSuppressesWarningsInTheDeclaringTree(bool unity)
    {
        const string declaration = """
            using Tl;
            [TlState] public partial struct Position
            {
            #pragma warning disable TLGEN114
                public float Unused;
            #pragma warning restore TLGEN114
            }
            """;
        var parse = CSharpParseOptions.Default;
        var other = CSharpSyntaxTree.ParseText(Plain, parse, "Shared.cs");
        var declared = CSharpSyntaxTree.ParseText(declaration, parse, "Shared.cs");
        var compilation = CSharpCompilation.Create("DiagnosticGame", [other, declared], References(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, reportSuppressedDiagnostics: true));
        IIncrementalGenerator generator = unity ? new TlGenUnityGenerator() : new TlGenPlainGenerator();
        var driver = CSharpGeneratorDriver.Create([generator.AsSourceGenerator()], parseOptions: parse).RunGenerators(compilation);
        var warning = Assert.Single(driver.GetRunResult().Diagnostics, diagnostic => diagnostic.Id == "TLGEN114");
        Assert.True(warning.IsSuppressed);
        Assert.Same(declared, warning.Location.SourceTree);
        Assert.Equal("Unused", declared.GetText().ToString(warning.Location.SourceSpan));

        var activeDeclaration = declaration.Replace("#pragma", "// #pragma", StringComparison.Ordinal);
        var active = CSharpSyntaxTree.ParseText(activeDeclaration, parse, "Shared.cs");
        driver = driver.RunGenerators(compilation.ReplaceSyntaxTree(declared, active));
        warning = Assert.Single(driver.GetRunResult().Diagnostics, diagnostic => diagnostic.Id == "TLGEN114");
        Assert.False(warning.IsSuppressed);
        Assert.Same(active, warning.Location.SourceTree);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void APragmaCannotSuppressAnInvalidKindError(bool unity)
    {
        const string declaration = """
            using Tl;
            #pragma warning disable TLGEN116
            [TlKind(Combine = KindCombine.Or)] public struct GaugeKind
            {
                public static void Combine(ref float total, in float next) { }
                public static void Apply(in float total) { }
            }
            """;
        var tree = CSharpSyntaxTree.ParseText(declaration, path: "Gauge.cs");
        var compilation = CSharpCompilation.Create("DiagnosticGame", [tree], References(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        IIncrementalGenerator generator = unity ? new TlGenUnityGenerator() : new TlGenPlainGenerator();
        var result = CSharpGeneratorDriver.Create(generator).RunGenerators(compilation).GetRunResult();
        var error = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Id == "TLGEN116");
        Assert.Equal(DiagnosticSeverity.Error, error.Severity);
        Assert.Contains(WellKnownDiagnosticTags.NotConfigurable, error.Descriptor.CustomTags);
        Assert.False(error.IsSuppressed);
        Assert.Same(tree, error.Location.SourceTree);
        Assert.Empty(result.GeneratedTrees);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MixedKindsExcludeDeliveredPulsesFromTheSameTickIdlePass(bool each)
    {
        const string source = """
            using Tl;
            namespace Mixed
            {
                [TlState] public partial struct Input { public int Value; }
                [TlKind(Accepts = KindEntries.Both)]
                public struct Cue
                {
                    public static void Combine(ref int total, in int next) => total += next;
                    public static void Apply(in int value, ref Input input) => input.Value += value;
                    public static void Idle(ref Input input) => input.Value = -1;
                }
                [TlClip("Mixed/Tap")] public struct TapClip { public int Value; }
                public struct TapTrack : ITlTrack<TapClip>
                {
                    [Pulse(typeof(Cue), On = ClipEvent.Start)]
                    public static int Start(in TlFrame<TapClip> frame) => frame.Clip.Value;
                }
                [TlClip("Mixed/Hold")] public struct HoldClip { public int Value; }
                public struct HoldTrack : ITlTrack<HoldClip>
                {
                    [Feeds(typeof(Cue))]
                    public static int Hold(in TlFrame<HoldClip> frame) => frame.Clip.Value;
                }
            }
            """;
        string domain = each ? source.Replace("KindEntries.Both", "KindEntries.Both, Mode = KindMode.Each")
            .Replace("public static void Combine(ref int total, in int next) => total += next;", "") : source;
        var job = Assert.Single(RunUnity(domain), s => s.Text.Contains("global::Mixed.Cue.Idle(", StringComparison.Ordinal)).Text;
        Assert.Contains("__pulsed.ULong0 |= 1ul << __row", job, StringComparison.Ordinal);
        Assert.Contains("__pulsed.ULong1 |= 1ul << (__row - 64)", job, StringComparison.Ordinal);
        Assert.Contains("__ib &= ~(__iw == 0 ? __pulsed.ULong0 : __pulsed.ULong1);", job, StringComparison.Ordinal);
        Assert.Contains("__active[__row] = __listed;", job, StringComparison.Ordinal);
        var withoutIdle = domain.Replace("public static void Idle(ref Input input) => input.Value = -1;", "");
        Assert.DoesNotContain(RunUnity(withoutIdle), s => s.Text.Contains("__pulsed", StringComparison.Ordinal));
    }

    [Fact]
    public void APausedBothKindKeepsItsLastValueWhenReenabled()
    {
        const string host = """
            using Tl;
            using AutoKinds;

            public static class PausedBothHost
            {
                public static unsafe bool[] Play(byte[] library)
                {
                    using var world = new TimelineWorld(library);
                    using var players = new PlaybackTable(1);
                    using var kinds = new KindStore(world, players);
                    var kind = kinds.IndexOf("AutoKinds.DoubleJumpWithIdleKind");
                    var trace = new bool[5];
                    players.Start(0, 1);
                    trace[0] = Step();
                    players.Pause(0, 1);
                    trace[1] = Step();
                    kinds.Table(kind)->SetEnabled(0, false);
                    trace[2] = Step();
                    kinds.Table(kind)->SetEnabled(0, true);
                    trace[3] = Step();
                    players.Stop(0, 1);
                    trace[4] = Step();
                    return trace;

                    bool Step()
                    {
                        world.Tick(players);
                        new Tl.Generated.TlAuto_PausedBoth().Run(world, players);
                        return kinds.Column<Abilities>()[0].CanDoubleJumpWithIdle;
                    }
                }
            }
            """;
        using var resource = typeof(PlainGeneratorTests).Assembly.GetManifestResourceStream("AutoKinds.cs")!;
        using var reader = new StreamReader(resource);
        var parse = new CSharpParseOptions(LanguageVersion.Latest);
        var compilation = CSharpCompilation.Create("PausedBoth",
            [CSharpSyntaxTree.ParseText(reader.ReadToEnd(), parse), CSharpSyntaxTree.ParseText(host, parse)],
            References(), new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));
        CSharpGeneratorDriver.Create([new TlGenPlainGenerator().AsSourceGenerator()], parseOptions: parse)
            .RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);
        Assert.DoesNotContain(diagnostics, diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning);
        using var image = new MemoryStream();
        var emitted = output.Emit(image);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
        image.Position = 0;
        var assembly = AssemblyLoadContext.Default.LoadFromStream(image);
        var clip = assembly.GetType("AutoKinds.DoubleJumpClip", throwOnError: true)!;
        var track = new TypedTrack { Type = typeof(TlNoSettings<>).MakeGenericType(clip) };
        track.Clips.Add(new TypedClip { Type = clip, Start = 0, End = 60, Data = [1] });
        var timeline = new TypedTimeline { Name = "PausedDoubleJump", Duration = 60, Tracks = { track } };
        var manifest = LibraryBake.Manifest([timeline.Name], ["move"], 60);
        var tlb = LibraryBake.BakeTyped(timeline, manifest);
        var part = new LibraryPart { Name = timeline.Name, Tlb = tlb, Kinds = LibraryBake.KindPayload(timeline.Name, tlb, LibraryBake.Kinds([assembly])) };
        var library = LibraryAssembler.Assemble([part], 60, new LibrarySettings { ChannelCount = 1, StackDepth = 1, MaxInlineBytes = 64 });
        var play = assembly.GetType("PausedBothHost", throwOnError: true)!.GetMethod("Play")!.CreateDelegate<Func<byte[], bool[]>>();

        Assert.Equal(new[] { true, true, true, true, false }, play(library));
    }

    [Fact]
    public void SpanOnlyFusedJobOmitsPulseCellAndExactChecks()
    {
        const string source = """
            using System;
            using Tl;

            namespace SpanOnly
            {
                [TlState]
                public partial struct Motion { public float X; }

                [TimelineKind(Combine = KindCombine.Sum)]
                public struct MoveKind
                {
                    public static void Combine(ref float total, in float next) => total += next;
                    public static void Apply(in float total, ref Motion motion) => motion.X += total;
                }

                [TlClip("SpanOnly/Move")]
                public struct MoveClip { public float Step; }

                [TimelineSystemMember(typeof(MoveSystem))]
                public struct MoveTrack : ITlTrack<MoveClip>
                {
                    [Feeds(typeof(MoveKind))]
                    public static float Evaluate(in TlFrame<MoveClip> frame) => frame.Clip.Step;
                }

                [TimelineSystem]
                public ref partial struct MoveSystem
                {
                    public Span<Motion> Motions;
                }
            }
            """;
        var sources = RunUnity(source);
        var fused = Assert.Single(sources, s => s.Name == "TlUnity.Fused.g.cs").Text;
        Assert.DoesNotContain("HandledLanes", fused, StringComparison.Ordinal);
        Assert.DoesNotContain("__orderedLanes", fused, StringComparison.Ordinal);
        Assert.DoesNotContain("HasExactPulses", fused, StringComparison.Ordinal);
        Assert.DoesNotContain("__chunkExact", fused, StringComparison.Ordinal);
        Assert.DoesNotContain("__cell", fused, StringComparison.Ordinal);
        Assert.DoesNotContain("+ Cell)", fused, StringComparison.Ordinal);
        Assert.DoesNotContain("HeldSeen", fused, StringComparison.Ordinal);
        var chunkMeta = fused.IndexOf("HasChunkComponent(ref DenseChunkHandle)", StringComparison.Ordinal);
        Assert.True(chunkMeta >= 0);
        Assert.Equal(chunkMeta, fused.LastIndexOf("HasChunkComponent(ref DenseChunkHandle)", StringComparison.Ordinal));
    }

    [Fact]
    public void PulseFusedJobGatesExactPulsesPerChunkBumpsHeldSeenAndTracksWalkedLanes()
    {
        const string source = """
            using System;
            using Tl;

            namespace PulseFused
            {
                [TlState]
                public partial struct Health { public int Value; }

                [TlState]
                public partial struct Observed { public int Value; }

                [TimelineKind(Accepts = KindEntries.Pulses)]
                public struct HitKind
                {
                    public static void Combine(ref int total, in int next) => total += next;
                    public static void Apply(in int total, ref Health health) => health.Value -= total;
                }

                [TimelineKind(Combine = KindCombine.Sum)]
                public struct WatchKind
                {
                    public static void Combine(ref int total, in int next) => total += next;
                    public static void Apply(in int total, in Health health, ref Observed observed) => observed.Value = health.Value;
                }

                [TlClip("PulseFused/Hit")]
                public struct HitClip { public int Amount; }

                [TlClip("PulseFused/Watch")]
                public struct WatchClip { }

                [TimelineSystemMember(typeof(HitSystem))]
                public struct HitTrack : ITlTrack<HitClip>
                {
                    [Pulse(typeof(HitKind), On = ClipEvent.Start)]
                    public static int Start(in TlFrame<HitClip> frame) => frame.Clip.Amount;
                }

                [TimelineSystemMember(typeof(WatchSystem))]
                public struct WatchTrack : ITlTrack<WatchClip>
                {
                    [Feeds(typeof(WatchKind))]
                    public static int Evaluate(in TlFrame<WatchClip> frame) => 1;
                }

                [TimelineSystem]
                public ref partial struct HitSystem
                {
                    public Span<Health> Health;
                }

                [TimelineSystem]
                public ref partial struct WatchSystem
                {
                    public ReadOnlySpan<Health> Health;
                    public Span<Observed> Observed;
                }
            }
            """;
        var sources = RunUnity(source);
        var fused = Assert.Single(sources, s => s.Name == "TlUnity.Fused.g.cs").Text;
        Assert.Contains("TlGeneratedDenseDispatch.ExactPulses", fused, StringComparison.Ordinal);
        Assert.Contains("TlGeneratedDenseDispatch.OrderValid", fused, StringComparison.Ordinal);
        Assert.Contains("GetOrderVersion()", fused, StringComparison.Ordinal);
        Assert.Contains("!__chunkExact", fused, StringComparison.Ordinal);
        Assert.Contains("Index.HeldSeen", fused, StringComparison.Ordinal);
        Assert.Contains("WalkedLanes", fused, StringComparison.Ordinal);
        Assert.Contains("if (Skip == 0 && dense->WalkSequence == __dense.Sequence && (dense->Lanes & ~global::Tl.Unity.TlGeneratedDenseDispatch.Of(dense)->WalkedLanes) == 0", fused, StringComparison.Ordinal);
        Assert.Contains("HandledLanes", fused, StringComparison.Ordinal);
        Assert.Contains("if ((Skip >> 0 & 1) != 0)", fused, StringComparison.Ordinal);
        Assert.Contains("if (__cell != 0 && __h0 && (HandledLanes >> Kid0 & 1) == 0)", fused, StringComparison.Ordinal);
        Assert.Contains("__orderedLanes |= 1ul << __kid0;", fused, StringComparison.Ordinal);
        var chunkMeta = fused.IndexOf("HasChunkComponent(ref DenseChunkHandle)", StringComparison.Ordinal);
        Assert.True(chunkMeta >= 0);
        Assert.Equal(chunkMeta, fused.LastIndexOf("HasChunkComponent(ref DenseChunkHandle)", StringComparison.Ordinal));
        var first = fused.IndexOf("HasExactPulses", StringComparison.Ordinal);
        Assert.True(first >= 0);
        Assert.Equal(first, fused.LastIndexOf("HasExactPulses", StringComparison.Ordinal));
    }

    [Fact]
    public void TlStateToggleInvalidatesCachedDirectColumnsForKindlessAndKindedSystems()
    {
        const string unityStubs = """
            namespace Unity.Entities
            {
                public interface IComponentData { }
            }
            """;
        const string systemsSource = """
            using System;
            using Tl;

            namespace Demo
            {
                [TimelineKind(Combine = KindCombine.Sum)]
                public struct StepKind
                {
                    public static void Combine(ref int total, in int next) => total += next;
                    public static void Apply(in int total, ref Stat stat) => stat.Value += total;
                }

                [TlClip("Demo/Step")]
                public struct StepClip { public int Delta; }

                [TimelineSystemMember(typeof(KindedSystem))]
                public struct StepTrack : ITlTrack<StepClip>
                {
                    [Feeds(typeof(StepKind))]
                    public static int Evaluate(in TlFrame<StepClip> frame) => frame.Clip.Delta;
                }

                [TimelineSystem]
                public ref partial struct KindedSystem
                {
                    public Span<Stat> Stats;
                }

                [TimelineSystem]
                public ref partial struct KindlessSystem
                {
                    public Span<Stat> Stats;
                }
            }
            """;
        const string plainState = """
            namespace Demo
            {
                public partial struct Stat { public int Value; }
            }
            """;
        const string directState = """
            namespace Demo
            {
                [Tl.TlState]
                public partial struct Stat { public int Value; }
            }
            """;
        var parse = new CSharpParseOptions(LanguageVersion.Latest);
        var stubsTree = CSharpSyntaxTree.ParseText(unityStubs, parse, "Stubs.cs");
        var systemsTree = CSharpSyntaxTree.ParseText(systemsSource, parse, "Systems.cs");
        var plainTree = CSharpSyntaxTree.ParseText(plainState, parse, "State.cs");
        var directTree = CSharpSyntaxTree.ParseText(directState, parse, "State.cs");
        var compilation = CSharpCompilation.Create(
            "Demo.Game",
            [stubsTree, systemsTree, plainTree],
            References(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));
        GeneratorDriver driver = CSharpGeneratorDriver.Create([new TlGenUnityGenerator().AsSourceGenerator()], parseOptions: parse);

        driver = driver.RunGenerators(compilation);
        var initial = GeneratedMap(driver);
        Assert.DoesNotContain("TlUnity.States.g.cs", initial.Keys);
        Assert.Contains("public struct KindlessSystem_StatsData : IComponentData", initial["TlUnity.KindlessSystem.g.cs"], StringComparison.Ordinal);
        Assert.Contains("public struct KindedSystem_StatsData : IComponentData", initial["TlUnity.KindedSystem.g.cs"], StringComparison.Ordinal);
        Assert.Contains("KindlessSystem_StatsData", initial["TlUnity.Registration.g.cs"], StringComparison.Ordinal);
        Assert.Contains("KindedSystem_StatsData", initial["TlUnity.Registration.g.cs"], StringComparison.Ordinal);

        compilation = compilation.ReplaceSyntaxTree(plainTree, directTree);
        driver = driver.RunGenerators(compilation);
        var enabled = GeneratedMap(driver);
        Assert.Contains("partial struct Stat : global::Unity.Entities.IComponentData", enabled["TlUnity.States.g.cs"], StringComparison.Ordinal);
        Assert.Contains("public struct KindlessSystem_StatsData : IComponentData", enabled["TlUnity.KindlessSystem.g.cs"], StringComparison.Ordinal);
        Assert.Contains("ComponentTypeHandle<KindlessSystem_StatsData> StatsHandle", enabled["TlUnity.KindlessSystem.g.cs"], StringComparison.Ordinal);
        Assert.Contains("public struct KindedSystem_StatsData : IComponentData", enabled["TlUnity.KindedSystem.g.cs"], StringComparison.Ordinal);
        Assert.Contains("ComponentTypeHandle<KindedSystem_StatsData> StatsHandle", enabled["TlUnity.KindedSystem.g.cs"], StringComparison.Ordinal);
        Assert.Contains("ComponentTypeHandle<global::Demo.Stat>", enabled["TlUnity.KindedSystem.g.cs"], StringComparison.Ordinal);
        Assert.Contains("global::Demo.Stat", enabled["TlUnity.Registration.g.cs"], StringComparison.Ordinal);
        Assert.Contains("KindlessSystem_StatsData", enabled["TlUnity.Registration.g.cs"], StringComparison.Ordinal);
        Assert.Contains("KindedSystem_StatsData", enabled["TlUnity.Registration.g.cs"], StringComparison.Ordinal);

        var wrapperTrees = new[] { enabled["TlUnity.KindlessSystem.g.cs"], enabled["TlUnity.KindedSystem.g.cs"] }
            .Select(source => CSharpSyntaxTree.ParseText(source, parse).GetRoot().DescendantNodes()
                .OfType<Microsoft.CodeAnalysis.CSharp.Syntax.StructDeclarationSyntax>()
                .Single(node => node.Identifier.ValueText.EndsWith("_StatsData", StringComparison.Ordinal)))
            .Select(wrapper => CSharpSyntaxTree.ParseText("using Unity.Entities; namespace Demo { " + wrapper + " }", parse));
        var caller = CSharpSyntaxTree.ParseText("""
            using Demo;
            public static class MainCompatibleCaller
            {
                public static int Read(KindlessSystem_StatsData first, KindedSystem_StatsData second)
                    => first.Value.Value + second.Value.Value;
            }
            """, parse);
        var callerProbe = CSharpCompilation.Create("MainCompatibleCaller",
            wrapperTrees.Concat([stubsTree, plainTree, caller]), References(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        Assert.Empty(callerProbe.GetDiagnostics());

        compilation = compilation.ReplaceSyntaxTree(directTree, plainTree);
        driver = driver.RunGenerators(compilation);
        var reverted = GeneratedMap(driver);
        Assert.DoesNotContain("TlUnity.States.g.cs", reverted.Keys);
        Assert.Contains("public struct KindlessSystem_StatsData : IComponentData", reverted["TlUnity.KindlessSystem.g.cs"], StringComparison.Ordinal);
        Assert.Contains("public struct KindedSystem_StatsData : IComponentData", reverted["TlUnity.KindedSystem.g.cs"], StringComparison.Ordinal);
        Assert.Contains("KindlessSystem_StatsData", reverted["TlUnity.Registration.g.cs"], StringComparison.Ordinal);
        Assert.Contains("KindedSystem_StatsData", reverted["TlUnity.Registration.g.cs"], StringComparison.Ordinal);
    }

    [Fact]
    public void FusedOrderedLanesTracksCrossSystemColumnHazardsOnly()
    {
        const string disjoint = """
            using System;
            using Tl;

            namespace DisjointFused
            {
                [TlState]
                public partial struct Health { public int Value; }

                [TlState]
                public partial struct Stamina { public int Value; }

                [TimelineKind(Accepts = KindEntries.Pulses)]
                public struct HitKind
                {
                    public static void Combine(ref int total, in int next) => total += next;
                    public static void Apply(in int total, ref Health health) => health.Value -= total;
                }

                [TimelineKind(Accepts = KindEntries.Pulses)]
                public struct TireKind
                {
                    public static void Combine(ref int total, in int next) => total += next;
                    public static void Apply(in int total, ref Stamina stamina) => stamina.Value -= total;
                }

                [TlClip("DisjointFused/Hit")]
                public struct HitClip { public int Amount; }

                [TlClip("DisjointFused/Tire")]
                public struct TireClip { public int Amount; }

                [TimelineSystemMember(typeof(HitSystem))]
                public struct HitTrack : ITlTrack<HitClip>
                {
                    [Pulse(typeof(HitKind), On = ClipEvent.Start)]
                    public static int Start(in TlFrame<HitClip> frame) => frame.Clip.Amount;
                }

                [TimelineSystemMember(typeof(TireSystem))]
                public struct TireTrack : ITlTrack<TireClip>
                {
                    [Pulse(typeof(TireKind), On = ClipEvent.Start)]
                    public static int Start(in TlFrame<TireClip> frame) => frame.Clip.Amount;
                }

                [TimelineSystem]
                public ref partial struct HitSystem
                {
                    public Span<Health> Health;
                }

                [TimelineSystem]
                public ref partial struct TireSystem
                {
                    public Span<Stamina> Stamina;
                }
            }
            """;
        var disjointFused = Assert.Single(RunUnity(disjoint), s => s.Name == "TlUnity.Fused.g.cs").Text;
        Assert.DoesNotContain("__orderedLanes", disjointFused, StringComparison.Ordinal);
        Assert.Contains("TlGeneratedDenseDispatch.Register(dense, DenseEnabled ? __spanKinds : 0ul, DenseEnabled ? __laneKinds : 0ul, 0ul);", disjointFused, StringComparison.Ordinal);

        const string warHazard = """
            using System;
            using Tl;

            namespace WarFused
            {
                [TlState]
                public partial struct Health { public int Value; }

                [TlState]
                public partial struct Shield { public int Value; }

                [TimelineKind(Accepts = KindEntries.Pulses)]
                public struct PeekKind
                {
                    public static void Combine(ref int total, in int next) => total += next;
                    public static void Apply(in int total, in Health health, ref Shield shield) => shield.Value += health.Value > total ? 1 : 0;
                }

                [TimelineKind(Combine = KindCombine.Sum)]
                public struct HealKind
                {
                    public static void Combine(ref int total, in int next) => total += next;
                    public static void Apply(in int total, ref Health health) => health.Value += total;
                }

                [TlClip("WarFused/Peek")]
                public struct PeekClip { public int Threshold; }

                [TlClip("WarFused/Heal")]
                public struct HealClip { public int Amount; }

                [TimelineSystemMember(typeof(PeekSystem))]
                public struct PeekTrack : ITlTrack<PeekClip>
                {
                    [Pulse(typeof(PeekKind), On = ClipEvent.Start)]
                    public static int Start(in TlFrame<PeekClip> frame) => frame.Clip.Threshold;
                }

                [TimelineSystemMember(typeof(HealSystem))]
                public struct HealTrack : ITlTrack<HealClip>
                {
                    [Feeds(typeof(HealKind))]
                    public static int Evaluate(in TlFrame<HealClip> frame) => frame.Clip.Amount;
                }

                [TimelineSystem]
                public ref partial struct PeekSystem
                {
                    public ReadOnlySpan<Health> Health;
                    public Span<Shield> Shield;
                }

                [TimelineSystem]
                public ref partial struct HealSystem
                {
                    public Span<Health> Health;
                }
            }
            """;
        var warFused = Assert.Single(RunUnity(warHazard), s => s.Name == "TlUnity.Fused.g.cs").Text;
        Assert.Contains("__orderedLanes |= 1ul << __kid0;", warFused, StringComparison.Ordinal);
        Assert.Contains("TlGeneratedDenseDispatch.Register(dense, DenseEnabled ? __spanKinds : 0ul, DenseEnabled ? __laneKinds : 0ul, DenseEnabled ? __orderedLanes : 0ul);", warFused, StringComparison.Ordinal);
    }

    static Dictionary<string, string> GeneratedMap(GeneratorDriver driver)
    {
        return driver.GetRunResult().Results
            .SelectMany(static result => result.GeneratedSources)
            .ToDictionary(
                static source => source.HintName,
                static source => source.SourceText.ToString().Replace("\r\n", "\n"),
                StringComparer.Ordinal);
    }

    static IReadOnlyList<(string Name, string Text)> RunUnity(params string[] sources)
    {
        const string unityStubs = """
            namespace Unity.Entities
            {
                public interface IComponentData { }
            }
            """;
        var parse = new CSharpParseOptions(LanguageVersion.Latest);
        var trees = sources.Select((text, index) => CSharpSyntaxTree.ParseText(text, parse, $"Source{index}.cs"))
            .Prepend(CSharpSyntaxTree.ParseText(unityStubs, parse, "UnityStubs.cs"));
        var compilation = CSharpCompilation.Create(
            "Hello.Unity",
            trees,
            References(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));
        var driver = CSharpGeneratorDriver.Create([new TlGenUnityGenerator().AsSourceGenerator()], parseOptions: parse)
            .RunGenerators(compilation);
        var result = driver.GetRunResult();
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        return result.Results
            .SelectMany(static r => r.GeneratedSources)
            .Select(static s => (s.HintName, s.SourceText.ToString().Replace("\r\n", "\n")))
            .OrderBy(static s => s.HintName, StringComparer.Ordinal)
            .ToList();
    }

    static IReadOnlyList<(string Name, string Text)> Run(IIncrementalGenerator generator, params string[] sources)
    {
        var parse = new CSharpParseOptions(LanguageVersion.Latest);
        var compilation = CSharpCompilation.Create(
            "Hello.Game",
            sources.Select((text, index) => CSharpSyntaxTree.ParseText(text, parse, $"Source{index}.cs")),
            References(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));
        var driver = CSharpGeneratorDriver.Create([generator.AsSourceGenerator()], parseOptions: parse).RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);
        Assert.DoesNotContain(diagnostics, diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        Assert.DoesNotContain(output.GetDiagnostics(), diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        return driver.GetRunResult().Results
            .SelectMany(static result => result.GeneratedSources)
            .Select(static source => (source.HintName, source.SourceText.ToString().Replace("\r\n", "\n")))
            .OrderBy(static source => source.HintName, StringComparer.Ordinal)
            .ToList();
    }

    static ImmutableArray<MetadataReference> References()
    {
        var platform = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator);
        return [.. platform.Select(static path => (MetadataReference)MetadataReference.CreateFromFile(path)), MetadataReference.CreateFromFile(typeof(Tl.TlKindAttribute).Assembly.Location)];
    }
}
