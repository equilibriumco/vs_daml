using System;

namespace Equilibrium.Daml.VisualStudio.TreeSitter;

/// <summary>What a document may cost before it is left to the lexer.</summary>
public sealed record SyntaxTreeLimits
{
    /// <summary>The longest text that is parsed, in UTF-16 units.</summary>
    public int MaxLength { get; init; } = 2 * 1024 * 1024;

    /// <summary>The most lines that are parsed.</summary>
    public int MaxLines { get; init; } = 100_000;

    /// <summary>The time for a parse while the text may still be changing.</summary>
    public TimeSpan Budget { get; init; } = TimeSpan.FromMilliseconds(100);

    /// <summary>How long the text has to stay the same before a parse that ran out of time is tried again.</summary>
    public TimeSpan IdleDelay { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>The time for that second try; when it isn't enough either, the version gets no tree.</summary>
    public TimeSpan IdleBudget { get; init; } = TimeSpan.FromSeconds(2);
}
