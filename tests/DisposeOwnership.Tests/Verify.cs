using System.Collections.Immutable;
using DisposeOwnership.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp.Testing;
using Microsoft.CodeAnalysis.Testing;

namespace DisposeOwnership.Tests;

/// <summary>
/// Runs the analyzer and code fixes against in-memory sources compiled with the test host's own framework
/// assemblies, so no reference packages are downloaded.
/// </summary>
internal static class Verify
{
    private static readonly ImmutableArray<MetadataReference> s_references = BuildReferences();

    public static async Task AnalyzerAsync(string source, params (string Path, string Content)[] additionalFiles)
    {
        var test = new CSharpAnalyzerTest<DisposeOwnershipAnalyzer, DefaultVerifier> { TestCode = source };
        Configure(test.TestState);
        foreach (var file in additionalFiles)
        {
            test.TestState.AdditionalFiles.Add(file);
        }

        await test.RunAsync();
    }

    public static async Task CodeFixAsync<TCodeFix>(string source, string fixedSource, int codeActionIndex = 0)
        where TCodeFix : CodeFixProvider, new()
    {
        var test = new CSharpCodeFixTest<DisposeOwnershipAnalyzer, TCodeFix, DefaultVerifier>
        {
            TestCode = source,
            FixedCode = fixedSource,
            CodeActionIndex = codeActionIndex,
        };
        Configure(test.TestState);
        Configure(test.FixedState);
        await test.RunAsync();
    }

    private static void Configure(SolutionState state)
    {
        state.ReferenceAssemblies = new ReferenceAssemblies("net10.0");
        state.AdditionalReferences.AddRange(s_references);
    }

    private static ImmutableArray<MetadataReference> BuildReferences()
    {
        var trusted = ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Where(p => Path.GetFileName(p).StartsWith("System.", StringComparison.Ordinal)
                || Path.GetFileName(p) is "mscorlib.dll" or "netstandard.dll");
        return trusted
            .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p))
            .Append(MetadataReference.CreateFromFile(typeof(OwnsAttribute).Assembly.Location))
            .ToImmutableArray();
    }
}
