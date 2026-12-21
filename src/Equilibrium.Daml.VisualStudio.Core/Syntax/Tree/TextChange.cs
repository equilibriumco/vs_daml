namespace Equilibrium.Daml.VisualStudio.Core.Syntax.Tree;

/// <summary>A place in a text, by line and column.</summary>
/// <param name="Line">The number of <c>\n</c> before it.</param>
/// <param name="Column">The UTF-16 units between the last <c>\n</c> and it.</param>
public readonly record struct TextPosition(int Line, int Column);

/// <summary>A replacement of one piece of a text by another, as a syntax tree has to be told of it.</summary>
/// <param name="Start">Where the piece starts, in UTF-16 units.</param>
/// <param name="OldEnd">Where it ended before the change.</param>
/// <param name="NewEnd">Where what replaced it ends, after the change.</param>
/// <param name="StartPosition">The line and column of <paramref name="Start"/>.</param>
/// <param name="OldEndPosition">The line and column of <paramref name="OldEnd"/> in the text before the change.</param>
/// <param name="NewEndPosition">The line and column of <paramref name="NewEnd"/> in the text after the change.</param>
public readonly record struct TextChange(
    int Start,
    int OldEnd,
    int NewEnd,
    TextPosition StartPosition,
    TextPosition OldEndPosition,
    TextPosition NewEndPosition);

/// <summary>A piece of a text.</summary>
/// <param name="Start">Where it starts, in UTF-16 units.</param>
/// <param name="Length">How long it is, in UTF-16 units.</param>
public readonly record struct TextRange(int Start, int Length);
