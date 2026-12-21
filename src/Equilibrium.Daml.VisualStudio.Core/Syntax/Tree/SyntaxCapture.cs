using System.Collections.Generic;

namespace Equilibrium.Daml.VisualStudio.Core.Syntax.Tree;

/// <summary>A piece of the text a syntax query gave a name to.</summary>
/// <param name="Start">Where it starts, in UTF-16 units.</param>
/// <param name="Length">How long it is, in UTF-16 units.</param>
/// <param name="Name">The capture's name in the query, without the <c>@</c>.</param>
public readonly record struct SyntaxCapture(int Start, int Length, string Name);

/// <summary>One place where a pattern of a syntax query matched.</summary>
/// <param name="Pattern">The number of the pattern in the query, from 0; a later pattern may refine an earlier one.</param>
/// <param name="Captures">What the pattern captured, in the order of the text, without the captures only its predicates use.</param>
public sealed record SyntaxMatch(int Pattern, IReadOnlyList<SyntaxCapture> Captures);
