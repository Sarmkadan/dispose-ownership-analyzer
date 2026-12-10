using System.Collections.Immutable;
using System.Reflection;
using Microsoft.CodeAnalysis;

namespace DisposeOwnership.Analyzers;

/// <summary>
/// A rule saying that passing an argument to <see cref="Parameter"/> of <see cref="Method"/> on
/// <see cref="Type"/> hands ownership to the callee, optionally depending on a boolean flag argument.
/// </summary>
internal sealed record TransferRule(string Type, string Method, string Parameter, string? Flag, bool TransferWhen, bool DefaultTransfer);

/// <summary>
/// Data-driven knowledge about BCL ownership semantics. The built-in catalog is embedded as JSON;
/// projects extend it with AdditionalFiles named <c>*.ownership.json</c>.
/// </summary>
internal sealed class OwnershipCatalog
{
    public const string AdditionalFileSuffix = ".ownership.json";
    private const string ResourceName = "DisposeOwnership.Analyzers.OwnershipCatalog.json";

    private static readonly Lazy<OwnershipCatalog> s_builtIn = new(LoadBuiltIn);

    private readonly ImmutableHashSet<string> _ignoredTypes;
    private readonly ImmutableHashSet<string> _ownedFactories;
    private readonly ImmutableHashSet<string> _asyncFactories;
    private readonly ImmutableHashSet<string> _borrowedReturns;
    private readonly ImmutableArray<TransferRule> _transfers;

    private OwnershipCatalog(
        ImmutableHashSet<string> ignoredTypes,
        ImmutableHashSet<string> ownedFactories,
        ImmutableHashSet<string> asyncFactories,
        ImmutableHashSet<string> borrowedReturns,
        ImmutableArray<TransferRule> transfers)
    {
        _ignoredTypes = ignoredTypes;
        _ownedFactories = ownedFactories;
        _asyncFactories = asyncFactories;
        _borrowedReturns = borrowedReturns;
        _transfers = transfers;
    }

    public static OwnershipCatalog Empty { get; } = new(
        ImmutableHashSet<string>.Empty,
        ImmutableHashSet<string>.Empty,
        ImmutableHashSet<string>.Empty,
        ImmutableHashSet<string>.Empty,
        ImmutableArray<TransferRule>.Empty);

    public static OwnershipCatalog BuiltIn => s_builtIn.Value;

    public int TransferRuleCount => _transfers.Length;

    public static OwnershipCatalog Parse(string json)
    {
        if (MiniJson.Parse(json) is not Dictionary<string, object?> root)
        {
            throw new FormatException("Ownership catalog root must be a JSON object.");
        }

        return new OwnershipCatalog(
            ReadStrings(root, "ignoredTypes"),
            ReadMembers(root, "ownedFactories"),
            ReadMembers(root, "asyncFactories"),
            ReadMembers(root, "borrowedReturns"),
            ReadTransfers(root));
    }

    public OwnershipCatalog Merge(OwnershipCatalog other) => new(
        _ignoredTypes.Union(other._ignoredTypes),
        _ownedFactories.Union(other._ownedFactories),
        _asyncFactories.Union(other._asyncFactories),
        _borrowedReturns.Union(other._borrowedReturns),
        _transfers.AddRange(other._transfers));

    public bool IsIgnoredType(ITypeSymbol type) => _ignoredTypes.Contains(SymbolNames.MetadataName(type));

    public bool IsOwnedFactory(IMethodSymbol method) => _ownedFactories.Contains(Key(method));

    public bool IsAsyncFactory(IMethodSymbol method) => _asyncFactories.Contains(Key(method));

    public bool IsBorrowedReturn(IMethodSymbol method) => _borrowedReturns.Contains(Key(method));

    /// <summary>
    /// Returns true when the catalog says the argument for <paramref name="parameter"/> moves into
    /// the callee. <paramref name="flagValue"/> resolves the flag argument (null when not supplied).
    /// </summary>
    public bool IsTransfer(IMethodSymbol method, IParameterSymbol parameter, Func<string, bool?> flagValue)
    {
        var type = SymbolNames.MetadataName(method.ContainingType);
        foreach (var rule in _transfers)
        {
            if (rule.Type != type || rule.Method != method.Name || rule.Parameter != parameter.Name)
            {
                continue;
            }

            if (rule.Flag is null)
            {
                return true;
            }

            var value = flagValue(rule.Flag);
            return value is null ? rule.DefaultTransfer : value.Value == rule.TransferWhen;
        }

        return false;
    }

    private static string Key(IMethodSymbol method) =>
        SymbolNames.MetadataName(method.ContainingType) + "::" + method.Name;

    private static OwnershipCatalog LoadBuiltIn()
    {
        using var stream = typeof(OwnershipCatalog).GetTypeInfo().Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException("Embedded ownership catalog is missing.");
        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd());
    }

    private static ImmutableHashSet<string> ReadStrings(Dictionary<string, object?> root, string name)
    {
        var builder = ImmutableHashSet.CreateBuilder<string>(StringComparer.Ordinal);
        foreach (var item in ReadList(root, name))
        {
            builder.Add(item as string ?? throw new FormatException($"'{name}' must contain strings."));
        }

        return builder.ToImmutable();
    }

    private static ImmutableHashSet<string> ReadMembers(Dictionary<string, object?> root, string name)
    {
        var builder = ImmutableHashSet.CreateBuilder<string>(StringComparer.Ordinal);
        foreach (var item in ReadList(root, name))
        {
            var entry = item as Dictionary<string, object?> ?? throw new FormatException($"'{name}' must contain objects.");
            builder.Add(RequiredString(entry, "type", name) + "::" + RequiredString(entry, "method", name));
        }

        return builder.ToImmutable();
    }

    private static ImmutableArray<TransferRule> ReadTransfers(Dictionary<string, object?> root)
    {
        var builder = ImmutableArray.CreateBuilder<TransferRule>();
        foreach (var item in ReadList(root, "transfers"))
        {
            var entry = item as Dictionary<string, object?> ?? throw new FormatException("'transfers' must contain objects.");
            entry.TryGetValue("flag", out var flag);
            builder.Add(new TransferRule(
                RequiredString(entry, "type", "transfers"),
                RequiredString(entry, "method", "transfers"),
                RequiredString(entry, "parameter", "transfers"),
                flag as string,
                ReadBool(entry, "transferWhen", defaultValue: true),
                ReadBool(entry, "defaultTransfer", defaultValue: true)));
        }

        return builder.ToImmutable();
    }

    private static List<object?> ReadList(Dictionary<string, object?> root, string name)
    {
        if (!root.TryGetValue(name, out var value) || value is null)
        {
            return [];
        }

        return value as List<object?> ?? throw new FormatException($"'{name}' must be an array.");
    }

    private static string RequiredString(Dictionary<string, object?> entry, string key, string section) =>
        entry.TryGetValue(key, out var value) && value is string s && s.Length > 0
            ? s
            : throw new FormatException($"Entry in '{section}' is missing '{key}'.");

    private static bool ReadBool(Dictionary<string, object?> entry, string key, bool defaultValue) =>
        entry.TryGetValue(key, out var value) && value is bool b ? b : defaultValue;
}
