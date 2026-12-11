using System.Collections.Generic;
using System.Collections.Immutable;
using System.Composition;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Formatting;

namespace VeloxDev.Generators.CodeFixes;

/// <summary>
/// The lightbulbs for the archive-constructor diagnostics: exclude the type's state from the document, or
/// suppress the diagnostic in the file. The diagnostic itself lists the constructor's timing points.
/// </summary>
/// <remarks>
/// The diagnostics are reported by <see cref="VeloxJson"/>; a code fix provider lives in the same analyzer
/// assembly and is discovered by the IDE. The fixes only edit syntax — no semantic model is needed, because the
/// archive generator itself works from the syntax of the declaration.
/// </remarks>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(ArchiveConstructorCodeFixProvider))]
[Shared]
public sealed class ArchiveConstructorCodeFixProvider : CodeFixProvider
{
    /// <inheritdoc/>
    public override ImmutableArray<string> FixableDiagnosticIds { get; } = ImmutableArray.Create(
        Diagnostics.NoUsableArchiveConstructor.Id,
        Diagnostics.AmbiguousArchiveConstructor.Id,
        Diagnostics.RiskyArchiveConstructor.Id);

    /// <inheritdoc/>
    public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

    /// <inheritdoc/>
    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        if (root is null) return;

        var node = root.FindNode(context.Span, getInnermostNodeForTie: true);
        var declaration = node.FirstAncestorOrSelf<TypeDeclarationSyntax>();
        if (declaration is null) return;

        var diagnostic = context.Diagnostics[0];

        if (CanExcludeState(declaration))
        {
            context.RegisterCodeFix(
                CodeAction.Create(
                    "Exclude this type's state from the archive",
                    cancellationToken => ExcludeStateAsync(context.Document, declaration, cancellationToken),
                    "VeloxDev.ArchiveConstructor.ExcludeState"),
                diagnostic);
        }

        context.RegisterCodeFix(
            CodeAction.Create(
                $"Suppress {diagnostic.Id} in this file",
                cancellationToken => SuppressInFileAsync(context.Document, diagnostic.Id, cancellationToken),
                "VeloxDev.ArchiveConstructor.Suppress." + diagnostic.Id),
            diagnostic);
    }

    /// <summary>Whether the type has members the archive would include and the fix can mark ignored.</summary>
    private static bool CanExcludeState(TypeDeclarationSyntax declaration)
        => declaration.Members.Any(IsUnmarkedArchiveState);

    /// <summary>Marks every archive member of the type with <c>[Archive(ArchiveOptions.IgnoreField)]</c>.</summary>
    private static async Task<Document> ExcludeStateAsync(
        Document document,
        TypeDeclarationSyntax declaration,
        CancellationToken cancellationToken)
    {
        var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null) return document;

        var members = declaration.Members.Where(IsUnmarkedArchiveState).ToList();
        if (members.Count == 0) return document;

        var updated = declaration.ReplaceNodes(members, (original, _) => original switch
        {
            FieldDeclarationSyntax field => field.AddAttributeLists(CreateIgnoreAttribute()),
            PropertyDeclarationSyntax property => property.AddAttributeLists(CreateIgnoreAttribute()),
            _ => original,
        });

        var newRoot = root.ReplaceNode(declaration, updated);
        if (newRoot is CompilationUnitSyntax compilationUnit
            && !compilationUnit.Usings.Any(usingDirective =>
                usingDirective.Name is { } name && name.ToString() == "VeloxDev.Serialization"))
        {
            newRoot = compilationUnit.AddUsings(
                SyntaxFactory.UsingDirective(SyntaxFactory.ParseName("VeloxDev.Serialization"))
                    .WithAdditionalAnnotations(Formatter.Annotation));
        }

        return document.WithSyntaxRoot(Formatter.Format(newRoot, document.Project.Solution.Workspace, cancellationToken: cancellationToken));
    }

    /// <summary>Adds a file-level <c>#pragma warning disable</c> for the diagnostic.</summary>
    private static async Task<Document> SuppressInFileAsync(
        Document document,
        string diagnosticId,
        CancellationToken cancellationToken)
    {
        var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null) return document;

        var firstToken = root.GetFirstToken(includeZeroWidth: true);
        var leading = firstToken.LeadingTrivia.ToFullString();
        if (leading.IndexOf("#pragma warning disable " + diagnosticId, System.StringComparison.Ordinal) >= 0)
            return document;

        var pragma = SyntaxFactory.ParseLeadingTrivia(
            $"#pragma warning disable {diagnosticId} // the archive activation is intentional\n");
        var newRoot = root.ReplaceToken(
            firstToken,
            firstToken.WithLeadingTrivia(pragma.Concat(firstToken.LeadingTrivia)));
        return document.WithSyntaxRoot(newRoot);
    }

    private static bool IsUnmarkedArchiveState(MemberDeclarationSyntax member)
    {
        if (HasAttribute(member, "Archive") || HasAttribute(member, "JsonIgnore")) return false;

        return member switch
        {
            FieldDeclarationSyntax field => HasAttribute(field, "VeloxProperty"),
            // Implicit accessors inherit the property's accessibility; only an explicitly narrower setter is out.
            PropertyDeclarationSyntax property => property.Modifiers.Any(SyntaxKind.PublicKeyword)
                && property.AccessorList?.Accessors.Any(accessor =>
                    accessor.IsKind(SyntaxKind.SetAccessorDeclaration)
                    && (accessor.Modifiers.Count == 0 || accessor.Modifiers.Any(SyntaxKind.PublicKeyword))) == true,
            _ => false,
        };
    }

    private static bool HasAttribute(MemberDeclarationSyntax member, string name)
        => member.AttributeLists
            .SelectMany(static list => list.Attributes)
            .Any(attribute =>
            {
                var text = attribute.Name.ToString();
                return text == name
                       || text == name + "Attribute"
                       || text.EndsWith("." + name, System.StringComparison.Ordinal)
                       || text.EndsWith("." + name + "Attribute", System.StringComparison.Ordinal);
            });

    private static AttributeListSyntax CreateIgnoreAttribute()
        => SyntaxFactory.AttributeList(
                SyntaxFactory.SingletonSeparatedList(
                    SyntaxFactory.Attribute(
                        SyntaxFactory.IdentifierName("Archive"),
                        SyntaxFactory.AttributeArgumentList(
                            SyntaxFactory.SingletonSeparatedList(
                                SyntaxFactory.AttributeArgument(
                                    SyntaxFactory.MemberAccessExpression(
                                        SyntaxKind.SimpleMemberAccessExpression,
                                        SyntaxFactory.IdentifierName("ArchiveOptions"),
                                        SyntaxFactory.IdentifierName("IgnoreField"))))))))
            .WithAdditionalAnnotations(Formatter.Annotation);
}
