using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using BenchmarkDotNet.Attributes;
using Equilibrium.Daml.VisualStudio.Core.Syntax;
using Equilibrium.Daml.VisualStudio.Core.Syntax.Tree;
using Equilibrium.Daml.VisualStudio.TreeSitter;
using TextPosition = Equilibrium.Daml.VisualStudio.Core.Syntax.Tree.TextPosition;

namespace Equilibrium.Daml.VisualStudio.Benchmarks;

/// <summary>
/// The syntax tree of a 5000-line file through the managed layer: made whole, as when a file
/// opens; brought up to date after a letter; and read, as the editor does to colour what is on
/// screen and the Structure window to list the file.
/// </summary>
[MemoryDiagnoser]
public class TreeSitterBenchmarks : IDisposable
{
    private const int ViewportLines = 60;

    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(30);

    private DamlGrammar _grammar = null!;
    private DamlParser _parser = null!;
    private DamlQuery _highlights = null!;
    private DamlQuery _symbols = null!;
    private DamlTree _tree = null!;
    private LineTokens[] _lines = [];
    private int[] _starts = [];
    private (string Text, StringTextSource Source) _original;
    private (string Text, StringTextSource Source) _edited;
    private TextChange _change;
    private TextChange _undo;
    private DamlTree _current = null!;
    private bool _editApplied;
    private int _firstLine;

    /// <summary>Loads the library, the queries and the fixture.</summary>
    [GlobalSetup]
    public void Setup()
    {
        var library = typeof(TreeSitterBenchmarks).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == "DamlParserLibrary").Value!;
        _grammar = DamlGrammar.Load(library);
        _parser = new DamlParser(_grammar);
        _highlights = new DamlQuery(_grammar, DamlQueryKind.Highlights);
        _symbols = new DamlQuery(_grammar, DamlQueryKind.Symbols);
        using (var stream = typeof(TreeSitterBenchmarks).Assembly.GetManifestResourceStream("large-5k.daml")
            ?? throw new InvalidOperationException("The large-5k.daml resource is missing."))
        using (var reader = new StreamReader(stream))
        {
            var text = reader.ReadToEnd();
            _original = (text, new StringTextSource(text));
        }
        var lines = _original.Text.Split('\n');
        _starts = new int[lines.Length];
        for (var i = 1; i < lines.Length; i++)
        {
            _starts[i] = _starts[i - 1] + lines[i - 1].Length + 1;
        }
        _lines = [.. LineTokens.Lex(lines)];
        _firstLine = lines.Length / 2;

        // One letter more in a name in the middle of the file.
        var line = Array.FindIndex(lines, _firstLine, l => l.TrimStart().StartsWith("ensure ", StringComparison.Ordinal));
        var column = lines[line].IndexOf("ensure ", StringComparison.Ordinal) + "ensure x".Length;
        var at = _starts[line] + column;
        var edited = _original.Text.Insert(at, "z");
        _edited = (edited, new StringTextSource(edited));
        var place = new TextPosition(line, column);
        _change = new TextChange(at, at, at + 1, place, place, new TextPosition(line, column + 1));
        _undo = new TextChange(at, at + 1, at, place, new TextPosition(line, column + 1), place);

        _tree = Parse(_original.Source, null);
        _current = Parse(_original.Source, null);
    }

    /// <summary>Frees the native objects.</summary>
    [GlobalCleanup]
    public void Dispose()
    {
        _tree?.Dispose();
        _current?.Dispose();
        _symbols?.Dispose();
        _highlights?.Dispose();
        _parser?.Dispose();
        GC.SuppressFinalize(this);
    }

    /// <summary>Parses the whole file.</summary>
    [Benchmark]
    public bool ParseWholeFile()
    {
        using var tree = Parse(_original.Source, null);
        return tree.HasError;
    }

    /// <summary>Types a letter, or takes it back, and brings the tree up to date, on a copy as the service does.</summary>
    [Benchmark]
    public bool ReparseAfterOneLetter()
    {
        _editApplied = !_editApplied;
        using var old = _current.Copy();
        old.Edit(_editApplied ? _change : _undo);
        var tree = Parse(_editApplied ? _edited.Source : _original.Source, old);
        _current.Dispose();
        _current = tree;
        return tree.HasError;
    }

    /// <summary>The colours of all lines on screen at once.</summary>
    [Benchmark]
    public int ColorViewport() => Color(_firstLine, ViewportLines);

    /// <summary>The colours of one line, as the editor asks for a line it lays out again.</summary>
    [Benchmark]
    public int ColorOneLine() => Color(_firstLine, 1);

    /// <summary>The same lines by the lexer alone, to see what the tree adds.</summary>
    [Benchmark]
    public int ColorViewportWithLexer()
    {
        var count = 0;
        for (var i = _firstLine; i < _firstLine + ViewportLines; i++)
        {
            count += ClassificationMapper.SpansOf(_lines[i]).Count;
        }
        return count;
    }

    /// <summary>The symbols of the file, for the Structure window and search.</summary>
    [Benchmark]
    public int ListSymbols()
    {
        var text = _original.Text;
        return DamlSymbols.Build(_symbols.Matches(_tree, _original.Source, new TextRange(0, text.Length), CancellationToken.None), r => text.Substring(r.Start, r.Length)).Count;
    }

    private int Color(int first, int count)
    {
        var start = _starts[first];
        var end = _starts[first + count];
        using var lease = _tree.Copy();
        var colors = new TreeColors(_highlights.Matches(lease, _original.Source, new TextRange(start, end - start), CancellationToken.None));
        var spans = 0;
        for (var i = first; i < first + count; i++)
        {
            spans += colors.SpansOf(_lines[i], _starts[i]).Count;
        }
        return spans;
    }

    private DamlTree Parse(StringTextSource text, DamlTree? old) =>
        _parser.Parse(text, old, Budget, CancellationToken.None) ?? throw new InvalidOperationException("The parse ran out of time.");
}
