using System;

namespace DisposeOwnership;

/// <summary>
/// Declares that the annotated element takes ownership of a disposable instance.
/// On a parameter the callee becomes responsible for disposing the argument; on a field
/// the containing type owns the stored instance; on a method the caller owns the returned instance.
/// </summary>
[AttributeUsage(AttributeTargets.Parameter | AttributeTargets.Field | AttributeTargets.Property | AttributeTargets.Method | AttributeTargets.ReturnValue, AllowMultiple = false, Inherited = true)]
public sealed class OwnsAttribute : Attribute
{
}

/// <summary>
/// Declares that the annotated element only borrows a disposable instance and must never dispose it.
/// On a method it means the returned instance is owned by someone else and the caller must not dispose it.
/// </summary>
[AttributeUsage(AttributeTargets.Parameter | AttributeTargets.Field | AttributeTargets.Property | AttributeTargets.Method | AttributeTargets.ReturnValue, AllowMultiple = false, Inherited = true)]
public sealed class BorrowsAttribute : Attribute
{
}

/// <summary>
/// Declares that ownership of the argument moves into the result of the call, the way a wrapper such as
/// <c>StreamReader</c> takes over the stream it wraps. When applied to a method or constructor, every
/// disposable argument is transferred.
/// </summary>
[AttributeUsage(AttributeTargets.Parameter | AttributeTargets.Method | AttributeTargets.Constructor, AllowMultiple = false, Inherited = true)]
public sealed class TransfersOwnershipAttribute : Attribute
{
}
