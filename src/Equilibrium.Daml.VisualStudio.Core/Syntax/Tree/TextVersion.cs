using System.Collections.Generic;

namespace Equilibrium.Daml.VisualStudio.Core.Syntax.Tree;

/// <summary>One version of a document.</summary>
/// <param name="Number">Its number; a later version has a greater one.</param>
/// <param name="Text">Its text.</param>
/// <param name="LineCount">The number of its lines, as the editor counts them.</param>
public sealed record TextVersion(long Number, ITextSource Text, int LineCount);

/// <summary>A piece of a text replaced on the way from one version to the next.</summary>
/// <param name="Start">Where the piece starts in the version before, in UTF-16 units.</param>
/// <param name="OldLength">Its length there.</param>
/// <param name="NewLength">The length of what stands there in the version after.</param>
public readonly record struct TextReplacement(int Start, int OldLength, int NewLength);

/// <summary>Everything that changed from one version to the next.</summary>
/// <param name="Before">The version before.</param>
/// <param name="After">The version after.</param>
/// <param name="Replacements">The pieces replaced, in the order of the text, none overlapping another.</param>
public sealed record TextStep(TextVersion Before, TextVersion After, IReadOnlyList<TextReplacement> Replacements);
