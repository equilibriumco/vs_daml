using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Equilibrium.Daml.TestHelpers;
using Equilibrium.Daml.VisualStudio.Core.Outline;
using Equilibrium.Daml.VisualStudio.Core.Syntax.Tree;
using Shouldly;
using Xunit;

namespace Equilibrium.Daml.VisualStudio.TreeSitter.Tests;

/// <summary>The symbols query together with what the code makes of its matches.</summary>
public class DamlSymbolsTests
{
    private const string Source = """
        module Some.Module where

        data R = R with
            a, b : Int
            c : Text
          deriving Eq

        data Shape = Circle Int | Box with side : Int

        newtype N = N { unN : Int }

        type S = Text

        class C a where
          m : a -> Int
          n, o : a

        instance C (Optional   Int) where
          m = const 1

        template T
          with
            p : Party
          where
            signatory p

            choice Go : ()
              with
                x : Int
              controller p
              do
                let local = 1
                pure ()

            interface instance I for T where
              view = V

        interface I where
          viewtype V
          getP : Party

          choice Do : ()
            controller getP this
            do pure ()

        exception E with
            msg : Text
          where
            message msg

        f, g : Int
        f = 1
        g = 2

        h 0 = 1
        h x = x

        (+++) : Int -> Int -> Int
        x +++ y = x

        """;

    [Fact, Trait("Category", "Unit")]
    public void Every_declaration_is_there_inside_the_one_it_belongs_to()
    {
        Lines(Symbols(Source)).ShouldBe(
        [
            "Module Some.Module",
            "Type R", "  Field a", "  Field b", "  Field c",
            "Type Shape", "  Constructor Circle", "  Constructor Box", "    Field side",
            "Type N", "  Field unN",
            "TypeSynonym S",
            "Class C", "  Method m", "  Method n", "  Method o",
            "Instance C (Optional Int)",
            "Template T", "  Field p", "  Choice Go", "    Field x", "  InterfaceInstance I for T",
            "Interface I", "  Method getP", "  Choice Do",
            "Exception E", "  Field msg",
            "Function f", "Function g", "Function h", "Function (+++)",
        ]);
    }

    [Theory, Trait("Category", "Unit")]
    [InlineData("signatory", "T")]
    [InlineData("x : Int", "x")]
    [InlineData("local", "Go")]
    [InlineData("f = 1", "f")]
    [InlineData("g = 2", "g")]
    [InlineData("h x", "h")]
    [InlineData("view = V", "I for T")]
    public void The_symbol_at_the_caret_is_the_innermost(string at, string expected) =>
        DamlSymbols.At(Symbols(Source), Source.IndexOf(at, StringComparison.Ordinal))!.Name.ShouldBe(expected);

    [Fact, Trait("Category", "Unit")]
    public void Outside_declarations_there_is_none() => DamlSymbols.At(Symbols("module M where\n\n\n\nf = 1\n"), 16).ShouldBeNull();

    [Fact, Trait("Category", "Unit")]
    public void A_name_is_where_to_go_for_the_symbol()
    {
        foreach (var symbol in All(Symbols(Source)).Where(s => s.Kind is not (DamlSymbolKind.Instance or DamlSymbolKind.InterfaceInstance)))
        {
            Source.Substring(symbol.NameRange.Start, symbol.NameRange.Length).ShouldBe(symbol.Name);
        }
    }

    [Fact, Trait("Category", "Unit")]
    public void The_filter_keeps_what_matches_with_its_surroundings()
    {
        var symbols = Symbols(Source);

        Lines(DamlSymbols.Filter(symbols, " GO ")).ShouldBe(["Template T", "  Choice Go", "    Field x"]);
        Lines(DamlSymbols.Filter(symbols, "side")).ShouldBe(["Type Shape", "  Constructor Box", "    Field side"]);
        DamlSymbols.Filter(symbols, "nothing like it").ShouldBeEmpty();
        DamlSymbols.Filter(symbols, " ").ShouldBeSameAs(symbols);
    }

    // Typing breaks the code most of the time; the outline then has gaps, but nothing out of place.
    [Fact, Trait("Category", "Unit")]
    public void Broken_code_gives_symbols_too()
    {
        for (var length = 0; length < Source.Length; length += 7)
        {
            var symbols = Symbols(Source.Substring(0, length));
            symbols.ShouldAllBe(s => s.Kind != DamlSymbolKind.Field && s.Kind != DamlSymbolKind.Constructor);
            foreach (var symbol in All(symbols))
            {
                symbol.Children.ShouldAllBe(c => c.Extent.Start >= symbol.Extent.Start && c.Extent.Start + c.Extent.Length <= symbol.Extent.Start + symbol.Extent.Length);
            }
        }
        // An open bracket costs the declarations it runs into, not the ones before and after them.
        Lines(Symbols(Source.Replace("signatory p", "signatory ("))).ShouldBeSubsetOf(Lines(Symbols(Source)));
        Lines(Symbols(Source.Replace("signatory p", "signatory ("))).ShouldContain("Exception E");
    }

    [Fact, Trait("Category", "Unit")]
    public void Every_template_and_choice_of_the_samples_is_found()
    {
        foreach (var file in Directory.GetFiles(Path.Combine(Repository.Root, "samples"), "*.daml", SearchOption.AllDirectories).Where(f => !f.Contains(@"\.daml\")))
        {
            var text = File.ReadAllText(file);
            var declared = Regex.Matches(text, @"^(?:template(?! instance)| +(?:nonconsuming |preconsuming |postconsuming )?choice) +(\w+)", RegexOptions.Multiline).Cast<Match>().Select(m => m.Groups[1].Value);
            All(Symbols(text)).Where(s => s.Kind is DamlSymbolKind.Template or DamlSymbolKind.Choice).Select(s => s.Name).ShouldBe(declared, file);
        }
    }

    // The first search in a large workspace reads everything; the next ones only look at dates.
    [Fact, Trait("Category", "Unit")]
    public async Task A_thousand_files_are_searched_in_seconds()
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName())).FullName;
        try
        {
            var body = string.Concat(Enumerable.Range(0, 4).Select(i => Source.Substring(Source.IndexOf("data R", StringComparison.Ordinal)).Replace("template T", "template T" + i)));
            for (var i = 0; i < 1000; i++)
            {
                var folder = Directory.CreateDirectory(Path.Combine(root, "package" + (i % 20))).FullName;
                File.WriteAllText(Path.Combine(folder, $"M{i}.daml"), $"module M{i} where\n\n" + body);
            }
            var index = new DamlSymbolIndex((text, _) => Symbols(text));
            var sources = new DamlSourceFiles(TimeProvider.System);
            var templates = 0;
            async Task<TimeSpan> SearchAsync()
            {
                templates = 0;
                var clock = Stopwatch.StartNew();
                await index.VisitAsync(sources.In([root], CancellationToken.None), (places, _) => templates += places.Count(p => p.Kind == DamlSymbolKind.Template), CancellationToken.None);
                return clock.Elapsed;
            }

            var first = await SearchAsync();
            templates.ShouldBe(4000);
            var second = await SearchAsync();
            templates.ShouldBe(4000);

            first.ShouldBeLessThan(TimeSpan.FromSeconds(10));
            second.ShouldBeLessThan(TimeSpan.FromSeconds(1));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static readonly Lazy<DamlQuery> Query = new(() => new DamlQuery(TestGrammar.Instance, DamlQueryKind.Symbols));

    private static IReadOnlyList<DamlSymbol> Symbols(string text)
    {
        using var parser = new DamlParser(TestGrammar.Instance);
        using var tree = parser.Parse(text);
        return DamlSymbols.Build(Query.Value.Matches(tree, new StringTextSource(text), new TextRange(0, text.Length), CancellationToken.None), r => text.Substring(r.Start, r.Length));
    }

    private static IEnumerable<DamlSymbol> All(IEnumerable<DamlSymbol> symbols) => symbols.SelectMany(s => All(s.Children).Prepend(s));

    private static IEnumerable<string> Lines(IEnumerable<DamlSymbol> symbols, string indent = "") =>
        symbols.SelectMany(s => Lines(s.Children, indent + "  ").Prepend($"{indent}{s.Kind} {s.Name}"));
}
