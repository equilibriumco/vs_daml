using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using Equilibrium.Daml.TestHelpers;
using Equilibrium.Daml.VisualStudio.Core.Syntax.Tree;
using Shouldly;
using Xunit;

namespace Equilibrium.Daml.VisualStudio.TreeSitter.Tests;

public class DamlQueryTests
{
    private const string Source = "module M where\n\nf : Int\nf = g True\n\ng : Bool -> Int\ng x = h x x\n\nh : Bool -> Bool -> Int\nh a b = 1\n";

    public static IEnumerable<object[]> Kinds => Enum.GetValues(typeof(DamlQueryKind)).Cast<DamlQueryKind>().Select(k => new object[] { k });

    [Theory, Trait("Category", "Unit")]
    [MemberData(nameof(Kinds))]
    public void Every_query_that_ships_compiles_and_finds_something(DamlQueryKind kind)
    {
        var text = File.ReadAllText(Repository.Sample(@"single-package\daml\Main.daml"));
        using var parser = new DamlParser(TestGrammar.Instance);
        using var tree = parser.Parse(text);
        using var query = new DamlQuery(TestGrammar.Instance, kind);

        var matches = Matches(query, tree, text);

        matches.ShouldNotBeEmpty();
        matches.SelectMany(m => m.Captures).ShouldAllBe(c => c.Name[0] != '_' && c.Start >= 0 && c.Start + c.Length <= text.Length);
    }

    // The reviewed snapshots of the grammar's tests, which the tree-sitter CLI is held to as well.
    [Theory, Trait("Category", "Unit")]
    [InlineData(DamlQueryKind.Folds, "folds")]
    [InlineData(DamlQueryKind.Indents, "indents")]
    public void The_captures_are_those_of_the_grammars_snapshots(DamlQueryKind kind, string folder)
    {
        var path = Path.Combine(Repository.Root, @"grammar\tree-sitter-daml\test\queries", folder, "daml");
        var text = File.ReadAllText(path + ".daml").Replace("\r\n", "\n");
        // "@name startLine:startColumn-endLine:endColumn text", counted from 1.
        var expected = File.ReadAllLines(path + ".expected").Select(l => Regex.Match(l, @"^@\S+ \d+:\d+-\d+:\d+")).Where(m => m.Success).Select(m => m.Value);
        using var parser = new DamlParser(TestGrammar.Instance);
        using var tree = parser.Parse(text);
        using var query = new DamlQuery(TestGrammar.Instance, kind);

        var actual = Matches(query, tree, text).SelectMany(m => m.Captures).Select(c => $"@{c.Name} {Place(text, c.Start)}-{Place(text, c.Start + c.Length)}");

        actual.ShouldBe(expected, ignoreOrder: true);
    }

    [Fact, Trait("Category", "Unit")]
    public void The_tags_are_the_declarations_with_their_names()
    {
        var text = "module M where\n\ntemplate Iou\n  with\n    p : Party\n  where\n    signatory p\n    choice Transfer : ()\n      controller p\n      do pure ()\n";
        using var parser = new DamlParser(TestGrammar.Instance);
        using var tree = parser.Parse(text);
        using var query = new DamlQuery(TestGrammar.Instance, DamlQueryKind.Tags);

        var names = Matches(query, tree, text)
            .Where(m => m.Captures.Any(c => c.Name.StartsWith("definition.", StringComparison.Ordinal)))
            .Select(m => m.Captures.Single(c => c.Name == "name")).Select(c => text.Substring(c.Start, c.Length));

        names.ShouldBe(["M", "Iou", "Transfer"], ignoreOrder: true);
    }

    [Theory, Trait("Category", "Unit")]
    // A string: only the captures with that text.
    [InlineData("((variable) @v (#eq? @v \"g\"))", new[] { "g", "g", "g" })]
    // Two captures: the calls whose two arguments are the same.
    [InlineData("(apply (apply (variable) (variable) @a) (variable) @b (#eq? @a @b))", new[] { "x", "x" })]
    [InlineData("((function name: (variable) @f (patterns (variable) @a . (variable) @b)) (#eq? @a @b))", new string[0])]
    // Several strings.
    [InlineData("((constructor) @c (#any-of? @c \"False\" \"True\"))", new[] { "True" })]
    [InlineData("((constructor) @c (#any-of? @c \"False\" \"Tru\"))", new string[0])]
    // Captures for the predicates only are left out.
    [InlineData("((signature name: (variable) @_n) @s (#eq? @_n \"f\"))", new[] { "f : Int" })]
    public void Predicates_decide_on_the_text(string source, string[] expected)
    {
        using var parser = new DamlParser(TestGrammar.Instance);
        using var tree = parser.Parse(Source);
        using var query = new DamlQuery(TestGrammar.Instance, source);

        Matches(query, tree, Source).SelectMany(m => m.Captures).Select(c => Source.Substring(c.Start, c.Length)).ShouldBe(expected);
    }

    [Theory, Trait("Category", "Unit")]
    [InlineData("((variable) @v (#match? @v \"^g\"))", "#match?")]
    [InlineData("((variable) @v (#not-eq? @v \"g\"))", "#not-eq?")]
    [InlineData("((variable) @v (#eq? @v))", "#eq?")]
    [InlineData("((variable) @v (#any-of? @v))", "#any-of?")]
    [InlineData("((variable) @v (#any-of? @v \"a\" @v))", "#any-of?")]
    public void A_predicate_that_is_not_understood_is_an_error(string source, string named) =>
        Should.Throw<DamlQueryException>(() => new DamlQuery(TestGrammar.Instance, source)).Message.ShouldContain(named);

    [Fact, Trait("Category", "Unit")]
    public void A_mistake_in_a_query_is_reported_with_its_line() =>
        Should.Throw<DamlQueryException>(() => new DamlQuery(TestGrammar.Instance, "(variable) @v\n(no_such_node) @n")).Message.ShouldContain("line 2");

    [Fact, Trait("Category", "Unit")]
    public void Properties_a_pattern_sets_can_be_read()
    {
        using var query = new DamlQuery(TestGrammar.Instance, "(variable) @v ((constructor) @c (#set! one) (#set! two \"2\"))");

        query.PatternCount.ShouldBe(2);
        query.Properties(0).ShouldBeEmpty();
        query.Properties(1).ShouldBe(new Dictionary<string, string> { ["one"] = "", ["two"] = "2" }, ignoreOrder: true);
    }

    [Fact, Trait("Category", "Unit")]
    public void Only_matches_in_the_asked_piece_of_the_text_are_given()
    {
        using var parser = new DamlParser(TestGrammar.Instance);
        using var tree = parser.Parse(Source);
        using var query = new DamlQuery(TestGrammar.Instance, "(signature name: (variable) @v)");
        var start = Source.IndexOf("g : Bool", StringComparison.Ordinal);

        Names(new TextRange(start, 5)).ShouldBe(["g"]);
        Names(new TextRange(0, 0)).ShouldBeEmpty();
        Names(new TextRange(0, Source.Length)).ShouldBe(["f", "g", "h"]);

        IEnumerable<string> Names(TextRange range) => query.Matches(tree, new StringTextSource(Source), range, CancellationToken.None)
            .SelectMany(m => m.Captures).Select(c => Source.Substring(c.Start, c.Length));
    }

    [Fact, Trait("Category", "Unit")]
    public void A_cancelled_search_stops()
    {
        using var parser = new DamlParser(TestGrammar.Instance);
        using var tree = parser.Parse(Source);
        using var query = new DamlQuery(TestGrammar.Instance, "(variable) @v");

        Should.Throw<OperationCanceledException>(() =>
            query.Matches(tree, new StringTextSource(Source), new TextRange(0, Source.Length), new CancellationToken(canceled: true)));
    }

    [Fact, Trait("Category", "Unit")]
    public void A_disposed_query_or_tree_is_an_exception_and_not_a_crash()
    {
        using var parser = new DamlParser(TestGrammar.Instance);
        using var live = parser.Parse(Source);
        var tree = parser.Parse(Source);
        tree.Dispose();
        using var query = new DamlQuery(TestGrammar.Instance, "(variable) @v");
        var disposed = new DamlQuery(TestGrammar.Instance, "(variable) @v");
        disposed.Dispose();

        Should.Throw<ObjectDisposedException>(() => Matches(query, tree, Source));
        Should.Throw<ObjectDisposedException>(() => Matches(disposed, live, Source));
    }

    private static IReadOnlyList<SyntaxMatch> Matches(DamlQuery query, DamlTree tree, string text) =>
        query.Matches(tree, new StringTextSource(text), new TextRange(0, text.Length), CancellationToken.None);

    private static string Place(string text, int index)
    {
        var before = text.Substring(0, index);
        return $"{before.Count(c => c == '\n') + 1}:{index - (before.LastIndexOf('\n') + 1) + 1}";
    }
}
