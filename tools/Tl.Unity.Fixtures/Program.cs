using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Tl.Gen.Unity;

var repository = Path.GetFullPath(args[0]);
var check = args.Length == 2 && args[1] == "--check";
var fixture = Path.Combine(repository, "com.tl.unity", "Tests", "Kinds");
using var definition = JsonDocument.Parse(File.ReadAllText(Path.Combine(fixture, "Tl.Unity.Kinds.asmdef")));
var name = definition.RootElement.GetProperty("name").GetString();
var parse = CSharpParseOptions.Default.WithPreprocessorSymbols("UNITY_INCLUDE_TESTS", "UNITY_EDITOR", "UNITY_7000_0_OR_NEWER");
var destination = Path.Combine(fixture, "Generated");
var game = Path.Combine(fixture, "Game");
var inputs = AssemblySources(fixture).Order(StringComparer.Ordinal)
    .Select(file => CSharpSyntaxTree.ParseText(File.ReadAllText(file), parse, file))
    .Append(CSharpSyntaxTree.ParseText("""
        namespace Unity.Collections
        {
            public sealed class ReadOnlyAttribute : System.Attribute { }
        }
        namespace Unity.Entities
        {
            public interface IComponentData { }
            public struct Entity { public int Index, Version; }
            public struct ComponentLookup<T> where T : unmanaged, IComponentData
            {
                public bool TryGetComponent(Entity entity, out T value) { value = default; return false; }
            }
        }
        """, parse));
var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
    .Select(path => MetadataReference.CreateFromFile(path));
var compilation = CSharpCompilation.Create(name, inputs, references,
    new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));
var diagnostics = compilation.GetParseDiagnostics().Concat(compilation.GetDiagnostics()
    .Where(d => d.Location.SourceTree is { } tree && Path.GetDirectoryName(tree.FilePath) == game))
    .Where(d => d.Severity == DiagnosticSeverity.Error).Distinct().ToArray();
if (diagnostics.Length != 0)
{
    foreach (var diagnostic in diagnostics) Console.Error.WriteLine(diagnostic);
    return 1;
}
var result = CSharpGeneratorDriver.Create([new TlGenUnityGenerator().AsSourceGenerator()], parseOptions: parse)
    .RunGenerators(compilation).GetRunResult();
if (result.Diagnostics.Any(d => d.Severity >= DiagnosticSeverity.Warning))
{
    foreach (var diagnostic in result.Diagnostics) Console.Error.WriteLine(diagnostic);
    return 1;
}
var generated = result.Results.Single().GeneratedSources
    .Where(source => source.HintName != "TlUnity.Registration.g.cs")
    .ToDictionary(
        source => source.HintName == "TlUnity.KindTypes.g.cs" ? "TlUnity.Kinds.g.cs" : source.HintName,
        source => source.SourceText.ToString().ReplaceLineEndings("\n"), StringComparer.Ordinal);
var ok = true;
foreach (var file in Directory.EnumerateFiles(Path.Combine(repository, "com.tl.unity"), "TlUnity.*.g.cs", SearchOption.AllDirectories))
{
    if (Path.GetDirectoryName(file) != destination)
    {
        Console.Error.WriteLine($"Unexpected fixture {Path.GetRelativePath(repository, file)}");
        return 1;
    }
    if (generated.ContainsKey(Path.GetFileName(file))) continue;
    if (!check) File.Delete(file);
    else
    {
        Console.Error.WriteLine($"{Path.GetRelativePath(repository, file)} is stale. Run bash eng/sync-unity-fixtures.sh.");
        ok = false;
    }
}

foreach (var (file, source) in generated.OrderBy(entry => entry.Key, StringComparer.Ordinal))
{
    var path = Path.Combine(destination, file);
    if (File.Exists(path) && File.ReadAllText(path).ReplaceLineEndings("\n") == source) continue;
    if (!check)
        File.WriteAllText(path, source);
    else
    {
        Console.Error.WriteLine($"{Path.GetRelativePath(repository, path)} is stale. Run bash eng/sync-unity-fixtures.sh.");
        ok = false;
    }
}

if (ok) Console.WriteLine($"{generated.Count} Unity generator fixtures {(check ? "match the generator" : "regenerated")}");
return ok ? 0 : 1;

IEnumerable<string> AssemblySources(string directory)
{
    foreach (var file in Directory.EnumerateFiles(directory, "*.cs"))
        yield return file;
    foreach (var child in Directory.EnumerateDirectories(directory))
    {
        if (child == destination || child.EndsWith('~') || Directory.EnumerateFiles(child, "*.asmdef").Any()) continue;
        foreach (var file in AssemblySources(child))
            yield return file;
    }
}
