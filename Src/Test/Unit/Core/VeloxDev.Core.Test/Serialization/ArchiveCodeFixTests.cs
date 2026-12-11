using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using VeloxDev.Generators;
using VeloxDev.Generators.CodeFixes;

namespace VeloxDev.Core.Test.Serialization;

/// <summary>
/// The lightbulbs for the archive-constructor diagnostics. The fixes edit syntax only, so an in-memory document
/// with the source shape is enough; no compilation is needed.
/// </summary>
[TestClass]
public class ArchiveCodeFixTests
{
    private const string Source = """
        using VeloxDev.MVVM;
        using VeloxDev.Serialization;

        namespace Probe;

        [Archivable]
        public class Model
        {
            [VeloxProperty] private string text = "";

            public Model(string name)
            {
                Text = name.Trim();
            }

            public string? Name { get; set; }
        }
        """;

    private static async Task<(Document Document, Diagnostic Diagnostic)> WithDiagnosticAsync()
    {
        var workspace = new AdhocWorkspace();
        var document = workspace
            .AddProject("Probe", LanguageNames.CSharp)
            .AddDocument("Model.cs", SourceText.From(Source));

        var root = (CompilationUnitSyntax)(await document.GetSyntaxRootAsync())!;
        var constructor = root.DescendantNodes().OfType<ConstructorDeclarationSyntax>().Single();
        var diagnostic = Diagnostic.Create(
            Diagnostics.RiskyArchiveConstructor,
            constructor.Identifier.GetLocation(),
            "Probe.Model",
            "Model(string)",
            "a parameter is transformed");

        return (document, diagnostic);
    }

    private static async Task<IReadOnlyList<CodeAction>> GetActionsAsync(Document document, Diagnostic diagnostic)
    {
        var actions = new List<CodeAction>();
        var context = new CodeFixContext(
            document,
            diagnostic,
            (action, _) => actions.Add(action),
            CancellationToken.None);

        await new ArchiveConstructorCodeFixProvider().RegisterCodeFixesAsync(context);
        return actions;
    }

    private static async Task<string> ApplyAsync(Document document, CodeAction action)
    {
        var operations = await action.GetOperationsAsync(CancellationToken.None);
        var changed = operations.OfType<ApplyChangesOperation>().Single().ChangedSolution;
        return (await changed.GetDocument(document.Id)!.GetTextAsync()).ToString();
    }

    private static CodeAction Find(IReadOnlyList<CodeAction> actions, string fragment)
        => actions.Single(action => action.Title.Contains(fragment, StringComparison.Ordinal));

    [TestMethod]
    public async Task TheProvider_DoesNotAddAParameterlessConstructor()
    {
        var (document, diagnostic) = await WithDiagnosticAsync();

        var titles = (await GetActionsAsync(document, diagnostic)).Select(action => action.Title).ToList();

        Assert.IsFalse(
            titles.Any(title => title.Contains("parameterless", StringComparison.OrdinalIgnoreCase)),
            "the lightbulb lists the risk points; it does not paper over the constructor");
    }

    [TestMethod]
    public async Task TheExcludeFix_MarksEveryArchiveMember()
    {
        var (document, diagnostic) = await WithDiagnosticAsync();

        var text = await ApplyAsync(document, Find(await GetActionsAsync(document, diagnostic), "Exclude"));

        StringAssert.Contains(text, "[Archive(ArchiveOptions.IgnoreField)]");
        Assert.AreEqual(2, CountOccurrences(text, "[Archive(ArchiveOptions.IgnoreField)]"),
            "the [VeloxProperty] field and the public settable property both get the marker");
    }

    [TestMethod]
    public async Task TheSuppressFix_AddsAFileLevelPragma()
    {
        var (document, diagnostic) = await WithDiagnosticAsync();

        var text = await ApplyAsync(document, Find(await GetActionsAsync(document, diagnostic), "Suppress"));

        StringAssert.Contains(text, "#pragma warning disable VELOX_JSON_CTOR003");
    }

    private static int CountOccurrences(string text, string value)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }

        return count;
    }
}
