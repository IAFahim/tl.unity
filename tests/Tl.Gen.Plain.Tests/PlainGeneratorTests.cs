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
