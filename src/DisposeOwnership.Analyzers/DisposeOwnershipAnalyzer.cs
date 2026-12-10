using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.FlowAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace DisposeOwnership.Analyzers;

/// <summary>
/// Reports IDisposable ownership problems: leaks (DOA001), owning fields in non-disposable types (DOA002),
/// double disposal (DOA003) and disposal of borrowed instances (DOA004).
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class DisposeOwnershipAnalyzer : DiagnosticAnalyzer
{
    /// <summary>Diagnostic property carrying the parameter name for DOA004.</summary>
    public const string ParameterProperty = "Parameter";

    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(
        OwnershipDescriptors.NotDisposed,
        OwnershipDescriptors.FieldInNonDisposable,
        OwnershipDescriptors.DoubleDispose,
        OwnershipDescriptors.BorrowedDisposed);

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            var symbols = KnownSymbols.Create(start.Compilation);
            var catalog = LoadCatalog(start.Options.AdditionalFiles, start.CancellationToken);

            start.RegisterOperationBlockAction(block => AnalyzeBlock(block, symbols, catalog));
            start.RegisterOperationAction(
                operation => AnalyzeFieldInitializer(operation, symbols, catalog),
                OperationKind.FieldInitializer);
        });
    }

    internal static OwnershipCatalog LoadCatalog(ImmutableArray<AdditionalText> files, CancellationToken cancellationToken)
    {
        var catalog = OwnershipCatalog.BuiltIn;
        foreach (var file in files)
        {
            if (!file.Path.EndsWith(OwnershipCatalog.AdditionalFileSuffix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var text = file.GetText(cancellationToken)?.ToString();
            if (string.IsNullOrWhiteSpace(text))
            {
                continue;
            }

            try
            {
                catalog = catalog.Merge(OwnershipCatalog.Parse(text!));
            }
            catch (FormatException)
            {
                // A malformed user catalog must not break the build; the built-in rules still apply.
            }
        }

        return catalog;
    }

    internal static Diagnostic? CreateFieldDiagnostic(KnownSymbols symbols, IFieldSymbol field, Location location)
    {
        if (field.IsStatic || symbols.HasBorrows(field) || symbols.IsDisposableType(field.ContainingType))
        {
            return null;
        }

        return Diagnostic.Create(
            OwnershipDescriptors.FieldInNonDisposable,
            location,
            field.Name,
            field.Type.Name,
            field.ContainingType.Name);
    }

    private static void AnalyzeBlock(OperationBlockAnalysisContext context, KnownSymbols symbols, OwnershipCatalog catalog)
    {
        var visited = new HashSet<IOperation>();
        foreach (var block in context.OperationBlocks)
        {
            var root = block;
            while (root.Parent is not null)
            {
                root = root.Parent;
            }

            if (!visited.Add(root))
            {
                continue;
            }

            var cfg = root switch
            {
                IMethodBodyOperation body => ControlFlowGraph.Create(body, context.CancellationToken),
                IConstructorBodyOperation ctor => ControlFlowGraph.Create(ctor, context.CancellationToken),
                IBlockOperation blockOperation => ControlFlowGraph.Create(blockOperation, context.CancellationToken),
                _ => null,
            };

            if (cfg is null)
            {
                continue;
            }

            var walker = new OwnershipFlowWalker(
                cfg,
                symbols,
                catalog,
                OwnershipFlowWalker.FindEscapedLocals(root),
                context.ReportDiagnostic);
            walker.Run();
        }
    }

    private static void AnalyzeFieldInitializer(OperationAnalysisContext context, KnownSymbols symbols, OwnershipCatalog catalog)
    {
        var initializer = (IFieldInitializerOperation)context.Operation;
        var value = initializer.Value;
        while (value is IConversionOperation conversion)
        {
            value = conversion.Operand;
        }

        var createsOwned = value switch
        {
            IObjectCreationOperation creation => IsOwnedType(creation.Type),
            IInvocationOperation invocation => IsOwnedType(invocation.Type)
                && (symbols.ReturnHasOwns(invocation.TargetMethod) || catalog.IsOwnedFactory(invocation.TargetMethod)),
            _ => false,
        };

        if (!createsOwned)
        {
            return;
        }

        foreach (var field in initializer.InitializedFields)
        {
            var diagnostic = CreateFieldDiagnostic(symbols, field, initializer.Syntax.Parent?.GetLocation() ?? initializer.Syntax.GetLocation());
            if (diagnostic is not null)
            {
                context.ReportDiagnostic(diagnostic);
            }
        }

        bool IsOwnedType(ITypeSymbol? type) => type is not null && symbols.IsDisposableType(type) && !catalog.IsIgnoredType(type);
    }
}
