using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace Tl.Gen.Plain.Tests;

public sealed class TimelineLibraryNamesTests
{
    static readonly Func<string?, string, string> StoredName = CompileStoredName();

    [Theory]
    [InlineData("￥", "Walk")]
    [InlineData("～￥", "Walk")]
    [InlineData("～￥", "～￥")]
    public void NamesThatCannotBePrefixedStillSortLater(string previous, string name)
    {
        var stored = StoredName(previous, name);
        Assert.True(string.CompareOrdinal(stored, previous) > 0);
        Assert.Equal(stored, StoredName(previous, name));
    }

    [Theory]
    [InlineData(null, "Walk", "Walk")]
    [InlineData("Run", "Walk", "Walk")]
    [InlineData("Walk", "Run", "～Run")]
    [InlineData("～Walk", "Run", "～～Run")]
    [InlineData("～￥", "\uffe6", "\uffe6")]
    public void ExistingStoredNamesKeepTheirExactKeys(string? previous, string name, string expected)
    {
        Assert.Equal(expected, StoredName(previous, name));
    }

    static Func<string?, string, string> CompileStoredName()
    {
        using var source = new StreamReader(typeof(TimelineLibraryNamesTests).Assembly.GetManifestResourceStream("TlLibrary.cs")!);
        var library = CSharpSyntaxTree.ParseText(source.ReadToEnd()).GetRoot().DescendantNodes()
            .OfType<ClassDeclarationSyntax>().Single(type => type.Identifier.ValueText == "TlLibrary");
        var later = library.Members.OfType<FieldDeclarationSyntax>().Single(field => field.Declaration.Variables[0].Identifier.ValueText == "Later");
        var method = library.Members.OfType<MethodDeclarationSyntax>().Single(member => member.Identifier.ValueText == "StoredName");
        var body = method.Body!;
        body = body.ReplaceNodes(body.DescendantNodes().OfType<WhileStatementSyntax>(), (_, loop) =>
            loop.WithCondition(SyntaxFactory.ParseExpression($"remainingIterations-- > 0 ? ({loop.Condition}) : throw new System.InvalidOperationException(\"StoredName did not make progress.\")")));
        body = body.WithStatements(body.Statements.Insert(0, SyntaxFactory.ParseStatement("var remainingIterations = (previous?.Length ?? 0) + 2;")));
        method = method.WithBody(body);

        var syntax = CSharpSyntaxTree.ParseText($"static class TimelineNames {{ {later} {method} }}");
        var compilation = CSharpCompilation.Create("TimelineNames", [syntax],
            [MetadataReference.CreateFromFile(typeof(string).Assembly.Location)],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var image = new MemoryStream();
        var emitted = compilation.Emit(image);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
        return Assembly.Load(image.ToArray()).GetType("TimelineNames")!
            .GetMethod("StoredName", BindingFlags.Static | BindingFlags.NonPublic)!
            .CreateDelegate<Func<string?, string, string>>();
    }
}
