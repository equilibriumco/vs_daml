using System;
using System.IO;
using System.Linq;
using Equilibrium.Daml.VisualStudio.Core.Logging;
using Equilibrium.Daml.VisualStudio.Core.Syntax.Tree;
using Equilibrium.Daml.VisualStudio.TreeSitter;
using Microsoft.VisualStudio.Text;

namespace Equilibrium.Daml.VisualStudio.Editing;

/// <summary>
/// The syntax tree of one buffer, shared by the editor features that read it. The first user starts
/// the parsing, and the last one to go stops it.
/// </summary>
internal sealed class DamlSyntaxTrees : IDisposable
{
    /// <summary>The grammar, loaded by the first parse, on its background thread, and kept until Visual Studio closes.</summary>
    public static Lazy<DamlGrammar> Grammar { get; } = new(() =>
        DamlGrammar.Load(Path.Combine(Path.GetDirectoryName(typeof(DamlSyntaxTrees).Assembly.Location)!, "native", "x64", "daml_ts.dll")));

    /// <summary>The failures of all documents, by which the engine is given up for the session.</summary>
    public static SyntaxTreeHealth Health { get; } = new();

    private readonly object _gate = new();
    private readonly ITextBuffer _buffer;
    private readonly SyntaxTreeService _service;
    private int _users;
    private bool _closed;

    private DamlSyntaxTrees(ITextBuffer buffer, IDamlLogger logger)
    {
        _buffer = buffer;
        lock (_gate)
        {
            // A change that comes in between waits, and is told from one the snapshot has by its version.
            buffer.Changed += OnBufferChanged;
            _service = new SyntaxTreeService(Grammar, SnapshotText.Version(buffer.CurrentSnapshot), new SyntaxTreeLimits(), logger, Health);
        }
        _service.Changed += (_, e) => Changed?.Invoke(this, e);
    }

    /// <summary>Raised on a background thread when there is a new tree, or no longer one.</summary>
    public event EventHandler<SyntaxTreeChangedEventArgs>? Changed;

    /// <summary>The trees of <paramref name="buffer"/>. Each call is matched by one of <see cref="RemoveUser"/>.</summary>
    public static DamlSyntaxTrees For(ITextBuffer buffer, IDamlLogger logger)
    {
        while (true)
        {
            var trees = buffer.Properties.GetOrCreateSingletonProperty(() => new DamlSyntaxTrees(buffer, logger));
            lock (trees._gate)
            {
                if (!trees._closed)
                {
                    trees._users++;
                    return trees;
                }
            }
        }
    }

    /// <summary>The last tree finished, which may be of an older snapshot; null when there is none. The caller disposes the lease.</summary>
    public (SyntaxTreeLease Lease, ITextSnapshot Snapshot)? Lease() =>
        _service.Lease() is { } lease ? (lease, SnapshotText.Snapshot(lease.Version)) : null;

    /// <summary>Gives up what <see cref="For"/> gave; the last user stops the parsing.</summary>
    public void RemoveUser()
    {
        lock (_gate)
        {
            if (--_users > 0)
            {
                return;
            }
        }
        Dispose();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            // Someone may have come between the last user's leaving and here.
            if (_closed || _users > 0)
            {
                return;
            }
            _closed = true;
            _buffer.Changed -= OnBufferChanged;
            _buffer.Properties.RemoveProperty(typeof(DamlSyntaxTrees));
        }
        _service.Dispose();
    }

    private void OnBufferChanged(object sender, TextContentChangedEventArgs e)
    {
        lock (_gate)
        {
            _service.TextChanged(new TextStep(
                SnapshotText.Version(e.Before),
                SnapshotText.Version(e.After),
                [.. e.Changes.Select(c => new TextReplacement(c.OldPosition, c.OldLength, c.NewLength))]));
        }
    }
}
