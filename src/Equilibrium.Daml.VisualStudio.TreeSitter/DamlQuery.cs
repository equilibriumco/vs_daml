using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using Equilibrium.Daml.VisualStudio.Core.Syntax.Tree;

namespace Equilibrium.Daml.VisualStudio.TreeSitter;

/// <summary>The queries this assembly carries: the grammar's own, and one for the symbols of a file.</summary>
public enum DamlQueryKind
{
    /// <summary>What to colour, and as what.</summary>
    Highlights,

    /// <summary>What can be folded.</summary>
    Folds,

    /// <summary>What indents the lines inside it.</summary>
    Indents,

    /// <summary>Declarations and references with names.</summary>
    Tags,

    /// <summary>All that a file declares, for <see cref="DamlSymbols"/>.</summary>
    Symbols,
}

/// <summary>A query that can't be used: a mistake in it, or a predicate this code doesn't know.</summary>
public sealed class DamlQueryException : Exception
{
    /// <summary>A failure with a message for a log.</summary>
    public DamlQueryException(string message)
        : base(message)
    {
    }
}

/// <summary>
/// A compiled query over syntax trees. It doesn't change, so threads may share one; the owner
/// disposes it. The native library finds the matches, and the predicates (<c>#eq?</c>,
/// <c>#any-of?</c>) are checked here, against the text.
/// </summary>
public sealed unsafe class DamlQuery : IDisposable
{
    private readonly QueryHandle _query;
    private readonly string[] _captureNames;
    private readonly Pattern[] _patterns;

    /// <summary>Compiles a query of the grammar.</summary>
    /// <exception cref="DamlQueryException">The query can't be used.</exception>
    public DamlQuery(DamlGrammar grammar, DamlQueryKind kind)
        : this(grammar, EmbeddedFile.Read(FileName(kind)))
    {
    }

    /// <summary>Compiles a query from its source.</summary>
    /// <exception cref="DamlQueryException">The query can't be used.</exception>
    public DamlQuery(DamlGrammar grammar, string source)
    {
        if (grammar is null)
        {
            throw new ArgumentNullException(nameof(grammar));
        }
        var bytes = Encoding.UTF8.GetBytes(source ?? throw new ArgumentNullException(nameof(source)));
        uint errorOffset;
        int errorType;
        // An empty array would be pinned as a null pointer; one byte more changes nothing.
        fixed (byte* start = bytes.Length == 0 ? new byte[1] : bytes)
        {
            _query = NativeHandle.New(NativeMethods.ts_query_new(grammar.Language, start, (uint)bytes.Length, out errorOffset, out errorType));
        }
        if (_query.IsInvalid)
        {
            throw new DamlQueryException($"The query has a mistake (tree-sitter's error {errorType}) on line {1 + bytes.Take((int)errorOffset).Count(b => b == '\n')}.");
        }
        try
        {
            _captureNames = new string[NativeMethods.ts_query_capture_count(_query)];
            for (var i = 0; i < _captureNames.Length; i++)
            {
                _captureNames[i] = Text(NativeMethods.ts_query_capture_name_for_id(_query, (uint)i, out var length), length);
            }
            _patterns = new Pattern[NativeMethods.ts_query_pattern_count(_query)];
            for (var i = 0; i < _patterns.Length; i++)
            {
                _patterns[i] = ReadPattern((uint)i);
            }
        }
        catch
        {
            _query.Dispose();
            throw;
        }
    }

    /// <summary>The number of patterns in the query.</summary>
    public int PatternCount => _patterns.Length;

    /// <summary>The names a pattern sets with <c>#set!</c>, with their values; an empty value when it gives none.</summary>
    public IReadOnlyDictionary<string, string> Properties(int pattern) => _patterns[pattern].Properties;

    /// <summary>
    /// The matches that touch a piece of the text, in the order they are found. A match that starts
    /// before the piece or ends after it is given whole.
    /// </summary>
    /// <param name="tree">The tree to search.</param>
    /// <param name="text">The text the tree was parsed from.</param>
    /// <param name="range">The piece of the text.</param>
    /// <param name="cancellationToken">Stops the search.</param>
    public IReadOnlyList<SyntaxMatch> Matches(DamlTree tree, ITextSource text, TextRange range, CancellationToken cancellationToken)
    {
        if (tree is null)
        {
            throw new ArgumentNullException(nameof(tree));
        }
        if (text is null)
        {
            throw new ArgumentNullException(nameof(text));
        }
        var result = new List<SyntaxMatch>();
        // To the native cursor an end of 0 means no end.
        if (range.Length <= 0)
        {
            return result;
        }
        using var treeLease = new HandleLease(tree.Handle);
        using var queryLease = new HandleLease(_query);
        using var cursor = NativeHandle.New(NativeMethods.ts_query_cursor_new());
        NativeMethods.ts_query_cursor_set_byte_range(cursor, DamlTree.Bytes(range.Start), DamlTree.Bytes(range.Start + range.Length));
        NativeMethods.ts_query_cursor_exec(cursor, _query, NativeMethods.ts_tree_root_node(tree.Handle));
        while (NativeMethods.ts_query_cursor_next_match(cursor, out var match))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var pattern = _patterns[match.PatternIndex];
            var nodes = Nodes(match);
            if (pattern.Predicates.All(p => p.Holds(nodes, text)))
            {
                result.Add(new SyntaxMatch(match.PatternIndex, Captures(nodes)));
            }
        }
        return result;
    }

    /// <summary>Frees the native query.</summary>
    public void Dispose() => _query.Dispose();

    private static string FileName(DamlQueryKind kind) => kind switch
    {
        DamlQueryKind.Highlights => "highlights.scm",
        DamlQueryKind.Folds => "folds.scm",
        DamlQueryKind.Indents => "indents.scm",
        DamlQueryKind.Tags => "tags.scm",
        DamlQueryKind.Symbols => "symbols.scm",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    private static string Text(byte* start, uint length) => Encoding.UTF8.GetString(start, (int)length);

    private static CapturedNode[] Nodes(NativeMethods.QueryMatch match)
    {
        var nodes = new CapturedNode[match.CaptureCount];
        for (var i = 0; i < nodes.Length; i++)
        {
            var node = match.Captures[i].Node;
            nodes[i] = new CapturedNode(match.Captures[i].Index, DamlTree.Range(NativeMethods.ts_node_start_byte(node), NativeMethods.ts_node_end_byte(node)));
        }
        return nodes;
    }

    private List<SyntaxCapture> Captures(CapturedNode[] nodes)
    {
        var captures = new List<SyntaxCapture>(nodes.Length);
        foreach (var node in nodes)
        {
            var name = _captureNames[node.Capture];
            // By convention a name that starts with an underscore is there for the predicates only.
            if (name[0] != '_')
            {
                captures.Add(new SyntaxCapture(node.Range.Start, node.Range.Length, name));
            }
        }
        return captures;
    }

    private Pattern ReadPattern(uint index)
    {
        var steps = NativeMethods.ts_query_predicates_for_pattern(_query, index, out var count);
        var predicates = new List<QueryPredicate>();
        var properties = new Dictionary<string, string>(StringComparer.Ordinal);
        var operands = new List<Operand>();
        for (var i = 0u; i < count; i++)
        {
            switch (steps[i].Type)
            {
                case 0:
                    Add(operands, predicates, properties);
                    operands.Clear();
                    break;
                case 1:
                    operands.Add(new Operand(steps[i].ValueId, null));
                    break;
                default:
                    operands.Add(new Operand(null, Text(NativeMethods.ts_query_string_value_for_id(_query, steps[i].ValueId, out var length), length)));
                    break;
            }
        }
        return new Pattern(predicates, properties);
    }

    private static void Add(List<Operand> operands, List<QueryPredicate> predicates, Dictionary<string, string> properties)
    {
        // A predicate left out would let its pattern match where it mustn't, so anything not understood is an error.
        switch (operands)
        {
            case [{ Text: "eq?" }, { Capture: { } first }, { Capture: { } second }]:
                predicates.Add(new SameText(first, second));
                break;
            case [{ Text: "eq?" }, { Capture: { } capture }, { Text: { } text }]:
                predicates.Add(new TextIsOneOf(capture, [text]));
                break;
            case [{ Text: "any-of?" }, { Capture: { } capture }, _, ..] when operands.Skip(2).All(o => o.Text is not null):
                predicates.Add(new TextIsOneOf(capture, [.. operands.Skip(2).Select(o => o.Text!)]));
                break;
            case [{ Text: "set!" }, { Text: { } name }]:
                properties[name] = "";
                break;
            case [{ Text: "set!" }, { Text: { } name }, { Text: { } value }]:
                properties[name] = value;
                break;
            default:
                throw new DamlQueryException($"The query uses #{operands.FirstOrDefault().Text} in a way that isn't supported.");
        }
    }

    private readonly record struct Operand(uint? Capture, string? Text);

    private sealed record Pattern(IReadOnlyList<QueryPredicate> Predicates, IReadOnlyDictionary<string, string> Properties);
}
