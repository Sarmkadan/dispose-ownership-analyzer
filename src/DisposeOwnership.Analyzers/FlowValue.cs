using Microsoft.CodeAnalysis;

namespace DisposeOwnership.Analyzers;

/// <summary>
/// The abstract value an operation evaluates to, from the ownership point of view.
/// </summary>
internal enum FlowValueKind
{
    /// <summary>Not a tracked disposable.</summary>
    None,

    /// <summary>A newly created instance that nobody owns yet.</summary>
    Fresh,

    /// <summary>A read of a tracked slot (local or flow capture).</summary>
    Slot,

    /// <summary>A read of a disposable parameter.</summary>
    Parameter,
}

/// <summary>
/// Result of evaluating an operation. <see cref="Soft"/> marks instances returned by unknown methods:
/// they become owned once stored in a local, but are not reported when discarded.
/// </summary>
internal readonly record struct FlowValue(FlowValueKind Kind, Location? Origin, string? Name, bool Soft, object? Slot, IParameterSymbol? Parameter)
{
    public static FlowValue None { get; } = new(FlowValueKind.None, null, null, false, null, null);

    public static FlowValue Fresh(Location origin, string name, bool soft) => new(FlowValueKind.Fresh, origin, name, soft, null, null);

    public static FlowValue ForSlot(object slot, string name) => new(FlowValueKind.Slot, null, name, false, slot, null);

    public static FlowValue ForParameter(IParameterSymbol parameter) => new(FlowValueKind.Parameter, null, parameter.Name, false, null, parameter);
}
