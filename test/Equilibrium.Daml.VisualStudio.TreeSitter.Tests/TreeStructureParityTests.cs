using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Equilibrium.Daml.TestHelpers;
using Equilibrium.Daml.VisualStudio.Core.Syntax;
using Equilibrium.Daml.VisualStudio.Core.Syntax.Tree;
using Shouldly;
using Xunit;
using TextPosition = Equilibrium.Daml.VisualStudio.Core.Syntax.Tree.TextPosition;

namespace Equilibrium.Daml.VisualStudio.TreeSitter.Tests;

/// <summary>The foldable regions with the tree against those of the layout alone.</summary>
public class TreeStructureParityTests
{
    [Fact, Trait("Category", "Unit")]
    public void On_every_layout_fixture_the_regions_are_those_of_the_layout()
    {
        var differences = new List<string>();
        foreach (var file in Directory.GetFiles(Path.Combine(Repository.Root, @"test\fixtures\layout"), "*.daml"))
        {
            var (lines, layout, refined) = Both(File.ReadAllText(file));
            refined.ShouldAllBe(s => s.EndLine > s.StartLine && s.EndLine < lines.Count);
            refined.Select(s => s.StartLine).ShouldBeInOrder();
            foreach (var spec in layout)
            {
                refined.Any(s => s with { EndLine = spec.EndLine } == spec && s.EndLine >= spec.EndLine).ShouldBeTrue($"{file}: {spec}");
            }
            differences.AddRange(refined.Except(layout).Select(s => $"{Path.GetFileNameWithoutExtension(file)} {s.StartLine + 1}-{s.EndLine + 1} {lines[s.StartLine].Trim()}"));
        }

        // The fixtures have none of what the tree adds; anything here is a difference to look at.
        differences.ShouldBeEmpty();
    }

    [Fact, Trait("Category", "Unit")]
    public void A_file_improves_where_the_layout_is_wrong()
    {
        var source = "module M where\n\n-- First\n-- second\n-- third\nholidays : [Int]\nholidays = [\n    1\n  , 2\n]\n\nf x = g x\n  where\n    g 0 = 1\n    g y\n      | y > 1 = 2\n      | True = 3\n";

        var (_, layout, refined) = Both(source);

        refined.Except(layout).Select(s => (s.StartLine, s.EndLine, s.CollapsedForm)).ShouldBe([(2, 4, "-- First …"), (5, 9, "holidays …"), (14, 16, "…")]);
        layout.ShouldContain(s => s.StartLine == 5 && s.EndLine == 8);
    }

    private static (IReadOnlyList<string> Lines, IReadOnlyList<StructureSpec> Layout, IReadOnlyList<StructureSpec> Refined) Both(string text)
    {
        text = text.Replace("\r\n", "\n");
        var lines = text.Split('\n');
        var starts = new List<int> { 0 };
        starts.AddRange(Enumerable.Range(0, text.Length).Where(i => text[i] == '\n').Select(i => i + 1));
        using var parser = new DamlParser(TestGrammar.Instance);
        using var tree = parser.Parse(text);
        var layout = StructureRules.FromBlocks(LayoutAnalyzer.Analyze(LineTokens.Lex(lines)), lines);
        using var folds = new DamlQuery(TestGrammar.Instance, DamlQueryKind.Folds);
        using var errors = new DamlQuery(TestGrammar.Instance, "(ERROR) @error");
        return (lines, layout, TreeStructure.Refine(layout, Regions(folds), Regions(errors), lines));

        IReadOnlyList<TreeRegion> Regions(DamlQuery query) =>
            TreeStructure.Regions(query.Matches(tree, new StringTextSource(text), new TextRange(0, text.Length), CancellationToken.None), PositionOf, lines);

        TextPosition PositionOf(int index)
        {
            var line = starts.BinarySearch(index);
            line = line >= 0 ? line : ~line - 1;
            return new TextPosition(line, index - starts[line]);
        }
    }
}
