extern alias dotnetgen;

using System.Collections.Immutable;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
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
        Assert.Contains("__pulsedLo |= 1ul << __row", job, StringComparison.Ordinal);
        Assert.Contains("__pulsedHi |= 1ul << (__row - 64)", job, StringComparison.Ordinal);
        Assert.Contains("__ib &= ~(__iw == 0 ? __pulsedLo : __pulsedHi);", job, StringComparison.Ordinal);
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
    public void SpanSystemReadsPackedTotalsAndKeepsPulseCodeOut()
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
        Assert.DoesNotContain(sources, s => s.Name == "TlUnity.DenseDispatch.g.cs");
        var fused = Assert.Single(sources, s => s.Name == "TlUnity.Fused.g.cs").Text;
        Assert.DoesNotContain("IJobChunk", fused, StringComparison.Ordinal);
        Assert.DoesNotContain("TablePulses", fused, StringComparison.Ordinal);
        Assert.Contains("lanes.Add(&value, &value, 8);", fused, StringComparison.Ordinal);
        Assert.Contains("global::Tl.Unity.KindDense.Lanes(dense, kind, lanes, false);", fused, StringComparison.Ordinal);
        Assert.Contains("global::Tl.Unity.KindDense.Register(index.Dense, DenseEnabled ? spans : 0ul, DenseEnabled ? pulses : 0ul);", fused, StringComparison.Ordinal);
        var job = Assert.Single(sources, s => s.Name == "TlUnity.MoveSystem.g.cs").Text;
        Assert.Contains("Pack = global::Tl.Unity.KindPackView.Of(in _dense, in index, forward, 0ul)", job, StringComparison.Ordinal);
        Assert.Contains("__pk.Read(__kid, __hits, __values);", job, StringComparison.Ordinal);
        Assert.Contains("__cnt = Pack.Settle(__run, __cnt, __copy);", job, StringComparison.Ordinal);
        foreach (var pulse in new[] { "EntityHandle", "ThreadIndex", "HeldSeen", "Pack.Lanes", "PulseCell", ".Owe(" })
            Assert.DoesNotContain(pulse, job, StringComparison.Ordinal);
    }

    [Fact]
    public void PulseSystemsDeliverPackedPulsesAndTheFacadeSchedulesThemInOrder()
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
        Assert.Contains("new global::Tl.KindLanes(1, true, sizeof(int))", fused, StringComparison.Ordinal);
        Assert.Contains("global::Tl.Unity.KindDense.Lanes(dense, kind, lanes, true);", fused, StringComparison.Ordinal);
        Assert.Contains("(*index.TablePulses >> kind0 & 1) != 0", fused, StringComparison.Ordinal);
        var order = new[]
        {
            "if ((Skip >> 0 & 1) == 0) _system0.Tables(ref index, dependsOn);",
            "if ((Skip >> 1 & 1) == 0) _system1.Tables(ref index, dependsOn);",
            "Register(in index);",
            "if ((Skip >> 0 & 1) == 0) dependsOn = _system0.Schedule(",
            "if ((Skip >> 1 & 1) == 0) dependsOn = _system1.Schedule(",
        }.Select(step => fused.IndexOf(step, StringComparison.Ordinal)).ToArray();
        Assert.True(order[0] >= 0);
        Assert.Equal(order.Order(), order);
        var job = Assert.Single(sources, s => s.Name == "TlUnity.HitSystem.g.cs").Text;
        Assert.Contains("(Pack.Lanes >> __kid & 1) == 0", job, StringComparison.Ordinal);
        Assert.Contains("__pk.Owe(__kid, __rows, ref Index, ThreadIndex, in chunk, EntityHandle, ref PlaybackHandle);", job, StringComparison.Ordinal);
        Assert.Contains("Interlocked.Increment(ref Index.HeldSeen[__kid0])", job, StringComparison.Ordinal);
        Assert.Contains("KindPackView.Of(in _dense, in index, forward, ((uint)__id0 < 64u ? 1ul << __id0 : 0ul))", job, StringComparison.Ordinal);
        Assert.DoesNotContain("Settle(", job, StringComparison.Ordinal);
    }

    [Fact]
    public void PulseKindsShareOneJobUntilTwoOfThemTouchTheSameComponent()
    {
        static string Kind(string name, string apply) => $$"""
                [TimelineKind(Accepts = KindEntries.Pulses)]
                public struct {{name}}Kind
                {
                    public static void Combine(ref int total, in int next) => total += next;
                    public static void Apply({{apply}};
                }

                [TlClip("PulseGroups/{{name}}")]
                public struct {{name}}Clip { public int Amount; }

            """;
        static string Track(string name, string system) => $$"""
                [TimelineSystemMember(typeof({{system}}))]
                public struct {{name}}Track : ITlTrack<{{name}}Clip>
                {
                    [Pulse(typeof({{name}}Kind), On = ClipEvent.Start)]
                    public static int Start(in TlFrame<{{name}}Clip> frame) => frame.Clip.Amount;
                }

            """;
        var source = """
            using System;
            using Tl;

            namespace PulseGroups
            {
                [TlState]
                public partial struct Health { public int Value; }

                [TlState]
                public partial struct Mana { public int Value; }

                [TlState]
                public partial struct Score { public int Value; }

            """
            + Kind("Hit", "in int total, ref Health health) => health.Value -= total") + Track("Hit", "LifeSystem")
            + Kind("Mend", "in int total, ref Mana mana) => mana.Value += total") + Track("Mend", "LifeSystem")
            + Kind("Rot", "in int total, in Mana mana, ref Health health) => health.Value -= total * mana.Value") + Track("Rot", "LifeSystem")
            + Kind("Win", "in int total, ref Score score) => score.Value += total") + Track("Win", "ScoreSystem")
            + """
                [TimelineSystem]
                public ref partial struct LifeSystem
                {
                    public Span<Health> Health;
                    public Span<Mana> Mana;
                }

                [TimelineSystem]
                public ref partial struct ScoreSystem
                {
                    public Span<Score> Score;
                }
            }
            """;
        var sources = RunUnity(source);
        var own = Assert.Single(sources, s => s.Name == "TlUnity.LifeSystem.g.cs").Text;
        var fused = Assert.Single(sources, s => s.Name == "TlUnity.Fused.g.cs").Text;
        Assert.Equal(new[] { 2, 1 }, KindsOfEachJob(own, "LifeSystemPulsesJob_"));
        Assert.Equal(new[] { 2, 2 }, KindsOfEachJob(fused, "TlFusedPulsesJob0_"));

        static int[] KindsOfEachJob(string text, string name) => text.Split("public unsafe struct " + name).Skip(1)
            .Select(job => job[..job.IndexOf("public void Execute", StringComparison.Ordinal)].Split(" Pulse").Length - 1).ToArray();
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
    public void OnlyPlainArithmeticApplyGetsAVectorLoop()
    {
        const string source = """
            using System;
            using Tl;

            namespace ApplyLoops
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

                [TlClip("ApplyLoops/Peek")]
                public struct PeekClip { public int Threshold; }

                [TlClip("ApplyLoops/Heal")]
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
        var sources = RunUnity(source);
        var peek = Assert.Single(sources, s => s.Name == "TlUnity.PeekSystem.g.cs").Text;
        Assert.DoesNotContain("KindPackRows.Spread(", peek, StringComparison.Ordinal);
        Assert.Contains("ApplyLoops.PeekKind.Apply(in __t[__row], in __c0[__row], ref __c1[__row]);", peek, StringComparison.Ordinal);
        var heal = Assert.Single(sources, s => s.Name == "TlUnity.HealSystem.g.cs").Text;
        Assert.Contains("KindPackRows.Spread(__hits, __count, __on);", heal, StringComparison.Ordinal);
        Assert.Contains("ApplyLoops.HealKind.Apply(in __t[__row], ref __n0);", heal, StringComparison.Ordinal);
        Assert.Contains("__c0[__row].@Value = __on[__row] != 0 ? __n0.@Value : __o0.@Value;", heal, StringComparison.Ordinal);
    }

    const string PackedGame = """
        using Tl;
        namespace Packed
        {
            [TlState] public partial struct Lamp { public float Light; }
            [TlClip("Packed/Glow")] public struct GlowClip { public float Amount; }
            [TlKind(COMBINE)]
            public struct GlowKind
            {
                public static void Combine(ref float total, in float next) => total += next;
                public static void Apply(in float total, ref Lamp lamp) => lamp.Light += total;
            }
            public struct GlowTrack : ITlTrack<GlowClip>
            {
                [Feeds(typeof(GlowKind))] public static float Evaluate(in TlFrame<GlowClip> frame) => frame.Clip.Amount;
            }
        }
        """;

    const string PackedRows = """
        [assembly: Tl.Unity.TlPackedRows]
        namespace Tl.Unity
        {
            [System.AttributeUsage(System.AttributeTargets.Assembly)]
            public sealed class TlPackedRowsAttribute : System.Attribute { }
        }
        """;

    [Fact]
    public void TheGeneratedSystemPacksItsRowsWhenTheAssemblyAsksForIt()
    {
        var game = PackedGame.Replace("COMBINE", "Combine = KindCombine.Sum", StringComparison.Ordinal);
        var plain = RunUnity(game);
        Assert.DoesNotContain(plain, s => s.Name == "TlUnity.Fused.g.cs");
        Assert.DoesNotContain("TimelineJobs.Fused", plain.Single(s => s.Name == "TlUnity.AutoSystem.g.cs").Text, StringComparison.Ordinal);

        var packed = RunUnity(game, PackedRows);
        Assert.Contains("KindDense.Register(", packed.Single(s => s.Name == "TlUnity.Fused.g.cs").Text, StringComparison.Ordinal);
        Assert.DoesNotContain(packed, s => s.Text.Contains("public static partial class TimelineJobs", StringComparison.Ordinal));
        Assert.Contains("global::Tl.Generated.TimelineJobs.Fused _jobs;", packed.Single(s => s.Name == "TlUnity.AutoSystem.g.cs").Text, StringComparison.Ordinal);
        Assert.Contains(packed, s => s.Name != "TlUnity.Fused.g.cs" && s.Text.Contains("KindPackRows", StringComparison.Ordinal));
    }

    [Fact]
    public void AKindThatCannotPackSaysWhyAndKeepsTheExactPath()
    {
        var parse = new CSharpParseOptions(LanguageVersion.Latest);
        const string stubs = "namespace Unity.Entities { public interface IComponentData { } }";
        var sources = new[] { stubs, PackedGame.Replace("(COMBINE)", "", StringComparison.Ordinal), PackedRows };
        var compilation = CSharpCompilation.Create("Hello.Unity", sources.Select((text, i) => CSharpSyntaxTree.ParseText(text, parse, $"Source{i}.cs")), References(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));
        var driver = CSharpGeneratorDriver.Create([new TlGenUnityGenerator().AsSourceGenerator()], parseOptions: parse).RunGenerators(compilation);
        var warning = Assert.Single(driver.GetRunResult().Diagnostics, diagnostic => diagnostic.Id == "TLUNITY9110");
        Assert.Contains("declares no Combine", warning.GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.DoesNotContain("TimelineJobs.Fused", GeneratedMap(driver)["TlUnity.AutoSystem.g.cs"], StringComparison.Ordinal);
    }

    const string ReadsTicks = """
        namespace Hud
        {
            public static class Readout
            {
                public static int Raw(Tl.Unity.Playback[] slots) => slots[0].Tick;
                public static ref ushort Held(ref Tl.Unity.Playback slot) => ref slot.Tick;
                public static unsafe int Read(Tl.Playback* slots) => slots[0].Tick;
                public static Tl.Unity.Playback Made(ushort at) { var slot = new Tl.Unity.Playback { Tick = at }; slot.Tick = at; return slot; }
                public static string Name() => nameof(Tl.Unity.Playback.Tick);
            }
        }
        """;

    const string Slots = "namespace Unity.Entities { public interface IComponentData { } } namespace Tl.Unity { public struct Playback { public ushort Timeline; public ushort Tick; } }";

    [Fact]
    public async Task ARawTickReadWarnsInAGameThatPacksItsRows()
    {
        var game = PackedGame.Replace("COMBINE", "Combine = KindCombine.Sum", StringComparison.Ordinal);
        Assert.Empty(await TickWarnings(Generated("Game", Slots, game, ReadsTicks)));
        var warnings = await TickWarnings(Generated("Game", Slots, game, PackedRows, ReadsTicks));
        Assert.Equal(["slots[0].Tick", "slot.Tick"], warnings.Select(static w => w.Location.SourceTree!.GetText().ToString(w.Location.SourceSpan)));
        Assert.All(warnings, static w => Assert.Contains("'Game' packs its rows. Read ticks with TimelineTicks.Read.", w.GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("[assembly: System.Reflection.AssemblyMetadata(\"Tl.PacksRows\", \"1\")]", 2)]
    [InlineData("[assembly: System.Reflection.AssemblyMetadata(\"Author\", \"1\")]", 0)]
    public async Task ARawTickReadWarnsWhereAReferencedAssemblyPacksItsRows(string attribute, int count)
    {
        var library = Compiled("Library", [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)], attribute, Slots);
        var hud = Compiled("Hud", [library.ToMetadataReference()], ReadsTicks);
        Assert.Equal(count, (await TickWarnings(hud)).Length);
    }

    static CSharpCompilation Compiled(string name, IEnumerable<MetadataReference> more, params string[] sources)
        => CSharpCompilation.Create(name, sources.Select(static (text, i) => CSharpSyntaxTree.ParseText(text, new CSharpParseOptions(LanguageVersion.Latest), $"Source{i}.cs")), References().AddRange(more),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));

    static Compilation Generated(string name, params string[] sources)
    {
        CSharpGeneratorDriver.Create([new TlGenUnityGenerator().AsSourceGenerator()], parseOptions: new CSharpParseOptions(LanguageVersion.Latest)).RunGeneratorsAndUpdateCompilation(Compiled(name, [], sources), out var output, out _);
        return output;
    }

    static async Task<ImmutableArray<Diagnostic>> TickWarnings(Compilation compilation)
    {
        var found = await compilation.WithAnalyzers([new PlaybackTickAnalyzer()]).GetAnalyzerDiagnosticsAsync();
        Assert.All(found, static d => Assert.Equal("TLUNITY9112", d.Id));
        return [.. found.OrderBy(static d => d.Location.SourceSpan.Start)];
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
