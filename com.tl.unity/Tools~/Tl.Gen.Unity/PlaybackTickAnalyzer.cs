using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Tl.Gen.Unity
{
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    public sealed class PlaybackTickAnalyzer : DiagnosticAnalyzer
    {
        internal const string PacksRows = "Tl.PacksRows";

        static readonly DiagnosticDescriptor Rule = new DiagnosticDescriptor(
            "TLUNITY9112",
            "Playback.Tick of a packed row is not a tick",
            "Playback.Tick is not the tick when the row is packed, and '{0}' packs its rows. Read ticks with TimelineTicks.Read.",
            "Tl.Unity",
            DiagnosticSeverity.Warning,
            true);

        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Rule);

        public override void Initialize(AnalysisContext context)
        {
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.EnableConcurrentExecution();
            context.RegisterCompilationStartAction(static start =>
            {
                var tick = start.Compilation.GetTypeByMetadataName("Tl.Unity.Playback")?.GetMembers("Tick").OfType<IFieldSymbol>().FirstOrDefault();
                if (tick is null) return;
                var packs = new[] { start.Compilation.Assembly }.Concat(start.Compilation.SourceModule.ReferencedAssemblySymbols).FirstOrDefault(Packs);
                if (packs is null) return;
                start.RegisterOperationAction(found =>
                {
                    var read = (IFieldReferenceOperation)found.Operation;
                    if (!SymbolEqualityComparer.Default.Equals(read.Field, tick) || Writes(read)) return;
                    found.ReportDiagnostic(Diagnostic.Create(Rule, read.Syntax.GetLocation(), packs.Name));
                }, OperationKind.FieldReference);
            });
        }

        static bool Packs(IAssemblySymbol assembly)
            => assembly.GetAttributes().Any(static a => a.AttributeClass?.Name == "AssemblyMetadataAttribute" && a.ConstructorArguments.Length == 2 && a.ConstructorArguments[0].Value as string == PacksRows);

        static bool Writes(IOperation read)
            => read.Parent is ISimpleAssignmentOperation assignment && assignment.Target == read || read.Parent is INameOfOperation;
    }
}
