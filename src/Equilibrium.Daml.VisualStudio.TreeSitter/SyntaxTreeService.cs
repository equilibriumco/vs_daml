using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Equilibrium.Daml.VisualStudio.Core.Logging;
using Equilibrium.Daml.VisualStudio.Core.Syntax.Tree;

namespace Equilibrium.Daml.VisualStudio.TreeSitter;

/// <summary>
/// Keeps the syntax tree of one document up to date in the background. The editor reports every
/// change and never waits; a single worker parses the newest version, skipping those in between,
/// with the tree it has brought up to date by all their changes. Readers take the last tree
/// finished, which may be of an older version than the text they see.
/// </summary>
/// <remarks>
/// A tree once published is never changed: the worker edits a copy, readers get copies. Trees are
/// published in the order of their versions, since the one worker makes them all.
/// </remarks>
public sealed class SyntaxTreeService : IDisposable
{
    // Texts that take too long one after another; a document that goes on like that is left alone.
    private const int MaxTimeouts = 3;

    // Parsing is short work, but many documents may be opened at once.
    private static readonly TaskScheduler SharedSlots = new ConcurrentExclusiveSchedulerPair(TaskScheduler.Default, 2).ConcurrentScheduler;

    private readonly object _gate = new();
    private readonly Lazy<DamlGrammar> _grammar;
    private readonly SyntaxTreeLimits _limits;
    private readonly IDamlLogger _logger;
    private readonly TaskScheduler _slots;
    private readonly CancellationTokenSource _stop = new();
    private readonly CancellationToken _stopping;
    private readonly TextHistory _history = new();
    private readonly SyntaxTreeHealth _health;
    private readonly SyntaxTreeMemory _memory;

    // Guarded by _gate.
    private TextVersion _target;
    private long? _handled;
    private DamlTree? _tree;
    private TextVersion? _treeVersion;
    private bool _working;
    private bool _disposed;
    private bool _unusable;
    // The tree went to make room, and nobody has asked for it since.
    private bool _givenAway;

    // The worker's own, and there is one worker at a time.
    private DamlParser? _parser;
    private TextVersion? _attempted;
    private int _timeouts;

    /// <summary>Starts with a version of the document, which is parsed at once.</summary>
    /// <param name="grammar">The grammar, loaded on the background thread that parses first; when it can't be, there are no trees.</param>
    /// <param name="initial">The version of the document now.</param>
    /// <param name="limits">What the document may cost.</param>
    /// <param name="logger">Where failures are written.</param>
    /// <param name="health">Where failures are counted, for all documents together.</param>
    public SyntaxTreeService(Lazy<DamlGrammar> grammar, TextVersion initial, SyntaxTreeLimits limits, IDamlLogger logger, SyntaxTreeHealth health)
        : this(grammar, initial, limits, logger, health, SharedSlots, SyntaxTreeMemory.Shared)
    {
    }

    internal SyntaxTreeService(Lazy<DamlGrammar> grammar, TextVersion initial, SyntaxTreeLimits limits, IDamlLogger logger, SyntaxTreeHealth health, TaskScheduler slots, SyntaxTreeMemory memory)
    {
        _grammar = grammar ?? throw new ArgumentNullException(nameof(grammar));
        _target = initial ?? throw new ArgumentNullException(nameof(initial));
        _limits = limits ?? throw new ArgumentNullException(nameof(limits));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _health = health ?? throw new ArgumentNullException(nameof(health));
        _slots = slots;
        _memory = memory;
        _stopping = _stop.Token;
        lock (_gate)
        {
            Wake();
        }
    }

    /// <summary>Raised on a background thread when there is a new tree, or no longer one.</summary>
    public event EventHandler<SyntaxTreeChangedEventArgs>? Changed;

    private enum Outcome
    {
        Done,
        OutOfTime,
    }

    /// <summary>What the worker is doing now; completed when it has caught up. For tests.</summary>
    internal Task Work { get; private set; } = Task.CompletedTask;

    /// <summary>Takes note of a change. Every one has to be reported, in order; it takes no time.</summary>
    public void TextChanged(TextStep step)
    {
        if (step is null)
        {
            throw new ArgumentNullException(nameof(step));
        }
        lock (_gate)
        {
            if (_disposed || _unusable || step.After.Number <= _target.Number)
            {
                return;
            }
            _history.Add(step);
            _target = step.After;
            Wake();
        }
    }

    /// <summary>The last tree finished; null when there is none. The caller disposes the lease.</summary>
    public SyntaxTreeLease? Lease()
    {
        _memory.Read(this);
        lock (_gate)
        {
            if (_givenAway && !_disposed)
            {
                _givenAway = false;
                _handled = null;
                Wake();
            }
            // Under the lock, so the tree can't be replaced and freed while it is copied.
            return _tree is null ? null : new SyntaxTreeLease(_tree.Copy(), _treeVersion!);
        }
    }

    /// <summary>Stops the worker, in the middle of a parse if need be, and frees the tree. Leases stay good.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            _history.Clear();
            _tree?.Dispose();
            _tree = null;
            if (!_working)
            {
                Release();
            }
        }
        _memory.Remove(this);
        _stop.Cancel();
    }

    /// <summary>
    /// Frees the tree to make room for others'. Nobody is told: it wasn't read lately, and whoever
    /// reads it next has it made again.
    /// </summary>
    internal void GiveAway()
    {
        lock (_gate)
        {
            if (_tree is null)
            {
                return;
            }
            _tree.Dispose();
            _tree = null;
            _treeVersion = null;
            _givenAway = true;
            _history.Clear();
        }
        _memory.Remove(this);
    }

    // Under _gate.
    private void Wake()
    {
        if (!_working)
        {
            _working = true;
            Work = Task.Run(WorkAsync, CancellationToken.None);
        }
    }

    // Under _gate, once no worker runs and none can start.
    private void Release()
    {
        _parser?.Dispose();
        _parser = null;
    }

    private async Task WorkAsync()
    {
        while (true)
        {
            lock (_gate)
            {
                if (_disposed || _handled == _target.Number)
                {
                    _working = false;
                    if (_disposed)
                    {
                        Release();
                    }
                    return;
                }
            }
            try
            {
                var (outcome, version) = await UpdateAsync(_limits.Budget).ConfigureAwait(false);
                if (outcome == Outcome.OutOfTime)
                {
                    await Task.Delay(_limits.IdleDelay, _stopping).ConfigureAwait(false);
                    if (IsTarget(version))
                    {
                        (outcome, version) = await UpdateAsync(_limits.IdleBudget).ConfigureAwait(false);
                        if (outcome == Outcome.OutOfTime)
                        {
                            TookTooLong(version);
                        }
                    }
                }
                if (outcome == Outcome.Done)
                {
                    _timeouts = 0;
                }
            }
            catch (OperationCanceledException) when (_stopping.IsCancellationRequested)
            {
                // The next round finds the document closed.
            }
            catch (GrammarLoadException e)
            {
                // It won't load the next time either.
                _logger.Log(DamlLogCategory.Extension, DamlLogLevel.Error, "The Daml parser can't be used, and the lexer does its work. " + e.Message, e);
                StopTrying();
                _health.GiveUp();
            }
#pragma warning disable CA1031 // The worker must outlive a failure, and nobody awaits it to hear of one.
            catch (Exception e) when (e is not OutOfMemoryException)
#pragma warning restore CA1031
            {
                _logger.Log(DamlLogCategory.Extension, DamlLogLevel.Error, "Working out the syntax tree failed.", e);
                // No tree of this version; a later one is tried again.
                Publish(null, _attempted!, []);
                CountFailure();
            }
        }
    }

    private void TookTooLong(TextVersion version)
    {
        var message = $"Parsing a text of {version.Text.Length} characters took longer than {_limits.IdleBudget.TotalSeconds:0.#} s.";
        if (++_timeouts < MaxTimeouts)
        {
            // The tree there is stays, of the older version it is of.
            _logger.Log(DamlLogCategory.Extension, DamlLogLevel.Warning, message);
            Handled(version);
            return;
        }
        _logger.Log(DamlLogCategory.Extension, DamlLogLevel.Warning, message + " It is left to the lexer until it is opened again.");
        StopTrying();
        Publish(null, version, []);
    }

    private void StopTrying()
    {
        lock (_gate)
        {
            _unusable = true;
            _handled = _target.Number;
            _history.Clear();
        }
    }

    private void CountFailure()
    {
        if (_health.Failed())
        {
            _logger.Log(DamlLogCategory.Extension, DamlLogLevel.Error,
                $"The syntax trees failed {SyntaxTreeHealth.MaxFailures} times, so the lexer takes over. To try them again, set the syntax engine to Lexer in the options and back.");
        }
    }

    private Task<(Outcome Outcome, TextVersion Version)> UpdateAsync(TimeSpan budget) =>
        Task.Factory.StartNew(() => Update(budget), _stopping, TaskCreationOptions.DenyChildAttach, _slots);

    private (Outcome Outcome, TextVersion Version) Update(TimeSpan budget)
    {
        TextVersion target;
        DamlTree? old = null;
        IReadOnlyList<TextStep>? steps = null;
        lock (_gate)
        {
            _stopping.ThrowIfCancellationRequested();
            _attempted = target = _target;
            if (_tree is not null)
            {
                steps = _history.Between(_treeVersion!.Number, target.Number);
                old = steps is null ? null : _tree.Copy();
            }
        }
        using var edited = old;
        if (target.Text.Length > _limits.MaxLength || target.LineCount > _limits.MaxLines)
        {
            Publish(null, target, []);
            return (Outcome.Done, target);
        }

        var changes = new List<TextChange>();
        foreach (var step in steps ?? [])
        {
            foreach (var change in TextSteps.Changes(step))
            {
                edited!.Edit(change);
                changes.Add(change);
            }
        }
        _parser ??= new DamlParser(_grammar.Value);
        var tree = _parser.Parse(target.Text, edited, budget, _stopping);
        if (tree is null)
        {
            return (Outcome.OutOfTime, target);
        }
        Publish(tree, target, edited is null ? [new TextRange(0, target.Text.Length)] : Differences(edited, tree, changes, target.Text.Length));
        return (Outcome.Done, target);
    }

    // The trees alone don't tell of a change that keeps the structure, a name replaced by another.
    private static List<TextRange> Differences(DamlTree edited, DamlTree tree, List<TextChange> changes, int length)
    {
        var ranges = edited.ChangedRanges(tree).ToList();
        if (TextSteps.Touched(changes) is { } touched)
        {
            ranges.Add(touched);
        }
        return [.. ranges.Select(r =>
        {
            var start = Math.Min(r.Start, length);
            return new TextRange(start, Math.Min(r.Length, length - start));
        })];
    }

    private void Publish(DamlTree? tree, TextVersion version, IReadOnlyList<TextRange> ranges)
    {
        DamlTree? replaced;
        lock (_gate)
        {
            _handled = Math.Max(_handled ?? version.Number, version.Number);
            if (_disposed)
            {
                tree?.Dispose();
                return;
            }
            replaced = _tree;
            _tree = tree;
            _treeVersion = tree is null ? null : version;
            _givenAway = false;
            _history.ForgetUpTo(version.Number);
        }
        replaced?.Dispose();
        MakeRoom(tree is null ? null : version.Text.Length);
        if (tree is null && replaced is null)
        {
            return;
        }
        try
        {
            Changed?.Invoke(this, new SyntaxTreeChangedEventArgs(version, tree is not null, tree is null ? [new TextRange(0, version.Text.Length)] : ranges));
        }
#pragma warning disable CA1031 // A reader's mistake is not the tree's.
        catch (Exception e) when (e is not OutOfMemoryException)
#pragma warning restore CA1031
        {
            _logger.Log(DamlLogCategory.Extension, DamlLogLevel.Error, "A reader of the syntax tree failed.", e);
            CountFailure();
        }
    }

    private void MakeRoom(int? length)
    {
        if (length is null)
        {
            _memory.Remove(this);
            return;
        }
        foreach (var document in _memory.Add(this, length.Value))
        {
            document.GiveAway();
        }
        // Closed in the meantime, it would stay on the list for good.
        if (_stopping.IsCancellationRequested)
        {
            _memory.Remove(this);
        }
    }

    private bool IsTarget(TextVersion version)
    {
        lock (_gate)
        {
            return _target.Number == version.Number;
        }
    }

    private void Handled(TextVersion version)
    {
        lock (_gate)
        {
            _handled = version.Number;
        }
    }
}
