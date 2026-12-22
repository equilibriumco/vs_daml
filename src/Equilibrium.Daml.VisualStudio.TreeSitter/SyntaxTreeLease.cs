using System;
using System.Collections.Generic;
using Equilibrium.Daml.VisualStudio.Core.Syntax.Tree;

namespace Equilibrium.Daml.VisualStudio.TreeSitter;

/// <summary>A tree for one reader, with the version of the text it was made from. The reader disposes it.</summary>
public sealed class SyntaxTreeLease : IDisposable
{
    internal SyntaxTreeLease(DamlTree tree, TextVersion version)
    {
        Tree = tree;
        Version = version;
    }

    /// <summary>The tree; good until the lease is disposed, whatever happens to the document.</summary>
    public DamlTree Tree { get; }

    /// <summary>The version of the text the tree is of.</summary>
    public TextVersion Version { get; }

    /// <summary>Gives the tree back.</summary>
    public void Dispose() => Tree.Dispose();
}

/// <summary>A document got a new tree, or lost the one it had.</summary>
/// <param name="version">The version of the text the news is about.</param>
/// <param name="hasTree">Whether there is a tree of that version.</param>
/// <param name="ranges">Where in that version what the tree says may differ from the tree before.</param>
public sealed class SyntaxTreeChangedEventArgs(TextVersion version, bool hasTree, IReadOnlyList<TextRange> ranges) : EventArgs
{
    /// <summary>The version of the text the news is about.</summary>
    public TextVersion Version { get; } = version;

    /// <summary>Whether there is a tree of that version; without one, readers fall back to the lexer.</summary>
    public bool HasTree { get; } = hasTree;

    /// <summary>Where in that version what the tree says may differ from the tree before, the changed text included.</summary>
    public IReadOnlyList<TextRange> Ranges { get; } = ranges;
}
