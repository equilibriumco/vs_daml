using System;
using System.IO;
using System.Linq;
using System.Threading;
using Equilibrium.Daml.TestHelpers;
using Equilibrium.Daml.VisualStudio.Core.Syntax.Tree;
using Shouldly;
using Xunit;

namespace Equilibrium.Daml.VisualStudio.TreeSitter.Tests;

public class DamlParserTests
{
    private const string Source = "module M where\n\ntemplate T\n  with\n    p : Party\n  where\n    signatory p\n";

    private static string LargeFile { get; } = File.ReadAllText(Path.Combine(Repository.Root, @"test\fixtures\perf\large-5k.daml"));

    [Fact, Trait("Category", "Unit")]
    public void A_template_gives_the_expected_tree()
    {
        using var parser = new DamlParser(TestGrammar.Instance);
        using var tree = parser.Parse(Source);

        tree.HasError.ShouldBeFalse();
        tree.ToString().ShouldBe(
            "(daml (header module: (module (module_id))) declarations: (declarations " +
            "(template_declaration name: (name) " +
            "parameters: (with_fields field: (field name: (field_name (variable)) type: (name))) " +
            "body: (template_body (signatory_clause party: (variable))))))");
    }

    [Fact, Trait("Category", "Unit")]
    public void An_empty_text_and_a_broken_one_give_trees()
    {
        using var parser = new DamlParser(TestGrammar.Instance);
        using var empty = parser.Parse("");
        using var broken = parser.Parse("module M where\n\nf = (1\n");

        empty.HasError.ShouldBeFalse();
        broken.HasError.ShouldBeTrue();
    }

    // 2 is the smallest buffer: every character outside the first plane then meets its edge.
    [Theory, Trait("Category", "Unit")]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(7)]
    public void The_size_of_the_pieces_a_text_is_read_in_does_not_matter(int bufferSize)
    {
        var text = "module M where\r\n\r\n-- żółw \U0001F422\U0001F422 \U0001F422\r\nf : Text\r\nf = \"\U0001F422a\U0001F422\"\r\n";
        using var whole = new DamlParser(TestGrammar.Instance);
        using var pieces = new DamlParser(TestGrammar.Instance, bufferSize);
        using var query = new DamlQuery(TestGrammar.Instance, "(string) @s (comment) @c");
        using var expected = whole.Parse(text);
        using var actual = pieces.Parse(text);

        actual.HasError.ShouldBeFalse();
        actual.ToString().ShouldBe(expected.ToString());
        Captured(query, actual, text).ShouldBe(["-- żółw \U0001F422\U0001F422 \U0001F422", "\"\U0001F422a\U0001F422\""]);
    }

    [Fact, Trait("Category", "Unit")]
    public void An_edited_tree_gives_the_tree_of_a_whole_parse()
    {
        using var parser = new DamlParser(TestGrammar.Instance);
        using var old = parser.Parse(Source);
        var (text, change) = TestGrammar.Replace(Source, "    signatory p\n", "    signatory p\n    observer p\n");
        old.Edit(change);

        using var incremental = parser.Parse(text, old);
        using var whole = parser.Parse(text);

        incremental.ToString().ShouldBe(whole.ToString());
        incremental.ToString().ShouldContain("observer_clause");
        var added = text.IndexOf("observer", StringComparison.Ordinal);
        old.ChangedRanges(incremental).ShouldContain(r => r.Start <= added && added < r.Start + r.Length);
    }

    [Fact, Trait("Category", "Unit")]
    public void Trees_that_do_not_differ_have_no_changed_ranges()
    {
        using var parser = new DamlParser(TestGrammar.Instance);
        using var tree = parser.Parse(Source);
        using var same = parser.Parse(Source, tree);

        tree.ChangedRanges(same).ShouldBeEmpty();
    }

    [Fact, Trait("Category", "Unit")]
    public void Editing_a_copy_leaves_the_original_alone()
    {
        using var parser = new DamlParser(TestGrammar.Instance);
        using var query = new DamlQuery(TestGrammar.Instance, "(signatory_clause) @s");
        using var original = parser.Parse(Source);
        using var copy = original.Copy();

        copy.Edit(TestGrammar.Replace(Source, "module M", "module Longer").Change);

        Captured(query, original, Source).ShouldBe(["signatory p"]);
    }

    [Fact, Trait("Category", "Unit")]
    public void A_copy_outlives_the_original_and_the_parser()
    {
        var parser = new DamlParser(TestGrammar.Instance);
        var original = parser.Parse(Source);
        var expected = original.ToString();
        using var copy = original.Copy();

        original.Dispose();
        parser.Dispose();

        copy.ToString().ShouldBe(expected);
        original.ToString().ShouldBe("(disposed)");
        Should.Throw<ObjectDisposedException>(() => original.HasError);
        Should.Throw<ObjectDisposedException>(() => original.Copy());
        Should.Throw<ObjectDisposedException>(() => parser.Parse(Source));
    }

    [Fact, Trait("Category", "Unit")]
    public void A_cancelled_parse_stops_and_the_parser_goes_on_with_another_text()
    {
        using var parser = new DamlParser(TestGrammar.Instance);
        using var cancellation = new CancellationTokenSource();
        // Cancelled from inside the parse, once it has asked for some of the text.
        var text = new WatchedText(LargeFile, position => { if (position > 20_000) { cancellation.Cancel(); } });

        Should.Throw<OperationCanceledException>(() => parser.Parse(text, null, TestGrammar.NoLimit, cancellation.Token));

        text.LastPosition.ShouldBeLessThan(LargeFile.Length / 2);
        using var tree = parser.Parse(Source);
        tree.HasError.ShouldBeFalse();
    }

    [Fact, Trait("Category", "Unit")]
    public void A_parse_cancelled_before_it_starts_reads_nothing()
    {
        using var parser = new DamlParser(TestGrammar.Instance);
        var text = new WatchedText(Source, _ => { });

        Should.Throw<OperationCanceledException>(() => parser.Parse(text, null, TestGrammar.NoLimit, new CancellationToken(canceled: true)));

        text.LastPosition.ShouldBe(-1);
    }

    [Fact, Trait("Category", "Unit")]
    public void A_parse_out_of_time_gives_no_tree()
    {
        using var parser = new DamlParser(TestGrammar.Instance);

        parser.Parse(new StringTextSource(LargeFile), null, TimeSpan.Zero, CancellationToken.None).ShouldBeNull();

        using var tree = parser.Parse(Source);
        tree.HasError.ShouldBeFalse();
    }

    [Fact, Trait("Category", "Unit")]
    public void What_the_text_throws_reaches_the_caller_and_not_native_code()
    {
        using var parser = new DamlParser(TestGrammar.Instance);
        var text = new WatchedText(LargeFile, position => { if (position > 20_000) { throw new InvalidOperationException("gone"); } });

        Should.Throw<InvalidOperationException>(() => parser.Parse(text, null, TestGrammar.NoLimit, CancellationToken.None)).Message.ShouldBe("gone");

        using var tree = parser.Parse(Source);
        tree.HasError.ShouldBeFalse();
    }

    [Fact, Trait("Category", "Unit")]
    public void Parsers_and_trees_made_and_freed_many_times_do_not_pile_up_memory()
    {
        // A first round, so that what is allocated once is there already.
        Round();
        var before = PrivateBytes();
        for (var i = 0; i < 20; i++)
        {
            Round();
        }

        // One tree of this file takes about 20 MiB; a leak of any of them would show.
        (PrivateBytes() - before).ShouldBeLessThan(100L << 20);

        static void Round()
        {
            using var parser = new DamlParser(TestGrammar.Instance);
            using var tree = parser.Parse(LargeFile);
            using var copy = tree.Copy();
            using var again = parser.Parse(LargeFile, copy);
            tree.ChangedRanges(again).ShouldBeEmpty();
        }

        static long PrivateBytes()
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            using var process = System.Diagnostics.Process.GetCurrentProcess();
            return process.PrivateMemorySize64;
        }
    }

    private static string[] Captured(DamlQuery query, DamlTree tree, string text) =>
        [.. query.Matches(tree, new StringTextSource(text), new TextRange(0, text.Length), CancellationToken.None)
            .SelectMany(m => m.Captures).Select(c => text.Substring(c.Start, c.Length))];

    private sealed class WatchedText(string text, Action<int> onRead) : ITextSource
    {
        public int LastPosition { get; private set; } = -1;

        public int Length => text.Length;

        public void CopyTo(int position, char[] destination, int count)
        {
            LastPosition = position;
            onRead(position);
            text.CopyTo(position, destination, 0, count);
        }
    }
}
