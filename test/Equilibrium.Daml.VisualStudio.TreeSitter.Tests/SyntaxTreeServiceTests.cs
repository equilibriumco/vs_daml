using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Equilibrium.Daml.TestHelpers;
using Equilibrium.Daml.VisualStudio.Core.Logging;
using Equilibrium.Daml.VisualStudio.Core.Syntax.Tree;
using Microsoft.Extensions.Time.Testing;
using Shouldly;
using Xunit;

namespace Equilibrium.Daml.VisualStudio.TreeSitter.Tests;

public class SyntaxTreeServiceTests
{
    private const string Source = "module M where\n\ntemplate T\n  with\n    p : Party\n  where\n    signatory p\n\nf : Int -> Int\nf x = x\n";

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    // No test should fail because the machine was busy.
    private static readonly SyntaxTreeLimits Generous = new() { Budget = TimeSpan.FromSeconds(30) };

    [Fact, Trait("Category", "Unit")]
    public async Task A_document_gets_a_tree_and_keeps_it_up_to_date()
    {
        var document = new Document(Source);
        using var service = document.Open(Generous);
        await Settled(service);

        using (var first = service.Lease())
        {
            first.ShouldNotBeNull().Version.ShouldBe(document.Current);
            first.Tree.ToString().ShouldBe(Whole(document.Text));
        }
        document.Edit("    signatory p\n", "    signatory p\n    observer p\n");
        await Settled(service);

        using var second = service.Lease();
        second.ShouldNotBeNull().Version.ShouldBe(document.Current);
        second.Tree.ToString().ShouldBe(Whole(document.Text));
    }

    // Random work on a file, through texts with errors, in transactions of several changes, faster than
    // the worker follows at times. Whenever the text has no errors, the tree has to be the one of a whole parse.
    [Fact, Trait("Category", "Unit")]
    public async Task After_any_edits_the_tree_is_that_of_a_whole_parse()
    {
        string[] sources = [Source, Source.Replace("\n", "\r\n"), File.ReadAllText(Repository.Sample(@"single-package\daml\Main.daml"))];
        string[] pieces = ["with", "where", "do", "(", ")", " ", "\n", "\r\n", "\r", "  ", "=", ":", "x", "\"", "--", "{-", "\U0001F422", "import A\n", "<-", "\n    "];
        var random = new Random(20261222);
        var (compared, broken) = (0, 0);
        using var parser = new DamlParser(TestGrammar.Instance);
        using var everyNode = new DamlQuery(TestGrammar.Instance, "(_) @node");
        for (var round = 0; round < 1000; round++)
        {
            var document = new Document(sources[round % sources.Length]);
            using var service = document.Open(Generous);
            var texts = new List<string> { document.Text };
            for (var i = random.Next(1, 5); i > 0; i--)
            {
                document.EditAtRandom(random, pieces);
                texts.Add(document.Text);
                if (random.Next(2) == 0) { await Settled(service); }
            }
            await Compare(service, document);
            // Undo, back to a text without errors, which is where recovery could leave a wrong tree behind.
            for (var i = texts.Count - 2; i >= 0; i--)
            {
                document.Undo(texts[i]);
            }
            await Compare(service, document);
        }
        compared.ShouldBeGreaterThan(1000);
        broken.ShouldBeGreaterThan(100);

        // Where every node starts. An end may differ by the blanks after it, depending on what was reused.
        List<int> Starts(DamlTree tree, string text) =>
            [.. everyNode.Matches(tree, new StringTextSource(text), new TextRange(0, text.Length), CancellationToken.None).Select(m => m.Captures[0].Start)];

        async Task Compare(SyntaxTreeService service, Document document)
        {
            await Settled(service);
            using var lease = service.Lease().ShouldNotBeNull();
            lease.Version.ShouldBe(document.Current);
            using var whole = parser.Parse(document.Text);
            lease.Tree.HasError.ShouldBe(whole.HasError);
            if (whole.HasError) { broken++; return; }
            compared++;
            lease.Tree.ToString().ShouldBe(whole.ToString(), document.Text);
            Starts(lease.Tree, document.Text).ShouldBe(Starts(whole, document.Text), document.Text);
        }
    }

    [Fact, Trait("Category", "Unit")]
    public async Task While_a_parse_runs_later_versions_wait_and_only_the_newest_is_parsed()
    {
        var document = new Document(Source);
        using var service = document.Open(Generous);
        await Settled(service);
        var versions = Versions(service);

        using var held = document.HoldNext();
        document.Edit("signatory p", "signatory q");
        held.Reached.Wait(Patience).ShouldBeTrue();
        document.Edit("f x = x", "f y = y");
        document.Edit("module M", "module N");
        document.Edit("p : Party", "q : Party");
        // Nothing waits for the parse: there is a tree to read all the time.
        using (var meanwhile = service.Lease())
        {
            meanwhile.ShouldNotBeNull().Version.Number.ShouldBe(0);
        }
        held.Release();
        await Settled(service);

        versions.ShouldBe([1L, 4L]);
        using var lease = service.Lease();
        lease.ShouldNotBeNull().Tree.ToString().ShouldBe(Whole(document.Text));
    }

    [Fact, Trait("Category", "Unit")]
    public async Task A_name_replaced_by_another_of_the_same_length_is_reported()
    {
        var document = new Document(Source);
        using var service = document.Open(Generous);
        await Settled(service);
        SyntaxTreeChangedEventArgs? change = null;
        service.Changed += (_, e) => change = e;

        document.Edit("Party", "Panda");
        await Settled(service);

        // The tree has the same nodes in the same places; only the text differs.
        change.ShouldNotBeNull().HasTree.ShouldBeTrue();
        change.Ranges.ShouldBe([new TextRange(document.Text.IndexOf("Panda", StringComparison.Ordinal), 5)]);
    }

    [Fact, Trait("Category", "Unit")]
    public async Task A_change_of_structure_is_reported_beyond_the_changed_text()
    {
        var document = new Document("module M where\n\nf = 1\ng = 2\n");
        using var service = document.Open(Generous);
        await Settled(service);
        SyntaxTreeChangedEventArgs? change = null;
        service.Changed += (_, e) => change = e;

        // The rest of the file becomes a comment.
        document.Edit("f = 1", "{- f = 1");
        await Settled(service);

        var last = document.Text.LastIndexOf('g');
        change.ShouldNotBeNull().Ranges.ShouldContain(r => r.Start <= last && last < r.Start + r.Length);
        change.Ranges.ShouldAllBe(r => r.Start >= 0 && r.Start + r.Length <= document.Text.Length);
    }

    [Fact, Trait("Category", "Unit")]
    public async Task A_step_that_was_not_reported_leads_to_a_whole_parse()
    {
        var document = new Document(Source);
        using var service = document.Open(Generous);
        await Settled(service);
        SyntaxTreeChangedEventArgs? change = null;
        service.Changed += (_, e) => change = e;

        document.EditUnreported("module M", "module Longer");
        document.Edit("signatory p", "signatory q");
        await Settled(service);

        change.ShouldNotBeNull().Ranges.ShouldBe([new TextRange(0, document.Text.Length)]);
        using var lease = service.Lease();
        lease.ShouldNotBeNull().Tree.ToString().ShouldBe(Whole(document.Text));
    }

    [Fact, Trait("Category", "Unit")]
    public async Task A_step_to_an_older_version_is_ignored()
    {
        var document = new Document(Source);
        using var service = document.Open(Generous);
        document.Edit("signatory p", "signatory q");
        await Settled(service);

        service.TextChanged(new TextStep(new TextVersion(0, new StringTextSource(""), 1), new TextVersion(1, new StringTextSource(""), 1), []));
        await Settled(service);

        using var lease = service.Lease();
        lease.ShouldNotBeNull().Version.ShouldBe(document.Current);
    }

    [Fact, Trait("Category", "Unit")]
    public async Task A_text_over_the_limits_has_no_tree_until_it_is_small_again()
    {
        var document = new Document(Source);
        using var service = document.Open(Generous with { MaxLength = Source.Length + 5, MaxLines = 20 });
        await Settled(service);
        var hadTree = new List<bool>();
        service.Changed += (_, e) => hadTree.Add(e.HasTree);

        document.Edit("module M", "module MuchLonger");
        await Settled(service);
        service.Lease().ShouldBeNull();

        document.Edit("module MuchLonger", "module M");
        await Settled(service);
        using (var lease = service.Lease())
        {
            lease.ShouldNotBeNull().Tree.ToString().ShouldBe(Whole(Source));
        }

        document.Lines = 21;
        document.Edit("module M", "module N");
        await Settled(service);
        service.Lease().ShouldBeNull();
        hadTree.ShouldBe([false, true, false]);
    }

    [Fact, Trait("Category", "Unit")]
    public async Task A_parse_that_ran_out_of_time_is_tried_again_when_the_text_rests()
    {
        var logger = new RecordingLogger();
        var limits = new SyntaxTreeLimits { Budget = TimeSpan.Zero, IdleDelay = TimeSpan.FromMilliseconds(50), IdleBudget = TimeSpan.FromSeconds(30) };
        var document = new Document(LargeText);
        using var service = document.Open(limits, logger);
        await Settled(service);

        using var lease = service.Lease();
        lease.ShouldNotBeNull().Version.ShouldBe(document.Current);
        logger.Entries.ShouldBeEmpty();
    }

    [Fact, Trait("Category", "Unit")]
    public async Task A_text_that_takes_too_long_even_then_gets_no_tree_and_the_worker_rests()
    {
        var logger = new RecordingLogger();
        var limits = new SyntaxTreeLimits { Budget = TimeSpan.Zero, IdleDelay = TimeSpan.Zero, IdleBudget = TimeSpan.Zero };
        var document = new Document(LargeText);
        using var service = document.Open(limits, logger);
        await Settled(service);

        service.Lease().ShouldBeNull();
        logger.Entries.ShouldHaveSingleItem().Level.ShouldBe(DamlLogLevel.Warning);
    }

    [Fact, Trait("Category", "Unit")]
    public async Task A_failure_costs_one_tree_and_not_the_worker()
    {
        var logger = new RecordingLogger();
        var document = new Document(Source);
        using var service = document.Open(Generous, logger);
        await Settled(service);

        document.FailNext(new InvalidOperationException("gone"));
        document.Edit("signatory p", "signatory q");
        await Settled(service);
        service.Lease().ShouldBeNull();
        logger.Entries.ShouldHaveSingleItem().Exception.ShouldBeOfType<InvalidOperationException>();

        document.Edit("signatory q", "signatory p");
        await Settled(service);
        using var lease = service.Lease();
        lease.ShouldNotBeNull().Tree.ToString().ShouldBe(Whole(Source));
    }

    [Fact, Trait("Category", "Unit")]
    public async Task Without_the_library_there_are_no_trees_and_one_message()
    {
        var logger = new RecordingLogger();
        var health = new SyntaxTreeHealth();
        var missing = new Lazy<DamlGrammar>(() => DamlGrammar.Load(@"C:\no\such\daml_ts.dll"));
        var first = new TextVersion(0, new StringTextSource(Source), 1);
        using var service = new SyntaxTreeService(missing, first, Generous, logger, health);
        await Settled(service);
        service.TextChanged(new TextStep(first, first with { Number = 1 }, []));
        await Settled(service);

        service.Lease().ShouldBeNull();
        logger.Entries.ShouldHaveSingleItem().Exception.ShouldBeOfType<GrammarLoadException>().Failure.ShouldBe(GrammarLoadFailure.NotFound);
        health.IsGivenUp.ShouldBeTrue();
    }

    [Fact, Trait("Category", "Unit")]
    public async Task Failures_in_several_documents_give_trees_up_until_they_are_asked_for_again()
    {
        var logger = new RecordingLogger();
        var health = new SyntaxTreeHealth();
        var givenUp = 0;
        health.GivenUp += (_, _) => givenUp++;
        for (var i = 0; i < SyntaxTreeHealth.MaxFailures + 2; i++)
        {
            health.IsGivenUp.ShouldBe(i >= SyntaxTreeHealth.MaxFailures);
            var document = new Document(Source);
            using var service = document.Open(Generous, logger, health: health);
            await Settled(service);
            document.FailNext(new InvalidOperationException("gone"));
            document.Edit("signatory p", "signatory q");
            await Settled(service);
        }

        givenUp.ShouldBe(1);
        logger.Entries.Count(e => e.Message.Contains("the lexer takes over")).ShouldBe(1);
        health.Reset();
        health.IsGivenUp.ShouldBeFalse();
    }

    [Fact, Trait("Category", "Unit")]
    public async Task A_document_that_always_takes_too_long_is_left_alone()
    {
        var logger = new RecordingLogger();
        var health = new SyntaxTreeHealth();
        var document = new Document(LargeText);
        using var service = document.Open(new SyntaxTreeLimits { Budget = TimeSpan.Zero, IdleDelay = TimeSpan.Zero, IdleBudget = TimeSpan.Zero }, logger, health: health);
        await Settled(service);
        for (var i = 0; i < 5; i++)
        {
            document.Undo(document.Text + "\n");
            await Settled(service);
        }

        logger.Entries.Count.ShouldBe(3);
        logger.Entries[2].Message.ShouldContain("left to the lexer");
        health.IsGivenUp.ShouldBeFalse("one big file is no reason to do without trees elsewhere");
    }

    [Fact, Trait("Category", "Unit")]
    public async Task Over_the_memory_limit_the_document_read_longest_ago_gives_up_its_tree_until_it_is_read_again()
    {
        var time = new FakeTimeProvider();
        var memory = new SyntaxTreeMemory(Source.Length * 64 * 2, time);
        var services = new List<SyntaxTreeService>();
        async Task<SyntaxTreeService> OpenAsync()
        {
            var opened = new Document(Source).Open(Generous, memory: memory);
            services.Add(opened);
            await Settled(opened);
            return opened;
        }
        static bool HasTree(SyntaxTreeService service)
        {
            using var lease = service.Lease();
            return lease is not null;
        }

        var first = await OpenAsync();
        var second = await OpenAsync();
        time.Advance(TimeSpan.FromMinutes(1));
        HasTree(first).ShouldBeTrue();
        time.Advance(TimeSpan.FromMinutes(1));
        var third = await OpenAsync();

        memory.Bytes.ShouldBe(Source.Length * 64 * 2);
        HasTree(first).ShouldBeTrue();
        HasTree(third).ShouldBeTrue();
        // Asking brings it back, and all three are in use now, so all stay.
        HasTree(second).ShouldBeFalse();
        await Settled(second);
        HasTree(second).ShouldBeTrue();
        HasTree(first).ShouldBeTrue();
        HasTree(third).ShouldBeTrue();

        services.ForEach(s => s.Dispose());
        memory.Bytes.ShouldBe(0);
    }

    [Fact, Trait("Category", "Unit")]
    public async Task A_document_without_its_tree_gets_a_new_one_when_it_is_edited()
    {
        var document = new Document(Source);
        using var service = document.Open(Generous);
        await Settled(service);

        service.GiveAway();
        document.Edit("module M", "module N");
        await Settled(service);

        using var lease = service.Lease();
        lease.ShouldNotBeNull().Version.ShouldBe(document.Current);
        lease.Tree.ToString().ShouldBe(Whole(document.Text));
    }

    [Fact, Trait("Category", "Unit")]
    public async Task Opening_and_closing_a_workspace_twenty_times_leaves_no_handles_or_memory_behind()
    {
        var memory = new SyntaxTreeMemory();
        var native = NativeHandle.Live;
        (int Handles, long Bytes) afterFirst = default;
        for (var round = 0; round < 20; round++)
        {
            var documents = Enumerable.Range(0, 10).Select(i => new Document(i == 0 ? LargeText : Source)).ToList();
            var services = documents.Select(d => d.Open(Generous, memory: memory)).ToList();
            await Task.WhenAll(services.Select(Settled));
            documents[1].Edit("module M", "module N");
            // Every other workspace is closed while it is still busy.
            if (round % 2 == 0)
            {
                await Task.WhenAll(services.Select(Settled));
            }
            services.ForEach(s => s.Dispose());
            await Task.WhenAll(services.Select(Settled));
            if (round is 1 or 19)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                using var process = Process.GetCurrentProcess();
                if (round == 1)
                {
                    afterFirst = (process.HandleCount, process.PrivateMemorySize64);
                }
                else
                {
                    process.HandleCount.ShouldBeLessThan(afterFirst.Handles + 50);
                    // One round of trees alone is 8 MiB, so a leak would come to 150.
                    process.PrivateMemorySize64.ShouldBeLessThan(afterFirst.Bytes + (50 * 1024 * 1024));
                }
            }
        }
        NativeHandle.Live.ShouldBe(native);
        memory.Bytes.ShouldBe(0);
    }

    [Fact, Trait("Category", "Unit")]
    public async Task A_reader_that_throws_is_logged_and_the_tree_stays()
    {
        var logger = new RecordingLogger();
        var document = new Document(Source);
        using var service = document.Open(Generous, logger);
        await Settled(service);
        service.Changed += (_, _) => throw new InvalidOperationException("reader");

        document.Edit("signatory p", "signatory q");
        await Settled(service);

        logger.Entries.ShouldHaveSingleItem().Message.ShouldContain("reader");
        using var lease = service.Lease();
        lease.ShouldNotBeNull().Version.ShouldBe(document.Current);
    }

    [Fact, Trait("Category", "Unit")]
    public async Task Closing_during_a_parse_stops_it_and_leaves_leases_good()
    {
        var before = NativeHandle.Live;
        var document = new Document(Source);
        var service = document.Open(Generous);
        await Settled(service);
        var lease = service.Lease().ShouldNotBeNull();
        var published = Versions(service);

        using (var held = document.HoldNext())
        {
            document.Edit("signatory p", "signatory q");
            held.Reached.Wait(Patience).ShouldBeTrue();
            service.Dispose();
            service.Lease().ShouldBeNull();
            held.Release();
        }
        await Settled(service);
        document.Edit("signatory q", "signatory r");
        await Settled(service);
        service.Dispose();

        published.ShouldBeEmpty();
        lease.Tree.ToString().ShouldBe(Whole(Source));
        lease.Dispose();
        NativeHandle.Live.ShouldBe(before);
    }

    // Readers copy the tree while it is replaced and the document is closed under them.
    [Fact, Trait("Category", "Unit")]
    public async Task Readers_edits_and_closing_at_once_leave_nothing_behind()
    {
        var expected = Whole(Source);
        var before = NativeHandle.Live;
        for (var round = 0; round < 20; round++)
        {
            var document = new Document(Source);
            var service = document.Open(Generous);
            using var closed = new CancellationTokenSource();
            var readers = Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
            {
                while (!closed.IsCancellationRequested)
                {
                    using var lease = service.Lease();
                    // Renaming the module keeps the structure, so every tree reads the same.
                    lease?.Tree.ToString().ShouldBe(expected);
                }
            })).ToArray();
            for (var i = 0; i < 20; i++)
            {
                document.Edit(i % 2 == 0 ? "module M" : "module N", i % 2 == 0 ? "module N" : "module M");
            }
            service.Dispose();
            closed.Cancel();
            await Task.WhenAll(readers);
            await Settled(service);
        }
        NativeHandle.Live.ShouldBe(before);
    }

    [Fact, Trait("Category", "Unit")]
    public async Task No_more_documents_are_parsed_at_once_than_there_are_slots()
    {
        var slots = new ConcurrentExclusiveSchedulerPair(TaskScheduler.Default, 2).ConcurrentScheduler;
        var documents = Enumerable.Range(0, 5).Select(_ => new Document(Source)).ToList();
        var holds = documents.Select(d => d.HoldNext()).ToList();
        var services = documents.Select(d => d.Open(Generous, slots: slots)).ToList();

        SpinWait.SpinUntil(() => holds.Count(h => h.Reached.IsSet) == 2, Patience).ShouldBeTrue();
        await Task.Delay(100);
        holds.Count(h => h.Reached.IsSet).ShouldBe(2);

        holds.ForEach(h => h.Release());
        foreach (var service in services)
        {
            await Settled(service);
            using (var lease = service.Lease()) { lease.ShouldNotBeNull(); }
            service.Dispose();
        }
        holds.ForEach(h => h.Dispose());
    }

    private static string LargeText { get; } = File.ReadAllText(Path.Combine(Repository.Root, @"test\fixtures\perf\large-5k.daml"));

    private static string Whole(string text)
    {
        using var parser = new DamlParser(TestGrammar.Instance);
        using var tree = parser.Parse(text);
        return tree.ToString();
    }

    private static List<long> Versions(SyntaxTreeService service)
    {
        var versions = new List<long>();
        service.Changed += (_, e) => versions.Add(e.Version.Number);
        return versions;
    }

    private static async Task Settled(SyntaxTreeService service)
    {
        var work = service.Work;
        (await Task.WhenAny(work, Task.Delay(Patience))).ShouldBe(work, "the worker is still busy");
        await work;
    }

    private static SyntaxTreeService Service(TextVersion version, SyntaxTreeLimits limits, IDamlLogger logger, SyntaxTreeHealth health, TaskScheduler slots, SyntaxTreeMemory memory) =>
        new(new Lazy<DamlGrammar>(() => TestGrammar.Instance), version, limits, logger, health, slots, memory);

    /// <summary>A document as an editor has it: numbered versions, and every change reported to the service.</summary>
    private sealed class Document
    {
        private SyntaxTreeService? _service;
        private Action? _onNextRead;

        public Document(string text)
        {
            Text = text;
            Current = Version(0);
        }

        public string Text { get; private set; }

        public TextVersion Current { get; private set; }

        public int Lines { get; set; } = 1;

        public SyntaxTreeService Open(SyntaxTreeLimits limits, IDamlLogger? logger = null, TaskScheduler? slots = null, SyntaxTreeHealth? health = null, SyntaxTreeMemory? memory = null)
        {
            // Made again, in case the first read is to be held.
            Current = Version(0);
            return _service = Service(Current, limits, logger ?? new RecordingLogger(), health ?? new SyntaxTreeHealth(), slots ?? TaskScheduler.Default, memory ?? new SyntaxTreeMemory());
        }

        public void Edit(string oldText, string newText) => Change(oldText, newText, reported: true);

        public void EditUnreported(string oldText, string newText) => Change(oldText, newText, reported: false);

        /// <summary>A transaction of one to three changes: pieces put in, taken out or replaced.</summary>
        public void EditAtRandom(Random random, string[] pieces)
        {
            var replacements = new List<TextReplacement>();
            var after = new StringBuilder();
            var position = 0;
            for (var i = random.Next(1, 4); i > 0 && position < Text.Length; i--)
            {
                var start = Boundary(random.Next(position, Text.Length + 1));
                if (start < position) { continue; }
                var end = Boundary(Math.Min(Text.Length, start + (random.Next(2) * random.Next(12))));
                var piece = random.Next(4) == 0 ? "" : pieces[random.Next(pieces.Length)];
                after.Append(Text, position, start - position).Append(piece);
                replacements.Add(new TextReplacement(start, end - start, piece.Length));
                position = end;
            }
            after.Append(Text, position, Text.Length - position);
            Apply(after.ToString(), replacements, reported: true);
        }

        /// <summary>Puts an earlier text back by replacing what differs.</summary>
        public void Undo(string text)
        {
            var start = 0;
            while (start < text.Length && start < Text.Length && text[start] == Text[start]) { start++; }
            var tail = 0;
            while (tail < text.Length - start && tail < Text.Length - start && text[text.Length - 1 - tail] == Text[Text.Length - 1 - tail]) { tail++; }
            Apply(text, [new TextReplacement(start, Text.Length - tail - start, text.Length - tail - start)], reported: true);
        }

        /// <summary>The next time a version made from here on is read, stop there until told to go on.</summary>
        public Hold HoldNext()
        {
            var hold = new Hold();
            _onNextRead = hold.Wait;
            return hold;
        }

        public void FailNext(Exception exception) => _onNextRead = () => throw exception;

        // Not between the halves of a character.
        private int Boundary(int index) => index > 0 && index < Text.Length && char.IsLowSurrogate(Text[index]) ? index - 1 : index;

        private void Change(string oldText, string newText, bool reported)
        {
            var start = Text.IndexOf(oldText, StringComparison.Ordinal);
            start.ShouldBeGreaterThanOrEqualTo(0, oldText);
            Apply(Text.Remove(start, oldText.Length).Insert(start, newText), [new TextReplacement(start, oldText.Length, newText.Length)], reported);
        }

        private void Apply(string text, IReadOnlyList<TextReplacement> replacements, bool reported)
        {
            var before = Current;
            Text = text;
            Current = Version(before.Number + 1);
            if (reported)
            {
                _service!.TextChanged(new TextStep(before, Current, replacements));
            }
        }

        private TextVersion Version(long number)
        {
            var onRead = _onNextRead;
            _onNextRead = null;
            return new TextVersion(number, new WatchedText(Text, onRead), Lines);
        }
    }

    private sealed class Hold : IDisposable
    {
        private readonly ManualResetEventSlim _released = new();

        public ManualResetEventSlim Reached { get; } = new();

        public void Wait()
        {
            Reached.Set();
            _released.Wait(Patience);
        }

        public void Release() => _released.Set();

        public void Dispose()
        {
            _released.Dispose();
            Reached.Dispose();
        }
    }

    private sealed class WatchedText(string text, Action? onFirstRead) : ITextSource
    {
        private Action? _onFirstRead = onFirstRead;

        public int Length => text.Length;

        public void CopyTo(int position, char[] destination, int count)
        {
            Interlocked.Exchange(ref _onFirstRead, null)?.Invoke();
            text.CopyTo(position, destination, 0, count);
        }
    }
}
