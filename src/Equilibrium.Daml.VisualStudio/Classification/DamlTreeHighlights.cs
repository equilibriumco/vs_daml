using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Equilibrium.Daml.VisualStudio.Core.Logging;
using Equilibrium.Daml.VisualStudio.Core.Syntax.Tree;
using Equilibrium.Daml.VisualStudio.Editing;
using Equilibrium.Daml.VisualStudio.TreeSitter;
using Microsoft.VisualStudio.Text;

namespace Equilibrium.Daml.VisualStudio.Classification;

/// <summary>What the syntax tree of a buffer says about its names, for one tagger.</summary>
internal sealed class DamlTreeHighlights : IDisposable
{
    // Compiling the query takes a third of a second, so it is done once, on the background thread
    // that brings the first tree, and nobody waits for it.
    private static readonly Lazy<DamlQuery> Query = new(() => new DamlQuery(DamlSyntaxTrees.Grammar.Value, DamlQueryKind.Highlights));

    private readonly DamlSyntaxTrees _trees;
    private readonly IDamlLogger _logger;
    private readonly Action<NormalizedSnapshotSpanCollection> _changed;
    private int _disposed;
    private int _failed;

    /// <param name="buffer">The buffer.</param>
    /// <param name="logger">Where a query that can't be used is reported.</param>
    /// <param name="changed">Called on a background thread with the places to colour again.</param>
    public DamlTreeHighlights(ITextBuffer buffer, IDamlLogger logger, Action<NormalizedSnapshotSpanCollection> changed)
    {
        _logger = logger;
        _changed = changed;
        _trees = DamlSyntaxTrees.For(buffer, logger);
        _trees.Changed += OnTreeChanged;
        // Another reader may have had the tree made already; then no news of it is to come.
        if (!Query.IsValueCreated)
        {
            ThreadPool.QueueUserWorkItem(_ => Prepare(buffer));
        }
    }

    /// <summary>
    /// The tree's colours for a piece of a snapshot; null when there is no tree yet. The tree may be
    /// of a neighbouring snapshot, a keystroke behind; its places are then carried over.
    /// </summary>
    public TreeColors? ColorsOf(SnapshotSpan span)
    {
        if (!Query.IsValueCreated || _trees.Lease() is not var (lease, treeSnapshot))
        {
            return null;
        }
        using (lease)
        {
            var asked = span.TranslateTo(treeSnapshot, SpanTrackingMode.EdgeInclusive);
            var matches = Query.Value.Matches(lease.Tree, lease.Version.Text, new TextRange(asked.Start, asked.Length), CancellationToken.None);
            return new TreeColors(treeSnapshot == span.Snapshot ? matches : matches.Select(m => m with { Captures = Carried(m.Captures, treeSnapshot, span.Snapshot) }));
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _trees.Changed -= OnTreeChanged;
            _trees.RemoveUser();
        }
    }

    private static List<SyntaxCapture> Carried(IReadOnlyList<SyntaxCapture> captures, ITextSnapshot from, ITextSnapshot to) =>
        [.. captures.Select(c =>
        {
            var span = new SnapshotSpan(from, c.Start, c.Length).TranslateTo(to, SpanTrackingMode.EdgeExclusive);
            return new SyntaxCapture(span.Start, span.Length, c.Name);
        })];

    private void OnTreeChanged(object? sender, SyntaxTreeChangedEventArgs e)
    {
        // The first tree waits for the query here; the ones after it are coloured only where they differ.
        var first = !Query.IsValueCreated;
        if (Volatile.Read(ref _disposed) == 0 && QueryIsGood())
        {
            var snapshot = SnapshotText.Snapshot(e.Version);
            IEnumerable<Span> spans = first ? [new Span(0, snapshot.Length)] : e.Ranges.Select(r => new Span(r.Start, r.Length));
            _changed(new NormalizedSnapshotSpanCollection(snapshot, spans));
        }
    }

    private void Prepare(ITextBuffer buffer)
    {
        try
        {
            if (QueryIsGood() && Volatile.Read(ref _disposed) == 0)
            {
                var snapshot = buffer.CurrentSnapshot;
                _changed(new NormalizedSnapshotSpanCollection(new SnapshotSpan(snapshot, 0, snapshot.Length)));
            }
        }
        catch (GrammarLoadException)
        {
            // The tree service meets the same library and says so in the log.
        }
#pragma warning disable CA1031 // A thread-pool thread, where an escaping exception would take Visual Studio down.
        catch (Exception e) when (e is not OutOfMemoryException)
#pragma warning restore CA1031
        {
            _logger.Log(DamlLogCategory.Extension, DamlLogLevel.Error, "Preparing the colours from the syntax tree failed.", e);
        }
    }

    private bool QueryIsGood()
    {
        try
        {
            return Query.Value is not null;
        }
        catch (DamlQueryException e)
        {
            if (Interlocked.Exchange(ref _failed, 1) == 0)
            {
                _logger.Log(DamlLogCategory.Extension, DamlLogLevel.Error, "The colours stay those of the lexer. " + e.Message, e);
            }
            return false;
        }
    }
}
