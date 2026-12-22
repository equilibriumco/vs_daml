using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using Equilibrium.Daml.TestHelpers;
using Equilibrium.Daml.VisualStudio.Core.Syntax;
using Equilibrium.Daml.VisualStudio.Core.Syntax.Tree;
using Shouldly;
using Xunit;

namespace Equilibrium.Daml.VisualStudio.TreeSitter.Tests;

/// <summary>The colours from the tree against the lexer's, on every file the lexer is tested with.</summary>
public class TreeColorsParityTests
{
    private static readonly Dictionary<string, string> Base = new()
    {
        [DamlClassificationNames.Function] = DamlClassificationNames.Identifier,
        [DamlClassificationNames.Field] = DamlClassificationNames.Identifier,
        [DamlClassificationNames.Parameter] = DamlClassificationNames.Identifier,
        [DamlClassificationNames.Constructor] = DamlClassificationNames.Type,
        [DamlClassificationNames.Module] = DamlClassificationNames.Type,
    };

    private static readonly string Fixtures = Path.Combine(Repository.Root, @"test\fixtures");

    // Lexer's classification, the tree's, and why that is right; one entry a line.
    private static readonly HashSet<(string Lexer, string Tree)> Allowed =
        [.. Regex.Matches(File.ReadAllText(Path.Combine(Fixtures, @"classification\parity-allowlist.json")),
            "\"lexer\": \"([^\"]+)\", \"tree\": \"([^\"]+)\", \"reason\": \"[^\"]+\"").Cast<Match>().Select(m => (m.Groups[1].Value, m.Groups[2].Value))];

    [Fact, Trait("Category", "Unit")]
    public void The_tree_only_refines_what_the_lexer_says_but_for_the_listed_exceptions()
    {
        using var parser = new DamlParser(TestGrammar.Instance);
        using var query = new DamlQuery(TestGrammar.Instance, DamlQueryKind.Highlights);
        var differences = new Dictionary<(string Lexer, string Tree), string>();
        var refined = new HashSet<string>();
        foreach (var file in Directory.GetFiles(Path.Combine(Fixtures, "lexer"), "*.daml").Concat(Directory.GetFiles(Path.Combine(Fixtures, "layout"), "*.daml")))
        {
            foreach (var (text, lexer, tree) in Lines(File.ReadAllText(file), parser, query))
            {
                // The same characters are coloured; a qualified name may be in two pieces.
                Covered(tree).ShouldBe(Covered(lexer), $"{file}: {text}");
                foreach (var span in tree)
                {
                    var whole = lexer.Single(l => l.Start <= span.Start && span.Start < l.Start + l.Length);
                    refined.Add(span.Classification);
                    var qualifier = span.Classification == DamlClassificationNames.Module && text[span.Start + span.Length - 1] == '.';
                    if (!qualifier && (Base.TryGetValue(span.Classification, out var parent) ? parent : span.Classification) != whole.Classification)
                    {
                        differences[(whole.Classification, span.Classification)] = $"{Path.GetFileName(file)}: `{text.Substring(span.Start, span.Length)}` in `{text.Trim()}`";
                    }
                }
            }
        }

        differences.Where(d => !Allowed.Contains(d.Key)).ShouldBeEmpty();
        Allowed.Where(a => !differences.ContainsKey(a)).ShouldBeEmpty("an exception nothing needs any more");
        Base.Keys.ShouldBeSubsetOf(refined);
    }

    [Fact, Trait("Category", "Unit")]
    public void A_contract_is_coloured_as_expected()
    {
        var text = "module Main where\n\nimport DA.Map qualified as Map\n\ntemplate Iou\n  with\n    owner : Party\n  where\n    signatory owner\n    choice Give : ContractId Iou\n"
            + "      with\n        to : Party\n      controller owner\n      do create this with owner = to\n\nf : Int -> Optional Int\nf n = Some (Map.size n)\n";
        using var parser = new DamlParser(TestGrammar.Instance);
        using var query = new DamlQuery(TestGrammar.Instance, DamlQueryKind.Highlights);

        Lines(text, parser, query).SelectMany(l => l.Tree.Where(s => Base.ContainsKey(s.Classification)).Select(s => $"{l.Text.Substring(s.Start, s.Length)} {s.Classification.Substring(5)}"))
            .ShouldBe(
            [
                "Main module", "DA.Map module", "Map module",
                "owner field", "Give function", "to field", "create function", "owner field",
                "f function", "f function", "n parameter", "Some constructor", "Map. module", "size function",
            ]);
    }

    private static IEnumerable<(string Text, IReadOnlyList<ClassifiedSpan> Lexer, IReadOnlyList<ClassifiedSpan> Tree)> Lines(string text, DamlParser parser, DamlQuery query)
    {
        text = text.Replace("\r\n", "\n");
        using var tree = parser.Parse(text);
        var colors = new TreeColors(query.Matches(tree, new StringTextSource(text), new TextRange(0, text.Length), CancellationToken.None));
        var start = 0;
        foreach (var line in LineTokens.Lex(text.Split('\n')))
        {
            yield return (line.Text, ClassificationMapper.SpansOf(line), colors.SpansOf(line, start));
            start += line.Text.Length + 1;
        }
    }

    private static List<int> Covered(IReadOnlyList<ClassifiedSpan> spans) => [.. spans.SelectMany(s => Enumerable.Range(s.Start, s.Length))];
}
