using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using Tl.Gen.CSharp.Analysis;

namespace Tl.Gen;

internal static class GeneratorDiagnostic
{
    internal static Diagnostic Create(DeclarationDiagnostic diagnostic, CSharpCompilation compilation)
    {
        var severity = diagnostic.Severity;
        var descriptor = new DiagnosticDescriptor(diagnostic.Code, "Invalid timeline declaration", "{0}", "Tl.Generation", severity, true,
            customTags: severity == DiagnosticSeverity.Error ? new[] { WellKnownDiagnosticTags.NotConfigurable } : Array.Empty<string>());
        return Diagnostic.Create(descriptor, Site(diagnostic, compilation), diagnostic.Message);
    }

    static Location Site(DeclarationDiagnostic diagnostic, CSharpCompilation compilation)
    {
        if (diagnostic.SpanStart < 0) return Location.None;
        var span = new TextSpan(diagnostic.SpanStart, diagnostic.SpanLength);
        var trees = compilation.SyntaxTrees;
        if ((uint)diagnostic.TreeIndex < (uint)trees.Length && span.End <= trees[diagnostic.TreeIndex].Length)
            return Location.Create(trees[diagnostic.TreeIndex], span);
        return Location.Create(diagnostic.File, span, new LinePositionSpan(
            new LinePosition(diagnostic.Line - 1, diagnostic.Column - 1),
            new LinePosition(diagnostic.EndLine - 1, diagnostic.EndColumn - 1)));
    }
}
