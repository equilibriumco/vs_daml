using System;
using System.Collections.Generic;
using System.Linq;
using Equilibrium.Daml.VisualStudio.Core.Syntax.Tree;

namespace Equilibrium.Daml.VisualStudio.TreeSitter;

/// <summary>A captured node: the number of its capture in the query and its place in the text.</summary>
internal readonly record struct CapturedNode(uint Capture, TextRange Range);

/// <summary>
/// A condition on the text of a match's captures, with the meaning tree-sitter's own tools give it:
/// it has to hold for every node of a capture, so it holds when there is none.
/// </summary>
internal abstract class QueryPredicate
{
    public abstract bool Holds(CapturedNode[] nodes, ITextSource text);

    protected static string TextOf(TextRange range, ITextSource text)
    {
        var characters = new char[range.Length];
        text.CopyTo(range.Start, characters, range.Length);
        return new string(characters);
    }
}

/// <summary><c>#eq?</c> with a string and <c>#any-of?</c>.</summary>
internal sealed class TextIsOneOf(uint capture, string[] values) : QueryPredicate
{
    // A capture may be a whole declaration: only one no longer than the longest value is read.
    private readonly int _longest = values.Max(v => v.Length);
    private readonly HashSet<string> _values = new(values, StringComparer.Ordinal);

    public override bool Holds(CapturedNode[] nodes, ITextSource text) =>
        nodes.All(n => n.Capture != capture || (n.Range.Length <= _longest && _values.Contains(TextOf(n.Range, text))));
}

/// <summary><c>#eq?</c> with two captures: node for node the same text.</summary>
internal sealed class SameText(uint first, uint second) : QueryPredicate
{
    public override bool Holds(CapturedNode[] nodes, ITextSource text)
    {
        var a = nodes.Where(n => n.Capture == first).ToList();
        var b = nodes.Where(n => n.Capture == second).ToList();
        return a.Count == b.Count && a.Zip(b, (x, y) => x.Range.Length == y.Range.Length && TextOf(x.Range, text) == TextOf(y.Range, text)).All(same => same);
    }
}
