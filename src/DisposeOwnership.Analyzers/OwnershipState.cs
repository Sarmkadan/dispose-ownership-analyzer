using System.Collections.Immutable;
using Microsoft.CodeAnalysis;

namespace DisposeOwnership.Analyzers;

/// <summary>
/// The ownership status a tracked slot (local or flow capture) can be in at a program point.
/// </summary>
internal enum OwnershipKind
{
    /// <summary>The slot is not tracked on this path.</summary>
    Untracked,

    /// <summary>The method owns the instance and still has to dispose or hand it off.</summary>
    Owned,

    /// <summary>The instance was disposed.</summary>
    Disposed,

    /// <summary>Ownership moved elsewhere (returned, stored, passed to an owning parameter).</summary>
    Transferred,

    /// <summary>The instance came from a parameter the method does not own.</summary>
    Borrowed,
}

/// <summary>
/// One possible fact about a slot: its kind plus where the owned instance was created or which parameter it was borrowed from.
/// </summary>
internal readonly record struct SlotFact(OwnershipKind Kind, Location? Origin, string? Name, IParameterSymbol? Parameter)
{
    public static SlotFact Untracked { get; } = new(OwnershipKind.Untracked, null, null, null);

    public static SlotFact Disposed { get; } = new(OwnershipKind.Disposed, null, null, null);

    public static SlotFact Transferred { get; } = new(OwnershipKind.Transferred, null, null, null);

    public static SlotFact Owned(Location origin, string name) => new(OwnershipKind.Owned, origin, name, null);

    public static SlotFact Borrowed(IParameterSymbol parameter) => new(OwnershipKind.Borrowed, null, null, parameter);

    public bool Equals(SlotFact other) =>
        Kind == other.Kind
        && Equals(Origin, other.Origin)
        && SymbolEqualityComparer.Default.Equals(Parameter, other.Parameter);

    public override int GetHashCode() =>
        ((int)Kind * 397) ^ (Origin?.GetHashCode() ?? 0) ^ (Parameter is null ? 0 : SymbolEqualityComparer.Default.GetHashCode(Parameter));
}

/// <summary>
/// Immutable may-analysis state: for each tracked slot, the set of facts that hold on some path reaching the point.
/// A slot missing from the map is untracked on every path.
/// </summary>
internal sealed class OwnershipState : IEquatable<OwnershipState>
{
    private readonly ImmutableDictionary<object, ImmutableHashSet<SlotFact>> _slots;

    private OwnershipState(ImmutableDictionary<object, ImmutableHashSet<SlotFact>> slots)
    {
        _slots = slots;
    }

    public static OwnershipState Empty { get; } = new(ImmutableDictionary<object, ImmutableHashSet<SlotFact>>.Empty);

    public IEnumerable<object> Slots => _slots.Keys;

    public ImmutableHashSet<SlotFact> Get(object slot) =>
        _slots.TryGetValue(slot, out var facts) ? facts : ImmutableHashSet.Create(SlotFact.Untracked);

    public bool IsTracked(object slot) => _slots.ContainsKey(slot);

    public OwnershipState Set(object slot, SlotFact fact) => new(_slots.SetItem(slot, ImmutableHashSet.Create(fact)));

    public OwnershipState Set(object slot, ImmutableHashSet<SlotFact> facts) => new(_slots.SetItem(slot, facts));

    public OwnershipState Remove(object slot) => new(_slots.Remove(slot));

    /// <summary>True when every path reaching this point has the slot in <paramref name="kind"/>.</summary>
    public bool IsDefinitely(object slot, OwnershipKind kind)
    {
        var facts = Get(slot);
        return facts.Count > 0 && facts.All(f => f.Kind == kind);
    }

    public bool MayBe(object slot, OwnershipKind kind) => Get(slot).Any(f => f.Kind == kind);

    /// <summary>Joins two states at a control-flow merge point.</summary>
    public OwnershipState Join(OwnershipState other)
    {
        if (ReferenceEquals(this, other))
        {
            return this;
        }

        var builder = _slots.ToBuilder();
        foreach (var pair in other._slots)
        {
            builder[pair.Key] = _slots.TryGetValue(pair.Key, out var mine)
                ? mine.Union(pair.Value)
                : pair.Value.Add(SlotFact.Untracked);
        }

        foreach (var pair in _slots)
        {
            if (!other._slots.ContainsKey(pair.Key))
            {
                builder[pair.Key] = pair.Value.Add(SlotFact.Untracked);
            }
        }

        return new OwnershipState(builder.ToImmutable());
    }

    public bool Equals(OwnershipState? other)
    {
        if (other is null || other._slots.Count != _slots.Count)
        {
            return false;
        }

        foreach (var pair in _slots)
        {
            if (!other._slots.TryGetValue(pair.Key, out var facts) || !facts.SetEquals(pair.Value))
            {
                return false;
            }
        }

        return true;
    }

    public override bool Equals(object? obj) => Equals(obj as OwnershipState);

    public override int GetHashCode() => _slots.Count;
}
