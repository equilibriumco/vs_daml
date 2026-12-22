using System;
using System.Collections.Generic;

namespace Equilibrium.Daml.VisualStudio.Core.Syntax.Tree;

/// <summary>
/// The steps from the version a tree was made from to the current one. A tree can only be brought
/// up to date with every one of them, so when one is missing, or there are too many to be worth
/// keeping, the answer is that there is no way and the text is parsed from scratch.
/// </summary>
public sealed class TextHistory
{
    /// <summary>The most replacements kept; telling a tree of more takes longer than a new parse.</summary>
    public const int MaxReplacements = 1000;

    private readonly List<TextStep> _steps = [];
    private int _replacements;

    /// <summary>Adds the step to a new version.</summary>
    public void Add(TextStep step)
    {
        if (step is null)
        {
            throw new ArgumentNullException(nameof(step));
        }
        if (_steps.Count > 0 && _steps[_steps.Count - 1].After.Number != step.Before.Number)
        {
            Clear();
        }
        if (_replacements + step.Replacements.Count > MaxReplacements)
        {
            Clear();
            return;
        }
        _steps.Add(step);
        _replacements += step.Replacements.Count;
    }

    /// <summary>The steps from one version to another, in order; null when they aren't all here.</summary>
    public IReadOnlyList<TextStep>? Between(long from, long to)
    {
        if (from == to)
        {
            return [];
        }
        var first = _steps.FindIndex(s => s.Before.Number == from);
        var last = _steps.FindIndex(s => s.After.Number == to);
        return first >= 0 && last >= first ? _steps.GetRange(first, last - first + 1) : null;
    }

    /// <summary>Drops the steps that lead to versions up to <paramref name="version"/>.</summary>
    public void ForgetUpTo(long version)
    {
        _steps.RemoveAll(s => s.After.Number <= version);
        _replacements = 0;
        foreach (var step in _steps)
        {
            _replacements += step.Replacements.Count;
        }
    }

    /// <summary>Drops every step.</summary>
    public void Clear()
    {
        _steps.Clear();
        _replacements = 0;
    }
}
