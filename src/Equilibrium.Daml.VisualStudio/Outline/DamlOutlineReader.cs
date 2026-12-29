using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Equilibrium.Daml.VisualStudio.Core.Logging;
using Equilibrium.Daml.VisualStudio.Core.Options;
using Equilibrium.Daml.VisualStudio.Core.Outline;
using Equilibrium.Daml.VisualStudio.Core.ScriptResults;
using Equilibrium.Daml.VisualStudio.Core.Syntax.Tree;
using Equilibrium.Daml.VisualStudio.Editing;
using Equilibrium.Daml.VisualStudio.Options;
using Equilibrium.Daml.VisualStudio.TreeSitter;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Text;
using Task = System.Threading.Tasks.Task;

namespace Equilibrium.Daml.VisualStudio.Outline;

/// <summary>The symbols of a buffer.</summary>
/// <param name="Symbols">The symbols.</param>
/// <param name="Snapshot">The text their places are in, which may be an older one.</param>
internal sealed record DamlOutline(IReadOnlyList<DamlSymbol> Symbols, ITextSnapshot Snapshot);

/// <summary>Reads the symbols of one buffer from its syntax trees, in the background, once typing pauses.</summary>
internal sealed class DamlOutlineReader : IDisposable
{
    private static readonly TimeSpan Quiet = TimeSpan.FromMilliseconds(200);

    /// <summary>The query for symbols, compiled by its first user, on a background thread.</summary>
    public static Lazy<DamlQuery> Query { get; } = new(() => new DamlQuery(DamlSyntaxTrees.Grammar.Value, DamlQueryKind.Symbols));

    private readonly object _gate = new();
    private readonly ITextBuffer _buffer;
    private readonly IDamlLogger _logger;
    private readonly SyntaxEngineSetting _engine;
    private readonly Debouncer _debouncer = new(Quiet, TimeProvider.System);
    // Guarded by _gate.
    private DamlSyntaxTrees? _trees;
    private bool _disposed;
    private bool _failed;
    private DamlOutline? _latest;

    /// <summary>Starts reading; <see cref="Changed"/> tells when there is something.</summary>
    public DamlOutlineReader(ITextBuffer buffer, IDamlLogger logger, SyntaxEngineSetting engine)
    {
        _buffer = buffer;
        _logger = logger;
        _engine = engine;
        engine.Changed += OnEngineChanged;
        Refresh();
    }

    /// <summary>Raised on a background thread when <see cref="Latest"/> may be another one.</summary>
    public event EventHandler? Changed;

    /// <summary>The last outline read, or null: not read yet, the lexer is the engine, or there is no tree.</summary>
    public DamlOutline? Latest => Volatile.Read(ref _latest);

    /// <summary>Whether the engine that gives outlines is on.</summary>
    public bool IsEngineOn => _engine.Current == SyntaxEngine.TreeSitter;

    public void Dispose()
    {
        _engine.Changed -= OnEngineChanged;
        _debouncer.Dispose();
        // A read may be under way, and this is the UI thread.
        Task.Run(() =>
        {
            lock (_gate)
            {
                _disposed = true;
                FollowEngine();
            }
        }).FileAndForget("daml/outline/close");
    }

    private void OnEngineChanged(object? sender, EventArgs e) => Refresh();

    private void OnTreeChanged(object? sender, SyntaxTreeChangedEventArgs e) => Refresh();

    private void Refresh() => Task.Run(async () =>
    {
        lock (_gate)
        {
            // Asked for right away: a tree takes a moment, and its arrival comes back here.
            FollowEngine();
        }
        if (await _debouncer.WaitAsync().ConfigureAwait(false))
        {
            lock (_gate)
            {
                Volatile.Write(ref _latest, _trees is null ? null : Read(_trees));
            }
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }).FileAndForget("daml/outline/read");

    // Under _gate.
    private void FollowEngine()
    {
        if (!_disposed && IsEngineOn)
        {
            if (_trees is null)
            {
                _trees = DamlSyntaxTrees.For(_buffer, _logger);
                _trees.Changed += OnTreeChanged;
            }
        }
        else if (_trees is not null)
        {
            _trees.Changed -= OnTreeChanged;
            _trees.RemoveUser();
            _trees = null;
        }
    }

    // Under _gate.
    private DamlOutline? Read(DamlSyntaxTrees trees)
    {
        if (_failed || trees.Lease() is not var (lease, snapshot))
        {
            return null;
        }
        using (lease)
        {
            try
            {
                var matches = Query.Value.Matches(lease.Tree, lease.Version.Text, new TextRange(0, snapshot.Length), CancellationToken.None);
                var symbols = DamlSymbols.Build(matches, r => snapshot.GetText(r.Start, r.Length));
                return OutlineModel.Replaces(_latest?.Symbols, symbols, lease.Tree.HasError) ? new DamlOutline(symbols, snapshot) : _latest;
            }
            catch (DamlQueryException e)
            {
                _failed = true;
                _logger.Log(DamlLogCategory.Extension, DamlLogLevel.Error, "There is no Daml Structure. " + e.Message, e);
                return null;
            }
        }
    }
}
