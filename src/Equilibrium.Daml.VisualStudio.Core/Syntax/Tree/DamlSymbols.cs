using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Equilibrium.Daml.VisualStudio.Core.Syntax.Tree;

/// <summary>What a symbol of a Daml file is.</summary>
public enum DamlSymbolKind
{
    /// <summary>The module, by its header.</summary>
    Module,

    /// <summary>A template.</summary>
    Template,

    /// <summary>An interface.</summary>
    Interface,

    /// <summary>An <c>interface instance … for …</c>.</summary>
    InterfaceInstance,

    /// <summary>An exception.</summary>
    Exception,

    /// <summary>A choice of a template or an interface.</summary>
    Choice,

    /// <summary>A <c>data</c> type or a <c>newtype</c>.</summary>
    Type,

    /// <summary>A <c>type</c> synonym.</summary>
    TypeSynonym,

    /// <summary>A type class.</summary>
    Class,

    /// <summary>An instance of a type class.</summary>
    Instance,

    /// <summary>A constructor whose name isn't its type's.</summary>
    Constructor,

    /// <summary>A field of a template, a choice, an exception or a record.</summary>
    Field,

    /// <summary>A method of an interface or a type class.</summary>
    Method,

    /// <summary>A function or value at the top level.</summary>
    Function,
}

/// <summary>Something a Daml file declares. Places are in UTF-16 units from the start of the text.</summary>
/// <param name="Kind">What it is.</param>
/// <param name="Name">Its name as it is shown: an instance's has the types too.</param>
/// <param name="Extent">The whole declaration; a function's goes from its signature to its last equation.</param>
/// <param name="NameRange">Its name in the text, where to go for it.</param>
/// <param name="Children">What is declared in it, in the order of the text.</param>
public sealed record DamlSymbol(DamlSymbolKind Kind, string Name, TextRange Extent, TextRange NameRange, IReadOnlyList<DamlSymbol> Children);

/// <summary>The symbols of a Daml file as a tree, from the matches of the symbols query.</summary>
public static class DamlSymbols
{
    private const string Prefix = "symbol.";
    private static readonly Regex Spaces = new(@"\s+", RegexOptions.CultureInvariant);

    /// <summary>The symbols of a text; those declared in another are among its children.</summary>
    /// <param name="matches">The matches of the symbols query over the whole text.</param>
    /// <param name="textOf">Reads a piece of the text.</param>
    public static IReadOnlyList<DamlSymbol> Build(IEnumerable<SyntaxMatch> matches, Func<TextRange, string> textOf)
    {
        if (matches is null)
        {
            throw new ArgumentNullException(nameof(matches));
        }
        if (textOf is null)
        {
            throw new ArgumentNullException(nameof(textOf));
        }
        var root = new Node(default, "", new TextRange(0, int.MaxValue), default);
        var functions = new Dictionary<string, Node>(StringComparer.Ordinal);
        var open = new Stack<Node>();
        open.Push(root);
        foreach (var node in matches.Select(m => Read(m, textOf)).OrderBy(n => n.Extent.Start).ThenByDescending(n => n.Extent.Length).ThenBy(n => n.NameRange.Start))
        {
            while (End(open.Peek().Extent) < End(node.Extent))
            {
                open.Pop();
            }
            var parent = open.Peek();
            // In broken code these may be left without the declaration they belong to.
            if (parent == root && node.Kind is (DamlSymbolKind.Field or DamlSymbolKind.Constructor))
            {
                continue;
            }
            // `data T = T with …`: the constructor says nothing new, and its fields are the type's.
            if (node.Kind == DamlSymbolKind.Constructor && parent.Kind == DamlSymbolKind.Type && parent.Name == node.Name)
            {
                continue;
            }
            if (node.Kind == DamlSymbolKind.Function)
            {
                if (functions.TryGetValue(node.Name, out var known))
                {
                    known.Extent = new TextRange(known.Extent.Start, Math.Max(End(known.Extent), End(node.Extent)) - known.Extent.Start);
                    continue;
                }
                functions.Add(node.Name, node);
            }
            parent.Children.Add(node);
            // The others hold no symbols; `a, b : Int` gives two with the same extent, side by side.
            if (node.Kind is not (DamlSymbolKind.Field or DamlSymbolKind.Method or DamlSymbolKind.Function))
            {
                open.Push(node);
            }
        }
        return Symbols(root.Children);
    }

    /// <summary>The innermost symbol at a place in the text, or null.</summary>
    public static DamlSymbol? At(IReadOnlyList<DamlSymbol> symbols, int position)
    {
        if (symbols is null)
        {
            throw new ArgumentNullException(nameof(symbols));
        }
        // Functions with a common signature overlap: the shorter one is the more exact answer.
        var symbol = symbols.Where(s => s.Extent.Start <= position && position <= End(s.Extent)).OrderBy(s => s.Extent.Length).FirstOrDefault();
        return symbol is null ? null : At(symbol.Children, position) ?? symbol;
    }

    /// <summary>
    /// The symbols with <paramref name="text"/> in their name, in any case, with all that is in them
    /// and those they are in. An empty text keeps everything.
    /// </summary>
    public static IReadOnlyList<DamlSymbol> Filter(IReadOnlyList<DamlSymbol> symbols, string text)
    {
        if (symbols is null)
        {
            throw new ArgumentNullException(nameof(symbols));
        }
        text = (text ?? throw new ArgumentNullException(nameof(text))).Trim();
        if (text.Length == 0)
        {
            return symbols;
        }
        var result = new List<DamlSymbol>();
        foreach (var symbol in symbols)
        {
            if (symbol.Name.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                result.Add(symbol);
            }
            else if (Filter(symbol.Children, text) is { Count: > 0 } children)
            {
                result.Add(symbol with { Children = children });
            }
        }
        return result;
    }

    private static int End(TextRange range) => range.Start + range.Length;

    private static IReadOnlyList<DamlSymbol> Symbols(List<Node> nodes) =>
        [.. nodes.Select(n => new DamlSymbol(n.Kind, n.Name, n.Extent, n.NameRange, Symbols(n.Children)))];

    private static Node Read(SyntaxMatch match, Func<TextRange, string> textOf)
    {
        DamlSymbolKind? kind = null;
        TextRange extent = default, name = default;
        string? detail = null;
        foreach (var capture in match.Captures)
        {
            var range = new TextRange(capture.Start, capture.Length);
            switch (capture.Name)
            {
                case "name":
                    name = range;
                    break;
                case "detail":
                    detail = OneLine(range);
                    break;
                default:
                    kind = Kind(capture.Name);
                    extent = range;
                    break;
            }
        }
        var text = OneLine(name);
        if (detail is not null)
        {
            text += (kind == DamlSymbolKind.InterfaceInstance ? " for " : " ") + detail;
        }
        return new Node(kind ?? throw new ArgumentException("A match has no @symbol capture.", nameof(match)), text, extent, name);

        string OneLine(TextRange range) => Spaces.Replace(textOf(range), " ").Trim();
    }

    private static DamlSymbolKind Kind(string capture) =>
        capture.StartsWith(Prefix, StringComparison.Ordinal) && Enum.TryParse<DamlSymbolKind>(capture.Substring(Prefix.Length).Replace("-", ""), ignoreCase: true, out var kind)
            ? kind
            : throw new ArgumentException($"The capture @{capture} isn't a kind of symbol.", nameof(capture));

    private sealed class Node(DamlSymbolKind kind, string name, TextRange extent, TextRange nameRange)
    {
        public DamlSymbolKind Kind { get; } = kind;

        public string Name { get; } = name;

        public TextRange Extent { get; set; } = extent;

        public TextRange NameRange { get; } = nameRange;

        public List<Node> Children { get; } = [];
    }
}
