using System;

namespace Equilibrium.Daml.VisualStudio.Core.Syntax.Tree;

/// <summary>A string as a text source.</summary>
public sealed class StringTextSource : ITextSource
{
    private readonly string _text;

    /// <summary>Wraps <paramref name="text"/>.</summary>
    public StringTextSource(string text) => _text = text ?? throw new ArgumentNullException(nameof(text));

    /// <inheritdoc/>
    public int Length => _text.Length;

    /// <inheritdoc/>
    public void CopyTo(int position, char[] destination, int count) => _text.CopyTo(position, destination, 0, count);
}
