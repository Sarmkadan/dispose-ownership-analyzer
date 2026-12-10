using Microsoft.CodeAnalysis;

namespace DisposeOwnership.Analyzers;

/// <summary>
/// Symbol helpers shared by the analyzer and the code fixes.
/// </summary>
internal static class SymbolNames
{
    public const string AttributeNamespace = "DisposeOwnership";
    public const string OwnsAttribute = "DisposeOwnership.OwnsAttribute";
    public const string BorrowsAttribute = "DisposeOwnership.BorrowsAttribute";
    public const string TransfersOwnershipAttribute = "DisposeOwnership.TransfersOwnershipAttribute";

    /// <summary>
    /// Returns the namespace-qualified metadata name of a type, e.g. <c>System.Threading.Tasks.Task`1</c>.
    /// </summary>
    public static string MetadataName(ITypeSymbol type)
    {
        var original = type.OriginalDefinition;
        var name = original.MetadataName;
        for (var outer = original.ContainingType; outer is not null; outer = outer.ContainingType)
        {
            name = outer.MetadataName + "+" + name;
        }

        var ns = original.ContainingNamespace;
        return ns is null || ns.IsGlobalNamespace ? name : ns.ToDisplayString() + "." + name;
    }
}

/// <summary>
/// Well-known symbols resolved once per compilation.
/// </summary>
internal sealed class KnownSymbols
{
    private KnownSymbols(Compilation compilation)
    {
        Disposable = compilation.GetSpecialType(SpecialType.System_IDisposable);
        AsyncDisposable = compilation.GetTypeByMetadataName("System.IAsyncDisposable");
        Owns = compilation.GetTypeByMetadataName(SymbolNames.OwnsAttribute);
        Borrows = compilation.GetTypeByMetadataName(SymbolNames.BorrowsAttribute);
        TransfersOwnership = compilation.GetTypeByMetadataName(SymbolNames.TransfersOwnershipAttribute);
    }

    public INamedTypeSymbol Disposable { get; }

    public INamedTypeSymbol? AsyncDisposable { get; }

    public INamedTypeSymbol? Owns { get; }

    public INamedTypeSymbol? Borrows { get; }

    public INamedTypeSymbol? TransfersOwnership { get; }

    public static KnownSymbols Create(Compilation compilation) => new(compilation);

    public bool IsDisposableType(ITypeSymbol? type)
    {
        if (type is null || type.TypeKind == TypeKind.Error)
        {
            return false;
        }

        if (Is(type, Disposable) || (AsyncDisposable is not null && Is(type, AsyncDisposable)))
        {
            return true;
        }

        foreach (var iface in type.AllInterfaces)
        {
            if (Is(iface, Disposable) || (AsyncDisposable is not null && Is(iface, AsyncDisposable)))
            {
                return true;
            }
        }

        return false;
    }

    public bool HasOwns(ISymbol symbol) => Has(symbol, Owns);

    public bool HasBorrows(ISymbol symbol) => Has(symbol, Borrows);

    public bool HasTransfersOwnership(ISymbol symbol) => Has(symbol, TransfersOwnership);

    public bool ReturnHasOwns(IMethodSymbol method) => HasOwns(method) || HasReturn(method, Owns);

    public bool ReturnHasBorrows(IMethodSymbol method) => HasBorrows(method) || HasReturn(method, Borrows);

    private static bool Is(ITypeSymbol a, ITypeSymbol b) => SymbolEqualityComparer.Default.Equals(a.OriginalDefinition, b);

    private static bool Has(ISymbol symbol, INamedTypeSymbol? attribute) =>
        attribute is not null && symbol.GetAttributes().Any(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, attribute));

    private static bool HasReturn(IMethodSymbol method, INamedTypeSymbol? attribute) =>
        attribute is not null && method.GetReturnTypeAttributes().Any(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, attribute));
}
