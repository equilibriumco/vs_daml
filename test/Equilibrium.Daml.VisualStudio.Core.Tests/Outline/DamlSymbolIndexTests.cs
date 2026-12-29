using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Equilibrium.Daml.VisualStudio.Core.Outline;
using Equilibrium.Daml.VisualStudio.Core.Syntax.Tree;
using Microsoft.Extensions.Time.Testing;
using Shouldly;
using Xunit;

namespace Equilibrium.Daml.VisualStudio.Core.Tests.Outline;

public sealed class DamlSymbolIndexTests : IDisposable
{
    private readonly string _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName())).FullName;
    private readonly ConcurrentQueue<string> _read = new();
    private readonly DamlSymbolIndex _index;

    // Stands in for the parser: every word at the start of a line is a function.
    public DamlSymbolIndexTests() => _index = new DamlSymbolIndex((text, _) =>
    {
        _read.Enqueue(text);
        var symbols = new List<DamlSymbol>();
        for (var start = 0; start < text.Length; start = text.IndexOf('\n', start) is >= 0 and var end ? end + 1 : text.Length)
        {
            var name = text.Substring(start).Split('\r', '\n', ' ')[0];
            symbols.Add(new DamlSymbol(DamlSymbolKind.Function, name, new TextRange(start, name.Length), new TextRange(start, name.Length), []));
        }
        return symbols;
    });

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact, Trait("Category", "Unit")]
    public async Task Files_of_all_packages_are_searched_but_not_what_builds_and_tools_make()
    {
        Write(@"a\daml\Main.daml", "one");
        Write(@"b\daml\Main.daml", "one");
        foreach (var folder in new[] { @"a\.daml\dist", @"a\obj", @"b\bin", ".git", "node_modules" })
        {
            Write(folder + @"\Copy.daml", "copy");
        }
        Write(@"a\notes.txt", "text");

        var places = await SearchAsync();

        places.Select(p => (p.Name, Relative(p.FilePath))).ShouldBe([("one", @"a\daml\Main.daml"), ("one", @"b\daml\Main.daml")], ignoreOrder: true);
    }

    [Fact, Trait("Category", "Unit")]
    public async Task Only_files_that_changed_are_read_again()
    {
        var changed = Write("A.daml", "one");
        Write("B.daml", "two");
        await SearchAsync();
        _read.Count.ShouldBe(2);

        await SearchAsync();
        _read.Count.ShouldBe(2);

        File.WriteAllText(changed, "three\nfour");
        (await SearchAsync()).Select(p => (p.Name, p.Line)).ShouldBe([("two", 0), ("three", 0), ("four", 1)], ignoreOrder: true);
        _read.Count.ShouldBe(3);
    }

    [Fact, Trait("Category", "Unit")]
    public async Task Deleted_and_renamed_files_are_forgotten()
    {
        File.Delete(Write("A.daml", "one"));
        var old = Write("B.daml", "two");
        await SearchAsync();
        File.Move(old, Path.Combine(_root, "C.daml"));

        (await SearchAsync()).ShouldHaveSingleItem().FilePath.ShouldEndWith("C.daml");
        _index.Count.ShouldBe(1);
    }

    [Theory, Trait("Category", "Unit")]
    [InlineData("one\r\ntwo", 1)]
    [InlineData("one\ntwo", 1)]
    [InlineData("\u2028x\ntwo", 2)]
    public async Task Lines_are_counted_as_the_editor_does(string text, int line)
    {
        Write("A.daml", text);

        (await SearchAsync()).Single(p => p.Name == "two").ShouldSatisfyAllConditions(p => p.Line.ShouldBe(line), p => p.Column.ShouldBe(0));
    }

    [Fact, Trait("Category", "Unit")]
    public async Task Instances_are_left_out_and_the_container_tells_equal_names_apart()
    {
        var choice = new DamlSymbol(DamlSymbolKind.Choice, "Go", new TextRange(0, 1), new TextRange(0, 1), []);
        var index = new DamlSymbolIndex((_, _) =>
        [
            new(DamlSymbolKind.Module, "M.N", default, default, []),
            new(DamlSymbolKind.Template, "T", default, default, [choice, new(DamlSymbolKind.InterfaceInstance, "I for T", default, default, [])]),
            new(DamlSymbolKind.Instance, "Show T", default, default, []),
        ]);

        var places = new List<DamlSymbolPlace>();
        await index.VisitAsync([new DamlSourceFile("A.daml", 1, () => "x")], (p, _) => places.AddRange(p), CancellationToken.None);

        places.Select(p => (p.Container, p.Name)).ShouldBe([("", "M.N"), ("M.N", "T"), ("M.N.T", "Go")]);
    }

    [Fact, Trait("Category", "Unit")]
    public async Task A_file_that_cant_be_read_gives_nothing_and_is_tried_again()
    {
        string? text = null;
        var file = new DamlSourceFile("A.daml", 1, () => text);
        var counts = new List<int>();

        await _index.VisitAsync([file], (p, _) => counts.Add(p.Count), CancellationToken.None);
        text = "one";
        await _index.VisitAsync([file], (p, _) => counts.Add(p.Count), CancellationToken.None);

        counts.ShouldBe([0, 1]);
    }

    [Fact, Trait("Category", "Unit")]
    public async Task A_search_stops_when_it_is_cancelled()
    {
        using var stop = new CancellationTokenSource();
        var files = Enumerable.Range(0, 100).Select(i => new DamlSourceFile($"{i}.daml", 1, () => "one")).ToList();
        var calls = 0;

        await Should.ThrowAsync<OperationCanceledException>(() => _index.VisitAsync(files, (_, done) =>
        {
            calls++;
            done.ShouldBe(calls);
            if (calls == 3)
            {
                stop.Cancel();
            }
        }, stop.Token));

        calls.ShouldBe(3);
    }

    [Fact, Trait("Category", "Unit")]
    public void The_list_of_files_is_used_again_for_a_moment()
    {
        var time = new FakeTimeProvider();
        var sources = new DamlSourceFiles(time);
        Write(@"a\A.daml", "one");
        sources.In([_root], CancellationToken.None).Count.ShouldBe(1);
        Write(@"a\B.daml", "two");

        sources.In([_root], CancellationToken.None).Count.ShouldBe(1);
        sources.In([_root, Path.Combine(_root, "a")], CancellationToken.None).Count.ShouldBe(2, "other folders, each file once");
        Write(@"a\C.daml", "three");
        time.Advance(TimeSpan.FromMinutes(5));
        sources.In([_root, Path.Combine(_root, "a")], CancellationToken.None).Count.ShouldBe(3);
    }

    [Fact, Trait("Category", "Unit")]
    public void A_folder_that_isnt_there_has_no_files() =>
        new DamlSourceFiles(TimeProvider.System).In([Path.Combine(_root, "none")], CancellationToken.None).ShouldBeEmpty();

    private string Relative(string path) => path.Substring(_root.Length + 1);

    private string Write(string path, string text)
    {
        path = Path.Combine(_root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private async Task<List<DamlSymbolPlace>> SearchAsync()
    {
        var files = new DamlSourceFiles(TimeProvider.System).In([_root], CancellationToken.None);
        _index.Keep(files);
        var places = new List<DamlSymbolPlace>();
        await _index.VisitAsync(files, (p, _) => places.AddRange(p), CancellationToken.None);
        return places;
    }
}
