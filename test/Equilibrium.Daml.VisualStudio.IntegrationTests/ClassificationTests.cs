using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Text.Classification;
using Xunit;

namespace Equilibrium.Daml.VisualStudio.IntegrationTests;

public class ClassificationTests
{
    [IdeFact(MinVersion = VisualStudioVersion.VS18, MaxVersion = VisualStudioVersion.VS18), Trait("Category", "Integration")]
    public async Task A_daml_file_is_coloured_with_daml_classifications()
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        var view = Ide.OpenFile(Ide.CopyFixture(@"lexer\keywords.daml"));
        try
        {
            var classifier = Ide.ComponentModel().GetService<IClassifierAggregatorService>().GetClassifier(view.TextBuffer);
            var firstLine = view.TextBuffer.CurrentSnapshot.GetLineFromLineNumber(0).Extent;

            // "module Keywords where"
            var spans = classifier.GetClassificationSpans(firstLine);
            Assert.Contains(spans, s => s.ClassificationType.IsOfType("daml.keyword") && s.Span.GetText() == "module");
            Assert.Contains(spans, s => s.ClassificationType.IsOfType("daml.type") && s.Span.GetText() == "Keywords");
            // Theme colours come through the predefined base types.
            Assert.True(spans.First(s => s.Span.GetText() == "module").ClassificationType.IsOfType("keyword"));
        }
        finally
        {
            Ide.CloseAllDocuments();
        }
    }

    // The library loaded in the real process, the tree of a real buffer, and the way back to the lexer.
    [IdeFact(MinVersion = VisualStudioVersion.VS18, MaxVersion = VisualStudioVersion.VS18), Trait("Category", "Integration")]
    public async Task The_tree_sitter_engine_tells_names_apart_and_the_lexer_takes_over_again()
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        var buffer = Ide.OpenFile(Ide.CopyFixture(@"lexer\mini-demo-Asset.daml")).TextBuffer;
        var services = Ide.ComponentModel();
        var classifier = services.GetService<IClassifierAggregatorService>().GetClassifier(buffer);
        var before = await Ide.SetDamlOptionAsync("SyntaxEngine", "TreeSitter");
        try
        {
            Assert.True(await Ide.UntilAsync(() => Task.FromResult(Has("daml.field", "owner") && Has("daml.function", "Mint") && Has("daml.module", "DA.Assert")), TimeSpan.FromSeconds(30)), Seen());
            // The comments and keywords stay the lexer's.
            Assert.True(Has("daml.contractKeyword", "choice"), Seen());
            // The themes' colour for C# methods reaches Daml's functions.
            var registry = services.GetService<IClassificationTypeRegistryService>();
            Assert.True(registry.GetClassificationType("daml.function").IsOfType("method name"));

            // An edit is followed, through a text with an error and out of it.
            var end = buffer.CurrentSnapshot.Length;
            buffer.Insert(end, "\nadded : Int -> Int\nadded n = (n\n");
            buffer.Insert(buffer.CurrentSnapshot.Length - 1, ")");
            Assert.True(await Ide.UntilAsync(() => Task.FromResult(Has("daml.function", "added") && Has("daml.parameter", "n")), TimeSpan.FromSeconds(30)), Seen());

            await Ide.SetDamlOptionAsync("SyntaxEngine", "Lexer");
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            Assert.True(await Ide.UntilAsync(() => Task.FromResult(!Has("daml.function", "Mint") && Has("daml.type", "Mint")), TimeSpan.FromSeconds(30)), Seen());
        }
        finally
        {
            await Ide.SetDamlOptionAsync("SyntaxEngine", before!);
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            Ide.CloseAllDocuments();
        }

        System.Collections.Generic.IList<ClassificationSpan> Spans() =>
            classifier.GetClassificationSpans(new Microsoft.VisualStudio.Text.SnapshotSpan(buffer.CurrentSnapshot, 0, buffer.CurrentSnapshot.Length));

        bool Has(string type, string text) => Spans().Any(s => s.ClassificationType.IsOfType(type) && s.Span.GetText() == text);

        string Seen() => string.Join("; ", Spans().Select(s => s.ClassificationType.Classification + " " + s.Span.GetText()));
    }

    [IdeFact(MinVersion = VisualStudioVersion.VS18, MaxVersion = VisualStudioVersion.VS18), Trait("Category", "Integration")]
    public async Task Opening_a_block_comment_recolours_the_lines_below()
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        var buffer = Ide.OpenFile(Ide.CopyFixture(@"lexer\keywords.daml")).TextBuffer;
        var classifier = Ide.ComponentModel().GetService<IClassifierAggregatorService>().GetClassifier(buffer);
        try
        {
            buffer.Insert(0, "{- ");

            var line3 = buffer.CurrentSnapshot.GetLineFromLineNumber(2).Extent;
            var spans = classifier.GetClassificationSpans(line3);
            Assert.NotEmpty(spans);
            Assert.All(spans, s => Assert.True(s.ClassificationType.IsOfType("daml.comment")));
        }
        finally
        {
            Ide.CloseAllDocuments();
        }
    }
}
