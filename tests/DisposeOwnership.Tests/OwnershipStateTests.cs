using DisposeOwnership.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace DisposeOwnership.Tests;

public class OwnershipStateTests
{
    private static readonly Location s_origin = Location.Create("a.cs", new TextSpan(0, 1), new LinePositionSpan(default, default));

    [Fact]
    public void Join_DisposedAndOwned_IsNotDefinitelyDisposed()
    {
        var disposed = OwnershipState.Empty.Set("s", SlotFact.Disposed);
        var owned = OwnershipState.Empty.Set("s", SlotFact.Owned(s_origin, "s"));

        var joined = disposed.Join(owned);

        Assert.False(joined.IsDefinitely("s", OwnershipKind.Disposed));
        Assert.True(joined.MayBe("s", OwnershipKind.Owned));
    }

    [Fact]
    public void Join_SlotMissingOnOnePath_AddsUntracked()
    {
        var disposed = OwnershipState.Empty.Set("s", SlotFact.Disposed);

        var joined = disposed.Join(OwnershipState.Empty);

        Assert.True(joined.MayBe("s", OwnershipKind.Untracked));
        Assert.False(joined.IsDefinitely("s", OwnershipKind.Disposed));
    }

    [Fact]
    public void Equals_IgnoresInsertionOrder()
    {
        var a = OwnershipState.Empty.Set("x", SlotFact.Disposed).Set("y", SlotFact.Transferred);
        var b = OwnershipState.Empty.Set("y", SlotFact.Transferred).Set("x", SlotFact.Disposed);

        Assert.True(a.Equals(b));
        Assert.False(a.Equals(b.Remove("x")));
    }
}
