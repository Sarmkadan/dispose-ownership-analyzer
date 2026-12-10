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
/// DOA001: turns <c>var x = new Foo();</c> into <c>using var x = new Foo();</c>.
/// </summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(WrapInUsingCodeFixProvider))]
[Shared]
public sealed class WrapInUsingCodeFixProvider : CodeFixProvider
{
    /// <inheritdoc />
    public override ImmutableArray<string> FixableDiagnosticIds { get; } = ImmutableArray.Create(OwnershipDescriptors.NotDisposedId);

    /// <inheritdoc />
    public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

    /// <inheritdoc />
    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            return;
        }

        foreach (var diagnostic in context.Diagnostics)
        {
            var node = root.FindNode(diagnostic.Location.SourceSpan, getInnermostNodeForTie: true);
            var declaration = FindDeclaration(node);
            if (declaration is null)
            {
                continue;
            }

            context.RegisterCodeFix(
                CodeAction.Create(
                    "Wrap in using declaration",
                    async ct =>
                    {
                        var useAwait = await NeedsAwaitAsync(context.Document, declaration, ct).ConfigureAwait(false);
                        return context.Document.WithSyntaxRoot(root.ReplaceNode(declaration, AddUsing(declaration, useAwait)));
                    },
                    equivalenceKey: nameof(WrapInUsingCodeFixProvider)),
                diagnostic);
        }
    }

    internal static LocalDeclarationStatementSyntax? FindDeclaration(SyntaxNode node)
    {
        var declarator = node.FirstAncestorOrSelf<VariableDeclaratorSyntax>();
        if (declarator?.Initializer is null || !declarator.Initializer.Value.Span.Contains(node.Span))
        {
            return null;
        }

        if (declarator.Parent?.Parent is not LocalDeclarationStatementSyntax statement
            || statement.UsingKeyword != default
            || statement.Declaration.Variables.Count != 1
            || statement.Parent is not BlockSyntax)
        {
            return null;
        }

        return statement;
    }

    private static LocalDeclarationStatementSyntax AddUsing(LocalDeclarationStatementSyntax statement, bool useAwait)
    {
        var leading = statement.GetLeadingTrivia();
        var updated = statement
            .WithoutLeadingTrivia()
            .WithUsingKeyword(SyntaxFactory.Token(SyntaxKind.UsingKeyword).WithTrailingTrivia(SyntaxFactory.Space));
        if (useAwait)
        {
            updated = updated.WithAwaitKeyword(SyntaxFactory.Token(SyntaxKind.AwaitKeyword).WithTrailingTrivia(SyntaxFactory.Space));
        }

        return updated.WithLeadingTrivia(leading);
    }

    private static async Task<bool> NeedsAwaitAsync(Document document, LocalDeclarationStatementSyntax statement, CancellationToken cancellationToken)
    {
        var model = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        if (model is null || model.GetDeclaredSymbol(statement.Declaration.Variables[0], cancellationToken) is not ILocalSymbol local)
        {
            return false;
        }

        var disposable = model.Compilation.GetSpecialType(SpecialType.System_IDisposable);
        var asyncDisposable = model.Compilation.GetTypeByMetadataName("System.IAsyncDisposable");
        var type = local.Type;
        bool Implements(INamedTypeSymbol? iface) =>
            iface is not null && (SymbolEqualityComparer.Default.Equals(type, iface) || type.AllInterfaces.Contains(iface, SymbolEqualityComparer.Default));

        return !Implements(disposable) && Implements(asyncDisposable);
    }
}
