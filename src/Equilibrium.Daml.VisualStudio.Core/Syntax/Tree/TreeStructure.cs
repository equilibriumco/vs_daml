using System;
using System.Collections.Generic;
using System.Linq;

namespace Equilibrium.Daml.VisualStudio.Core.Syntax.Tree;

/// <summary>Whole lines of a text that a node of the syntax tree takes up. Lines and columns count from zero.</summary>
/// <param name="StartLine">The line the node starts on.</param>
/// <param name="StartColumn">The column it starts at.</param>
/// <param name="EndLine">The last line with something of it.</param>
public readonly record struct TreeRegion(int StartLine, int StartColumn, int EndLine);

/// <summary>
/// Improves the foldable regions found from the layout with a syntax tree. The layout already gives
/// nearly all of them, and some the tree has no node for (a signature together with its equations);
/// the tree knows where a declaration ends that closes with a bracket at the margin, and adds runs
/// of line comments and local functions. Where the text has an error the layout's regions stay.
/// </summary>
public static class TreeStructure
{
    // As for `do` blocks: what is shorter isn't worth a fold.
    private const int MinLines = 3;
    private const int MaxCollapsedLength = 80;

    /// <summary>The lines of the captured nodes.</summary>
    /// <param name="matches">The matches of a query.</param>
    /// <param name="positionOf">The line and column of a place in the text.</param>
    /// <param name="lines">The lines of the text.</param>
    public static IReadOnlyList<TreeRegion> Regions(IEnumerable<SyntaxMatch> matches, Func<int, TextPosition> positionOf, IReadOnlyList<string> lines)
    {
        if (matches is null)
        {
            throw new ArgumentNullException(nameof(matches));
        }
        if (positionOf is null)
        {
            throw new ArgumentNullException(nameof(positionOf));
        }
        if (lines is null)
        {
            throw new ArgumentNullException(nameof(lines));
        }
        var regions = new List<TreeRegion>();
        foreach (var capture in matches.SelectMany(m => m.Captures))
        {
            var start = positionOf(capture.Start);
            var end = positionOf(capture.Start + capture.Length);
            // A node may run on over the line break and blank lines after it.
            var last = end.Column == 0 && end.Line > start.Line ? end.Line - 1 : end.Line;
            while (last > start.Line && string.IsNullOrWhiteSpace(lines[last]))
            {
                last--;
            }
            regions.Add(new TreeRegion(start.Line, start.Column, last));
        }
        return regions;
    }

    /// <summary>The regions to fold, in document order with outer regions first.</summary>
    /// <param name="specs">The regions from the layout.</param>
    /// <param name="folds">What the tree's fold query captured.</param>
    /// <param name="errors">The tree's error nodes.</param>
    /// <param name="lines">The lines of the text.</param>
    public static IReadOnlyList<StructureSpec> Refine(
        IReadOnlyList<StructureSpec> specs,
        IReadOnlyList<TreeRegion> folds,
        IReadOnlyList<TreeRegion> errors,
        IReadOnlyList<string> lines)
    {
        if (specs is null)
        {
            throw new ArgumentNullException(nameof(specs));
        }
        if (folds is null)
        {
            throw new ArgumentNullException(nameof(folds));
        }
        if (errors is null)
        {
            throw new ArgumentNullException(nameof(errors));
        }
        if (lines is null)
        {
            throw new ArgumentNullException(nameof(lines));
        }
        var usable = folds.Where(f => f.EndLine > f.StartLine && !errors.Any(e => e.StartLine <= f.EndLine && f.StartLine <= e.EndLine)).ToList();
        var result = specs.Select(s => Extended(s, usable)).ToList();
        // One fold for a line is enough: a `let` is known as a block, and to the tree as an expression with its `in`.
        var known = new HashSet<int>(result.Select(s => s.StartLine));
        foreach (var fold in usable.Where(f => f.EndLine - f.StartLine + 1 >= MinLines))
        {
            var first = lines[fold.StartLine];
            var isComment = string.CompareOrdinal(first, fold.StartColumn, "--", 0, 2) == 0;
            // At the margin stand declarations, which the layout has; an equation there belongs to its signature's region.
            var isLocal = !isComment && fold.StartColumn > 0 && string.IsNullOrWhiteSpace(first.Substring(0, fold.StartColumn));
            if ((isComment || isLocal) && known.Add(fold.StartLine))
            {
                result.Add(isComment
                    ? new StructureSpec(StructureKind.Nonstructural, fold.StartLine, fold.StartColumn, fold.EndLine, fold.StartLine, Collapsed(first))
                    : new StructureSpec(StructureKind.Nonstructural, fold.StartLine, StructureSpec.EndOfLine, fold.EndLine, fold.StartLine, "…"));
            }
        }
        return [.. result.OrderBy(s => s.StartLine).ThenByDescending(s => s.EndLine)];
    }

    // The layout ends a declaration before a `}` or `]` at the margin; the node goes on to it.
    private static StructureSpec Extended(StructureSpec spec, List<TreeRegion> folds)
    {
        if (spec.StartColumn == StructureSpec.EndOfLine)
        {
            return spec;
        }
        var end = spec.EndLine;
        foreach (var fold in folds)
        {
            // The node may be an equation further down the region, below the signature.
            if (fold.StartColumn == spec.StartColumn && spec.StartLine <= fold.StartLine && fold.StartLine <= spec.EndLine)
            {
                end = Math.Max(end, fold.EndLine);
            }
        }
        return end == spec.EndLine ? spec : spec with { EndLine = end };
    }

    private static string Collapsed(string line)
    {
        var text = line.Trim();
        return (text.Length > MaxCollapsedLength ? text.Substring(0, MaxCollapsedLength).TrimEnd() : text) + " …";
    }
}
