using System;
using System.Collections.Generic;
using System.Threading;
using Equilibrium.Daml.VisualStudio.Core.Logging;
using Equilibrium.Daml.VisualStudio.Core.Syntax;
using Equilibrium.Daml.VisualStudio.Core.Syntax.Tree;
using Equilibrium.Daml.VisualStudio.Editing;
using Equilibrium.Daml.VisualStudio.TreeSitter;
using Microsoft.VisualStudio.Text;
using TextPosition = Equilibrium.Daml.VisualStudio.Core.Syntax.Tree.TextPosition;

namespace Equilibrium.Daml.VisualStudio.Structure;

/// <summary>What the syntax tree of a buffer adds to its foldable regions.</summary>
internal sealed class DamlTreeFolds : IDisposable
{
    private static readonly Lazy<(DamlQuery Folds, DamlQuery Errors)> Queries = new(() =>
        (new DamlQuery(DamlSyntaxTrees.Grammar.Value, DamlQueryKind.Folds), new DamlQuery(DamlSyntaxTrees.Grammar.Value, "(ERROR) @error")));

    private readonly DamlSyntaxTrees _trees;
    private readonly IDamlLogger _logger;
    private readonly Action _changed;
    private int _failed;

    /// <param name="buffer">The buffer.</param>
    /// <param name="logger">Where a query that can't be used is reported.</param>
    /// <param name="changed">Called on a background thread when there is another tree.</param>
    public DamlTreeFolds(ITextBuffer buffer, IDamlLogger logger, Action changed)
    {
        _logger = logger;
        _changed = changed;
        _trees = DamlSyntaxTrees.For(buffer, logger);
        _trees.Changed += OnTreeChanged;
    }

    /// <summary>
    /// The regions improved by the tree; as they are when there is no tree of this very snapshot,
    /// since another one's lines may be elsewhere. Another tree is announced when it is there.
    /// </summary>
    public IReadOnlyList<StructureSpec> Refine(IReadOnlyList<StructureSpec> specs, ITextSnapshot snapshot, IReadOnlyList<string> lines)
    {
        if (_trees.Lease() is not var (lease, treeSnapshot))
        {
            return specs;
        }
        using (lease)
        {
            if (treeSnapshot != snapshot)
            {
                return specs;
            }
            try
            {
                return TreeStructure.Refine(specs, Regions(Queries.Value.Folds), Regions(Queries.Value.Errors), lines);
            }
            catch (DamlQueryException e)
            {
                if (Interlocked.Exchange(ref _failed, 1) == 0)
                {
                    _logger.Log(DamlLogCategory.Extension, DamlLogLevel.Error, "Folding stays with the layout. " + e.Message, e);
                }
                return specs;
            }

            IReadOnlyList<TreeRegion> Regions(DamlQuery query) =>
                TreeStructure.Regions(query.Matches(lease.Tree, lease.Version.Text, new TextRange(0, snapshot.Length), CancellationToken.None), PositionOf, lines);
        }

        TextPosition PositionOf(int index)
        {
            var line = snapshot.GetLineFromPosition(index);
            return new TextPosition(line.LineNumber, index - line.Start);
        }
    }

    public void Dispose()
    {
        _trees.Changed -= OnTreeChanged;
        _trees.RemoveUser();
    }

    private void OnTreeChanged(object? sender, SyntaxTreeChangedEventArgs e) => _changed();
}
