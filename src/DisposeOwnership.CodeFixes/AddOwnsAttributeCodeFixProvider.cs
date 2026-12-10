using System.Collections.Immutable;
using System.Composition;
using DisposeOwnership.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DisposeOwnership.CodeFixes;

/// <summary>
/// DOA004: marks the disposed parameter with <c>[Owns]</c> so the method explicitly takes ownership.
/// </summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(AddOwnsAttributeCodeFixProvider))]
[Shared]
public sealed class AddOwnsAttributeCodeFixProvider : CodeFixProvider
{
    /// <inheritdoc />
    public override ImmutableArray<string> FixableDiagnosticIds { get; } = ImmutableArray.Create(OwnershipDescriptors.BorrowedDisposedId);

    /// <inheritdoc />
    public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

    /// <inheritdoc />
    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        if (root is not CompilationUnitSyntax unit)
        {
            return;
        }

        foreach (var diagnostic in context.Diagnostics)
        {
            if (!diagnostic.Properties.TryGetValue(DisposeOwnershipAnalyzer.ParameterProperty, out var name) || name is null)
            {
                continue;
            }

            var node = root.FindNode(diagnostic.Location.SourceSpan);
            var parameter = FindParameter(node, name);
            if (parameter is null)
            {
                continue;
            }

            context.RegisterCodeFix(
                CodeAction.Create(
                    $"Mark '{name}' as [Owns]",
                    _ => Task.FromResult(context.Document.WithSyntaxRoot(AddAttribute(unit, parameter))),
                    equivalenceKey: nameof(AddOwnsAttributeCodeFixProvider)),
                diagnostic);
        }
    }

    private static ParameterSyntax? FindParameter(SyntaxNode node, string name)
    {
        foreach (var ancestor in node.AncestorsAndSelf())
        {
            var list = ancestor switch
            {
                BaseMethodDeclarationSyntax method => method.ParameterList,
                LocalFunctionStatementSyntax local => local.ParameterList,
                _ => null,
            };

            var match = list?.Parameters.FirstOrDefault(p => p.Identifier.ValueText == name);
            if (match is not null)
            {
                return match;
            }
        }

        return null;
    }

    private static CompilationUnitSyntax AddAttribute(CompilationUnitSyntax unit, ParameterSyntax parameter)
    {
        var attributeList = SyntaxFactory.AttributeList(
                SyntaxFactory.SingletonSeparatedList(SyntaxFactory.Attribute(SyntaxFactory.IdentifierName("Owns"))))
            .WithTrailingTrivia(SyntaxFactory.Space);
        var updatedParameter = parameter
            .WithoutLeadingTrivia()
            .AddAttributeLists(attributeList)
            .WithLeadingTrivia(parameter.GetLeadingTrivia());
        var updated = unit.ReplaceNode(parameter, updatedParameter);

        var hasUsing = updated.Usings.Any(u => u.Name?.ToString() == SymbolNames.AttributeNamespace)
            || updated.DescendantNodes().OfType<BaseNamespaceDeclarationSyntax>().Any(n => n.Name.ToString().StartsWith(SymbolNames.AttributeNamespace, StringComparison.Ordinal));
        if (hasUsing)
        {
            return updated;
        }

        var directive = SyntaxFactory.UsingDirective(SyntaxFactory.ParseName(SymbolNames.AttributeNamespace))
            .WithUsingKeyword(SyntaxFactory.Token(SyntaxKind.UsingKeyword).WithTrailingTrivia(SyntaxFactory.Space))
            .WithTrailingTrivia(SyntaxFactory.ElasticCarriageReturnLineFeed);
        return updated.AddUsings(directive);
    }
}
