namespace Equilibrium.Daml.VisualStudio.Core.Syntax.Tree;

/// <summary>A text that doesn't change, read a piece at a time, so a parser never needs it as one string.</summary>
public interface ITextSource
{
    /// <summary>The number of UTF-16 units in the text.</summary>
    int Length { get; }

    /// <summary>Copies <paramref name="count"/> units starting at <paramref name="position"/> to the start of <paramref name="destination"/>.</summary>
    void CopyTo(int position, char[] destination, int count);
}
