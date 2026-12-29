using System;
using System.Threading;

namespace Equilibrium.Daml.VisualStudio.TreeSitter;

/// <summary>
/// Counts what goes wrong with syntax trees in one session of Visual Studio. One failure costs one
/// tree; when they keep coming, or the parser can't be loaded at all, everybody goes back to the lexer.
/// </summary>
public sealed class SyntaxTreeHealth
{
    /// <summary>The failures after which trees are given up.</summary>
    public const int MaxFailures = 5;

    private int _failures;

    /// <summary>Raised once, on the thread of the last failure, when trees are given up.</summary>
    public event EventHandler? GivenUp;

    /// <summary>Whether trees are given up.</summary>
    public bool IsGivenUp => Volatile.Read(ref _failures) >= MaxFailures;

    /// <summary>Counts a failure; true for the one that made trees be given up.</summary>
    public bool Failed()
    {
        var last = Interlocked.Increment(ref _failures) == MaxFailures;
        if (last)
        {
            GivenUp?.Invoke(this, EventArgs.Empty);
        }
        return last;
    }

    /// <summary>Gives trees up at once: what went wrong won't get better by itself.</summary>
    public void GiveUp()
    {
        if (Interlocked.Exchange(ref _failures, MaxFailures) < MaxFailures)
        {
            GivenUp?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Forgets the failures, for another try.</summary>
    public void Reset() => Interlocked.Exchange(ref _failures, 0);
}
