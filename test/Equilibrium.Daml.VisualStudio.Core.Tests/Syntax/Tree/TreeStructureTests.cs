using System.Collections.Generic;
using System.Linq;
using Equilibrium.Daml.VisualStudio.Core.Syntax;
using Equilibrium.Daml.VisualStudio.Core.Syntax.Tree;
using Shouldly;
using Xunit;
using TextPosition = Equilibrium.Daml.VisualStudio.Core.Syntax.Tree.TextPosition;

namespace Equilibrium.Daml.VisualStudio.Core.Tests.Syntax.Tree;

public class TreeStructureTests
{
    [Fact, Trait("Category", "Unit")]
    public void A_declaration_goes_on_to_the_bracket_that_closes_it()
    {
        string[] lines = ["data R = R {", "  a : Int", "}", "x : [Int]", "x = [", "  1", "]", "y = 1"];

        var refined = Refine(lines, [new(0, 0, 2), new(4, 0, 6)]);

        refined.ShouldBe(
        [
            new StructureSpec(StructureKind.Type, 0, 0, 2, 0, "data R …"),
            new StructureSpec(StructureKind.Member, 3, 0, 6, 4, "x …"),
        ]);
    }

    [Fact, Trait("Category", "Unit")]
    public void Runs_of_comments_and_local_functions_are_added()
    {
        string[] lines =
        [
            "-- one", "-- two", "-- three", // 0
            "f = g",                        // 3
            "  where",                      // 4
            "    g x",                      // 5
            "      | x = 1",                // 6
            "      | True = 2",             // 7
        ];

        var refined = Refine(lines, [new(0, 0, 2), new(3, 0, 7), new(5, 4, 7)]);

        refined.Select(s => (s.StartLine, s.StartColumn, s.EndLine, s.CollapsedForm)).ShouldBe(
        [
            (0, 0, 2, "-- one …"),
            (3, 0, 7, "f …"),
            (4, StructureSpec.EndOfLine, 7, "…"),
            (5, StructureSpec.EndOfLine, 7, "…"),
        ]);
    }

    [Fact, Trait("Category", "Unit")]
    public void Short_and_known_ones_and_those_in_the_middle_of_a_line_are_not_added()
    {
        string[] lines = ["-- one", "-- two", "f = do", "  a", "  b"];

        Refine(lines, [new(0, 0, 1), new(2, 0, 4), new(2, 4, 4)]).ShouldBe(Layout(lines));
    }

    [Fact, Trait("Category", "Unit")]
    public void Where_the_text_has_an_error_the_layout_decides()
    {
        string[] lines = ["data R = R {", "  a : Int", "}", "-- one", "-- two", "-- three"];

        Refine(lines, [new(0, 0, 2), new(3, 0, 5)], new TreeRegion(1, 2, 1)).ShouldBe(
            [.. Layout(lines), new StructureSpec(StructureKind.Nonstructural, 3, 0, 5, 3, "-- one …")]);
        Refine(lines, [new(0, 0, 2), new(3, 0, 5)], new TreeRegion(0, 0, 5)).ShouldBe(Layout(lines));
    }

    [Theory, Trait("Category", "Unit")]
    [InlineData(0, 4, 1)] // "ab\ncd": the end is inside the last line
    [InlineData(0, 6, 1)] // over the line break after it
    [InlineData(0, 9, 1)] // and over blank lines
    [InlineData(9, 1, 4)]
    public void A_node_ends_on_its_last_line_with_text(int start, int length, int expectedEnd)
    {
        string[] lines = ["ab", "cd", "", "  ", "e"];
        var starts = new[] { 0, 3, 6, 7, 10 };
        TextPosition PositionOf(int index)
        {
            var line = starts.Count(s => s <= index) - 1;
            return new TextPosition(line, index - starts[line]);
        }

        var region = TreeStructure.Regions([new SyntaxMatch(0, [new SyntaxCapture(start == 9 ? 10 : start, length, "fold")])], PositionOf, lines).ShouldHaveSingleItem();

        region.EndLine.ShouldBe(expectedEnd);
    }

    private static IReadOnlyList<StructureSpec> Layout(string[] lines) =>
        StructureRules.FromBlocks(LayoutAnalyzer.Analyze(LineTokens.Lex(lines)), lines);

    private static IReadOnlyList<StructureSpec> Refine(string[] lines, TreeRegion[] folds, params TreeRegion[] errors) =>
        TreeStructure.Refine(Layout(lines), folds, errors, lines);
}
