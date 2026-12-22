using System.Collections.Generic;
using System.Linq;
using Equilibrium.Daml.VisualStudio.Core.Syntax;
using Equilibrium.Daml.VisualStudio.Core.Syntax.Tree;
using Shouldly;
using Xunit;

namespace Equilibrium.Daml.VisualStudio.Core.Tests.Syntax.Tree;

public class TreeColorsTests
{
    [Fact, Trait("Category", "Unit")]
    public void The_last_pattern_wins_among_the_captures_of_a_name()
    {
        Colored("f x", (0, 1, 1, "variable"), (0, 1, 3, "function"), (0, 1, 2, "variable.parameter"), (2, 1, 1, "variable"))
            .ShouldBe(["f daml.function", "x daml.identifier"]);
    }

    [Fact, Trait("Category", "Unit")]
    public void A_capture_of_more_than_the_name_does_not_count()
    {
        // The whole signature is captured from the same place on.
        Colored("f : Int", (0, 7, 9, "function"), (0, 1, 1, "variable")).ShouldBe(["f daml.identifier", ": daml.operator", "Int daml.type"]);
        Colored("f : Int", (0, 7, 9, "function")).ShouldBe(["f daml.identifier", ": daml.operator", "Int daml.type"]);
    }

    [Fact, Trait("Category", "Unit")]
    public void Only_names_can_change()
    {
        var text = "template 1 \"s\" + True -- c";
        var everything = Enumerable.Range(0, text.Length).SelectMany(i => Enumerable.Range(1, text.Length - i).Select(n => (i, n, 1, "function"))).ToArray();

        Colored(text, everything).ShouldBe(Colored(text));
    }

    [Fact, Trait("Category", "Unit")]
    public void A_capture_that_says_nothing_about_names_leaves_the_lexers_colour() =>
        Colored("otherwise", (0, 9, 1, "variable"), (0, 9, 2, "boolean")).ShouldBe(["otherwise daml.identifier"]);

    [Fact, Trait("Category", "Unit")]
    public void A_name_grown_by_a_keystroke_keeps_its_colour() =>
        // The tree is of the text before the x.
        Colored("summex", (0, 5, 1, "function")).ShouldBe(["summex daml.function"]);

    [Theory, Trait("Category", "Unit")]
    [InlineData("DA.Map.insert", 6, "function.call", new[] { "DA.Map. daml.module", "insert daml.function" })]
    [InlineData("DA.Map.Map", 6, "type", new[] { "DA.Map. daml.module", "Map daml.type" })]
    // In an import the last part is a module too.
    [InlineData("DA.Map", 2, "module", new[] { "DA.Map daml.module" })]
    [InlineData("DA.Map.!", 6, "operator", new[] { "DA.Map.! daml.operator" })]
    public void A_qualified_name_is_a_module_and_a_name(string text, int moduleLength, string last, string[] expected)
    {
        var name = text.LastIndexOf('.') + 1;
        Colored(text, (0, moduleLength, 1, "module"), (0, 2, 2, "module"), (name, text.Length - name, 3, last)).ShouldBe(expected);
    }

    [Fact, Trait("Category", "Unit")]
    public void Without_the_module_a_qualified_name_keeps_the_lexers_colour() =>
        Colored("DA.Map.insert", (7, 6, 1, "function")).ShouldBe(["DA.Map.insert daml.identifier"]);

    [Fact, Trait("Category", "Unit")]
    public void Captures_are_found_by_their_place_in_the_text()
    {
        var line = LineTokens.Lex(["f x"])[0];
        var colors = new TreeColors([new SyntaxMatch(0, [new SyntaxCapture(100, 1, "function")])]);

        colors.SpansOf(line, 100)[0].Classification.ShouldBe(DamlClassificationNames.Function);
        colors.SpansOf(line, 0)[0].Classification.ShouldBe(DamlClassificationNames.Identifier);
    }

    private static List<string> Colored(string text, params (int Start, int Length, int Pattern, string Name)[] captures)
    {
        var colors = new TreeColors(captures.Select(c => new SyntaxMatch(c.Pattern, [new SyntaxCapture(c.Start, c.Length, c.Name)])));
        return colors.SpansOf(LineTokens.Lex([text])[0], 0).Select(s => $"{text.Substring(s.Start, s.Length)} {s.Classification}").ToList();
    }
}
