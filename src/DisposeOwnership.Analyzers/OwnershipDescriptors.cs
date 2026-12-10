using Microsoft.CodeAnalysis;

namespace DisposeOwnership.Analyzers;

/// <summary>
/// Diagnostic descriptors reported by <see cref="DisposeOwnershipAnalyzer"/>.
/// </summary>
internal static class OwnershipDescriptors
{
    public const string NotDisposedId = "DOA001";
    public const string FieldInNonDisposableId = "DOA002";
    public const string DoubleDisposeId = "DOA003";
    public const string BorrowedDisposedId = "DOA004";

    private const string Category = "Reliability";

    public static readonly DiagnosticDescriptor NotDisposed = new(
        NotDisposedId,
        "Disposable created and never disposed or transferred",
        "'{0}' is created here but is not disposed or handed off on every path",
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "The method owns this instance and must dispose it, return it, store it, or pass it to a parameter that takes ownership.");

    public static readonly DiagnosticDescriptor FieldInNonDisposable = new(
        FieldInNonDisposableId,
        "Disposable stored in a field of a non-disposable type",
        "Field '{0}' owns a '{1}' but '{2}' does not implement IDisposable or IAsyncDisposable",
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "A type that owns a disposable field must itself be disposable. Mark the field [Borrows] when the instance is owned elsewhere.");

    public static readonly DiagnosticDescriptor DoubleDispose = new(
        DoubleDisposeId,
        "Disposable disposed twice along a single path",
        "'{0}' is already disposed on every path reaching this call",
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor BorrowedDisposed = new(
        BorrowedDisposedId,
        "Borrowed disposable is disposed",
        "'{0}' is supplied by the caller and is not marked [Owns]; disposing it here breaks the caller",
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Parameters are borrowed by default. Annotate the parameter with [Owns] if the method really takes ownership.");
}
