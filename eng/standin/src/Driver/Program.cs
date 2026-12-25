using System.Collections.Immutable;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Emit;
using Microsoft.CodeAnalysis.Text;

namespace StandIn.Build;

sealed class Unit
{
    public string Name = "";
    public string Folder = "";
    public string[] References = Array.Empty<string>();
    public List<string> Files = new();
    public string[] Rsp = Array.Empty<string>();
    public bool Unsafe;
    public byte[] Image;
    public bool Failed;
    public int Errors;
    public bool Loose;
}

static class Program
{
    static readonly string[] Defines =
    {
        "UNITY_EDITOR", "UNITY_EDITOR_64", "UNITY_64", "UNITY_INCLUDE_TESTS", "UNITY_BURST_EXPERIMENTAL_LOOP_INTRINSICS", "UNITY_2022_3_OR_NEWER", "UNITY_6000_0_OR_NEWER", "UNITY_7000_0_OR_NEWER", "ENABLE_UNITY_COLLECTIONS_CHECKS", "ENABLE_UNITY_BURST", "UNITY_STANDALONE", "TL_STANDIN", "NET"
    };

    static int Main(string[] args)
    {
        var watch = Stopwatch.StartNew();
        var root = Path.GetFullPath(args[0]);
        var output = Path.GetFullPath(args[1]);
        var standin = Path.GetFullPath(args[2]);
        var targets = args[3].Split(',', StringSplitOptions.RemoveEmptyEntries);
        var warn = args.Contains("--warn");
        var extra = args.Where(static a => a.StartsWith("--define=")).SelectMany(static a => a.Substring(9).Split(',')).ToArray();
        var skip = args.Where(static a => a.StartsWith("--skip=")).SelectMany(static a => a.Substring(7).Split(',')).ToArray();
        var package = Path.Combine(root, "com.tl.unity");
        if (!Directory.Exists(package)) return Fail("no com.tl.unity in " + root);
        if (Directory.Exists(output)) Directory.Delete(output, true);
        Directory.CreateDirectory(output);
        var units = Units(package, skip);
        var order = new List<Unit>();
        var heavy = new HashSet<string> { "Tl.Unity.Editor", "Tl.Unity.Tracks", "Tl.Unity.Tracks.Editor", "Unity.Timeline" };
        foreach (var asked in targets)
        {
            var target = asked.TrimEnd('?');
            if (asked != target && units.TryGetValue(target, out var loose))
            {
                loose.Loose = true;
                loose.References = loose.References.Where(r => !heavy.Contains(r)).ToArray();
            }
            if (!units.TryGetValue(target, out var unit))
            {
                Console.WriteLine("note: " + target + " is not in this root, left out");
                continue;
            }
            Visit(unit, units, order);
        }
        var platform = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")).Split(Path.PathSeparator)
            .Where(static p => Path.GetFileName(p).StartsWith("System.") && !Path.GetFileName(p).StartsWith("System.Private.") || Path.GetFileName(p) is "mscorlib.dll" or "netstandard.dll" or "System.dll" or "System.Private.CoreLib.dll" or "Microsoft.CSharp.dll")
            .Select(static p => (MetadataReference)MetadataReference.CreateFromFile(p)).ToList();
        platform.Add(MetadataReference.CreateFromFile(standin));
        var other = args.Where(static a => a.StartsWith("--generator=")).Select(static a => a.Substring(12)).LastOrDefault() ?? Environment.GetEnvironmentVariable("STANDIN_GENERATOR");
        if (!string.IsNullOrEmpty(other)) Console.WriteLine("note: using the generator of " + other);
        var generatorTask = Task.Run(() => Generator(string.IsNullOrEmpty(other) ? package : Path.Combine(Path.GetFullPath(other), "com.tl.unity")));
        var parsed = order.AsParallel().ToDictionary(static u => u, u => Parse(u, extra));
        ISourceGenerator[] generators = null;
        IIncrementalGenerator[] incremental = null;
        var made = generatorTask.Result;
        if (made == null) Console.WriteLine("FAILED: the generator did not compile (its .csproj must list every tl file it needs; --generator=<other tl.unity root> uses another checkout's generator); only assemblies without generated code are compiled");
        var lost = made == null;
        made ??= Array.Empty<Type>();
        generators = made.Where(static t => typeof(ISourceGenerator).IsAssignableFrom(t)).Select(static t => (ISourceGenerator)Activator.CreateInstance(t)).ToArray();
        incremental = made.Where(static t => typeof(IIncrementalGenerator).IsAssignableFrom(t)).Select(static t => (IIncrementalGenerator)Activator.CreateInstance(t)).ToArray();
        analyzers = made.Where(static t => typeof(DiagnosticAnalyzer).IsAssignableFrom(t)).Select(static t => (DiagnosticAnalyzer)Activator.CreateInstance(t)).ToImmutableArray();
        var errors = 0;
        var tasks = new Dictionary<Unit, Task>();
        foreach (var unit in order)
        {
            var needs = unit.References.Where(units.ContainsKey).Select(r => units[r]).Where(tasks.ContainsKey).ToArray();
            tasks[unit] = Task.WhenAll(needs.Select(n => tasks[n])).ContinueWith(_ =>
            {
                if (lost && unit.References.Contains("Tl.Unity")) unit.Failed = true;
                else Compile(unit, units, parsed[unit], platform, generators, incremental, output, warn);
            }, TaskScheduler.Default);
        }
        Task.WaitAll(tasks.Values.ToArray());
        errors = order.Sum(static u => u.Errors);
        var failed = order.Where(static u => u.Failed).Select(static u => u.Name).ToArray();
        Console.WriteLine(failed.Length == 0
            ? "built " + order.Count + " assemblies in " + watch.Elapsed.TotalSeconds.ToString("F1") + " s: " + string.Join(", ", order.Select(static u => u.Name))
            : "FAILED: " + (lost ? "generator, " : "") + errors + " errors in " + string.Join(", ", failed));
        return failed.Length == 0 && !lost ? 0 : 1;
    }

    static int Fail(string text)
    {
        Console.WriteLine("FAILED: " + text);
        return 1;
    }

    static void Visit(Unit unit, Dictionary<string, Unit> units, List<Unit> order)
    {
        if (order.Contains(unit)) return;
        foreach (var reference in unit.References)
            if (units.TryGetValue(reference, out var needed)) Visit(needed, units, order);
        order.Add(unit);
    }

    static Dictionary<string, Unit> Units(string package, string[] skip)
    {
        var units = new Dictionary<string, Unit>();
        var folders = new Dictionary<string, Unit>();
        foreach (var file in Directory.GetFiles(package, "*.asmdef", SearchOption.AllDirectories))
        {
            if (file.Contains("~" + Path.DirectorySeparatorChar)) continue;
            using var json = JsonDocument.Parse(File.ReadAllText(file));
            var body = json.RootElement;
            var folder = Path.GetDirectoryName(file);
            var unit = new Unit
            {
                Name = body.GetProperty("name").GetString(),
                Folder = folder,
                References = body.TryGetProperty("references", out var references) ? references.EnumerateArray().Select(static r => r.GetString()).ToArray() : Array.Empty<string>(),
                Unsafe = body.TryGetProperty("allowUnsafeCode", out var allowed) && allowed.GetBoolean(),
            };
            var rsp = Path.Combine(folder, "csc.rsp");
            if (File.Exists(rsp)) unit.Rsp = File.ReadAllLines(rsp).Select(static l => l.Trim()).Where(static l => l.Length != 0 && !l.StartsWith('#')).ToArray();
            units[unit.Name] = unit;
            folders[folder] = unit;
        }
        foreach (var file in Directory.GetFiles(package, "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains("~" + Path.DirectorySeparatorChar)) continue;
            var local = Path.GetRelativePath(package, file).Replace('\\', '/');
            if (skip.Any(s => local == s || local.StartsWith(s.TrimEnd('/') + "/", StringComparison.Ordinal))) continue;
            for (var folder = Path.GetDirectoryName(file); folder != null && folder.Length >= package.Length; folder = Path.GetDirectoryName(folder))
                if (folders.TryGetValue(folder, out var unit)) { unit.Files.Add(file); break; }
        }
        foreach (var unit in units.Values) unit.Files.Sort(StringComparer.Ordinal);
        return units;
    }

    static CSharpParseOptions Options(Unit unit, string[] extra)
    {
        var version = LanguageVersion.CSharp9;
        var defines = new List<string>(Defines);
        defines.AddRange(extra);
        foreach (var line in unit.Rsp)
        {
            var language = Regex.Match(line, "^[-/]langversion:(.+)$", RegexOptions.IgnoreCase);
            if (language.Success) LanguageVersionFacts.TryParse(language.Groups[1].Value, out version);
            var define = Regex.Match(line, "^[-/](define|d):(.+)$", RegexOptions.IgnoreCase);
            if (define.Success) defines.AddRange(define.Groups[2].Value.Split(';', ','));
        }
        return CSharpParseOptions.Default.WithLanguageVersion(version.MapSpecifiedToEffectiveVersion()).WithPreprocessorSymbols(defines);
    }

    static List<SyntaxTree> Parse(Unit unit, string[] extra)
    {
        var options = Options(unit, extra);
        return unit.Files.AsParallel().AsOrdered().Select(file => CSharpSyntaxTree.ParseText(SourceText.From(File.ReadAllText(file), Encoding.UTF8), options, file)).ToList();
    }

    static ImmutableArray<DiagnosticAnalyzer> analyzers;

    static void Compile(Unit unit, Dictionary<string, Unit> units, List<SyntaxTree> trees, List<MetadataReference> platform, ISourceGenerator[] generators, IIncrementalGenerator[] incremental, string output, bool warn)
    {
        var closure = new List<Unit>();
        foreach (var reference in unit.References)
            if (units.TryGetValue(reference, out var needed)) Visit(needed, units, closure);
        var broken = closure.FirstOrDefault(static c => c.Failed);
        if (broken != null)
        {
            unit.Failed = true;
            lock (Console.Out) Console.WriteLine(unit.Name + ": not compiled, " + broken.Name + " failed");
            return;
        }
        var references = new List<MetadataReference>(platform);
        references.AddRange(unit.References.Where(units.ContainsKey).Select(r => units[r]).Where(static c => c.Image != null).Select(static c => (MetadataReference)MetadataReference.CreateFromImage(c.Image)));
        var hidden = unit.References.Where(units.ContainsKey).ToHashSet();
        references.AddRange(closure.Where(c => !hidden.Contains(c.Name) && c.Image != null).Select(static c => (MetadataReference)MetadataReference.CreateFromImage(c.Image, MetadataReferenceProperties.Assembly.WithAliases(new[] { "indirect_" + Regex.Replace(c.Name, "[^A-Za-z0-9]", "_") }))));
        var nullable = unit.Rsp.Any(static l => l.Contains("nullable:enable")) ? NullableContextOptions.Enable : NullableContextOptions.Disable;
        var quiet = unit.Rsp.Where(static l => l.StartsWith("-nowarn:")).SelectMany(static l => l.Substring(8).Split(',')).ToDictionary(static k => k, static _ => ReportDiagnostic.Suppress);
        foreach (var id in new[] { "CS0436", "CS1701", "CS1702", "CS8632", "CS0649", "CS0169", "CS8500", "SYSLIB0011", "SYSLIB0050", "SYSLIB0051" }) quiet[id] = ReportDiagnostic.Suppress;
        var compile = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true, optimizationLevel: OptimizationLevel.Release, nullableContextOptions: nullable, specificDiagnosticOptions: quiet, concurrentBuild: true, metadataImportOptions: MetadataImportOptions.Public);
        var compilation = CSharpCompilation.Create(unit.Name, trees, references, compile);
        var diagnostics = new List<Diagnostic>();
        var generated = 0;
        if (unit.Name == "Tl.Unity" || closure.Any(static c => c.Name == "Tl.Unity"))
        {
            var all = generators.Concat(incremental.Select(static g => g.AsSourceGenerator())).ToArray();
            var driver = CSharpGeneratorDriver.Create(all, parseOptions: trees.Count == 0 ? null : (CSharpParseOptions)trees[0].Options).RunGenerators(compilation);
            var result = driver.GetRunResult();
            diagnostics.AddRange(result.Diagnostics);
            foreach (var failure in result.Results.Where(static r => r.Exception != null))
                diagnostics.Add(Diagnostic.Create(new DiagnosticDescriptor("GEN", "generator", "the generator threw: {0}", "gen", DiagnosticSeverity.Error, true), Location.None, failure.Exception.ToString()));
            var folder = Path.Combine(output, "gen", unit.Name);
            foreach (var source in result.Results.SelectMany(static r => r.GeneratedSources))
            {
                Directory.CreateDirectory(folder);
                var file = Path.Combine(folder, source.HintName);
                var text = source.SourceText.ToString();
                File.WriteAllText(file, text);
                compilation = compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(SourceText.From(text, Encoding.UTF8), (CSharpParseOptions)trees[0].Options, file));
                generated++;
            }
            var registration = compilation.SyntaxTrees.SelectMany(static t => t.GetText().Lines.Count < 5000 && t.FilePath.EndsWith("Registration.g.cs", StringComparison.Ordinal) ? Regex.Matches(t.ToString(), @"class (TlUnityTypeRegistration_\w+)").Select(static m => m.Groups[1].Value) : Array.Empty<string>()).ToArray();
            if (registration.Length != 0)
                compilation = compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(SourceText.From("internal static class StandInRegistration { [global::System.Runtime.CompilerServices.ModuleInitializer] internal static void Run() { " + string.Concat(registration.Select(static r => "global::TlUnityGenerated." + r + ".Register(); ")) + "} }", Encoding.UTF8), CSharpParseOptions.Default.WithLanguageVersion(((CSharpParseOptions)trees[0].Options).LanguageVersion), "StandInRegistration.cs"));
        }
        if (unit.Loose) compilation = Loosen(unit, compilation);
        using var image = new MemoryStream();
        var emitted = compilation.Emit(image, options: new EmitOptions(debugInformationFormat: DebugInformationFormat.Embedded));
        diagnostics.AddRange(emitted.Diagnostics);
        if (emitted.Success && !analyzers.IsEmpty && closure.Any(static c => c.Name == "Tl.Unity")) diagnostics.AddRange(compilation.WithAnalyzers(analyzers).GetAnalyzerDiagnosticsAsync().Result);
        var faults = diagnostics.Where(static d => d.Severity == DiagnosticSeverity.Error).ToList();
        lock (Console.Out)
        {
            foreach (var diagnostic in diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error || d.Severity == DiagnosticSeverity.Warning && (warn || d.Id.StartsWith("TL", StringComparison.Ordinal))).Take(warn ? 1000 : 80))
                Console.WriteLine(diagnostic.ToString());
            if (faults.Count > 80 && !warn) Console.WriteLine("... " + (faults.Count - 80) + " more errors in " + unit.Name);
        }
        unit.Errors = faults.Count;
        unit.Failed = !emitted.Success || faults.Count != 0;
        if (unit.Failed) return;
        unit.Image = image.ToArray();
        File.WriteAllBytes(Path.Combine(output, unit.Name + ".dll"), unit.Image);
    }

    static CSharpCompilation Loosen(Unit unit, CSharpCompilation compilation)
    {
        var dropped = new List<string>();
        for (var round = 0; round < 12; round++)
        {
            var faults = compilation.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error && d.Location.SourceTree != null).ToList();
            if (faults.Count == 0) break;
            foreach (var group in faults.GroupBy(static d => d.Location.SourceTree))
            {
                var root = group.Key.GetRoot();
                var bad = new HashSet<SyntaxNode>();
                foreach (var fault in group)
                {
                    var node = root.FindNode(fault.Location.SourceSpan);
                    var drop = (SyntaxNode)node.AncestorsAndSelf().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.UsingDirectiveSyntax>().FirstOrDefault() ?? node.AncestorsAndSelf().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.MemberDeclarationSyntax>().FirstOrDefault(static m => m is not Microsoft.CodeAnalysis.CSharp.Syntax.BaseNamespaceDeclarationSyntax);
                    if (drop != null && bad.Add(drop) && drop is Microsoft.CodeAnalysis.CSharp.Syntax.MethodDeclarationSyntax method) dropped.Add(method.Identifier.Text);
                }
                if (bad.Count == 0) continue;
                var next = root.RemoveNodes(bad, SyntaxRemoveOptions.KeepNoTrivia);
                compilation = compilation.ReplaceSyntaxTree(group.Key, CSharpSyntaxTree.ParseText(SourceText.From(next.ToFullString(), Encoding.UTF8), (CSharpParseOptions)group.Key.Options, group.Key.FilePath));
            }
        }
        if (dropped.Count != 0) lock (Console.Out) Console.WriteLine("note: " + unit.Name + " is compiled without its editor-only methods: " + string.Join(", ", dropped.Distinct()));
        return compilation;
    }

    static string Expand(string text, string folder, string project)
    {
        text = text.Replace("$(MSBuildThisFileDirectory)", folder + "/").Replace('\\', '/');
        foreach (var property in XDocument.Parse(project).Descendants().Where(static e => e.Parent?.Name.LocalName == "PropertyGroup"))
            if (text.Contains("$(" + property.Name.LocalName + ")")) text = text.Replace("$(" + property.Name.LocalName + ")", Expand(property.Value, folder, project));
        return text;
    }

    static IEnumerable<string> Glob(string pattern, string folder)
    {
        var full = Path.IsPathRooted(pattern) ? pattern : Path.Combine(folder, pattern);
        full = full.Replace('\\', '/');
        if (!full.Contains('*')) return File.Exists(full) ? new[] { Path.GetFullPath(full) } : Array.Empty<string>();
        var star = full.IndexOf('*');
        var start = Path.GetFullPath(full.Substring(0, full.LastIndexOf('/', star)));
        if (!Directory.Exists(start)) return Array.Empty<string>();
        var rest = full.Substring(full.LastIndexOf('/', star) + 1);
        var regex = new Regex("^" + Regex.Escape(rest).Replace(@"\*\*/", "(.*/)?").Replace(@"\*", "[^/]*") + "$");
        return Directory.GetFiles(start, "*", rest.Contains("**") ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly).Where(f => regex.IsMatch(Path.GetRelativePath(start, f).Replace('\\', '/')));
    }

    static Type[] Generator(string package)
    {
        var folder = Path.Combine(package, "Tools~", "Tl.Gen.Unity");
        var project = File.ReadAllText(Path.Combine(folder, "Tl.Gen.Unity.csproj"));
        var document = XDocument.Parse(project);
        var files = Directory.GetFiles(folder, "*.cs", SearchOption.AllDirectories).Where(static f => !f.Contains("/obj/") && !f.Contains("/bin/")).ToHashSet();
        var resources = new List<ResourceDescription>();
        foreach (var item in document.Descendants())
        {
            if (item.Name.LocalName == "Compile" && item.Attribute("Include") is { } include)
            {
                var found = include.Value.Split(';').SelectMany(p => Glob(Expand(p.Trim(), folder, project), folder)).ToArray();
                if (found.Length == 0) Console.WriteLine("note: the generator project includes " + include.Value + " but nothing matches (is the submodule checked out?)");
                files.UnionWith(found);
            }
            if (item.Name.LocalName == "Compile" && item.Attribute("Remove") is { } remove)
                files.ExceptWith(remove.Value.Split(';').SelectMany(p => Glob(Expand(p.Trim(), folder, project), folder)));
            if (item.Name.LocalName == "EmbeddedResource" && item.Attribute("Include") is { } resource)
                foreach (var file in Glob(Expand(resource.Value, folder, project), folder))
                {
                    var name = item.Attribute("LogicalName")?.Value ?? item.Elements().FirstOrDefault(static e => e.Name.LocalName == "LogicalName")?.Value ?? "Tl.Gen.Unity." + Path.GetFileName(file);
                    resources.Add(new ResourceDescription(name, () => File.OpenRead(file), true));
                }
        }
        var options = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Latest).WithPreprocessorSymbols("NETSTANDARD", "NETSTANDARD2_0");
        var trees = files.OrderBy(static f => f, StringComparer.Ordinal).AsParallel().AsOrdered().Select(f => CSharpSyntaxTree.ParseText(SourceText.From(File.ReadAllText(f), Encoding.UTF8), options, f)).ToList();
        trees.Add(CSharpSyntaxTree.ParseText("global using global::System; global using global::System.Collections.Generic; global using global::System.IO; global using global::System.Linq; global using global::System.Net.Http; global using global::System.Threading; global using global::System.Threading.Tasks;", options, "GlobalUsings.g.cs", Encoding.UTF8));
        var cache = Environment.GetEnvironmentVariable("NUGET_PACKAGES") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
        var references = Directory.GetFiles(Path.Combine(cache, "netstandard.library", "2.0.3", "build", "netstandard2.0", "ref"), "*.dll").ToList();
        foreach (var path in new[]
        {
            "microsoft.codeanalysis.common/4.3.1/lib/netstandard2.0/Microsoft.CodeAnalysis.dll", "microsoft.codeanalysis.csharp/4.3.1/lib/netstandard2.0/Microsoft.CodeAnalysis.CSharp.dll", "system.collections.immutable/6.0.0/lib/netstandard2.0/System.Collections.Immutable.dll",
            "system.memory/4.5.4/lib/netstandard2.0/System.Memory.dll", "system.runtime.compilerservices.unsafe/6.0.0/lib/netstandard2.0/System.Runtime.CompilerServices.Unsafe.dll", "system.reflection.metadata/5.0.0/lib/netstandard2.0/System.Reflection.Metadata.dll", "system.buffers/4.5.1/ref/netstandard2.0/System.Buffers.dll",
            "system.threading.tasks.extensions/4.5.4/lib/netstandard2.0/System.Threading.Tasks.Extensions.dll", "system.text.encoding.codepages/6.0.0/lib/netstandard2.0/System.Text.Encoding.CodePages.dll", "system.numerics.vectors/4.4.0/ref/netstandard2.0/System.Numerics.Vectors.dll",
        })
            if (File.Exists(Path.Combine(cache, path))) references.Add(Path.Combine(cache, path));
        var compilation = CSharpCompilation.Create("Tl.Gen.Unity", trees, references.Select(static r => MetadataReference.CreateFromFile(r)), new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true, optimizationLevel: OptimizationLevel.Release, nullableContextOptions: NullableContextOptions.Enable));
        using var image = new MemoryStream();
        var emitted = compilation.Emit(image, manifestResources: resources, options: new EmitOptions(debugInformationFormat: DebugInformationFormat.Embedded));
        foreach (var diagnostic in emitted.Diagnostics.Where(static d => d.Severity == DiagnosticSeverity.Error).Take(80)) Console.WriteLine(diagnostic.ToString());
        if (!emitted.Success) return null;
        var assembly = Assembly.Load(image.ToArray());
        return assembly.GetTypes().Where(static t => !t.IsAbstract && (t.GetCustomAttributes(typeof(GeneratorAttribute), false).Length != 0 || typeof(DiagnosticAnalyzer).IsAssignableFrom(t))).ToArray();
    }
}
