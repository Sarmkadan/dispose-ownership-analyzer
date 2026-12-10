using System.Collections.Immutable;
using System.Composition;
using System.Text;
using DisposeOwnership.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Formatting;
using Microsoft.CodeAnalysis.Simplification;

namespace DisposeOwnership.CodeFixes;

/// <summary>
/// DOA002: makes the holder type implement <c>IDisposable</c> or <c>IAsyncDisposable</c> and dispose every owned field.
/// </summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(ImplementDisposableCodeFixProvider))]
[Shared]
public sealed class ImplementDisposableCodeFixProvider : CodeFixProvider
{
    /// <inheritdoc />
    public override ImmutableArray<string> FixableDiagnosticIds { get; } = ImmutableArray.Create(OwnershipDescriptors.FieldInNonDisposableId);

    /// <inheritdoc />
    public override FixAllProvider? GetFixAllProvider() => null;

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
            var type = root.FindNode(diagnostic.Location.SourceSpan).FirstAncestorOrSelf<TypeDeclarationSyntax>();
            if (type is null || type is InterfaceDeclarationSyntax)
            {
                continue;
            }

            context.RegisterCodeFix(
                CodeAction.Create(
                    "Implement IDisposable",
                    ct => ImplementAsync(context.Document, type, isAsync: false, ct),
                    equivalenceKey: "ImplementIDisposable"),
                diagnostic);
            context.RegisterCodeFix(
                CodeAction.Create(
                    "Implement IAsyncDisposable",
                    ct => ImplementAsync(context.Document, type, isAsync: true, ct),
                    equivalenceKey: "ImplementIAsyncDisposable"),
                diagnostic);
        }
    }

    private static async Task<Document> ImplementAsync(Document document, TypeDeclarationSyntax type, bool isAsync, CancellationToken cancellationToken)
    {
        var model = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (model?.GetDeclaredSymbol(type, cancellationToken) is not INamedTypeSymbol symbol || root is null)
        {
            return document;
        }

        var known = KnownSymbols.Create(model.Compilation);
        var body = new StringBuilder();
        foreach (var field in symbol.GetMembers().OfType<IFieldSymbol>())
        {
            if (field.IsStatic || field.IsImplicitlyDeclared || known.HasBorrows(field) || !known.IsDisposableType(field.Type))
            {
                continue;
            }

            var name = field.Name;
            var syncDisposable = Implements(field.Type, known.Disposable);
            var asyncDisposable = known.AsyncDisposable is not null && Implements(field.Type, known.AsyncDisposable);
            if (isAsync && asyncDisposable)
            {
                body.Append("if (").Append(name).Append(" is not null) { await ").Append(name).Append(".DisposeAsync().ConfigureAwait(false); }\n");
            }
            else if (syncDisposable)
            {
                body.Append(name).Append("?.Dispose();\n");
            }
        }

        var memberText = isAsync
            ? "public async global::System.Threading.Tasks.ValueTask DisposeAsync()\n{\n" + body + "}\n"
            : "public void Dispose()\n{\n" + body + "}\n";
        var member = SyntaxFactory.ParseMemberDeclaration(memberText)!
            .WithAdditionalAnnotations(Formatter.Annotation, Simplifier.Annotation);

        var interfaceName = isAsync ? "global::System.IAsyncDisposable" : "global::System.IDisposable";
        var baseType = SyntaxFactory.SimpleBaseType(SyntaxFactory.ParseTypeName(interfaceName).WithAdditionalAnnotations(Simplifier.Annotation));

        if (type.Members.Count > 0)
        {
            member = member.WithLeadingTrivia(SyntaxFactory.EndOfLine("\n"));
        }

        var updated = type.AddMembers(member);
        if (updated.BaseList is null)
        {
            var identifier = updated.Identifier;
            var trailing = updated.TypeParameterList is null ? identifier.TrailingTrivia : updated.TypeParameterList.GetTrailingTrivia();
            updated = updated.TypeParameterList is null
                ? updated.WithIdentifier(identifier.WithTrailingTrivia())
                : updated.WithTypeParameterList(updated.TypeParameterList.WithoutTrailingTrivia());
            updated = (TypeDeclarationSyntax)updated.WithBaseList(SyntaxFactory.BaseList(SyntaxFactory.SingletonSeparatedList<BaseTypeSyntax>(baseType))
                .WithColonToken(SyntaxFactory.Token(SyntaxKind.ColonToken).WithLeadingTrivia(SyntaxFactory.Space).WithTrailingTrivia(SyntaxFactory.Space))
                .WithTrailingTrivia(trailing));
        }
        else
        {
            updated = (TypeDeclarationSyntax)updated.AddBaseListTypes(baseType);
        }

        return document.WithSyntaxRoot(root.ReplaceNode(type, updated));
    }

    private static bool Implements(ITypeSymbol type, INamedTypeSymbol iface) =>
        SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, iface)
        || type.AllInterfaces.Any(i => SymbolEqualityComparer.Default.Equals(i, iface));
}
